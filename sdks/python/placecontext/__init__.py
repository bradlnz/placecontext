"""Declare workflows, sync definitions, and execute functions in your application."""
import asyncio
import contextlib
from collections.abc import Mapping, Sequence
from copy import deepcopy
from dataclasses import dataclass
from ipaddress import ip_address
from urllib.error import HTTPError
import inspect
import re
import json
import math
import os
import sys
import threading
import time
import typing
import urllib.request
from urllib.parse import urlparse
from uuid import UUID


_CODE_KEY = re.compile(r"[a-zA-Z][a-zA-Z0-9_.-]{0,119}")


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


@dataclass(frozen=True)
class Config:
    endpoint: str
    project_id: str
    api_key: str

    def __post_init__(self):
        parsed = urlparse(self.endpoint)
        if (parsed.scheme not in ("http", "https") or not parsed.netloc or parsed.username
                or parsed.query or parsed.fragment or not self.api_key or UUID(str(self.project_id)).int == 0):
            raise ValueError("SDK configuration requires an HTTP(S) endpoint, project ID and API key")


def _configured_guid(value):
    return (isinstance(value, str)
        and re.fullmatch(r"[A-Fa-f0-9]{8}(?:-[A-Fa-f0-9]{4}){3}-[A-Fa-f0-9]{12}", value) is not None
        and UUID(value).int != 0)


@dataclass(frozen=True)
class AgentStepMcp:
    """Restrict an automatic agent task to existing MCP tools."""

    connection_id: str
    tools: Sequence[str]

    def __post_init__(self):
        if not _configured_guid(self.connection_id):
            raise ValueError("Provide a configured MCP connection ID")
        tools = self.tools
        if isinstance(tools, (str, bytes)) or not isinstance(tools, Sequence) or not 1 <= len(tools) <= 32:
            raise ValueError("Provide 1–32 distinct literal MCP tool names")
        tools = tuple(tools)
        if any(not isinstance(tool, str) or not re.fullmatch(r"[A-Za-z0-9_.-]{1,200}", tool) for tool in tools) or len(set(tools)) != len(tools):
            raise ValueError("Provide 1–32 distinct literal MCP tool names")
        object.__setattr__(self, "tools", tools)


class CancellationToken:
    def __init__(self):
        self._event = threading.Event()

    @property
    def cancelled(self):
        return self._event.is_set()

    def raise_if_cancelled(self):
        if self.cancelled:
            raise asyncio.CancelledError("SDK invocation cancelled")

    def wait(self, seconds):
        self._event.wait(seconds)
        self.raise_if_cancelled()


_EventData = typing.TypeVar("_EventData", bound=Mapping[str, object])


class PlaceContextEvent(typing.Generic[_EventData]):
    """The effective JSON object supplied to a job, including undeclared fields."""

    def __init__(self, data: _EventData):
        self.__data = deepcopy(data)

    @property
    def data(self) -> _EventData:
        """Return a defensive copy of the invocation's effective input."""
        return deepcopy(self.__data)


def _is_event_annotation(annotation):
    return annotation is PlaceContextEvent or typing.get_origin(annotation) is PlaceContextEvent


class SdkInvocationContext:
    """Read server-approved saved queries while a connected job is active."""

    def __init__(self, _query, _cancellation):
        self._query = _query
        self._cancellation = _cancellation
        self._finished = threading.Event()

    def _ensure_active(self, cancellation):
        if self._finished.is_set():
            raise RuntimeError("The SDK invocation is no longer active")
        self._cancellation.raise_if_cancelled()
        if cancellation is not None:
            cancellation.raise_if_cancelled()

    def query_data(self, name, parameters=None, *, cancellation=None):
        """Return columns, nullable text rows and truncation for an approved saved query."""
        self._ensure_active(cancellation)
        if not isinstance(name, str) or not name.strip() or len(name) > 200:
            raise ValueError("A saved query name of at most 200 characters is required")
        if parameters is not None:
            if not isinstance(parameters, Mapping):
                raise ValueError("Saved query parameters must be a mapping")
            parameters = dict(parameters)
            if (len(parameters) > 32 or any(
                    not isinstance(key, str) or not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]{0,62}", key)
                    or not self._is_scalar(value) for key, value in parameters.items()
                    ) or len({key.lower() for key in parameters}) != len(parameters)):
                raise ValueError("Supply at most 32 uniquely named scalar saved query parameters")
        self._ensure_active(cancellation)
        try:
            return self._query(name, parameters)
        finally:
            self._ensure_active(cancellation)

    @staticmethod
    def _is_scalar(value):
        if isinstance(value, str):
            return len(value) <= 4096
        if isinstance(value, float):
            return math.isfinite(value)
        return value is None or isinstance(value, (bool, int))

    def _complete(self):
        self._finished.set()


