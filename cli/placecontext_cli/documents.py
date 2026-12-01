import json
import math
import re
from pathlib import Path
from uuid import UUID

import yaml
from yaml.events import AliasEvent

from .api import CliError

MAX_MANIFEST_BYTES = 2_000_000
KEY = re.compile(r"[A-Za-z][A-Za-z0-9_.-]{0,119}\Z")
INVENTORY_API_VERSION = "placecontext.io/v1"
INVENTORY_KIND = "ProjectDefinitionInventory"
OPTIONAL_DEFINITIONS = ("queues", "agents")


class RepositoryLoader(yaml.SafeLoader):
	def compose_node(self, parent, index):
		if self.check_event(AliasEvent):
			raise CliError("YAML aliases are not supported in manifests.")
		return super().compose_node(parent, index)

	def construct_mapping(self, node, deep=False):
		entries = {}
		for key_node, value_node in node.value:
			key = self.construct_object(key_node, deep=deep)
			if type(key) is not str or key in entries:
				raise CliError("YAML mapping keys must be strings and unique.")
			entries[key] = self.construct_object(value_node, deep=deep)
		return entries


def validate_json(value):
	if value is None or type(value) in (str, bool, int):
		return
	if type(value) is float and math.isfinite(value):
		return
	if isinstance(value, list):
		for item in value:
			validate_json(item)
		return
	if isinstance(value, dict):
		for item in value.values():
			validate_json(item)
		return
	raise CliError("Manifest values must be JSON-compatible. Quote dates and use finite numbers.")


def read_manifest(path):
	try:
		with Path(path).open("rb") as stream:
			raw = stream.read(MAX_MANIFEST_BYTES + 1)
		if len(raw) > MAX_MANIFEST_BYTES:
			raise CliError("The YAML manifest exceeds the server's 2 MB request limit.")
		manifest = yaml.load(raw.decode("utf-8"), Loader=RepositoryLoader)
		validate_json(manifest)
	except (UnicodeError, yaml.YAMLError, RecursionError, OSError):
		raise CliError("Could not read a single valid UTF-8 YAML code manifest.") from None
	if isinstance(manifest, dict) and manifest.get("kind") == INVENTORY_KIND:
		raise CliError("A project inventory is for review, not apply. Supply an authored SDK code manifest.")
	validate_shape(manifest, {"version", "package", "jobs", "workflows"}, set(OPTIONAL_DEFINITIONS), "code manifest")
	version = manifest["version"]
	if type(version) is not int or not 1 <= version <= 7:
		raise CliError("The manifest version must be an integer from 1–7.")
	if type(manifest["package"]) is not str or not KEY.fullmatch(manifest["package"]):
		raise CliError("The manifest package must be a valid SDK package key.")
	for label, limit in (("jobs", 200), ("workflows", 100), ("queues", 100), ("agents", 32)):
		rows = manifest.get(label)
		if rows is None and label in OPTIONAL_DEFINITIONS:
			continue
		if not isinstance(rows, list) or len(rows) > limit or any(not isinstance(row, dict) for row in rows):
			raise CliError(f"The manifest {label} must be a list of at most {limit} objects.")
	queues = manifest.get("queues") or []
	agents = manifest.get("agents") or []
	if queues and version < 5:
		raise CliError("Queue definitions require manifest version 5 or later.")
	if bool(agents) != (version == 7):
		raise CliError("Agent definitions are required in manifest version 7 and not supported in earlier versions.")
	for queue in queues:
		validate_shape(queue, {"key", "workflow", "name"}, {
			"enabled", "messageTtlSeconds", "receiptRetentionDays", "maxAttempts", "retryDelaySeconds", "deliveryDelaySeconds",
		}, "queue")
	for agent in agents:
		validate_shape(agent, {"key", "name"}, {
			"instructions", "parentKey", "modelConnectionId", "model", "workflowAccess", "tableAccess", "sourceAccess",
			"artifactAccess", "workflowKeys", "mcpConnectionIds", "sourceCapabilities",
		}, "agent")
	for job in manifest["jobs"]:
		validate_shape(job, {"key", "name", "parameters", "defaults"}, {"description", "retryCount", "retryDelaySeconds"}, "job")
		if not isinstance(job["defaults"], dict) or not isinstance(job["parameters"], list):
			raise CliError("A job requires an object of defaults and a list of parameters.")
		for parameter in job["parameters"]:
			validate_shape(parameter, {"name"}, {"label", "required", "type", "options"}, "job parameter")
	has_mcp = False
	for workflow in manifest["workflows"]:
		validate_shape(workflow, {"key", "name", "steps"}, {"description"}, "workflow")
		steps = workflow["steps"]
		if not isinstance(steps, list) or not 1 <= len(steps) <= 200:
			raise CliError("A workflow requires 1–200 steps.")
		for step in steps:
			validate_shape(step, {"type"}, {
				"job", "instructions", "responseField", "responseType", "agentProvider",
				"connectionId", "model", "agentId", "when", "key", "nextStep", "elseStep",
				"delaySeconds", "responseTimeoutSeconds", "onTimeoutStep", "mcp", "agentKey",
			}, "workflow step")
			for minimum_version, names in (
				(2, ("key", "nextStep", "elseStep")), (3, ("delaySeconds",)),
				(4, ("responseTimeoutSeconds", "onTimeoutStep")), (6, ("mcp",)), (7, ("agentKey",)),
			):
				if version < minimum_version and any(step.get(name) is not None for name in names):
					raise CliError(f"Step fields {', '.join(names)} require manifest version {minimum_version} or later.")
			if step.get("mcp") is not None:
				has_mcp = True
				validate_shape(step["mcp"], {"connectionId", "tools"}, set(), "step MCP restriction")
				binding = step["mcp"]
				project_id(binding["connectionId"])
				tools = binding["tools"]
				if (not isinstance(tools, list) or not 1 <= len(tools) <= 32
					or any(type(tool) is not str or not re.fullmatch(r"[A-Za-z0-9_.-]{1,200}", tool) for tool in tools)
					or len(set(tools)) != len(tools)):
					raise CliError("Step MCP restrictions require 1–32 distinct literal tool names.")
	if version == 6 and not has_mcp:
		raise CliError("Manifest version 6 requires a step MCP restriction.")
	return manifest


