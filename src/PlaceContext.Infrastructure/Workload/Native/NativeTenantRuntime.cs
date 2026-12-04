using PlaceContext.Application.Tenancy;

namespace PlaceContext.Infrastructure.Workload.Native;

internal sealed class NativeTenantRuntime : ITenantRuntime
{
	public Task<string> EnsureAsync(Guid tenantId, CancellationToken ct = default)
	{
		ct.ThrowIfCancellationRequested();
		ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
		// Tenant and project isolation still comes from the database, not a Kubernetes namespace.
		return Task.FromResult("native");
	}
}
