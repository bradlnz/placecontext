using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application.Build;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Dashboard_quick_cards_keep_workflow_available_without_a_chat_model(bool hasModel)
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		if (!hasModel)
		{
			using var scope = fixture.Provider.CreateScope();
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			(await db.ModelConnections.SingleAsync()).Enabled = false;
			await db.SaveChangesAsync();
		}
		var settings = new DashboardSettings { TileOrder = ["chat", "workflow"] };
		settings.BuiltInTiles["chat"] = settings.BuiltInTiles["chat"] with { Title = "Ask a question" };
		await fixture.Store.SaveSettingsAsync(fixture.ProjectId, settings);
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(), fixture.Service, fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);

		Assert.Equal(hasModel, vm.CanStartChat);
		Assert.Equal(new[] { "chat", "workflow" }, vm.DashboardTileKeys.Take(2));
		Assert.DoesNotContain("chart", vm.DashboardTileKeys);
		Assert.Equal("Start a chat", vm.Tiles.TileAction("chat")!.Title);

		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
			(await renderer.RenderComponentAsync<PlaceContext.Host.Components.Pages.BuildChat>(ParameterView.FromDictionary(
				new Dictionary<string, object?> { ["ProjectId"] = fixture.ProjectId }))).ToHtmlString());
		Assert.Matches("<h2[^>]*>Start a chat</h2>", html);
		Assert.Matches("<h2[^>]*>Run a workflow</h2>", html);
		Assert.Matches("""<button (?=[^>]*class="dcbtn dashboard-quick-launch")(?=[^>]*aria-describedby="[^"]+-workflow-description")(?![^>]*\sdisabled(?:[\s=>]))[^>]*>""", html);
		if (hasModel)
		{
			Assert.Matches("""<button (?=[^>]*class="dcbtn dashboard-quick-launch")(?=[^>]*aria-describedby="[^"]+-chat-description")(?![^>]*\sdisabled(?:[\s=>]))[^>]*>""", html);
			Assert.DoesNotContain("Choose an agent with a configured model", html);
		}
		else
		{
			Assert.Matches("""<button (?=[^>]*class="dcbtn dashboard-quick-launch")(?=[^>]*aria-describedby="[^"]+-chat-description")(?=[^>]*\sdisabled(?:[\s=>]))[^>]*>""", html);
			Assert.Contains("Choose an agent with a configured model to start chatting.", html);
		}

		await vm.StartWorkflowChatAsync();
		Assert.True(vm.WorkflowPickerOpen);
		Assert.Null(vm.WorkflowPickerError);
		Assert.Empty(vm.Conversation.Messages);
		await vm.DisposePageAsync();
	}
}
