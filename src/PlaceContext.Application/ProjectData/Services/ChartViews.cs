using System.Globalization;

namespace PlaceContext.Application.Features;

/// <summary>Dashboard visualizations and the SQL result shapes they accept.</summary>
public static class ChartViews
{
	public static IReadOnlyList<(string Key, string Label)> All { get; } = Array.AsReadOnly(new[]
	{
		("line", "Line"), ("area", "Area"), ("time-bars", "Time bars"), ("bar", "Bars"),
		("stacked", "Stacked bars"), ("histogram", "Histogram"), ("heatmap", "Heatmap"),
		("pie", "Pie"), ("donut", "Donut"), ("number", "Stat"), ("gauge", "Gauge"),
		("bar-gauge", "Bar gauge"), ("timeline", "State timeline"), ("status", "Status history"),
		("trend", "Trend"), ("xy", "XY scatter"), ("candlestick", "Candlestick"), ("table", "Table"),
	});

	public static bool IsKnown(string type) => All.Any(view => view.Key == type);

	public static string QueryShape(string type) => type switch
	{
		"number" => "Return one numeric value. Add warning_at and critical_at columns for status colours.",
		"gauge" => "Return a percentage, or a count with a gauge_max column. Optionally add warning_at and critical_at.",
		"bar-gauge" => "Return labels and one percentage per label (0–100).",
		"pie" or "donut" => "Return labels and one non-negative value per label.",
		"heatmap" or "stacked" => "Return labels and one or more non-negative numeric series.",
		"histogram" => "Return one numeric column of raw samples.",
		"timeline" or "status" => "Return ordered time buckets with state values: 0 down, 1 degraded, 2 healthy.",
		"trend" or "xy" => "Return numeric X in the first column, then one or more numeric Y columns. Order by X for Trend.",
		"candlestick" => "Return labels followed by open, high, low, close, in that order.",
		_ => "Return labels and numeric values. For a time axis, use ordered ISO 8601 timestamps with offsets.",
	};

	public static bool Accepts(string type, ChartSpec spec)
	{
		var values = spec.Series.SelectMany(series => series.Values);
		return type switch
		{
			"number" => spec.SingleValue is not null,
			"gauge" => spec.SingleValue is >= 0 && (spec.Indicators?.GaugeMax is not null
				|| (spec.SingleValue <= 100 && spec.Indicators?.CriticalAt is not > 100)),
			"bar-gauge" => spec.Series.Count == 1 && values.All(value => value is >= 0 and <= 100),
			"pie" or "donut" or "heatmap" or "stacked" => values.All(value => value >= 0)
				&& (type is not ("pie" or "donut") || spec.Series.Count == 1),
			"histogram" => spec.Series.Count == 1,
			"timeline" or "status" => values.All(value => value is 0 or 1 or 2),
			"trend" or "xy" => spec.Labels.All(label => double.TryParse(label, NumberStyles.Float,
				CultureInfo.InvariantCulture, out var x) && double.IsFinite(x)),
			"candlestick" => spec.Series.Count == 4
				&& spec.Series.Select(series => series.Name.ToLowerInvariant()).SequenceEqual(new[] { "open", "high", "low", "close" })
				&& Enumerable.Range(0, spec.Labels.Count).All(i =>
					spec.Series[2].Values[i] <= Math.Min(spec.Series[0].Values[i], spec.Series[3].Values[i])
					&& spec.Series[1].Values[i] >= Math.Max(spec.Series[0].Values[i], spec.Series[3].Values[i])),
			_ => IsKnown(type),
		};
	}
}
