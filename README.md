<p align="center">
  <img src="docs/images/placecontext-context-logo.svg" width="144" height="144" alt="PlaceContext Context logo">
</p>

<h1 align="center">PlaceContext</h1>

<p align="center">
  <strong>critical work. connected by context.</strong><br>
  An open-source data and agentic workflow platform.
</p>

[Quickstart](#quickstart) · [Data platform](#data-platform) · [Capabilities](#what-you-can-build) · [How to run](#how-to-run-placecontext) · [SDKs](#connect-your-application-with-an-sdk) · [Docs](#documentation) · [Releases](https://github.com/bradlnz/placecontext/releases)

## Demo: From intake queue to artifacts

**Product overview · 52-second video**

[![Watch the 52-second PlaceContext product overview](docs/images/placecontext-product-video.jpg)](https://cdn.jsdelivr.net/gh/bradlnz/placecontext@28a147cd596952f77c317ad9a1f6428e08a3f1c2/docs/images/placecontext-product-overview.mp4)

[Watch the 52-second product overview](https://cdn.jsdelivr.net/gh/bradlnz/placecontext@28a147cd596952f77c317ad9a1f6428e08a3f1c2/docs/images/placecontext-product-overview.mp4)

<details>
<summary>Full workflow walkthrough</summary>

![PlaceContext demo of queue intake, agent and human review, the dashboard, and workflow artifacts](docs/images/dotnet-queue-data-tour.gif)

</details>

The .NET workflow uses [TypeSafe’s Jev](https://docs.typesafe.ai/introduction/quickstart)
to check proposed data labels and sends low-confidence cases for human review.

**Try Jev in your project.** Add your TypeSafe API key to the project Vault as
`TYPESAFE_API_KEY`, then select **Jev (TypeSafe)** in an **Agent in the loop**
step. See [Jev setup](docs/job-chain-inputs.md#jev-verification-in-an-agent-step).

[.NET workflow example](sdks/examples/dotnet-queued-orders.md) ·
[Agents and humans in the loop](#quick-look)

Bring data from databases and event feeds into project SQL tables, shape it with
typed mappings, and explore it through entities, relationships, and charts. Use
selected data in workflows that run application code, involve agents, or pause for
human review. Inspect the evidence, decision, and outcome in the same run.

## Quickstart

### Explore the portal (Linux or macOS)

Install PlaceContext with Bash to start a local Docker-based environment.
You don't need the .NET SDK for this option.

```bash
curl -fsSL https://get.placecontext.io/install.sh | bash
```

Open [localhost:7700](http://localhost:7700) and create a project. See the
[installer guide](deploy/release/README.md#locallab) for prerequisites.

### Try the .NET approval example

Follow the [.NET release approval guide](sdks/examples/dotnet-release-approval.md).
With .NET 10, you can run the first job locally and see three synthetic checks.
That part needs neither a PlaceContext server nor an AI model.

To try the full Yes/No workflow, the guide uses a disposable
[native Linux install](deploy/release/native-runtime.md) with PostgreSQL
instead of the Docker option above. If you run both on one Linux machine,
stop the Docker instance first or give the native instance a different port
and use that URL for the worker. The workflow records your decision without
publishing or deploying anything.

**Explore the full demo.** The [.NET order intake walkthrough](sdks/examples/dotnet-queued-orders.md)
covers queues, data labels, charts, and PDF artifacts. The recording uses the
matching source build; some screens and options are newer than v0.1.26.

## Data platform

- **Connect and prepare:** select source fields, set record keys, and hold invalid records out of workflow intake.
- **Shape and explore:** build project tables, map workflow outputs to typed columns, and browse entities, relationships, and SQL charts.
- **Use data in workflows:** query selected project data and pass the result to a job, agent, or reviewer.

**Data → Analytics** turns read-only SQL into charts. The SiteWatch demo shows
temperature, energy, water, equipment counts, and alerts across 12 fictional sites.
Its 20 saved charts query more than half a million synthetic records.

**SQL analytics · SiteWatch monitoring demo**

[![SiteWatch Analytics with transparent chart backgrounds, temperature trends, alert counts, a heatmap, and energy and water usage](docs/images/site-monitoring-analytics.png)](docs/images/site-monitoring-analytics.png)

*Temperature trends, alert counts, heatmaps, and resource usage from synthetic site data.*

[Run the local monitoring demo](scripts/demo/README.md#industrial-site-monitoring-demo).

See [project data](src/PlaceContext.Host/Wiki/project-data.md) for what works today and
[data platform and modelling requirements](docs/data-platform-modelling.md) for the proposed next slice.

## What you can build

| If you need to… | Use PlaceContext to… |
| --- | --- |
| Turn source data into a decision | Query project data with SQL, map the fields a step needs, and branch on the result. |
| Keep workflow logic in your app | Define jobs, workflows, and intake queues with an SDK. Run code in a connected worker or run isolated container jobs on Kubernetes. |
| Put review at the right step | Add an agent or pause for a human decision. Inspect the inputs and result in the run. |
| Start work from more than one place | Trigger workflows manually, on a schedule, through a webhook, or from a configured intake queue. |
| Find out what happened | Open the timeline, logs, outputs, and artifacts to see what ran and what was skipped. |

## Quick look

The order demo follows a .NET workflow from code to the canvas. It shows a mock
agent review, a human approval, the run output and context, and the mapped result
in a queryable table.

**Workflow walkthrough · .NET order approval**

![A C# order workflow, visual editor, review, approval and mapped result](docs/images/dotnet-workflow-workspace-tour.gif)

**Current workspace screenshots**

| Dashboard · Site monitoring | Agents · Configuration | Workflows · Execution results |
| :---: | :---: | :---: |
| [![SiteWatch dashboard with counts, gauges, energy usage, and fleet status](docs/images/site-monitoring-dashboard.png)](docs/images/site-monitoring-dashboard.png) | [![Agent configuration with model selection, instructions, access settings, and editable YAML](docs/images/agents-workspace.png)](docs/images/agents-workspace.png) | [![Completed .NET order workflow with step results and structured output](docs/images/workflow-run-current.png)](docs/images/workflow-run-current.png) |
| Site counts, fleet gauges, and energy trends. | Model selection, instructions, and access settings. | Completed steps, human approval, and structured output. |

The stills were captured from the running app on 7 December 2026. They show the
synthetic monitoring demo, the separate Agents section, and a recorded .NET sample
run. Select one to see it at full size. [Capture details](docs/images/workflow-screenshots.md).

## How to run PlaceContext

| Setup | Where it runs | Start here |
| --- | --- | --- |
| **Local evaluation** | Portal and jobs on one machine, using Docker and a local k3d cluster. | [Local installer](deploy/release/README.md#locallab) |
| **Native evaluation (opt-in)** | A Linux host with PostgreSQL and the ASP.NET Core Runtime. Runs built-in steps and connected SDK jobs without Docker or Kubernetes. | [Native installer](deploy/release/native-runtime.md) |
| **Self-hosted cluster** | Run the portal on your own Kubernetes cluster. Add worker nodes on your servers or VMs for container jobs. | [Cluster and nodes](src/PlaceContext.Host/Wiki/cluster-and-nodes.md) |
| **Cloud deployment** | Run PlaceContext on managed Kubernetes in your own cloud account. | [Cloud deployment options](#deploy-in-your-cloud) |

### Deploy in your cloud

**DigitalOcean.** Deploy on DigitalOcean Kubernetes with managed PostgreSQL
and Spaces (or another S3-compatible object store).
[Deploy on DigitalOcean](deploy/release/README.md#digitalocean-first-portable-runtime).

**AWS, Azure, or Google Cloud.** Bring an existing
[Amazon EKS](https://docs.aws.amazon.com/eks/latest/userguide/getting-started.html),
[Azure AKS](https://learn.microsoft.com/azure/aks/learn/quick-kubernetes-deploy-cli),
or [Google Kubernetes Engine](https://cloud.google.com/kubernetes-engine/docs/how-to/creating-a-zonal-cluster)
cluster and follow the
[production Kubernetes guide](deploy/release/README.md#production-on-kubernetes).
You provide workers, PostgreSQL, S3-compatible storage, TLS, and the required
cluster add-ons. The installer deploys PlaceContext; it does not provision
cloud infrastructure.

### Try PlaceContext on a cloud VM

For a single-VM evaluation, use one of the templates below. The installer
sets up PlaceContext and bundled PostgreSQL. Open the portal through an SSH
tunnel; these templates do not expose it on the internet.

- **AWS:** [Create an evaluation stack with CloudFormation](deploy/evaluation/README.md#aws-cloudformation).
- **Azure:** [Create an evaluation VM with Terraform](deploy/evaluation/README.md#azure-terraform).
- **Google Cloud:** [Create an evaluation deployment with Infrastructure Manager or Terraform](deploy/evaluation/README.md#google-cloud-infrastructure-manager-or-terraform).

In a mixed cluster, [configure job placement](src/PlaceContext.Host/Wiki/cluster-and-nodes.md#job-placement)
to send container jobs to local or cloud workers independently of where the portal runs.
[Connected SDK workers](sdks/README.md#run-examples) are separate: they run job code inside your own app.

The [current packaged server](https://github.com/bradlnz/placecontext/releases/latest), including
a [native install on Linux](deploy/release/native-runtime.md), supports SDK workflow sync
without a server source checkout. The older v0.1.23 package does not.

Developing from a clone? [Run the host from source](CONTRIBUTING.md#development-setup).

## Connect your application with an SDK

PlaceContext supports .NET, Python, Node.js, Ruby, Java and Rust SDKs in the source tree.
The [SDK guide](sdks/README.md#packages) lists install options and registry availability.
The [worker examples](sdks/README.md#run-examples) show how to sync your code and run it inside your app.

The [complete .NET order example](sdks/examples/dotnet/Orders.cs) shows
typed inputs, named steps, and review paths.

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

PlaceContext is licensed under [Apache 2.0](LICENSE). Self-host it with your own data, tools and models,
or [explore enterprise support](https://placecontext.io/#support).

[Contributing](CONTRIBUTING.md) · [Code of Conduct](CODE_OF_CONDUCT.md) ·
[Security policy](SECURITY.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

© Bradley Lietz / CTRL SIGNAL SOFTWARE PTY LTD.
