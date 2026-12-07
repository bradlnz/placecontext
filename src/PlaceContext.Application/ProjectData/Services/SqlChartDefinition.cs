using System.Text.Json.Nodes;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Features;

public static class SqlChartDefinition
{
    public static string Build(string name, string sql, string type, ProjectQueryResult result, bool sampled = false)
    {
		if (!sampled && result.Truncated)
		{
			throw new InvalidOperationException("The chart query was truncated. Aggregate or narrow the result in SQL.");
		}
		if (!sampled && result.Rows.Count > ChartSpec.MaxLabels)
		{
			throw new InvalidOperationException($"Return at most {ChartSpec.MaxLabels} categories. Aggregate or limit the result in SQL.");
		}

		if (type is "trend" or "xy" && result.Rows.Any(row => row.Count == 0 || string.IsNullOrWhiteSpace(row[0])))
		{
			throw new InvalidOperationException(ChartViews.QueryShape(type));
		}

		var (data, indicators) = !sampled && result.Rows.Count > 0 && (type is "number" or "gauge")
			? ChartIndicators.Extract(result) : (result, null);
		var spec = ChartSpec.FromSample(name, data, requireCompleteNumbers: !sampled,
			firstColumnIsLabel: type is "trend" or "xy" || data.Columns.FirstOrDefault() == "chart_label",
			maxSeries: type == "candlestick" ? 4 : 3);
        if (result.Rows.Count == 0)
        {
            spec = new ChartSpec(type, name, [], []);
        }
        if (spec is null)
        {
            throw new InvalidOperationException("Return a label column and a numeric value to chart.");
        }
		spec = spec with { Indicators = indicators };
		if (!sampled && result.Rows.Count > 0 && !ChartViews.Accepts(type, spec))
		{
			throw new InvalidOperationException(ChartViews.QueryShape(type));
		}
        var node = JsonNode.Parse(spec.ToJson())!;
        node["type"] = type;
        node["sql"] = sql;
        return node.ToJsonString();
    }
}
