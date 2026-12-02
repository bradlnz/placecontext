<p align="center">
  <img src="docs/images/placecontext-brand.svg" width="640" alt="PlaceContext — paired bracket logo and wordmark">
</p>

<h1 align="center">PlaceContext</h1>

<p align="center">
  <strong>Turn messy data from across systems into actions you can trace back to the source.</strong><br>
  An open-source data platform and agentic workflow orchestration engine for platform engineers, on infrastructure you control.
</p>

<p align="center">
  <a href="https://github.com/bradlnz/placecontext/releases/latest"><img alt="GitHub releases" src="https://img.shields.io/badge/releases-GitHub-404040?style=flat-square"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-404040?style=flat-square"></a>
</p>

[Get started](#get-started) · [SDKs](#connect-your-application-with-an-sdk) ·
[Workflow execution](#workflow-execution) · [Documentation](#documentation) ·
[Website](https://placecontext.io)

## What PlaceContext does

- **Pull, clean and map data.** Connect sources, use jobs to validate and normalize records,
  and map selected outputs into project tables you can query with SQL.
- **Run code where it belongs.** Schedule isolated container jobs, or connect an SDK worker to
  execute functions inside your existing application.
- **Put decisions in the workflow.** Give agents focused tasks, branch on results, and pause
  for human approval. Inspect each run’s inputs, evidence, logs and outputs to see what led to a decision.

For example, pull supplier invoices and purchase orders from different systems, normalize and
compare their amounts, then route only mismatches for review. Keep the evidence with the run so
an operator can see why it was routed.

## See PlaceContext in action

Follow one sample order from C# in an editor to a running workflow. The connected .NET worker
executes the code, PlaceContext pauses for a mock agent review and human approval, then the run
shows its output and accumulated context. A data map writes selected fields from the final job
into a project table you can query with SQL.

![C# workflow code, synced visual editor, mock review and human approval, highlighted run output and context, and a data map into a queryable project table](docs/images/dotnet-workflow-tour.gif)

[Install the .NET SDK and see a code snippet](#net-sdk-040) ·
[View the full order example](sdks/examples/dotnet/Orders.cs)

**Start the .NET worker:** [run PlaceContext from the current source checkout](#clone-and-run-from-source),
then [start the .NET SDK worker](sdks/README.md#run-examples). The packaged v0.1.23 server
predates SDK workflow sync. These steps start the worker and sync the workflow; they don't set up
the mock review or data map shown in the GIF.

**Try a complete workflow without an LLM account:** follow the [local release approval walkthrough](sdks/examples/release-approval.md#run-in-a-disposable-placecontext-workspace)
to run both approve and decline paths with synthetic evidence. It doesn't publish or deploy anything.

### Example: a workshop receptionist

A car workshop chain can use a phone or SMS provider to collect enquiries and send
the resulting request into a PlaceContext workflow queue. The provider handles the
live call; PlaceContext turns the request into a handoff the team can track.

| Incoming enquiry | Workflow outcome |
| --- | --- |
| “Can I book a service next week?” | Route a booking request to the selected branch for confirmation. |
| “Is my car ready yet?” | Route to the assigned workshop; verify the caller before sharing status. |
| “I’m not sure who I need to speak to.” | Create a callback for the service desk. |

For a sandbox demo, use fictional messages and return a routing receipt with the
selected branch and the rule that matched. Keep booking confirmation, customer
messages and call recording out of the demo. A live pilot needs a phone provider
and workshop-system integration; neither is included in this example.

## Get started

Choose the packaged installation for local evaluation, or clone the repository for development.

### Install with Bash

Run the same installer documented in the [deployment guide](deploy/release/README.md#locallab):

```bash
curl -fsSL https://get.placecontext.io/install.sh | bash
```

The installer verifies a release bundle and runs PlaceContext in a local k3d/Kubernetes cluster
inside Docker. It supports Linux and macOS; Docker access is required, and provisioning Docker
on Linux may require passwordless `sudo`. This is a single-host evaluation installation.
Object storage is optional and must be configured separately. The packaged v0.1.23 installer does
not include the Go CLI or support `--cli-only`. For the source version, see the
[PlaceContext CLI guide](cli/README.md).

### Clone and run from source

Prerequisites: Git, Bash, `curl`, a running Docker daemon, and the .NET SDK selected by
[`global.json`](global.json) (10.0.404, with patch roll-forward).

```bash
git clone https://github.com/bradlnz/placecontext.git
cd placecontext
dotnet restore PlaceContext.slnx
./run.sh
```

`run.sh` creates or starts PostgreSQL 17 on `127.0.0.1:5433`, waits for a database query to succeed,
then builds and runs the web host. Database files persist in the `placecontext-dev-postgres`
Docker volume. Stopping the host leaves the database running. If the app is already healthy,
the script exits without restarting it.

Both paths serve the portal at **http://localhost:7700**. The MCP endpoint is `/mcp` and the
management API is under `/api/v1`. Configure model providers in **Settings → Models**.
Codex and Claude Code connections require the CLI to be installed and signed in as the user
running PlaceContext. The release containers do not include these CLIs or inherit your desktop
sign-in; use a provider API connection or prepare an app image with the required CLI and account.
For Ollama and LM Studio, the endpoint must be reachable from the app container; `localhost`
inside a container refers to that container, not your desktop.
Running the source host does not provision a Kubernetes worker cluster, an object store or a
browser VM image; configure those capabilities before running workflows that require them.

For production, use an existing Kubernetes cluster with external PostgreSQL, HTTPS object
storage, TLS and a digest-pinned image. Follow the [production deployment guide](deploy/release/README.md#production-on-kubernetes).
For source development and checks, see [Contributing](CONTRIBUTING.md#development-setup).

## Workflow execution

Choose where to define your jobs and orchestration:

- **In application code:** Use the [SDK](#connect-your-application-with-an-sdk) to define jobs and
  workflows alongside your business logic, then sync the definitions to a PlaceContext project.
  Your connected worker runs the job code in your app.
- **In PlaceContext:** Create jobs under **Jobs → New job**, compose them visually in **Workflows**,
  and configure message delivery in [**Queues**](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md#queue-messages).
  Open a workflow’s **Markup** tab to copy its YAML into Git, or edit and deploy it from the tab.
  This YAML describes a workflow, not the entire project or deployment.

- Compose sequential stages, parallel branches and sub-workflows in the visual editor, YAML markup or through APIs.
- Browse sub-workflows beneath their callers in the workflow hierarchy; open a row to edit or inspect it.
- Run stateless jobs with explicit inputs, runtime configuration, timeouts and recorded outputs.
- Use conditions and **Determine** gates to select True or False paths; human input steps pause for a response.
- Trigger runs from API requests, queues or schedules. Queue receipts link intake to execution history.
- Inspect per-step status, logs, retries, structured output and artifacts from the run views.

Persistent state belongs in project data and artifact storage. Jobs must not depend on memory or
files from a previous invocation. Delivery retries can repeat external writes; make those writes
idempotent where required.

## Connect your application with an SDK

Keep business logic in your application and use PlaceContext to coordinate it. SDK workers are
available in the source tree for **.NET, Python, Node.js, Ruby, Java and Rust**. They run inside your
application or service, separately from the Kubernetes workers that execute isolated container jobs.

1. **Declare and sync.** Define jobs, steps and human or agent actions in code. Sync the definitions
   and input schemas to a PlaceContext project using its endpoint, project ID and API key.
2. **Run a worker.** Start the SDK worker in your application. It polls PlaceContext over outbound
   HTTPS in production; you do not need to expose an inbound port for the worker.
3. **Start and follow a run.** Invoke a stable path such as `workflows/order` or `jobs/prepare`.
   PlaceContext coordinates steps and approvals, records returned results and gives your app a
   durable run reference for status and cancellation.

Steps can use string keys and explicit next targets. A condition can skip a step and send the run
to a named alternative. Existing numbered workflows still run in order. Cancellation is
cooperative: your application code must honour the cancellation signal.

**Public packages:** [.NET 0.4.0 on NuGet](https://www.nuget.org/packages/PlaceContext.Sdk/0.4.0),
[Ruby 0.4.0 on RubyGems](https://rubygems.org/gems/placecontext/versions/0.4.0),
[Python 0.3.0 on PyPI](https://pypi.org/project/placecontext/0.3.0/), and
[Rust 0.2.0 on crates.io](https://crates.io/crates/placecontext-sdk/0.2.0).
See the [Python event snippet](sdks/python/README.md#read-the-function-event),
[Rust event snippet](sdks/rust/README.md#use-the-whole-workflow-input), or
[SDK guide](sdks/README.md#packages) for local builds. Named routes require a server that
supports SDK manifest version 2. Code-defined agents require manifest version 7 throughout the
installation.

### .NET SDK 0.4.0

In a .NET 10 console project, install with `dotnet add package PlaceContext.Sdk --version 0.4.0`. Put this in `Program.cs`:

```csharp
using PlaceContext.Sdk;

await new PlaceContextApp("orders-dotnet").Register<Orders>().RunAsync(args);

[Workflow("order")]
public sealed class Orders
{
	[Job("prepare"), Step("prepare", NextStep = "approve")]
	public static PreparedOrder Prepare() => new("ready_for_approval");

	public sealed record PreparedOrder(string Status);

	[Step("approve", NextStep = "$end")]
	[HumanInTheLoop("approve", "Approve this order?", "approved", ResponseType = "yesNo")]
	public static void Approve() { }
}
```

Inspect the generated workflow with `dotnet run -- manifest`.

### Ruby SDK 0.4.0

With Ruby 3.1+, run `gem install placecontext -v 0.4.0` and save this as `orders.rb`. The worker
prepares the order; PlaceContext pauses the workflow for a human answer. Named steps require SDK 0.2.0 or newer
and a server that supports manifest version 2.

```ruby
require 'placecontext'

APP = PlaceContext::App.new('orders-ruby')

class Orders
	Prepare = APP.job('prepare', step_key: 'prepare', next_step: 'approve') do
		{ status: 'ready_for_approval' }
	end
	Approve = APP.human('approve', instructions: 'Approve this order?',
		response_field: 'approved', response_type: 'yesNo', step_key: 'approve', next_step: '$end')
end

APP.workflow('order', Orders, name: 'Order approval')
APP.run
```

Run `ruby orders.rb manifest` to inspect the definitions locally without a server. See the
[full Ruby example](sdks/examples/orders.rb) and [worker setup](sdks/README.md#run-examples)
to sync and execute it. Ruby 0.4.0 can also [define workflows and queues in code](sdks/ruby/README.md).

[SDK setup and local packages](sdks/README.md) · [Code-defined agents](sdks/README.md#declare-project-agents-as-code) · [Runnable examples](sdks/README.md#run-examples)

## Jev reviews

Connect **Jev** to evaluate workflow evidence against explicit questions and scoring criteria.
Use the recorded results for deterministic review rules: a Determine gate selects a path from a
confidence threshold, and scoring gates apply configured weights and minimum scores. The rules
are deterministic; the underlying model assessment is probabilistic and does not guarantee correctness.
Jev also checks proposed browser actions against live desktop frames.

Add `TYPESAFE_API_KEY` to the project's vault, or configure it on the server before starting the host:

```bash
export TYPESAFE_API_KEY='your-typesafe-api-key'
./run.sh
```

The project vault value takes precedence over server configuration. Configure the service's request
and token limits for your account as described in the [platform reference](docs/platform-reference.md#decisions-and-human-approval).
Jev-dependent steps require this key; ordinary conditions and human input steps do not.

## Example: Handle a website enquiry

Validate the submission, check project data, and let a routing agent recommend the right team.
Use a **Determine** gate to assess the evidence before assigning the enquiry. Verify the saved
assignment, then hand off and schedule follow-up work. Each step leaves a record you can inspect.

[Workflow reference](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md#workflows)

## Data that drives the next step

Connect sources, query project tables with SQL, and pass named results between workflow steps.
Clean and validate output, map accepted fields into tables, and turn the stored records into
analytics and charts.

Jobs are **stateless, Lambda-like functions**: explicit input → focused code or a container → recorded
output. Data maps select the accepted output's row path and map named fields into table columns,
retaining run provenance alongside the records.

[Data platform, mappings and analytics](src/PlaceContext.Host/Wiki/project-data.md) ·
[Stateless jobs](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md)

## Build a workflow with multiple agents

Give each agent a focused responsibility: triage, research, review or handoff. The built-in harness
supplies project context and tools, runs model and tool calls, and records outputs for subsequent
steps. Choose the models and instructions each task needs.

The Agents catalogue shows the parent/child hierarchy. Each agent has a workspace for its overview,
instructions, linked workflows, observability, YAML markup, data access and connected tools.
The YAML includes `parentAgentId`, so the reporting relationship is visible in configuration.

Create and operate workflows through chat, the visual editor, APIs or connected MCP clients.
Use sequential stages, parallel work and sub-workflows to compose a larger process.
The [SDKs](sdks/README.md#nest-workflows-in-code) can declare a parent and its
automatic child workflows in the same package using a server that supports
manifest v8.

[Three-agent walkthrough](docs/multi-agent-workflows.md) · [Agents and chat](docs/build-chat.md)

## Agents, people, and decisions

AI review can gather SQL evidence and run validation code before recording an assessment.
**Determine** asks a Yes/No question about the evidence and chooses a True or False path. Conditions evaluate
recorded results; human checkpoints pause for a person's answer or approval.

Configure both paths and gate protected actions explicitly. Retries handle execution failures
within configured limits; they do not replace validation or human approval.

[Reviews and approvals](docs/platform-reference.md#decisions-and-human-approval) ·
[Workflow execution reference](docs/platform-reference.md#decisions-and-human-approval)

## Website inputs, queues and schedules

- **Website inputs:** send form submissions through your backend to a workflow queue. The JSON payload becomes the workflow's starting context.
- **Queues:** configure delivery delay, expiry and retry limits. Inspect message receipts and their linked workflow runs.
- **Schedules:** run the complete workflow at a selected frequency or cron expression, using the workspace time zone and stored inputs.

Keep integration credentials on your server. A receipt confirms intake; the linked run establishes
the outcome. Repeated delivery is possible, so external writes must handle repeated input safely.

[Configure inputs, queues and schedules](src/PlaceContext.Host/Wiki/events-and-schedules.md)

## Data and artifacts you can use

Return structured data for the next step and retain generated files in **Artifacts**. Browse
reports, PDFs, CSVs, charts, HTML, images and video; preview or download the result. Repeated output
from the same job is grouped into versions. Optional public sharing uses expiring, revocable links.

[Jobs and artifact storage](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md#artifacts) ·
[Artifact sharing and access](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md#share-an-artifact-publicly)

## Observability

Follow workflow and job history, compare status and duration, and open a run to inspect its steps,
logs and output. Trace an incoming queue message through execution to the data or artifact it
produced. Live traces show recent execution on the current server replica; recorded run history
provides durable evidence.

[Explore observability](docs/platform-reference.md#execution-and-operations)

## Connect workers and distribute jobs

Add eligible machines as workers and schedule container jobs across local machines, Linux VMs or
cloud infrastructure. Placement follows available capacity and configured node selectors. Use
**Infrastructure → Cluster → Add node** to obtain the join instructions for your environment.

The local installer provides a single-host evaluation cluster. Production deployments use an
existing Kubernetes cluster with appropriate worker isolation, persistent storage and backups.

[Clusters and nodes](src/PlaceContext.Host/Wiki/cluster-and-nodes.md) ·
[Worker networking](src/PlaceContext.Host/Wiki/worker-networking.md) ·
[Production deployment](deploy/release/README.md#production-on-kubernetes)

## What you can build

| Use case | Example workflow | Returned data or artifacts |
| --- | --- | --- |
| **Software & SaaS** | Validate a billing enquiry, review routing, assign it and verify the saved result. | Assignment data and verification evidence. |
| **Manufacturing** | Reconcile production logs and prepare the next shift's handoff. | Production totals and a shift-handoff PDF. |
| **Retail & e-commerce** | Normalize supplier fields, validate products and map accepted data into tables. | Clean product records and validation results. |
| **IT & managed services** | Check a client change and request sign-off before proceeding. | Client change data and an evidence artifact. |
| **Site reliability engineering** | Gather alerts, logs and changes, check service signals and request on-call approval. | Incident evidence and a recovery plan. |
| **Logistics & supply chain** | Normalize carrier events and prepare an exception handoff. | Shipment exception data and a handoff PDF. |
| **Insurance** | Validate claim intake, assess completeness and prepare a case file for review. | Claim intake data and an evidence-pack PDF. |

Industry examples are illustrative patterns. The Website Enquiry walkthrough uses fictional demo data.

## Architecture

| Component | Responsibility |
| --- | --- |
| `src/PlaceContext.Domain` | Entities, value objects, business rules and repository contracts. |
| `src/PlaceContext.Application` | Commands, queries, workflow orchestration and infrastructure interfaces. |
| `src/PlaceContext.Infrastructure` | EF Core persistence, queues, model clients, workload runners and storage adapters. |
| `src/PlaceContext.Host` | ASP.NET Core host, Blazor UI, management API, MCP and authentication endpoints. |
| `src/PlaceContext.DesktopAgent` | Guest agent for browser/desktop automation. |
| `sdks` | Connected application workers for .NET, Python, Node.js, Ruby, Java and Rust. |
| `tests` | Layer-specific tests, browser checks and deployment checks. |
| `deploy` | Release installers, Kubernetes resources and VM setup. |

The host exposes the Blazor UI, management API and MCP endpoint. PostgreSQL stores platform state
and project data; Kubernetes executes isolated jobs; configured S3-compatible storage retains
artifacts. AI features use configured model providers.

Dependencies point inward: Application depends on Domain; Infrastructure implements their
contracts; Host composes the runtime. Tenant and project authorization applies at application
and persistence boundaries. See [repository conventions](CONTRIBUTING.md#design-boundaries).

## Documentation

| I want to… | Start here |
| --- | --- |
| Build and run workflows | [Jobs, workflows, and artifacts](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md) |
| Coordinate multiple agents | [Three-agent walkthrough](docs/multi-agent-workflows.md) |
| Connect sources, clean output and build analytics | [Data platform](src/PlaceContext.Host/Wiki/project-data.md) |
| Trigger workflows | [Website inputs, queues and schedules](src/PlaceContext.Host/Wiki/events-and-schedules.md) |
| Inspect execution | [Observability](docs/platform-reference.md#execution-and-operations) |
| Use chat and configure models | [Dashboard chat](docs/build-chat.md) |
| Configure decisions and execution | [Platform reference](docs/platform-reference.md) |
| Check data quality | [Data contracts and readiness checks](docs/job-data-saas-foundation.md) |
| Integrate with other systems | [CLI and repository YAML](cli/README.md) · [Management API](docs/management-api.md) · [Terraform](terraform/README.md) |
| Run jobs inside your application | [Connected SDK workers](sdks/README.md) · [SDK examples](sdks/README.md#run-examples) |
| Add Kubernetes workers | [Clusters and nodes](src/PlaceContext.Host/Wiki/cluster-and-nodes.md) · [Worker networking](src/PlaceContext.Host/Wiki/worker-networking.md) |
| Manage access | [Security and sharing](src/PlaceContext.Host/Wiki/security-and-sharing.md) · [SSO](src/PlaceContext.Host/Wiki/sso-and-oauth.md) |

## Open source and paid support

The **Developer** offering is free, [MIT-licensed software](LICENSE) that you run on your own
infrastructure with your chosen models, data and tools. You cover infrastructure and model usage.

**Enterprise** support is scoped to your team: deployment planning and setup, workflow and
integration guidance, and operational support for your environment.
[Explore support](https://placecontext.io/#support) · [Discuss support](https://placecontext.io/#contact).

You retain ownership of your data, job definitions, runs and artifacts.
© Bradley Lietz / CTRL SIGNAL SOFTWARE PTY LTD.

Want to contribute? See [Contributing](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md).
Report vulnerabilities through the [security policy](SECURITY.md).
[Third-party notices](THIRD-PARTY-NOTICES.md).
