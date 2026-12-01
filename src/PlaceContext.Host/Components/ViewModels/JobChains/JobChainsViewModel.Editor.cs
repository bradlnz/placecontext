using System.Text.Json;
using Microsoft.AspNetCore.Components;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Workflows;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class JobChainsViewModel
{
    // ── Editor state ──────────────────────────────────────────────────────────────────────────
    public bool ShowEditor
    {
        get; private set;
    }
    public bool Saving
    {
        get; private set;
    }
    public Guid? EditChainId
    {
        get; private set;
    }
    public string? EditorError
    {
        get; private set;
    }
    public string EditorTab { get; set; } = "details";
    public string EditorView { get; set; } = "canvas";
    public string EdName { get; set; } = "";
    public string EdDescription { get; set; } = "";
    private IReadOnlyList<JobChainStageView> SaveableStageViews() => BuildCanvasStageViews()
        .Where(stage => stage.Jobs.Count > 0 || stage.Action is not null).ToArray();

    private DateTimeOffset? _openedWorkflowUpdatedAt;
    public List<List<Guid>> EdStages { get; } = new();
    public string EdAddJobId { get; set; } = "";

    /// <summary>Gates keyed by stage index (the stage after the gate). null = no gate.</summary>
    public Dictionary<int, ChainGate?> EdStageGates { get; } = new();
    public Dictionary<int, ChainAction?> EdStageActions { get; } = new();

    // ── Send Email action editor ─────────────────────────────────────────────────────────────
    public bool ShowEmailActionEditor
    {
        get; private set;
    }
    public int? EmailActionEditorStageIndex
    {
        get; private set;
    }
    public string EmailRecipient { get; set; } = "";
    public string EmailRecipientName { get; set; } = "";
    public string EmailSubject { get; set; } = "";
    public string EmailBody { get; set; } = "";
    public string EmailAttachmentPath { get; set; } = "";
    public string? EmailActionError
    {
        get; private set;
    }
    public bool LoadingEmailJsonPaths
    {
        get; private set;
    }
    public string? EmailJsonPathSource
    {
        get; private set;
    }
    public IReadOnlyList<EmailJsonPathSuggestion> EmailJsonPaths
    {
        get; private set;
    } =
        Array.Empty<EmailJsonPathSuggestion>();
    public bool ShowSmsActionEditor
    {
        get; private set;
    }
    public int? SmsActionEditorStageIndex
    {
        get; private set;
    }
    public string SmsRecipient { get; set; } = "";
    public string SmsBody { get; set; } = "";
    public string? SmsActionError
    {
        get; private set;
    }
    public bool ShowStageNodePicker
    {
        get; private set;
    }
    public int StageNodePickerIndex
    {
        get; private set;
    }
    private int? _actionInsertIndex;

    // ── Gate editor modal state ───────────────────────────────────────────────────────────────
    public bool ShowGateEditor
    {
        get; private set;
    }
    public int GateEditorStageIndex
    {
        get; private set;
    }
    public string GateEditorType { get; set; } = "wait"; // "wait", "condition" or "automatic"
    public string GateReviewQuestion { get; set; } = "";
    public string GateEditorTrueJobId { get; set; } = "";
    public string? GateEditorError { get; private set; }
    public double GateEditorDuration { get; set; } = 30;
    public string GateEditorExpression { get; set; } = "exists:data";
    public string GateEditorMatch { get; set; } = "all";
    public string GateEditorPath { get; set; } = "true";
    public List<ConditionRow> GateEditorConditions { get; } = [new()];
    public sealed class ConditionRow
    {
        public string Operator { get; set; } = "exists";
        public string Path { get; set; } = "data";
        public string Value { get; set; } = "";
        public string ValueType { get; set; } = "text";
        public string InputType => Operator is "gt" or "gte" or "lt" or "lte" ? "number"
            : Operator is "eq" or "neq" ? ValueType : "text";
        public void SetValueType(string type)
        {
            ValueType = type;
            if (type == "boolean" && Value is not ("true" or "false")) Value = "true";
            if (type == "null") Value = "null";
            if (type == "number" && !double.TryParse(Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) Value = "";
        }
        public bool NeedsValue => Operator is not ("exists" or "notexists" or "empty" or "notempty" or "true" or "false");
        public string Expression => Operator == "custom" ? Value
            : Operator is "true" or "false" ? Operator
            : NeedsValue ? $"{Operator}:{Path.Trim().TrimStart('$', '.')}:{Value.Trim()}"
            : $"{Operator}:{Path.Trim().TrimStart('$', '.')}";
        public static ConditionRow Parse(string expression)
        {
            var parts = expression.Split(':', 3);
            if (expression is "true" or "false") return new() { Operator = expression };
            if (parts.Length < 2 || parts[0] is not ("exists" or "notexists" or "empty" or "notempty" or "eq" or "neq" or "contains" or "starts" or "ends" or "in" or "gt" or "gte" or "lt" or "lte"))
                return new() { Operator = "custom", Value = expression };
            var value = parts.Length > 2 ? parts[2] : "";
            var type = value is "true" or "false" ? "boolean" : value == "null" ? "null"
                : double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? "number" : "text";
            return new() { Operator = parts[0], Path = parts[1], Value = value, ValueType = type };
        }
    }
    public void AddCondition() { GateEditorConditions.Add(new()); NotifyStateChanged(); }
    public void RemoveCondition(ConditionRow row) { if (GateEditorConditions.Count > 1) GateEditorConditions.Remove(row); NotifyStateChanged(); }
    public List<ChainStage> GateEditorElseStages { get; } = new();
    public string GateEditorElseJobId { get; set; } = "";

    public void AddElseJob()
    {
        if (!Guid.TryParse(GateEditorElseJobId, out var jobId) || jobId == Guid.Empty)
        {
            return;
        }
        GateEditorElseStages.Add(ChainStage.Of(jobId));
        GateEditorElseJobId = "";
        NotifyStateChanged();
    }

    public void RemoveElseStage(int index)
    {
        GateEditorElseStages.RemoveAt(index);
        NotifyStateChanged();
    }

    // ── Editor ────────────────────────────────────────────────────────────────────────────────
    public void NewChain() => NewChain(null, null);

	private IReadOnlyList<JobChainStageView>? _sdkControlledStages;
	private const string SyncSdkWorkflowMessage = "Edit and sync SDK-defined step routing and policies from the SDK.";

    public void NewChain(string? name, IReadOnlyList<ChainStage>? stages)
    {
        NavigateToWorkflow(null);
        _openedWorkflowUpdatedAt = null;
        EditChainId = null;
		_sdkControlledStages = null;
        EdName = name ?? "";
        EdDescription = "";
        EdStages.Clear();
        EdAddJobId = "";
        EdBranchJobIds.Clear();
        EdStageGates.Clear();
        EdStageActions.Clear();
        EdStagePolicies.Clear();
        foreach (var stage in stages ?? [])
        {
            var index = EdStages.Count;
            EdStages.Add(stage.JobIds.ToList());
            EdStageGates[index] = stage.Gate is ConditionGate condition && stage.ElseBranch is not null
                ? condition with { ElseBranch = stage.ElseBranch } : stage.Gate;
            EdStageActions[index] = stage.Action;
            EdStagePolicies[index] = stage.ExecutionPolicy;
        }
        PolicyStageIndex = null;
        EditorError = null;
        EditorTab = "details";
        EditorView = "canvas";
        ReloadMarkup();
        ShowEditor = true;
        NotifyStateChanged();
    }

    public async Task OpenChainEditorAsync(JobChainView chain, Guid? runId = null, string? view = null)
    {
        if (EditChainId != chain.Id) ShowWorkflowAssistant = false;
        _pageVersion++;
        StopPolling();
        ChainRuns = null;
        _runRevisions = new();
        EditChainId = chain.Id;
		_sdkControlledStages = chain.Stages.Any(stage => stage.Action is LoopChainActionView { ResponseTimeoutSeconds: not null } or LoopChainActionView { Mcp: not null })
			? chain.Stages : null;
        _openedWorkflowUpdatedAt = chain.UpdatedAt;
        EdName = chain.Name;
        EdDescription = chain.Description ?? "";
        EdStages.Clear();
        EdStageGates.Clear();
        EdStageActions.Clear();
        EdStagePolicies.Clear();
        PolicyStageIndex = null;
        foreach (var (stage, i) in chain.Stages.Select((stage, i) => (stage, i)))
        {
            var definition = PlaceContext.Application.Build.WorkflowStage.FromView(stage).ToStage();
            EdStages.Add(definition.JobIds.ToList());
            EdStageGates[i] = definition.Gate;
            EdStageActions[i] = definition.Action;
            EdStagePolicies[i] = definition.ExecutionPolicy;
        }
        EdAddJobId = "";
        EdBranchJobIds.Clear();
        EditorError = null;
        EditorTab = "details";
        EditorView = "canvas";
        OpenRun = null;
        StepRunDetail = null;
        ReloadMarkup();
        ShowEditor = true;
        EditorView = NormalizeEditorView(view ?? (runId.HasValue ? "runs" : "canvas"));
        if (IsCanvasView) SyncMarkupFromCanvas();
        if (EditorView == "runs")
        {
            EditorTab = "runs";
        }
        NavigateToWorkflow(chain.Id, runId, EditorView);
        NotifyStateChanged();
        await RefreshRunsAsync(chain.Id);
    }

    public void ShowWorkflowDetails()
    {
        if (OpenRun is not null)
        {
            StopPolling();
            OpenRun = null;
            StepRunDetail = null;
        }
        EditorTab = "details";
        EditorView = "details";
        NavigateToWorkflow(EditChainId, view: "details");
        NotifyStateChanged();
    }

    public async Task ShowWorkflowRunsAsync()
    {
        EditorView = "runs";
        NavigateToWorkflow(EditChainId, OpenRun?.Id, "runs");
        await SwitchToRunsTabAsync();
    }

    public void SetEditorView(string view)
    {
        EditorView = NormalizeEditorView(view);
        if (IsCanvasView) SyncMarkupFromCanvas();
        if (EditorView == "runs")
        {
            EditorTab = "runs";
        }
        if (EditorView != "runs" && OpenRun is not null)
        {
            StopPolling();
            OpenRun = null;
            StepRunDetail = null;
        }
        NavigateToWorkflow(EditChainId, EditorView == "runs" ? OpenRun?.Id : null, EditorView);
        NotifyStateChanged();
    }

    public void CloseEditor()
    {
        ShowWorkflowAssistant = false;
        _pageVersion++;
        ShowEditor = false;
        ShowGateEditor = false;
        ShowEmailActionEditor = false;
        ShowSmsActionEditor = false;
        ShowLoopEditor = false;
        ShowScoringEditor = false;
        ShowParallelWorkflowEditor = false;
        ShowSubWorkflowEditor = false;
        PolicyStageIndex = null;
        ShowQueryDataEditor = false;
        ShowQemuEditor = false;
        ShowContainerEditor = false;
        ShowStageNodePicker = false;
        EditorError = null;
        OpenRun = null;
        StepRunDetail = null;
        StopPolling();
        NavigateToWorkflow(null);
        NotifyStateChanged();
    }

    private void NavigateToWorkflow(Guid? workflowId, Guid? runId = null, string? view = null)
    {
        if (Embedded) return;
        var uri = WorkflowsRoute;
        if (workflowId is { } workflow)
        {
            uri += "/" + workflow;
            if (!string.IsNullOrWhiteSpace(view) && view != "canvas")
            {
                uri += "/" + view;
            }
            if (runId is { } run)
            {
                uri += "/" + run;
            }
        }
        if (_navigation.ToAbsoluteUri(uri).AbsoluteUri == _navigation.Uri)
        {
            return;
        }
        _navigation.NavigateTo(uri);
    }

    private static string NormalizeEditorView(string? view) => view?.ToLowerInvariant() switch
    {
        "details" => "details",
        "list" => "list",
        "runs" => "runs",
        "schedules" => "schedules",
        "markup" => "canvas",
        _ => "canvas"
    };

    public void AddStage()
    {
        if (!Guid.TryParse(EdAddJobId, out var jobId))
        {
            return;
        }
        EdStages.Add(new List<Guid> { jobId });
        EdAddJobId = "";
        NotifyStateChanged();
    }

    public void AddStage(Guid jobId)
    {
        if (jobId == Guid.Empty)
        {
            return;
        }
        EdStages.Add(new List<Guid> { jobId });
        NotifyStateChanged();
    }

    public Dictionary<int, string> EdBranchJobIds { get; } = new();

    public void SetBranchJobId(int stageIndex, ChangeEventArgs args) =>
        EdBranchJobIds[stageIndex] = args.Value as string ?? string.Empty;

    public void AddBranch(int stageIndex)
    {
        if (
            stageIndex >= 0
            && stageIndex < EdStages.Count
            && EdBranchJobIds.TryGetValue(stageIndex, out var selectedId)
            && Guid.TryParse(selectedId, out var jobId)
        )
        {
            EdStages[stageIndex].Add(jobId);
            EdBranchJobIds.Remove(stageIndex);
            NotifyStateChanged();
        }
    }

    public void RemoveBranch(int stageIndex, int branchIndex)
    {
        if (
            stageIndex >= 0
            && stageIndex < EdStages.Count
            && branchIndex >= 0
            && branchIndex < EdStages[stageIndex].Count
        )
        {
            EdStages[stageIndex].RemoveAt(branchIndex);
            if (EdStages[stageIndex].Count == 0)
            {
                RemoveStage(stageIndex);
                return;
            }
            NotifyStateChanged();
        }
    }

    public void MoveStage(int index, int delta)
    {
        var target = index + delta;
        if (target < 0 || target >= EdStages.Count)
        {
            return;
        }
        (EdStages[index], EdStages[target]) = (EdStages[target], EdStages[index]);
        var sourceGate = EdStageGates.GetValueOrDefault(index);
        var targetGate = EdStageGates.GetValueOrDefault(target);
        var sourceAction = EdStageActions.GetValueOrDefault(index);
        var targetAction = EdStageActions.GetValueOrDefault(target);
        SetGate(index, targetGate);
        SetGate(target, sourceGate);
        SetAction(index, targetAction);
        SetAction(target, sourceAction);
        (EdStagePolicies[index], EdStagePolicies[target]) = (EdStagePolicies.GetValueOrDefault(target), EdStagePolicies.GetValueOrDefault(index));
        NotifyStateChanged();
    }

    public void MoveStageTo(int sourceIndex, int targetIndex)
    {
        if (
            sourceIndex < 0
            || sourceIndex >= EdStages.Count
            || targetIndex < 0
            || targetIndex >= EdStages.Count
            || sourceIndex == targetIndex
        )
        {
            return;
        }
        var stage = EdStages[sourceIndex];
        var gate = EdStageGates.GetValueOrDefault(sourceIndex);
        var action = EdStageActions.GetValueOrDefault(sourceIndex);
        var policy = EdStagePolicies.GetValueOrDefault(sourceIndex);
        EdStages.RemoveAt(sourceIndex);
        ShiftGatesAfterRemoval(sourceIndex);
        ShiftActionsAfterRemoval(sourceIndex);
        if (targetIndex > sourceIndex)
        {
            targetIndex--;
        }
        EdStages.Insert(targetIndex, stage);
        ShiftGatesForInsert(targetIndex);
        ShiftActionsForInsert(targetIndex);
        SetGate(targetIndex, gate);
        SetAction(targetIndex, action);
        EdStagePolicies[targetIndex] = policy;
        NotifyStateChanged();
    }

    public void RemoveStage(int stageIndex)
    {
        if (stageIndex < 0 || stageIndex >= EdStages.Count)
        {
            return;
        }
        EdStages.RemoveAt(stageIndex);
        ShiftGatesAfterRemoval(stageIndex);
        ShiftActionsAfterRemoval(stageIndex);
        NotifyStateChanged();
    }

    public void AddPath(int stageIndex, Guid jobId)
    {
        if (stageIndex < 0 || stageIndex >= EdStages.Count || jobId == Guid.Empty)
        {
            return;
        }
        EdStages[stageIndex].Add(jobId);
        NotifyStateChanged();
    }

    public void MovePath(int sourceStage, int sourceBranch, int targetStage)
    {
        if (
            sourceStage < 0
            || sourceStage >= EdStages.Count
            || targetStage < 0
            || targetStage >= EdStages.Count
            || sourceBranch < 0
            || sourceBranch >= EdStages[sourceStage].Count
            || sourceStage == targetStage
        )
        {
            return;
        }
        var jobId = EdStages[sourceStage][sourceBranch];
        EdStages[sourceStage].RemoveAt(sourceBranch);
        EdStages[targetStage].Add(jobId);
        if (EdStages[sourceStage].Count == 0)
        {
            RemoveStage(sourceStage);
            return;
        }
        NotifyStateChanged();
    }

    private void ShiftGatesAfterRemoval(int removedIndex)
    {
        var shifted = EdStageGates
            .Where(kv => kv.Key != removedIndex)
            .ToDictionary(kv => kv.Key > removedIndex ? kv.Key - 1 : kv.Key, kv => kv.Value);
        EdStageGates.Clear();
        foreach (var (key, value) in shifted)
        {
            EdStageGates[key] = value;
        }
    }

    private void ShiftGatesForInsert(int insertedIndex)
    {
        var shifted = EdStageGates.OrderByDescending(kv => kv.Key).ToList();
        EdStageGates.Clear();
        foreach (var (key, value) in shifted)
        {
            EdStageGates[key >= insertedIndex ? key + 1 : key] = value;
        }
    }

    private void SetGate(int index, ChainGate? gate)
    {
        if (gate is null)
        {
            EdStageGates.Remove(index);
            return;
        }
        EdStageGates[index] = gate;
    }

    private void SetAction(int index, ChainAction? action)
    {
        if (action is null)
        {
            EdStageActions.Remove(index);
            return;
        }
        EdStageActions[index] = action;
    }

    private void ShiftActionsAfterRemoval(int removedIndex)
    {
        ShiftPolicies(removedIndex, inserting: false);
        var shifted = EdStageActions
            .Where(kv => kv.Key != removedIndex)
            .ToDictionary(kv => kv.Key > removedIndex ? kv.Key - 1 : kv.Key, kv => kv.Value);
        EdStageActions.Clear();
        foreach (var (key, value) in shifted)
        {
            EdStageActions[key] = value;
        }
    }

    private void ShiftActionsForInsert(int insertedIndex)
    {
        ShiftPolicies(insertedIndex, inserting: true);
        var shifted = EdStageActions.OrderByDescending(kv => kv.Key).ToList();
        EdStageActions.Clear();
        foreach (var (key, value) in shifted)
        {
            EdStageActions[key >= insertedIndex ? key + 1 : key] = value;
        }
    }

    public async Task OpenNewEmailAction()
    {
        if (!CanSendEmailAction)
        {
            return;
        }
        _actionInsertIndex = null;
        await OpenEmailActionFormAsync(EdStages.Count);
    }

    public async Task OpenEmailActionAt(int stageIndex)
    {
        if (!CanSendEmailAction)
        {
            return;
        }
        _actionInsertIndex = stageIndex;
        await OpenEmailActionFormAsync(stageIndex);
    }

    private async Task OpenEmailActionFormAsync(int stageIndex)
    {
        EmailActionEditorStageIndex = null;
        EmailRecipient = "";
        EmailRecipientName = "";
        EmailSubject = "";
        EmailBody = "";
        EmailAttachmentPath = "";
        EmailActionError = null;
        ShowEmailActionEditor = true;
        NotifyStateChanged();
        await LoadEmailJsonPathsAsync(stageIndex);
    }

    public async Task OpenEmailActionEditor(int stageIndex)
    {
        if (
            !CanSendEmailAction
            || EdStageActions.GetValueOrDefault(stageIndex) is not SendEmailChainAction email
        )
        {
            return;
        }
        _actionInsertIndex = null;
        EmailActionEditorStageIndex = stageIndex;
        EmailRecipient = email.Recipient;
        EmailRecipientName = email.RecipientName;
        EmailSubject = email.Subject;
        EmailBody = email.Body;
        EmailAttachmentPath = email.AttachmentPath;
        EmailActionError = null;
        ShowEmailActionEditor = true;
        NotifyStateChanged();
        await LoadEmailJsonPathsAsync(stageIndex, autoFill: false);
    }

    public void SaveEmailAction()
    {
        EmailActionError = null;
        try
        {
            var action = new SendEmailChainAction(
                EmailRecipient,
                EmailRecipientName,
                EmailSubject,
                EmailBody,
                EmailAttachmentPath
            );
            var stageIndex = EmailActionEditorStageIndex;
            if (stageIndex is null)
            {
                stageIndex = _actionInsertIndex ?? EdStages.Count;
                ShiftGatesForInsert(stageIndex.Value);
                ShiftActionsForInsert(stageIndex.Value);
                EdStages.Insert(stageIndex.Value, new List<Guid>());
            }
            EdStageActions[stageIndex.Value] = action;
            ShowEmailActionEditor = false;
            NotifyStateChanged();
        }
        catch (Exception ex)
        {
            EmailActionError = ex.Message;
            NotifyStateChanged();
        }
    }

    public void CancelEmailActionEditor()
    {
        ShowEmailActionEditor = false;
        EmailActionError = null;
        NotifyStateChanged();
    }

    public void InsertEmailJsonPath(string path, string target)
    {
        var template = $"{{{{{path}}}}}";
        switch (target)
        {
            case "recipient":
                EmailRecipient = template;
                break;
            case "name":
                EmailRecipientName = template;
                break;
            case "subject":
                EmailSubject = AppendTemplate(EmailSubject, template);
                break;
            case "attachment":
                EmailAttachmentPath = template;
                break;
            default:
                EmailBody = AppendTemplate(EmailBody, template);
                break;
        }
        NotifyStateChanged();
    }

    private async Task LoadEmailJsonPathsAsync(int actionStageIndex, bool autoFill = true)
    {
        LoadingEmailJsonPaths = true;
        EmailJsonPaths = Array.Empty<EmailJsonPathSuggestion>();
        EmailJsonPathSource = null;
        NotifyStateChanged();
        try
        {
            var previousStageIndex = actionStageIndex - 1;
            // Message actions preserve the payload, so walk back to the nearest job stage.
            while (previousStageIndex >= 0 && EdStages[previousStageIndex].Count == 0)
            {
                previousStageIndex--;
            }
            if (previousStageIndex < 0)
            {
                return;
            }
            var jobIds = EdStages[previousStageIndex];
            var suggestions = new List<EmailJsonPathSuggestion>();
            var sourceNames = new List<string>();
            foreach (var (jobId, branchIndex) in jobIds.Select((id, index) => (id, index)))
            {
                var runs = await _svc.ListJobRunsAsync(jobId);
                var latest = runs.FirstOrDefault(run => run.Status is "Succeeded" or "Partial");
                if (latest is null)
                {
                    continue;
                }
                var detail = await _svc.GetJobRunAsync(latest.Id);
                var sample = LatestJsonOutput(detail);
                if (sample is null)
                {
                    continue;
                }
                using var document = JsonDocument.Parse(sample);
                var prefix = jobIds.Count > 1 ? branchIndex.ToString() : "";
                FlattenJsonPaths(document.RootElement, prefix, suggestions, depth: 0);
                sourceNames.Add(JobName(jobId));
            }

            EmailJsonPaths = suggestions
                .DistinctBy(item => item.Path, StringComparer.Ordinal)
                .Take(80)
                .ToList();
            if (sourceNames.Count > 0)
            {
                EmailJsonPathSource =
                                $"Latest successful output from {string.Join(", ", sourceNames.Distinct())}";
            }
            if (autoFill)
            {
                AutoFillDetectedEmailPaths();
            }
        }
        catch (JsonException)
        {
            EmailJsonPathSource = "The latest previous-step output is not JSON.";
        }
        catch (Exception ex)
        {
            EmailJsonPathSource =
                $"Could not inspect the latest previous-step output: {ex.Message}";
        }
        finally
        {
            LoadingEmailJsonPaths = false;
            NotifyStateChanged();
        }
    }

    private void AutoFillDetectedEmailPaths()
    {
        var email = EmailJsonPaths.FirstOrDefault(item =>
            LastPathPart(item.Path).Contains("email", StringComparison.OrdinalIgnoreCase)
        );
        var name = EmailJsonPaths.FirstOrDefault(item =>
            LastPathPart(item.Path) is "name" or "recipientName" or "clientName"
        );
        var attachment = EmailJsonPaths.FirstOrDefault(item => item.IsAttachmentCandidate);
        if (email is not null && string.IsNullOrWhiteSpace(EmailRecipient))
        {
            EmailRecipient = $"{{{{{email.Path}}}}}";
        }
        if (name is not null && string.IsNullOrWhiteSpace(EmailRecipientName))
        {
            EmailRecipientName = $"{{{{{name.Path}}}}}";
        }
        if (attachment is not null && string.IsNullOrWhiteSpace(EmailAttachmentPath))
        {
            EmailAttachmentPath = $"{{{{{attachment.Path}}}}}";
        }
    }

    private static void FlattenJsonPaths(
        JsonElement element,
        string path,
        ICollection<EmailJsonPathSuggestion> result,
        int depth
    )
    {
        if (depth > 8 || result.Count >= 80)
        {
            return;
        }
        if (IsAttachmentValue(element) && path.Length > 0)
        {
            result.Add(new EmailJsonPathSuggestion(path, "attachment", true));
        }
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                FlattenJsonPaths(property.Value, JoinPath(path, property.Name), result, depth + 1);
            }
            return;
        }
        if (element.ValueKind == JsonValueKind.Array)
        {
            // A representative first element describes the paths available from homogeneous output.
            if (element.GetArrayLength() > 0)
            {
                FlattenJsonPaths(element[0], JoinPath(path, "0"), result, depth + 1);
            }
            return;
        }
        if (path.Length == 0)
        {
            return;
        }
        result.Add(new EmailJsonPathSuggestion(path, Preview(element), false));
    }

    private static bool IsAttachmentValue(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.GetArrayLength() > 0 && IsAttachmentObject(element[0]);
        }
        return IsAttachmentObject(element);
    }

    private static bool IsAttachmentObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        var names = element
                    .EnumerateObject()
                    .Select(property => property.Name.ToLowerInvariant())
                    .ToHashSet(StringComparer.Ordinal);
        return (names.Contains("name") || names.Contains("filename"))
            && (
                names.Contains("content")
                || names.Contains("data")
                || names.Contains("contentbase64")
                || names.Contains("base64")
            );
    }

    private static string? LatestJsonOutput(JobRunDetailView? detail)
    {
        if (detail?.ReduceResult?.Artifact is { Length: > 0 } reduce)
        {
            return reduce;
        }
        return detail
                    ?.ShardResults.OrderBy(shard => shard.Index)
                    .Select(shard =>
                        shard.Artifact
                        ?? shard.Artifacts.FirstOrDefault(artifact => !artifact.IsBinary)?.Content
                    )
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static string JoinPath(string prefix, string part) =>
        prefix.Length == 0 ? part : $"{prefix}.{part}";

    private static string LastPathPart(string path) =>
        path.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? path;

    private static string Preview(JsonElement value)
    {
        var text =
            value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
        return text.Length <= 42 ? text : text[..39] + "…";
    }

    private static string AppendTemplate(string current, string template) =>
        string.IsNullOrWhiteSpace(current) ? template : $"{current} {template}";

    public sealed record EmailJsonPathSuggestion(
        string Path,
        string Preview,
        bool IsAttachmentCandidate
    );

    public void OpenNewSmsAction()
    {
        if (!CanSendSmsAction)
        {
            return;
        }
        _actionInsertIndex = null;
        OpenSmsActionForm();
    }

    public void OpenSmsActionAt(int stageIndex)
    {
        if (!CanSendSmsAction)
        {
            return;
        }
        _actionInsertIndex = stageIndex;
        OpenSmsActionForm();
    }

    private void OpenSmsActionForm()
    {
        SmsActionEditorStageIndex = null;
        SmsRecipient = "";
        SmsBody = "";
        SmsActionError = null;
        ShowSmsActionEditor = true;
        NotifyStateChanged();
    }

    public void OpenSmsActionEditor(int stageIndex)
    {
        if (
            !CanSendSmsAction
            || EdStageActions.GetValueOrDefault(stageIndex) is not SendSmsChainAction sms
        )
        {
            return;
        }
        _actionInsertIndex = null;
        SmsActionEditorStageIndex = stageIndex;
        SmsRecipient = sms.Recipient;
        SmsBody = sms.Body;
        SmsActionError = null;
        ShowSmsActionEditor = true;
        NotifyStateChanged();
    }

    public void SaveSmsAction()
    {
        SmsActionError = null;
        try
        {
            var action = new SendSmsChainAction(SmsRecipient, SmsBody);
            var stageIndex = SmsActionEditorStageIndex;
            if (stageIndex is null)
            {
                stageIndex = _actionInsertIndex ?? EdStages.Count;
                ShiftGatesForInsert(stageIndex.Value);
                ShiftActionsForInsert(stageIndex.Value);
                EdStages.Insert(stageIndex.Value, new List<Guid>());
            }
            EdStageActions[stageIndex.Value] = action;
            ShowSmsActionEditor = false;
            NotifyStateChanged();
        }
        catch (Exception ex)
        {
            SmsActionError = ex.Message;
            NotifyStateChanged();
        }
    }

    public void CancelSmsActionEditor()
    {
        ShowSmsActionEditor = false;
        SmsActionError = null;
        NotifyStateChanged();
    }

    public async Task OpenStageNodePicker(int stageIndex)
    {
        await RefreshJevAvailabilityAsync();
        StageNodePickerIndex = stageIndex;
        ShowStageNodePicker = true;
        NotifyStateChanged();
    }

    public void CloseStageNodePicker()
    {
        ShowStageNodePicker = false;
        NotifyStateChanged();
    }

    public void ChooseStageJob(Guid jobId)
    {
        if (jobId == Guid.Empty)
        {
            return;
        }
        var stageIndex = Math.Clamp(StageNodePickerIndex, 0, EdStages.Count);
        ShiftGatesForInsert(stageIndex);
        ShiftActionsForInsert(stageIndex);
        EdStages.Insert(stageIndex, new List<Guid> { jobId });
        ShowStageNodePicker = false;
        NotifyStateChanged();
    }

    public async Task ChooseStageNode(string type)
    {
        if (type is "automatic" or ScoringGateChainAction.ActionType or VirtualMachineChainAction.ActionType)
        {
            await RefreshJevAvailabilityAsync();
            if (!JevAvailable) { Message = JevSetupMessage; NotifyStateChanged(); return; }
        }
        ShowStageNodePicker = false;
        switch (type)
        {
            case ContainerBuildChainAction.ActionType:
                OpenContainerAction(StageNodePickerIndex, true);
                break;
            case ContainerRunChainAction.ActionType:
                OpenContainerAction(StageNodePickerIndex, false);
                break;
            case VirtualMachineChainAction.ActionType:
                OpenQemuActionAt(StageNodePickerIndex);
                break;
            case LoopChainAction.HumanType:
            case LoopChainAction.TaskType:
            case LoopChainAction.AgentType:
                await OpenLoopActionAt(type, StageNodePickerIndex);
                break;
            case ParallelWorkflowsChainAction.ActionType:
                OpenParallelWorkflowAction(StageNodePickerIndex);
                break;
            case SubWorkflowChainAction.ActionType:
                OpenSubWorkflowAction(StageNodePickerIndex);
                break;
            case QueryDataChainAction.ActionType:
                OpenQueryDataAction(StageNodePickerIndex);
                break;
            case ScoringGateChainAction.ActionType:
                OpenScoringAction(StageNodePickerIndex);
                break;
            case RepeatFlowChainAction.ActionType:
                OpenRepeatAction();
                break;
            case "email":
                await OpenEmailActionAt(StageNodePickerIndex);
                break;
            case "sms":
                OpenSmsActionAt(StageNodePickerIndex);
                break;
            case "automatic":
            case "condition":
                OpenGateEditor(StageNodePickerIndex);
                GateEditorType = type;
                break;
            default:
                OpenGateEditor(StageNodePickerIndex);
                GateEditorType = "wait";
                break;
        }
        NotifyStateChanged();
    }

    // ── Gate editing ──────────────────────────────────────────────────────────────────────────

    /// <summary>Open the gate editor for the stage after the gate at the given source index.</summary>
    public void OpenGateEditor(int stageIndex, bool falsePath = false)
    {
        GateEditorStageIndex = stageIndex;
        GateEditorPath = falsePath ? "false" : "true";
        GateEditorError = null;
        GateReviewQuestion = "";
        GateEditorTrueJobId = "";
        var existing = EdStageGates.GetValueOrDefault(stageIndex);
        GateEditorElseStages.Clear();
        GateEditorElseStages.AddRange((existing as ConditionGate)?.ElseBranch ?? []);
        GateEditorElseJobId = "";
        switch (existing)
        {
            case WaitGate w:
                GateEditorType = "wait";
                GateEditorDuration = w.Duration.TotalSeconds;
                GateEditorExpression = "exists:data";
                ParseCondition("exists:data");
                break;
            case ConditionGate c:
                GateEditorType = c.ReviewQuestion is null ? "condition" : "automatic";
                GateReviewQuestion = c.ReviewQuestion ?? "";
                GateEditorExpression = c.Expression;
                ParseCondition(c.Expression);
                GateEditorDuration = 30;
                break;
            default:
                GateEditorType = "wait";
                GateEditorDuration = 30;
                GateEditorExpression = "exists:data";
                ParseCondition("exists:data");
                break;
        }
        ShowGateEditor = true;
        NotifyStateChanged();
    }

    public void SaveGate()
    {
        GateEditorError = null;
        if (IsAutomaticGateEditor && (string.IsNullOrWhiteSpace(GateReviewQuestion) || GateReviewQuestion.Length > 4000))
        {
            GateEditorError = "Enter a Determine question of up to 4,000 characters.";
            NotifyStateChanged();
            return;
        }
        if (GateEditorStageIndex == EdStages.Count)
        {
            if (!Guid.TryParse(GateEditorTrueJobId, out var jobId) || jobId == Guid.Empty)
            {
                GateEditorError = "Choose the job this gate should run.";
                NotifyStateChanged();
                return;
            }
            EdStages.Add([jobId]);
        }
        if (GateEditorType == "condition")
        {
            GateEditorExpression = BuildConditionExpression();
        }
        EdStageGates[GateEditorStageIndex] = GateEditorType switch
        {
            "wait" => new WaitGate(TimeSpan.FromSeconds(GateEditorDuration)),
            "automatic" => new ConditionGate(ConditionGate.AutomaticExpression, GateEditorElseStages.Count > 0 ? GateEditorElseStages.ToList() : null, GateReviewQuestion),
            "condition" => new ConditionGate(GateEditorExpression, GateEditorElseStages.Count > 0 ? GateEditorElseStages.ToList() : null),
            _ => null,
        };
        ShowGateEditor = false;
        NotifyStateChanged();
    }

    public string ConditionPreview() => BuildConditionExpression();

    private string BuildConditionExpression() => GateEditorConditions.Count == 1
        ? GateEditorConditions[0].Expression
        : $"{GateEditorMatch}:{System.Text.Json.JsonSerializer.Serialize(GateEditorConditions.Select(row => row.Expression))}";

    private void ParseCondition(string expression)
    {
        GateEditorConditions.Clear();
        GateEditorMatch = "all";
        if (expression.StartsWith("all:") || expression.StartsWith("any:"))
        {
            try
            {
                var values = System.Text.Json.JsonSerializer.Deserialize<string[]>(expression[4..]);
                if (values is { Length: > 0 } && values.All(value => value is not null))
                {
                    GateEditorMatch = expression[..3];
                    GateEditorConditions.AddRange(values.Select(ConditionRow.Parse));
                    return;
                }
            }
            catch (System.Text.Json.JsonException) { }
        }
        GateEditorConditions.Add(ConditionRow.Parse(expression));
    }

    public void RemoveGate(int stageIndex)
    {
        EdStageGates.Remove(stageIndex);
        NotifyStateChanged();
    }

    public void CancelGateEditor()
    {
        ShowGateEditor = false;
        NotifyStateChanged();
    }

    /// <summary>Build the gates dictionary for the canvas (non-null entries only, keyed by stage index).</summary>
    public Dictionary<int, ChainGateView> BuildCanvasGates()
    {
        var result = new Dictionary<int, ChainGateView>();
        foreach (var (index, gate) in EdStageGates)
        {
            if (gate is not null)
            {
                var v = ToViewGate(gate);
                if (v is not null)
                {
                    result[index] = v;
                }
            }
        }
        return result;
    }

    /// <summary>Build a view model for the canvas from current editor state.</summary>
    public List<JobChainStageView> BuildCanvasStageViews() => EdStages
        .Select((jobs, index) => BuildStageView(jobs,
            EdStageGates.GetValueOrDefault(index), EdStageActions.GetValueOrDefault(index), executionPolicy: EdStagePolicies.GetValueOrDefault(index)))
        .ToList();

    public JobChainStageView BuildStageView(ChainStage stage) =>
        BuildStageView(stage.JobIds, stage.Gate, stage.Action, stage.ElseBranch, stage.ExecutionPolicy);

    private JobChainStageView BuildStageView(IReadOnlyList<Guid> jobs, ChainGate? gate,
        ChainAction? action, IReadOnlyList<ChainStage>? elseBranch = null, StepExecutionPolicy? executionPolicy = null) => new(
        jobs.Select(id => new JobChainStepView(id, JobName(id))).ToList(),
        ToViewGate(gate),
        (elseBranch ?? (gate as ConditionGate)?.ElseBranch)?.Select(BuildStageView).ToList(),
        action switch
        {
            ParallelWorkflowsChainAction parallel => new ParallelWorkflowsChainActionView(parallel.Branches, parallel.OutputField),
        SubWorkflowChainAction child => new SubWorkflowChainActionView(child.WorkflowId, child.WorkflowName),
        ContainerBuildChainAction build => new ContainerBuildChainActionView(build.Dockerfile, build.ContextField, build.OutputField, build.TimeoutSeconds, build.AllowNetwork),
            ContainerRunChainAction container => new ContainerRunChainActionView(container.Image, container.ImageField, container.OutputField, container.Command, container.Port, container.MemoryMb, container.Cpus, container.TimeoutSeconds, container.AllowNetwork),
            VirtualMachineChainAction vm => new VirtualMachineChainActionView(vm.ImageProfile, vm.Command, vm.OutputField, vm.MemoryMb, vm.Cpus, vm.TimeoutSeconds, vm.AllowNetwork, vm.PauseForLogin, vm.LoginProfileId),
            QueryDataChainAction query => new QueryDataChainActionView(query.Sql, query.OutputField),
        ScoringGateChainAction score => new ScoringGateChainActionView(score.InputField, score.OutputField, score.Criteria, score.PassScore, score.MinimumConfidence, score.StopOnFailure),
        RepeatFlowChainAction repeat => new RepeatFlowChainActionView(repeat.UntilCondition, repeat.MaxAttempts),
            LoopChainAction loop => new LoopChainActionView(loop.Type, loop.Instructions, loop.ResponseField, loop.ResponseType, loop.AgentProvider, loop.ConnectionId, loop.Model, loop.AgentId, loop.ResponseTimeoutSeconds, loop.OnTimeoutStep, loop.Mcp),
            SendEmailChainAction email => new SendEmailChainActionView(email.Recipient, email.RecipientName, email.Subject, email.Body, email.AttachmentPath),
            SendSmsChainAction sms => new SendSmsChainActionView(sms.Recipient, sms.Body),
            null => null,
            _ => throw new InvalidOperationException($"Unsupported chain action '{action.Type}'."),
        }, executionPolicy);

    // ── Save ──────────────────────────────────────────────────────────────────────────────────

    public async Task SaveChainAsync(bool closeEditor = true)
    {
        EditorError = null;
		if (_sdkControlledStages is not null)
		{
			EditorError = SyncSdkWorkflowMessage;
			NotifyStateChanged();
			return;
		}
        if (MarkupError is not null)
        {
            EditorError = "Fix the YAML errors before saving the workflow.";
            NotifyStateChanged();
            return;
        }
        if (string.IsNullOrWhiteSpace(EdName))
        {
            EditorError = "Name is required.";
            NotifyStateChanged();
            return;
        }

        var populatedStages = EdStages
            .Select((stage, index) => (Stage: stage, OriginalIndex: index))
            .Where(item =>
                item.Stage.Count > 0
                || EdStageActions.GetValueOrDefault(item.OriginalIndex) is not null
            )
            .ToList();
        var stages = populatedStages
            .Select(item => (IReadOnlyList<Guid>)item.Stage.ToList())
            .ToList();
        if (stages.Count == 0)
        {
            EditorError = "Add at least one step.";
            NotifyStateChanged();
            return;
        }
        var flatJobIds = populatedStages.SelectMany(item => item.Stage).ToList();
        var stageActions = populatedStages
            .Select(item => EdStageActions.GetValueOrDefault(item.OriginalIndex))
            .ToList();

        // Build the parallel gates list — one per stage, null when no gate is set.
        IReadOnlyList<ChainGate?>? stageGates = null;
        if (EdStageGates.Count > 0)
        {
            stageGates = populatedStages
                        .Select(item => EdStageGates.GetValueOrDefault(item.OriginalIndex))
                        .ToList();
        }
        // Authoring preflight validates definition metadata before a revision is saved.
        // Credential health and actual data contents must be tested by executing jobs.
        // If the metadata catalogue is loaded, fail closed on unresolved source jobs.
        // Test-only/minimal callers without a catalogue still rely on server-side
        // CreateJobChainHandler.ValidateStepsAsync for authoritative job ownership.
        var readiness = Jobs is null ? null
            : WorkflowReadiness.Evaluate(ProjectId, SaveableStageViews(), Jobs);
        if (readiness is { Ready: false })
        {
            EditorError = string.Join(" ", readiness.Findings.Where(finding => finding.Severity == "error")
                .Select(finding => $"{finding.Title}: {finding.Detail}"));
            NotifyStateChanged();
            return;
        }

        Saving = true;
        try
        {
            async Task SaveChainAsync()
            {
                if (EditChainId.HasValue)
                {
                    await _svc.UpdateJobChainAsync(
                                    EditChainId.Value,
                                    EdName.Trim(),
                                    string.IsNullOrWhiteSpace(EdDescription) ? null : EdDescription.Trim(),
                                    flatJobIds,
                                    stages,
                                    stageGates,
                                    stageActions,
                                    stagePolicies: populatedStages.Select(item => EdStagePolicies.GetValueOrDefault(item.OriginalIndex)).ToList(),
                                    expectedUpdatedAt: _openedWorkflowUpdatedAt
                                );
                    return;
                }
                var created = await _svc.CreateJobChainAsync(
                                        ProjectId,
                                        EdName.Trim(),
                                        string.IsNullOrWhiteSpace(EdDescription) ? null : EdDescription.Trim(),
                                        flatJobIds,
                                        stages,
                                        stageGates,
                                        stageActions,
                                        stagePolicies: populatedStages.Select(item => EdStagePolicies.GetValueOrDefault(item.OriginalIndex)).ToList()
                                    );
                EditChainId = created.Id;
                _openedWorkflowUpdatedAt = created.UpdatedAt;
            }
            var updating = EditChainId.HasValue;
            await SaveChainAsync();
            Chains = await _svc.ListJobChainsAsync(ProjectId);
            _openedWorkflowUpdatedAt = Chains.FirstOrDefault(chain => chain.Id == EditChainId)?.UpdatedAt;
            if (closeEditor) ShowEditor = false;
            Message = updating
                ? $"Workflow '{EdName.Trim()}' updated."
                : $"Workflow '{EdName.Trim()}' created.";
        }
        catch (Exception ex)
        {
            EditorError = ex.Message;
        }
        finally
        {
            Saving = false;
            NotifyStateChanged();
        }
    }

    public async Task DeleteChainAsync(Guid chainId)
    {
        try
        {
            await _svc.DeleteJobChainAsync(chainId);
            Chains = await _svc.ListJobChainsAsync(ProjectId);
            ConfirmDeleteId = null;
            if (EditChainId == chainId)
            {
                CloseEditor();
            }
            Message = "Workflow deleted.";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
        NotifyStateChanged();
    }

    // ── Gate view ↔ domain conversion ────────────────────────────────────────────────────────
    internal static ChainGateView? ToViewGate(ChainGate? gate) =>
        gate switch
        {
            null => null,
            NoGate => null,
            WaitGate w => new WaitGateView(w.Duration.TotalSeconds),
            ConditionGate c => new ConditionGateView(c.Expression, ReviewQuestion: c.ReviewQuestion),
            _ => null,
        };

}
