using PlaceContext.Application.Cluster;
using PlaceContext.Application.DatabaseInspection;
using PlaceContext.Application.Features;

namespace PlaceContext.Application.Hosting;

/// <summary>Host-owned capability boundary for externally managed Cloud tenants.</summary>
public sealed record CloudTenantPolicy(bool ManagedTenant)
{
    public const string ConfigurationKey = "PlaceContext:Cloud:ManagedTenant";
    public void RequireSelfHosted(string feature)
    {
        if (ManagedTenant)
            throw new UnauthorizedAccessException(feature + " is managed by PlaceContext Cloud.");
    }

    public void EnsureDispatchAllowed(object request)
    {
        if (request is GetClusterInfoQuery or CreateAgentJoinTokenCommand
            or ListDatabaseTablesQuery or ReadDatabaseTableQuery or QueryDatabaseQuery)
            RequireSelfHosted("Infrastructure administration");
        if (request is CreateRoleCommand or UpdateRolePermissionsCommand or DeleteRoleCommand)
            RequireSelfHosted("Account roles");
    }
}
