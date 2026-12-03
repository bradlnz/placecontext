using PlaceContext.Application.Access;

namespace PlaceContext.Application.Tests;

internal sealed class WorkflowActivityTestPermissions : IPermissionService
{
	public string? Denied { get; set; }
	public Task<bool> HasAsync(string permission, CancellationToken ct = default) => Task.FromResult(Denied != permission);
	public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default) => throw new NotSupportedException();
	public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default) => throw new NotSupportedException();
}
