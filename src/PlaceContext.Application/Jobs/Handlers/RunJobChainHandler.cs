using System.Diagnostics;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Billing;
using PlaceContext.Application.Build;
using PlaceContext.Application.Communications;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Jobs;
using PlaceContext.Application.Observability;
using PlaceContext.Application.Shared;
using PlaceContext.Application.Tenancy;
using PlaceContext.Application.Workload.VirtualMachines;
using PlaceContext.Application.Workload;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

/// <summary>
/// Runs a chain as a staged pipeline of <see cref="ChainStage"/>s. A stage with a single job runs as
/// an ordinary sequential step, exactly as before; a stage with more than one job is a parallel
/// fan-out group — every branch is dispatched concurrently (bounded — see
/// <see cref="MaxConcurrentBranches"/>) and the stage is all-or-nothing: it only "succeeds" once
/// every branch reaches a non-Failed terminal state. If any branch in a stage ends Failed, the whole
/// chain is marked Failed and every later stage — including the join that would have followed a
/// fan-out group — is left Pending, which <see cref="ChainRun.Complete"/> turns into Skipped; the
/// join never runs. A Partial branch downgrades the chain to Partial but does not by itself halt it.
///
/// Each stage's primary output becomes the next stage's input payload, threaded exactly as a linear
/// chain always has: a single-job stage passes its one job's primary output through unchanged; a
/// fan-out stage combines every branch's primary output into one JSON array (the same "raw when
/// valid JSON, else JSON-encoded" convention already used to combine multiple map-shard artifacts)
/// so the join stage's job receives all of its upstream branches' outputs as its stdin input.
///
/// The run is persisted the moment it starts and saved on every step transition (pending → running →
/// outcome) — including concurrent transitions within a fan-out stage, serialized through a lock so
/// the portal always observes a consistent snapshot — so the portal can watch the pipeline progress
/// live and keep a history. A <c>job.chain</c> OTel span wraps the whole run (see
/// <see cref="PlaceContext.Application.Observability.JobTelemetry"/>); because each dispatched
/// <c>RunJobCommand</c> runs in the same async flow that started the span, its own <c>job.run</c>
/// span nests under it automatically — including for concurrent branches, since each awaited Task's
/// captured <see cref="Activity.Current"/> is independent of its siblings once forked.
/// </summary>
public sealed class RunJobChainHandler : ICommandHandler<RunJobChainCommand, ChainRunView>
{
    /// <summary>Caps how many branches of a fan-out stage dispatch at once — conservative, since each
    /// dispatched <c>RunJobCommand</c> opens its own DI scope/DbContext and may itself fan out map
    /// shards under its own concurrency limit.</summary>
    private const int MaxConcurrentBranches = 4;

    private readonly IJobChainRepository _chains;
    private readonly IJobRepository _jobs;
    private readonly IChainRunRepository _runs;
    private readonly IUnitOfWork _uow;
    private readonly IClock _clock;
    private readonly IJobRunner _jobRunner;
    private readonly IClientCommunicationSender? _communications;
    private readonly IPermissionService? _permissions;
    private readonly IChainContextStore? _contextStore;
    private readonly ILogger<RunJobChainHandler>? _log;
    private readonly IContainerWorkflowRunner? _containers;
    private readonly IVirtualMachineEnvironmentRunner? _qemu;
    private readonly IVirtualMachineReplayStore? _qemuReplay;
    private readonly IChainQuestionGenerator? _questions;
    private readonly IOutcomeReviewer? _jev;
    private readonly IRunAllowance? _allowance;
    private readonly IExecutionCapacity? _capacity;
    private readonly IWorkflowAgentRunner? _agentRunner;
    private readonly IServiceScopeFactory? _scopes;
    private readonly ICurrentUser? _currentUser;
    private readonly PlaceContext.Application.ProjectData.IProjectDataReader? _dataReader;

    public RunJobChainHandler(IJobChainRepository chains, IJobRepository jobs, IChainRunRepository runs,
        IUnitOfWork uow, IClock clock, IJobRunner jobRunner,
        // Optional so unit tests construct the handler unchanged; DI always supplies it.
        DataMappingIngestionService? dataMappings = null,
        IClientCommunicationSender? communications = null,
        IPermissionService? permissions = null,
        IChainContextStore? contextStore = null,
        ILogger<RunJobChainHandler>? log = null,
        IVirtualMachineEnvironmentRunner? qemu = null, IVirtualMachineReplayStore? qemuReplay = null,
        IChainQuestionGenerator? questions = null, IOutcomeReviewer? jev = null,
        IRunAllowance? allowance = null,
        IExecutionCapacity? capacity = null, IWorkflowAgentRunner? agentRunner = null, ICurrentUser? currentUser = null, PlaceContext.Application.ProjectData.IProjectDataReader? dataReader = null, IContainerWorkflowRunner? containers = null, IDispatcher? dispatcher = null, IServiceScopeFactory? scopes = null)
    {
        _scopes = scopes;
        _dispatcher = dispatcher;
        _containers = containers;
        _dataMappings = dataMappings;
        _dataReader = dataReader;
        _chains = chains;
        _jobs = jobs;
        _runs = runs;
        _uow = uow;
        _clock = clock;
        _jobRunner = jobRunner;
        _communications = communications;
        _permissions = permissions;
        _contextStore = contextStore;
        _log = log;
        _qemu = qemu;
        _qemuReplay = qemuReplay;
        _questions = questions;
        _jev = jev;
        _allowance = allowance;
        _capacity = capacity;
        _agentRunner = agentRunner;
        _currentUser = currentUser;
    }

    private readonly DataMappingIngestionService? _dataMappings;

    private static readonly AsyncLocal<IReadOnlyList<Guid>?> ParentRuns = new();
    private readonly IDispatcher? _dispatcher;

    public Task<ChainRunView> HandleAsync(RunJobChainCommand command, CancellationToken ct = default)
        => RunChainAsync(command, ct);

    private async Task<ChainRunView> RunChainAsync(RunJobChainCommand command, CancellationToken ct)
    {
        var chain = await _chains.GetByIdAsync(command.ChainId, ct)
            ?? throw new InvalidOperationException($"Chain {command.ChainId} not found.");

        await SubWorkflowValidation.ValidateAsync(chain, _chains, ct);

        // Snapshot every step's job up front — names go on the run so its history stands alone.
        var stepJobs = new List<Job?>(chain.ExecutionStepCount);
        var names = new List<string>(chain.ExecutionStepCount);
        foreach (var stage in chain.Stages)
        {
            if (stage.Action is { } action)
            {
                stepJobs.Add(null);
                names.Add(action.DisplayName);
                continue;
            }
            foreach (var jobId in stage.JobIds)
            {
                var job = await _jobs.GetByIdAsync(jobId, ct);
                stepJobs.Add(job);
                names.Add(job?.Name ?? "(deleted)");
            }
        }

        using var chainSpan = JobTelemetry.Activity.StartActivity("job.chain", ActivityKind.Internal);
        chainSpan?.SetTag("chain.id", chain.Id);
        chainSpan?.SetTag("chain.name", chain.Name);
        chainSpan?.SetTag("project.id", chain.ProjectId);
        JobTelemetry.ChainsStarted.Add(1, new("chain.id", chain.Id.ToString()), new("project.id", chain.ProjectId.ToString()));
        var chainStartedAt = _clock.UtcNow;

        ChainRun chainRun;
        var startStageIndex = command.ResumeFromStageIndex ?? 0;
        var executionId = command.ChainRunId ?? Guid.NewGuid();
        await using var containerScope = _containers?.TrackRun(executionId);
        if (command.ResumeFromStageIndex is null && _allowance is not null && ParentRuns.Value is not { Count: > 0 })
        {
            await _allowance.ReserveAsync(chain.ProjectId, executionId, "workflow", ct);
        }
        // A paused workflow releases its capacity slot. Continuations reacquire a
        // slot under the same run id without consuming another billable start.
        await using var capacityLease = _capacity is null || ParentRuns.Value is { Count: > 0 } ? null
            : await _capacity.AcquireAsync(executionId, "workflow", ct);
        using var linkedCapacity = capacityLease is null ? null
            : CancellationTokenSource.CreateLinkedTokenSource(ct, capacityLease.LostToken);
        if (linkedCapacity is not null)
        {
            ct = linkedCapacity.Token;
        }
        async Task<ChainRun> CreateRunAsync()
        {
            ChainRun resolvedChainRun;
            if (command.ResumeFromStageIndex is { } resumeStage)
            {
                if (command.ChainRunId is not { } existingRunId)
                {
                    throw new InvalidOperationException("A chain run id is required to resume a chain.");
                }
                resolvedChainRun = await _runs.GetByIdAsync(existingRunId, ct)
                                ?? throw new InvalidOperationException($"Chain run {existingRunId} not found.");
                if (resolvedChainRun.ChainId != chain.Id || resolvedChainRun.ResumeStageIndex != resumeStage)
                {
                    throw new InvalidOperationException("The scheduled chain continuation is no longer valid.");
                }
                resolvedChainRun.Resume();
                await SaveProgressAsync(resolvedChainRun, ct);
                return resolvedChainRun;
            }
            // Reserve before side effects and before creating any durable chain-run row.
            // A replay is a new billable execution; a continuation does not reserve again.
            resolvedChainRun = ChainRun.Start(chain, names, chainStartedAt, executionId, _currentUser is { IsAuthenticated: true } ? _currentUser.UserId : null);
            await _runs.AddAsync(resolvedChainRun, ct);
            await _uow.SaveChangesAsync(ct);
            return resolvedChainRun;
        }
        chainRun = await CreateRunAsync();
        chainSpan?.SetTag("chain.run.id", chainRun.Id);

        // Serializes every write onto chainRun/_runs/_uow — dispatching itself (_dispatcher.Send) is
        // NOT held under this lock, so a fan-out stage's branches genuinely run concurrently; only the
        // "record the transition" moments are serialized, keeping every persisted snapshot consistent.
        using var progressLock = new SemaphoreSlim(1, 1);
        using var dispatchGate = new SemaphoreSlim(MaxConcurrentBranches, MaxConcurrentBranches);

        var status = chainRun.Steps.Any(step => step.Status == ChainStepStatus.Partial)
            ? ChainRunStatus.Partial : ChainRunStatus.Succeeded;
        string? payload = command.ResumeFromStageIndex is not null
            ? chainRun.FinalOutput
            : command.InputPayload; // first/resumed stage input
        await SaveContextAsync(chainRun, payload, ct);
        var stageOffsets = new int[chain.Stages.Count + 1];
        var stageKeys = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < chain.Stages.Count; index++)
        {
            stageOffsets[index + 1] = stageOffsets[index] + chain.Stages[index].ExecutionCount;
            if (chain.Stages[index].Routing?.Key is { } key) stageKeys.Add(key, index);
        }
        var flatIndex = stageOffsets[startStageIndex];

