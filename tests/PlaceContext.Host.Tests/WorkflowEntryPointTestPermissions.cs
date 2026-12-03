using PlaceContext.Application.Access;

namespace PlaceContext.Host.Tests;

internal sealed class WorkflowEntryPointTestPermissions(params string[] granted) : IPermissionService
{
	public Task<bool> HasAsync(string permission, CancellationToken ct = default)
		=> Task.FromResult(granted.Contains(permission));

	public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default)
		=> Task.FromResult<IReadOnlySet<string>>(granted.ToHashSet(StringComparer.Ordinal));

	public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default)
		=> GetEffectivePermissionsAsync(ct);
}
