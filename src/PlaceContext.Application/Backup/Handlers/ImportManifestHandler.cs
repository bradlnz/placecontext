using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Networking;
using PlaceContext.Application.Organization;
using PlaceContext.Application.Shared;
using PlaceContext.Application.Tenancy;
using PlaceContext.Application.Triggers;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

/// <summary>
/// Merge-imports a <see cref="BackupManifest"/>: creates what's missing, updates what matches by
/// natural key, never duplicates. Cross-references (a job chain's steps, a trigger's job, a mapping's
/// source) are old ids from the manifest — they're rewired through old→new maps built as each entity
/// kind is resolved, so import order is projects → jobs → (chains, triggers, data mappings). A
/// reference that doesn't resolve is skipped and reported, not thrown — a partially-portable manifest
/// (e.g. hand-edited, or from a workspace with entities this tenant doesn't have) still imports what it
/// can.
/// </summary>
public sealed class ImportManifestHandler : ICommandHandler<ImportManifestCommand, ImportResultView>
{
    private readonly IProjectRepository _projects;
    private readonly IJobRepository _jobs;
    private readonly IJobChainRepository _chains;
    private readonly IJobTriggerRepository _triggers;
    private readonly IEventRepository _events;
    private readonly IDataMappingRepository _mappings;
    private readonly ITenantSettingsPort _tenantSettings;
    private readonly ICronSchedule _cron;
    private readonly ICurrentTenant _tenant;
    private readonly IUnitOfWork _uow;
    private readonly IClock _clock;
    private readonly IWorkerNetworkService? _networks;
    private readonly IPermissionService? _permissions;

    public ImportManifestHandler(
        IProjectRepository projects, IJobRepository jobs, IJobChainRepository chains,
        IJobTriggerRepository triggers, IEventRepository events, IDataMappingRepository mappings,
        ITenantSettingsPort tenantSettings, ICronSchedule cron, ICurrentTenant tenant,
        IUnitOfWork uow, IClock clock, IWorkerNetworkService? networks = null, IPermissionService? permissions = null)
    {
        _projects = projects;
        _jobs = jobs;
        _chains = chains;
        _triggers = triggers;
        _events = events;
        _mappings = mappings;
        _tenantSettings = tenantSettings;
        _cron = cron;
        _tenant = tenant;
        _uow = uow;
        _clock = clock;
        _networks = networks;
        _permissions = permissions;
    }

