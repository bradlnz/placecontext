using System.Text.Json;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Jobs;

namespace PlaceContext.Application.CodeSync;
public sealed class InvokeCodePathHandler(ICodeSyncStore store, IJobRunSubmissionQueue jobs, IJobChainSubmissionQueue workflows) : ICommandHandler<InvokeCodePathCommand, CodeRunReference>
{
    public async Task<CodeRunReference> HandleAsync(InvokeCodePathCommand command, CancellationToken ct = default)
    {
        var segments = command.Path?.Split('/') ?? [];
        if (string.IsNullOrWhiteSpace(command.Package) || command.Package.Length > 120 || segments.Length != 2 || segments[0] is not ("jobs" or "workflows") || string.IsNullOrWhiteSpace(segments[1]) || segments[1].Length > 120 || command.Input.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Provide a package, a jobs/key or workflows/key path, and a JSON object input.");
        }

        var kind = segments[0] == "jobs" ? "job" : "workflow";
        var id = await store.ResolveAsync(command.ProjectId, command.Package, kind, segments[1], ct);
        if (kind == "job")
        {
            var run = await jobs.EnqueueAsync(command.ProjectId, id, command.Input.GetRawText(), ct: ct);
            return new(kind, id, run.RunId, run.TrackingId, run.Status);
        }

        var workflow = await workflows.EnqueueAsync(command.ProjectId, id, command.Input.GetRawText(), ct: ct, maxAttempts: 1);
        return new(kind, id, workflow.ChainRunId, workflow.TrackingId, workflow.Status);
    }
}
