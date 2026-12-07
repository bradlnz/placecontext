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

		Assert.Contains("Add SQL chart", html);
		Assert.Contains("Chart view: Orders per hour", html);
		Assert.Contains("Connect tenant SQL to show this chart.", html);

		fixture.Permissions.Denied = Permission.DataRead;
		var reads = dispatcher.DataQueries;
		await vm.RefreshDashboardChartsAsync();
		Assert.False(vm.CanUseSqlCharts);
		Assert.Null(vm.DashboardChartResults[chart.Id].Spec);
		Assert.Equal(reads, dispatcher.DataQueries);
		Assert.Equal(0, dispatcher.Commands);
		await vm.DisposePageAsync();
	}
}
