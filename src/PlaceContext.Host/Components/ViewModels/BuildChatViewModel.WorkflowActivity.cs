using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class BuildChatViewModel
{
	private Guid _workflowActivityProject;
	private IReadOnlyList<WorkflowActivityView>? _workflowActivity;
	private bool _workflowActivityRefreshing;

	public IReadOnlyList<WorkflowActivityView>? WorkflowActivity
		=> _workflowActivityProject == Conversation.ProjectId ? _workflowActivity : null;

	public async Task RefreshWorkflowActivityAsync(CancellationToken ct = default)
	{
		var projectId = Conversation.ProjectId;
		if (projectId == Guid.Empty || Loading || ChatOpen || _workflowActivityRefreshing) return;
		_workflowActivityRefreshing = true;
		try
		{
			var activity = await permissions.HasAsync(Permission.ChainsManage, ct)
				? await service.ListWorkflowActivityAsync(projectId, ct) : null;
			if (Conversation.ProjectId == projectId && !ct.IsCancellationRequested)
				SetWorkflowActivity(projectId, activity);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
		catch (Exception)
		{
			// A failed or no-longer-authorized read must never leave approval details visible.
			if (Conversation.ProjectId == projectId) SetWorkflowActivity(projectId, null);
		}
		finally
		{
			_workflowActivityRefreshing = false;
		}
	}

	private void SetWorkflowActivity(Guid projectId, IReadOnlyList<WorkflowActivityView>? activity)
	{
		if (_workflowActivityProject == projectId && (ReferenceEquals(_workflowActivity, activity)
			|| _workflowActivity is not null && activity is not null && _workflowActivity.SequenceEqual(activity)))
			return;
		_workflowActivityProject = projectId;
		_workflowActivity = activity;
		NotifyStateChanged();
	}
}
