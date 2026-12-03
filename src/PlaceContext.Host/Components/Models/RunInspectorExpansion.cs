using PlaceContext.Application.Features;

namespace PlaceContext.Host.Components.Models;

internal sealed class RunInspectorExpansion
{
	private (Guid RunId, WorkflowRunTab Tab)? _selection;
	private Guid? _collapsedRunId;
	private long _peakContent;
	private IReadOnlyList<RunArtifactLinkView>? _artifacts;

	public bool IsExpanded { get; private set; }

	public bool IsExpandedFor(Guid? runId, WorkflowRunTab tab)
		=> IsExpanded && runId is { } id && _selection == (id, tab);

	public bool IsCollapsedFor(Guid? runId) => runId.HasValue && _collapsedRunId == runId;

	public void ToggleCollapsed(Guid? runId)
	{
		if (!runId.HasValue)
			return;

		_collapsedRunId = IsCollapsedFor(runId) ? null : runId;
		IsExpanded = false;
	}

	public void Reopen() => _collapsedRunId = null;

	public bool Observe(Guid? runId, WorkflowRunTab tab, long? content,
		IReadOnlyList<RunArtifactLinkView>? artifacts = null)
	{
		if (runId is not { } id || _selection != (id, tab))
		{
			var changed = IsExpanded;
			if (_collapsedRunId != runId)
				Reopen();

			_selection = runId is { } selected ? (selected, tab) : null;
			_peakContent = content ?? 0;
			_artifacts = artifacts;
			IsExpanded = false;
			return changed;
		}

		var added = tab == WorkflowRunTab.Artifacts ? ObserveArtifacts(artifacts) : ObserveContentSize(content);
		if (!added || IsExpanded || IsCollapsedFor(id))
		{
			return false;
		}

		Expand();
		return true;
	}

	private bool ObserveContentSize(long? content)
	{
		if (content is not { } size || size <= _peakContent)
		{
			return false;
		}

		_peakContent = size;
		return true;
	}

	private bool ObserveArtifacts(IReadOnlyList<RunArtifactLinkView>? artifacts)
	{
		if (artifacts is null || ReferenceEquals(artifacts, _artifacts))
		{
			return false;
		}

		var previous = _artifacts;
		_artifacts = artifacts;
		if (artifacts.Count == 0)
		{
			return false;
		}

		var previousIds = previous?.Select(file => file.Id).ToHashSet();
		return previousIds is null || artifacts.Any(file => !previousIds.Contains(file.Id));
	}

	public void Expand()
	{
		if (!_collapsedRunId.HasValue)
			IsExpanded = true;
	}

	public void Toggle()
	{
		if (!_collapsedRunId.HasValue)
			IsExpanded = !IsExpanded;
	}
}
