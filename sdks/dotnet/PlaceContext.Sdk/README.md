# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Use the [NuGet package](https://www.nuget.org/packages/PlaceContext.Sdk/) or build the SDK locally.

## Use the whole workflow input

Add an `IFunctionInput` parameter to a job to read the accumulated JSON without declaring
each field. The SDK injects it in local and connected invocations. It never appears in the
authoring form or manifest inputs, and it can coexist with named inputs and saved queries.

```csharp
[Job("complete"), Step("complete")]
public static object Complete(IFunctionInput input)
{
	var order = input.Read<OrderState>() ?? throw new InvalidOperationException("Missing order.");
	return new { order.Customer, order.Approved };
}

public sealed record OrderState(string Customer, bool Approved);
```

`FunctionInput` is the abstract implementation base; use `IFunctionInput` in job signatures.
The payload contains the workflow's starting values and earlier merged outputs, not a separate
history. Supplied top-level fields, including JSON null, override named defaults.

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
