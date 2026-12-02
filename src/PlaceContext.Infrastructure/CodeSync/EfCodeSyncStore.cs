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
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.Infrastructure.Build;

namespace PlaceContext.Infrastructure.CodeSync;
public sealed class EfCodeSyncStore(AppDbContext db, ICommandHandler<CreateJobCommand, JobView> createJob, ICommandHandler<UpdateJobCommand, JobView> updateJob, ICommandHandler<CreateJobChainCommand, JobChainView> createWorkflow, ICommandHandler<UpdateJobChainCommand, JobChainView> updateWorkflow, IChainQueueService queues, DbProjectAgentStore? agentStore = null) : ICodeSyncStore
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
		var orderedWorkflows = CodeManifestMapping.OrderWorkflows(manifest);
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

			var agentIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
			var definitions = manifest.Agents ?? [];
			foreach (var agent in definitions)
				agentIds.Add(agent.Key, entries.SingleOrDefault(e => e.Kind == "agent" && e.Key == agent.Key)?.Id ?? Guid.NewGuid());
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

			var workflowTargets = new Dictionary<string, CodeManifestMapping.WorkflowTarget>(StringComparer.Ordinal);
			var workflowResults = new Dictionary<string, CodeSyncItem>(StringComparer.Ordinal);
			foreach (var workflow in orderedWorkflows)
            {
                var stages = workflow.Steps.Select(step => CodeManifestMapping.ToStage(step, jobIds, agentIds, workflowTargets)).ToArray();
                var prior = entries.SingleOrDefault(entry => entry.Kind == "workflow" && entry.Key == workflow.Key);
                var stageJobIds = stages.Select(stage => stage.JobIds).ToArray();
				var stageAgents = workflow.Steps.Any(step => step.AgentKey is not null)
					? stages.Select(stage => (stage.Action as LoopChainAction)?.AgentId).ToArray()
					: null;
				var children = stages.Select(stage => stage.Action).OfType<SubWorkflowChainAction>()
					.Select(child => new { child.WorkflowId, child.WorkflowName }).ToArray();
				var desired = children.Length > 0
					? Fingerprint(new { Definition = workflow, Jobs = stageJobIds, Agents = stageAgents, Children = children })
					: stageAgents is not null
						? Fingerprint(new { Definition = workflow, Jobs = stageJobIds, Agents = stageAgents })
						: Fingerprint(new { Definition = workflow, Jobs = stageJobIds });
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

				workflowTargets.Add(workflow.Key, new(id, workflow.Name));
				workflowResults.Add(workflow.Key, new("workflow", workflow.Key, id, unchanged ? "unchanged" : exists ? "updated" : "created"));
			}

			result.AddRange(manifest.Workflows.Select(workflow => workflowResults[workflow.Key]));
			var workflowIds = workflowTargets.ToDictionary(pair => pair.Key, pair => pair.Value.Id, StringComparer.Ordinal);

			if (manifest.Queues is { Count: > 0 } queueDefinitions)
			{
				await ReconcileQueuesAsync(projectId, queueDefinitions, workflowIds, entries, result, ct);
			}
			if (definitions.Count > 0)
				await ReconcileAgentsAsync(projectId, definitions, agentIds, workflowIds, entries, result, overwrite, ct);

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

	private async Task ReconcileAgentsAsync(Guid projectId, IReadOnlyList<CodeAgentDefinition> definitions,
		IReadOnlyDictionary<string, Guid> agentIds, IReadOnlyDictionary<string, Guid> workflowIds,
		List<Entry> entries, List<CodeSyncItem> result, bool overwrite, CancellationToken ct)
	{
		var store = agentStore ?? throw new InvalidOperationException("Project agent sync is not configured.");
		var (row, catalog) = await store.LoadForCodeSyncAsync(db, projectId, ct);
		var changed = false;
		foreach (var definition in definitions)
		{
			var id = agentIds[definition.Key];
			var prior = entries.SingleOrDefault(entry => entry.Kind == "agent" && entry.Key == definition.Key);
			var index = catalog.Agents.FindIndex(profile => profile.Id == id);
			var current = index < 0 ? null : catalog.Agents[index];
			var existingHash = current is null ? null : Fingerprint(current);
			if (prior is not null && (current is null || existingHash != prior.AppliedHash) && !overwrite)
				throw new CodeSyncConflictException($"Agent '{definition.Key}' was edited or deleted outside code sync. Review the change and sync with overwrite=true to replace it.");
			var profile = definition.ToProfile(id, definition.ParentKey is { } parent ? agentIds[parent] : null,
				(definition.WorkflowKeys ?? []).Select(key => workflowIds[key]));
			var hash = Fingerprint(profile);
			if (prior is not null && existingHash == hash && prior.DesiredHash == hash && prior.AppliedHash == hash)
			{
				result.Add(new("agent", definition.Key, id, "unchanged"));
				continue;
			}
			if (index < 0) catalog.Agents.Add(profile);
			else catalog.Agents[index] = profile;
			entries.RemoveAll(entry => entry.Kind == "agent" && entry.Key == definition.Key);
			entries.Add(new("agent", definition.Key, id, hash, hash));
			result.Add(new("agent", definition.Key, id, index < 0 ? "created" : "updated"));
			changed = true;
		}
		if (changed)
			await store.SaveForCodeSyncAsync(db, row, catalog, ct);
	}

    private static string Fingerprint(object value)
    {
        var node = JsonSerializer.SerializeToNode(value)!.AsObject();
        node.Remove("CreatedAt");
        node.Remove("UpdatedAt");
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(node)));
    }
}