def validate_shape(value, required, optional, label):
	if not isinstance(value, dict) or not required <= value.keys() or not value.keys() <= required | optional:
		raise CliError(f"Unexpected or missing fields in a {label}; use the SDK code manifest schema.")


def manifest_body(manifest):
	try:
		output = json.dumps(manifest, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
	except (ValueError, UnicodeError, RecursionError):
		raise CliError("The manifest exceeds supported JSON limits.") from None
	if len(output) > MAX_MANIFEST_BYTES:
		raise CliError("The manifest's JSON exceeds the server's 2 MB request limit.")
	return output


def project_id(value):
	try:
		result = UUID(value)
		if not result.int:
			raise ValueError
		return str(result)
	except (ValueError, TypeError, AttributeError):
		raise CliError("Expected a nonempty project or resource UUID.") from None


def fields(document, required, optional=()):
	output = {}
	if not isinstance(document, dict):
		raise CliError("Invalid project inventory response.")
	for key, kind in (*required, *optional):
		value = document.get(key)
		if value is None and (key, kind) in optional:
			continue
		if type(value) not in (kind if isinstance(kind, tuple) else (kind,)):
			raise CliError("The project inventory does not match the expected schema.")
		if type(value) is float and not math.isfinite(value):
			raise CliError("Invalid number in project inventory.")
		output[key] = value
	return output


def stage_inventory(stage):
	result = fields(stage, (("jobIds", list),), (
		("key", str), ("nextStep", str), ("elseStep", str), ("gateKind", str),
		("delaySeconds", (float, int)), ("actionKind", str), ("referencedWorkflows", list),
		("elseStages", list),
	))
	for key in ("jobIds", "referencedWorkflows"):
		if key in result:
			result[key] = [project_id(value) for value in result[key]]
	if "elseStages" in result:
		result["elseStages"] = [stage_inventory(child) for child in result["elseStages"]]
	return result


def project_inventory(raw, expected_project):
	response = fields(raw, (("apiVersion", str), ("kind", str), ("project", dict), ("jobs", list), ("workflows", list)))
	if (response["apiVersion"], response["kind"]) != (INVENTORY_API_VERSION, INVENTORY_KIND):
		raise CliError("Unsupported project inventory version.")
	response["project"] = fields(response["project"], (("id", str), ("path", str), ("name", str)))
	if project_id(response["project"]["id"]) != expected_project:
		raise CliError("The deployment returned a different project. Nothing was exported.")
	jobs = []
	for entry in response["jobs"]:
		job = fields(entry, (
			("id", str), ("name", str), ("mapSourceKind", str), ("concurrencyLimit", int),
			("allowNetworkEgress", bool), ("allowApiInvocation", bool),
			("retryCount", int), ("retryDelaySeconds", int),
		), (("reduceSourceKind", str),))
		job["id"] = project_id(job["id"])
		jobs.append(job)
	workflows = []
	for entry in response["workflows"]:
		workflow = fields(entry, (("id", str), ("name", str), ("stages", list)))
		workflow["id"] = project_id(workflow["id"])
		workflow["stages"] = [stage_inventory(stage) for stage in workflow["stages"]]
		workflows.append(workflow)
	response["jobs"] = sorted(jobs, key=lambda job: job["id"])
	response["workflows"] = sorted(workflows, key=lambda workflow: workflow["id"])
	return response
