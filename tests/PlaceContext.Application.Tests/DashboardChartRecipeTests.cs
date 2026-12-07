using PlaceContext.Application.Features;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.Tests;

public sealed class DashboardChartRecipeTests
{
	[Theory]
	[InlineData("character varying(20)", "pie", "gauge")]
	[InlineData("boolean", "donut", "histogram")]
	[InlineData("numeric(12,2)", "histogram", "pie")]
	[InlineData("timestamp(3) with time zone", "line", "pie")]
	[InlineData("date", "heatmap", "pie")]
	[InlineData("text", "heatmap", "line")]
	[InlineData("numeric", "histogram", "heatmap")]
	public void View_choices_follow_the_column_type(string type, string allowed, string inapplicable)
	{
		var column = new ProjectColumnInfo("value", type, true, false);
		var table = new ProjectTableSchema("sample", [column]);

		Assert.Contains(allowed, DashboardChartRecipes.CompatibleViews(column));
		Assert.DoesNotContain(inapplicable, DashboardChartRecipes.CompatibleViews(column));
		Assert.Null(DashboardChartRecipes.Create(table, "Sample", "value", inapplicable));
		Assert.Null(DashboardChartRecipes.Create(table, "Sample", "not-a-column", allowed));
	}

	[Fact]
	public void A_category_recipe_quotes_identifiers_and_caps_results()
	{
		var table = new ProjectTableSchema("order \"inbox", [new("order\"status", "text", true, false)]);
		var recipe = DashboardChartRecipes.Create(table, "Orders", "order\"status", "pie");

		Assert.NotNull(recipe);
		Assert.Equal("pie", recipe.Type);
		Assert.Contains(""" "order""status"::text AS chart_label""", recipe.Sql);
		Assert.Contains("""FROM "order ""inbox" WHERE "order""status" IS NOT NULL""", recipe.Sql);
		Assert.EndsWith("LIMIT 12", recipe.Sql);
	}

	[Fact]
	public void Numeric_looking_category_values_remain_labels_in_a_pie()
	{
		var result = new ProjectQueryResult(["chart_label", "records"], [["12", "40"], ["1", "10"]], 0, false);
		var spec = ChartSpec.TryParse(SqlChartDefinition.Build("Categories", "SELECT 1", "pie", result));

		Assert.NotNull(spec);
		Assert.Equal(new[] { "12", "1" }, spec.Labels);
		Assert.Equal(new[] { 40d, 10d }, Assert.Single(spec.Series).Values);
	}

	[Theory]
	[InlineData("time-bars")]
	[InlineData("heatmap")]
	public void A_timestamp_recipe_buckets_in_UTC_then_keeps_only_recent_days(string chartType)
	{
		var table = new ProjectTableSchema("events", [new("Recorded", "timestamp(3) with time zone", true, false)]);
		var recipe = DashboardChartRecipes.Create(table, "Events", "Recorded", chartType);

		Assert.NotNull(recipe);
		Assert.Equal(chartType, recipe.Type);
		Assert.Contains("\"Recorded\" AT TIME ZONE 'UTC'", recipe.Sql);
		Assert.Contains($"ORDER BY bucket DESC LIMIT {ChartSpec.MaxLabels}", recipe.Sql);
		Assert.EndsWith("ORDER BY bucket", recipe.Sql);
	}

	[Theory]
	[InlineData("date", "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z", "records per day")]
	[InlineData("text", "10", "20", "top 12 values")]
	public void Heatmap_recipe_builds_a_saved_chart_with_labelled_record_counts(
		string columnType, string firstLabel, string secondLabel, string titleSuffix)
	{
		var table = new ProjectTableSchema("events", [new("bucket", columnType, true, false)]);
		var recipe = DashboardChartRecipes.Create(table, "Events", "bucket", "heatmap");
		Assert.NotNull(recipe);
		Assert.EndsWith(titleSuffix, recipe.Title);
		var result = new ProjectQueryResult(["chart_label", "records"], [[firstLabel, "4"], [secondLabel, "2"]], 0, false);

		var spec = ChartSpec.TryParse(SqlChartDefinition.Build(recipe.Title, recipe.Sql, recipe.Type, result));

		Assert.NotNull(spec);
		Assert.Equal("heatmap", spec.Type);
		Assert.Equal(new[] { firstLabel, secondLabel }, spec.Labels);
		Assert.Equal(new[] { 4d, 2d }, Assert.Single(spec.Series).Values);
	}

	[Theory]
	[InlineData("text")]
	[InlineData("bigint")]
	[InlineData("timestamp with time zone")]
	[InlineData("jsonb")]
	public void Count_returns_a_stat_of_non_null_field_values(string type)
	{
		var table = new ProjectTableSchema("order items", [new("""order"id""", type, true, false)]);
		var recipe = DashboardChartRecipes.Create(table, "Orders", """order"id""", DashboardChartRecipes.CountKey);
		Assert.NotNull(recipe);
		Assert.Equal("number", recipe.Type);
		Assert.Equal("""SELECT count("order""id") AS records FROM "order items" """.TrimEnd(), recipe.Sql);
	}

	[Fact]
	public void Gauge_returns_an_editable_scale_and_bands_for_a_non_negative_total()
	{
		var table = new ProjectTableSchema("orders", [new("quantity", "bigint", true, false)]);
		var recipe = DashboardChartRecipes.Create(table, "Orders", "quantity", "gauge");
		Assert.NotNull(recipe);
		Assert.Equal("gauge", recipe.Type);
		Assert.Contains("""sum("quantity")::numeric""", recipe.Sql);
		Assert.Contains("WHERE total >= 0", recipe.Sql);
		Assert.Contains("gauge_max * 0.70 AS warning_at", recipe.Sql);
		Assert.Contains("gauge_max * 0.90 AS critical_at", recipe.Sql);
	}

}
