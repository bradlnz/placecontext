using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Infrastructure.CodeSync;
public sealed class EfCodeSyncStore(AppDbContext db, ICommandHandler<CreateJobCommand, JobView> createJob, ICommandHandler<UpdateJobCommand, JobView> updateJob, ICommandHandler<CreateJobChainCommand, JobChainView> createWorkflow, ICommandHandler<UpdateJobChainCommand, JobChainView> updateWorkflow, IChainQueueService queues) : ICodeSyncStore
{
    private sealed record Entry(string Kind, string Key, Guid Id, string DesiredHash, string AppliedHash);
    public async Task EnsureProjectAccessAsync(Guid projectId, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        if (!await db.Projects.AnyAsync(row => row.Id == projectId, ct))
        {
            throw new KeyNotFoundException("Project not found.");
        }
    }

    public async Task<Guid> ResolveAsync(Guid projectId, string package, string kind, string key, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        var registration = await db.Set<CodePackageRow>().AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Name == package, ct) ?? throw new KeyNotFoundException("SDK package not found. Sync its definitions first.");
        var entry = JsonSerializer.Deserialize<List<Entry>>(registration.EntriesJson)!.SingleOrDefault(entry => entry.Kind == kind && entry.Key == key) ?? throw new KeyNotFoundException("Code path not found.");
        object? current = kind == "job" ? await db.Jobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == entry.Id && row.ProjectId == projectId, ct) : await db.JobChains.AsNoTracking().SingleOrDefaultAsync(row => row.Id == entry.Id && row.ProjectId == projectId, ct);
        if (current is null || Fingerprint(current) != entry.AppliedHash)
        {
            throw new CodeSyncConflictException("The definition was edited or deleted outside code sync. Review and explicitly overwrite on sync before invoking it.");
        }

        return entry.Id;
    }

    public async Task CancelSubmissionAsync(Guid projectId, string kind, Guid trackingId, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        var tenantId = await db.Projects.Where(row => row.Id == projectId).Select(row => row.TenantId).SingleAsync(ct);
        if (kind == "job")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE rpc_job_submissions SET "Status" = 'Cancelled', "FinishedAt" = now()
                WHERE "Id" = {trackingId} AND "TenantId" = {tenantId} AND "ProjectId" = {projectId}
                  AND "Status" IN ('Queued', 'Running')
                """, ct);
            return;
        }

        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE rpc_chain_submissions SET "Status" = 'Cancelled', "FinishedAt" = now()
                WHERE "Id" = {trackingId} AND "TenantId" = {tenantId} AND "ProjectId" = {projectId}
                  AND "Status" IN ('Queued', 'Running', 'Waiting', 'AwaitingInput', 'RetryPending')
                """, ct);
        }
    }

    public async Task<CodeSyncResult> ApplyAsync(Guid projectId, CodeManifest manifest, bool overwrite, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await db.EnsureProjectAccessAsync(projectId, ct);
            if (!await db.Projects.AnyAsync(project => project.Id == projectId, ct))
            {
                throw new KeyNotFoundException("Project not found.");
            }

            var package = await db.Set<CodePackageRow>().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Name == manifest.Package, ct);
            var entries = package is null ? [] : JsonSerializer.Deserialize<List<Entry>>(package.EntriesJson)!;
            var jobs = await db.Jobs.AsNoTracking().Where(job => job.ProjectId == projectId).ToDictionaryAsync(job => job.Id, ct);
            var workflows = await db.JobChains.AsNoTracking().Where(workflow => workflow.ProjectId == projectId).ToDictionaryAsync(workflow => workflow.Id, ct);
            var touched = manifest.Jobs.Select(job => ("job", job.Key)).Concat(manifest.Workflows.Select(workflow => ("workflow", workflow.Key))).ToHashSet();
            foreach (var entry in entries.Where(entry => touched.Contains((entry.Kind, entry.Key))))
            {
                object? current = entry.Kind == "job" ? jobs.GetValueOrDefault(entry.Id) : workflows.GetValueOrDefault(entry.Id);
                if (!overwrite && (current is null || Fingerprint(current) != entry.AppliedHash))
                {
                    throw new CodeSyncConflictException($"{entry.Kind} '{entry.Key}' was edited or deleted outside code sync. Review the change and sync with overwrite=true to replace it.");
                }
            }

            var result = new List<CodeSyncItem>();
            var jobIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var job in manifest.Jobs)
            {
                var prior = entries.SingleOrDefault(entry => entry.Kind == "job" && entry.Key == job.Key);
                var desired = Fingerprint(new { manifest.Package, Definition = job });
                var exists = prior is not null && jobs.ContainsKey(prior.Id);
                var unchanged = exists && prior!.DesiredHash == desired && prior.AppliedHash == Fingerprint(jobs[prior.Id]);
                var id = prior?.Id ?? Guid.Empty;
                if (!unchanged)
                {
                    var request = CodeManifestMapping.ToJobRequest(manifest, job);
                    var saved = exists ? await updateJob.HandleAsync(JobDefinitionMapper.ToUpdateCommand(id, request), ct) : await createJob.HandleAsync(JobDefinitionMapper.ToCreateCommand(projectId, request), ct);
                    id = saved.Id;
                    var row = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == id && item.ProjectId == projectId, ct);
                    entries.RemoveAll(entry => entry.Kind == "job" && entry.Key == job.Key);
                    entries.Add(new("job", job.Key, id, desired, Fingerprint(row)));
                }

                jobIds.Add(job.Key, id);
                result.Add(new("job", job.Key, id, unchanged ? "unchanged" : exists ? "updated" : "created"));
            }

			var workflowIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var workflow in manifest.Workflows)
            {
                var stages = workflow.Steps.Select(step => CodeManifestMapping.ToStage(step, jobIds)).ToArray();
                var prior = entries.SingleOrDefault(entry => entry.Kind == "workflow" && entry.Key == workflow.Key);
                var desired = Fingerprint(new { Definition = workflow, Jobs = stages.Select(stage => stage.JobIds).ToArray() });
                var exists = prior is not null && workflows.ContainsKey(prior.Id);
                var unchanged = exists && prior!.DesiredHash == desired && prior.AppliedHash == Fingerprint(workflows[prior.Id]);
                var id = prior?.Id ?? Guid.Empty;
                if (!unchanged)
                {
                    var stageJobs = stages.Select(stage => stage.JobIds).ToArray();
                    var gates = stages.Select(stage => stage.Gate).ToArray();
                    var actions = stages.Select(stage => stage.Action).ToArray();
                    var routings = stages.Select(stage => stage.Routing).ToArray();
                    var saved = exists
                        ? await updateWorkflow.HandleAsync(new(id, workflow.Name, workflow.Description, [], stageJobs, gates, actions, StageRoutings: routings), ct)
                        : await createWorkflow.HandleAsync(new(projectId, workflow.Name, workflow.Description, [], stageJobs, gates, actions, StageRoutings: routings), ct);
                    id = saved.Id;
                    var row = await db.JobChains.AsNoTracking().SingleAsync(item => item.Id == id && item.ProjectId == projectId, ct);
                    entries.RemoveAll(entry => entry.Kind == "workflow" && entry.Key == workflow.Key);
                    entries.Add(new("workflow", workflow.Key, id, desired, Fingerprint(row)));
                }

				workflowIds.Add(workflow.Key, id);
                result.Add(new("workflow", workflow.Key, id, unchanged ? "unchanged" : exists ? "updated" : "created"));
            }

			if (manifest.Queues is { Count: > 0 } definitions)
			{
				await ReconcileQueuesAsync(projectId, definitions, workflowIds, entries, result, ct);
			}

            if (package is null)
            {
                package = new CodePackageRow
                {
                    Id = Guid.NewGuid(),
                    ProjectId = projectId,
                    Name = manifest.Package
                };
                db.Add(package);
            }

            package.EntriesJson = JsonSerializer.Serialize(entries);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(manifest.Package, result);
        }
        catch (Exception ex)when (ex is DbUpdateConcurrencyException || (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState is "40001" or "23505")
        {
            throw new CodeSyncConflictException("Definitions changed during sync. Refresh and retry; no changes from this sync were committed.");
        }
    }

	private async Task ReconcileQueuesAsync(Guid projectId, IReadOnlyList<CodeQueueDefinition> definitions,
		IReadOnlyDictionary<string, Guid> workflowIds, List<Entry> entries, List<CodeSyncItem> result, CancellationToken ct)
	{
		var existing = (await queues.ListAsync(projectId, ct)).ToDictionary(queue => queue.Id);
		foreach (var definition in definitions)
		{
			var prior = entries.SingleOrDefault(entry => entry.Kind == "queue" && entry.Key == definition.Key);
			var current = prior is null ? null : existing.GetValueOrDefault(prior.Id);
			var chainId = workflowIds[definition.Workflow];
			if (prior is not null && (current is null || Fingerprint(current) != prior.AppliedHash))
			{
				throw new CodeSyncConflictException($"Queue '{definition.Key}' was edited or deleted outside code sync. Queue reconciliation never overwrites out-of-band changes.");
			}

			if (current is not null && current.ChainId != chainId)
			{
				throw new CodeSyncConflictException($"Queue '{definition.Key}' cannot switch workflows. Declare another queue and drain the existing queue.");
			}

			if (existing.Values.Any(queue => queue.Id != current?.Id &&
				string.Equals(queue.Name, definition.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
			{
				throw new CodeSyncConflictException($"Queue name '{definition.Name}' is already in use in this project. Choose a distinct name.");
			}

			var desired = Fingerprint(new { Definition = definition, ChainId = chainId });
			if (current is not null && prior!.DesiredHash == desired)
			{
				result.Add(new("queue", definition.Key, current.Id, "unchanged"));
				continue;
			}

			var saved = await queues.SaveAsync(current?.Id, projectId, chainId, definition.Name, definition.Enabled,
				definition.MessageTtlSeconds, definition.ReceiptRetentionDays, definition.MaxAttempts,
				definition.RetryDelaySeconds, definition.DeliveryDelaySeconds, ct);
			existing[saved.Id] = saved;
			entries.RemoveAll(entry => entry.Kind == "queue" && entry.Key == definition.Key);
			entries.Add(new("queue", definition.Key, saved.Id, desired, Fingerprint(saved)));
			result.Add(new("queue", definition.Key, saved.Id, current is null ? "created" : "updated"));
		}
	}

    private static string Fingerprint(object value)
    {
        var node = JsonSerializer.SerializeToNode(value)!.AsObject();
        node.Remove("CreatedAt");
        node.Remove("UpdatedAt");
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(node)));
    }
}
