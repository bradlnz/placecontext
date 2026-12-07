using PlaceContext.Application.Features;

namespace PlaceContext.Host.Components.Models;

/// <summary>Fixed, non-project data used to demonstrate the real chart renderer in the picker.</summary>
internal static class DashboardChartExamples
{
	private static readonly string[] Time = ["08:00", "09:00", "10:00", "11:00", "12:00", "13:00"];
	private static readonly string[] Services = ["Edge", "API", "Web"];
	private static readonly string[] Requests = ["120", "220", "340", "490", "620", "840"];
	private static readonly IReadOnlyDictionary<string, ChartSpec> Examples = ChartViews.All.ToDictionary(
		view => view.Key, view => Create(view.Key, view.Label));

	public static ChartSpec For(string type) => Examples[type];

	private static ChartSpec Create(string type, string title) => type switch
	{
		"number" => new(type, title, ["Today"], [new("Requests", [1842])]),
		"gauge" => new ChartSpec(type, title, ["Today"], [new("Errors", [72])])
		{
			Indicators = new(45, 90, 120)
		},
		"pie" or "donut" => new(type, title, Services, [new("Requests", [54, 31, 15])]),
		"bar" or "table" => new(type, title, Services, [new("Requests", [540, 310, 410])]),
		"bar-gauge" => new(type, title, Services, [new("Utilization", [67, 44, 81])]),
		"heatmap" => new(type, title, Time, [new("Edge", [0, 2, 9, 19, 22, 6]), new("API", [0, 4, 12, 15, 4, 1]),
			new("Web", [1, 0, 4, 9, 12, 4])]),
		"timeline" or "status" => new(type, title, Time, [new("Edge", [2, 2, 1, 0, 2, 2]), new("API", [2, 2, 2, 1, 2, 2])]),
		"trend" or "xy" => new(type, title, Requests, [new("Latency", [23, 18, 37, 29, 54, 62])]),
		"candlestick" => new(type, title, Time, [new("open", [22, 35, 26, 51, 49, 59]),
			new("high", [39, 42, 56, 59, 65, 72]), new("low", [18, 21, 22, 40, 44, 54]), new("close", [35, 26, 51, 49, 59, 65])]),
		"stacked" => new(type, title, Time, [new("Edge", [42, 65, 37, 88, 98, 72]), new("API", [30, 12, 21, 28, 41, 39])]),
		"histogram" => new(type, title, Time, [new("Latency", [22, 24, 25, 32, 38, 65])]),
		_ => new(type, title, Time, [new("Requests", [125, 215, 162, 315, 266, 420])]),
	};
}
