using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Build;
using PlaceContext.Application.Features;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Tenant_SQL_charts_can_be_created_and_viewed_without_a_model(bool noConnections)
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		if (noConnections)
		{
			using var scope = fixture.Provider.CreateScope();
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			(await db.ModelConnections.SingleAsync()).Enabled = false;
			await db.SaveChangesAsync();
		}
		var legacy = new DashboardChart(new ChartSpec("bar", "Legacy", ["Running"], [new("Runs", [1])]).ToJson(), "Built-in") { Live = true };
		await fixture.Store.SaveSettingsAsync(fixture.ProjectId, new() { Charts = [legacy] });
		var dispatcher = new ToolDispatcher(fixture.ProjectId);
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		vm.Conversation.Model = "";
		await vm.RefreshDashboardChartsAsync();
		Assert.False(vm.HasSelectedModel);
		Assert.True(vm.CanUseSqlCharts);
		Assert.Null(vm.DashboardChartResults[legacy.Id].Spec);
		Assert.Equal(0, dispatcher.DataQueries);

		await vm.NewDashboardChartAsync();
		Assert.True(vm.CreatingDashboardChart);
		vm.ChartTitleDraft = "Orders per hour";
		const string sql = "SELECT hour, count(*) FROM orders GROUP BY hour ORDER BY hour";
		await vm.SaveChartQueryAsync(sql);
		Assert.Null(vm.ChartQueryError);
		var chart = Assert.Single(vm.Tiles.Charts, c => c.Sql == sql);
		Assert.Equal(2, vm.DashboardChartResults[chart.Id].Spec!.Series[0].Values[0]);
		Assert.Equal(fixture.ProjectId, dispatcher.DataProject);
		Assert.Equal(sql, dispatcher.DataSql);
		Assert.DoesNotContain("Ready", chart.ChartJson);
		Assert.Contains(chart.Id.ToString(), vm.DashboardTileKeys);

        await using var provider = PageServices(vm).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<PlaceContext.Host.Components.Pages.BuildChat>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["ProjectId"] = fixture.ProjectId }))).ToHtmlString());
        Assert.DoesNotContain("Add a model", html);
		Assert.DoesNotContain("Project activity", html);
        Assert.DoesNotContain("dashboard-drag-handle", html);
        Assert.DoesNotContain("dashboard-resize", html);

		Assert.Contains("Add chart", html);
		Assert.Contains("What should this chart display?", html);
		Assert.Contains("Continue to SQL", html);
		Assert.DoesNotContain("Draft with assistant", html);
		Assert.Contains("Chart view: Orders per hour", html);
		Assert.Contains("Add a query to show this chart.", html);
		Assert.DoesNotContain("Tenant SQL", html);

		fixture.Permissions.Denied = Permission.DataRead;
		var reads = dispatcher.DataQueries;
		await vm.RefreshDashboardChartsAsync();
		Assert.False(vm.CanUseSqlCharts);
		Assert.Null(vm.DashboardChartResults[chart.Id].Spec);
		Assert.Equal(reads, dispatcher.DataQueries);
		Assert.Equal(0, dispatcher.Commands);
		await vm.DisposePageAsync();
	}

	[Fact]
	public async Task A_single_SQL_number_defaults_to_a_compact_card_without_losing_zero()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var dispatcher = new ToolDispatcher(fixture.ProjectId)
		{
			Data = new(["total"], [["0"]], 0, false)
		};
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		vm.Conversation.Model = "";
		await vm.NewDashboardChartAsync();
		vm.ChartTitleDraft = "Orders";
		await vm.SaveChartQueryAsync("SELECT count(*) AS total FROM orders");
		var chart = Assert.Single(vm.Tiles.Charts);
		Assert.Equal("square", vm.Tiles.TileSize(chart.Id.ToString()));
		Assert.Equal(0d, vm.DashboardChartResults[chart.Id].Spec!.SingleValue);
		var spec = vm.DashboardChartResults[chart.Id].Spec!;
		Assert.DoesNotContain("SingleValue", spec.ToJson());
		await using var provider = PageServices(vm).BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
			(await renderer.RenderComponentAsync<PlaceContext.Host.Components.Shared.BuildChart>(
				ParameterView.FromDictionary(new Dictionary<string, object?>
				{
					["Spec"] = spec, ["Source"] = "Tenant SQL", ["Switchable"] = true
				}))).ToHtmlString());
		Assert.Matches("""class="chart-stat"[^>]*><strong[^>]*>0</strong>""", html);
		Assert.DoesNotContain("Tenant SQL", html);
		Assert.DoesNotContain("pc-chart", html);
		await vm.DisposePageAsync();
	}

	[Fact]
	public async Task Chart_picker_keeps_the_description_and_visualization_for_manual_SQL_without_querying()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var dispatcher = new ToolDispatcher(fixture.ProjectId);
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		await vm.RefreshDashboardChartsAsync();
		vm.Conversation.Model = "";

		Assert.False(vm.DraftDashboardChartWithAssistant("Failed jobs by hour", "heatmap"));
		await vm.NewDashboardChartAsync("Failed jobs by hour", "unknown");
		Assert.Null(vm.EditingChart);
		await vm.NewDashboardChartAsync("  Failed jobs by hour  ", "heatmap");
		Assert.NotNull(vm.EditingChart);
		Assert.Equal("Failed jobs by hour", vm.ChartTitleDraft);
		Assert.Equal("heatmap", vm.ChartViewDraft);
		Assert.Empty(vm.ChartSqlDraft);
		Assert.Empty(vm.Tiles.Charts);
		Assert.Equal(0, dispatcher.DataQueries);
		await vm.DisposePageAsync();
	}

	[Fact]
	public async Task Chart_picker_prepares_an_assistant_draft_without_sending_or_saving_it()
	{
		var model = new ScriptedModel();
		await using var fixture = new Fixture(model);
		await fixture.SeedAsync();
		var agent = new BuildChatAgent(fixture.Store, model, fixture.Service, fixture.Permissions, fixture.Tenant);
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, agent, new(), new NoJs(),
			fixture.Service, fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		await vm.RefreshDashboardChartsAsync();

		Assert.True(vm.HasSelectedModel);
		Assert.False(vm.DraftDashboardChartWithAssistant("", "pie"));
		Assert.True(vm.DraftDashboardChartWithAssistant("Revenue by region", "pie"));
		Assert.True(vm.ChatOpen);
		Assert.Contains("Pie chart", vm.Draft);
		Assert.Contains("Revenue by region", vm.Draft);
		Assert.Contains("read-only SQL", vm.Draft);
		Assert.Empty(vm.Conversation.Messages);
		Assert.Empty(vm.Tiles.Charts);
		Assert.False(vm.DraftDashboardChartWithAssistant("Existing draft is not replaced", "bar"));
		Assert.Contains("Revenue by region", vm.Draft);
		Assert.Equal(0, model.Requests);
		await vm.DisposePageAsync();
	}

}
