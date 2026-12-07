using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Networking;
using PlaceContext.Application.Organization;
using PlaceContext.Application.Shared;
using PlaceContext.Application.Tenancy;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

public sealed class ExportManifestHandler : IQueryHandler<ExportManifestQuery, BackupManifest>
{
    private readonly IProjectRepository _projects;
    private readonly IJobRepository _jobs;
    private readonly IJobChainRepository _chains;
    private readonly IJobTriggerRepository _triggers;
    private readonly IEventRepository _events;
    private readonly IDataMappingRepository _mappings;
    private readonly ITenantSettingsPort _tenantSettings;
    private readonly ICurrentTenant _tenant;
    private readonly IClock _clock;
    private readonly IWorkerNetworkService? _networks;

    public ExportManifestHandler(
        IProjectRepository projects, IJobRepository jobs, IJobChainRepository chains,
        IJobTriggerRepository triggers, IEventRepository events, IDataMappingRepository mappings,
        ITenantSettingsPort tenantSettings, ICurrentTenant tenant, IClock clock, IWorkerNetworkService? networks = null)
    {
        _projects = projects;
        _jobs = jobs;
        _chains = chains;
        _triggers = triggers;
        _events = events;
        _mappings = mappings;
        _tenantSettings = tenantSettings;
        _tenant = tenant;
        _clock = clock;
        _networks = networks;
    }

    public async Task<BackupManifest> HandleAsync(ExportManifestQuery query, CancellationToken ct = default)
    {
        var projects = await _projects.ListAsync(ct);
        var projectManifests = projects.Select(p => new ProjectManifest(p.Id.Value, p.Name.Value, p.Path.Value)).ToList();

        var jobManifests = new List<JobManifest>();
        var chainManifests = new List<JobChainManifest>();
        var triggerManifests = new List<TriggerManifest>();
        var mappingManifests = new List<DataMappingManifest>();
        var workerNetworks = new List<WorkerNetwork>();
        var networkAssignments = new List<JobNetworkAssignment>();

        foreach (var project in projects)
        {
            var projectId = project.Id.Value;
            if (_networks is not null)
            {
                var state = await _networks.LoadAsync(projectId, ct);
                workerNetworks.AddRange(state.Networks);
                networkAssignments.AddRange(state.Assignments);
            }

            jobManifests.AddRange((await _jobs.ListForProjectAsync(projectId, ct)).Select(ToJobManifest));

            chainManifests.AddRange((await _chains.ListForProjectAsync(projectId, ct))
                .Select(ToChainManifest));

            triggerManifests.AddRange((await _triggers.ListForProjectAsync(projectId, ct))
                .Select(t => new TriggerManifest(t.Id, t.ProjectId, t.JobId, t.Name, t.Kind.ToString(), t.Enabled,
                    t.CronExpression, t.EventName, t.WorkflowId)));

            mappingManifests.AddRange((await _mappings.ListForProjectAsync(projectId, ct))
                .Select(m => new DataMappingManifest(
                    m.Id, m.ProjectId, m.JobId, m.SourceKind, m.TargetTable, m.RowsPath,
                    m.Fields.Select(f => new DataFieldDto(f.SourcePath, f.Column, f.Type, f.FixedLabels)).ToList(), m.Enabled)));
        }

        var eventManifests = (await _events.ListDefinitionsAsync(ct))
            .Select(d => new EventDefinitionManifest(d.Name, d.Description, d.PayloadSchema))
            .ToList();

        var settings = await _tenantSettings.GetAsync(_tenant.TenantId, ct);

        return new BackupManifest(
            BackupManifest.CurrentSchemaVersion,
            _clock.UtcNow,
            new TenantSettingsManifest(settings.TimeZoneId, settings.BrandingJson, settings.GitHubLogin),
            projectManifests, jobManifests, chainManifests, triggerManifests, eventManifests, mappingManifests)
        {
            WorkerNetworks = workerNetworks,
            NetworkAssignments = networkAssignments
        };
    }

    // JobViewMapper.ToView already assembles the workload-source shape correctly (image vs. code,
    // multi-file vs. legacy single-source) — reuse it and add the one field the UI view doesn't carry.
    private static JobManifest ToJobManifest(Job job)
    {
        var v = JobViewMapper.ToView(job);
        return new JobManifest(
            v.Id, v.ProjectId, v.Name, v.Description,
            v.MapSourceKind, v.MapImage, v.MapRuntimeId, v.MapEntrypoint, v.MapFiles, v.InputPayloads, v.MapEnv,
            v.ReduceSourceKind, v.ReduceImage, v.ReduceRuntimeId, v.ReduceEntrypoint, v.ReduceFiles, v.ReduceEnv,
            v.ConcurrencyLimit, v.SuccessExitCodes, v.PartialExitCodes, v.AllowNetworkEgress, v.AllowApiInvocation,
            job.TimeoutSeconds,
            v.Parameters, v.PostJobActions, v.ReturnType, v.ReturnFileName,
            job.RetryCount, job.RetryDelaySeconds);
    }

