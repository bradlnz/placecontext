using PlaceContext.Application.Features;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Tests;

public sealed class SqlChartDefinitionTests
{
	[Fact]
	public void Rejects_truncated_query_instead_of_plotting_partial_results()
	{
		var result = new ProjectQueryResult(["day", "total"], [["Monday", "0"]], 0, true);

		var error = Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Orders", "SELECT 1", "bar", result));

		Assert.Contains("truncated", error.Message);
	}

	[Fact]
	public void Rejects_more_categories_than_the_renderer_can_show()
	{
		var rows = Enumerable.Range(1, ChartSpec.MaxLabels + 1)
			.Select(i => (IReadOnlyList<string?>)[$"Day {i}", "0"]).ToList();
		var result = new ProjectQueryResult(["day", "total"], rows, 0, false);

		var error = Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Orders", "SELECT 1", "bar", result));

		Assert.Contains($"at most {ChartSpec.MaxLabels}", error.Message);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("unknown")]
	[InlineData("NaN")]
	public void Does_not_substitute_zero_for_an_incomplete_numeric_value(string? missing)
	{
		var result = new ProjectQueryResult(["day", "total"],
			[["Mon", "0"], ["Tue", "1"], ["Wed", "2"], ["Thu", "3"], ["Fri", missing]], 0, false);

		var error = Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Orders", "SELECT 1", "bar", result));

		Assert.Contains("missing or invalid", error.Message);
	}

	[Fact]
	public void Preserves_a_real_zero()
	{
		var result = new ProjectQueryResult(["day", "total"], [["Monday", "0"]], 0, false);

		var chart = ChartSpec.TryParse(SqlChartDefinition.Build("Orders", "SELECT 1", "bar", result));

		Assert.Equal(0d, Assert.Single(Assert.Single(chart!.Series).Values));
	}
}
