# PlaceContext SDK for Java

Declare jobs, wire them into named workflow steps, and run the jobs inside your
application. PlaceContext coordinates routing, human and agent decisions, and
durable waits. Job output becomes context for subsequent steps.

## See a workflow run

![PlaceContext walkthrough: a .NET job, workflow editor, review and approval, run output and a project data map](https://raw.githubusercontent.com/bradlnz/placecontext/22d0ff1331cc5fbf978f1043880338114c0ed2e7/docs/images/dotnet-workflow-tour.gif)

[Open the workflow walkthrough](https://github.com/bradlnz/placecontext/blob/22d0ff1331cc5fbf978f1043880338114c0ed2e7/README.md#see-placecontext-in-action) if the image does not display.
The GIF uses .NET; the job and workflow concepts apply to every SDK.

## Install and connect

For Java 17+, use the [local Maven or Gradle setup](https://github.com/bradlnz/placecontext/tree/main/sdks#packages) for `io.placecontext:placecontext-sdk:0.3.0`. A Maven Central release has not been verified.

For the example worker CLI, pass your server URL and project ID as arguments
and set `PLACECONTEXT_API_KEY` in the environment. Keep the key out of source
control. The [worker setup guide](https://github.com/bradlnz/placecontext/tree/main/sdks#run-examples)
covers manifest inspection, sync and worker startup. Choose a server that
supports the manifest version required by the features you use.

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
	public static Order inspect(PlaceContextEvent<Order> event) {
		return event.data();
	}
}
```

Register `OrderJobs.class` in your app. Ordinary named parameters still bind
as before. Use `SdkInvocationContext` separately for connected saved queries.

`@Input(defaultJson = ...)` takes a JSON value, not plain text. A string
default needs JSON quote characters inside the Java string literal (for example,
`defaultJson = "\"pending\""`). The SDK parses the JSON once; the handler sees
`pending`, without quotes or backslashes. Leave out the default when it is not
needed. Numbers, booleans and objects use the same JSON field.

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

## Restrict the MCP tools for one automatic agent task

Add a literal tool allowlist on a named `@AgentTask`:

```java
@Step(key = "lookup")
@AgentTask(value = "lookup", instructions = "Read the record.", responseField = "record",
	connectionId = MODEL_ID, model = "configured-model", agentId = AGENT_ID,
	mcp = @McpBinding(connectionId = MCP_ID, tools = {"record_lookup"}))
public static void lookup() { }
```

Replace the constants with UUIDs configured in the project. The model
connection and the MCP connection are separate. The MCP connection and tools
must already be granted to the selected agent. This step can narrow access but
cannot grant it. Use a server that accepts manifest v6 (or v7 for code-defined agents).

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

## Define a workflow queue in code (source checkout)

This declaration is newer than the 0.3.0 release source.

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
