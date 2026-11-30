# PlaceContext SDKs

Declare workflows on classes and actions on their methods. The SDK pushes definitions, input fields, defaults and execution results to your PlaceContext instance. Your application runs the functions; PlaceContext coordinates jobs, workflows and human/agent responses.

## Configuration and class attributes

Every connection requires an explicit **endpoint**, **project ID** and **API key**. There is no default instance. Offline manifest generation and local function invocation do not need a connection.

```csharp
using PlaceContext.Sdk;

var app = new PlaceContextApp("orders", new SdkConfig(
    Endpoint: "https://your-placecontext.example.com",
    ProjectId: projectId,
    ApiKey: apiKey)).Register<Orders>();

await app.SyncAsync();
var run = await app.InvokePathAsync("workflows/order", new { customer = "Ada" });
// Run ServeAsync in your application's background service to receive function calls.
await app.ServeAsync(ct: stoppingToken);

[Workflow("order")]
public class Orders
{
    [Job("prepare"), Step(1)]
    public static object Prepare(string customer = "Ada", int quantity = 2)
        => new { customer, quantity };

    [HumanInTheLoop("approval", "Approve this order?", "approved", ResponseType = "yesNo")]
    [Step(2)]
    public static void Approval() { }

    [Job("complete"), Step(3, When = "eq:approved:true")]
    public static async Task<object> Complete(CancellationToken cancellation, string customer = "Ada", bool approved = false)
    {
        await Task.Delay(100, cancellation);
        return new { customer, approved, status = "complete" };
    }
}
```

The **class attribute's value defines the workflow name/key** (`order`), and therefore the invocation path `workflows/order`. `Name` optionally changes its UI display label. Methods supply action type, order and optional condition. There is no separate step list or workflow method. Orders must be positive and unique within a workflow; reflection/declaration order does not affect execution. Jobs without a step remain independently callable.

`[HumanInTheLoop]`, `[AgentInTheLoop]` and `[AgentTask]` declare platform actions; their method bodies are not executed. Human/agent responses become context for later jobs. External agents wait for a response; automatic agent actions use the configured platform model connection and policies. `[Step(3, When = "eq:approved:true")]` uses the existing platform condition syntax.

.NET accepts static methods or `Register<Orders>(instance)` for application services. Python uses `@app.workflow("order")` on a class and `@app.step(1)` with action decorators on static methods. Java uses `@Workflow("order")` on a class and `@Step(1)` on methods. Native JavaScript and Ruby use class metadata registration (`app.workflow('order', Orders)`) and ordered action declarations on class members, without a compiler or experimental decorators. See [examples](examples).

## Packages

Version 0.1.0 packages are buildable and locally installable. Registry publication is a separate release step; these names are not yet advertised as published.

| Runtime | Package manager / package | Configuration |
| --- | --- | --- |
| .NET 10 | NuGet: `PlaceContext.Sdk` | `new SdkConfig(endpoint, projectId, apiKey)` |
| Python 3.10+ | PyPI/pip/uv: `placecontext` | `App("orders", Config(endpoint, project_id, api_key))` |
| Node 20.3+ | npm/pnpm/yarn: `@placecontext/sdk` | `new App('orders', { endpoint, projectId, apiKey })` |
| Ruby 3.1+ | RubyGems/Bundler: `placecontext` | `App.new('orders', config: Config.new(endpoint:, project_id:, api_key:))` |
| Java 17+ | Maven/Gradle: `io.placecontext:placecontext-sdk` | `new PlaceContextApp("orders", new Config(endpoint, projectId, apiKey))` |

Java uses Gson for JSON; the other packages use runtime libraries. Java input defaults use `@Input(defaultJson="2")`; compile your application with `-parameters` or set `@Input(name="quantity")`. Python, .NET and Java infer common input types. Node and Ruby declare `parameters` and `defaults` explicitly. Defaults prefill the admin UI; required inputs must come from the caller, user or preceding steps. Cancellation parameters are excluded from input fields.

Build all package formats with .NET, uv, npm, RubyGems and Maven installed:

```sh
python3 sdks/pack.py
# DOTNET and MVN may point to specific tool installations.
```

Artifacts and SHA-256 checksums appear under `sdks/dist`. The script never publishes. Java includes binary, sources, Javadoc and a POM in Maven repository layout.

```sh
# Local consumer installation examples
pip install sdks/dist/pypi/placecontext-0.1.0-py3-none-any.whl
npm install ./sdks/dist/npm/placecontext-sdk-0.1.0.tgz
gem install --local sdks/dist/rubygems/placecontext-0.1.0.gem
dotnet add package PlaceContext.Sdk --version 0.1.0 --source /absolute/path/to/sdks/dist/nuget
```

For Java, add the `file:///absolute/path/to/sdks/dist/maven` repository alongside Maven Central (for Gson), then use the dependency in Maven or Gradle:

```xml
<dependency>
  <groupId>io.placecontext</groupId><artifactId>placecontext-sdk</artifactId><version>0.1.0</version>
</dependency>
```

```groovy
implementation 'io.placecontext:placecontext-sdk:0.1.0'
```

## Invoke paths and cancel runs

Sync definitions before invoking. Paths are scoped to the configured project and SDK package and use stable code keys, not UI UUIDs or display labels.