        int Advance(int currentStage, string? target)
        {
            if (target is null) return currentStage + 1;
            var destination = target == ChainStageRouting.End ? chain.Stages.Count : stageKeys[target];
            // Forward-only validated at definition load. Mark skipped history now, including when
            // the chosen destination next suspends for input or the run is subsequently cancelled.
            for (var index = stageOffsets[currentStage + 1]; index < stageOffsets[destination]; index++)
            {
                if (chainRun.Steps[index].Status == ChainStepStatus.Pending)
                    chainRun.MarkStepFinished(index, null, ChainStepStatus.Skipped, _clock.UtcNow);
            }
            return destination;
        }

        // A repeat continuation resumes at its own marker, then starts a fresh pass including gates.
        if (command.ResumeFromStageIndex is not null
            && chain.Stages[startStageIndex].Action is RepeatFlowChainAction
            && chainRun.Steps[flatIndex].Status == ChainStepStatus.Pending
            && chainRun.Steps[flatIndex].RetryCount > 0)
        {
            startStageIndex = 0;
            flatIndex = 0;
            status = ChainRunStatus.Succeeded;
        }

        string? nextStep = null;
        for (var stageIndex = startStageIndex; stageIndex < chain.Stages.Count; stageIndex = Advance(stageIndex, nextStep))
        {
            if (await IsCancelledAsync(chainRun.Id, ct)) { status = ChainRunStatus.Cancelled; break; }
            var stage = chain.Stages[stageIndex];
            flatIndex = stageOffsets[stageIndex];
            nextStep = stage.Routing?.NextStep;

            // ── Evaluate gate before the stage ────────────────────────────────────────────────
            // The continuation is scheduled only after this gate has already evaluated. Skipping
            // it once on resume prevents a wait gate from scheduling itself forever.
            if (stage.Gate is { } gate
                && !(command.ResumeFromStageIndex == stageIndex && stageIndex == startStageIndex))
            {
                if (stage.Gate is ConditionGate && stage.Routing is null && string.IsNullOrWhiteSpace(payload))
                {
                    payload = await ResolvePreviousRunPayloadAsync(chain.Id, command.ResumeFromStageIndex, ct);
                }
                GateResult gateResult;
                try
                {
                    (gateResult, payload) = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => EvaluateGateAsync(gate, payload, chainRun, token), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
                        error: ShortError("Could not choose an automatic if path: " + ex.Message));
                    status = ChainRunStatus.Failed;
                    break;
                }
                if (gateResult.WaitDuration is { } wait)
                {
                    var overridesJson = command.StepPayloadOverrides is null
                        ? null
                        : JsonSerializer.Serialize(command.StepPayloadOverrides);
                    chainRun.Pause(stageIndex, payload, _clock.UtcNow.Add(wait), overridesJson);
                    await SaveProgressAsync(chainRun, ct);
                    chainSpan?.SetTag("status", ChainRunStatus.Waiting.ToString());
                    chainSpan?.SetTag("chain.resume_at", chainRun.ResumeAt);
                    return ChainRunMapper.ToView(chainRun);
                }
                if (!gateResult.Proceed)
                {
                    nextStep = stage.Routing?.ElseStep;
                    if (stage.Gate is ConditionGate { ElseBranch: { Count: > 0 } elseBranch })
                    {
                        // Condition false: skip this stage and execute the branch stages in-place.
                        for (var b = 0; b < stage.ExecutionCount; b++)
                        {
                            var idx = flatIndex + b;
                            chainRun.MarkStepFinished(idx, runId: null, ChainStepStatus.Skipped, _clock.UtcNow);
                        }
                        flatIndex += stage.ExecutionCount;
                        await SaveProgressAsync(chainRun, ct);

                        var branchResult = await ExecuteConditionalBranchAsync(
                            elseBranch, chainRun, payload, ct, progressLock, dispatchGate);
                        payload = branchResult.Payload;
                        status = branchResult.Status;
                        if (status == ChainRunStatus.Waiting)
                        {
                            return ChainRunMapper.ToView(chainRun);
                        }
                        if (status is ChainRunStatus.Failed or ChainRunStatus.Cancelled)
                        {
                            break;
                        }
                        continue;
                    }

                    // Condition gate false: skip this stage, keep payload unchanged.
                    for (var b = 0; b < stage.ExecutionCount; b++)
                    {
                        var idx = flatIndex + b;
                        chainRun.MarkStepFinished(idx, runId: null, ChainStepStatus.Skipped, _clock.UtcNow);
                    }
                    flatIndex += stage.ExecutionCount;
                    await SaveProgressAsync(chainRun, ct);
                    continue;
                }
            }

