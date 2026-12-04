using System.Text.Json;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application;
using PlaceContext.Application.Workload.VirtualMachines;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Host.Components.Models;
using PlaceContext.Host.Components.ViewModels.Helpers;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class JobChainsViewModel
{
    // ── Pipeline runs state ───────────────────────────────────────────────────────────────────
    public IReadOnlyList<ChainRunView>? ChainRuns
    {
        get; private set;
    }
    public ChainRunView? OpenRun
    {
        get; private set;
    }
    public JobRunDetailView? StepRunDetail
    {
        get; private set;
    }
    private int? _executionStepIndex;
    public ChainStepRunView? ExecutionStep => OpenRun?.Steps.FirstOrDefault(step => step.Index == _executionStepIndex);
    public IReadOnlyList<ChainStepRunView> ExecutionLogSteps => LogSteps.Where(step => step.Index == _executionStepIndex).ToArray();

    public async Task OpenExecutionStepAsync(ChainStepRunView step, bool showLogs = true)
    {
        if (OpenRun?.Steps.Any(candidate => candidate.Index == step.Index) != true) return;
        _executionStepIndex = step.Index;
        SelectedStepRunId = null;
        StepRunDetail = null;
        StepOutputError = null;
        NotifyStateChanged();
        await RefreshStepOutputAsync(OpenRun);
        NotifyStateChanged();
    }

	public async Task CloseExecutionStepAsync()
	{
		_executionStepIndex = null;
		_executionLogsVisible = false;
		ClearStepRunOutput();
		if (RunTab == WorkflowRunTab.Logs && OpenRun is { } run)
			await RefreshStepOutputAsync(run);
		NotifyStateChanged();
	}

    public Guid? SelectedStepRunId
    {
        get; private set;
    }
    public string? StepOutputError
    {
        get; private set;
    }
    public IReadOnlyList<(string Path, string Value)> ContextRows =>
        FlattenContext(OpenRun?.FinalOutput, 250);

	private const int ReviewEvidenceCharacterLimit = 16_384;
	public bool ReviewEvidenceDeferred => OpenRun?.FinalOutput?.Length > ReviewEvidenceCharacterLimit;
	public IReadOnlyList<(string Path, string Value)> ReviewEvidenceRows =>
		ReviewEvidenceDeferred ? [] : FlattenContext(OpenRun?.FinalOutput, 5);
    public bool FollowNewest
    {
        get; set;
    }
    private CancellationTokenSource? _pollCts;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private Dictionary<Guid, string> _runRevisions = new();

    private static IReadOnlyList<(string Path, string Value)> FlattenContext(string? json, int limit)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<(string, string)>();
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var rows = new List<(string, string)>();
            Flatten(doc.RootElement, "", rows, limit);
            return rows;
        }
        catch (JsonException)
        {
            return new[] { ("payload", json) };
        }
    }

    private static void Flatten(
        JsonElement node,
        string path,
        List<(string Path, string Value)> rows,
        int limit
    )
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (rows.Count >= limit) break;
                Flatten(property.Value, string.IsNullOrEmpty(path) ? property.Name : $"{path}.{property.Name}", rows, limit);
            }
            return;
        }
        if (node.ValueKind == JsonValueKind.Array)
        {
            rows.Add((path, node.GetRawText()));
            return;
        }
        rows.Add((path, node.ToString()));
    }

    // ── Run-input prompt state ────────────────────────────────────────────────────────────────
    public JobChainView? RunPromptChain
    {
        get; private set;
    }
    public List<(int Index, JobView Job)> RunPromptSteps { get; } = new();
    public Dictionary<string, string> RunArgs => _runPrompt.Args;
    public string? RunPromptError => _runPrompt.Error;
    public string RunAttachment { get; private set; } = "";

    private readonly ParameterPromptState _resumePrompt = new();
    private Guid? _resumeRequestId;
    public string? ResumeError
    {
        get; private set;
    }
    public bool Resuming
    {
        get; private set;
    }
    public bool? PendingHumanAnswer
    {
        get; private set;
    }
    private Guid? _pendingHumanRunId;
    private Guid? _pendingHumanRequestId;
    public bool HumanConfirmationCurrent => PendingHumanAnswer is not null
        && OpenRun is { } currentRun
        && currentRun.Id == _pendingHumanRunId
        && currentRun.InputRequest is { } request
        && request.Id == _pendingHumanRequestId
        && request.SubmittedValues is null
        && request.Kind == LoopChainAction.HumanType
        && request.ResponseType == LoopChainAction.YesNoResponse;

    public int RunsAwaitingInput => ChainRuns?.Count(run => run.Status == "AwaitingInput") ?? 0;
    public int RunsFailedOrPartial => ChainRuns?.Count(run => run.Status is "Failed" or "Partial") ?? 0;
    public int RunsSucceeded => ChainRuns?.Count(run => run.Status == "Succeeded") ?? 0;
    public static bool NeedsHumanInput(ChainRunView run) =>
        run.Status == "AwaitingInput" && run.InputRequest is { Kind: LoopChainAction.HumanType };

	private Guid? _openedHumanInputId;

	public ChainInputRequest? HumanReviewRequest => OpenRun is { } run && NeedsHumanInput(run)
		&& run.InputRequest is { SubmittedValues: null } request && !CanResumeAgentAutomatically
			? request : null;

	public bool ShowHumanInput => HumanReviewRequest is { } request && request.Id == _openedHumanInputId;

	public void OpenHumanInput()
	{
		_openedHumanInputId = HumanReviewRequest?.Id;
		NotifyStateChanged();
	}

	public void CloseHumanInput()
	{
		if (Resuming) return;
		_openedHumanInputId = null;
		NotifyStateChanged();
	}

    public void RequestHumanAnswer(bool answer)
    {
        if (Resuming || _submissions is null || OpenRun is not { } run || !NeedsHumanInput(run)
            || run.InputRequest is not { ResponseType: LoopChainAction.YesNoResponse, SubmittedValues: null } request)
        {
            return;
        }
        PendingHumanAnswer = answer;
        _pendingHumanRunId = run.Id;
        _pendingHumanRequestId = request.Id;
        NotifyStateChanged();
    }

    public void CancelHumanAnswer()
    {
        if (Resuming)
        {
            return;
        }
        ClearHumanConfirmation();
        NotifyStateChanged();
    }

    public async Task ConfirmHumanAnswerAsync()
    {
        if (!HumanConfirmationCurrent || PendingHumanAnswer is not { } answer || Resuming)
        {
            return;
        }
        await ResumeWithInputsCoreAsync(answer);
        if (ResumeError is null)
        {
            ClearHumanConfirmation();
        }
        NotifyStateChanged();
    }

    private void ClearHumanConfirmation()
    {
        PendingHumanAnswer = null;
        _pendingHumanRunId = null;
        _pendingHumanRequestId = null;
    }

    public string GetResumeArg(int index, string name)
    {
        if (_resumeRequestId != OpenRun?.InputRequest?.Id)
        {
            _resumePrompt.Clear();
            _resumeRequestId = OpenRun?.InputRequest?.Id;
            ResumeError = null;
            foreach (var step in OpenRun?.InputRequest?.Steps ?? [])
            {
                foreach (var field in step.Parameters)
                {
                    _resumePrompt.Set(ArgKey(step.Index, field.Name), step.Values?.GetValueOrDefault(field.Name)?.ToString() ?? "");
                }
            }
        }
        return _resumePrompt.Get(ArgKey(index, name));
    }

    public void SetResumeArg(int index, string name, string value) => _resumePrompt.Set(ArgKey(index, name), value);

    public bool CanResumeAgentAutomatically
    {
        get
        {
            if (OpenRun is not { Status: "AwaitingInput", InputRequest: { Steps.Count: 1 } request } run) return false;
            var stageIndex = run.Steps.FirstOrDefault(step => step.Index == request.Steps[0].Index)?.StageIndex;
            var stages = Chains?.FirstOrDefault(chain => chain.Id == run.ChainId)?.Stages;
            return stageIndex is { } index && stages is not null && index >= 0 && index < stages.Count
                && stages[index].Action is LoopChainActionView { AgentProvider: LoopChainAction.AutomaticAgent };
        }
    }

    public async Task ResumeAgentAutomaticallyAsync()
    {
        if (!CanResumeAgentAutomatically || OpenRun?.InputRequest is not { } request || _submissions is null || Resuming) return;
        Resuming = true;
        ResumeError = null;
        try
        {
            await _submissions.ResumeAgentAsync(OpenRun.Id, request.Id);
            await RefreshRunsAsync(OpenRun.ChainId);
        }
        catch (Exception ex) { ResumeError = ex.Message; }
        finally { Resuming = false; NotifyStateChanged(); }
    }

    public Task ResumeWithInputsAsync() => ResumeWithInputsCoreAsync(null);
    public Task RespondYesNoAsync(bool answer) => ResumeWithInputsCoreAsync(answer);

    private async Task ResumeWithInputsCoreAsync(bool? answer)
    {
        if (OpenRun?.InputRequest is not { } request || _submissions is null || Resuming)
        {
            return;
        }
        Resuming = true;
        ResumeError = null;
        try
        {
            if (request.ResponseType == LoopChainAction.YesNoResponse && answer is null)
            {
                throw new ArgumentException("Choose Yes or No to continue.");
            }
            var values = request.Steps.ToDictionary(step => step.Index.ToString(), step =>
                            request.ResponseType == LoopChainAction.YesNoResponse
                                ? JsonSerializer.SerializeToElement(step.Parameters.ToDictionary(field => field.Name, _ => answer!.Value))
                                : JsonSerializer.Deserialize<JsonElement>(ParameterPromptState.ToJsonPayload(step.Parameters,
                                    name => GetResumeArg(step.Index, name))));
            await _submissions.ResumeAsync(OpenRun.Id, request.Id, JsonSerializer.Serialize(values));
            await RefreshRunsAsync(OpenRun.ChainId);
        }
        catch (Exception ex)
        {
            ResumeError = ex.Message;
        }
        finally
        {
            Resuming = false;
            NotifyStateChanged();
        }
    }

    // ── Run workflow ─────────────────────────────────────────────────────────────────────────────
    public bool SubmittingRun { get; private set; }

    public Task RunChainAsync(JobChainView chain, IReadOnlyList<JobView>? jobs = null, IReadOnlyList<JobChainView>? workflows = null)
    {
        Message = null;
        ChainParameterPromptPlan plan;
        try { plan = ChainParameterPromptPlan.Build(chain, jobs ?? Jobs ?? Array.Empty<JobView>(), workflows ?? Chains); }
        catch (ArgumentException ex) { Message = ex.Message; NotifyStateChanged(); return Task.CompletedTask; }
        RunPromptChain = chain;
        RunPromptSteps.Clear();
        RunPromptSteps.AddRange(plan.Steps);
        _runPrompt.Reset(plan.Defaults);
        RunInputFields.Clear();
        RunInputFields.AddRange(plan.Inputs.Select(input => new RunInputField
        { Name = input.Parameter.Name, Type = input.Parameter.Type, Value = input.Value, Definition = input.Parameter }));
        if (RunPromptSteps.Count == 0 && RunInputFields.Count == 0) RunInputFields.Add(new());
        RunAttachment = "";
        NotifyStateChanged();
        return Task.CompletedTask;
    }

    public string GetArg(string name) => _runPrompt.Get(name);

    public void SetArg(string name, string value) => _runPrompt.Set(name, value);

    public void SetRunAttachment(string value) => RunAttachment = value;

    public async Task SubmitRunPromptAsync()
    {
        if (RunPromptChain is null || SubmittingRun)
        {
            return;
        }
        if (!_runPrompt.ValidateChainStepParameters(RunPromptSteps))
        {
            NotifyStateChanged();
            return;
        }

        // Form keys stay stepN:param; wire format is per-step bare-param JSON via StepPayloadOverrides.
        var overrides = _runPrompt.ToStepPayloadOverrides(RunPromptSteps).ToDictionary();
        string? payload;
        try
        {
            payload = AddRunInputFields(overrides.GetValueOrDefault(0));
            if (overrides.ContainsKey(0) && payload is not null) overrides[0] = payload;
            payload = ParameterPromptState.WithChainAttachment(payload, RunAttachment);
        }
        catch (ArgumentException ex)
        {
            _runPrompt.SetError(ex.Message);
            NotifyStateChanged();
            return;
        }
        SubmittingRun = true;
        NotifyStateChanged();
        try { await RunChainCoreAsync(RunPromptChain, payload, overrides); }
        finally { SubmittingRun = false; NotifyStateChanged(); }
    }

    public void CancelRunPrompt()
    {
        if (SubmittingRun) return;
        RunInputFields.Clear();
        RunPromptChain = null;
        RunPromptSteps.Clear();
        _runPrompt.Clear();
        RunAttachment = "";
        NotifyStateChanged();
    }

    private async Task RunChainCoreAsync(
        JobChainView chain,
        string? payload,
        IReadOnlyDictionary<int, string>? stepOverrides = null
    )
    {
        Message = null;
        var chainRunId = Guid.NewGuid();
        try
        {
            if (_submissions is null)
            {
                throw new InvalidOperationException("Durable workflow submissions are not configured.");
            }
            var receipt = await _submissions.EnqueueAsync(ProjectId, chain.Id, payload,
                                idempotencyKey: "portal:" + chainRunId.ToString("N"),
                                stepPayloadOverrides: stepOverrides);
            chainRunId = receipt.ChainRunId;
            _pendingSubmissionId = receipt.TrackingId;
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            NotifyStateChanged();
            return;
        }

        RunPromptChain = null;
        RunPromptSteps.Clear();
        _runPrompt.Clear();
        RunAttachment = "";
        PendingChainRunId = chainRunId;
        RunInputFields.Clear();
        PendingChainId = chain.Id;
        Message = $"Run of {chain.Name} queued durably — it will continue if the app restarts.";

        _navigation.NavigateTo(PageRoutes.DashboardRun(ProjectId, chainRunId, _pendingSubmissionId, openWorkspace: true));
    }

    // ── Cancel ────────────────────────────────────────────────────────────────────────────────
    public async Task CancelChainRunAsync(Guid chainRunId)
    {
        try
        {
            await _svc.CancelChainRunAsync(chainRunId);
            Message = "Workflow run cancellation requested.";
            if (EditChainId is { } chainId)
            {
                await RefreshRunsAsync(chainId);
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
        NotifyStateChanged();
    }

    public async Task CancelStepRunAsync(Guid runId)
    {
        try
        {
            await _svc.CancelJobRunAsync(runId);
            StepRunDetail = null;
            if (OpenRun is { } run)
            {
                await RefreshRunsAsync(run.ChainId);
            }
            Message = "Step run cancellation requested.";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
        NotifyStateChanged();
    }

    // ── Runs tab ──────────────────────────────────────────────────────────────────────────────
    public async Task SwitchToRunsTabAsync()
    {
        EditorTab = "runs";
        EditorView = "runs";
        StepRunDetail = null;
        if (EditChainId is { } chainId)
        {
            await RefreshRunsAsync(chainId);
        }
    }

    public async Task OpenChainRunAsync(ChainRunView run)
    {
        if (run.ProjectId != ProjectId) return;
        StopPolling();
        StepOutputError = null;
        ClearHumanConfirmation();
        _executionStepIndex = null;
		if (OpenRun?.Id != run.Id) ResetRunWorkspace();
        OpenRun = run;
        EditorTab = "runs";
        EditorView = "runs";
        StepRunDetail = null;
        SelectedStepRunId = null;
		if (RunTabHasLogs) await RefreshStepOutputAsync(run);
        if (!IsTerminal(run.Status))
        {
            StartPolling(run.ChainId);
        }
        NavigateToWorkflow(run.ChainId, run.Id, "runs");
        NotifyStateChanged();
    }

    public void CloseChainRun()
    {
        var chainId = EditChainId;
        ClearHumanConfirmation();
        StopPolling();
        StepOutputError = null;
        _executionStepIndex = null;
		ResetRunWorkspace();
        OpenRun = null;
        StepRunDetail = null;
        SelectedStepRunId = null;
        NavigateToWorkflow(chainId, view: "runs");
        NotifyStateChanged();
    }

    public async Task OpenStepRunAsync(ChainStepRunView step)
    {
        StepOutputError = null;
        StepRunDetail = null;
        SelectedStepRunId = step.RunId;
        try
        {
            if (step.RunId is { } rid)
            {
                var detail = await _svc.GetJobRunAsync(rid);
                if (SelectedStepRunId != rid)
                {
                    return;
                }
                StepRunDetail = detail;
            }
        }
        catch
        {
            if (SelectedStepRunId == step.RunId)
            {
                StepRunDetail = null;
                StepOutputError = "Could not load this job's logs. Select the job again to retry.";
            }
        }
        NotifyStateChanged();
    }

    public IReadOnlyList<ChainStepRunView> LogSteps => OpenRun is null ? [] : OpenRun.Steps
        .Where(step => step.RunId.HasValue)
        .Concat(OpenRun.Steps.SelectMany(step => (step.AgentActivity ?? [])
            .Reverse().DistinctBy(activity => activity.RunId)
            .Where(activity => activity.RunId.HasValue)
            .Select(activity => new ChainStepRunView(step.Index, step.StageIndex, step.BranchIndex,
                activity.JobId ?? Guid.Empty, $"{step.JobName} · {activity.Tool}", activity.RunId,
                activity.Kind == "job_started" ? "Running" : activity.Kind == "tool_failed" ? "Failed" : "Completed",
                activity.At, activity.Kind == "job_started" ? null : activity.At))))
        .DistinctBy(step => step.RunId).ToArray();

	public Task OpenAgentJobRunAsync(Guid runId)
	{
		if (ExecutionStep is not null) _executionLogsVisible = true;
		return SelectLogStepAsync(runId.ToString());
	}

    public Task SelectLogStepAsync(string? runId)
    {
        var step = Guid.TryParse(runId, out var id)
            ? (ExecutionStep is null ? LogSteps : ExecutionLogSteps).FirstOrDefault(step => step.RunId == id) : null;
        if (step is not null)
        {
            return OpenStepRunAsync(step);
        }
        CloseStepRun();
        return Task.CompletedTask;
    }

    public void CloseStepRun()
    {
        StepOutputError = null;
        StepRunDetail = null;
        SelectedStepRunId = null;
        NotifyStateChanged();
    }

    private async Task RefreshRunsAsync(Guid chainId, Guid? pendingChainRunId = null, CancellationToken ct = default)
    {
        var version = _pageVersion;
        var changed = false;
        bool Current() => !ct.IsCancellationRequested && version == _pageVersion && EditChainId == chainId;
        await _refreshLock.WaitAsync(ct);
        try
        {
            if (!Current())
            {
                return;
            }

            var rows = await _svc.PollChainRunsAsync(chainId, _runRevisions, ct);
            if (!Current())
            {
                return;
            }

            var cached = ChainRuns?.ToDictionary(run => run.Id) ?? new();
            var runs = new List<ChainRunView>(rows.Count);
            var revisions = new Dictionary<Guid, string>(rows.Count);
            foreach (var row in rows)
            {
                var run = row.Run ?? cached.GetValueOrDefault(row.Id);
                if (run is null || run.ProjectId != ProjectId || run.ChainId != chainId)
                {
                    continue;
                }
                runs.Add(run);
                if (row.Revision is { } revision)
                {
                    revisions[row.Id] = revision;
                }
            }
            changed = ChainRuns is null || !ChainRuns.SequenceEqual(runs);
            if (changed)
            {
                ChainRuns = runs;
            }
            _runRevisions = revisions;

            var targetId = pendingChainRunId ?? PendingChainRunId;
            if (targetId is { } pending)
            {
                var pendingRun = runs.FirstOrDefault(run => run.Id == pending);
                if (pendingRun is not null)
                {
                    changed |= await UpdateOpenRunAsync(pendingRun);
                    if (!Current())
                    {
                        return;
                    }
                    _pendingSubmissionId = null;
                    FollowNewest = true;
                    if (IsTerminal(pendingRun.Status))
                    {
                        PendingChainRunId = null;
                        PendingChainId = null;
                        changed = true;
                    }
                }
                if (pendingRun is null && _pendingSubmissionId is { } receiptId && _submissions is not null)
                {
                    var receipt = await _submissions.GetAsync(receiptId, ct);
                    if (!Current())
                    {
                        return;
                    }
                    if (receipt is null || receipt.Status is "Failed" or "Expired" or "Cancelled")
                    {
                        Message = receipt?.Error ?? "This queued workflow could not be started.";
                        PendingChainRunId = null;
                        PendingChainId = null;
                        _pendingSubmissionId = null;
                        changed = true;
                    }
                }
            }
            if (targetId is null && OpenRun is { } current && runs.FirstOrDefault(run => run.Id == current.Id) is { } latest)
            {
                changed |= await UpdateOpenRunAsync(latest);
            }
            if (!Current())
            {
                return;
            }

            // Check after updating the selected run so a replaced input request invalidates old confirmation.
            if (PendingHumanAnswer is not null && !HumanConfirmationCurrent)
            {
                ClearHumanConfirmation();
                changed = true;
            }
            if (PendingChainRunId is not null || OpenRun is { } open && !IsTerminal(open.Status))
            {
                StartPolling(chainId);
            }

            async Task<bool> UpdateOpenRunAsync(ChainRunView latest)
            {
                var previous = OpenRun;
                var runChanged = !ReferenceEquals(previous, latest);
                if (runChanged)
                {
                    if (previous?.Id != latest.Id) ResetRunWorkspace();
                    OpenRun = latest;
                }

                // Job logs can change independently of the parent workflow while a job is running.
                // Keep them live, but do not repeatedly reload terminal output during an idle poll.
                var liveJob = StepRunDetail is { Status: "Queued" or "Running" };
                var retry = StepOutputError is not null || SelectedStepRunId.HasValue && StepRunDetail is null;
                if (RunTabHasLogs && (runChanged || liveJob || retry))
                {
                    await RefreshStepOutputAsync(latest, ct);
                }
                if (Current() && targetId == latest.Id && previous?.Id != latest.Id)
                {
                    NavigateToWorkflow(latest.ChainId, latest.Id, "runs");
                }
                return runChanged || RunTabHasLogs && (liveJob || retry);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { }
        finally
        {
            _refreshLock.Release();
        }
        if (changed && Current())
        {
            NotifyStateChanged();
        }
    }

    private async Task RefreshStepOutputAsync(ChainRunView run, CancellationToken ct = default)
    {
        var logSteps = ExecutionStep is null ? LogSteps : ExecutionLogSteps;
        var runId = SelectedStepRunId;
        if (runId is null || logSteps.All(s => s.RunId != runId))
        {
            runId =
                logSteps.Where(s => s.RunId.HasValue && s.Status == "Running")
                    .OrderByDescending(s => s.StartedAt)
                    .Select(s => s.RunId)
                    .FirstOrDefault()
                ?? logSteps.Where(s =>
                        s.RunId.HasValue
                        && s.Status is "Succeeded" or "Partial" or "Failed" or "Cancelled" or "Completed"
                    )
                    .OrderByDescending(s => s.FinishedAt ?? s.StartedAt)
                    .Select(s => s.RunId)
                    .FirstOrDefault();
            SelectedStepRunId = runId;
        }

        if (runId is null)
        {
            StepRunDetail = null;
            return;
        }

        try
        {
            var detail = await _svc.GetJobRunAsync(runId.Value, ct);
            if (ct.IsCancellationRequested || SelectedStepRunId != runId || OpenRun?.Id != run.Id)
            {
                return;
            }
            StepRunDetail = detail;
            StepOutputError = null;
        }
        catch
        {
            // Keep the last good output visible through a transient refresh failure.
            if (!ct.IsCancellationRequested && SelectedStepRunId == runId && OpenRun?.Id == run.Id)
            {
                StepOutputError = "Log refresh failed. Showing the last available output; retrying while the run is active.";
            }
        }
    }

    private void StartPolling(Guid chainId)
    {
        if (Volatile.Read(ref _pollCts) is not null)
        {
            return;
        }
        var source = new CancellationTokenSource();
        var ct = source.Token;
        if (Interlocked.CompareExchange(ref _pollCts, source, null) is not null)
        {
            source.Dispose();
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    await RefreshRunsAsync(chainId, ct: ct);
                    if (PendingChainRunId is null && (OpenRun is null || IsTerminal(OpenRun.Status)))
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(Interlocked.CompareExchange(ref _pollCts, null, source), source))
                {
                    source.Dispose();
                }
            }
        });
    }

    private static bool IsTerminal(string status) =>
        status is "Succeeded" or "Failed" or "Partial" or "Cancelled";

    private void StopPolling()
    {
        var source = Interlocked.Exchange(ref _pollCts, null);
        source?.Cancel();
        source?.Dispose();
    }
}
