using System.Text.Json;
using PlaceContext.Application.Workload;

namespace PlaceContext.Application.CodeSync;
public interface ISdkWorkQueue
{
    Task<Guid> EnqueueAsync(WorkloadRunRequest request, CancellationToken ct);
    Task<WorkloadRunResult?> ResultAsync(Guid id, CancellationToken ct);
    Task<bool> CancelAsync(string correlationId, CancellationToken ct);
    Task<SdkInvocation?> ClaimAsync(Guid projectId, string package, CancellationToken ct);
    Task<bool> HeartbeatAsync(Guid projectId, Guid id, Guid lease, CancellationToken ct);
    Task<bool> CompleteAsync(Guid projectId, Guid id, Guid lease, JsonElement output, string? error, CancellationToken ct);
}