            if (stage.Action is RepeatFlowChainAction repeat)
            {
                ct.ThrowIfCancellationRequested();
                chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                if (new ConditionGate(repeat.UntilCondition).Evaluate(payload).Proceed)
                {
                    chainRun.MarkStepFinished(flatIndex++, null, ChainStepStatus.Succeeded, _clock.UtcNow);
                    await SaveProgressAsync(chainRun, ct);
                    continue;
                }
                if (chainRun.Steps[flatIndex].RetryCount + 1 >= repeat.MaxAttempts)
                {
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
                        error: $"Quality condition was not met after {repeat.MaxAttempts} attempt(s): {repeat.UntilCondition}");
                    status = ChainRunStatus.Failed;
                    break;
                }
                chainRun.RepeatFlow(flatIndex, payload, _clock.UtcNow,
                    command.StepPayloadOverrides is null ? null : JsonSerializer.Serialize(command.StepPayloadOverrides));
                await SaveProgressAsync(chainRun, ct);
                return ChainRunMapper.ToView(chainRun);
            }

            if (stage.Action is QueryDataChainAction queryData)
            {
                ct.ThrowIfCancellationRequested();
                chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "started", $"Reading project data into {queryData.OutputField}.rows"));
                var envelope = ChainInputPayload.Object(payload);
                envelope[queryData.OutputField] = null;
                payload = envelope.ToJsonString();
                chainRun.SetCurrentPayload(payload);
                await SaveProgressAsync(chainRun, ct);
                try
                {
                    if (_permissions is null || !await _permissions.HasAsync(Permission.DataRead, ct))
                        throw new UnauthorizedAccessException("Data read permission is required for Query data steps.");
                    var data = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => (_dataReader ?? throw new InvalidOperationException("Project data queries are not configured."))
                        .QueryAsync(chain.ProjectId, queryData.Sql, token), ct);
                    ct.ThrowIfCancellationRequested();
                    if (await IsCancelledAsync(chainRun.Id, progressLock, ct))
                    {
                        chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Cancelled, _clock.UtcNow);
                        status = ChainRunStatus.Cancelled;
                        break;
                    }
                    if (data.Truncated) throw new InvalidOperationException("Query results exceed the row limit. Add a LIMIT or narrower filter; incomplete data was not passed to the job.");
                    if (data.Columns.Distinct(StringComparer.Ordinal).Count() != data.Columns.Count)
                        throw new InvalidOperationException("Query column names must be unique. Give duplicate columns SQL aliases.");
                    var rows = new System.Text.Json.Nodes.JsonArray();
                    foreach (var row in data.Rows)
                    {
                        if (row.Count != data.Columns.Count) throw new InvalidOperationException("Query returned an invalid row.");
                        var item = new System.Text.Json.Nodes.JsonObject();
                        for (var column = 0; column < data.Columns.Count; column++) item[data.Columns[column]] = row[column];
                        rows.Add(item);
                    }
                    var result = new System.Text.Json.Nodes.JsonObject
                    {
                        ["columns"] = JsonSerializer.SerializeToNode(data.Columns), ["rows"] = rows,
                        ["row_count"] = rows.Count, ["truncated"] = false
                    };
                    if (Encoding.UTF8.GetByteCount(result.ToJsonString()) > 1_048_576)
                        throw new InvalidOperationException("Query results exceed the 1 MiB pipeline limit. Select fewer rows or columns.");
                    envelope[queryData.OutputField] = result;
                    payload = envelope.ToJsonString(); chainRun.SetCurrentPayload(payload);
                    chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "completed", $"Read {rows.Count} row(s), {data.Columns.Count} column(s). Available at {queryData.OutputField}.rows."));
                    chainRun.MarkStepFinished(flatIndex++, null, ChainStepStatus.Succeeded, _clock.UtcNow, output: result.ToJsonString());
                    await SaveProgressAsync(chainRun, ct); await SaveContextAsync(chainRun, payload, ct);
                    continue;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // Database exceptions can contain row values or connection details.
                    var error = ex is InvalidOperationException or UnauthorizedAccessException
                        ? ShortError(ex.Message) : "Data query failed. Check the SQL and project database connection.";
                    chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "failed", error));
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow, error: error);
                    status = ChainRunStatus.Failed; break;
                }
            }

            if (stage.Action is ScoringGateChainAction scoring)
            {
                ct.ThrowIfCancellationRequested();
                chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "started", $"Scoring {scoring.InputField} · pass {scoring.PassScore}/100 · confidence ≥ {scoring.MinimumConfidence}"));
                var envelope = ChainInputPayload.Object(payload);
                envelope[scoring.OutputField] = new System.Text.Json.Nodes.JsonObject { ["passed"] = false, ["error"] = "Evaluation not completed." };
                payload = envelope.ToJsonString();
                chainRun.SetCurrentPayload(payload);
                await SaveProgressAsync(chainRun, ct);
                try
                {
                    var evidence = ChainInputPayload.Get(envelope, scoring.InputField);
                    if (ChainInputPayload.Missing(evidence)) throw new InvalidOperationException($"Evidence field '{scoring.InputField}' is missing or empty.");
                    var state = evidence!.ToJsonString();
                    var response = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => (_jev ?? throw new InvalidOperationException("AI verification is not configured."))
                        .ScoreAsync(scoring.Criteria, state, token, chain.ProjectId), ct);
                    ct.ThrowIfCancellationRequested();
                    if (await IsCancelledAsync(chainRun.Id, progressLock, ct))
                    {
                        chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Cancelled, _clock.UtcNow);
                        status = ChainRunStatus.Cancelled;
                        break;
                    }
                    var result = ScoringGateEvaluator.Evaluate(scoring, response);
                    result["evaluated_at"] = _clock.UtcNow.ToString("O");
                    result["evidence_sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(state))).ToLowerInvariant();
                    envelope[scoring.OutputField] = result;
                    payload = envelope.ToJsonString();
                    chainRun.SetCurrentPayload(payload);
                    var passed = result["passed"]!.GetValue<bool>();
                    foreach (var (id, item) in (System.Text.Json.Nodes.JsonObject)result["criteria"]!)
                        chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "update", $"{id}: {item!["score"]!.GetValue<double>():F1}/100 · confidence {item["confidence"]!.GetValue<double>():F2} · minimum {item["minimum_score"]}"));
                    chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, passed ? "completed" : "failed",
                        $"Gate {(passed ? "passed" : "blocked")}: {result["score"]!.GetValue<double>():F1}/100. {string.Join(" ", ((System.Text.Json.Nodes.JsonArray)result["blockers"]!).Select(x => x!.ToString()))}"));
                    chainRun.MarkStepFinished(flatIndex++, null, passed ? ChainStepStatus.Succeeded : scoring.StopOnFailure ? ChainStepStatus.Failed : ChainStepStatus.Partial,
                        _clock.UtcNow, provider: result["model"]!.GetValue<string>(), error: !passed && scoring.StopOnFailure ? "Scoring gate did not pass. See pipeline output for criterion results." : null,
                        output: result.ToJsonString());
                    await SaveProgressAsync(chainRun, ct);
                    await SaveContextAsync(chainRun, payload, ct);
                    if (!passed && scoring.StopOnFailure) { status = ChainRunStatus.Failed; break; }
                    if (!passed) status = ChainRunStatus.Partial;
                    continue;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    var error = ShortError("Scoring gate failed: " + ex.Message);
                    envelope[scoring.OutputField] = new System.Text.Json.Nodes.JsonObject { ["passed"] = false, ["error"] = error };
                    payload = envelope.ToJsonString();
                    chainRun.SetCurrentPayload(payload);
                    chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "failed", error));
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow, error: error);
                    status = ChainRunStatus.Failed;
                    break;
                }
            }

			var resumedInput = command.ResumeFromStageIndex == stageIndex && chainRun.InputRequestJson is { } checkpoint
				? JsonSerializer.Deserialize<ChainInputRequest>(checkpoint) : null;
			if (command.ResumeFromStageIndex == stageIndex
				&& resumedInput is { ResponseDeadline: not null, SubmittedValues: null, RunAutomatically: false }
				&& resumedInput.Steps.Count == 1 && resumedInput.Steps[0].Index == flatIndex)
			{
				// Only the durable continuation claimant may move an unresponded timed request to Waiting.
				// Keep its checkpoint through progress saves so recovery cannot reopen the expired request.
				if (resumedInput.Steps[0].Parameters is [{ Name: var responseField }])
				{
					var envelope = ChainInputPayload.Object(payload);
					if (envelope.Remove(responseField))
					{
						payload = envelope.ToJsonString();
						chainRun.SetCurrentPayload(payload);
					}
				}
				if (chainRun.Steps[flatIndex].Status != ChainStepStatus.Failed)
				{
					chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
						error: "The response deadline expired.");
					await SaveProgressAsync(chainRun, ct);
				}
				if (stage.Action is LoopChainAction expired && expired.Type == resumedInput.Kind
					&& resumedInput.OnTimeoutStep is { } timeout && stageKeys.TryGetValue(timeout, out var timeoutIndex) && timeoutIndex > stageIndex)
				{
					nextStep = timeout;
					continue;
				}
				status = ChainRunStatus.Failed;
				break;
			}
            if (stage.Action is LoopChainAction loop)
            {
                if (loop.AgentProvider == LoopChainAction.AutomaticAgent)
                {
                    chainRun.ClearInputRequest();
                    chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                    chainRun.AppendAgentActivity(flatIndex, new(_clock.UtcNow, "started", $"Starting agent · {loop.Model}"));
                    await SaveProgressAsync(chainRun, ct);
                    try
                    {
                        var result = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => RunAgentUntilCancelledAsync(loop, chainRun, flatIndex, payload, token), ct);
                        if (result is null)
                        {
                            chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Cancelled, _clock.UtcNow);
                            status = ChainRunStatus.Cancelled;
                            break;
                        }
                        // Replace this step's result so a new review cannot inherit stale fields.
                        var envelope = ChainInputPayload.Object(payload);
                        envelope[loop.ResponseField] = result;
                        payload = envelope.ToJsonString();
                        chainRun.SetCurrentPayload(payload);
                        chainRun.MarkStepFinished(flatIndex++, null, ChainStepStatus.Succeeded, _clock.UtcNow,
                            provider: loop.Model, output: result.ToJsonString());
                        await SaveProgressAsync(chainRun, ct);
                        await SaveContextAsync(chainRun, payload, ct);
                        continue;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
                            error: ShortError("Automatic agent failed: " + ex.Message));
                        status = ChainRunStatus.Failed;
                        break;
                    }
                }

                if (command.ResumeFromStageIndex == stageIndex
                    && loop.AgentProvider != LoopChainAction.JevAgent
                    && resumedInput is { SubmittedValues: not null } request
                    && request.Kind == loop.Type && request.Steps.Count == 1
                    && request.Steps[0].Index == flatIndex)
                {
                    var responses = ChainInputPayload.Apply(request, request.SubmittedValues, null, null);
                    payload = MergePayload(payload, responses[flatIndex]);
                    chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Succeeded, _clock.UtcNow, output: responses[flatIndex]);
                    flatIndex++;
                    chainRun.SetCurrentPayload(payload);
                    await SaveProgressAsync(chainRun, ct);
                    await SaveContextAsync(chainRun, payload, ct);
                    continue;
                }

                string question;
                System.Text.Json.Nodes.JsonObject? verification = null;
                chainRun.MarkStepRunning(flatIndex, null, _clock.UtcNow);
                await SaveProgressAsync(chainRun, ct);
                try
                {
                    question = loop.Type == LoopChainAction.TaskType || _questions is null ? loop.Instructions : await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => _questions.GenerateAsync(loop, payload, token), ct);
                    if (loop.AgentProvider == LoopChainAction.JevAgent)
                    {
                        verification = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, flatIndex, token => (_jev ?? throw new InvalidOperationException("AI verification is not configured."))
                                                .EvaluateAsync(question, payload, token, chain.ProjectId), ct);
                    }
                }
                catch (OutcomeReviewThrottledException ex) when (stage.ExecutionPolicy is null && loop.AgentProvider == LoopChainAction.JevAgent
                    && chainRun.Steps[flatIndex].RetryCount < 3 && !ct.IsCancellationRequested && ParentRuns.Value is not { Count: > 0 })
                {
                    var retry = chainRun.Steps[flatIndex].RetryCount + 1;
                    var delay = TimeSpan.FromSeconds(30 * Math.Pow(2, retry - 1) + Random.Shared.NextDouble());
                    if (ex.RetryAfter > delay) delay = ex.RetryAfter;
                    var resumeAt = _clock.UtcNow.Add(delay);
                    chainRun.RetryStep(flatIndex, payload, resumeAt,
                        $"{ex.Message} Retry {retry}/3 scheduled for {resumeAt:O}.",
                        command.StepPayloadOverrides is null ? null : JsonSerializer.Serialize(command.StepPayloadOverrides));
                    await SaveProgressAsync(chainRun, ct);
                    return ChainRunMapper.ToView(chainRun);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    chainRun.MarkStepFinished(flatIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
                        error: ShortError((loop.AgentProvider == LoopChainAction.JevAgent
                            ? "Could not complete AI verification: " : "Could not generate validation question: ") + ex.Message));
                    status = ChainRunStatus.Failed;
                    break;
                }
                if (verification is not null)
                {
                    payload = MergePayload(payload, new System.Text.Json.Nodes.JsonObject { [loop.ResponseField] = verification }.ToJsonString());
                    chainRun.MarkStepFinished(flatIndex++, null, ChainStepStatus.Succeeded, _clock.UtcNow, output: verification.ToJsonString());
                    chainRun.SetCurrentPayload(payload);
                    await SaveProgressAsync(chainRun, ct);
                    await SaveContextAsync(chainRun, payload, ct);
                    continue;
                }
				var responseDeadline = loop.ResponseTimeoutSeconds is { } seconds ? _clock.UtcNow.AddSeconds(seconds) : (DateTimeOffset?)null;
                chainRun.AwaitInput(stageIndex, payload,
                    JsonSerializer.Serialize(new ChainInputRequest(Guid.NewGuid(),
                        [new ChainInputStep(flatIndex, loop.DisplayName,
                            [new JobParameterDto(loop.ResponseField, "Response", Type: loop.ResponseType == LoopChainAction.YesNoResponse ? "checkbox" : "text")])],
                        Kind: loop.Type, Instructions: question, ResponseType: loop.ResponseType,
						ResponseDeadline: responseDeadline, OnTimeoutStep: loop.OnTimeoutStep)),
                    command.StepPayloadOverrides is null ? null : JsonSerializer.Serialize(command.StepPayloadOverrides), responseDeadline);
                await SaveProgressAsync(chainRun, ct);
                return ChainRunMapper.ToView(chainRun);
            }

            var requiredSteps = new List<ChainInputStep>();
            for (var branch = 0; branch < stage.JobIds.Count; branch++)
            {
                var index = flatIndex + branch;
                var job = stepJobs[index];
                if (job is null || job.Parameters.Count == 0)
                {
                    continue;
                }
                var input = ChainInputPayload.Object(command.StepPayloadOverrides is { } supplied
                                    && supplied.TryGetValue(index, out var args) ? MergePayload(payload, args) : payload);
                if (job.Parameters.Any(field => field.Required && ChainInputPayload.Missing(ChainInputPayload.Get(input, field.Name))))
                {
                    requiredSteps.Add(new ChainInputStep(index, job.Name, job.Parameters.Select(field =>
                                        new JobParameterDto(field.Name, field.Label, field.Required, field.Type, field.Options)).ToList(),
                                        job.Parameters.ToDictionary(field => field.Name, field => ChainInputPayload.Get(input, field.Name)?.DeepClone())));
                }
            }
            if (requiredSteps.Count > 0)
            {
                chainRun.AwaitInput(stageIndex, payload,
                    JsonSerializer.Serialize(new ChainInputRequest(Guid.NewGuid(), requiredSteps)),
                    command.StepPayloadOverrides is null ? null : JsonSerializer.Serialize(command.StepPayloadOverrides));
                await SaveProgressAsync(chainRun, ct);
                return ChainRunMapper.ToView(chainRun);
            }

            if (stage.Action is ParallelWorkflowsChainAction parallel)
            {
                var outcome = await ExecuteParallelWorkflowsAsync(parallel, chainRun, flatIndex++, payload, ct, stage.ExecutionPolicy);
                payload = outcome.Payload;
                if (outcome.Status is ChainRunStatus.Failed or ChainRunStatus.Cancelled) { status = outcome.Status; break; }
                if (outcome.Status == ChainRunStatus.Partial) status = outcome.Status;
                continue;
            }
            if (stage.Action is SubWorkflowChainAction child)
            {
                var outcome = await ExecuteSubWorkflowAsync(child, chainRun, flatIndex++, payload, ct, stage.ExecutionPolicy);
                payload = outcome.Payload;
                if (outcome.Status is ChainRunStatus.Failed or ChainRunStatus.Cancelled) { status = outcome.Status; break; }
                if (outcome.Status == ChainRunStatus.Partial) status = outcome.Status;
                continue;
            }
            if (stage.Action is ContainerBuildChainAction or ContainerRunChainAction)
            {
                var outcome = await ExecuteContainerAsync(stage.Action, chainRun, flatIndex++, payload, ct, stage.ExecutionPolicy);
                payload = outcome.Payload;
                if (outcome.Status is ChainRunStatus.Failed or ChainRunStatus.Cancelled)
                {
                    status = outcome.Status;
                    break;
                }
                continue;
            }
            if (stage.Action is VirtualMachineChainAction vm)
            {
                var outcome = await ExecuteQemuAsync(vm, chainRun, flatIndex++, payload, ct, stage.ExecutionPolicy);
                payload = outcome.Payload;
                if (outcome.Status is ChainRunStatus.Failed or ChainRunStatus.Cancelled)
                {
                    status = outcome.Status;
                    break;
                }
                continue;
            }

            if (stage.Action is SendEmailChainAction email)
            {
                var actionIndex = flatIndex++;
                chainRun.MarkStepRunning(actionIndex, runId: null, _clock.UtcNow);
                await SaveProgressAsync(chainRun, ct);
                try
                {
                    if (_communications is null
                        || _permissions is null
                        || !await _permissions.HasAsync(Permission.EmailSend, ct))
                    {
                        throw new UnauthorizedAccessException(
                                                $"The '{Permission.EmailSend}' permission is required to send chain email.");
                    }
                    EnsureEmailReleaseAllowed(payload);
                    var recipient = RenderTemplate(email.Recipient, payload);
                    var recipientName = RenderTemplate(email.RecipientName, payload);
                    var subject = RenderTemplate(email.Subject, payload);
                    var body = RenderTemplate(email.Body, payload);
                    var attachments = ResolveEmailAttachments(email.AttachmentPath, payload);
                    _ = new MailAddress(recipient);
                    if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
                    {
                        throw new InvalidOperationException(
                                                "Email subject and body must not be empty after payload substitution.");
                    }
                    var delivery = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, actionIndex,
                        token => _communications.SendEmailAsync(recipient, recipientName, subject, body, token, attachments), ct);
                    chainRun.MarkStepFinished(actionIndex, runId: null,
                        ChainStepStatus.Succeeded, _clock.UtcNow,
                        delivery.Provider, delivery.ExternalId);
                    await SaveProgressAsync(chainRun, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    chainRun.MarkStepFinished(actionIndex, runId: null,
                        ChainStepStatus.Failed, _clock.UtcNow,
                        _communications?.EmailProvider, error: ShortError(ex.Message));
                    await SaveProgressAsync(chainRun, ct);
                    status = ChainRunStatus.Failed;
                    break;
                }
                continue;
            }

            if (stage.Action is SendSmsChainAction sms)
            {
                var actionIndex = flatIndex++;
                chainRun.MarkStepRunning(actionIndex, runId: null, _clock.UtcNow);
                await SaveProgressAsync(chainRun, ct);
                try
                {
                    if (_communications is null
                        || _permissions is null
                        || !await _permissions.HasAsync(Permission.SmsSend, ct))
                    {
                        throw new UnauthorizedAccessException(
                                                $"The '{Permission.SmsSend}' permission is required to send chain SMS.");
                    }
                    EnsureReleaseAllowed(payload, "sms");
                    var recipient = RenderTemplate(sms.Recipient, payload);
                    var body = RenderTemplate(sms.Body, payload);
                    var digits = new string(recipient.Where(char.IsDigit).ToArray());
                    if (!recipient.StartsWith('+') || digits.Length is < 8 or > 15)
                    {
                        throw new InvalidOperationException(
                                                "SMS recipient must be an international number such as +61412345678.");
                    }
                    if (string.IsNullOrWhiteSpace(body))
                    {
                        throw new InvalidOperationException(
                                                "SMS body must not be empty after payload substitution.");
                    }
                    var delivery = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, actionIndex, token => _communications.SendSmsAsync(recipient, body, token), ct);
                    chainRun.MarkStepFinished(actionIndex, runId: null,
                        ChainStepStatus.Succeeded, _clock.UtcNow,
                        delivery.Provider, delivery.ExternalId);
                    await SaveProgressAsync(chainRun, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    chainRun.MarkStepFinished(actionIndex, runId: null,
                        ChainStepStatus.Failed, _clock.UtcNow,
                        _communications?.SmsProvider, error: ShortError(ex.Message));
                    await SaveProgressAsync(chainRun, ct);
                    status = ChainRunStatus.Failed;
                    break;
                }
                continue;
            }

            var stageStartFlat = flatIndex;
            var stagePayload = payload; // every branch of this stage reads the same upstream payload
            var branchOutputs = new string?[stage.JobIds.Count];
            var branchStatuses = new ChainStepStatus[stage.JobIds.Count];

            var branchTasks = Enumerable.Range(0, stage.JobIds.Count).Select(async branchIndex =>
            {
                var flat = stageStartFlat + branchIndex;
                var job = stepJobs[flat];

                if (job is null)
                {
                    branchStatuses[branchIndex] = ChainStepStatus.Failed;
                    await WithProgressLockAsync(progressLock, async () =>
                    {
                        chainRun.MarkStepFinished(flat, runId: null, ChainStepStatus.Failed, _clock.UtcNow);
                        await SaveProgressAsync(chainRun, ct);
                    });
                    return;
                }

                // Pre-allocate the branch's run id and record it before dispatching, so the live
                // pipeline (and the run-status watcher) can address it while it is still executing.
                var stepRunId = Guid.NewGuid();
                await WithProgressLockAsync(progressLock, async () =>
                {
                    chainRun.MarkStepRunning(flat, stepRunId, _clock.UtcNow);
                    await SaveProgressAsync(chainRun, ct);
                });

                var stepPayload = command.StepPayloadOverrides is { } overrides && overrides.TryGetValue(flat, out var args)
                    ? MergePayload(stagePayload, args)
                    : stagePayload;

                var normalizedInput = ChainInputPayload.Object(stepPayload);
                foreach (var field in job.Parameters.Where(field => field.Name.Contains('.')))
                {
                    ChainInputPayload.Set(normalizedInput, field.Name, ChainInputPayload.Get(normalizedInput, field.Name));
                }
                if (job.Parameters.Any(field => field.Name.Contains('.')))
                {
                    stepPayload = normalizedInput.ToJsonString();
                }
                JobRunDetailView run;
                await dispatchGate.WaitAsync(ct);
                try
                {
                    if (await IsCancelledAsync(chainRun.Id, progressLock, ct))
                    {
                        branchStatuses[branchIndex] = ChainStepStatus.Cancelled;
                        return;
                    }
                    run = await RunJobWithPolicyAsync(stage, chainRun, flat, stage.JobIds[branchIndex], stepPayload, stepRunId, progressLock, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    branchStatuses[branchIndex] = ChainStepStatus.Failed;
                    await WithProgressLockAsync(progressLock, async () =>
                    {
                        chainRun.MarkStepFinished(flat, chainRun.Steps[flat].RunId, ChainStepStatus.Failed,
                            _clock.UtcNow, error: ShortError(ex.Message));
                        await SaveProgressAsync(chainRun, ct);
                    });
                    return;
                }
                finally
                {
                    dispatchGate.Release();
                }

                var outcome = ParseStepOutcome(run.Status);
                branchStatuses[branchIndex] = outcome;
                branchOutputs[branchIndex] = PrimaryOutput(run);

                await WithProgressLockAsync(progressLock, async () =>
                {
                    chainRun.MarkStepFinished(flat, run.Id, outcome, _clock.UtcNow);
                    await SaveProgressAsync(chainRun, ct);
                });
            });

            await Task.WhenAll(branchTasks);
            flatIndex += stage.JobIds.Count;

            if (Array.IndexOf(branchStatuses, ChainStepStatus.Failed) >= 0)
            {
                // All-or-nothing: any branch failing halts the chain. Every later stage — including
                // the join that would have followed a fan-out group — stays Pending here and is
                // turned into Skipped by ChainRun.Complete below; it never runs.
                status = ChainRunStatus.Failed;
                break;
            }
            if (Array.IndexOf(branchStatuses, ChainStepStatus.Cancelled) >= 0)
            {
                // A cancelled branch also halts the chain, but marks it Cancelled not Failed.
                status = ChainRunStatus.Cancelled;
                break;
            }
            if (Array.IndexOf(branchStatuses, ChainStepStatus.Partial) >= 0)
            {
                status = ChainRunStatus.Partial;
            }
            payload = MergeContext(payload,
                stage.JobIds.Count == 1 ? branchOutputs[0] : CombineOutputs(branchOutputs));
            chainRun.SetCurrentPayload(payload);
            await SaveProgressAsync(chainRun, ct);
        }

        if (await IsCancelledAsync(chainRun.Id, ct)) status = ChainRunStatus.Cancelled;
        chainRun.Complete(status, payload, _clock.UtcNow);
        await SaveProgressAsync(chainRun, ct);
        await SaveContextAsync(chainRun, payload, ct);

        var finishedAt = _clock.UtcNow;
        chainSpan?.SetTag("status", status.ToString());
        chainSpan?.SetTag("chain.steps.json", BuildStepsTelemetryJson(chainRun));
        JobTelemetry.ChainsCompleted.Add(1, new("status", status.ToString()), new("chain.id", chain.Id.ToString()));
        JobTelemetry.ChainDuration.Record((finishedAt - chainStartedAt).TotalMilliseconds,
            new("status", status.ToString()), new("chain.id", chain.Id.ToString()));

        // The data map's chain edges: the pipeline's final output flows into its mapped tables.
        // Best-effort — ingestion must never fail the chain.
        if (_dataMappings is not null)
        {
            try
            {
                await _dataMappings.IngestChainOutputAsync(chain.Id, chainRun.Id, chain.ProjectId, payload, ct);
            }
            catch { /* isolated inside the service too */ }
        }

        return ChainRunMapper.ToView(chainRun);
    }

    private async Task<T> WithStepPolicyAsync<T>(StepExecutionPolicy? policy, ChainRun run, int? index,
        Func<CancellationToken, Task<T>> execute, CancellationToken ct, SemaphoreSlim? progressLock = null,
        Func<T, bool>? failed = null, int? retriesUsed = null)
    {
        try
        {
            return await WorkflowStepExecution.RunAsync(policy, execute, ct,
                retriesUsed ?? (index is { } step ? run.Steps[step].RetryCount : 0), async (retry, reason) =>
                {
                    if (index is not { } stepIndex) return;
                    async Task RecordAsync()
                    {
                        run.RecordStepRetry(stepIndex, ShortError($"Retry {retry}/{policy!.MaxRetries}: {reason}"), _clock.UtcNow);
                        await SaveProgressAsync(run, ct);
                    }
                    if (progressLock is null) await RecordAsync();
                    else await WithProgressLockAsync(progressLock, RecordAsync);
                }, failed, async () =>
                {
                    var cancelled = progressLock is null ? await IsCancelledAsync(run.Id, ct)
                        : await IsCancelledAsync(run.Id, progressLock, ct);
                    if (cancelled) throw new OperationCanceledException("Workflow was cancelled.");
                });
        }
        catch (ExecutionSafetyException ex)
        {
            if (index is { } step)
            {
                async Task RecordAsync()
                {
                    run.AppendAgentActivity(step, new(_clock.UtcNow, ExecutionSafetyException.ActivityKind, ShortError(ex.Message)));
                    await SaveProgressAsync(run, ct);
                }
                if (progressLock is null) await RecordAsync();
                else await WithProgressLockAsync(progressLock, RecordAsync);
            }
            throw;
        }
    }

    private Task<JobRunDetailView> RunJobWithPolicyAsync(ChainStage stage, ChainRun run, int index,
        Guid jobId, string? payload, Guid runId, SemaphoreSlim progressLock, CancellationToken ct)
    {
        var attempt = 0;
        return WithStepPolicyAsync(stage.ExecutionPolicy, run, index, async token =>
        {
            if (attempt++ > 0)
            {
                runId = Guid.NewGuid();
                await WithProgressLockAsync(progressLock, async () =>
                {
                    run.MarkStepRunning(index, runId, _clock.UtcNow);
                    await SaveProgressAsync(run, ct);
                });
            }
            return await _jobRunner.RunWorkflowStepAsync(jobId, payload, runId, token, useJobRetries: stage.ExecutionPolicy is null);
        }, ct, progressLock, failed: result => result.Status == "Failed");
    }

    private async Task<ChainRunView> RunChildAsync(Guid workflowId, string? payload, IDispatcher? dispatcher,
        CancellationToken attemptToken, CancellationToken ct)
    {
        var command = new RunJobChainCommand(workflowId, payload, ChainRunId: Guid.NewGuid());
        try
        {
            var result = dispatcher is null ? await RunChainAsync(command, attemptToken) : await dispatcher.Send(command, attemptToken);
            if (ExecutionSafetyException.IsBlocked(result))
                throw new ExecutionSafetyException("AI safety review blocked a step in the sub-workflow. Automatic retries were stopped; inspect the child run for details.");
            return result;
        }
        catch (OperationCanceledException) when (attemptToken.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            if (dispatcher is not null) await dispatcher.Send(new CancelChainRunCommand(command.ChainRunId!.Value), ct);
            else if (await _runs.GetByIdAsync(command.ChainRunId!.Value, ct) is { } child)
            {
                foreach (var step in child.Steps.Where(step => step.Status == ChainStepStatus.Running).ToArray())
                    child.MarkStepFinished(step.Index, step.RunId, ChainStepStatus.Cancelled, _clock.UtcNow);
                child.Complete(ChainRunStatus.Cancelled, child.FinalOutput, _clock.UtcNow);
                await SaveProgressAsync(child, ct);
            }
            throw;
        }
    }

    private async Task<(GateResult Result, string? Payload)> EvaluateGateAsync(
        ChainGate gate, string? payload, ChainRun chainRun, CancellationToken ct)
    {
        if (gate is not ConditionGate { ReviewQuestion: { } question })
            return (gate.Evaluate(payload), payload);

        var review = await (_jev ?? throw new InvalidOperationException("AI Review is not configured."))
            .EvaluateAsync(question, payload, ct, chainRun.ProjectId);
        if (review["noul"] is not System.Text.Json.Nodes.JsonValue value
            || !value.TryGetValue<double>(out var probability) || !double.IsFinite(probability)
            || probability is < 0 or > 1)
            throw new InvalidOperationException("AI Review returned an invalid probability.");

        review["path"] = probability >= 0.5 ? "true" : "false";
        payload = MergePayload(payload, new System.Text.Json.Nodes.JsonObject { ["ai_gate_review"] = review }.ToJsonString());
        chainRun.SetCurrentPayload(payload);
        await SaveProgressAsync(chainRun, ct);
        return (new GateResult(probability >= 0.5, null), payload);
    }

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteConditionalBranchAsync(
        IReadOnlyList<ChainStage> stages, ChainRun chainRun, string? payload,
        CancellationToken ct, SemaphoreSlim progressLock, SemaphoreSlim dispatchGate)
    {
        var status = ChainRunStatus.Succeeded;
        var branchStageIndex = chainRun.StageCount;

        foreach (var stage in stages)
        {
            var result = await ExecuteConditionalStageAsync(
                stage, chainRun, branchStageIndex++, payload, ct, progressLock, dispatchGate);
            payload = result.Payload;
            status = result.Status;
            if (status is ChainRunStatus.Waiting or ChainRunStatus.Failed or ChainRunStatus.Cancelled)
            {
                break;
            }
        }

        return (payload, status);
    }

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteConditionalStageAsync(
        ChainStage stage, ChainRun chainRun, int stageIndex, string? payload, CancellationToken ct,
        SemaphoreSlim progressLock, SemaphoreSlim dispatchGate)
    {
        if (stage.Gate is { } gate)
        {
            if (gate is ConditionGate && string.IsNullOrWhiteSpace(payload))
            {
                payload = await ResolvePreviousRunPayloadAsync(chainRun.ChainId, null, ct);
            }
            GateResult gateResult;
            try
            {
                (gateResult, payload) = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, null, token => EvaluateGateAsync(gate, payload, chainRun, token), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var failedIndex = chainRun.AppendStep(LoopChainAction.AgentType, stageIndex);
                chainRun.MarkStepFinished(failedIndex, null, ChainStepStatus.Failed, _clock.UtcNow,
                    error: ShortError("Could not choose an automatic if path: " + ex.Message));
                await SaveProgressAsync(chainRun, ct);
                return (payload, ChainRunStatus.Failed);
            }
            if (gateResult.WaitDuration is { } wait)
            {
                var resumeAtStage = stageIndex >= chainRun.StageCount
                    ? Math.Max(chainRun.StageCount - 1, 0)
                    : stageIndex;
                chainRun.Pause(resumeAtStage, payload, _clock.UtcNow.Add(wait));
                await SaveProgressAsync(chainRun, ct);
                await SaveContextAsync(chainRun, payload, ct);
                return (payload, ChainRunStatus.Waiting);
            }
            if (!gateResult.Proceed)
            {
                if (gate is ConditionGate { ElseBranch: { Count: > 0 } elseBranch })
                {
                    return await ExecuteConditionalBranchAsync(elseBranch, chainRun, payload, ct, progressLock, dispatchGate);
                }
                return (payload, ChainRunStatus.Succeeded);
            }
        }

        if (stage.Action is ParallelWorkflowsChainAction parallel)
            return await ExecuteParallelWorkflowsAsync(parallel, chainRun, chainRun.AppendStep(parallel.Type, stageIndex), payload, ct, stage.ExecutionPolicy);
        if (stage.Action is SubWorkflowChainAction child)
            return await ExecuteSubWorkflowAsync(child, chainRun, chainRun.AppendStep(child.Type, stageIndex), payload, ct, stage.ExecutionPolicy);
        if (stage.Action is ContainerBuildChainAction or ContainerRunChainAction)
        {
            return await ExecuteContainerAsync(stage.Action, chainRun, chainRun.AppendStep(stage.Action.Type, stageIndex), payload, ct, stage.ExecutionPolicy);
        }
        if (stage.Action is VirtualMachineChainAction vm)
        {
            return await ExecuteQemuAsync(vm, chainRun, chainRun.AppendStep(vm.Type, stageIndex), payload, ct, stage.ExecutionPolicy);
        }
        if (stage.Action is SendEmailChainAction email)
        {
            var actionIndex = chainRun.AppendStep("send-email", stageIndex);
            chainRun.MarkStepRunning(actionIndex, runId: null, _clock.UtcNow);
            await SaveProgressAsync(chainRun, ct);

            try
            {
                if (_communications is null
                    || _permissions is null
                    || !await _permissions.HasAsync(Permission.EmailSend, ct))
                {
                    throw new UnauthorizedAccessException(
                                        $"The '{Permission.EmailSend}' permission is required to send chain email.");
                }
                EnsureEmailReleaseAllowed(payload);
                var recipient = RenderTemplate(email.Recipient, payload);
                var recipientName = RenderTemplate(email.RecipientName, payload);
                var subject = RenderTemplate(email.Subject, payload);
                var body = RenderTemplate(email.Body, payload);
                var attachments = ResolveEmailAttachments(email.AttachmentPath, payload);
                _ = new MailAddress(recipient);
                if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
                {
                    throw new InvalidOperationException(
                                        "Email subject and body must not be empty after payload substitution.");
                }
                var delivery = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, actionIndex,
                    token => _communications.SendEmailAsync(recipient, recipientName, subject, body, token, attachments), ct);
                chainRun.MarkStepFinished(actionIndex, runId: null,
                    ChainStepStatus.Succeeded, _clock.UtcNow,
                    delivery.Provider, delivery.ExternalId);
                await SaveProgressAsync(chainRun, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                chainRun.MarkStepFinished(actionIndex, runId: null,
                    ChainStepStatus.Failed, _clock.UtcNow,
                    _communications?.EmailProvider, error: ShortError(ex.Message));
                await SaveProgressAsync(chainRun, ct);
                return (payload, ChainRunStatus.Failed);
            }

            return (payload, ChainRunStatus.Succeeded);
        }

        if (stage.Action is SendSmsChainAction sms)
        {
            var actionIndex = chainRun.AppendStep("send-sms", stageIndex);
            chainRun.MarkStepRunning(actionIndex, runId: null, _clock.UtcNow);
            await SaveProgressAsync(chainRun, ct);
            try
            {
                if (_communications is null
                    || _permissions is null
                    || !await _permissions.HasAsync(Permission.SmsSend, ct))
                {
                    throw new UnauthorizedAccessException(
                                        $"The '{Permission.SmsSend}' permission is required to send chain SMS.");
                }
                EnsureReleaseAllowed(payload, "sms");
                var recipient = RenderTemplate(sms.Recipient, payload);
                var body = RenderTemplate(sms.Body, payload);
                var digits = new string(recipient.Where(char.IsDigit).ToArray());
                if (!recipient.StartsWith('+') || digits.Length is < 8 or > 15)
                {
                    throw new InvalidOperationException(
                                        "SMS recipient must be an international number such as +61412345678.");
                }
                if (string.IsNullOrWhiteSpace(body))
                {
                    throw new InvalidOperationException(
                                        "SMS body must not be empty after payload substitution.");
                }
                var delivery = await WithStepPolicyAsync(stage.ExecutionPolicy, chainRun, actionIndex, token => _communications.SendSmsAsync(recipient, body, token), ct);
                chainRun.MarkStepFinished(actionIndex, runId: null,
                    ChainStepStatus.Succeeded, _clock.UtcNow,
                    delivery.Provider, delivery.ExternalId);
                await SaveProgressAsync(chainRun, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                chainRun.MarkStepFinished(actionIndex, runId: null,
                    ChainStepStatus.Failed, _clock.UtcNow,
                    _communications?.SmsProvider, error: ShortError(ex.Message));
                await SaveProgressAsync(chainRun, ct);
                return (payload, ChainRunStatus.Failed);
            }

            return (payload, ChainRunStatus.Succeeded);
        }

        var stagePayload = payload;
        var branchOutputs = new string?[stage.JobIds.Count];
        var branchStatuses = new ChainStepStatus[stage.JobIds.Count];
        var resolvedJobs = new List<Job?>(stage.JobIds.Count);
        foreach (var jobId in stage.JobIds)
        {
            resolvedJobs.Add(await _jobs.GetByIdAsync(jobId, ct));
        }
        var status = ChainRunStatus.Succeeded;

        var branchTasks = Enumerable.Range(0, stage.JobIds.Count).Select(async branchIndex =>
        {
            var job = resolvedJobs[branchIndex];
            int flat = -1;
            Guid stepRunId = Guid.Empty;
            await WithProgressLockAsync(progressLock, async () =>
            {
                flat = chainRun.AppendStep(job?.Id ?? Guid.Empty, job?.Name ?? "(deleted)",
                    stageIndex, branchIndex);
                stepRunId = Guid.NewGuid();
                chainRun.MarkStepRunning(flat, stepRunId, _clock.UtcNow);
                await SaveProgressAsync(chainRun, ct);
            });

            if (job is null)
            {
                branchStatuses[branchIndex] = ChainStepStatus.Failed;
                var error = $"The chain job '{stage.JobIds[branchIndex]}' does not exist.";
                await WithProgressLockAsync(progressLock, async () =>
                {
                    chainRun.MarkStepFinished(flat, runId: null, ChainStepStatus.Failed,
                        _clock.UtcNow, error: error);
                    await SaveProgressAsync(chainRun, ct);
                });
                return;
            }

            await dispatchGate.WaitAsync(ct);
            JobRunDetailView run;
            try
            {
                if (await IsCancelledAsync(chainRun.Id, progressLock, ct))
                {
                    branchStatuses[branchIndex] = ChainStepStatus.Cancelled;
                    return;
                }
                run = await RunJobWithPolicyAsync(stage, chainRun, flat, stage.JobIds[branchIndex], stagePayload, stepRunId, progressLock, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                branchStatuses[branchIndex] = ChainStepStatus.Failed;
                await WithProgressLockAsync(progressLock, async () =>
                {
                    chainRun.MarkStepFinished(flat, chainRun.Steps[flat].RunId, ChainStepStatus.Failed,
                        _clock.UtcNow, error: ShortError(ex.Message));
                    await SaveProgressAsync(chainRun, ct);
                });
                return;
            }
            finally
            {
                dispatchGate.Release();
            }
            var outcome = ParseStepOutcome(run.Status);
            branchStatuses[branchIndex] = outcome;
            branchOutputs[branchIndex] = PrimaryOutput(run);

            await WithProgressLockAsync(progressLock, async () =>
            {
                chainRun.MarkStepFinished(flat, run.Id, outcome, _clock.UtcNow);
                await SaveProgressAsync(chainRun, ct);
            });
        });

        await Task.WhenAll(branchTasks);

        if (Array.IndexOf(branchStatuses, ChainStepStatus.Failed) >= 0)
        {
            return (payload, ChainRunStatus.Failed);
        }
        if (Array.IndexOf(branchStatuses, ChainStepStatus.Cancelled) >= 0)
        {
            return (payload, ChainRunStatus.Cancelled);
        }
        void CompleteBranch()
        {
            if (Array.IndexOf(branchStatuses, ChainStepStatus.Partial) >= 0)
            {
                status = ChainRunStatus.Partial;
                return;
            }
            status = ChainRunStatus.Succeeded;
        }
        CompleteBranch();
        payload = MergeContext(payload,
            stage.JobIds.Count == 1 ? branchOutputs[0] : CombineOutputs(branchOutputs));
        chainRun.SetCurrentPayload(payload);
        await SaveContextAsync(chainRun, payload, ct);

        return (payload, status);
    }

    private async Task<string?> ResolvePreviousRunPayloadAsync(
        Guid chainId, int? resumeFromStageIndex, CancellationToken ct)
    {
        if (resumeFromStageIndex is not null)
        {
            return null;
        }
        var previousRuns = await _runs.ListForChainAsync(chainId, 20, ct);
        foreach (var previous in previousRuns)
        {
            if (previous.Status is not (ChainRunStatus.Succeeded or ChainRunStatus.Partial))
            {
                continue;
            }
            return previous.FinalOutput;
        }

        return null;
    }

    private static async Task WithProgressLockAsync(SemaphoreSlim gate, Func<Task> action)
    {
        await gate.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private static System.Text.Json.Nodes.JsonNode? ParseWorkflowOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        try { return System.Text.Json.Nodes.JsonNode.Parse(output); }
        catch (JsonException) { return JsonSerializer.SerializeToNode(output); }
    }

    private sealed record ParallelWorkflowResult(Guid WorkflowId, string WorkflowName, string Condition, string Status,
        Guid? RunId = null, System.Text.Json.Nodes.JsonNode? Output = null, string? Error = null, bool WhenFalse = false);

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteParallelWorkflowsAsync(
        ParallelWorkflowsChainAction action, ChainRun run, int index, string? payload, CancellationToken ct, StepExecutionPolicy? policy = null)
    {
        run.MarkStepRunning(index, null, _clock.UtcNow);
        await SaveProgressAsync(run, ct);
        try
        {
            if (_permissions is null || !await _permissions.HasAsync(Permission.JobsRun, ct))
                throw new UnauthorizedAccessException("The jobs.run permission is required to run parallel workflows.");
            var dispatcher = _dispatcher ?? throw new InvalidOperationException("Parallel workflow execution is not configured.");
            // Validate each reference before dispatch; branches never share a DbContext or mutable input.
            foreach (var branch in action.Branches)
            {
                var child = await _chains.GetByIdAsync(branch.WorkflowId, ct);
                if (child is null || child.ProjectId != run.ProjectId) throw new InvalidOperationException("Each branch must reference a workflow in this project.");
            }
            using var limit = new SemaphoreSlim(MaxConcurrentBranches);
            using var progressLock = new SemaphoreSlim(1);
            var results = action.Branches.Select(branch => new ParallelWorkflowResult(branch.WorkflowId, branch.WorkflowName, branch.Condition,
                new ConditionGate(branch.Condition).Evaluate(payload).Proceed != branch.WhenFalse ? "Queued" : "Skipped", WhenFalse: branch.WhenFalse)).ToArray();
            async Task PublishAsync(int branchIndex, ParallelWorkflowResult result) => await WithProgressLockAsync(progressLock, async () =>
            {
                results[branchIndex] = result;
                run.SetStepProgressOutput(index, JsonSerializer.Serialize(results, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                await SaveProgressAsync(run, ct);
            });
            await PublishAsync(0, results[0]);
            async Task ExecuteAsync(int branchIndex)
            {
                var branch = results[branchIndex];
                if (branch.Status == "Skipped") return;
                await limit.WaitAsync(ct);
                var parents = ParentRuns.Value;
                try
                {
                    await PublishAsync(branchIndex, branch with { Status = "Running" });
                    ParentRuns.Value = [.. parents ?? [], run.Id];
                    var result = await WithStepPolicyAsync(policy, run, index, token => RunChildAsync(branch.WorkflowId, payload, dispatcher, token, ct), ct, progressLock, failed: result => result.Status == "Failed", retriesUsed: 0);
                    await PublishAsync(branchIndex, new(branch.WorkflowId, branch.WorkflowName, branch.Condition, result.Status, result.Id,
                        ParseWorkflowOutput(result.FinalOutput),
                        result.Steps.FirstOrDefault(step => step.Status == "Failed")?.Error, branch.WhenFalse));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { await PublishAsync(branchIndex, branch with { Status = "Failed", Error = ShortError(ex.Message) }); }
                finally { ParentRuns.Value = parents; limit.Release(); }
            }
            await Task.WhenAll(Enumerable.Range(0, results.Length).Select(ExecuteAsync));
            var status = await IsCancelledAsync(run.Id, ct) || results.Any(result => result.Status == "Cancelled") ? ChainRunStatus.Cancelled
                : results.Any(result => result.Status is not ("Succeeded" or "Partial" or "Skipped")) ? ChainRunStatus.Failed
                : results.Any(result => result.Status == "Partial") ? ChainRunStatus.Partial : ChainRunStatus.Succeeded;
            var output = JsonSerializer.Serialize(results, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            payload = MergeContext(payload, JsonSerializer.Serialize(new Dictionary<string, JsonElement> { [action.OutputField] = JsonSerializer.Deserialize<JsonElement>(output) }));
            run.SetCurrentPayload(payload);
            run.MarkStepFinished(index, null, ParseStepOutcome(status.ToString()), _clock.UtcNow, "Parallel workflows",
                error: status == ChainRunStatus.Failed ? "A matching sub-workflow failed. Inspect the branch results." : null, output: output);
            await SaveProgressAsync(run, ct);
            await SaveContextAsync(run, payload, ct);
            return (payload, status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            run.MarkStepFinished(index, null, ChainStepStatus.Failed, _clock.UtcNow, error: ShortError(ex.Message));
            await SaveProgressAsync(run, ct);
            return (payload, ChainRunStatus.Failed);
        }
    }

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteSubWorkflowAsync(
        SubWorkflowChainAction action, ChainRun run, int index, string? payload, CancellationToken ct, StepExecutionPolicy? policy = null)
    {
        run.MarkStepRunning(index, null, _clock.UtcNow);
        await SaveProgressAsync(run, ct);
        var parents = ParentRuns.Value;
        try
        {
            if (_permissions is null || !await _permissions.HasAsync(Permission.JobsRun, ct))
                throw new UnauthorizedAccessException("The jobs.run permission is required to run sub-workflows.");
            var child = await _chains.GetByIdAsync(action.WorkflowId, ct)
                ?? throw new InvalidOperationException("The sub-workflow no longer exists.");
            if (child.ProjectId != run.ProjectId) throw new InvalidOperationException("Sub-workflows must belong to the same project.");
            ParentRuns.Value = [.. parents ?? [], run.Id];
            var result = await WithStepPolicyAsync(policy, run, index, token => RunChildAsync(child.Id, payload, _dispatcher, token, ct), ct, failed: result => result.Status == "Failed");
            var status = result.Status switch
            {
                "Succeeded" => ChainRunStatus.Succeeded,
                "Partial" => ChainRunStatus.Partial,
                "Cancelled" => ChainRunStatus.Cancelled,
                _ => ChainRunStatus.Failed
            };
            // shortcut: child workflows run to completion; durable waits belong in the parent.
            if (result.Status is "Waiting" or "AwaitingInput")
            {
                var waiting = await _runs.GetByIdAsync(result.Id, ct);
                waiting!.Complete(ChainRunStatus.Cancelled, result.FinalOutput, _clock.UtcNow);
                await SaveProgressAsync(waiting, ct);
            }
            if (status is ChainRunStatus.Succeeded or ChainRunStatus.Partial) payload = MergeContext(payload, result.FinalOutput);
            run.SetCurrentPayload(payload);
            var output = JsonSerializer.Serialize(new { workflowId = child.Id, runId = result.Id, status = result.Status, output = result.FinalOutput });
            run.MarkStepFinished(index, null, ParseStepOutcome(status.ToString()), _clock.UtcNow, "Sub-workflow",
                error: status == ChainRunStatus.Failed ? $"Sub-workflow '{child.Name}' did not complete successfully. {result.Steps.FirstOrDefault(step => step.Status == "Failed")?.Error}" : null,
                output: output);
            await SaveProgressAsync(run, ct);
            await SaveContextAsync(run, payload, ct);
            return (payload, status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            run.MarkStepFinished(index, null, ChainStepStatus.Failed, _clock.UtcNow, "Sub-workflow", error: ShortError(ex.Message));
            await SaveProgressAsync(run, ct);
            return (payload, ChainRunStatus.Failed);
        }
        finally { ParentRuns.Value = parents; }
    }

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteContainerAsync(
        ChainAction action, ChainRun run, int index, string? payload, CancellationToken ct, StepExecutionPolicy? policy = null)
    {
        run.MarkStepRunning(index, null, _clock.UtcNow);
        await SaveProgressAsync(run, ct);
        try
        {
            if (_permissions is null || !await _permissions.HasAsync(Permission.JobsRun, ct))
            {
                throw new UnauthorizedAccessException("The jobs.run permission is required to run container steps.");
            }
            if (_containers is null)
            {
                throw new InvalidOperationException("Container workflow execution is not configured.");
            }
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var task = WithStepPolicyAsync(policy, run, index, token => _containers.ExecuteAsync(action, run.ProjectId, run.Id, index, payload, token), execution.Token, failed: result => result.ExitCode != 0);
            ContainerStepResult result;
            try
            {
                while (!task.IsCompleted)
                {
                    await Task.WhenAny(task, Task.Delay(1000, ct));
                    ct.ThrowIfCancellationRequested();
                    if (await IsCancelledAsync(run.Id, ct))
                    {
                        run.MarkStepFinished(index, null, ChainStepStatus.Cancelled, _clock.UtcNow, "Container");
                        return (payload, ChainRunStatus.Cancelled);
                    }
                }
                result = await task;
            }
            finally
            {
                await execution.CancelAsync();
                try
                {
                    await task;
                }
                catch
                {
                    // Keep the original failure or cancellation.
                }
            }
            var field = action is ContainerBuildChainAction build ? build.OutputField : ((ContainerRunChainAction)action).OutputField;
            var output = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            payload = MergeContext(payload, JsonSerializer.Serialize(new Dictionary<string, JsonElement> { [field] = JsonSerializer.Deserialize<JsonElement>(output) }));
            run.SetCurrentPayload(payload);
            var success = result.ExitCode == 0;
            run.MarkStepFinished(index, null, success ? ChainStepStatus.Succeeded : ChainStepStatus.Failed, _clock.UtcNow, "Container",
                error: success ? null : ShortError(string.IsNullOrWhiteSpace(result.Stderr) ? "Container step failed. See its output." : result.Stderr), output: output);
            await SaveProgressAsync(run, ct);
            await SaveContextAsync(run, payload, ct);
            return (payload, success ? ChainRunStatus.Succeeded : ChainRunStatus.Failed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            run.MarkStepFinished(index, null, ChainStepStatus.Failed, _clock.UtcNow, "Container", error: ShortError(ex.Message));
            await SaveProgressAsync(run, ct);
            return (payload, ChainRunStatus.Failed);
        }
    }

    private async Task<(string? Payload, ChainRunStatus Status)> ExecuteQemuAsync(
        VirtualMachineChainAction action, ChainRun run, int index, string? payload, CancellationToken ct, StepExecutionPolicy? policy = null)
    {
        run.MarkStepRunning(index, null, _clock.UtcNow);
        await SaveProgressAsync(run, ct);
        try
        {
            if (_permissions is null || !await _permissions.HasAsync(Permission.JobsRun, ct))
            {
                throw new UnauthorizedAccessException($"The '{Permission.JobsRun}' permission is required to run a QEMU step.");
            }
            if (_qemu is null)
            {
                throw new InvalidOperationException("QEMU execution is not configured on this host.");
            }
            var result = await WithStepPolicyAsync(policy, run, index, token => RunQemuUntilCancelledAsync(action, run.ProjectId, run.Id, index, payload, token), ct, failed: result => result is { ExitCode: not 0 });
            if (result is null)
            {
                run.MarkStepFinished(index, null, ChainStepStatus.Cancelled, _clock.UtcNow, "QEMU");
                return (payload, ChainRunStatus.Cancelled);
            }
            var output = new
            {
                exitCode = result.ExitCode,
                stdout = result.Stdout,
                stderr = result.Stderr,
                outputTruncated = result.OutputTruncated,
                agentSteps = result.AgentSteps,
                activity = result.Activity
            };
            payload = MergeContext(payload, JsonSerializer.Serialize(new Dictionary<string, object> { [action.OutputField] = output }));
            run.SetCurrentPayload(payload);
            var success = result.ExitCode == 0;
            run.MarkStepFinished(index, null, success ? ChainStepStatus.Succeeded : ChainStepStatus.Failed,
                _clock.UtcNow, "QEMU", error: success ? null : ShortError(string.IsNullOrWhiteSpace(result.Stderr) ? "The QEMU agent did not complete the task." : result.Stderr),
                output: JsonSerializer.Serialize(output));
            await SaveProgressAsync(run, ct);
            await SaveContextAsync(run, payload, ct);
            return (payload, success ? ChainRunStatus.Succeeded : ChainRunStatus.Failed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            run.MarkStepFinished(index, null, ChainStepStatus.Failed, _clock.UtcNow, "QEMU", error: ShortError(ex.Message));
            await SaveProgressAsync(run, ct);
            return (payload, ChainRunStatus.Failed);
        }
    }

    private async Task<VirtualMachineEnvironmentResult?> RunQemuUntilCancelledAsync(VirtualMachineChainAction action, Guid projectId, Guid runId, int step, string? payload, CancellationToken ct)
    {
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var task = _qemu!.RunAsync(action, payload, execution.Token,
            _qemuReplay is null ? null : (frame, token) => _qemuReplay.AppendAsync(runId, step, frame, token), new(projectId, runId, step));
        try
        {
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(1000, ct));
                ct.ThrowIfCancellationRequested();
                if (await IsCancelledAsync(runId, ct))
                {
                    return null;
                }
            }
            if (await IsCancelledAsync(runId, ct))
            {
                return null;
            }
            return await task;
        }
        finally
        {
            await execution.CancelAsync();
            try
            {
                await task;
            }
            catch { /* Preserve the result or exception from the execution above. */ }
        }
    }

    private async Task<System.Text.Json.Nodes.JsonNode?> RunAgentUntilCancelledAsync(
        LoopChainAction action, ChainRun run, int step, string? payload, CancellationToken ct)
    {
        // Agent queries run concurrently with cancellation polling and progress writes on the parent scope.
        await using var scope = _scopes?.CreateAsyncScope();
        var agent = scope?.ServiceProvider.GetRequiredService<IWorkflowAgentRunner>() ?? _agentRunner
            ?? throw new InvalidOperationException("Automatic workflow agents are not configured.");
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progress = new System.Collections.Concurrent.ConcurrentQueue<AgentActivity>();
        var task = agent.RunAsync(run.ProjectId, run.ChainId, run.Id, step, action, payload, execution.Token, progress.Enqueue);
        async Task FlushAsync()
        {
            var changed = false;
            while (progress.TryDequeue(out var activity))
            {
                run.AppendAgentActivity(step, activity);
                changed = true;
            }
            if (changed) await SaveProgressAsync(run, ct);
        }
        try
        {
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(1000, ct));
                ct.ThrowIfCancellationRequested();
                if (await IsCancelledAsync(run.Id, ct)) return null;
                await FlushAsync();
            }
            if (await IsCancelledAsync(run.Id, ct)) return null;
            await FlushAsync();
            return await task;
        }
        finally
        {
            await execution.CancelAsync();
            try { await task; } catch { /* Preserve the result or failure above. */ }
        }
    }

    private static string MergePayload(string? chained, string args)
    {
        if (string.IsNullOrWhiteSpace(chained))
        {
            return args;
        }
        try
        {
            var argsNode = System.Text.Json.Nodes.JsonNode.Parse(args) as System.Text.Json.Nodes.JsonObject
                ?? throw new JsonException();
            if (System.Text.Json.Nodes.JsonNode.Parse(chained) is System.Text.Json.Nodes.JsonObject prevObj)
            {
                DeepMerge(prevObj, argsNode);
                return prevObj.ToJsonString();
            }
            argsNode["previous"] = System.Text.Json.Nodes.JsonNode.Parse(chained);
            return argsNode.ToJsonString();
        }
        catch
        {
            return args; // unparseable input — the collected parameters win
        }
    }

    private async Task SaveProgressAsync(ChainRun run, CancellationToken ct)
    {
        await _runs.UpdateAsync(run, ct);
        await _uow.SaveChangesAsync(ct);
    }

    private async Task<bool> IsCancelledAsync(Guid runId, CancellationToken ct)
    {
        foreach (var id in (ParentRuns.Value ?? []).Append(runId))
            if ((await _runs.GetByIdAsync(id, ct))?.Status == ChainRunStatus.Cancelled) return true;
        return false;
    }

    private async Task<bool> IsCancelledAsync(Guid runId, SemaphoreSlim progressLock, CancellationToken ct)
    {
        await progressLock.WaitAsync(ct);
        try
        {
            return await IsCancelledAsync(runId, ct);
        }
        finally
        {
            progressLock.Release();
        }
    }

    private async Task SaveContextAsync(ChainRun run, string? payload, CancellationToken ct)
    {
        if (_contextStore is null)
        {
            return;
        }
        try
        {
            await _contextStore.SetAsync(run.Id, payload, ct);
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Could not write chain context {ChainRunId} to Redis; DB checkpoint remains authoritative.", run.Id);
        }
    }

    private static string? MergeContext(string? context, string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return context;
        }        // The first stage has no accumulated state. Forward its artifact
        // unchanged; in particular, never synthesize a "previous": null field.
        if (string.IsNullOrWhiteSpace(context))
        {
            return output;
        }
        try
        {
            var next = System.Text.Json.Nodes.JsonNode.Parse(output);
            if (next is System.Text.Json.Nodes.JsonObject nextObject)
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(context ?? "null") is System.Text.Json.Nodes.JsonObject current)
                {
                    DeepMerge(current, nextObject);
                    return current.ToJsonString();
                }
                nextObject["previous"] = context is null ? null : System.Text.Json.Nodes.JsonNode.Parse(context);
                return nextObject.ToJsonString();
            }
            if (next is System.Text.Json.Nodes.JsonArray branches
                && System.Text.Json.Nodes.JsonNode.Parse(context ?? "null") is System.Text.Json.Nodes.JsonObject envelope)
            {
                envelope["branches"] = branches;
                return envelope.ToJsonString();
            }
            return next?.ToJsonString();
        }
        catch (JsonException)
        {
            return output;
        }
    }

    private static void DeepMerge(System.Text.Json.Nodes.JsonObject target, System.Text.Json.Nodes.JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (value is System.Text.Json.Nodes.JsonObject sourceObject
                && target[key] is System.Text.Json.Nodes.JsonObject targetObject)
            {
                DeepMerge(targetObject, sourceObject);
                continue;
            }
            target[key] = value?.DeepClone();
        }
    }

    private static ChainStepStatus ParseStepOutcome(string runStatus) => runStatus switch
    {
        "Succeeded" => ChainStepStatus.Succeeded,
        "Partial" => ChainStepStatus.Partial,
        "Cancelled" => ChainStepStatus.Cancelled,
        _ => ChainStepStatus.Failed,
    };

    /// <summary>The run's primary output, as the next stage's stdin payload: the reduce artifact when
    /// present (the final aggregate), a lone shard's artifact as-is, else a JSON array of the shard
    /// artifacts (raw values when they are JSON, JSON-encoded strings otherwise). When no stdout
    /// artifact was produced, non-binary named output files (<see cref="RunArtifactView"/>) are
    /// used as a fallback so downstream chain stages still receive the run's data.</summary>
    internal static string? PrimaryOutput(JobRunDetailView run)
    {
        if (run.ReduceResult?.Artifact is { Length: > 0 } reduce)
        {
            return reduce;
        }
        var artifacts = run.ShardResults
            .OrderBy(s => s.Index)
            .Where(s => !string.IsNullOrWhiteSpace(s.Artifact))
            .Select(s => s.Artifact!)
            .ToList();
        if (artifacts.Count > 0)
        {
            return artifacts.Count == 1 ? artifacts[0] : CombineJsonValues(artifacts);
        }
        var namedContents = run.ShardResults
            .OrderBy(s => s.Index)
            .SelectMany(s => s.Artifacts)
            .Where(a => !a.IsBinary && !string.IsNullOrWhiteSpace(a.Content))
            .Select(a => a.Content)
            .ToList();
        if (namedContents.Count == 0)
        {
            return null;
        }
        if (namedContents.Count == 1)
        {
            return namedContents[0];
        }
        return CombineJsonValues(namedContents);
    }

    /// <summary>The join's stdin input: every fan-out branch's primary output, in branch order,
    /// combined with the same convention <see cref="PrimaryOutput"/> uses for multiple shard
    /// artifacts — a raw JSON array whose elements are embedded as-is when they're already valid
    /// JSON, else JSON-encoded as a string. A branch with no output (e.g. it produced nothing)
    /// contributes a JSON <c>null</c>.</summary>
    internal static string? CombineOutputs(IReadOnlyList<string?> branchOutputs)
    {
        if (branchOutputs.Count == 0)
        {
            return null;
        }
        if (branchOutputs.Count == 1)
        {
            return branchOutputs[0];
        }
        return CombineJsonValues(branchOutputs.Select(o => o ?? "null"));
    }

    private static string CombineJsonValues(IEnumerable<string> values)
    {
        var parts = values.Select(v =>
        {
            try
            {
                using var doc = JsonDocument.Parse(v);
                return v; // already valid JSON — embed raw
            }
            catch
            {
                return JsonSerializer.Serialize(v); // plain text — embed as a JSON string
            }
        });
        return "[" + string.Join(",", parts) + "]";
    }

    private static readonly Regex TemplatePath = new(
        "\\{\\{\\s*([^{}]+?)\\s*\\}\\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string RenderTemplate(string template, string? payload)
    {
        if (string.IsNullOrEmpty(template) || !TemplatePath.IsMatch(template))
        {
            return template;
        }
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidOperationException("Message template needs a previous-stage payload.");
        }
        using var document = JsonDocument.Parse(payload);
        return TemplatePath.Replace(template, match =>
        {
            if (!TryResolvePath(document.RootElement, match.Groups[1].Value, out var value))
            {
                throw new InvalidOperationException(
                                $"Message template path '{match.Groups[1].Value}' was not found in the previous-stage payload.");
            }
            return value.ValueKind == JsonValueKind.String
                            ? value.GetString() ?? ""
                            : value.ToString();
        });
    }

    /// <summary>
    /// Resolves a provider-neutral attachment object (or array) from the previous stage JSON.
    /// Supported keys are <c>name</c>/<c>fileName</c>, <c>content</c>/<c>data</c> or
    /// <c>contentBase64</c>, and <c>contentType</c>/<c>mimeType</c>. Binary content must either use
    /// the explicit base64 key or set <c>isBinary</c>/<c>isBase64</c> to true. URLs are deliberately
    /// not fetched, avoiding an SSRF path from workload output into the portal network.
    /// </summary>
    internal static IReadOnlyList<ClientEmailAttachment> ResolveEmailAttachments(
        string attachmentPath,
        string? payload)
    {
        if (string.IsNullOrWhiteSpace(attachmentPath))
        {
            return Array.Empty<ClientEmailAttachment>();
        }
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidOperationException("Email attachments need a previous-stage JSON payload.");
        }
        var path = attachmentPath.Trim();
        var templateMatch = TemplatePath.Match(path);
        void ResolveArtifact()
        {
            if (templateMatch.Success && templateMatch.Length == path.Length)
            {
                path = templateMatch.Groups[1].Value;
                return;
            }
            if (TemplatePath.IsMatch(path))
            {
                throw new InvalidOperationException("Attachment mapping must contain one JSON path only.");
            }
        }
        ResolveArtifact();
        using var document = JsonDocument.Parse(payload);
        if (!TryResolvePath(document.RootElement, path, out var value))
        {
            throw new InvalidOperationException(
                        $"Email attachment path '{path}' was not found in the previous-stage payload.");
        }
        var values = value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(item => item.Clone()).ToList()
            : new List<JsonElement> { value.Clone() };
        if (values.Count == 0)
        {
            return Array.Empty<ClientEmailAttachment>();
        }
        if (values.Count > 20)
        {
            throw new InvalidOperationException("An email action can attach at most 20 files.");
        }
        var result = new List<ClientEmailAttachment>(values.Count);
        long totalBytes = 0;
        foreach (var (item, index) in values.Select((item, index) => (item, index)))
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                                $"Email attachment {index + 1} must be a JSON object with name and content fields.");
            }
            var name = JsonString(item, "name", "fileName", "filename");
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException($"Email attachment {index + 1} is missing its file name.");
            }
            name = Path.GetFileName(name.Trim());
            if (name.Length == 0 || name.Length > 255)
            {
                throw new InvalidOperationException($"Email attachment {index + 1} has an invalid file name.");
            }
            var explicitBase64 = TryJsonString(item, out var content, "contentBase64", "base64");
            if (!explicitBase64 && !TryJsonString(item, out content, "content", "data"))
            {
                throw new InvalidOperationException($"Email attachment '{name}' is missing its content.");
            }
            var binary = explicitBase64 || JsonBool(item, "isBinary", "isBase64");
            byte[] bytes;
            byte[] AppendArtifact()
            {
                byte[] resolvedBytes;
                if (binary)
                {
                    try
                    {
                        resolvedBytes = Convert.FromBase64String(content!);
                    }
                    catch (FormatException)
                    {
                        throw new InvalidOperationException($"Email attachment '{name}' is not valid base64.");
                    }
                    return resolvedBytes;
                }
                resolvedBytes = Encoding.UTF8.GetBytes(content!);
                return resolvedBytes;
            }
            bytes = AppendArtifact();
            totalBytes += bytes.LongLength;
            if (totalBytes > 10 * 1024 * 1024)
            {
                throw new InvalidOperationException("Email attachments exceed the 10 MB total limit.");
            }
            var contentType = JsonString(item, "contentType", "mimeType");
            if (string.IsNullOrWhiteSpace(contentType))
            {
                contentType = binary ? "application/octet-stream" : "text/plain; charset=utf-8";
            }
            result.Add(new ClientEmailAttachment(name, contentType, Convert.ToBase64String(bytes)));
        }
        return result;
    }

    private static string? JsonString(JsonElement item, params string[] names)
        => TryJsonString(item, out var value, names) ? value : null;

    private static bool TryJsonString(JsonElement item, out string? value, params string[] names)
    {
        foreach (var property in item.EnumerateObject())
        {
            if (!names.Any(name => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                break;
            }
            value = property.Value.GetString();
            return value is not null;
        }
        value = null;
        return false;
    }

    private static bool JsonBool(JsonElement item, params string[] names)
    {
        foreach (var property in item.EnumerateObject())
        {
            if (!names.Any(name => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            return property.Value.ValueKind == JsonValueKind.True;
        }
        return false;
    }

    internal static void EnsureEmailReleaseAllowed(string? payload)
        => EnsureReleaseAllowed(payload, "email");

    private static void EnsureReleaseAllowed(string? payload, string channel)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return;
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return;
        }
        using (document)
        {
            var flags = new List<bool>();
            CollectReleaseFlags(document.RootElement, flags, channel);
            if (flags.Count > 0 && flags.Any(flag => !flag))
            {
                throw new InvalidOperationException(
                                $"Client {channel} delivery is blocked because the previous-stage release object does not permit {channel}/client release.");
            }
        }
    }

    private static void CollectReleaseFlags(
        JsonElement element, ICollection<bool> flags, string channel)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var normalized = new string(property.Name
                    .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
                if (normalized is "clientrelease" or "clientallowed" or "releaseclient"
                    || normalized == channel + "release"
                    || normalized == channel + "allowed"
                    || normalized == "release" + channel)
                {
                    if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        flags.Add(property.Value.GetBoolean());
                    }
                }
                CollectReleaseFlags(property.Value, flags, channel);
            }
            return;
        }
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectReleaseFlags(item, flags, channel);
            }
        }
    }

    private static bool TryResolvePath(JsonElement root, string rawPath, out JsonElement value)
    {
        value = root;
        var path = rawPath.Trim().TrimStart('$').TrimStart('.');
        if (path.Length == 0)
        {
            return true;
        }
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty(segment, out var property))
            {
                value = property;
                continue;
            }
            if (value.ValueKind == JsonValueKind.Array
                && int.TryParse(segment, out var index)
                && index >= 0 && index < value.GetArrayLength())
            {
                value = value[index];
                continue;
            }
            return false;
        }
        return true;
    }

    private static string ShortError(string value)
        => value.Length <= 500 ? value : value[..497] + "…";

    /// <summary>
    /// The chain's step summary, attached to the <c>job.chain</c> span as a single tag when the run
    /// finishes. There's no way to tag stage/branch position onto each dispatched <c>job.run</c>
    /// activity from here without reaching into <c>RunJobHandler</c> (out of scope for this change),
    /// so the chain — which already owns this structure via <see cref="ChainRun"/> — publishes it
    /// itself; the Infrastructure collector parses this tag back into
    /// <see cref="PlaceContext.Application.Observability.ChainRunStepTelemetry"/> when it captures the stopped <c>job.chain</c> activity.
    /// </summary>
    private static string BuildStepsTelemetryJson(ChainRun chainRun)
        => JsonSerializer.Serialize(chainRun.Steps.Select(s => new
        {
            stageIndex = s.StageIndex,
            branchIndex = s.BranchIndex,
            jobId = s.JobId,
            jobName = s.JobName,
            runId = s.RunId,
            status = s.Status.ToString(),
            durationMs = s.StartedAt is { } started && s.FinishedAt is { } finished
                ? (finished - started).TotalMilliseconds
                : (double?)null,
        }));
}
