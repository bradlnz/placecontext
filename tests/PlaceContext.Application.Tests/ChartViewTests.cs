using PlaceContext.Application.Features;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Tests;

public sealed class ChartViewTests
{
	[Fact]
	public void Numeric_X_is_not_mistaken_for_a_Y_series()
	{
		var query = new ProjectQueryResult(["requests", "latency"], [["3", "70"], ["21", "160"]], 0, false);
		var chart = ChartSpec.TryParse(SqlChartDefinition.Build("Latency", "SELECT 1", "xy", query))!;

		Assert.Equal(new[] { "3", "21" }, chart.Labels);
		Assert.Equal("latency", Assert.Single(chart.Series).Name);
	}

	[Fact]
	public void Candlestick_preserves_four_series_and_rejects_an_invalid_range()
	{
		var query = new ProjectQueryResult(["time", "open", "high", "low", "close"],
			[["10:00", "55", "75", "45", "60"]], 0, false);

		Assert.Equal(4, ChartSpec.TryParse(SqlChartDefinition.Build("Range", "SELECT 1", "candlestick", query))!.Series.Count);
		Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Range", "SELECT 1", "candlestick",
			query with { Rows = [["10:00", "55", "56", "45", "60"]] }));
	}

	[Theory]
	[InlineData("gauge", "101")]
	[InlineData("pie", "-1")]
	[InlineData("status", "3")]
	[InlineData("heatmap", "-1")]
	public void Invalid_values_are_not_presented_as_valid(string type, string value)
	{
		var query = new ProjectQueryResult(["category", "value"], [["Alpha", value]], 0, false);

		Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Chart", "SELECT 1", type, query));
	}
}
