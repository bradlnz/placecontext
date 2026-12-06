using Microsoft.EntityFrameworkCore;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Jobs;
using PlaceContext.Domain.Entities;

namespace PlaceContext.Infrastructure.Persistence;

public sealed class DbDashboardJobActivityReader(AppDbContext db) : IDashboardJobActivityReader
{
	private const int VisiblePerGroup = 5;

	public async Task<IReadOnlyList<DashboardJobActivityView>> ListAsync(Guid projectId, DateTimeOffset now,
		bool includeApprovals, CancellationToken ct)
	{
		await db.EnsureProjectAccessAsync(projectId, ct);

		var jobs = from run in db.JobRuns.AsNoTracking()
			join job in db.Jobs.AsNoTracking() on run.JobId equals job.Id
			where run.ProjectId == projectId && job.ProjectId == projectId && run.FinishedAt == null
				&& (run.Status == nameof(JobRunStatus.Queued) || run.Status == nameof(JobRunStatus.Running))
			select new { run.Id, run.JobId, job.Name, run.StartedAt, run.Status };

		var pending = db.Set<ExecutionApprovalRow>().AsNoTracking()
			.Where(approval => approval.ProjectId == projectId && approval.Status == "Pending" && approval.ExpiresAt > now)
			.GroupBy(approval => approval.RunId)
			.Select(group => new { RunId = group.Key, Deadline = group.Min(approval => approval.ExpiresAt) });

		List<DashboardJobActivityView> approvals = [];
		if (includeApprovals)
		{
			approvals = await (from job in jobs
				join approval in pending on job.Id equals approval.RunId
				orderby approval.Deadline, job.Id
				select new DashboardJobActivityView(job.Id, job.JobId, job.Name,
					job.Status == nameof(JobRunStatus.Queued) ? JobRunStatus.Queued : JobRunStatus.Running,
					job.StartedAt, approval.Deadline))
				.Take(VisiblePerGroup).ToListAsync(ct);
			jobs = jobs.Where(job => !pending.Any(approval => approval.RunId == job.Id));
		}

		var active = await jobs.OrderByDescending(job => job.StartedAt).ThenBy(job => job.Id)
			.Select(job => new DashboardJobActivityView(job.Id, job.JobId, job.Name,
				job.Status == nameof(JobRunStatus.Queued) ? JobRunStatus.Queued : JobRunStatus.Running,
				job.StartedAt, null))
			.Take(VisiblePerGroup).ToListAsync(ct);

		return [.. approvals, .. active];
	}
}
