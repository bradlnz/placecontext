using PlaceContext.Application.Workload;

namespace PlaceContext.Infrastructure.Workload.Native;

internal sealed class ClusterRequiredWorkloadRunner : IWorkloadRunner
{
	public Task<WorkloadRunResult> RunAsync(WorkloadRunRequest request, CancellationToken ct = default) =>
		Task.FromException<WorkloadRunResult>(new InvalidOperationException(
			"Native mode can run SDK jobs but cannot launch isolated jobs. Use the cluster runtime for this job."));

	public Task CancelAsync(string correlationId, CancellationToken ct = default) =>
		Task.CompletedTask; // This adapter never starts a workload.
}
