using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Jobs;
using PlaceContext.Application.Dtos;
using PlaceContext.Host.Components.Shared;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed class WorkflowEntryPointsTests
{
	[Fact]
	public async Task Only_real_configured_entry_points_for_the_current_workflow_are_shown()
	{
		var workflow = Workflow();
		var dispatcher = new WorkflowEntryPointTestDispatcher(workflow.ProjectId,
			Trigger(workflow, "Weekday sync", "Schedule", true, "0 9 * * 1-5"),
			Trigger(workflow, "Inbound source", "Event", false, eventName: "import.ready"),
			Trigger(workflow with { ProjectId = Guid.NewGuid() }, "Other project secret", "Schedule", true),
			Trigger(workflow with { Id = Guid.NewGuid() }, "Other workflow secret", "Schedule", true));

		var html = await RenderAsync(workflow, dispatcher, Permission.JobsRun, Permission.TriggersManage);

		Assert.Contains("Workflow entry points", html);
		Assert.Contains("Manual", html);
		Assert.Contains("Schedule", html);
		Assert.Contains("Weekday sync", html);
		Assert.Contains("0 9 * * 1-5", html);
		Assert.Contains("Enabled", html);
		Assert.Contains("Event", html);
		Assert.Contains("import.ready", html);
		Assert.Contains("Disabled", html);
		Assert.DoesNotContain("Webhook", html);
		Assert.DoesNotContain("secret", html);
		Assert.Equal(1, dispatcher.Reads);
	}

	[Fact]
	public async Task Manual_does_not_imply_schedules_are_visible_or_a_trigger_exists()
	{
		var workflow = Workflow();
		var dispatcher = new WorkflowEntryPointTestDispatcher(workflow.ProjectId,
			Trigger(workflow, "Hidden schedule", "Schedule", true));
		var html = await RenderAsync(workflow, dispatcher, Permission.JobsRun);
		Assert.Contains("Manual", html);
		Assert.DoesNotContain("Hidden schedule", html);
		Assert.Equal(0, dispatcher.Reads);
	}

	[Fact]
	public async Task Manual_is_not_offered_for_unsaved_empty_or_unauthorized_workflows()
	{
		var workflow = Workflow();
		var dispatcher = new WorkflowEntryPointTestDispatcher(workflow.ProjectId);
		Assert.DoesNotContain("Manual", await RenderAsync(workflow, dispatcher));
		Assert.DoesNotContain("Manual", await RenderAsync(workflow with { Stages = [] }, dispatcher, Permission.JobsRun));
		Assert.DoesNotContain("Manual", await RenderAsync(null, dispatcher, Permission.JobsRun, Permission.TriggersManage));
		Assert.Equal(0, dispatcher.Reads);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Queue_intake_requires_project_access_and_does_not_read_other_workflows(bool projectAccessible)
	{
		var workflow = Workflow();
		var time = DateTimeOffset.UtcNow;
		var dispatcher = new WorkflowEntryPointTestDispatcher(workflow.ProjectId)
		{
			ProjectAccessible = projectAccessible,
			Queues =
			[
				new ChainQueueDefinition(Guid.NewGuid(), workflow.ProjectId, workflow.Id, "Invoice intake", true, time, time),
				new ChainQueueDefinition(Guid.NewGuid(), workflow.ProjectId, Guid.NewGuid(), "Other workflow queue", true, time, time)
			]
		};
		var html = await RenderAsync(workflow, dispatcher, Permission.ChainsManage);
		Assert.Equal(projectAccessible, html.Contains("Invoice intake", StringComparison.Ordinal));
		Assert.DoesNotContain("Other workflow queue", html);
		Assert.DoesNotContain("Webhook", html);
		Assert.Equal(projectAccessible ? 1 : 0, dispatcher.QueueReads);
	}

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(true, true, false)]
	public async Task Definition_inputs_are_not_presented_as_run_origin(bool readOnly, bool recordedRun, bool expectEntryPoints)
	{
		var workflow = Workflow();
		var dispatcher = new WorkflowEntryPointTestDispatcher(workflow.ProjectId,
			Trigger(workflow, "Daily", "Schedule", true));
		await using var provider = Services(dispatcher, Permission.JobsRun, Permission.TriggersManage).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			RenderFragment entryPoints = builder =>
			{
				builder.OpenComponent<WorkflowEntryPoints>(0);
				builder.AddComponentParameter(1, nameof(WorkflowEntryPoints.Workflow), workflow);
				builder.CloseComponent();
			};
			var values = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(ChainCanvas.EntryPoints)] = entryPoints,
				[nameof(ChainCanvas.ReadOnly)] = readOnly,
				[nameof(ChainCanvas.RunSteps)] = recordedRun ? new Dictionary<string, IReadOnlyList<ChainStepRunView>>() : null
			});
			return (await renderer.RenderComponentAsync<ChainCanvas>(values)).ToHtmlString();
		});

		Assert.Equal(expectEntryPoints, html.Contains("Workflow entry points", StringComparison.Ordinal));
		Assert.Equal(expectEntryPoints ? 1 : 0, dispatcher.Reads);
	}

	private static JobChainView Workflow()
		=> new(Guid.NewGuid(), Guid.NewGuid(), "Sample", null, [new JobChainStageView([])], DateTimeOffset.UtcNow);

	private static TriggerView Trigger(JobChainView workflow, string name, string kind, bool enabled,
		string? cron = null, string? eventName = null)
		=> new(Guid.NewGuid(), workflow.ProjectId, null, name, kind, enabled, cron, eventName,
			null, null, DateTimeOffset.UtcNow, workflow.Id);

	private static async Task<string> RenderAsync(JobChainView? workflow, WorkflowEntryPointTestDispatcher dispatcher, params string[] permissions)
	{
		await using var provider = Services(dispatcher, permissions).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var values = ParameterView.FromDictionary(new Dictionary<string, object?> { ["Workflow"] = workflow });
			return (await renderer.RenderComponentAsync<WorkflowEntryPoints>(values)).ToHtmlString();
		});
	}

	private static IServiceCollection Services(WorkflowEntryPointTestDispatcher dispatcher, params string[] permissions)
		=> new ServiceCollection().AddLogging()
			.AddSingleton(new PlaceContextService(dispatcher, null!, null!, null!))
			.AddSingleton<IDispatcher>(dispatcher)
			.AddSingleton<IPermissionService>(new WorkflowEntryPointTestPermissions(permissions))
			.AddTransient<ChainCanvasViewModel>();
}