def _require_query_https(endpoint):
    parsed = urlparse(endpoint)
    if parsed.scheme == "https" or parsed.hostname == "localhost":
        return
    try:
        if ip_address(parsed.hostname).is_loopback:
            return
    except ValueError:
        pass
    raise RuntimeError("SDK data queries require HTTPS outside local loopback")


def _query_result(reply):
    if isinstance(reply, dict):
        columns = reply.get("columns")
        rows = reply.get("rows")
        truncated = reply.get("truncated")
        if (isinstance(columns, list) and all(isinstance(column, str) for column in columns)
                and isinstance(rows, list) and all(
                    isinstance(row, list) and len(row) == len(columns)
                    and all(cell is None or isinstance(cell, str) for cell in row)
                    for row in rows)
                and isinstance(truncated, bool)):
            return dict(columns=columns, rows=rows, truncated=truncated)
    raise RuntimeError("Invalid SDK data query result")


def _named_workflow_steps(placements):
    by_key = {}
    for placement in placements:
        _, key, condition, _, else_step, *_ = placement
        if not isinstance(key, str) or not _CODE_KEY.fullmatch(key) or key in by_key:
            raise ValueError("Named workflows require every step to have a unique key and no numeric order")
        if else_step is not None and not (condition or "").strip():
            raise ValueError("else_step requires when")
        by_key[key] = placement
    incoming = dict.fromkeys(by_key, 0)

    def successors(placement):
        return {target for target in (*placement[3:5], placement[7]) if target is not None and target != "$end"}

    for placement in placements:
        for target in successors(placement):
            if target not in by_key:
                raise ValueError(f"Unknown next step: {target}")
            incoming[target] += 1
    ready = [key for key, count in incoming.items() if count == 0]
    if len(ready) != 1:
        raise ValueError("Named workflows require one starting step")
    ordered = []
    while ready:
        ready.sort(reverse=True)
        placement = by_key[ready.pop()]
        ordered.append(placement)
        for target in successors(placement):
            incoming[target] -= 1
            if incoming[target] == 0:
                ready.append(target)
    if len(ordered) != len(placements):
        raise ValueError("Named workflows cannot contain cycles")
    return ordered


