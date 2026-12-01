# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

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
