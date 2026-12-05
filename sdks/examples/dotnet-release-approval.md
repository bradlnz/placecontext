# Release approval with the .NET SDK

A synthetic release starts with three passing checks. A person reviews them and
chooses Yes or No. The workflow records the decision without publishing or
deploying anything.

## Run the code locally

Use the .NET 10 SDK. Create a console project in an empty directory:

```sh
dotnet new console -n ReleaseApprovalDemo
cd ReleaseApprovalDemo
dotnet add package PlaceContext.Sdk --version 0.5.0
```

Replace `Program.cs` and add the three files below next to it.

**`Program.cs`**

```csharp
using PlaceContext.Sdk;

await new PlaceContextApp("release-approval-demo")
	.Register<ReleaseApproval>()
	.RunAsync(args);
```

**`ReleaseApproval.cs`**

```csharp
using PlaceContext.Sdk;

[Workflow("release-approval", Name = "Synthetic release approval (.NET)")]
public sealed class ReleaseApproval
{
	[Job("collect-checks"), Step("collect-checks", NextStep = "review")]
	public static ReleaseEvidence CollectChecks() => new("demo-release", 3);

	[HumanInTheLoop("review", "Review the synthetic check results. Approve this release?", "approved", ResponseType = "yesNo")]
	[Step("review", NextStep = "record-approval")]
	public static void Review() { }

	[Job("record-approval")]
	[Step("record-approval", When = "eq:approved:true", NextStep = "$end", ElseStep = "record-decline")]
	public static ReleaseReceipt RecordApproval(PlaceContextEvent<ReleaseEvidence> evidence) =>
		new(evidence.Data.ReleaseId, "approved", false);

	[Job("record-decline"), Step("record-decline", NextStep = "$end")]
	public static ReleaseReceipt RecordDecline(PlaceContextEvent<ReleaseEvidence> evidence) =>
		new(evidence.Data.ReleaseId, "declined", false);
}
```

**`ReleaseEvidence.cs`**

```csharp
public sealed record ReleaseEvidence(string ReleaseId, int PassingChecks);
```

**`ReleaseReceipt.cs`**

```csharp
public sealed record ReleaseReceipt(string ReleaseId, string Decision, bool Published);
```

Inspect the definition and execute just the first job:

```sh
dotnet run -- manifest
printf '%s\n' '{}' | dotnet run -- invoke collect-checks
```

The job returns `{"releaseId":"demo-release","passingChecks":3}`. The manifest
shows one workflow and four named steps. Local invocation checks the job itself;
the portal run below checks workflow routing and the human decision.

## Run the workflow in the portal

Use a **disposable** PlaceContext v0.1.26 workspace. The
[native Linux installation guide](../../deploy/release/native-runtime.md) uses
PostgreSQL and the ASP.NET Core Runtime, without Docker or Kubernetes. Leave
**Settings → Models** empty; this workflow does not use a model.

Set `PlaceContext__Api__Key` to a new random value in the host's private
environment before starting it. In the console project's shell, set
`PLACECONTEXT_API_KEY` to the same value without putting it in your source or
shell history. This is an instance management key, not a scoped worker
credential. Use it only with this disposable instance, and don't share it.

Create the workspace, open its project, and copy the project ID from the
`/project/<ID>/...` URL. Use that ID and the native server URL (default
`http://127.0.0.1:7700`). Keep any HTTP connection on loopback.

```sh
PLACECONTEXT_URL=http://127.0.0.1:7700
PROJECT_ID=replace-with-your-project-id
dotnet run -- sync "$PLACECONTEXT_URL" "$PROJECT_ID"
dotnet run -- worker "$PLACECONTEXT_URL" "$PROJECT_ID"
```

Keep the worker running. In **Workflows**, run **Synthetic release approval
(.NET)** and open the run. Use **Review and respond** and select **Yes**.
Under **Outputs**, the accumulated context shows the check count and the
`approved` decision with `published: false`. Run again and pick **No** to
see `declined` instead. Timeline shows which job ran. Stop both processes and
discard the demo database and key when finished.

For an agent review before the human decision, see the
[extended release approval walkthrough](release-approval.md).
