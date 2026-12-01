# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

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
