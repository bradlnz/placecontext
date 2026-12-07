using PlaceContext.Application.Features;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Tests;

public sealed class ChartIndicatorTests
{
	[Theory]
	[InlineData("0", "Normal")]
	[InlineData("10", "Warning")]
	[InlineData("25", "Critical")]
	[InlineData("250", "Critical")]
	public void A_count_gauge_keeps_the_number_and_status_at_threshold_boundaries(string value, string level)
	{
		var data = new ProjectQueryResult(["failures", "warning_at", "critical_at", "gauge_max"],
			[[value, "10", "25", "50"]], 0, false);
		var spec = ChartSpec.TryParse(SqlChartDefinition.Build("Failures", "SELECT 1", "gauge", data))!;

		Assert.Equal(level, spec.IndicatorLevel);
		Assert.Equal(double.Parse(value), spec.SingleValue);
		Assert.Equal("failures", Assert.Single(spec.Series).Name);
		Assert.Equal(50, spec.Indicators!.GaugeMax);
		Assert.True(ChartViews.Accepts("number", spec));
	}

	[Theory]
	[InlineData("10", "10", "50")]
	[InlineData("-1", "10", "50")]
	[InlineData("10", "20", "19")]
	[InlineData("10", "25", "Infinity")]
	[InlineData("10", null, "50")]
	public void Rejects_invalid_limits(string warning, string? critical, string max)
	{
		var data = new ProjectQueryResult(["failures", "warning_at", "critical_at", "gauge_max"],
			[["50", warning, critical, max]], 0, false);
		Assert.Throws<InvalidOperationException>(() => SqlChartDefinition.Build("Failures", "SELECT 1", "gauge", data));
	}

	[Fact]
	public void A_plain_count_does_not_get_an_arbitrary_status()
	{
		var data = new ProjectQueryResult(["orders"], [["42"]], 0, false);
		var spec = ChartSpec.TryParse(SqlChartDefinition.Build("Orders", "SELECT 1", "number", data))!;
		Assert.Null(spec.IndicatorLevel);
	}
}
