# PlaceContext SDK for Rust

Declare jobs, wire them into named workflow steps, and run the jobs inside your
application. PlaceContext coordinates routing, human and agent decisions, and
durable waits. Job output becomes context for subsequent steps.

## See a workflow run

![PlaceContext walkthrough: a .NET job, workflow editor, review and approval, run output and a project data map](https://raw.githubusercontent.com/bradlnz/placecontext/22d0ff1331cc5fbf978f1043880338114c0ed2e7/docs/images/dotnet-workflow-tour.gif)

[Open the workflow walkthrough](https://github.com/bradlnz/placecontext/blob/22d0ff1331cc5fbf978f1043880338114c0ed2e7/README.md#see-placecontext-in-action) if the image does not display.
The GIF uses .NET; the job and workflow concepts apply to every SDK.

## Install and connect

`cargo add placecontext-sdk@0.3.0`

To build from a local checkout instead:

```toml
[dependencies]
placecontext-sdk = { path = "/path/to/placecontext/sdks/rust" }
serde_json = "1"
tokio = { version = "1", features = ["rt", "macros"] }
```

Server naming and credentials are explicit. Set `PLACECONTEXT_ENDPOINT`,
`PLACECONTEXT_PROJECT_ID`, and `PLACECONTEXT_API_KEY` in your application
environment. HTTPS is required except for localhost or a loopback IP. The
client does not follow redirects. Pass `--manifest` to print the definitions
without connecting. Without that flag, the worker syncs the definitions and
polls the server for jobs.

The current server uses its management API key for both sync and worker calls.
Although the worker routes check the Jobs Run permission, this key grants
owner-level access; setting a project ID in the client does not scope the key.
Keep it in a secret store and give it only to trusted processes. For separate
deployment and runtime steps, use `Client::sync` and `Client::work_once`;
this separation does not create a restricted worker key.

```rust,no_run
use placecontext_sdk::{App, Client, Job, ResponseType, Step, Workflow};
use serde_json::json;

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
	let mut app = App::new("orders-rust")?;
	app.register_job(Job::new("prepare"), |_| async {
		Ok(json!({ "status": "ready_for_approval" }))
	})?;
	app.register_workflow(Workflow::new("order", vec![
		Step::job("prepare", "prepare").then("approve"),
		Step::human("approve", "Approve this order?", "approved", ResponseType::YesNo),
	]))?;

	if std::env::args().any(|arg| arg == "--manifest") {
		println!("{}", serde_json::to_string_pretty(&app.manifest()?)?);
		return Ok(());
	}

	let client = Client::new(
		&std::env::var("PLACECONTEXT_ENDPOINT")?,
		std::env::var("PLACECONTEXT_PROJECT_ID")?.parse()?,
		std::env::var("PLACECONTEXT_API_KEY")?,
	)?;
	client.serve(&app).await?;
	Ok(())
}
```

Named steps require SDK manifest v2 on the server. A positive
`Step::delay_seconds(...)` before a named step uses manifest v3; deploy a
compatible server before syncing. A delay can't share a step with a condition
and does not keep a worker busy. To use Jev for an agent review, select
`AgentProvider::Jev` in `Step::agent` and configure Jev on the server.

### Set a response deadline

For a human or external agent step, use `response_timeout_seconds` to set a
server-side deadline. Optionally set `on_timeout_step` to a later step key.
If no timeout route is set, expiration fails the run. The normal response
continues through `then` as before. This feature requires manifest v4 or later
and is not a timeout on the connected worker.

```rust
use placecontext_sdk::{ResponseType, Step};

let approval = Step::human("approve", "Approve the request?", "approved", ResponseType::YesNo)
	.response_timeout_seconds(300)
	.on_timeout_step("escalate");
```

### Run an automatic agent task

Unlike `Step::agent`, `Step::agent_task` declares an automatic task that
executes inside PlaceContext using a configured model connection. Optionally
select an existing project agent by ID or a code-defined agent by key.
For a restricted MCP task, select an agent and list only literal names of
tools on one MCP connection assigned to that agent. Restrictions do not grant
new permissions. Restricted tasks require manifest v6 or later.

```rust
use placecontext_sdk::{AgentTaskMcp, AgentTaskOptions, AgentTaskProfile, Step};
# let model_connection_id = uuid::Uuid::from_u128(1);
# let agent_id = uuid::Uuid::from_u128(2);
# let mcp_connection_id = uuid::Uuid::from_u128(3);

let mut task = AgentTaskOptions::new(model_connection_id, "my-configured-model");
task.agent = Some(AgentTaskProfile::Id(agent_id));
task.mcp = Some(AgentTaskMcp {
	connection_id: mcp_connection_id,
	tools: vec!["lookup_record".into()],
});
let step = Step::agent_task("lookup", "Find the order record.", "record", task);
```

### Use the whole workflow input

Use `PlaceContextEvent<T>` to read the effective input as typed data,
including output from earlier workflow steps. Keep named parameters for
manifest metadata and required-field validation. Supplied top-level fields,
including null, override defaults.

```rust
use placecontext_sdk::{App, Job, PlaceContextEvent};
use serde::Deserialize;

#[derive(Deserialize)]
struct OrderInput {
	customer: String,
	approved: bool,
}

let mut app = App::new("orders")?;
app.register_event_job(Job::new("complete"), |event: PlaceContextEvent<OrderInput>| async move {
	Ok(serde_json::json!({ "customer": event.data.customer, "approved": event.data.approved }))
})?;
# Ok::<(), placecontext_sdk::Error>(())
```

Existing `register_job` and `register_job_with_context` handlers still accept a raw
`serde_json::Value`. Use `register_event_job_with_context` for typed data alongside
the active invocation’s saved-query context.

### Define agents in code

Agent profiles are available in the published 0.2.0 crate. They require a PlaceContext server that supports manifest v7.
Relationships do not grant access to tools or data. Workflow allowlists use
keys declared in the same package. Configure model and MCP connection IDs
only for existing project connections, when needed.

```rust
use placecontext_sdk::{AgentProfile, App, Step, Workflow, WorkflowAccess};

let mut app = App::new("feasibility")?;
let mut reviewer = AgentProfile::new("reviewer");
reviewer.children.push("analyst".into());
reviewer.workflow_access = WorkflowAccess::Run;
reviewer.workflow_keys.push("review".into());
app.register_agent_profile(reviewer)?;
app.register_agent_profile(AgentProfile::new("analyst"))?;
app.register_workflow(Workflow::new("review", vec![
	Step::agent_profile("review", "Check these findings", "result", "reviewer"),
]))?;
assert_eq!(app.manifest()?["version"], 7);
# Ok::<(), placecontext_sdk::Error>(())
```

Without profiles, the SDK keeps emitting the lowest compatible manifest version.

Jobs receive a JSON object with supplied inputs and any declared defaults.
Handlers should yield to the async runtime and should not spawn detached
work that must be cancelled with the invocation. A rejected heartbeat or
completion means the lease is lost; the worker drops the job future without
reporting success. Previously completed side effects are not rolled back.
Make external writes idempotent. Network errors are returned to the caller;
run the worker under your application's normal supervision strategy.

### Read approved project data from a connected job

Available in the published 0.2.0 crate. Requires a
compatible server and a saved-query grant for this package and function.
Follow the [server setup guide](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md)
to approve the saved query revision. Run the job as an entitled project
member, not with the worker's management key.

```rust
use placecontext_sdk::{App, Job, Parameter, InputType};
use serde_json::json;

let mut app = App::new("feasibility")?;
let mut prepare = Job::new("prepare");
prepare.parameters.push(Parameter::new("address", InputType::Text, true));
app.register_job_with_context(prepare, |input, data| {
	Box::pin(async move {
		let parameters = json!({ "address": input["address"] });
		let result = data.query_data("site-address", parameters.as_object()).await
			.map_err(|error| error.to_string())?;
		Ok(json!(result))
	})
})?;
# Ok::<(), placecontext_sdk::Error>(())
```

The context is available only for a live claimed invocation and is not a
workflow input. It uses the worker's project and lease, accepts only a saved
query name and scalar parameters, and returns nullable text cells. The
server checks permissions and executes read-only SQL; the SDK never accepts
SQL, a project override, or database credentials.

### Define workflow queues

Queue declarations are supported starting in 0.3.0. Use a server that
supports SDK manifest v5 or later. Register a queue against a workflow key
declared in the same package and sync the app normally.

```rust
use placecontext_sdk::{App, Queue, ResponseType, Step, Workflow};

let mut app = App::new("orders")?;
app.register_workflow(Workflow::new("approval", vec![
	Step::human("approve", "Approve this order?", "approved", ResponseType::YesNo),
]))?;
let mut queue = Queue::new("incoming-orders", "approval");
queue.message_ttl_seconds = 3_600;
queue.max_attempts = 3;
app.register_queue(queue)?;
assert_eq!(app.manifest()?["version"], 5);
# Ok::<(), placecontext_sdk::Error>(())
```

Queues start disabled. Set `enabled` to `true` only once the workflow is
ready for delivery. In addition to the message TTL and maximum attempts
(including the first attempt), you can set `receipt_retention_days`,
`retry_delay_seconds`, and `delivery_delay_seconds`. The server owns
delivery and retries. Agent definitions and queues can be used together.

This SDK does not expose a job timeout or implement the deployment CLI.

### Run a nested workflow

Register both workflows in the same package. The host runs the automatic
`review-details` workflow; keep human approvals and external waits in the parent.

```rust
use placecontext_sdk::{App, Job, Step, Workflow};

let mut app = App::new("order-ops")?;
app.register_job(Job::new("prepare-details"), |input| async { Ok(input) })?;
app.register_workflow(Workflow::new("orders", vec![
	Step::sub_workflow("check", "review-details"),
]))?;
app.register_workflow(Workflow::new("review-details", vec![
	Step::job("prepare", "prepare-details"),
]))?;
# Ok::<(), placecontext_sdk::Error>(())
```

The host must support code manifest v8.
