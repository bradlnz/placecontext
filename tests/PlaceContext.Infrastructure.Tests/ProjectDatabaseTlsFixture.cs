using PlaceContext.Application.Secrets;
using PlaceContext.Domain.Repositories;
using static PlaceContext.Application.Connections.ProjectDatabaseSettings;

namespace PlaceContext.Infrastructure.Tests;

internal sealed class ProjectDatabaseTlsFixture(string? mode) : IProjectSecretRepository, ISecretProtector
{
	public Task<IReadOnlyDictionary<string, string>> GetCiphersAsync(Guid projectId, CancellationToken ct = default)
	{
		var values = new Dictionary<string, string>
		{
			[HostVariable] = "project-db.test",
			[UsernameVariable] = "project",
			[PasswordVariable] = "fixture-password",
		};
		if (mode is not null)
			values[SslModeVariable] = mode;
		return Task.FromResult<IReadOnlyDictionary<string, string>>(values);
	}

	public string Unprotect(string ciphertext) => ciphertext;
	public string Protect(string plaintext) => throw new NotSupportedException();
	public Task<IReadOnlyList<(string Name, DateTimeOffset CreatedAt)>> ListAsync(Guid projectId, CancellationToken ct = default)
		=> throw new NotSupportedException();
	public Task AddAsync(Guid projectId, string name, string cipher, DateTimeOffset now, CancellationToken ct = default)
		=> throw new NotSupportedException();
	public Task DeleteAsync(Guid projectId, string name, CancellationToken ct = default)
		=> throw new NotSupportedException();
}
