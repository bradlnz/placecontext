using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;

namespace PlaceContext.Application.CodeSync;
public sealed class CodeRunHandler(ICodeSyncStore store, IJobRunSubmissionQueue jobs, IJobChainSubmissionQueue workflows, IDispatcher dispatcher) : ICommandHandler<CodeRunCommand, CodeRunReference>
{
    public async Task<CodeRunReference> HandleAsync(CodeRunCommand command, CancellationToken ct = default)
    {
        var run = command.Run;
        if (command.Action is not ("status" or "cancel") || run.Kind is not ("job" or "workflow") || run.RunId == Guid.Empty || run.TrackingId == Guid.Empty || run.DefinitionId == Guid.Empty)
        {
            throw new ArgumentException("Provide the run reference returned by invoke.");
        }

        await store.EnsureProjectAccessAsync(command.ProjectId, ct);
        async Task<string> StatusAsync()
        {
            if (run.Kind == "job")
            {
                var receipt = await jobs.GetAsync(command.ProjectId, run.DefinitionId, run.TrackingId, ct);
                if (receipt is null || receipt.RunId != run.RunId)
                {
                    throw new KeyNotFoundException("Run not found.");
                }

                var detail = await dispatcher.Query(new GetJobRunQuery(run.RunId), ct);
                return receipt.Status == "Cancelled" ? receipt.Status : detail?.Status ?? receipt.Status;
            }

            {
                var receipt = await workflows.GetAsync(run.TrackingId, ct);
                if (receipt is null || receipt.ProjectId != command.ProjectId || receipt.ChainId != run.DefinitionId || receipt.ChainRunId != run.RunId)
                {
                    throw new KeyNotFoundException("Run not found.");
                }

                var detail = await dispatcher.Query(new GetChainRunQuery(run.RunId), ct);
                return receipt.Status == "Cancelled" ? receipt.Status : detail?.Status ?? receipt.Status;
            }
        }

        var status = await StatusAsync();
        if (command.Action == "cancel" && status is not ("Succeeded" or "Partial" or "Failed" or "Expired"))
        {
            await store.CancelSubmissionAsync(command.ProjectId, run.Kind, run.TrackingId, ct);
            ICommand<bool> cancellation = run.Kind == "job" ? new CancelJobRunCommand(run.RunId) : new CancelChainRunCommand(run.RunId);
            await dispatcher.Send(cancellation, ct);
            status = "Cancelled";
        }

        return run with
        {
            Status = status
        };
    }
}
