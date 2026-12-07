using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlaceContext.Application.Secrets;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Infrastructure.Persistence;

public sealed class EfChainRunRepository : IChainRunRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;
    private readonly IDataEncryptor _encryptor;
    private static string Purpose => IDataEncryptor.Purpose.ChainRun;

    public EfChainRunRepository(AppDbContext db, IDataEncryptor encryptor)
        => (_db, _encryptor) = (db, encryptor);

    public async Task AddAsync(ChainRun run, CancellationToken ct = default)
        => await _db.ChainRuns.AddAsync(ToRow(run), ct);

    public async Task UpdateAsync(ChainRun run, CancellationToken ct = default)
    {
        var existing = await _db.ChainRuns.FindAsync(new object[] { run.Id }, ct);
        if (existing is null)
        {
            return;
        }
        if (existing.Status == nameof(ChainRunStatus.Cancelled) && run.Status != ChainRunStatus.Cancelled)
        {
            throw new DbUpdateConcurrencyException("The workflow was cancelled before this update.");
        }
        existing.Status = StoreStatus(run);
        existing.StepsJson = Encrypt(JsonSerializer.Serialize(run.Steps.Select(StepJson.From), Json));
        existing.FinalOutput = EncryptNullable(run.FinalOutput);
        existing.FinishedAt = run.FinishedAt;
        existing.ResumeAt = run.ResumeAt;
        existing.ResumeStageIndex = run.ResumeStageIndex;
        existing.ContinuationOverrides = EncryptNullable(run.ContinuationOverridesJson);
        existing.InputRequest = EncryptNullable(run.InputRequestJson);
        if (run.Status != ChainRunStatus.Running)
        {
            existing.ContinuationClaimedAt = null;
            existing.ContinuationClaimedBy = null;
        }
    }

    public async Task<ChainRun?> GetByIdAsync(Guid chainRunId, CancellationToken ct = default)
    {
        var row = await _db.ChainRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == chainRunId, ct);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ChainRun>> ListForChainAsync(Guid chainId, int take, CancellationToken ct = default)
    {
        var rows = await _db.ChainRuns.AsNoTracking()
            .Where(r => r.ChainId == chainId)
            .OrderByDescending(r => r.StartedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
        return rows.Select(ToDomain).ToList();
    }

    public async Task<IReadOnlyList<ChainRunPollSnapshot>> PollForChainAsync(
        Guid chainId, int take, IReadOnlyDictionary<Guid, string> knownRevisions, CancellationToken ct = default)
    {
        if (!_db.Database.IsNpgsql())
        {
            return (await ListForChainAsync(chainId, take, ct))
                .Select(run => new ChainRunPollSnapshot(run.Id, null, run)).ToArray();
        }

        // Keep the normal scoped EF predicate. xmin is PostgreSQL's row version, including updates
        // made by SQL workers (for example input submission); there is no application-side counter
        // to miss or schema column to migrate. This query does not retrieve any encrypted payloads.
        var scoped = _db.ChainRuns.AsNoTracking().Where(row => row.ChainId == chainId);
        var revisions = _db.Database.SqlQuery<RunRevision>(
            $"""SELECT "Id", xmin::text AS "Revision" FROM chain_runs""");
        var recent = scoped.OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.Id)
            .Take(Math.Clamp(take, 1, 200));
        var stamps = await (from row in recent
                            join stamp in revisions on row.Id equals stamp.Id
                            orderby row.StartedAt descending, row.Id descending
                            select stamp).ToListAsync(ct);
        var changedIds = stamps.Where(stamp => !knownRevisions.TryGetValue(stamp.Id, out var known)
                                              || known != stamp.Revision)
            .Select(stamp => stamp.Id).ToArray();
        if (changedIds.Length == 0)
        {
            return stamps.Select(stamp => new ChainRunPollSnapshot(stamp.Id, stamp.Revision, null)).ToArray();
        }

        var changed = (await scoped.Where(row => changedIds.Contains(row.Id)).ToListAsync(ct))
            .ToDictionary(row => row.Id);
        var result = new List<ChainRunPollSnapshot>(stamps.Count);
        foreach (var stamp in stamps)
        {
            if (changed.TryGetValue(stamp.Id, out var row))
            {
                // If a worker wrote between the stamp and detail queries, the next poll rereads
                // that entry once; it cannot permanently hide the newer revision.
                result.Add(new(stamp.Id, stamp.Revision, ToDomain(row)));
                continue;
            }
            if (knownRevisions.TryGetValue(stamp.Id, out var known) && known == stamp.Revision)
            {
                result.Add(new(stamp.Id, stamp.Revision, null));
            }
        }
        return result;
    }

    private sealed class RunRevision
    {
        public Guid Id { get; set; }
        public string Revision { get; set; } = "";
    }

	public async Task<IReadOnlyList<ChainRunActivity>> ListProjectActivityAsync(
		Guid projectId, bool includeInput, CancellationToken ct = default, int take = 5)
	{
		await _db.EnsureProjectAccessAsync(projectId, ct);
		take = Math.Clamp(take, 1, 25);
		var projectRuns = _db.ChainRuns.AsNoTracking()
			.Where(run => run.ProjectId == projectId && run.FinishedAt == null)
			.OrderByDescending(run => run.StartedAt).ThenBy(run => run.Id);

		var workflowIds = _db.JobChains.AsNoTracking().Where(workflow => workflow.ProjectId == projectId)
			.Select(workflow => workflow.Id);
		var activity = await projectRuns
			.Where(run => run.Status == nameof(ChainRunStatus.Running) || run.Status == nameof(ChainRunStatus.Waiting))
			.Select(run => new ChainRunActivity(run.Id, workflowIds.Contains(run.ChainId) ? run.ChainId : (Guid?)null, run.ChainName,
				run.Status == nameof(ChainRunStatus.Running) ? ChainRunStatus.Running : ChainRunStatus.Waiting,
				run.StartedAt, null))
			.Take(take).ToListAsync(ct);

		if (includeInput)
		{
			// Kind is encrypted inside the request. Bound the candidate scan separately from active runs.
			var candidates = await projectRuns.Where(run => run.InputRequest != null
					&& (run.Status == nameof(ChainRunStatus.AwaitingInput) || run.Status == ChainRunRow.AwaitingTimedInput))
				.Select(run => new { run.Id, WorkflowId = workflowIds.Contains(run.ChainId) ? run.ChainId : (Guid?)null,
					run.ChainName, run.StartedAt, run.InputRequest })
				.Take(Math.Max(30, take * 6)).ToListAsync(ct);
			activity.AddRange(candidates.Select(run => new ChainRunActivity(
				run.Id, run.WorkflowId, run.ChainName, ChainRunStatus.AwaitingInput, run.StartedAt, DecryptNullable(run.InputRequest))));
		}

		return activity;
	}

    public async Task<IReadOnlyList<ChainRun>> ListRecentAsync(int take, CancellationToken ct = default)
    {
        var rows = await _db.ChainRuns.AsNoTracking()
            .OrderByDescending(r => r.StartedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);
        return rows.Select(ToDomain).ToList();
    }

    private ChainRunRow ToRow(ChainRun r) => new()
    {
        Id = r.Id,
        ChainId = r.ChainId,
        InitiatedBy = r.InitiatedBy,
        ProjectId = r.ProjectId,
        ChainName = r.ChainName,
        Status = StoreStatus(r),
        StepsJson = Encrypt(JsonSerializer.Serialize(r.Steps.Select(StepJson.From), Json)),
        FinalOutput = EncryptNullable(r.FinalOutput),
        StartedAt = r.StartedAt,
        FinishedAt = r.FinishedAt,
        ResumeAt = r.ResumeAt,
        ResumeStageIndex = r.ResumeStageIndex,
        ContinuationOverrides = EncryptNullable(r.ContinuationOverridesJson),
        InputRequest = EncryptNullable(r.InputRequestJson),
    };

    private ChainRun ToDomain(ChainRunRow r)
    {
        var steps = (JsonSerializer.Deserialize<List<StepJson>>(Decrypt(r.StepsJson), Json) ?? new())
            .Select(s => s.ToDomain())
            .ToList();
        return ChainRun.Rehydrate(r.Id, r.ChainId, r.ProjectId, r.ChainName,
            r.Status == ChainRunRow.AwaitingTimedInput ? ChainRunStatus.AwaitingInput : Enum.Parse<ChainRunStatus>(r.Status),
			steps, DecryptNullable(r.FinalOutput),
            r.StartedAt, r.FinishedAt, r.ResumeAt, r.ResumeStageIndex,
            DecryptNullable(r.ContinuationOverrides), DecryptNullable(r.InputRequest), r.InitiatedBy);
    }

	private static string StoreStatus(ChainRun run) =>
		run.Status == ChainRunStatus.AwaitingInput && run.ResumeAt is not null
			? ChainRunRow.AwaitingTimedInput : run.Status.ToString();

    private string Encrypt(string value) => _encryptor.Protect(value, Purpose);
    private string Decrypt(string value) => _encryptor.Unprotect(value, Purpose);
    private string? EncryptNullable(string? value) => value is null ? null : Encrypt(value);
    private string? DecryptNullable(string? value) => value is null ? null : Decrypt(value);

    /// <summary>
    /// Wire shape of one persisted step. <c>StageIndex</c>/<c>BranchIndex</c> are nullable so rows
    /// written before fan-out existed (every step its own stage, no branch concept) still deserialize
    /// — <see cref="ToDomain"/> falls back to <c>StageIndex == Index, BranchIndex == 0</c>, exactly
    /// what a migrated linear chain's steps look like anyway. New rows always carry both explicitly
    /// (see the <c>AddChainRunStageIndex</c> migration, which also backfills existing rows).
    /// </summary>
    private sealed class StepJson
    {
        public int Index
        {
            get; set;
        }
        public int? StageIndex
        {
            get; set;
        }
        public int? BranchIndex
        {
            get; set;
        }
        public Guid JobId
        {
            get; set;
        }
        public string JobName { get; set; } = "";
        public Guid? RunId
        {
            get; set;
        }
        public string Status { get; set; } = "";
        public DateTimeOffset? StartedAt
        {
            get; set;
        }
        public DateTimeOffset? FinishedAt
        {
            get; set;
        }
        public string? ActionType
        {
            get; set;
        }
        public string? Provider
        {
            get; set;
        }
        public string? ExternalId
        {
            get; set;
        }
        public string? Error
        {
            get; set;
        }
        public int RetryCount { get; set; }
        public IReadOnlyList<AgentActivity>? AgentActivity { get; set; }
        public string? Output { get; set; }

        public static StepJson From(ChainStepRun s) => new()
        {
            Index = s.Index,
            StageIndex = s.StageIndex,
            BranchIndex = s.BranchIndex,
            JobId = s.JobId,
            JobName = s.JobName,
            RunId = s.RunId,
            Status = s.Status.ToString(),
            StartedAt = s.StartedAt,
            FinishedAt = s.FinishedAt,
            ActionType = s.ActionType,
            Provider = s.Provider,
            ExternalId = s.ExternalId,
            Error = s.Error,
            RetryCount = s.RetryCount,
            AgentActivity = s.AgentActivity,
            Output = s.Output,
        };

        public ChainStepRun ToDomain() => new(
            Index, StageIndex ?? Index, BranchIndex ?? 0, JobId, JobName, RunId,
            Enum.Parse<ChainStepStatus>(Status), StartedAt, FinishedAt,
            ActionType, Provider, ExternalId, Error, RetryCount, AgentActivity, Output);
    }
}
