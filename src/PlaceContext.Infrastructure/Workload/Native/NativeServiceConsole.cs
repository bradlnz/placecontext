using PlaceContext.Application.Workload;

namespace PlaceContext.Infrastructure.Workload.Native;

internal sealed class NativeServiceConsole : IServiceConsole
{
	public Task<IReadOnlyList<ServiceInstance>> ListAsync(Guid projectId, CancellationToken ct = default) =>
		Task.FromResult<IReadOnlyList<ServiceInstance>>([]);

	public Task<Guid> LaunchAsync(Guid projectId, ServiceLaunch service, CancellationToken ct = default) =>
		Task.FromException<Guid>(new InvalidOperationException("Launching services requires the cluster runtime."));

	public Task<ServiceCode?> GetCodeAsync(Guid projectId, Guid serviceId, CancellationToken ct = default) =>
		Task.FromResult<ServiceCode?>(null);

	public Task UpdateCodeAsync(Guid projectId, Guid serviceId, ServiceCode code, CancellationToken ct = default) =>
		Task.FromException(new KeyNotFoundException());

	public Task ControlAsync(Guid projectId, Guid serviceId, string action, CancellationToken ct = default) =>
		Task.FromException(new KeyNotFoundException());

	public Task<string> LogsAsync(Guid projectId, Guid serviceId, CancellationToken ct = default) =>
		Task.FromException<string>(new KeyNotFoundException());

	public Task<Uri> GetSsoEndpointAsync(Guid projectId, Guid serviceId, CancellationToken ct = default) =>
		Task.FromException<Uri>(new KeyNotFoundException());
}
