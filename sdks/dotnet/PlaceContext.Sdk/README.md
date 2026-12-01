# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Use the [NuGet package](https://www.nuget.org/packages/PlaceContext.Sdk/) or build the SDK locally.

## Receive a typed workflow event

Add a `PlaceContextEvent<T>` parameter to a job. The SDK injects the effective input into
`Data` and does not expose the event as a named workflow parameter.

```csharp
[Job("complete"), Step("complete")]
public static object Complete(PlaceContextEvent<OrderState> order)
	=> new { order.Data.Customer, order.Data.Approved };

public sealed record OrderState(string Customer, bool Approved);
```

Use `PlaceContextEvent<JsonElement>` for the complete raw JSON input. The payload includes the
starting data and merged earlier outputs, not a separate history of each step. Supplied top-level
fields, including JSON null, override named job defaults. Named parameters, cancellation and
saved-query context still work. Return `Task<T>` or `ValueTask<T>` from handlers that await I/O;
synchronous handlers can continue to return a value directly.

## What's new in 0.3.0

- Named-step delays and agent-response deadlines require server support for SDK manifests v3 and v4, respectively.
- Code-managed project agents and stable workflow agent keys require manifest v7. Relationships do not inherit permissions.
- [Approved project data reads](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md) require the updated server and database migration, a saved query explicitly approved by fingerprint for the function, and a live invocation started by a member with the required permissions. Queries are read-only and do not accept raw SQL from the worker.

Existing numbered workflows and v2 named routes still use their established manifest versions when none of the new features are declared.

### Query approved project data in a connected job

Register the class containing this method in your worker. Have a project member
with `jobs.run` and `data.read` start the run after an operator approves the saved
query revision for this job. Runs started only with the management API key cannot read project data.

```csharp
[Job("lookup")]
public static Task<SdkDataQueryResult> Lookup(
	string address, SdkInvocationContext data, CancellationToken cancellationToken) =>
	data.QueryDataAsync("site-address",
		new Dictionary<string, object?> { ["address"] = address }, cancellationToken);
```

### Define a workflow queue in code

Attach one or more `[Queue]` attributes to a workflow class and register the
class. Queue keys are stable within the package. Queues start disabled unless
you set `Enabled = true`.

```csharp
var app = new PlaceContextApp("reports").Register<Reports>();

[Workflow("report")]
[Queue("intake", Name = "Report intake", MessageTtlSeconds = 3600, MaxAttempts = 4)]
sealed class Reports
{
	[Job("prepare"), Step("prepare")]
	public static object Prepare() => new { ready = true };
}
```

Inspect the definitions with `app.Manifest()`, then sync to a PlaceContext
server that supports manifest v5 or later. Additional settings include
`ReceiptRetentionDays`, `RetryDelaySeconds` and `DeliveryDelaySeconds`.
Code sync defines queues; it does not submit messages.