class App:
    def __init__(self, package, config=None):
        self.package = package
        self.config = config
        self._placements = []
        self._jobs, self._workflows, self._agents, self._keys = {}, {}, {}, set()
        self._queues = {}

    def queue(self, key, *, workflow, name=None, enabled=False, message_ttl_seconds=86_400,
              receipt_retention_days=30, max_attempts=3, retry_delay_seconds=3, delivery_delay_seconds=0):
        """Declare a durable queue targeting a workflow in this package."""
        if not isinstance(key, str) or not _CODE_KEY.fullmatch(key):
            raise ValueError("Queue keys must start with a letter and contain letters, digits, dots, underscores or hyphens (up to 120 characters)")
        if key in self._queues:
            raise ValueError(f"Duplicate queue: {key}")
        if len(self._queues) >= 100:
            raise ValueError("A package supports up to 100 queues")
        if not isinstance(workflow, str) or not _CODE_KEY.fullmatch(workflow):
            raise ValueError("A queue requires a valid workflow key")
        name = key if name is None else name
        if not isinstance(name, str) or not 1 <= len(name.strip().encode("utf-16-le")) // 2 <= 120:
            raise ValueError("Queue name must contain 1–120 characters")
        name = name.strip()
        if any(queue["name"].casefold() == name.casefold() for queue in self._queues.values()):
            raise ValueError(f"Duplicate queue name: {name}")
        if type(enabled) is not bool:
            raise ValueError("Queue enabled must be a boolean")
        for setting, value, minimum, maximum in (
                ("message_ttl_seconds", message_ttl_seconds, 1, 604_800),
                ("receipt_retention_days", receipt_retention_days, 1, 365),
                ("max_attempts", max_attempts, 1, 10),
                ("retry_delay_seconds", retry_delay_seconds, 1, 86_400),
                ("delivery_delay_seconds", delivery_delay_seconds, 0, 604_800)):
            if type(value) is not int or not minimum <= value <= maximum:
                raise ValueError(f"Queue {setting} must be an integer between {minimum} and {maximum}")
        self._queues[key] = dict(key=key, workflow=workflow, name=name, enabled=enabled,
            messageTtlSeconds=message_ttl_seconds, receiptRetentionDays=receipt_retention_days,
            maxAttempts=max_attempts, retryDelaySeconds=retry_delay_seconds, deliveryDelaySeconds=delivery_delay_seconds)


    def agent_profile(self, key, *, name=None, instructions="", parent=None, children=(),
                      model_connection_id=None, model=None, workflow_access="none", table_access="none",
                      source_access="none", artifact_access="none", workflow_keys=(),
                      mcp_connection_ids=(), source_capabilities=()):
        """Declare a project agent profile, distinct from a workflow agent step."""
        if not isinstance(key, str) or not _CODE_KEY.fullmatch(key):
            raise ValueError("Agent profile keys must start with a letter and contain only letters, digits, dots, "
                "underscores or hyphens (up to 120 characters)")
        if key in self._agents:
            raise ValueError(f"Duplicate agent profile: {key}")
        self._agents[key] = (dict(
            key=key, name=key if name is None else name, instructions=instructions,
            modelConnectionId=model_connection_id, model=model, workflowAccess=workflow_access,
            tableAccess=table_access, sourceAccess=source_access, artifactAccess=artifact_access,
            workflowKeys=tuple(workflow_keys), mcpConnectionIds=tuple(mcp_connection_ids),
            sourceCapabilities=tuple(source_capabilities),
        ), parent, tuple(children))

    def _agent_manifest(self):
        if len(self._agents) > 32:
            raise ValueError("A package supports up to 32 agent profiles")
        parents = {}

        def link(child, parent):
            if child not in self._agents or parent not in self._agents:
                raise ValueError("Agent relationships must reference profiles declared in this package")
            if child in parents and parents[child] != parent:
                raise ValueError(f"Conflicting parents for '{child}'")
            parents[child] = parent

        for key, (_, parent, children) in self._agents.items():
            if parent is not None:
                link(key, parent)
            for child in children:
                link(child, key)
        for key in parents:
            visited = {key}
            while (parent := parents.get(key)) is not None:
                if parent in visited:
                    raise ValueError("Agent parent relationships cannot contain cycles")
                visited.add(parent)
                key = parent

        result = []
        for key, (profile, _, _) in self._agents.items():
            workflows = profile["workflowKeys"]
            if (any(workflow not in self._workflows for workflow in workflows)
                    or len(set(workflows)) != len(workflows)
                    or (workflows and profile["workflowAccess"] == "none")):
                raise ValueError("Assign unique workflows declared in the same package with explicit workflow access")
            result.append(dict(profile, parentKey=parents.get(key), workflowKeys=list(workflows),
                mcpConnectionIds=list(profile["mcpConnectionIds"]), sourceCapabilities=list(profile["sourceCapabilities"])))
        return result

    def _register(self, key, step, fn):
        if key in self._keys:
            raise ValueError(f"Duplicate declaration: {key}")
        self._keys.add(key)
        fn.__placecontext_step__ = step
        return fn

    def job(self, key=None, *, name=None, description=None):
        def decorate(fn):
            job_key = key or fn.__name__
            hints = typing.get_type_hints(fn)
            parameters, defaults = [], {}
            for p in inspect.signature(fn).parameters.values():
                if p.kind not in (p.POSITIONAL_OR_KEYWORD, p.KEYWORD_ONLY):
                    raise ValueError("Jobs require named parameters; variadic and positional-only arguments are unsupported")
                hint = hints.get(p.name)
                if hint in (CancellationToken, SdkInvocationContext) or _is_event_annotation(hint):
                    continue
                kind = {str: "text", int: "integer", float: "number", bool: "checkbox"}.get(hint, "json")
                parameters.append(dict(name=p.name, type=kind, required=p.default is p.empty))
                if p.default is not p.empty:
                    defaults[p.name] = p.default
            self._register(job_key, dict(type="job", job=job_key), fn)
            self._jobs[job_key] = (fn, dict(key=job_key, name=name or job_key, description=description or inspect.getdoc(fn),
                parameters=parameters, defaults=defaults))
            return fn
        return decorate

    def human(self, *, instructions, response_field, response_type="text", key=None):
        return self._loop("humanInput", instructions, response_field, key=key, responseType=response_type, agentProvider="external")

    def agent(self, *, instructions, response_field, key=None, provider="automatic", connection_id=None, model=None,
              agent_id=None, agent_key=None):
        return self._loop("agentInput", instructions, response_field, key=key, agentProvider=provider,
            connectionId=connection_id, model=model, agentId=agent_id, agent_key=agent_key)

    def agent_task(self, *, instructions, response_field, connection_id, model, key=None, agent_id=None, agent_key=None,
                   mcp: AgentStepMcp | None = None):
        if mcp is not None and not isinstance(mcp, AgentStepMcp):
            raise TypeError("mcp must be an AgentStepMcp")
        options = {} if mcp is None else {"mcp": mcp}
        return self._loop("agentTask", instructions, response_field, key=key, agentProvider="automatic",
            connectionId=connection_id, model=model, agentId=agent_id, agent_key=agent_key, **options)

    def sub_workflow(self, child_workflow: str, *, key=None):
        if not isinstance(child_workflow, str) or not _CODE_KEY.fullmatch(child_workflow):
            raise ValueError("Provide a child workflow key declared in this package")

        def decorate(fn):
            return self._register(key or fn.__name__, dict(type="subWorkflow", childWorkflow=child_workflow), fn)
        return decorate

    def _loop(self, kind, instructions, response_field, *, key, agent_key=None, **options):
        if agent_key is not None:
            options["agentKey"] = agent_key

        def decorate(fn):
            return self._register(key or fn.__name__, dict(type=kind, instructions=instructions,
                responseField=response_field, **options), fn)
        return decorate

    def workflow(self, key=None, *, name=None, description=None):
        def decorate(cls):
            if not inspect.isclass(cls):
                raise ValueError("@app.workflow decorates a class")
            workflow_key = key or cls.__name__
            self._register(workflow_key, None, cls)
            self._workflows[workflow_key] = (cls, name or workflow_key, description or inspect.getdoc(cls))
            for value in vars(cls).values():
                fn = value.__func__ if isinstance(value, staticmethod) else value
                placement = getattr(fn, "__placecontext_order__", None)
                if placement is not None:
                    self._placements.append((workflow_key, *placement, fn))
            return cls
        return decorate

    def step(self, order, *, when=None, next_step=None, else_step=None, delay_seconds=None, response_timeout_seconds=None, on_timeout_step=None):
        def decorate(fn):
            if not isinstance(order, str) and (next_step is not None or else_step is not None):
                raise ValueError("Routing requires a named step")
            fn.__placecontext_order__ = (order, when, next_step, else_step, delay_seconds, response_timeout_seconds, on_timeout_step)
            return fn
        return decorate

    def manifest(self):
        if any(p[0] not in self._workflows for p in self._placements):
            raise ValueError("A step references an undeclared workflow")
        workflows = []
        uses_nesting = False
        for key, (_, name, description) in self._workflows.items():
            steps = [p for p in self._placements if p[0] == key]
            named = any(isinstance(p[1], str) for p in steps)
            if named:
                steps = _named_workflow_steps(steps)
            else:
                orders = [p[1] for p in steps]
                if not steps or any(type(order) is not int or order < 1 for order in orders) or len(set(orders)) != len(orders):
                    raise ValueError(f"Workflow '{key}' requires steps with unique positive orders")
                steps.sort(key=lambda p: p[1])
            definitions = []
            for _, step_key, condition, next_step, else_step, delay_seconds, response_timeout_seconds, on_timeout_step, fn in steps:
                if delay_seconds is not None and (
                    type(delay_seconds) is not int or not 1 <= delay_seconds <= 2_147_483_647
                    or not named or condition is not None
                ):
                    raise ValueError("A positive delay_seconds requires a named step without when")
                value = getattr(fn, "__placecontext_step__", None)
                if not isinstance(value, dict):
                    raise ValueError("Steps require a job, human, agent or child workflow declaration")
                definition = dict(value, when=condition)
                if definition["type"] == "subWorkflow":
                    if not named:
                        raise ValueError("Nested workflows require a named step")
                    if definition["childWorkflow"] not in self._workflows:
                        raise ValueError("Each child workflow must be declared in this package")
                    uses_nesting = True
                if "agentKey" in definition and (definition["agentKey"] not in self._agents
                        or definition["agentId"] is not None or definition["agentProvider"] != "automatic"):
                    raise ValueError("agent_key requires an automatic step, an agent profile defined in this package and no agent_id")
                if "mcp" in definition:
                    binding = definition["mcp"]
                    agent_key = definition.get("agentKey")
                    if not named or (agent_key is None and not _configured_guid(definition.get("agentId"))):
                        raise ValueError("MCP restrictions require a named agent task with a configured agent")
                    if agent_key is not None and not any(
                            _configured_guid(connection) and UUID(connection) == UUID(binding.connection_id)
                            for connection in self._agents[agent_key][0]["mcpConnectionIds"]):
                        raise ValueError("The MCP connection must be assigned to the selected agent profile")
                    definition["mcp"] = dict(connectionId=binding.connection_id, tools=list(binding.tools))
                if delay_seconds is not None:
                    definition["delaySeconds"] = delay_seconds
                if response_timeout_seconds is not None or on_timeout_step is not None:
                    kind = definition["type"]
                    accepts_responses = kind == "humanInput" or (kind == "agentInput" and definition.get("agentProvider") == "external")
                    if (
                        type(response_timeout_seconds) is not int or not 1 <= response_timeout_seconds <= 2_147_483_647
                        or not named or on_timeout_step in ("", "$end") or not accepts_responses
                    ):
                        raise ValueError("A positive response timeout and optional named timeout route require a named human or external agent step")
                    definition["responseTimeoutSeconds"] = response_timeout_seconds
                    if on_timeout_step is not None:
                        definition["onTimeoutStep"] = on_timeout_step
                if named:
                    definition.update(key=step_key, nextStep="$end" if next_step is None else next_step)
                    if (condition or "").strip():
                        definition["elseStep"] = "$end" if else_step is None else else_step
                definitions.append(definition)
            workflows.append(dict(key=key, name=name, description=description, steps=definitions))
        version = 1
        if any(isinstance(p[1], str) for p in self._placements):
            version = 2
        if any(p[5] is not None for p in self._placements):
            version = 3
        if any(p[6] is not None for p in self._placements):
            version = 4
        if any("mcp" in step for workflow in workflows for step in workflow["steps"]):
            version = 6
        manifest = dict(version=version, package=self.package, jobs=[d for _, d in self._jobs.values()], workflows=workflows)
        if self._agents:
            manifest.update(version=7, agents=self._agent_manifest())
        if self._queues:
            if any(queue["workflow"] not in self._workflows for queue in self._queues.values()):
                raise ValueError("Each queue must target a workflow declared in this package")
            manifest.update(version=max(manifest["version"], 5),
                queues=[dict(queue) for queue in self._queues.values()])
        if uses_nesting:
            manifest["version"] = 8
        return manifest

    def _request(self, path, payload):
        if self.config is None:
            raise ValueError("Configure the SDK endpoint, project ID and API key first")
        return self._post(self.config.endpoint, self.config.project_id, self.config.api_key, path, payload)

    def invoke_path(self, path, inputs):
        return self._request("code/invoke", dict(package=self.package, path=path, input=inputs))

    def cancel(self, run):
        return self._request("code/cancel", run)

    def get_run(self, run):
        return self._request("code/status", run)

    def sync(self, url=None, project_id=None, api_key=None, *, overwrite=False):
        if url is not None:
            self.config = Config(url, project_id, api_key)
        return self._request(f"code/sync?overwrite={str(overwrite is True).lower()}", self.manifest())

    @staticmethod
    def _post(url, project_id, api_key, path, payload, *, timeout=60):
        parsed = urlparse(url)
        if parsed.scheme not in ("http", "https") or not parsed.netloc or parsed.username or parsed.query or parsed.fragment:
            raise ValueError("Provide an HTTP(S) server URL without credentials, query, or fragment")
        endpoint = f"{url.rstrip('/')}/api/v1/projects/{UUID(str(project_id))}/{path}"
        request = urllib.request.Request(endpoint, json.dumps(payload, allow_nan=False).encode(),
            {"Authorization": f"Bearer {api_key}", "Content-Type": "application/json"}, method="POST")
        with urllib.request.build_opener(_NoRedirect).open(request, timeout=timeout) as response:
            return json.load(response)

    def _invocation_context(self, url, project_id, api_key, lease, cancellation):
        def query_data(name, parameters):
            _require_query_https(url)
            try:
                reply = self._post(url, project_id, api_key, "sdk/data/query",
                    dict(lease, queryName=name, parameters=parameters), timeout=15)
            except HTTPError as error:
                error.close()
                raise RuntimeError("The saved query was unavailable for this SDK invocation") from None
            except (OSError, ValueError):
                raise RuntimeError("The saved query was unavailable for this SDK invocation") from None
            return _query_result(reply)

        return SdkInvocationContext(query_data, cancellation)

    async def invoke(self, key, payload, cancellation=None):
        return await self._invoke(key, payload, cancellation, None)

    async def _invoke(self, key, payload, cancellation, context):
        if not isinstance(payload, dict):
            raise ValueError("Job input must be a JSON object")
        fn, definition = self._jobs[key]
        values = {**definition["defaults"], **payload}
        arguments = {p["name"]: values[p["name"]] for p in definition["parameters"] if p["name"] in values}
        token = cancellation or CancellationToken()
        for name, hint in typing.get_type_hints(fn).items():
            if name == "return":
                continue
            if hint is CancellationToken:
                arguments[name] = token
            elif _is_event_annotation(hint):
                arguments[name] = PlaceContextEvent(values)
            elif hint is SdkInvocationContext:
                if context is None:
                    raise RuntimeError("SDK data queries are only available in a connected invocation")
                arguments[name] = context
        token.raise_if_cancelled()
        inspect.signature(fn).bind(**arguments)
        with contextlib.redirect_stdout(sys.stderr):
            result = fn(**arguments)
            return await result if inspect.isawaitable(result) else result

    def run(self):
        """CLI for metadata sync, a connected worker, or local function invocation."""
        if sys.argv[1:2] and sys.argv[1] in ("invoke-path", "cancel", "status"):
            if len(sys.argv) != (5 if sys.argv[1] == "invoke-path" else 4):
                raise ValueError("Usage: invoke-path URL PROJECT_ID PATH | cancel URL PROJECT_ID | status URL PROJECT_ID; JSON on stdin")
            self.config = Config(sys.argv[2], sys.argv[3], os.environ["PLACECONTEXT_API_KEY"])
            value = json.load(sys.stdin)
            result = self.invoke_path(sys.argv[4], value) if sys.argv[1] == "invoke-path" else self.cancel(value) if sys.argv[1] == "cancel" else self.get_run(value)
            print(json.dumps(result))
            return
        if sys.argv[1:2] == ["sync"]:
            if len(sys.argv) not in (4, 5) or (len(sys.argv) == 5 and sys.argv[4] != "--overwrite"):
                raise ValueError("Usage: sync URL PROJECT_ID [--overwrite]; set PLACECONTEXT_API_KEY")
            print(json.dumps(self.sync(sys.argv[2], sys.argv[3], os.environ["PLACECONTEXT_API_KEY"], overwrite=len(sys.argv) == 5)))
            return
        if sys.argv[1:] == ["manifest"]:
            print(json.dumps(self.manifest(), indent=2))
            return
        if sys.argv[1:2] == ["worker"]:
            if len(sys.argv) not in (4, 5) or (len(sys.argv) == 5 and sys.argv[4] != "--once"):
                raise ValueError("Usage: worker URL PROJECT_ID [--once]; set PLACECONTEXT_API_KEY")
            self.serve(sys.argv[2], sys.argv[3], os.environ["PLACECONTEXT_API_KEY"], once=len(sys.argv) == 5)
            return
        if len(sys.argv) == 3 and sys.argv[1] == "invoke":
            print(json.dumps(asyncio.run(self.invoke(sys.argv[2], json.load(sys.stdin))), allow_nan=False))
            return
        raise ValueError("Usage: manifest | sync URL PROJECT_ID [--overwrite] | worker URL PROJECT_ID [--once] | invoke FUNCTION")

    def serve(self, url=None, project_id=None, api_key=None, *, once=False):
        self.sync(url, project_id, api_key)
        url, project_id, api_key = self.config.endpoint, self.config.project_id, self.config.api_key
        print(f"SDK '{self.package}' connected. Functions execute in this process.", file=sys.stderr)
        while True:
            work = self._post(url, project_id, api_key, "sdk/claim", {"package": self.package}).get("work")
            if work is None:
                time.sleep(1)
                continue
            lease = {"id": work["id"], "lease": work["lease"]}
            stop = threading.Event()
            heartbeat_errors = []
            cancellation = CancellationToken()
            running = []

            context = self._invocation_context(url, project_id, api_key, lease, cancellation)

            def heartbeat():
                try:
                    while not stop.wait(2):
                        self._post(url, project_id, api_key, "sdk/heartbeat", lease)
                except Exception as error:
                    heartbeat_errors.append(error)
                    cancellation._event.set()
                    if running:
                        loop, task = running[0]
                        try:
                            loop.call_soon_threadsafe(task.cancel)
                        except RuntimeError:
                            pass  # The function may already have closed its event loop.
            thread = threading.Thread(target=heartbeat, daemon=True)
            thread.start()
            completed = dict(lease)
            try:
                async def execute():
                    running.append((asyncio.get_running_loop(), asyncio.current_task()))
                    return await self._invoke(work["function"], work["input"], cancellation, context)
                completed["output"] = asyncio.run(execute())
                json.dumps(completed, allow_nan=False)
            except (Exception, asyncio.CancelledError) as error:
                completed = dict(lease, error=str(error)[:4000])
            finally:
                context._complete()
                stop.set()
                thread.join()
            if heartbeat_errors:
                error = heartbeat_errors[0]
                if not isinstance(error, HTTPError) or error.code != 409:
                    raise error
                print(f"SDK invocation cancelled: {work['id']}", file=sys.stderr)
            else:
                try:
                    self._post(url, project_id, api_key, "sdk/complete", completed)
                except HTTPError as error:
                    if error.code != 409:
                        raise
                print(f"SDK finished {work['function']} ({work['id']}).", file=sys.stderr)
            if once:
                return
