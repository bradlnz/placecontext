using System.Text.Json;
using PlaceContext.Application.Jobs;

namespace PlaceContext.Infrastructure.Workload.Native;

// Cluster app credentials are issued by Kubernetes service launches; never accept them in native mode.
internal sealed class NativeAppQueueGateway : IAppQueueGateway
{
	public Task<JobChainSubmission> SubmitAsync(string credential, Guid queueId, JsonElement payload, string idempotencyKey, CancellationToken ct) =>
		Task.FromException<JobChainSubmission>(new UnauthorizedAccessException());

	public Task<AppQueueResult?> GetAsync(string credential, Guid queueId, Guid trackingId, CancellationToken ct) =>
		Task.FromException<AppQueueResult?>(new UnauthorizedAccessException());
}
