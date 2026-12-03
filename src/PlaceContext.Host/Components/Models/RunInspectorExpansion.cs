namespace PlaceContext.Host.Components.Models;

internal sealed class RunInspectorExpansion
{
	private (Guid RunId, WorkflowRunTab Tab)? _selection;
	private long _peakContent;

	public bool IsExpanded { get; private set; }

	public bool IsExpandedFor(Guid? runId, WorkflowRunTab tab)
		=> IsExpanded && runId is { } id && _selection == (id, tab);


	public bool Observe(Guid? runId, WorkflowRunTab tab, long? content)
	{
		if (runId is not { } id || _selection != (id, tab))
		{
			var changed = IsExpanded;
			_selection = runId is { } selected ? (selected, tab) : null;
			_peakContent = content ?? 0;
			IsExpanded = false;
			return changed;
		}

		if (content is not { } size || size <= _peakContent)
		{
			return false;
		}

		_peakContent = size;
		if (IsExpanded)
		{
			return false;
		}

		Expand();
		return true;
	}

	public void Expand() => IsExpanded = true;

	public void Toggle() => IsExpanded = !IsExpanded;
}
