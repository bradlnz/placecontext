using System.Text;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Host.Components.Models;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class JobChainsViewModel
{
	private const int ArtifactJobLimit = 24;
	private const int ArtifactFileLimit = 50;
	private WorkflowRunTab _runTab;
	private Guid? _runTabId;
	private bool _executionLogsVisible;
	private int _artifactVersion;
	private int _artifactPreviewVersion;

	public WorkflowRunTab RunTab => OpenRun?.Id == _runTabId && HasRunTab(_runTab) ? _runTab : WorkflowRunTab.Overview;
	public bool RunTabHasLogs => ExecutionStep is null ? RunTab == WorkflowRunTab.Logs : _executionLogsVisible;
	public IReadOnlyList<RunArtifactLinkView> RunArtifacts { get; private set; } = [];
	public bool RunArtifactsLoading { get; private set; }
	public bool RunArtifactsLimited { get; private set; }
	public string? RunArtifactsError { get; private set; }
	public ArtifactFileView? SelectedRunArtifact { get; private set; }
	public bool RunArtifactPreviewLoading { get; private set; }
	public string? RunArtifactPreviewError { get; private set; }
	public string? RunArtifactJson { get; private set; }
	public string? RunArtifactJsonError { get; private set; }
	public bool RunArtifactJsonTruncated { get; private set; }

	public IReadOnlyList<ChainRunView> RecentWorkflowRuns => OpenRun is { } run
		? (ChainRuns ?? []).Where(item => item.ProjectId == run.ProjectId && item.ChainId == run.ChainId)
			.OrderByDescending(item => item.StartedAt).ToArray()
		: [];

	public bool HasRunTab(WorkflowRunTab tab) => OpenRun is { } run && run.ProjectId == ProjectId && (tab switch
	{
		WorkflowRunTab.Overview or WorkflowRunTab.Artifacts or WorkflowRunTab.Definition => true,
		WorkflowRunTab.Timeline => run.Steps.Count > 0,
		WorkflowRunTab.Logs => run.Steps.Any(step => step.RunId.HasValue
			|| step.AgentActivity?.Any(activity => activity.RunId.HasValue) == true),
		WorkflowRunTab.Outputs => !string.IsNullOrEmpty(run.FinalOutput) || run.Steps.Any(step => !string.IsNullOrEmpty(step.Output)),
		WorkflowRunTab.History => RecentWorkflowRuns.Any(item => item.Id != run.Id),
		_ => false
	});

	public IReadOnlyList<RunArtifactLinkView>? RunInspectorArtifacts =>
		RunTab == WorkflowRunTab.Artifacts && !RunArtifactsLoading && RunArtifactsError is null ? RunArtifacts : null;

	public long? RunInspectorContentSize => OpenRun is { } run ? RunTab switch
	{
		WorkflowRunTab.Timeline => run.Steps.Count,
		WorkflowRunTab.Logs => StepRunDetail is { } detail
			? detail.ShardResults.Sum(shard => (long)(shard.Log?.Length ?? 0)) + (detail.ReduceResult?.Log?.Length ?? 0)
			: 0,
		WorkflowRunTab.Outputs => run.Steps.Sum(step => (long)(step.Output?.Length ?? 0)) + (run.FinalOutput?.Length ?? 0),
		WorkflowRunTab.History => RecentWorkflowRuns.Count,
		_ => null
	} : null;

	public async Task SelectRunTabAsync(WorkflowRunTab tab)
	{
		if (OpenRun is not { } run || !HasRunTab(tab) || tab == RunTab) return;
		if (RunTab == WorkflowRunTab.Artifacts) ResetRunArtifacts();
		_runTabId = run.Id;
		_runTab = tab;
		if (tab != WorkflowRunTab.Logs) ClearStepRunOutput();
		NotifyStateChanged();

		if (tab == WorkflowRunTab.Logs) await RefreshStepOutputAsync(run);
		if (tab == WorkflowRunTab.Artifacts) await LoadRunArtifactsAsync();
		NotifyStateChanged();
	}

	public async Task ShowExecutionLogsAsync()
	{
		if (ExecutionStep is null || OpenRun is not { } run) return;
		_executionLogsVisible = true;
		await RefreshStepOutputAsync(run);
		NotifyStateChanged();
	}

	public void HideExecutionLogs()
	{
		_executionLogsVisible = false;
		ClearStepRunOutput();
		NotifyStateChanged();
	}

	private void ClearStepRunOutput()
	{
		StepRunDetail = null;
		SelectedStepRunId = null;
		StepOutputError = null;
	}

	private void ResetRunWorkspace()
	{
		_openedHumanInputId = null;
		_runTabId = null;
		_runTab = WorkflowRunTab.Overview;
		_executionLogsVisible = false;
		ResetRunArtifacts();
	}

	private bool IsArtifactWorkspace(Guid runId, int version)
		=> version == _artifactVersion && OpenRun is { } run && run.Id == runId
			&& run.ProjectId == ProjectId && RunTab == WorkflowRunTab.Artifacts;

	private async Task<bool> CanViewRunArtifactsAsync() =>
		await _permissions.HasAsync(Permission.ProjectsView)
		&& await _permissions.HasAsync(Permission.ChainsManage)
		&& await _permissions.HasAsync(Permission.ArtifactsView);

	public async Task LoadRunArtifactsAsync()
	{
		if (OpenRun is not { } run || RunTab != WorkflowRunTab.Artifacts || RunArtifactsLoading) return;

		ResetRunArtifacts();
		var version = _artifactVersion;
		var jobs = LogSteps.OrderByDescending(step => step.FinishedAt ?? step.StartedAt)
			.Select(step => step.RunId).OfType<Guid>().Take(ArtifactJobLimit + 1).ToArray();
		RunArtifactsLoading = true;
		NotifyStateChanged();
		try
		{
			if (!await CanViewRunArtifactsAsync() || !IsArtifactWorkspace(run.Id, version)) return;
			var files = new List<RunArtifactLinkView>();
			foreach (var job in jobs.Take(ArtifactJobLimit))
			{
				files.AddRange((await _svc.ListRunArtifactsAsync(job)).Where(file => file.RunId == job));
				if (!IsArtifactWorkspace(run.Id, version)) return;
			}

			var ordered = files.DistinctBy(file => file.Id).OrderByDescending(file => file.CreatedAt)
				.Take(ArtifactFileLimit + 1).ToArray();
			RunArtifactsLimited = jobs.Length > ArtifactJobLimit || ordered.Length > ArtifactFileLimit;
			RunArtifacts = ordered.Take(ArtifactFileLimit).ToArray();
		}
		catch (Exception)
		{
			if (IsArtifactWorkspace(run.Id, version))
				RunArtifactsError = "Could not load artifacts for this run.";
		}
		finally
		{
			if (IsArtifactWorkspace(run.Id, version))
			{
				RunArtifactsLoading = false;
				NotifyStateChanged();
			}
		}
	}

	public async Task PreviewRunArtifactAsync(Guid artifactId)
	{
		if (OpenRun is not { } run || RunTab != WorkflowRunTab.Artifacts
			|| RunArtifacts.FirstOrDefault(file => file.Id == artifactId) is not { } link) return;

		CloseRunArtifactPreview();
		var version = _artifactVersion;
		var preview = _artifactPreviewVersion;
		var project = ProjectId;
		bool Current() => preview == _artifactPreviewVersion && IsArtifactWorkspace(run.Id, version);
		RunArtifactPreviewLoading = true;
		NotifyStateChanged();

		try
		{
			if (_artifactReader is null || !await CanViewRunArtifactsAsync()) throw new UnauthorizedAccessException();
			if (!Current()) return;
			var file = await _artifactReader.GetAsync(artifactId);
			if (file is null || file.Id != artifactId || file.ProjectId != project || file.RunId != link.RunId
				|| !LogSteps.Any(step => step.RunId == file.RunId)) throw new UnauthorizedAccessException();

			if (!Current()) return;
			SelectedRunArtifact = file;
			if (ArtifactsViewModel.IsJson(file.ContentType))
			{
				try
				{
					var content = await _artifactReader.OpenAsync(file.Id, file.RunId)
						?? throw new IOException();
					await using var stream = content.Content;
					var buffer = new byte[ArtifactsViewModel.MaxInlineBytes + 1];
					var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false);
					if (!Current()) return;
					RunArtifactJson = Presentation.Json(Encoding.UTF8.GetString(buffer, 0, Math.Min(length, ArtifactsViewModel.MaxInlineBytes)));
					RunArtifactJsonTruncated = length > ArtifactsViewModel.MaxInlineBytes;
				}
				catch (Exception)
				{
					if (Current()) RunArtifactJsonError = "The stored file could not be read.";
				}
			}
		}
		catch (Exception)
		{
			if (Current()) RunArtifactPreviewError = "Could not open this artifact. It may have been removed or access is restricted.";
		}
		finally
		{
			if (Current())
			{
				RunArtifactPreviewLoading = false;
				NotifyStateChanged();
			}
		}
	}

	public void CloseRunArtifactPreview()
	{
		++_artifactPreviewVersion;
		SelectedRunArtifact = null;
		RunArtifactPreviewLoading = false;
		RunArtifactPreviewError = null;
		RunArtifactJson = RunArtifactJsonError = null;
		RunArtifactJsonTruncated = false;
	}

	private void ResetRunArtifacts()
	{
		++_artifactVersion;
		RunArtifacts = [];
		RunArtifactsError = null;
		RunArtifactsLoading = RunArtifactsLimited = false;
		CloseRunArtifactPreview();
	}
}
