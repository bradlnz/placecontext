using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.TestSupport;

/// <summary>In-memory chain-run store. Records every persisted snapshot of each run's step
/// statuses, so tests can assert the pipeline progression (pending → running → outcome) that the
/// portal observes while a chain executes.</summary>
public sealed class InMemoryChainRunRepository : IChainRunRepository
{
    private readonly Dictionary<Guid, ChainRun> _runs = new();

    /// <summary>Step-status snapshots in the order they were saved, e.g. "Running,Pending".</summary>
    public List<string> SavedStepSnapshots { get; } = new();

    public Task AddAsync(ChainRun run, CancellationToken ct = default)
    {
        _runs[run.Id] = run;
        SavedStepSnapshots.Add(Snapshot(run));
        return Task.CompletedTask;
    }

    public Task UpdateAsync(ChainRun run, CancellationToken ct = default)
    {
        _runs[run.Id] = run;
        SavedStepSnapshots.Add(Snapshot(run));
        return Task.CompletedTask;
    }

    public Task<ChainRun?> GetByIdAsync(Guid chainRunId, CancellationToken ct = default)
        => Task.FromResult(_runs.TryGetValue(chainRunId, out var r) ? r : null);

    public Task<IReadOnlyList<ChainRun>> ListForChainAsync(Guid chainId, int take, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ChainRun>>(_runs.Values
            .Where(r => r.ChainId == chainId)
            .OrderByDescending(r => r.StartedAt)
            .Take(take)
            .ToList());

	public Task<IReadOnlyList<ChainRunActivity>> ListProjectActivityAsync(Guid projectId, bool includeInput, CancellationToken ct = default, int take = 5)
	{
		var projectRuns = _runs.Values.Where(run => run.ProjectId == projectId && run.FinishedAt is null)
			.OrderByDescending(run => run.StartedAt).ThenBy(run => run.Id);
		var activity = projectRuns.Where(run => run.Status is ChainRunStatus.Running or ChainRunStatus.Waiting).Take(Math.Clamp(take, 1, 25))
			.Select(run => new ChainRunActivity(run.Id, run.ChainId, run.ChainName, run.Status, run.StartedAt, null));
		if (includeInput)
			activity = activity.Concat(projectRuns.Where(run => run.Status == ChainRunStatus.AwaitingInput && run.InputRequestJson is not null)
				.Take(Math.Max(30, Math.Clamp(take, 1, 25) * 6)).Select(run => new ChainRunActivity(run.Id, run.ChainId, run.ChainName, run.Status, run.StartedAt, run.InputRequestJson)));
		return Task.FromResult<IReadOnlyList<ChainRunActivity>>(activity.ToArray());
	}

    public Task<IReadOnlyList<ChainRun>> ListRecentAsync(int take, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ChainRun>>(_runs.Values
            .OrderByDescending(r => r.StartedAt)
            .Take(take)
            .ToList());

    private static string Snapshot(ChainRun run)
        => string.Join(",", run.Steps.Select(s => s.Status.ToString()));
}