    public async Task<ImportResultView> HandleAsync(ImportManifestCommand command, CancellationToken ct = default)
    {
        if (command.Mode != ImportMode.Merge)
        {
            throw new NotSupportedException($"Import mode '{command.Mode}' is not supported.");
        }
        var m = command.Manifest;
        if (m.WorkerNetworks.Count > 0 || m.NetworkAssignments.Count > 0)
        {
            if (_networks is null || _permissions is null || !await _permissions.HasAsync(Permission.SettingsManage, ct))
            {
                throw new UnauthorizedAccessException("Restoring worker networks requires network administration permission.");
            }
            foreach (var network in m.WorkerNetworks)
            {
                WorkerNetworkPolicy.ValidateNetwork(network.Name, network.Cidr, network.Groups);
            }
            foreach (var assignment in m.NetworkAssignments)
            {
                if (!m.WorkerNetworks.Any(network => network.Id == assignment.NetworkId
                                && network.Groups.Any(group => group.Id == assignment.GroupId)
                                && m.Jobs.Any(job => job.JobId == assignment.JobId && job.ProjectId == network.ProjectId)))
                {
                    throw new ArgumentException("The backup contains an invalid job network assignment.");
                }
            }
        }
        var now = _clock.UtcNow;
        var warnings = new List<string>();

        var (projectMap, projectsCreated, projectsUpdated) = await ImportProjectsAsync(m.Projects, now, ct);

        var (jobMap, jobsCreated, jobsUpdated, jobsSkipped) =
            await ImportJobsAsync(m.Jobs.Select(job => m.NetworkAssignments.Any(assignment => assignment.JobId == job.JobId)
                ? job with
                {
                    AllowNetworkEgress = false
                } : job).ToArray(), projectMap, now, warnings, ct);

        var (chainMap, chainsCreated, chainsUpdated, chainsSkipped) =
            await ImportChainsAsync(m.JobChains, projectMap, jobMap, now, warnings, ct);

        var (triggersCreated, triggersUpdated, triggersSkipped) =
            await ImportTriggersAsync(m.Triggers, jobMap, chainMap,
                m.JobChains.ToDictionary(chain => chain.ChainId, chain => chain.ProjectId), projectMap, now, warnings, ct);

        var (eventsCreated, eventsUpdated, eventsSkipped) =
            await ImportEventDefinitionsAsync(m.EventDefinitions, now, warnings, ct);

        var (mappingsCreated, mappingsUpdated, mappingsSkipped) =
            await ImportDataMappingsAsync(m.DataMappings, projectMap, jobMap, chainMap, now, warnings, ct);

        await _tenantSettings.ApplyAsync(_tenant.TenantId,
            new TenantSettingsSnapshot(m.TenantSettings.TimeZoneId, m.TenantSettings.BrandingJson, m.TenantSettings.GitHubLogin), ct);

        await _uow.SaveChangesAsync(ct);
        if (_networks is not null && m.WorkerNetworks.Count > 0)
        {
            // Imported jobs stay deny-egress if restoration stops before their VPC assignment is saved.
            foreach (var network in m.WorkerNetworks)
            {
                if (!projectMap.TryGetValue(network.ProjectId, out var projectId))
                {
                    continue;
                }
                var current = (await _networks.LoadAsync(projectId, ct)).Networks.FirstOrDefault(item => item.Name == network.Name && item.Cidr == network.Cidr);
                var restored = network with
                {
                    Id = current?.Id ?? Guid.NewGuid(),
                    ProjectId = projectId,
                    Version = current?.Version ?? 0,
                    Groups = network.Groups.Concat(current?.Groups.Where(group => network.Groups.All(imported => imported.Id != group.Id)) ?? []).ToArray()
                };
                await _networks.SaveAsync(restored, ct);
                foreach (var assignment in m.NetworkAssignments.Where(item => item.NetworkId == network.Id))
                {
                    if (jobMap.TryGetValue(assignment.JobId, out var job))
                    {
                        await _networks.AssignAsync(projectId, job.Id, restored.Id, assignment.GroupId, ct);
                    }
                }
            }
        }

        return new ImportResultView(
            projectsCreated, projectsUpdated,
            jobsCreated, jobsUpdated, jobsSkipped,
            chainsCreated, chainsUpdated, chainsSkipped,
            triggersCreated, triggersUpdated, triggersSkipped,
            eventsCreated, eventsUpdated, eventsSkipped,
            mappingsCreated, mappingsUpdated, mappingsSkipped,
            TenantSettingsApplied: true,
            Warnings: warnings);
    }

    // ── Projects: natural key = Path ─────────────────────────────────────────────────────────────

    private async Task<(Dictionary<Guid, Guid> Map, int Created, int Updated)> ImportProjectsAsync(
        IReadOnlyList<ProjectManifest> manifests, DateTimeOffset now, CancellationToken ct)
    {
        var map = new Dictionary<Guid, Guid>();
        int created = 0, updated = 0;

        foreach (var pm in manifests)
        {
            var path = ProjectPath.From(pm.Path);
            var existing = await _projects.GetByPathAsync(path, ct);
            if (existing is null)
            {
                var project = Project.Discover(path, ProjectName.From(pm.Name), now);
                project.Register(now);
                await _projects.AddAsync(project, ct);
                map[pm.ProjectId] = project.Id.Value;
                created++;
                continue;
            }
            if (existing.Name.Value != pm.Name.Trim())
            {
                existing.Rename(ProjectName.From(pm.Name));
                await _projects.UpdateAsync(existing, ct);
                updated++;
            }
            map[pm.ProjectId] = existing.Id.Value;
        }

        return (map, created, updated);
    }

    // ── Jobs: natural key = (ProjectId, Name) ────────────────────────────────────────────────────

