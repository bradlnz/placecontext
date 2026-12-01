# Read project data from a connected SDK job

A connected SDK job can read a named, approved query through its invocation context. The server runs it against the job's own managed
project database. The function cannot supply SQL, choose a project or
connection, or retrieve a database password. This is read-only; external
databases, platform tables, and writes are not supported.

## Approve a query on the server

1. Save and review the query in the project's SQL Studio. Use bound parameters
   such as `@address` for values. Do not construct SQL from input. For example:

   ```sql
   SELECT address, zone FROM sites WHERE address = @address
   ```

2. Accredited deployment operators can use the **management API** endpoint
   `GET /api/v1/projects/{projectId}/sdk/data/saved-query-revisions` to get the
   saved query's `id`, `name`, and `sqlSha256`. This endpoint returns no query
   text or results. It requires `jobs.run`, `jobs.edit`, and `data.read`.
3. Add exactly that saved query ID and SHA-256 to the deployment's
   `PlaceContext:SdkData:Grants` array for the intended SDK package and function.
   Example configuration schema:

   ```json
   {
     "PlaceContext": {
       "SdkData": {
         "Grants": [
           {
             "ProjectId": "70000000-0000-0000-0000-000000000001",
             "Package": "feasibility",
             "Function": "prepare",
             "SavedQueryId": "70000000-0000-0000-0000-000000000002",
             "SqlSha256": "<fingerprint of the reviewed saved SQL>"
           }
         ]
       }
     }
   }
   ```

All reads are off by default. Editing the SQL or deleting and re-creating the
query invalidates its grant until the operator reviews and updates the binding.

## Read it from the worker

Add the context and optional cancellation token to the job signature. Neither
is a workflow input.

```csharp
using PlaceContext.Sdk;

[Job("prepare")]
public static Task<SdkDataQueryResult> Prepare(
    string address, SdkInvocationContext data, CancellationToken cancellationToken) =>
    data.QueryDataAsync("site-address",
        new Dictionary<string, object?> { ["address"] = address }, cancellationToken);
```

| SDK | Job callback API and example |
| --- | --- |
| [.NET](../sdks/dotnet/PlaceContext.Sdk/README.md) | Inject `SdkInvocationContext` and call `QueryDataAsync`. |
| [Ruby](../sdks/ruby/README.md) | Accept the `invocation_context:` keyword and call `query_data`. |
| [Python](../sdks/python/README.md) | Annotate a parameter with `SdkInvocationContext` and call `query_data`. |
| [Node.js / TypeScript](../sdks/node/README.md) | Use `queryData` from the callback context. |
| [Java](../sdks/java/README.md) | Inject `SdkInvocationContext` and call `queryData`. |
| [Rust](../sdks/rust/README.md) | Register a contextual job and call `query_data`. |

The context is provided only to connected workers and is valid only during that
function invocation. It is not a workflow input and isn't available for offline
invocation.

The handler uses the active invocation lease and requires the original,
authenticated project member to have both `jobs.run` and `data.read`. It
checks current membership and permissions on each query, including before
returning a result. Plain management-key invocations, system or anonymous
initiators, and jobs without a recorded owner are not granted data access.
Launch the workflow as an entitled user rather than with the worker's key.
The worker keeps its existing management transport credential private to the
SDK context; functions run in your application's process, not an operating
system security sandbox.

Parameters can be strings, numbers, booleans, and null. Cast placeholders in
saved SQL when you need a particular database type. Results contain column
names, nullable text cells, and a `Truncated` flag. The server limits queries
to 10 seconds, 500 rows, 128 columns, and 262,144 text characters. The worker
requires HTTPS for reads outside loopback.

Upgrade the server (including the database migration) before deploying the
updated SDK worker. Earlier servers and existing invocations do not
provide this capability.
