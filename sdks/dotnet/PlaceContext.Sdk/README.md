# PlaceContext SDK for .NET

Declare jobs, wire them into named workflow steps, and run the jobs inside your
application. PlaceContext coordinates routing, human and agent decisions, and
durable waits. Job output becomes context for subsequent steps.

## See a workflow run

![PlaceContext walkthrough: a .NET job, workflow editor, review and approval, run output and a project data map](https://raw.githubusercontent.com/bradlnz/placecontext/22d0ff1331cc5fbf978f1043880338114c0ed2e7/docs/images/dotnet-workflow-tour.gif)

[Open the workflow walkthrough](https://github.com/bradlnz/placecontext/blob/22d0ff1331cc5fbf978f1043880338114c0ed2e7/README.md#see-placecontext-in-action) if the image does not display.
The GIF uses .NET; the job and workflow concepts apply to every SDK.

## Install and connect

In a .NET 10 project: `dotnet add package PlaceContext.Sdk --version 0.5.0`.

For the example worker CLI, pass your server URL and project ID as arguments
and set `PLACECONTEXT_API_KEY` in the environment. Keep the key out of source
control. The [worker setup guide](https://github.com/bradlnz/placecontext/tree/main/sdks#run-examples)
covers manifest inspection, sync and worker startup. Choose a server that
supports the manifest version required by the features you use.

## Receive a typed workflow event

Add a `PlaceContextEvent<T>` parameter to a job. The SDK injects the effective input into
`Data` and does not expose the event as a named workflow parameter.

```csharp
[Job("complete"), Step("complete")]
public static OrderResult Complete(PlaceContextEvent<OrderState> order)
	=> new(order.Data.Customer, order.Data.Approved, "complete");

public sealed record OrderResult(string Customer, bool Approved, string Status);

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
public static async Task<LookupResult> Lookup(
	string address, SdkInvocationContext data, CancellationToken cancellationToken)
{
	var result = await data.QueryDataAsync("site-address",
		new Dictionary<string, object?> { ["address"] = address }, cancellationToken);
	return new LookupResult(result.Rows.Count, result.Truncated);
}

public sealed record LookupResult(int RowCount, bool Truncated);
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
	public static PreparedReport Prepare() => new(true);

	public sealed record PreparedReport(bool Ready);
}
```

Inspect the definitions with `app.Manifest()`, then sync to a PlaceContext
server that supports manifest v5 or later. Additional settings include
`ReceiptRetentionDays`, `RetryDelaySeconds` and `DeliveryDelaySeconds`.
Code sync defines queues; it does not submit messages.

### Limit a named agent task to specific MCP tools (source checkout)

On a named `[AgentTask]`, set both `McpConnectionId` and `McpTools`. The task
must select one existing `AgentId` or one code-defined `AgentKey`. The MCP
connection must already be assigned to the agent and enabled in this project.
The restriction narrows tool access; it does not grant access or transmit
credentials. The regular task connection still selects the language model.

```csharp
[Step("lookup")]
[AgentTask("find_report", "Look up the report", "report", ModelConnection, "example-model",
	AgentId = ProjectAgent,
	McpConnectionId = ReportMcpConnection,
	McpTools = ["lookup_report", "read_report_metadata"])]
public static void FindReport() { } // PlaceContext runs the agent task; no worker body runs.
```

Tool names are literal and case-sensitive. This feature requires server manifest
v6, or v7 when the package includes code-defined agents. Upgrade server and
worker replicas before syncing these definitions. It does not apply to
`[AgentInTheLoop]` reviews.

### Run a nested workflow

Register both workflows in the same package. This declaration runs the
automatic `review-details` workflow from the parent; keep human approvals
and external waits in the parent. The marker method is never invoked.

```csharp
[Workflow("orders")]
sealed class Orders
{
	[SubWorkflow("review-details-action", "review-details"), Step("check")]
	public static void Check() { }
}

[Workflow("review-details")]
sealed class ReviewDetails
{
	[Job("prepare-details"), Step("prepare")]
	public static ReviewResult Prepare() => new(true);
}

sealed record ReviewResult(bool CheckedOrder);

// Register both: app.Register<Orders>().Register<ReviewDetails>();
```

The host must support code manifest v8.
