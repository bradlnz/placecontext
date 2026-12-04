using PlaceContext.Application.Cluster;

namespace PlaceContext.Infrastructure.Workload.Native;

internal sealed class NativeClusterStatus : IClusterInfoProvider, IClusterAdminPort
{
	public Task<ClusterInfo> GetClusterInfoAsync(CancellationToken ct = default) =>
		Task.FromResult(new ClusterInfo(IsRealCluster: false, Nodes: [], DesignatedMasterName: null, MasterApiUrl: null));

	public Task<PromoteMasterResult> PromoteToMasterAsync(string nodeName, CancellationToken ct = default) =>
		Task.FromResult(new PromoteMasterResult(nodeName, Succeeded: false, Message: "Native mode has no cluster nodes."));

	public Task<ClusterJoinMaterial?> GetJoinMaterialAsync(CancellationToken ct = default) =>
		Task.FromResult<ClusterJoinMaterial?>(null);

	public Task<ClusterJoinMaterial?> GetJoinMaterialAsync(string? tailscaleAuthKeyOverride, CancellationToken ct = default) =>
		GetJoinMaterialAsync(ct);
}
