# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

## Read the function event

Annotate a job parameter with `PlaceContextEvent[T]` to read the complete JSON object,
including fields not declared as job parameters. Named parameters still work
normally. The SDK injects the wrapper in both local and connected invocations;
it is not a workflow parameter.

```python
from typing import TypedDict

from placecontext import App, PlaceContextEvent

class ReportInput(TypedDict, total=False):
    details: dict[str, str]


app = App("feasibility")

@app.job("summarise")
def summarise(event: PlaceContextEvent[ReportInput], region: str = "Queensland"):
    return {"region": region, "details": event.data.get("details")}

if __name__ == "__main__":
    app.run()
```

For example, pipe `{"details":{"address":"12 Main Street"}}` to
`python feasibility.py invoke summarise`. Input values override defaults at
the top level, including explicit `null`. Each read of `.data` returns a copy. The type
argument describes a JSON-shaped mapping for static typing; it does not perform
runtime validation or construct a model. Use `PlaceContextEvent[dict[str, object]]`
for unstructured input.

## Define project agents

Declare profiles separately from the workflow steps that use them. This example needs a
PlaceContext server that accepts SDK manifest v7. Run it as `python reports.py manifest`
to inspect the declarations locally without connecting.

```python
from placecontext import App

app = App("reports")
app.agent_profile("reviewer", children=("researcher",))
app.agent_profile("researcher", workflow_access="run", workflow_keys=("reports",))

@app.workflow("reports")
class Reports:
    @app.step("research")
    @app.agent(instructions="Find relevant reports.", response_field="report", agent_key="researcher")
    def research():
        pass

if __name__ == "__main__":
    app.run()
```

Use `parent="reviewer"` on the child as an alternative to `children` on the parent.
The relationship does not grant either agent access to the other's tools or data.
To execute an automatic step, configure a model connection and model on the server or
provide the existing project connection ID and model when declaring the profile.

## Read approved project data from a connected job

Use an annotated `SdkInvocationContext` parameter to request a named saved query
against the invocation's own managed project database. It is injected by the worker,
not supplied by workflow inputs, and is unavailable in local `invoke` mode.

```python
from placecontext import App, CancellationToken, SdkInvocationContext

app = App("feasibility")

@app.job("prepare")
def prepare(address: str, data: SdkInvocationContext, cancellation: CancellationToken):
    return data.query_data("site-address", {"address": address}, cancellation=cancellation)

if __name__ == "__main__":
    app.run()
```

The result is a dictionary with `columns`, `rows` (strings or `None`), and
`truncated`. The query API is synchronous; cancellation is checked before
sending and before returning results. Pass scalar parameters, not SQL.
An operator must [approve the saved query revision](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md)
for the job's package and function. The original user must have job-run and data-read
permissions. HTTPS is required outside local loopback.

## Define a workflow queue

Declare the queue and its target workflow in the same package. The queue is
disabled unless you explicitly pass `enabled=True`. Sync this application with
a PlaceContext server that accepts SDK manifest v5 or newer to register both.

```python
from placecontext import App

app = App("feasibility")
app.queue("site-reviews", workflow="review", message_ttl_seconds=3600, max_attempts=4)

@app.workflow("review")
class Review:
    @app.step("prepare")
    @app.job("prepare")
    def prepare(address: str):
        return {"address": address}

if __name__ == "__main__":
    app.run()
```

Run `python feasibility.py manifest` to inspect the definition without connecting.
Options also include `name`, `receipt_retention_days`, `retry_delay_seconds`,
and `delivery_delay_seconds`. Queue definitions don't enqueue messages.
