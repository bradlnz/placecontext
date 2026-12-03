# PlaceContext SDKs

Declare workflows on classes and actions on their methods. The SDK pushes definitions, input fields, defaults and execution results to your PlaceContext instance. Your application runs the functions; PlaceContext coordinates jobs, workflows and human/agent responses.

## Receive a PlaceContext event

A job can receive a `PlaceContextEvent` carrying the entire effective input. It includes
the starting payload and earlier merged workflow outputs, not a separate history of each step.
Declared defaults fill absent top-level fields; supplied values, including explicit null,
take precedence.

| SDK | Receive the event |
| --- | --- |
| [.NET](dotnet/PlaceContext.Sdk/README.md#receive-a-typed-workflow-event) | Declare `PlaceContextEvent<OrderState> input`; use `input.Data` |
| [Java](java/README.md) | Declare `PlaceContextEvent<OrderState> input`; use `input.data()` |
| [Python](python/README.md) | Annotate `input: PlaceContextEvent[OrderState]`; use `input.data` |
| [Ruby](ruby/README.md) | Request the `event:` keyword; use `event.data` |
| [Node.js](node/README.md) | Set job option `{ input: 'event' }`; use `event.data` |
| [Rust](rust/README.md) | Use `register_event_job` with `PlaceContextEvent<OrderState>`; use `event.data` |

The event is included in the .NET and Ruby 0.4.0, Python, Node.js and Java 0.3.0,
and Rust 0.2.0 SDK source. See [Packages](#packages) for registry availability.

The SDK binds the event in local and connected invocations. It does not add form fields,
change the worker protocol or grant data-access permissions. Existing named inputs and
raw-payload handlers keep working. Use the SDK's native asynchronous handler support for
I/O, for example .NET `Task<T>` or `ValueTask<T>`, Java `CompletionStage<T>`, Python
`async def`, Node.js `async` functions, or Rust async closures.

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
	[Job("prepare"), Step("prepare", NextStep = "approval")]
	public static PreparedOrder Prepare(string customer = "Ada", int quantity = 2)
		=> new(customer, quantity);

	[HumanInTheLoop("approval", "Approve this order?", "approved", ResponseType = "yesNo")]
	[Step("approval", NextStep = "complete")]
	public static void Approval() { }

	[Job("complete"), Step("complete", When = "eq:approved:true", NextStep = "$end", ElseStep = "decline")]
	public static OrderResult Complete(string customer = "Ada", bool approved = false)
		=> new(customer, approved, "complete");

	[Job("decline"), Step("decline", NextStep = "$end")]
	public static OrderResult Decline(string customer = "Ada")
		=> new(customer, false, "declined");

	public sealed record PreparedOrder(string Customer, int Quantity);
	public sealed record OrderResult(string Customer, bool Approved, string Status);
}
```

The workflow class sets the invocation key (`workflows/order`). Each named step declares a unique string key and the next step. `When` is evaluated against workflow context **before** the action runs. If it is true, the action runs and follows `NextStep` after success. If it is false, the action is skipped and follows `ElseStep`. `ElseStep` is not an error handler. In the example, approval completes the order and skips `decline`, while rejection skips `complete` and runs `decline`.

### Named steps across SDKs

| SDK | Step declaration |
| --- | --- |
| .NET | `[Step("complete", When = "eq:approved:true", NextStep = "$end", ElseStep = "decline")]` |
| Python | `@app.step("complete", when="eq:approved:true", next_step="$end", else_step="decline")` |
| Node.js | Action options: `{ stepKey: 'complete', when: 'eq:approved:true', nextStep: '$end', elseStep: 'decline' }` |
| Ruby | Action options: `step_key: 'complete', when_condition: 'eq:approved:true', next_step: '$end', else_step: 'decline'` |
| Java | `@Step(key="complete", when="eq:approved:true", nextStep="$end", elseStep="decline")` |

For new Java workflows use `@Step(key = "prepare", nextStep = "review")`. Numeric `@Step(1)` is a legacy order, not the next-step target.

Targets are case-sensitive step keys in the same workflow, not job keys or UI labels. Use `$end` to finish. A named step without a next target ends on success; a skipped named step without an else target also ends. The graph must have one entry, inferred from incoming routes, and no cycles. Declaration or reflection order does not control named execution. A workflow uses either named steps or numbered steps; both styles can coexist in one app. Numbered steps still run in ascending order and preserve existing conditional-skip behavior.

Packages with named workflows send manifest version 2. Upgrade every PlaceContext API instance and workflow executor before syncing them. Older servers reject version 2, and older executors cannot load saved named steps. Before rolling back to an older server, drain active runs and remove the named workflow definitions or explicitly sync verified version 1 replacements. Apps with only numbered workflows continue to send version 1.

`[HumanInTheLoop]`, `[AgentInTheLoop]` and `[AgentTask]` declare platform actions; their method bodies are not executed. Human and agent responses become context for later steps. Jobs without a workflow step remain independently callable. See the runnable [examples](examples).

### Nest workflows in code

Declare the parent and child in the same SDK app. A named sub-workflow step
references the child's stable workflow key, not its display name or portal ID.
PlaceContext runs the child using the same runner as the portal and merges its
output into the parent context. Use a child for automatic work; keep delays and
human or external-agent input in the parent. Depth is limited to eight workflows
and cycles are rejected.

Only apps that declare a nested step emit manifest v8. Upgrade the PlaceContext
server and workflow executors to builds supporting manifest v8 before syncing.
The SDK support is for sequential child calls with named routing, not the
portal's parallel-if action.

See the examples for [.NET](dotnet/PlaceContext.Sdk/README.md), [Java](java/README.md),
[Node.js](node/README.md), [Python](python/README.md), [Ruby](ruby/README.md) and
[Rust](rust/README.md).

### Delay before a named step

Attach a delay to the step that should start later, not to the step that dispatches it. The server persists the run's wake time and resumes the same run; the SDK worker does not sleep or hold a slot.

| SDK | Delay example |
| --- | --- |
| .NET | `[Step("settle", DelaySeconds = 300, NextStep = "report")]` |
| Python | `@app.step("settle", delay_seconds=300, next_step="report")` |
| Node.js | Action options: `{ stepKey: 'settle', delaySeconds: 300, nextStep: 'report' }` |
| Ruby | Action options: `step_key: 'settle', delay_seconds: 300, next_step: 'report'` |
| Java | `@Step(key="settle", delaySeconds=300, nextStep="report")` |

Use a positive whole number of seconds. A step cannot have both a delay and a `When` condition. Apply the condition to a preceding step and route to the delayed step only on the desired branch. A delay is **not** a job execution timeout or a deadline for an agent or a human to respond.

Apps declaring a delay send manifest version 3 and require a compatible PlaceContext server. Apps without delays still send version 1 or 2.

### Deadlines for human or external-agent responses

Use a positive response timeout on a named human or external-agent step. The clock starts when the run first requests input, not while the worker prepares the question or waits before the step. The first valid response accepted before the deadline takes `NextStep`; late or duplicate replies are rejected. If no response is accepted, the run fails without assuming approval unless `OnTimeoutStep` names a later fallback. An expired response does not populate the response field.

| SDK | Response deadline example |
| --- | --- |
| .NET | `[Step("review", NextStep = "publish", ResponseTimeoutSeconds = 900, OnTimeoutStep = "escalate")]` |
| Python | `@app.step("review", next_step="publish", response_timeout_seconds=900, on_timeout_step="escalate")` |
| Node.js | Action options: `{ stepKey: 'review', nextStep: 'publish', responseTimeoutSeconds: 900, onTimeoutStep: 'escalate' }` |
| Ruby | Action options: `step_key: 'review', next_step: 'publish', response_timeout_seconds: 900, on_timeout_step: 'escalate'` |
| Java | `@Step(key="review", nextStep="publish", responseTimeoutSeconds=900, onTimeoutStep="escalate")` |
| Rust (source checkout) | `step.response_timeout_seconds(900).on_timeout_step("escalate")` |

Jev and automatic agent execution do not wait for an external response and cannot use this option. The deadline is separate from a job's active execution timeout and can coexist with a pre-step delay.

Apps declaring response deadlines send manifest version 4. Upgrade all API replicas and workflow executors before syncing these apps; drain timed runs before rolling back. Apps without deadlines still send versions 1–3 as appropriate.
## Define workflow queues in code

All six SDKs emit the same queue contract. Use the versions listed in [Packages](#packages)
for these examples. Target a workflow by its stable code key and
sync the package with a server supporting manifest v5 or later and a credential that can
manage workflow queues. Queues start disabled unless explicitly enabled. Message TTL is
the time the message may wait for dispatch, not the workflow's run deadline.

| SDK | Queue declaration |
| --- | --- |
| [.NET](dotnet/PlaceContext.Sdk/README.md) | `[Queue("orders-inbox")]` on the workflow class |
| [Ruby](ruby/README.md) | `app.queue("orders-inbox", workflow: "orders")` |
| [Python](python/README.md) | `app.queue("orders-inbox", workflow="orders")` |
| [Node.js](node/README.md) | `app.queue("orders-inbox", { workflow: "orders" })` |
| [Java](java/README.md) | `@WorkflowQueue(value="orders-inbox", workflow="orders")` |
| [Rust](rust/README.md) | `app.register_queue(Queue::new("orders-inbox", "orders"))?` |

Default policy: 24-hour message TTL, 30-day receipt retention, three total attempts,
three-second retry delay, and zero delivery delay. Sync does not enqueue a message.
The [queue parity test](tests/queue_manifest_parity.py) compares the manifests emitted by all six SDKs.

### Restrict an automatic agent task to one MCP connection

A named automatic agent task can narrow its configured project agent to one enabled MCP connection and a literal allowlist. Configure the connection and assign it to the agent in PlaceContext first. The step cannot grant access, change the connection endpoint, or supply credentials.

```ruby
REPORT_LOOKUP = app.agent_task('report_lookup',
  instructions: 'Look up the report metadata',
  response_field: 'report',
  agent_id: ENV.fetch('REPORT_AGENT_ID'),
  connection_id: ENV.fetch('MODEL_CONNECTION_ID'),
  model: ENV.fetch('REPORT_AGENT_MODEL'),
  step_key: 'lookup',
  mcp: {
    connection_id: ENV.fetch('REPORT_MCP_CONNECTION_ID'),
    tools: ['report_lookup']
  })
```

`connection_id` on the task selects its model connection; `mcp[:connection_id]` is the separate MCP connection ID. Restricted tasks send manifest v6; upgrade all PlaceContext server and worker replicas before syncing these workflows. This is not a direct deterministic MCP invocation or a capability for Jev or human input steps.

The Ruby example above already works in the published Ruby SDK. For other
languages, use the source-checkout guides until versions with this feature are
published: [.NET](dotnet/PlaceContext.Sdk/README.md),
[Java](java/README.md), [Python](python/README.md),
[Node.js](node/README.md), and [Rust](rust/README.md). The payload narrows access
to the listed tools; the server still validates which connection and tools the
project and selected agent may use.

## Declare project agents as code

Declare shared project agents with stable keys, even when display names change. A parent or child declaration describes the same relationship from either side. The relationship controls the approval hierarchy; it does not inherit model settings, tool access, or data permissions.

The public .NET and Ruby packages support agent definitions starting at version 0.3.0. Python, Node.js, Java and Rust examples describe the current source tree; check the package's published version before using them.

```csharp
[Agent("reviewer", Name = "Feasibility reviewer", Instructions = "Review report findings")]
[ChildAgent("worker")]
sealed class Reviewer { }

[Agent("worker", Name = "Feasibility worker")]
[ParentAgent("reviewer")]
sealed class Worker { }

var manifestApp = new PlaceContextApp("feasibility")
    .Register<Reviewer>().Register<Worker>();
await manifestApp.SyncAsync();
```

Ruby uses the same manifest:

```ruby
app.agent_profile('reviewer', name: 'Feasibility reviewer', children: ['worker'])
app.agent_profile('worker', name: 'Feasibility worker', parent: 'reviewer')
app.sync
```

| SDK | Declare profiles and relationships | Select a profile on an automatic step |
| --- | --- | --- |
| [.NET](dotnet/PlaceContext.Sdk/README.md) | `[Agent]`, `[ParentAgent]`, `[ChildAgent]` | `AgentKey = "worker"` |
| [Ruby](ruby/README.md) | `app.agent_profile("reviewer", children: ["worker"])` | `agent_key: "worker"` |
| [Python](python/README.md) | `app.agent_profile("reviewer", children=("worker",))` | `agent_key="worker"` |
| [Node.js](node/README.md) | `app.agentProfile("reviewer", { children: ["worker"] })` | `agentKey: "worker"` |
| [Java](java/README.md) | `@Agent`, `@ParentAgent`, `@ChildAgent` | `agentKey = "worker"` |
| [Rust](rust/README.md) | `app.register_agent_profile(profile)` | `Step::agent_profile(..., "worker")` |

Configure the SDK endpoint, project ID and API key before syncing. The key needs project management
in addition to the usual code-sync permissions. A stable profile key selects an agent in the same
package instead of an existing agent ID. The step still needs a configured model or the usual
fallback. Agents start with no workflow, table, source, artifact, or MCP access. Use explicit
grants, same-package workflow keys, and existing model and MCP connections. Keep credentials
out of definitions.

Agent manifests use version 7. Unknown or conflicting parent relationships and cycles are rejected. An existing agent with the same display name is not adopted. Omitting a profile does not delete it. If a code-owned profile has been changed or deleted outside code sync, a normal sync reports a conflict; use the SDK's explicit overwrite option only after reviewing the difference.

Connected jobs can read [approved named queries in the current project](../docs/sdk-tenant-data.md) from their invocation context. The published .NET SDK supports this starting at 0.3.0; for the other SDKs, check the package version before using the examples from the source tree.

## Packages

Install [.NET 0.5.0 from NuGet.org](https://www.nuget.org/packages/PlaceContext.Sdk/0.5.0),
[Ruby 0.5.0 from RubyGems](https://rubygems.org/gems/placecontext/versions/0.5.0),
[Python 0.4.0 from PyPI](https://pypi.org/project/placecontext/0.4.0/), or
[Rust 0.3.0 from crates.io](https://crates.io/crates/placecontext-sdk/0.3.0).
For Node.js and Java, use the local build and install instructions below.

```sh
# Published packages (choose your language)
dotnet add package PlaceContext.Sdk --version 0.5.0 --source https://api.nuget.org/v3/index.json
python -m pip install placecontext==0.4.0
gem install placecontext --version 0.5.0
cargo add 'placecontext-sdk@=0.3.0'
```

Maintainers: see the dedicated release guides for [.NET / NuGet](dotnet/RELEASING.md), [Python / PyPI](python/RELEASING.md) and [Ruby / RubyGems](ruby/RELEASING.md). SDK release tags are separate from server release tags.

| Runtime | Package manager / package | Configuration |
| --- | --- | --- |
| .NET 10 | NuGet: `PlaceContext.Sdk` | `new SdkConfig(endpoint, projectId, apiKey)` |
| Python 3.10+ | PyPI/pip/uv: `placecontext` | `App("orders", Config(endpoint, project_id, api_key))` |
| Node 20.3+ | npm/pnpm/yarn: `@placecontext/sdk` | `new App('orders', { endpoint, projectId, apiKey })` |
| Ruby 3.1+ | RubyGems/Bundler: `placecontext` | `App.new('orders', config: Config.new(endpoint:, project_id:, api_key:))` |
| Java 17+ | Maven/Gradle: `io.placecontext:placecontext-sdk` | `new PlaceContextApp("orders", new Config(endpoint, projectId, apiKey))` |
| Rust (tested with 1.100.1) | Cargo: `placecontext-sdk` | `Client::new(endpoint, project_id, api_key)` |

Java uses Gson for JSON; the other packages use runtime libraries. Java input defaults use `@Input(defaultJson="2")`; compile your application with `-parameters` or set `@Input(name="quantity")`. Python, .NET and Java infer common input types. Node and Ruby declare `parameters` and `defaults` explicitly. Defaults prefill the admin UI; required inputs must come from the caller, user or preceding steps. Cancellation parameters are excluded from input fields.

Build all package formats with .NET, uv, npm, RubyGems and Maven installed:

```sh
python3 sdks/pack.py
# DOTNET and MVN may point to specific tool installations.
```

Artifacts and SHA-256 checksums appear under `sdks/dist`. The script never publishes. Java includes binary, sources, Javadoc and a POM in Maven repository layout.

```sh
# Local package installation examples
pip install sdks/dist/pypi/placecontext-0.4.0-py3-none-any.whl
npm install ./sdks/dist/npm/placecontext-sdk-0.4.0.tgz
gem install --local sdks/dist/rubygems/placecontext-0.5.0.gem
dotnet add package PlaceContext.Sdk --version 0.5.0 --source /absolute/path/to/sdks/dist/nuget
```

For Java, add the `file:///absolute/path/to/sdks/dist/maven` repository alongside Maven Central (for Gson), then use the dependency in Maven or Gradle:

```xml
<dependency>
  <groupId>io.placecontext</groupId><artifactId>placecontext-sdk</artifactId><version>0.4.0</version>
</dependency>
```

```groovy
implementation 'io.placecontext:placecontext-sdk:0.4.0'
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

Each worker syncs definitions then handles one function at a time. Run more instances for concurrency. Start workers explicitly in application lifecycle code. The order example branches after an external-agent text review and a Yes/No human approval; `cancellation` waits until cancelled or its timer ends.

CLI commands also include `manifest`, `sync URL PROJECT_ID [--overwrite]`, `worker URL PROJECT_ID [--once]`, and local-only `invoke FUNCTION` (JSON stdin). `invoke-path URL PROJECT_ID PATH` accepts JSON input; `status URL PROJECT_ID` and `cancel URL PROJECT_ID` accept the returned reference on stdin.

## Ownership and transport

Code is authoritative. Sync preserves IDs by project + package + kind + key and reports created/updated/unchanged. UI edits/deletions cause HTTP 409; review changes and explicitly sync with `--overwrite`. Worker startup never silently overwrites them. Path invocation also refuses a definition changed outside sync. Omitted definitions are retained; renaming a key creates a separate record.

The SDK uses outbound authenticated HTTP requests; it needs no inbound port. It sends metadata and invocation data, leaving source code, dependencies and application secrets in your process. JSON inputs/results are encrypted at rest. Functions return JSON-compatible values; logs stay in your application's logs.

Workers heartbeat every two seconds, with a 45-second lease. Cancelled, expired or superseded leases cannot complete work. Identical completion acknowledgements are idempotent. Expired work is not automatically redelivered because a disconnected function may already have produced side effects. Explicit retries require idempotent application behavior. Transport failures stop the worker so its supervisor can restart it.

Workflows support sequential or named conditional routes between jobs and human/agent actions. Python supports sync functions/coroutines, .NET sync methods/Tasks, Node promises, Ruby callables and Java values/CompletionStage results.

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

### Automatic .NET, Python and Ruby releases

A stable version increase in the .NET, Python or Ruby package manifest on `main`
creates that SDK's exact version tag and starts its existing publish workflow.
The publisher verifies the artifacts and requires approval in the protected
`nuget-release`, `pypi-release` or `rubygems-release` environment before uploading. An unchanged
version does not produce a release, and automation never retargets tags.

For the initial Python and Ruby 0.2.0 releases or to recover a failed dispatch, run
**Create SDK releases from main** on `main`, selecting the SDK and version.
Python and Ruby 0.2.0 use the original release commit. The .NET SDK is already
published at 0.2.0. Other versions require
the exact main commit SHA. Before recovering a failed dispatch, check Actions
and the registry to avoid queueing a duplicate release. This workflow does not
create GitHub Release pages or publish npm or Maven packages.

### One-time 0.2.0 publish recovery

If the original Python 0.2.0 attempt failed before upload, check PyPI and Actions
for any already-published or in-flight release. In **Create SDK releases from
main**, choose `python-recovery`, enter version `0.2.0`, and leave the commit
blank. This dispatches `sdk-python-v0.2.0-recovery1` from the reviewed automation
on `main`. It leaves the original tag untouched and rebuilds the original
0.2.0 source. The package version, PyPI trusted publisher, and `pypi-release`
approval requirements do not change. Do not use this path for any later release.

### Publish the first Rust crate

1. Verify the GitHub-linked crates.io account's email. Confirm that
   `placecontext-sdk` is still unclaimed.
2. Set up GitHub's `cratesio-release` environment with required reviewers and
   administrator bypass disabled. Allow only `sdk-rust-v*` tags. Set
   `CRATES_IO_PUBLISH_ENABLED=true` only in that environment.
3. Create a short-lived crates.io token with only the **Publish new crates**
   scope for `placecontext-sdk`. Enter it directly in the GitHub environment
   secret `CRATES_IO_BOOTSTRAP_TOKEN`. Do not paste it in an issue or a chat.
4. Run **Create SDK releases from main**, choose `rust-bootstrap`, enter
   `0.1.0` and leave the commit blank. Review the publisher's package and
   checksum before approving the protected deployment. The workflow verifies
   the public registry checksum after publication.

After verifying the first publication, remove the GitHub secret and revoke the
bootstrap token. Register a crates.io Trusted Publisher for only
`bradlnz/placecontext`, workflow `sdk-rust-publish.yml`, environment
`cratesio-release`. The bootstrap token is never used for later releases.
Future Rust stable version bumps on `main` use the exact matching
`sdk-rust-v*` tag and the protected OIDC workflow. They do not fall back to a
static token.
