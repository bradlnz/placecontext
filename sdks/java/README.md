# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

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
