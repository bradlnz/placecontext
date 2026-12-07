using System.Text.RegularExpressions;
using PlaceContext.Application.Features;

namespace PlaceContext.Application.ProjectData;

/// <summary>Starter queries from trusted schema metadata, never from an inferred or free-text identifier.</summary>
public static class DashboardChartRecipes
{
	public const string CountKey = "count";
	private static readonly IReadOnlyList<string> CategoricalViews = Array.AsReadOnly(new[] { "bar", "pie", "donut", "heatmap", CountKey, "table" });
	private static readonly IReadOnlyList<string> NumericViews = Array.AsReadOnly(new[] { "number", CountKey, "gauge", "histogram", "table" });
	private static readonly IReadOnlyList<string> TemporalViews = Array.AsReadOnly(new[] { "line", "time-bars", "area", "heatmap", CountKey, "table" });

	private static readonly IReadOnlyList<string> CountOnly = Array.AsReadOnly(new[] { CountKey });

	public static IReadOnlyList<string> CompatibleViews(ProjectColumnInfo column) => NormalizedType(column.Type) switch
	{
		"text" or "character" or "character varying" or "char" or "varchar" or "citext" or "boolean" or "bool" or "uuid"
			=> CategoricalViews,
		"smallint" or "integer" or "bigint" or "int2" or "int4" or "int8" or "numeric" or "decimal"
			or "real" or "double precision" or "float4" or "float8" => NumericViews,
		"date" or "timestamp" or "timestamp without time zone" or "timestamp with time zone" or "timestamptz" => TemporalViews,
		_ => CountOnly,
	};

	public static DashboardChartRecipe? Create(ProjectTableSchema table, string sourceName, string fieldName, string type)
	{
		var field = table.Columns.FirstOrDefault(column => column.Name.Equals(fieldName, StringComparison.Ordinal));
		if (field is null)
			return null;

		var views = CompatibleViews(field);
		if (!views.Contains(type))
			return null;

		var relation = PostgreSqlIdentifier.Quote(table.Name);
		var column = PostgreSqlIdentifier.Quote(field.Name);
		var title = $"{sourceName} · {field.Name}";

		if (type == CountKey)
		{
			return new($"{title} · count", "number",
				$"""SELECT count({column}) AS records FROM {relation}""");
		}

		if (type == "gauge")
		{
			return new($"{title} · total", type,
				$"""
				WITH summary AS (
				    SELECT coalesce(sum({column})::numeric, 0) AS total FROM {relation}
				), gauge AS (
				    SELECT total, greatest(100, ceil(total / 100) * 100) AS gauge_max
				    FROM summary WHERE total >= 0
				)
				SELECT total, gauge_max * 0.70 AS warning_at, gauge_max * 0.90 AS critical_at, gauge_max
				FROM gauge
				""");
		}

		if (views == CategoricalViews)
		{
			return new($"{title} · top 12 values", type,
				$"""
				SELECT {column}::text AS chart_label, count(*) AS records
				FROM {relation} WHERE {column} IS NOT NULL
				GROUP BY 1 ORDER BY records DESC, chart_label LIMIT 12
				""");
		}

		if (views == TemporalViews)
		{
			var bucketColumn = NormalizedType(field.Type) is "timestamp with time zone" or "timestamptz"
				? $"{column} AT TIME ZONE 'UTC'" : column;
			return new($"{title} · records per day", type,
				$"""
				SELECT to_char(bucket, 'YYYY-MM-DD"T"HH24:MI:SS"Z"') AS chart_label, records
				FROM (
				    SELECT date_trunc('day', ({bucketColumn})::timestamp) AS bucket, count(*) AS records
				    FROM {relation} WHERE {column} IS NOT NULL
				    GROUP BY 1 ORDER BY bucket DESC LIMIT {ChartSpec.MaxLabels}
				) AS recent_days
				ORDER BY bucket
				""");
		}

		return type == "number"
			? new($"{title} · average", type,
				$"""
				SELECT avg({column}) AS average FROM {relation}
				WHERE {column} IS NOT NULL HAVING count(*) > 0
				""")
			: new($"{title} · sample", type,
				$"""
				SELECT {column} AS value FROM {relation}
				WHERE {column} IS NOT NULL LIMIT {ChartSpec.MaxLabels}
				""");
	}

	private static string NormalizedType(string value) =>
		Regex.Replace(value.Trim().ToLowerInvariant(), @"\(\d+(?:,\s*\d+)?\)", "");
}
