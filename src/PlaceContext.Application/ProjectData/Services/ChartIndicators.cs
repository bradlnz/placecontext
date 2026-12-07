using System.Globalization;
using System.Text.Json.Serialization;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Features;

/// <summary>Optional result-defined limits for single-value SQL charts.</summary>
public sealed record ChartIndicators(
	[property: JsonPropertyName("warningAt")] double? WarningAt,
	[property: JsonPropertyName("criticalAt")] double? CriticalAt,
	[property: JsonPropertyName("gaugeMax")] double? GaugeMax)
{
	private static readonly string[] Columns = ["warning_at", "critical_at", "gauge_max"];

	public string? Level(double value) => WarningAt is null || CriticalAt is null ? null
		: value >= CriticalAt ? "Critical" : value >= WarningAt ? "Warning" : "Normal";

	public bool IsValid() =>
		(GaugeMax is null || double.IsFinite(GaugeMax.Value) && GaugeMax > 0)
		&& (WarningAt is null && CriticalAt is null
			|| WarningAt is >= 0 and < double.PositiveInfinity
			&& CriticalAt is > 0 and < double.PositiveInfinity
			&& WarningAt < CriticalAt
			&& (GaugeMax is null || CriticalAt <= GaugeMax));

	public static (ProjectQueryResult Data, ChartIndicators? Indicators) Extract(ProjectQueryResult result)
	{
		var dataColumns = new List<int>();
		var indicatorColumns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		for (var index = 0; index < result.Columns.Count; index++)
		{
			var column = result.Columns[index];
			if (!Columns.Contains(column, StringComparer.OrdinalIgnoreCase))
				dataColumns.Add(index);
			else if (!indicatorColumns.TryAdd(column, index))
				throw new InvalidOperationException($"Return only one {column} column.");
		}

		if (indicatorColumns.Count == 0)
			return (result, null);
		if (result.Rows.Count != 1 || dataColumns.Count != 1)
			throw new InvalidOperationException("Chart limits require one row and one numeric value, plus the limit columns.");

		var row = result.Rows[0];
		double? Read(string column)
		{
			if (!indicatorColumns.TryGetValue(column, out var index))
				return null;
			if (index >= row.Count || !double.TryParse(row[index], NumberStyles.Float,
					CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
				throw new InvalidOperationException($"{column} must be a finite number.");
			return value;
		}

		var limits = new ChartIndicators(Read("warning_at"), Read("critical_at"), Read("gauge_max"));
		if (!limits.IsValid())
			throw new InvalidOperationException("Use 0 ≤ warning_at < critical_at, and a positive gauge_max at least as large as critical_at if supplied.");

		var valueColumn = dataColumns[0];
		if (valueColumn >= row.Count || !double.TryParse(row[valueColumn], NumberStyles.Float,
				CultureInfo.InvariantCulture, out var count) || !double.IsFinite(count) || count < 0)
			throw new InvalidOperationException("A chart with limits requires a non-negative numeric value.");

		return (result with { Columns = [result.Columns[valueColumn]], Rows = [[row[valueColumn]]] }, limits);
	}
}
