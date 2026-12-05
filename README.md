<p align="center">
  <img src="docs/images/placecontext-brand.svg" width="640" alt="PlaceContext logo and wordmark">
</p>

<h1 align="center">PlaceContext</h1>

<p align="center">
  <strong>critical work. connected by context.</strong><br>
  An open-source data and agentic workflow platform.
</p>

[Get started](#get-started) · [How to run](#how-to-run-placecontext) · [SDKs](#connect-your-application-with-an-sdk) · [Docs](#documentation) · [Releases](https://github.com/bradlnz/placecontext/releases) · [Website](https://placecontext.io)

## What platform engineers can build

Turn operational data into workflows your team can run, review, and troubleshoot.
For example, build a release approval workflow that gathers check results, hands the
evidence to a reviewer, and follows a different path for approval or decline. The run
records the inputs, the decision, and the result so operators can see what happened.

## Quick look

The order demo follows a .NET workflow from code to the canvas. It shows a mock
agent review, a human approval, the run output and context, and the mapped result
in a queryable table.

![A C# order workflow, visual editor, review, approval and mapped result](docs/images/dotnet-workflow-workspace-tour.gif)

| Query data | Review and approve | Inspect a run |
| :---: | :---: | :---: |
| [![SQL query and mapped order result](docs/images/quick-look-query-data.png)](docs/images/quick-look-query-data.png) | [![Workflow waiting for human approval](docs/images/quick-look-review-approve.png)](docs/images/quick-look-review-approve.png) | [![Completed workflow and structured output](docs/images/quick-look-inspect-run.png)](docs/images/quick-look-inspect-run.png) |

The stills show the .NET sample in the current UI. Select one to see it at full size.

## Get started

### Run one .NET job locally

From a clone of this repository, use the [.NET SDK version in global.json](global.json).
You don't need a PlaceContext server, Docker, or an API key for this command:

```sh
printf '{}\n' | dotnet run --project sdks/examples/dotnet -- invoke prepare
```

The job returns `{"customer":"Ada","quantity":2}`. This runs one SDK job from the checkout,
not the full workflow.

**Run a complete workflow:** the [local release approval walkthrough](sdks/examples/release-approval.md#run-in-a-disposable-placecontext-workspace)
takes you through approve and decline paths with synthetic data and no LLM account. It
uses a source host and a local Node.js fixture. Nothing is published or deployed.

## How to run PlaceContext

| Setup | Where it runs | Start here |
| --- | --- | --- |
| **Local evaluation** | Portal and jobs on one machine, using Docker and a local k3d cluster. | [Local installer](deploy/release/README.md#locallab) |
| **Native evaluation (opt-in)** | A Linux host with PostgreSQL and the ASP.NET Core Runtime. Runs built-in steps and connected SDK jobs without Docker or Kubernetes. | [Native installer](deploy/release/native-runtime.md) |
| **Self-hosted cluster** | Run the portal on your own Kubernetes cluster. Add worker nodes on your servers or VMs for container jobs. | [Cluster and nodes](src/PlaceContext.Host/Wiki/cluster-and-nodes.md) |
| **Cloud deployment** | Deploy PlaceContext on Kubernetes in your cloud account, such as DigitalOcean Kubernetes. Container jobs run on your configured worker pool. | [Cloud deployment guide](deploy/release/README.md#digitalocean-first-portable-runtime) |

In a mixed cluster, [configure job placement](src/PlaceContext.Host/Wiki/cluster-and-nodes.md#job-placement)
to send container jobs to local or cloud workers independently of where the portal runs.
[Connected SDK workers](sdks/README.md#run-examples) are separate: they run job code inside your own app.

The [current packaged server](https://github.com/bradlnz/placecontext/releases/latest), including
a [native install on Linux](deploy/release/native-runtime.md), supports SDK workflow sync
without a server source checkout. The older v0.1.23 package does not.

Developing from a clone? [Run the host from source](CONTRIBUTING.md#development-setup).

## Build and operate workflows

- **Define and trigger.** Keep SDK workflow and queue definitions in Git, or compose Jobs on the portal canvas. Start runs manually, on a schedule, through a webhook, or from a configured intake queue.
- **Bring data into the run.** Query project data with SQL, validate it, and map the fields the next step needs.
- **Choose where code runs.** Place container jobs on selected Kubernetes workers, or use a connected SDK worker to run job code in your application.
- **Review and troubleshoot.** Route on explicit conditions, add agent review or human approval where needed, and inspect run history, logs, outputs, and artifacts from the run.

## Connect your application with an SDK

PlaceContext supports .NET, Python, Node.js, Ruby, Java and Rust SDKs in the source tree.
The [SDK guide](sdks/README.md#packages) lists install options and registry availability.
The [worker examples](sdks/README.md#run-examples) show how to sync your code and run it inside your app.

A small .NET workflow, using a typed result:

```csharp
// Orders.cs
using PlaceContext.Sdk;

[Workflow("order")]
public sealed class Orders
{
	[Job("prepare"), Step("prepare", NextStep = "approve")]
	public static PreparedOrder Prepare() => new("ready_for_approval");

	[HumanInTheLoop("approve", "Approve this order?", "approved", ResponseType = "yesNo")]
	[Step("approve", NextStep = "$end")]
	public static void Approve() { }
}

// PreparedOrder.cs
public sealed record PreparedOrder(string Status);
```

See the [complete .NET example](sdks/examples/dotnet/Orders.cs) for the review and decision paths.

## Documentation

| To… | Start here |
| --- | --- |
| Build, run, or troubleshoot a workflow | [Workflows, jobs, and artifacts](src/PlaceContext.Host/Wiki/jobs-and-artifacts.md) · [Run observability](docs/platform-reference.md#execution-and-operations) |
| Connect, map, and query data | [Project data and mappings](src/PlaceContext.Host/Wiki/project-data.md) |
| Add agents or approval steps | [Multi-agent walkthrough](docs/multi-agent-workflows.md) · [Decisions and approvals](docs/platform-reference.md#decisions-and-human-approval) |
| Trigger work | [Inputs, queues, and schedules](src/PlaceContext.Host/Wiki/events-and-schedules.md) |
| Integrate or deploy | [CLI and YAML](cli/README.md) · [Management API](docs/management-api.md) · [Deployment](deploy/release/README.md) |
| Configure models or access | [Dashboard chat and models](docs/build-chat.md) · [Security and sharing](src/PlaceContext.Host/Wiki/security-and-sharing.md) |

## Open source and support

PlaceContext is [MIT-licensed](LICENSE). Self-host it with your own data, tools and models,
or [explore enterprise support](https://placecontext.io/#support).

[Contributing](CONTRIBUTING.md) · [Code of Conduct](CODE_OF_CONDUCT.md) ·
[Security policy](SECURITY.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

© Bradley Lietz / CTRL SIGNAL SOFTWARE PTY LTD.
