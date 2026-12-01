using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlaceContext.Application.Jobs;
using PlaceContext.Application.Secrets;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Infrastructure.Persistence;

/// <summary>
/// Read side for the run-status watcher: compact projections of the tenant's in-flight runs and
/// the runs that recently reached a terminal status. Deliberately never selects the shard/artifact
/// JSON blobs — this runs on a short tick. Tenant isolation comes from the global query filters.
/// </summary>
public sealed class DbRunStatusReader : IRunStatusReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;

    private readonly IDataEncryptor _encryptor;

    public DbRunStatusReader(AppDbContext db, IDataEncryptor encryptor) => (_db, _encryptor) = (db, encryptor);

    public async Task<IReadOnlyList<JobRunStatusRow>> ListJobRunsAsync(
        DateTimeOffset finishedSince, CancellationToken ct = default)
    {
        var rows = await (
                from r in _db.JobRuns.AsNoTracking()
                where r.Status == nameof(JobRunStatus.Running) || r.Status == nameof(JobRunStatus.Queued)
                    || (r.FinishedAt != null && r.FinishedAt >= finishedSince)
                join j in _db.Jobs.AsNoTracking() on r.JobId equals j.Id into jobs
                from j in jobs.DefaultIfEmpty()
                select new
                {
                    r.Id,
                    r.JobId,
                    JobName = (string?)j.Name,
                    r.ProjectId,
                    r.Status,
                    r.StartedAt,
                    r.FinishedAt
                })
            .ToListAsync(ct);

        return rows.Select(r => new JobRunStatusRow(
                r.Id, r.JobId, r.JobName ?? "job", r.ProjectId,
                Enum.TryParse<JobRunStatus>(r.Status, out var s) ? s : JobRunStatus.Failed,
                r.StartedAt, r.FinishedAt))
            .ToList();
    }

    public async Task<IReadOnlyList<ChainRunStatusRow>> ListChainRunsAsync(
        DateTimeOffset finishedSince, CancellationToken ct = default)
    {
        var rows = await _db.ChainRuns.AsNoTracking()
            .Where(r => r.Status == nameof(ChainRunStatus.Running)
                || r.Status == nameof(ChainRunStatus.Waiting)
                || r.Status == nameof(ChainRunStatus.AwaitingInput)
				|| r.Status == ChainRunRow.AwaitingTimedInput
                || (r.FinishedAt != null && r.FinishedAt >= finishedSince))
            .Select(r => new { r.Id, r.ChainId, r.ChainName, r.ProjectId, r.Status, r.StepsJson, r.StartedAt, r.FinishedAt })
            .ToListAsync(ct);

        return rows.Select(r =>
        {
            var steps = ParseSteps(_encryptor.Unprotect(r.StepsJson, IDataEncryptor.Purpose.ChainRun));
            return new ChainRunStatusRow(
                r.Id, r.ChainId, r.ChainName, r.ProjectId,
                r.Status == ChainRunRow.AwaitingTimedInput ? ChainRunStatus.AwaitingInput
					: Enum.TryParse<ChainRunStatus>(r.Status, out var s) ? s : ChainRunStatus.Failed,
                TotalSteps: steps.Count,
                FinishedSteps: steps.Count(st => st.Status is not (nameof(ChainStepStatus.Pending)) and not (nameof(ChainStepStatus.Running))),
                CurrentStepName: steps.FirstOrDefault(st => st.Status == nameof(ChainStepStatus.Running))?.JobName,
                StepRunIds: steps.Where(st => st.RunId is { } id && id != Guid.Empty).Select(st => st.RunId!.Value).ToList(),
                r.StartedAt, r.FinishedAt);
        }).ToList();
    }

    private static List<StepStatusJson> ParseSteps(string stepsJson)
    {
        try
        {
            return JsonSerializer.Deserialize<List<StepStatusJson>>(stepsJson, Json) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private sealed class StepStatusJson
    {
        public string JobName { get; set; } = "";
        public Guid? RunId
        {
            get; set;
        }
        public string Status { get; set; } = "";
    }
}
