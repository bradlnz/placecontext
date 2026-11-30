# Code SDKs

Define workflows on classes and jobs, human inputs and agent actions on their methods. .NET, Python, Node, Ruby and Java SDKs synchronize these definitions, input fields, defaults and execution results with PlaceContext. Functions execute inside your application's process and environment.

## Class declarations

In .NET, `[Workflow("order")]` names the workflow class. Methods carry `[Job]`, `[HumanInTheLoop]`, `[AgentInTheLoop]` or `[AgentTask]`, plus `[Step(1)]` for ordering and optional conditions. The SDK builds the workflow from these attributes; no step list or workflow method is needed. Python and Java use equivalent class decorators/annotations; JavaScript and Ruby register metadata on a class.

The class attribute's name becomes the stable path `workflows/order`. Jobs also have paths such as `jobs/prepare`. Input defaults prefill run forms; required values come from the caller, user or earlier steps.

## Connect and invoke

Configuration requires your PlaceContext **endpoint**, **project ID** and **API key**. Set secrets through your application environment. For the .NET example:

```sh
dotnet run --project sdks/examples/dotnet -- worker https://your-placecontext.example.com PROJECT_UUID
```

The worker syncs definitions and receives calls through outbound requests. Start workflows from the UI or code: `await app.InvokePathAsync("workflows/order", input)` returns a durable run reference. `GetRunAsync(run)` reads status; `CancelAsync(run)` cancels queued/running work, including human and agent waits. Responses from human/agent steps become inputs to later functions.

Active functions receive cooperative cancellation through .NET cancellation tokens, Python/Ruby/Java SDK tokens or Node abort signals. Functions must honor those signals; PlaceContext cannot forcibly stop arbitrary application code. Late results from cancelled/expired leases are rejected. Expired work is not automatically redelivered.

## Ownership and installation

Code is authoritative. Sync preserves IDs and rejects UI edits with a conflict; explicitly sync with `--overwrite` after reviewing changes. Omitted definitions are retained.

The SDKs have NuGet, PyPI, npm, RubyGems and Maven/Gradle package formats. Build locally with `python3 sdks/pack.py`; artifacts are in `sdks/dist`. Packages are not yet published to public registries. See `sdks/README.md` and `sdks/examples` for configuration, APIs and examples in all five languages.