    private async Task<(Dictionary<Guid, Job> Map, int Created, int Updated, int Skipped)> ImportJobsAsync(
        IReadOnlyList<JobManifest> manifests, Dictionary<Guid, Guid> projectMap, DateTimeOffset now,
        List<string> warnings, CancellationToken ct)
    {
        var jobMap = new Dictionary<Guid, Job>();
        var byProject = new Dictionary<Guid, List<Job>>();
        int created = 0, updated = 0, skipped = 0;

        foreach (var jm in manifests)
        {
            if (!projectMap.TryGetValue(jm.ProjectId, out var newProjectId))
            {
                warnings.Add($"Job '{jm.Name}': references an unresolved project — skipped.");
                skipped++;
                continue;
            }

            WorkloadSource mapSource;
            try
            {
                mapSource = WorkloadSourceResolver.ResolveRequired(
                    jm.MapImage, jm.MapRuntimeId, source: null, jm.MapEntrypoint, jm.MapFiles, parameterContext: "Map");
            }
            catch (ArgumentException ex)
            {
                warnings.Add($"Job '{jm.Name}': {ex.Message} — skipped.");
                skipped++;
                continue;
            }

            var mapSpec = new MapSpec(mapSource, jm.InputPayloads, jm.MapEnv);
            ReduceSpec? reduceSpec = null;
            var reduceSource = WorkloadSourceResolver.Resolve(
                jm.ReduceImage, jm.ReduceRuntimeId, source: null, jm.ReduceEntrypoint, jm.ReduceFiles, parameterContext: "Reduce");
            if (reduceSource is not null)
            {
                reduceSpec = new ReduceSpec(reduceSource, jm.ReduceEnv ?? new Dictionary<string, string>());
            }
            var policy = new ExitCodePolicy(jm.SuccessExitCodes, jm.PartialExitCodes);
            var parameters = JobParameterMapper.ToDomain(jm.Parameters);

            if (!byProject.TryGetValue(newProjectId, out var siblings))
            {
                siblings = (await _jobs.ListForProjectAsync(newProjectId, ct)).ToList();
                byProject[newProjectId] = siblings;
            }

            var match = siblings.FirstOrDefault(j => string.Equals(j.Name, jm.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                match.Update(jm.Name, jm.Description, mapSpec, reduceSpec, jm.ConcurrencyLimit, policy, now,
                    jm.AllowNetworkEgress, parameters: parameters, timeoutSeconds: jm.TimeoutSeconds,
                    postJobActions: jm.PostJobActions, returnType: jm.ReturnType, returnFileName: jm.ReturnFileName,
                    retryCount: jm.RetryCount, retryDelaySeconds: jm.RetryDelaySeconds, allowApiInvocation: jm.AllowApiInvocation);
                await _jobs.UpdateAsync(match, ct);
                jobMap[jm.JobId] = match;
                updated++;
                continue;
            }
            {
                var job = Job.Create(newProjectId, jm.Name, jm.Description, mapSpec, reduceSpec, jm.ConcurrencyLimit, policy, now,
                    allowNetworkEgress: jm.AllowNetworkEgress, parameters: parameters, timeoutSeconds: jm.TimeoutSeconds,
                    postJobActions: jm.PostJobActions, returnType: jm.ReturnType, returnFileName: jm.ReturnFileName,
                    retryCount: jm.RetryCount, retryDelaySeconds: jm.RetryDelaySeconds, allowApiInvocation: jm.AllowApiInvocation);
                await _jobs.AddAsync(job, ct);
                siblings.Add(job);
                jobMap[jm.JobId] = job;
                created++;
            }
        }

        return (jobMap, created, updated, skipped);
    }

    // ── Job chains: natural key = (ProjectId, Name); steps rewired through the job map ──────────

    private async Task<(Dictionary<Guid, Guid> Map, int Created, int Updated, int Skipped)> ImportChainsAsync(
        IReadOnlyList<JobChainManifest> manifests, Dictionary<Guid, Guid> projectMap, Dictionary<Guid, Job> jobMap,
        DateTimeOffset now, List<string> warnings, CancellationToken ct)
    {
        var chainMap = new Dictionary<Guid, Guid>();
        int created = 0, updated = 0, skipped = 0;

        var pending = manifests.ToList();
        var ordered = new List<JobChainManifest>();
        while (pending.Count > 0)
        {
            var ready = pending.Where(item => ManifestStages(item.Stages ?? []).SelectMany(stage => ReferencedWorkflows(stage.Action)).All(id =>
                ordered.Any(done => done.ChainId == id && done.ProjectId == item.ProjectId))).ToArray();
            if (ready.Length == 0)
            {
                warnings.Add("Skipped workflows with cyclic, missing or cross-project sub-workflow references.");
                skipped += pending.Count;
                break;
            }
            ordered.AddRange(ready);
            pending.RemoveAll(ready.Contains);
        }
        foreach (var cm in ordered)
        {
            if (!projectMap.TryGetValue(cm.ProjectId, out var newProjectId))
            {
                warnings.Add($"Chain '{cm.Name}': references an unresolved project — skipped.");
                skipped++;
                continue;
            }

            var stages = new List<ChainStage>();
            var dangling = false;
            void RestoreChainStages()
            {
                if (cm.Stages is { Count: > 0 })
                {
                    ChainStage RestoreStage(JobChainStageManifest stage)
                    {
                        var jobs = stage.JobIds.Select(id => jobMap.TryGetValue(id, out var job) ? job.Id : throw new KeyNotFoundException()).ToArray();
                        var branches = stage.ElseBranch?.Select(RestoreStage).ToArray();
                        var gate = stage.Gate?.Type == "condition" ? new ConditionGate(stage.Gate.Expression ?? "", branches, stage.Gate.ReviewQuestion) : ToGate(stage.Gate);
                        var action = stage.Action is { Type: SubWorkflowChainAction.ActionType } child
                            ? chainMap.TryGetValue(child.WorkflowId ?? Guid.Empty, out var childId)
                                ? new SubWorkflowChainAction(childId, child.WorkflowName ?? "Sub-workflow")
                                : throw new KeyNotFoundException()
                            : stage.Action is { Type: ParallelWorkflowsChainAction.ActionType } parallel
                                ? new ParallelWorkflowsChainAction((parallel.Branches ?? []).Select(branch => branch with
                                    { WorkflowId = chainMap.TryGetValue(branch.WorkflowId, out var id) ? id : throw new KeyNotFoundException() }).ToArray(), parallel.OutputField ?? "parallel_results")
                                : ToAction(stage.Action);
                        return new ChainStage(jobs, gate, action: action, executionPolicy: stage.ExecutionPolicy, routing: stage.Routing);
                    }
                    try { stages.AddRange(cm.Stages.Select(RestoreStage)); }
                    catch (KeyNotFoundException) { dangling = true; }
                    return;
                }
                foreach (var oldJobId in cm.StepJobIds)
                {
                    if (jobMap.TryGetValue(oldJobId, out var job))
                    {
                        stages.Add(ChainStage.Of(job.Id));
                        continue;
                    }
                    dangling = true;
                    break;
                }
            }
            RestoreChainStages();
            if (dangling)
            {
                warnings.Add($"Chain '{cm.Name}': a step references a job or sub-workflow that couldn't be imported — skipped.");
                skipped++;
                continue;
            }

            var siblings = await _chains.ListForProjectAsync(newProjectId, ct);
            var match = siblings.FirstOrDefault(c => string.Equals(c.Name, cm.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                match.Update(cm.Name, cm.Description, stages, now);
                await _chains.UpdateAsync(match, ct);
                chainMap[cm.ChainId] = match.Id;
                updated++;
                continue;
            }
            {
                var chain = JobChain.Create(newProjectId, cm.Name, cm.Description, stages, now);
                await _chains.AddAsync(chain, ct);
                chainMap[cm.ChainId] = chain.Id;
                created++;
            }
        }

        return (chainMap, created, updated, skipped);
    }

    private static IEnumerable<Guid> ReferencedWorkflows(ChainActionManifest? action) => action?.Type switch
    {
        SubWorkflowChainAction.ActionType => [action.WorkflowId ?? Guid.Empty],
        ParallelWorkflowsChainAction.ActionType => (action.Branches ?? []).Select(branch => branch.WorkflowId),
        _ => []
    };

    private static IEnumerable<JobChainStageManifest> ManifestStages(IEnumerable<JobChainStageManifest> stages)
        => stages.SelectMany(stage => new[] { stage }.Concat(ManifestStages(stage.ElseBranch ?? [])));

    private static ChainGate? ToGate(ChainGateManifest? gate) => gate?.Type switch
    {
        "wait" => new WaitGate(TimeSpan.FromSeconds(gate.DurationSeconds ?? 0)),
        "condition" => new ConditionGate(gate.Expression ?? "", ReviewQuestion: gate.ReviewQuestion),
        _ => null,
    };

    private static ChainAction? ToAction(ChainActionManifest? action) => action?.Type switch
    {
        ContainerBuildChainAction.ActionType => new ContainerBuildChainAction(action.Dockerfile ?? "", action.ContextField ?? "files", action.OutputField ?? "container_build", action.TimeoutSeconds, action.AllowNetwork),
        ContainerRunChainAction.ActionType => new ContainerRunChainAction(action.Image ?? "", action.ImageField ?? "", action.OutputField ?? "container_run", action.ContainerCommand, action.Port, action.MemoryMb, action.Cpus, action.TimeoutSeconds, action.AllowNetwork),
        VirtualMachineChainAction.ActionType => new VirtualMachineChainAction(action.ImageProfile ?? "", action.Command ?? "",
            action.OutputField ?? "qemu_result", action.MemoryMb, action.Cpus, action.TimeoutSeconds, action.AllowNetwork, action.PauseForLogin),
        QueryDataChainAction.ActionType => new QueryDataChainAction(action.Sql ?? "", action.OutputField ?? "query_data"),
        ScoringGateChainAction.ActionType => new ScoringGateChainAction(action.InputField ?? "", action.OutputField ?? "", action.Criteria ?? [], action.PassScore, action.MinimumConfidence, action.StopOnFailure),
        RepeatFlowChainAction.ActionType => new RepeatFlowChainAction(action.UntilCondition ?? "", action.MaxAttempts),
        LoopChainAction.HumanType or LoopChainAction.AgentType or LoopChainAction.TaskType or AgentStepMcp.PersistedActionType => new LoopChainAction(
            action.Type == AgentStepMcp.PersistedActionType ? LoopChainAction.TaskType : action.Type, action.Instructions ?? "", action.ResponseField ?? "", action.ResponseType ?? LoopChainAction.TextResponse,
            action.AgentProvider, action.ConnectionId, action.Model, action.AgentId,
			mcp: action.Type == AgentStepMcp.PersistedActionType
				? action.Mcp ?? throw new ArgumentException("Missing backup MCP tool restriction.")
				: null),
		ChainActionManifest.TimedHumanInput or ChainActionManifest.TimedAgentInput => new LoopChainAction(
			action.Type == ChainActionManifest.TimedHumanInput ? LoopChainAction.HumanType : LoopChainAction.AgentType,
			action.Instructions ?? "", action.ResponseField ?? "", action.ResponseType ?? LoopChainAction.TextResponse,
			action.AgentProvider, action.ConnectionId, action.Model, action.AgentId,
			action.ResponseTimeoutSeconds ?? throw new InvalidOperationException("Timed input requires a response timeout."),
			action.OnTimeoutStep),
        SendEmailChainAction.ActionType => new SendEmailChainAction(
            action.Recipient ?? "",
            action.RecipientName ?? "",
            action.Subject ?? "",
            action.Body ?? "",
            action.AttachmentPath ?? ""),
        SendSmsChainAction.ActionType => new SendSmsChainAction(
            action.Recipient ?? "",
            action.Body ?? ""),
        null => null,
        _ => throw new InvalidOperationException(
            $"Unsupported chain action '{action.Type}' in backup manifest."),
    };

    // ── Triggers: natural key = (JobId, Name) ───────────────────────────────────────────────────

    private async Task<(int Created, int Updated, int Skipped)> ImportTriggersAsync(
        IReadOnlyList<TriggerManifest> manifests, Dictionary<Guid, Job> jobMap, Dictionary<Guid, Guid> chainMap,
        Dictionary<Guid, Guid> workflowProjects, Dictionary<Guid, Guid> projectMap, DateTimeOffset now,
        List<string> warnings, CancellationToken ct)
    {
        int created = 0, updated = 0, skipped = 0;

        foreach (var tm in manifests)
        {
            if (tm.WorkflowId is { } oldWorkflowId)
            {
                if (!chainMap.TryGetValue(oldWorkflowId, out var workflowId)
                    || !workflowProjects.TryGetValue(oldWorkflowId, out var oldProjectId) || oldProjectId != tm.ProjectId
                    || !projectMap.TryGetValue(oldProjectId, out var projectId) || tm.Kind != "Schedule"
                    || string.IsNullOrWhiteSpace(tm.CronExpression) || !_cron.IsValid(tm.CronExpression)
                    || CurrentUser.Current is not { } owner)
                {
                    warnings.Add($"Schedule '{tm.Name}': workflow, cron expression or authenticated schedule owner is missing — skipped.");
                    skipped++; continue;
                }
                var existing = (await _triggers.ListForProjectAsync(projectId, ct))
                    .FirstOrDefault(trigger => trigger.WorkflowId == workflowId && string.Equals(trigger.Name, tm.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                var next = _cron.Next(tm.CronExpression, now, _tenant.TimeZoneId);
                if (existing is null)
                {
                    var schedule = JobTrigger.CreateWorkflowSchedule(projectId, workflowId, owner.Id, tm.Name, tm.CronExpression, next, now);
                    if (!tm.Enabled) schedule.Disable(now);
                    await _triggers.AddAsync(schedule, ct); created++;
                }
                else
                {
                    existing.Rename(tm.Name, now); existing.Reschedule(tm.CronExpression, next, now);
                    if (tm.Enabled && !existing.Enabled) existing.Enable(next, now);
                    else if (!tm.Enabled) existing.Disable(now);
                    await _triggers.UpdateAsync(existing, ct); updated++;
                }
                continue;
            }
            if (tm.JobId is not { } manifestJobId || !jobMap.TryGetValue(manifestJobId, out var job))
            {
                warnings.Add($"Trigger '{tm.Name}': references a job that couldn't be imported — skipped.");
                skipped++;
                continue;
            }
            if (!Enum.TryParse<TriggerKind>(tm.Kind, ignoreCase: true, out var kind))
            {
                warnings.Add($"Trigger '{tm.Name}': unknown kind '{tm.Kind}' — skipped.");
                skipped++;
                continue;
            }

            var siblings = await _triggers.ListForJobAsync(job.Id, ct);
            var match = siblings.FirstOrDefault(t => string.Equals(t.Name, tm.Name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                if (match.Kind != kind)
                {
                    // A trigger's kind is immutable once created — a manifest that flips schedule<->event
                    // for the same name can't be applied in place.
                    warnings.Add($"Trigger '{tm.Name}': kind changed from {match.Kind} to {tm.Kind} — kept existing.");
                    skipped++;
                    continue;
                }

                match.Rename(tm.Name, now);
                if (kind == TriggerKind.Schedule && !string.IsNullOrWhiteSpace(tm.CronExpression))
                {
                    var next = _cron.IsValid(tm.CronExpression) ? _cron.Next(tm.CronExpression, now, _tenant.TimeZoneId) : null;
                    match.Reschedule(tm.CronExpression, next, now);
                }
                void RestoreEnabledState()
                {
                    if (tm.Enabled && !match.Enabled)
                    {
                        match.Enable(match.NextRunAt, now);
                        return;
                    }
                    if (!tm.Enabled && match.Enabled)
                    {
                        match.Disable(now);
                    }
                }
                RestoreEnabledState();
                await _triggers.UpdateAsync(match, ct);
                updated++;
                continue;
            }
            {
                var trigger = CreateImportedTrigger();
                if (trigger is null)
                {
                    skipped++;
                    continue;
                }
                JobTrigger? CreateImportedTrigger()
                {
                    if (kind == TriggerKind.Schedule)
                    {
                        if (string.IsNullOrWhiteSpace(tm.CronExpression) || !_cron.IsValid(tm.CronExpression))
                        {
                            warnings.Add($"Trigger '{tm.Name}': missing or invalid cron expression — skipped.");
                            return null;
                        }
                        var next = _cron.Next(tm.CronExpression, now, _tenant.TimeZoneId);
                        return JobTrigger.CreateSchedule(job.ProjectId, job.Id, tm.Name, tm.CronExpression, next, now);
                    }
                    if (string.IsNullOrWhiteSpace(tm.EventName))
                    {
                        warnings.Add($"Trigger '{tm.Name}': missing event name — skipped.");
                        return null;
                    }
                    return JobTrigger.CreateEvent(job.ProjectId, job.Id, tm.Name, tm.EventName, now);
                }

                if (!tm.Enabled)
                {
                    trigger.Disable(now);
                }
                await _triggers.AddAsync(trigger, ct);
                created++;
            }
        }

        return (created, updated, skipped);
    }

    // ── Event definitions: natural key = Name ───────────────────────────────────────────────────

    private async Task<(int Created, int Updated, int Skipped)> ImportEventDefinitionsAsync(
        IReadOnlyList<EventDefinitionManifest> manifests, DateTimeOffset now, List<string> warnings, CancellationToken ct)
    {
        int created = 0, updated = 0, skipped = 0;

        foreach (var em in manifests)
        {
            var existing = await _events.FindDefinitionByNameAsync(em.Name, ct);
            if (existing is not null)
            {
                existing.Update(em.Description, em.PayloadSchema, now);
                await _events.UpdateDefinitionAsync(existing, ct);
                updated++;
                continue;
            }

            try
            {
                var definition = EventDefinition.Create(em.Name, em.Description, em.PayloadSchema, now);
                await _events.AddDefinitionAsync(definition, ct);
                created++;
            }
            catch (ArgumentException ex)
            {
                warnings.Add($"Event '{em.Name}': {ex.Message} — skipped.");
                skipped++;
            }
        }

        return (created, updated, skipped);
    }

    // ── Data mappings: natural key = (ProjectId, SourceKind, JobId/ChainId, TargetTable) ───────

    private async Task<(int Created, int Updated, int Skipped)> ImportDataMappingsAsync(
        IReadOnlyList<DataMappingManifest> manifests, Dictionary<Guid, Guid> projectMap,
        Dictionary<Guid, Job> jobMap, Dictionary<Guid, Guid> chainMap, DateTimeOffset now,
        List<string> warnings, CancellationToken ct)
    {
        int created = 0, updated = 0, skipped = 0;

        foreach (var dm in manifests)
        {
            if (!projectMap.TryGetValue(dm.ProjectId, out var newProjectId))
            {
                warnings.Add($"Data mapping '{dm.TargetTable}': references an unresolved project — skipped.");
                skipped++;
                continue;
            }

            var source = ResolveSourceId();
            if (source is not { } sourceId)
            {
                skipped++;
                continue;
            }
            Guid? ResolveSourceId()
            {
                if (dm.SourceKind == "chain")
                {
                    if (chainMap.TryGetValue(dm.JobId, out var chainId))
                    {
                        return chainId;
                    }
                    warnings.Add($"Data mapping '{dm.TargetTable}': references a chain that couldn't be imported — skipped.");
                    return null;
                }
                if (jobMap.TryGetValue(dm.JobId, out var job))
                {
                    return job.Id;
                }
                warnings.Add($"Data mapping '{dm.TargetTable}': references a job that couldn't be imported — skipped.");
                return null;
            }

            IReadOnlyList<DataFieldMapping> fields;
            try
            {
                fields = dm.Fields.Select(f => new DataFieldMapping(f.SourcePath, f.Column, f.Type, f.FixedLabels).ThrowIfInvalid()).ToList();
            }
            catch (ArgumentException ex)
            {
                warnings.Add($"Data mapping '{dm.TargetTable}': {ex.Message} — skipped.");
                skipped++;
                continue;
            }

            var siblings = await _mappings.ListForProjectAsync(newProjectId, ct);
            var match = siblings.FirstOrDefault(mm =>
                mm.SourceKind == dm.SourceKind && mm.JobId == sourceId &&
                string.Equals(mm.TargetTable, dm.TargetTable.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                match.Update(dm.TargetTable, dm.RowsPath, fields, dm.Enabled, now);
                await _mappings.UpdateAsync(match, ct);
                updated++;
                continue;
            }
            {
                var mapping = DataMapping.Create(newProjectId, sourceId, dm.TargetTable, dm.RowsPath, fields, now, dm.Enabled, dm.SourceKind);
                await _mappings.AddAsync(mapping, ct);
                created++;
            }
        }

        return (created, updated, skipped);
    }
}
