using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application.Access.Models;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Host.Components.Pages;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Fact]
	public async Task Dashboard_links_to_current_project_responses_and_running_work_without_a_model()
	{
		await using var f = new Fixture();
		var review = Guid.NewGuid();
		var active = Guid.NewGuid();
		var dispatcher = new ToolDispatcher(f.ProjectId)
		{
			Activity =
			[
				new(review, "Review report", ChainRunStatus.AwaitingInput, DateTimeOffset.UtcNow, "Ready to publish?"),
				new(active, "Build report", ChainRunStatus.Running, DateTimeOffset.UtcNow)
			]
		};
		var vm = new BuildChatViewModel(f.Store, f.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), f.Permissions);
		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BuildChat>(
			ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = f.ProjectId }))).ToHtmlString());
		Assert.Contains("Needs your attention", html);
		Assert.Contains("Ready to publish?", html);
		Assert.Contains($"/project/{f.ProjectId}/dashboard/runs/{review}", html);
		Assert.Contains("In progress", html);
		Assert.Contains($"/project/{f.ProjectId}/dashboard/runs/{active}", html);
		Assert.False(vm.HasSelectedModel);
		Assert.Equal(0, dispatcher.Commands);

		f.Permissions.Denied = Permission.ChainsManage;
		await renderer.Dispatcher.InvokeAsync(() => vm.RefreshWorkflowActivityAsync());
		Assert.Null(vm.WorkflowActivity);
	}
}