```csharp
var workflow = await app.InvokePathAsync("workflows/order", new { customer = "Ada" });
var job = await app.InvokePathAsync("jobs/prepare", new { quantity = 3 });
var status = await app.GetRunAsync(workflow);
await app.CancelAsync(workflow);
```

| SDK | Start | Status | Cancel |
| --- | --- | --- | --- |
| .NET | `InvokePathAsync(path, input)` | `GetRunAsync(run)` | `CancelAsync(run)` |
| Python | `invoke_path(path, inputs)` | `get_run(run)` | `cancel(run)` |
| Node | `invokePath(path, input)` | `getRun(run)` | `cancel(run)` |
| Ruby | `invoke_path(path, input)` | `get_run(run)` | `cancel(run)` |
| Java | `invokePath(path, input)` | `getRun(run)` | `cancel(run)` |

Calls return a durable reference containing `kind`, `definitionId`, `runId`, `trackingId` and `status`; execution continues independently of the HTTP request. Poll status or inspect results in the admin UI. Keep a connected worker running to execute functions. A workflow cancellation covers pending/running jobs and human/agent waits. Queued submissions are revoked before dispatch; active SDK calls receive a cancellation signal via their heartbeat. Completion after cancellation is rejected.

Cancellation is cooperative within your application:

- .NET: add a `CancellationToken` parameter and pass it to asynchronous operations.
- Python: annotate a parameter with `CancellationToken`; use `raise_if_cancelled()` or `wait(seconds)`. Coroutine tasks are also cancelled.
- Node: receive `{ signal }` as the function's second argument and pass it to cancellable operations.
- Ruby: accept the `cancellation:` keyword and use `check!` or `wait(seconds)`.
- Java: accept `CancellationToken`, check `throwIfCancellationRequested()`, and handle thread interruption.

The platform cannot forcibly terminate arbitrary code in your process. Bound blocking operations and honor cancellation. Node jobs must yield to the event loop for heartbeats; CPU-heavy work belongs in application worker threads.

## Run examples

Set `PLACECONTEXT_API_KEY` in the application's secret environment, matching the instance management key (`PlaceContext:Api:Key`). This key has management privileges. Use HTTPS outside local development. `PROJECT_ID` identifies an existing project.

```sh
dotnet run --project sdks/examples/dotnet -- worker http://localhost:7700 "$PROJECT_ID"
PYTHONPATH=sdks/python python3 sdks/examples/orders.py worker http://localhost:7700 "$PROJECT_ID"
node sdks/examples/orders.mjs worker http://localhost:7700 "$PROJECT_ID"
ruby sdks/examples/orders.rb worker http://localhost:7700 "$PROJECT_ID"
# Java: compile examples against the SDK jar and Gson with javac -parameters,
# then run java -cp "$JAVA_SDK_CLASSPATH" Orders worker URL PROJECT_ID.
```

Each worker syncs definitions then handles one function at a time. Run more instances for concurrency. Start workers explicitly in application lifecycle code. The order example has an external-agent text review and a Yes/No human approval; `cancellation` waits until cancelled or its timer ends.

CLI commands also include `manifest`, `sync URL PROJECT_ID [--overwrite]`, `worker URL PROJECT_ID [--once]`, and local-only `invoke FUNCTION` (JSON stdin). `invoke-path URL PROJECT_ID PATH` accepts JSON input; `status URL PROJECT_ID` and `cancel URL PROJECT_ID` accept the returned reference on stdin.

## Ownership and transport

Code is authoritative. Sync preserves IDs by project + package + kind + key and reports created/updated/unchanged. UI edits/deletions cause HTTP 409; review changes and explicitly sync with `--overwrite`. Worker startup never silently overwrites them. Path invocation also refuses a definition changed outside sync. Omitted definitions are retained; renaming a key creates a separate record.

The SDK uses outbound authenticated HTTP requests; it needs no inbound port. It sends metadata and invocation data, leaving source code, dependencies and application secrets in your process. JSON inputs/results are encrypted at rest. Functions return JSON-compatible values; logs stay in your application's logs.

Workers heartbeat every two seconds, with a 45-second lease. Cancelled, expired or superseded leases cannot complete work. Identical completion acknowledgements are idempotent. Expired work is not automatically redelivered because a disconnected function may already have produced side effects. Explicit retries require idempotent application behavior. Transport failures stop the worker so its supervisor can restart it.

The initial workflow model supports sequential jobs and human/agent actions with conditions. Python supports sync functions/coroutines, .NET sync methods/Tasks, Node promises, Ruby callables and Java values/CompletionStage results.

## Verification

```sh
dotnet build sdks/examples/dotnet
# Build sdks/java with Maven first, or set GSON_JAR to the Gson jar.
# The test compiles Java examples; DOTNET can select a .NET installation.
python3 sdks/tests/smoke.py
dotnet test tests/PlaceContext.Application.Tests --filter 'FullyQualifiedName~CodeManifestTests|FullyQualifiedName~CodePathTests'
dotnet test tests/PlaceContext.Host.Tests --filter FullyQualifiedName~CodeSyncApiTests
# Set PLACECONTEXT_TEST_POSTGRES; integration tests use an isolated disposable schema.
dotnet test tests/PlaceContext.Infrastructure.Tests --filter FullyQualifiedName~CodeSyncTests
```
