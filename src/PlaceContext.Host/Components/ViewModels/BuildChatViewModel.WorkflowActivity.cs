using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Host.Components.Models;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class BuildChatViewModel
{
	private Guid _workflowActivityProject;
	private IReadOnlyList<WorkflowActivityView>? _workflowActivity;
	private IReadOnlyList<DashboardJobActivityView>? _dashboardJobActivity;
	private bool _workflowActivityRefreshing;

	public IReadOnlyList<WorkflowActivityView>? WorkflowActivity
		=> _workflowActivityProject == Conversation.ProjectId ? _workflowActivity : null;

	public IReadOnlyList<DashboardJobActivityView>? DashboardJobActivity
		=> _workflowActivityProject == Conversation.ProjectId ? _dashboardJobActivity : null;

	public async Task RefreshWorkflowActivityAsync(CancellationToken ct = default)
	{
		var projectId = Conversation.ProjectId;
		if (projectId == Guid.Empty || Loading || ChatOpen || _workflowActivityRefreshing)
			return;

		_workflowActivityRefreshing = true;
		try
		{
			// Use the scoped dispatcher sequentially: its EF context is not thread safe.
			var workflows = await ReadBoardRowsAsync(Permission.ChainsManage,
				(id, token) => service.ListWorkflowActivityAsync(id, token), projectId, ct);
			var jobs = await ReadBoardRowsAsync(Permission.JobsView,
				(id, token) => service.ListDashboardJobActivityAsync(id, token), projectId, ct);
			if (Conversation.ProjectId == projectId && !ct.IsCancellationRequested)
				SetWorkflowActivity(projectId, workflows, jobs);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
		finally
		{
			_workflowActivityRefreshing = false;
		}
	}

	public async Task<DashboardActivityRows> LoadMoreDashboardActivityAsync(bool includeWorkflows, bool includeJobs, CancellationToken ct)
	{
		const int drawerLimit = 25;
		var projectId = Conversation.ProjectId;
		if (projectId == Guid.Empty || Loading || ChatOpen) return new(null, null);
		var workflows = includeWorkflows
			? await ReadBoardRowsAsync(Permission.ChainsManage,
				(id, token) => service.ListWorkflowActivityAsync(id, token, drawerLimit), projectId, ct)
			: null;
		var jobs = includeJobs
			? await ReadBoardRowsAsync(Permission.JobsView,
				(id, token) => service.ListDashboardJobActivityAsync(id, token, drawerLimit), projectId, ct)
			: null;
		return Conversation.ProjectId == projectId && !ct.IsCancellationRequested
			? new(workflows, jobs) : new(null, null);
	}

	private async Task<IReadOnlyList<T>?> ReadBoardRowsAsync<T>(string permission,
		Func<Guid, CancellationToken, Task<IReadOnlyList<T>>> read, Guid projectId, CancellationToken ct)
	{
		try
		{
			return await permissions.HasAsync(permission, ct) ? await read(projectId, ct) : null;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// Drop rows from a failed or no-longer-authorized source; do not hide the other source.
			return null;
		}
	}

	private void SetWorkflowActivity(Guid projectId, IReadOnlyList<WorkflowActivityView>? activity,
		IReadOnlyList<DashboardJobActivityView>? jobs)
	{
		if (_workflowActivityProject == projectId && SameActivity(_workflowActivity, activity)
			&& SameActivity(_dashboardJobActivity, jobs))
			return;

		_workflowActivityProject = projectId;
		_workflowActivity = activity;
		_dashboardJobActivity = jobs;
		NotifyStateChanged();
	}

	private static bool SameActivity<T>(IReadOnlyList<T>? oldRows, IReadOnlyList<T>? newRows)
		=> ReferenceEquals(oldRows, newRows) || oldRows is not null && newRows is not null && oldRows.SequenceEqual(newRows);
}