    private static JobChainManifest ToChainManifest(JobChain chain) => new(
        chain.Id,
        chain.ProjectId,
        chain.Name,
        chain.Description,
        chain.StepJobIds.ToList(),
        chain.Stages.Select(ToStageManifest).ToList());

    private static JobChainStageManifest ToStageManifest(ChainStage stage) => new(
            stage.JobIds.ToList(),
            stage.Gate switch
            {
                WaitGate wait => new ChainGateManifest("wait", wait.Duration.TotalSeconds),
                ConditionGate condition => new ChainGateManifest("condition", Expression: condition.Expression, ReviewQuestion: condition.ReviewQuestion),
                _ => null,
            },
            stage.Action switch
            {
                ParallelWorkflowsChainAction parallel => new ChainActionManifest(parallel.Type, OutputField: parallel.OutputField, Branches: parallel.Branches),
                SubWorkflowChainAction child => new ChainActionManifest(child.Type, WorkflowId: child.WorkflowId, WorkflowName: child.WorkflowName),
                ContainerBuildChainAction build => new ChainActionManifest(build.Type, Dockerfile: build.Dockerfile, ContextField: build.ContextField, OutputField: build.OutputField, TimeoutSeconds: build.TimeoutSeconds, AllowNetwork: build.AllowNetwork),
                ContainerRunChainAction container => new ChainActionManifest(container.Type, Image: container.Image, ImageField: container.ImageField, OutputField: container.OutputField, ContainerCommand: container.Command, Port: container.Port, MemoryMb: container.MemoryMb, Cpus: container.Cpus, TimeoutSeconds: container.TimeoutSeconds, AllowNetwork: container.AllowNetwork),
                VirtualMachineChainAction vm => new ChainActionManifest(vm.Type, ImageProfile: vm.ImageProfile, Command: vm.Command,
                    OutputField: vm.OutputField, MemoryMb: vm.MemoryMb, Cpus: vm.Cpus, TimeoutSeconds: vm.TimeoutSeconds, AllowNetwork: vm.AllowNetwork, PauseForLogin: vm.PauseForLogin || vm.LoginProfileId is not null),
                QueryDataChainAction query => new ChainActionManifest(query.Type, Sql: query.Sql, OutputField: query.OutputField),
                ScoringGateChainAction score => new ChainActionManifest(score.Type, InputField: score.InputField, OutputField: score.OutputField, Criteria: score.Criteria, PassScore: score.PassScore, MinimumConfidence: score.MinimumConfidence, StopOnFailure: score.StopOnFailure),
                RepeatFlowChainAction repeat => new ChainActionManifest(repeat.Type, UntilCondition: repeat.UntilCondition, MaxAttempts: repeat.MaxAttempts),
                LoopChainAction loop => new ChainActionManifest(loop.Mcp is not null ? AgentStepMcp.PersistedActionType : loop.ResponseTimeoutSeconds is null ? loop.Type
					: loop.Type == LoopChainAction.HumanType ? ChainActionManifest.TimedHumanInput : ChainActionManifest.TimedAgentInput,
                    Instructions: loop.Instructions, ResponseField: loop.ResponseField, ResponseType: loop.ResponseType, AgentProvider: loop.AgentProvider, ConnectionId: loop.ConnectionId, Model: loop.Model, AgentId: loop.AgentId,
					ResponseTimeoutSeconds: loop.ResponseTimeoutSeconds, OnTimeoutStep: loop.OnTimeoutStep, Mcp: loop.Mcp),
                SendEmailChainAction email => new ChainActionManifest(
                    SendEmailChainAction.ActionType,
                    email.Recipient,
                    email.RecipientName,
                    email.Subject,
                    email.Body,
                    email.AttachmentPath),
                SendSmsChainAction sms => new ChainActionManifest(
                    SendSmsChainAction.ActionType,
                    sms.Recipient,
                    Body: sms.Body),
                _ => null,
            },
            (stage.ElseBranch ?? (stage.Gate as ConditionGate)?.ElseBranch)?.Select(ToStageManifest).ToList(), stage.ExecutionPolicy, stage.Routing);
}
