using PlaceContext.Domain.Entities;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Domain.Repositories;

/// <summary>Persistence of <see cref="ChainRun"/> records (tenant-filtered) — the pipeline history.</summary>
public interface IChainRunRepository
{
    Task AddAsync(ChainRun run, CancellationToken ct = default);
    Task UpdateAsync(ChainRun run, CancellationToken ct = default);
    Task<ChainRun?> GetByIdAsync(Guid chainRunId, CancellationToken ct = default);

    /// <summary>A chain's runs, newest first.</summary>
    Task<IReadOnlyList<ChainRun>> ListForChainAsync(Guid chainId, int take, CancellationToken ct = default);

    /// <summary>Recent identities and versions; omit unchanged details where revisions are supported.</summary>
    async Task<IReadOnlyList<ChainRunPollSnapshot>> PollForChainAsync(
        Guid chainId, int take, IReadOnlyDictionary<Guid, string> knownRevisions, CancellationToken ct = default)
        => (await ListForChainAsync(chainId, take, ct))
            .Select(run => new ChainRunPollSnapshot(run.Id, null, run)).ToArray();

	/// <summary>Bounded metadata for active runs and, when authorized, pending input candidates.</summary>
	Task<IReadOnlyList<ChainRunActivity>> ListProjectActivityAsync(Guid projectId, bool includeInput, CancellationToken ct = default, int take = 5);

    /// <summary>The most recent chain runs across every chain and project (tenant-scoped), newest
    /// first — the cross-project Observability/Cluster chain lens.</summary>
    Task<IReadOnlyList<ChainRun>> ListRecentAsync(int take, CancellationToken ct = default);
}
