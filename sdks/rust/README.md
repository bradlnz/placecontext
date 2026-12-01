# PlaceContext SDK for Rust

Define named jobs and workflows in Rust and run jobs inside your existing
Tokio application with a connected worker. PlaceContext owns routing, human
and agent decisions, and durable waits.

Install the published crate with `cargo add placecontext-sdk@0.1.0`.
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

### Define agents in code

Agent profiles are available in the current source, not in the published 0.1.0
crate. They require a PlaceContext server that supports manifest v7.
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

This SDK does not declare queues, expose a job timeout, or implement the deployment CLI.
