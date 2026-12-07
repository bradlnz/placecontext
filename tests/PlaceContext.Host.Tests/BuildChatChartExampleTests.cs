using PlaceContext.Application.Features;
using PlaceContext.Host.Components.Models;

namespace PlaceContext.Host.Tests;

public sealed class BuildChatChartExampleTests
{
	[Fact]
	public void Every_picker_example_satisfies_the_saved_charts_renderer_contract()
	{
		foreach (var (type, label) in ChartViews.All)
		{
			var sample = DashboardChartExamples.For(type);
			var parsed = ChartSpec.TryParse(sample.ToJson());
			Assert.NotNull(parsed);
			Assert.Equal(type, parsed.Type);
			Assert.Equal(label, parsed.Title);
			Assert.True(ChartViews.Accepts(type, parsed), label);
		}
	}

	[Fact]
	public void Gauge_example_shows_the_live_count_gauge_thresholds()
	{
		var gauge = DashboardChartExamples.For("gauge");
		Assert.Equal(72, gauge.SingleValue);
		Assert.Equal(120, gauge.Indicators?.GaugeMax);
		Assert.Equal("Warning", gauge.IndicatorLevel);
	}
}
