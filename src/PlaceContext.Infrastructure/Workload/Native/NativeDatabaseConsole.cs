using PlaceContext.Application.Workload;

namespace PlaceContext.Infrastructure.Workload.Native;

internal sealed class NativeDatabaseConsole : IDatabaseConsole
{
	public Task<IReadOnlyList<DatabaseInstance>> ListAsync(Guid projectId, CancellationToken ct = default) =>
		Task.FromResult<IReadOnlyList<DatabaseInstance>>([]);

	public Task CreateAsync(Guid projectId, DatabaseLaunch database, CancellationToken ct = default) =>
		Task.FromException(new InvalidOperationException("Provisioning database services requires the cluster runtime."));

	public Task ControlAsync(Guid projectId, Guid databaseId, string action, CancellationToken ct = default) =>
		Task.FromException(new KeyNotFoundException());

	public Task<string> LogsAsync(Guid projectId, Guid databaseId, CancellationToken ct = default) =>
		Task.FromException<string>(new KeyNotFoundException());

	public Task<DatabaseQueryResult> QueryAsync(Guid projectId, Guid databaseId, string query, string? cursor = null, CancellationToken ct = default) =>
		Task.FromException<DatabaseQueryResult>(new KeyNotFoundException());
}
