using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Build;
using PlaceContext.Application.Features;
using PlaceContext.Application.ProjectData;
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

		Assert.Contains("Edit dashboard", html);
		Assert.DoesNotContain("Add chart", html);
		Assert.DoesNotContain("Edit query for Orders per hour", html);
		Assert.Contains("Expand Orders per hour", html);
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
	public async Task Chart_picker_uses_schema_entities_and_prepares_editable_SQL_without_querying()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var entityId = Guid.NewGuid();
		var dispatcher = new ToolDispatcher(fixture.ProjectId)
		{
			TableSchemas =
			[
				new("order\"", [new("status", "text", true, false)]),
				new("metrics", [new("date", "date", true, false)])
			],
			DataEntities =
			[
				new(entityId, fixture.ProjectId, "Customer orders", "order\"", null, [], [], DateTimeOffset.UtcNow),
				new(Guid.NewGuid(), fixture.ProjectId, "Missing relation", "missing", null, [], [], DateTimeOffset.UtcNow)
			]
		};
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		await vm.RefreshDashboardChartsAsync();
		vm.Conversation.Model = "";

		var sources = await vm.LoadDashboardChartSourcesAsync(default);
		Assert.Collection(sources,
			source => { Assert.Equal("Customer orders", source.DisplayName); Assert.True(source.IsEntity); },
			source => { Assert.Equal("metrics", source.DisplayName); Assert.False(source.IsEntity); });
		await vm.UseDashboardChartRecipeAsync(sources[0].Key, "unknown", "pie");
		await vm.UseDashboardChartRecipeAsync(sources[0].Key, "status", "gauge");
		Assert.Null(vm.EditingChart);
		await vm.UseDashboardChartRecipeAsync(sources[0].Key, "status", "pie");
		Assert.NotNull(vm.EditingChart);
		Assert.Equal("pie", vm.ChartViewDraft);
		Assert.Contains("Customer orders", vm.ChartTitleDraft);
		Assert.Contains("FROM \"order\"\"\"", vm.ChartSqlDraft);
		Assert.Contains("LIMIT 12", vm.ChartSqlDraft);
		Assert.Empty(vm.Tiles.Charts);
		Assert.Equal(0, dispatcher.DataQueries);

		await vm.SaveChartQueryAsync(vm.ChartSqlDraft);
		Assert.Null(vm.ChartQueryError);
		Assert.Equal("pie", ChartSpec.TryParse(Assert.Single(vm.Tiles.Charts).ChartJson)!.Type);
		Assert.Equal(1, dispatcher.DataQueries);
		await vm.DisposePageAsync();
	}

	[Fact]
	public async Task Chart_picker_refuses_sources_and_previously_loaded_recipes_without_data_access()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var dispatcher = new ToolDispatcher(fixture.ProjectId)
		{
			TableSchemas = [new("orders", [new("status", "text", true, false)])]
		};
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		var source = Assert.Single(await vm.LoadDashboardChartSourcesAsync(default));
		fixture.Permissions.Denied = Permission.DataRead;
		await vm.UseDashboardChartRecipeAsync(source.Key, "status", "pie");
		Assert.Null(vm.EditingChart);
		Assert.Empty(await vm.LoadDashboardChartSourcesAsync(default));
		Assert.Equal(1, dispatcher.TableSchemaReads);
		Assert.Equal(0, dispatcher.DataQueries);
		await vm.DisposePageAsync();
	}
}
