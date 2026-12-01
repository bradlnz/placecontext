# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

## Read the complete job input

Add a `PlaceContextEvent<T>` parameter alongside any named parameters. It works
in local invocations and connected workers without adding a workflow input.
`data()` binds the complete input to your type. Incoming top-level values,
including explicit JSON nulls, override job defaults. Use
`PlaceContextEvent<JsonObject>` for a defensive copy of the raw JSON.

```java
import io.placecontext.sdk.*;

public class OrderJobs {
	public record Order(String status, String orderId) { }

	@Job("inspect")
	public static Order inspect(@Input(name = "status", defaultJson = "\"pending\"") String status,
		PlaceContextEvent<Order> event) {
		return event.data();
	}
}
```

Register `OrderJobs.class` in your app. Ordinary named parameters still bind
as before. Use `SdkInvocationContext` separately for connected saved queries.

## Define agents in code

Register annotated profile classes to emit SDK manifest v7 with a compatible PlaceContext server. A profile is separate from an agent step. Add `agentKey = "reviewer"` to an automatic `@AgentInTheLoop` or `@AgentTask` to refer to it in a workflow.

```java
import io.placecontext.sdk.*;

public class ReviewApp {
	@Agent(value = "reviewer", instructions = "Review the findings.")
	@ChildAgent("researcher")
	static class Reviewer { }

	@Agent("researcher")
	static class Researcher { }

	public static void main(String[] args) throws Exception {
		new PlaceContextApp("review-app")
			.register(Reviewer.class).register(Researcher.class).run(args);
	}
}
```

Use `manifest` to inspect the definitions, or `sync` to register them with the platform. Declare the same relationship from the child with `@ParentAgent("reviewer")` if you prefer. To allow workflows declared in this package, set `workflowAccess = "run"` and list their keys in `workflowKeys`. Relationships do not grant or inherit access.

## Read project data from a connected job

Add an `SdkInvocationContext` parameter to an annotated job to read a named,
server-approved query. The context is injected by the connected worker, is not
a workflow input, and expires when that invocation ends. It does not accept raw
SQL or allow the job to select another project or connection.

```java
import io.placecontext.sdk.*;
import java.io.IOException;
import java.util.Map;

public class FeasibilityJobs {
	@Job("prepare")
	public static SdkDataQueryResult prepare(String address, SdkInvocationContext data)
		throws IOException, InterruptedException {
		return data.queryData("site-address", Map.of("address", address));
	}
}
```

Compile with `-parameters` (or annotate the input with `@Input(name = "address")`).
Register `FeasibilityJobs.class` in your app. See the
[saved-query setup guide](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md)
for operator approval and required permissions. Start the workflow as an entitled
project member, not with the worker's key. Reads require HTTPS outside local
loopback and a server that supports this endpoint.

## Define a workflow queue in code

A queue targets a workflow key declared in the same package. Register the
annotated class as usual; the worker sync publishes the definition to the
platform. Queues are disabled by default. Use `enabled = true` only when the
queue should accept work. This requires a server that supports SDK manifest v5
or later.

```java
import io.placecontext.sdk.*;

@Workflow("orders")
@WorkflowQueue(value = "order-inbox", workflow = "orders", messageTtlSeconds = 3_600,
	receiptRetentionDays = 14, maxAttempts = 3, retryDelaySeconds = 10, deliveryDelaySeconds = 5)
public class Orders {
	@Job("receive")
	@Step(1)
	public static String receive(String orderId) { return orderId; }
}
```

Compile with `-parameters` and register with `new PlaceContextApp("orders").register(Orders.class)`.
Use additional `@WorkflowQueue` annotations for multiple queues.
