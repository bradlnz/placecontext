using PlaceContext.Application;
using PlaceContext.Application.Build;
using PlaceContext.Application.Features;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Fact]
	public async Task Dashboard_pages_query_only_the_next_unhidden_charts_in_saved_order()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var charts = Enumerable.Range(1, 32).Select(number =>
			new DashboardChart(new ChartSpec("bar", $"Chart {number}", ["Bucket"], [new("Rows", [0])]).ToJson(), "SQL")
			{
				Live = true,
				Sql = $"SELECT {number}"
			}).ToList();
		var hidden = charts[20];
		var ordered = charts.AsEnumerable().Reverse().ToList();
		await fixture.Store.SaveSettingsAsync(fixture.ProjectId, new()
		{
			Charts = charts,
			TileOrder = ordered.Select(chart => chart.Id.ToString()).ToList(),
			HiddenTiles = [hidden.Id.ToString()]
		});
		var expected = ordered.Where(chart => chart != hidden).Select(chart => chart.Id).ToArray();
		var dispatcher = new ToolDispatcher(fixture.ProjectId);
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
			new PlaceContextService(dispatcher, null!, null!, null!), fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		await vm.RefreshDashboardChartsAsync();

		Assert.Equal(31, vm.DashboardChartCount);
		Assert.Equal(15, vm.LoadedDashboardChartCount);
		Assert.Equal(expected[..15], vm.DashboardTileKeys.Where(vm.Tiles.IsChartKey).Select(Guid.Parse));
		Assert.True(expected[..15].ToHashSet().SetEquals(vm.DashboardChartResults.Keys));

		var page = vm.DashboardChartPage;
		var reads = dispatcher.DataQueries;
		await vm.LoadMoreDashboardChartsAsync(page);
		await vm.LoadMoreDashboardChartsAsync(page); // A late observer callback cannot skip a page.
		Assert.Equal(30, vm.LoadedDashboardChartCount);
		Assert.Equal(15, dispatcher.DataQueries - reads);
		Assert.True(expected[..30].ToHashSet().SetEquals(vm.DashboardChartResults.Keys));

		await vm.LoadMoreDashboardChartsAsync(vm.DashboardChartPage);
		Assert.False(vm.HasMoreDashboardCharts);
		Assert.Equal(16, dispatcher.DataQueries - reads);
		Assert.DoesNotContain(hidden.Id, vm.DashboardChartResults.Keys);
		await vm.DisposePageAsync();
	}

	[Fact]
	public async Task Moving_a_loaded_tile_preserves_the_unloaded_and_hidden_layout()
	{
		await using var fixture = new Fixture();
		await fixture.SeedAsync();
		var charts = Enumerable.Range(1, 18).Select(number =>
			new DashboardChart(new ChartSpec("bar", $"Chart {number}", ["Bucket"], [new("Rows", [0])]).ToJson(), "SQL"))
			.ToList();
		var keys = charts.Select(chart => chart.Id.ToString()).ToList();
		var hidden = keys[1];
		var unloaded = keys[^1];
		await fixture.Store.SaveSettingsAsync(fixture.ProjectId, new()
		{
			Charts = charts, TileOrder = keys,
			HiddenTiles = [hidden],
			TilePositions = new() { [unloaded] = new(1, 105) }
		});
		var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(), null!, fixture.Permissions);
		await vm.LoadAsync(fixture.ProjectId);
		var rendered = vm.DashboardTileKeys.ToArray();
		Assert.DoesNotContain(unloaded, rendered);
		Assert.DoesNotContain(hidden, rendered);
		var positions = rendered.Select((key, index) => (key, pos: new DashboardTilePosition(1, index + 1)))
			.ToDictionary(pair => pair.key, pair => pair.pos);
		Assert.True(await vm.MoveDashboardTileAsync(keys[2], 0, column: 1, row: 1, positions: positions));

		var saved = await fixture.Store.GetSettingsAsync(fixture.ProjectId);
		Assert.Equal(keys[2], saved.TileOrder[0]);
		Assert.Equal(hidden, saved.TileOrder[1]);
		Assert.Equal(unloaded, saved.TileOrder[keys.Count - 1]);
		Assert.Equal(new DashboardTilePosition(1, 105), saved.TilePositions[unloaded]);
		await vm.DisposePageAsync();
	}
}
