using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Domain.ValueObjects;
using ProjectJobRunStatus = PlaceContext.Domain.Entities.JobRunStatus;
using PlaceContext.Host.Components.Pages;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Dashboard_links_to_current_project_responses_and_running_work_without_a_model(bool cloud)
	{
		await using var f = new Fixture();
		var review = Guid.NewGuid();
		var active = Guid.NewGuid();
		var retained = Guid.NewGuid();
		var workflow = Guid.NewGuid();
		var job = Guid.NewGuid();
		var safety = Guid.NewGuid();
		var queued = Guid.NewGuid();
		var now = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
		var dispatcher = new ToolDispatcher(f.ProjectId)
		{
			Activity =
			[
				new(review, workflow, "Review report", ChainRunStatus.AwaitingInput, now, "Ready to publish?", now.AddMinutes(5)),
				new(active, workflow, "Build report", ChainRunStatus.Running, DateTimeOffset.UtcNow),
				new(retained, null, "Archived workflow", ChainRunStatus.Running, DateTimeOffset.UtcNow)
			],
			JobActivity =
			[
				new(safety, job, "Paused container", ProjectJobRunStatus.Running, now, now.AddMinutes(8)),
				new(queued, job, "Queued calculation", ProjectJobRunStatus.Queued, now, null)
			]
		};
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), f.Permissions);
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["PlaceContext:Cloud:ManagedTenant"] = cloud.ToString()
		}).Build();
		await using var provider = PageServices(vm, config).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BuildChat>(
			ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = f.ProjectId }))).ToHtmlString());
		Assert.Equal(cloud, html.Contains("board-priority", StringComparison.Ordinal));
		Assert.Equal(cloud, html.Contains("cloud-workflows-link", StringComparison.Ordinal));
		Assert.Contains("Needs your attention", html);
		Assert.True(html.IndexOf("Needs your attention", StringComparison.Ordinal) < html.IndexOf("Active workflows", StringComparison.Ordinal));
		Assert.True(html.IndexOf("Active workflows", StringComparison.Ordinal) < html.IndexOf("Active jobs", StringComparison.Ordinal));
		Assert.DoesNotContain("Project activity", html);
		Assert.Contains("Workflow decision", html);
		Assert.Contains("class=\"run-status-badge\" data-status=\"Running\"", html);
		Assert.DoesNotContain("No approvals found in recent runs.", html);
		Assert.Contains("board-row-meta", html);
		Assert.Contains("board-review-status", html);
		Assert.Contains("Started 07 Dec, 00:00 UTC", html);
		Assert.Contains("Ready to publish?", html);
		Assert.Contains($"/project/{f.ProjectId}/workflows/{workflow}/runs/{review}", html);
		Assert.Contains("Action Board", html);
		Assert.Contains("Active workflows", html);
		Assert.Contains("Active jobs", html);
		Assert.Contains("Queued calculation", html);
		Assert.Contains("07 Dec, 00:05 UTC", html);
		Assert.DoesNotContain("Review execution: Paused container", html);
		Assert.Contains("View more: Needs your attention", html);
		Assert.Contains($"/project/{f.ProjectId}/jobs?job={job}&amp;tab=runs&amp;run={queued}", html);
		Assert.Contains($"/project/{f.ProjectId}/workflows/{workflow}/runs/{active}", html);
		Assert.Contains($"/project/{f.ProjectId}/dashboard/runs/{retained}", html);
		Assert.False(vm.HasSelectedModel);
		Assert.Equal(0, dispatcher.Commands);

		f.Permissions.Denied = Permission.ChainsManage;
		await renderer.Dispatcher.InvokeAsync(() => vm.RefreshWorkflowActivityAsync());
		Assert.Null(vm.WorkflowActivity);
		Assert.Equal(2, vm.DashboardJobActivity!.Count);

		f.Permissions.Denied = Permission.JobsView;
		await renderer.Dispatcher.InvokeAsync(() => vm.RefreshWorkflowActivityAsync());
		Assert.Null(vm.DashboardJobActivity);
		Assert.NotNull(vm.WorkflowActivity);
	}
	[Fact]
	public async Task Dashboard_distinguishes_recent_review_empty_state_from_an_unavailable_jobs_panel()
	{
		await using var f = new Fixture();
		f.Permissions.Denied = Permission.JobsView;
		var dispatcher = new ToolDispatcher(f.ProjectId) { Activity = [] };
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), f.Permissions);
		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BuildChat>(
			ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = f.ProjectId }))).ToHtmlString());

		Assert.Contains("No approvals found in recent runs.", html);
		Assert.Contains("No workflow runs in progress.", html);
		Assert.DoesNotContain("Active jobs", html);
		Assert.Equal(0, dispatcher.Commands);
	}

	[Fact]
	public async Task Dashboard_renders_three_preview_rows_and_offers_more_only_for_overflowing_sections()
	{
		await using var f = new Fixture();
		var workflow = Guid.NewGuid();
		var job = Guid.NewGuid();
		var now = DateTimeOffset.UtcNow;
		var dispatcher = new ToolDispatcher(f.ProjectId)
		{
			Activity = Enumerable.Range(1, 5).Select(i => new WorkflowActivityView(
				Guid.NewGuid(), workflow, $"Active fixture {i}", ChainRunStatus.Running, now.AddMinutes(-i))).ToArray(),
			JobActivity = [new(Guid.NewGuid(), job, "One job", ProjectJobRunStatus.Queued, now, null)]
		};
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), f.Permissions);
		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BuildChat>(
			ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = f.ProjectId }))).ToHtmlString());

		Assert.Contains("Active fixture 3", html);
		Assert.DoesNotContain("Active fixture 4", html);
		Assert.Contains("View more: Active workflows", html);
		Assert.DoesNotContain("View more: Active jobs", html);
		Assert.DoesNotContain("View more: Needs your attention", html);
		f.Permissions.Denied = Permission.ChainsManage;
		var expanded = await vm.LoadMoreDashboardActivityAsync(includeWorkflows: true, includeJobs: false, default);
		Assert.Null(expanded.Workflows);
		Assert.Null(expanded.Jobs);
	}

	[Fact]
	public async Task Attention_previews_only_the_earliest_due_review()
	{
		await using var f = new Fixture();
		var now = DateTimeOffset.UtcNow;
		var workflow = Guid.NewGuid();
		var job = Guid.NewGuid();
		var dispatcher = new ToolDispatcher(f.ProjectId)
		{
			Activity =
			[
				new(Guid.NewGuid(), workflow, "Later workflow decision", ChainRunStatus.AwaitingInput,
					now, "Ready to publish?", now.AddMinutes(20)),
				new(Guid.NewGuid(), workflow, "Untimed workflow decision", ChainRunStatus.AwaitingInput,
					now, "Ready to continue?")
			],
			JobActivity =
			[
				new(Guid.NewGuid(), job, "Urgent execution review", ProjectJobRunStatus.Running,
					now, now.AddMinutes(2))
			]
		};
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), f.Permissions);
		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BuildChat>(
			ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = f.ProjectId }))).ToHtmlString());

		Assert.Contains("Urgent execution review", html);
		Assert.DoesNotContain("Later workflow decision", html);
		Assert.DoesNotContain("Untimed workflow decision", html);
		Assert.Contains("View more: Needs your attention", html);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Manual_submission_waits_for_the_run_and_opens_the_full_workspace_when_available(bool workflowExists)
	{
		await using var f = new Fixture();
		await f.SeedAsync();
		var workflow = new JobChainView(Guid.NewGuid(), f.ProjectId, "Manual run", null, [], DateTimeOffset.UtcNow);
		var queue = new SubmissionQueue(f.ProjectId, workflow.Id);
		var dispatcher = new ToolDispatcher(f.ProjectId) { Workflow = workflow };
		var pending = PageRoutes.DashboardRun(f.ProjectId, queue.Receipt.ChainRunId, queue.Receipt.TrackingId, openWorkspace: true);
		var nav = new DashboardNavigation(pending);
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(),
			new(dispatcher, null!, null!, null!), f.Permissions, navigation: nav, submissions: queue);

		await vm.LoadAsync(f.ProjectId, runId: queue.Receipt.ChainRunId, submissionId: queue.Receipt.TrackingId, openRunWorkspace: true);
		Assert.Equal("Queued", vm.PreviewRunStatus);
		Assert.Empty(nav.Visits);

		dispatcher.Run = new(queue.Receipt.ChainRunId, workflow.Id, workflow.Name, "Succeeded", [], "{}",
			DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { ProjectId = f.ProjectId };
		if (!workflowExists) dispatcher.Workflow = null;
		await vm.RefreshPreviewRunAsync();

		if (workflowExists)
		{
			Assert.Equal(PageRoutes.WorkflowRun(f.ProjectId, workflow.Id, dispatcher.Run.Id), Assert.Single(nav.Visits));
			Assert.Null(vm.PreviewRun);
		}
		else
		{
			Assert.Empty(nav.Visits);
			Assert.Equal("Succeeded", vm.PreviewRunStatus);
		}
		await vm.DisposePageAsync();
	}
}
