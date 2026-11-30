using PlaceContext.Application.Cqrs;

namespace PlaceContext.Application.CodeSync;
public sealed class SdkWorkerHandler(ISdkWorkQueue queue) : ICommandHandler<SdkWorkerCommand, SdkWorkerReply>
{
    public async Task<SdkWorkerReply> HandleAsync(SdkWorkerCommand command, CancellationToken ct = default)
    {
        if (command.Action == "claim")
        {
            if (string.IsNullOrWhiteSpace(command.Package) || command.Package.Length > 120)
            {
                throw new ArgumentException("SDK package is required.");
            }

            return new(true, await queue.ClaimAsync(command.ProjectId, command.Package, ct));
        }

        if (command.Id == Guid.Empty || command.Lease == Guid.Empty)
        {
            throw new ArgumentException("An invocation and lease are required.");
        }

        if (command.Action == "heartbeat")
        {
            return new(await queue.HeartbeatAsync(command.ProjectId, command.Id, command.Lease, ct));
        }

        if (command.Action == "complete")
        {
            if (command.Error?.Length > 4000 || (command.Error is null && command.Output.ValueKind == System.Text.Json.JsonValueKind.Undefined))
            {
                throw new ArgumentException("Return a JSON result or an error of up to 4,000 characters.");
            }

            return new(await queue.CompleteAsync(command.ProjectId, command.Id, command.Lease, command.Output, command.Error, ct));
        }

        throw new ArgumentException("Unknown SDK worker operation.");
    }
}
