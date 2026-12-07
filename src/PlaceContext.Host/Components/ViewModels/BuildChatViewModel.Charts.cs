using PlaceContext.Application.Build;
using PlaceContext.Application.Features;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.ProjectData;
using PlaceContext.Host.Components.Models;
using System.Text.Json;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class BuildChatViewModel
{
	public const int DashboardChartPageSize = 15;
	private int _loadedDashboardChartLimit = DashboardChartPageSize;
	private HashSet<string> LoadedDashboardChartKeys => DisplayedTiles.OrderedTiles()
		.Where(DisplayedTiles.IsChartKey).Take(_loadedDashboardChartLimit).ToHashSet();

	public int DashboardChartCount => DisplayedTiles.OrderedTiles().Count(DisplayedTiles.IsChartKey);
	public int LoadedDashboardChartCount => Math.Min(_loadedDashboardChartLimit, DashboardChartCount);
	public bool HasMoreDashboardCharts => LoadedDashboardChartCount < DashboardChartCount;
	public string DashboardChartPage => $"{_chartVersion}:{_loadedDashboardChartLimit}";
	public bool CanLoadMoreDashboardCharts => HasMoreDashboardCharts && !Loading && !ChatOpen && !WorkspaceOpen
		&& !ChartsRefreshing && !ChartQuerySaving && !AgentLoading && !AgentOpen;

	[Microsoft.JSInterop.JSInvokable]
	public async Task LoadMoreDashboardChartsAsync(string page)
	{
		if (_disposed || !CanLoadMoreDashboardCharts || page != DashboardChartPage)
			return;

		_loadedDashboardChartLimit += DashboardChartPageSize;
		await RefreshDashboardChartsAsync(onlyMissing: true);
	}

	public DashboardLayout DisplayedTiles => Tiles;
	public bool CanUseSqlCharts { get; private set; }
	public bool CreatingDashboardChart { get; private set; }
	public string ChartTitleDraft { get; set; } = "";
	public string ChartViewDraft { get; set; } = "line";

    public sealed record DashboardChartResult(ChartSpec? Spec, DateTimeOffset? UpdatedAt, string? Error = null);
    public Dictionary<Guid, DashboardChartResult> DashboardChartResults { get; } = [];
    public bool ChartsRefreshing { get; private set; }
    public Guid? ExpandedDashboardChartId { get; private set; }
    private int _chartVersion;
    public DashboardChart? EditingChart { get; private set; }
    public string ChartSqlDraft { get; private set; } = "";
    public string? ChartQueryError { get; private set; }
    public bool ChartQuerySaving { get; private set; }
    public IReadOnlyList<ProjectTableSchema> ChartQueryTables { get; private set; } = [];

	public bool CanAddDashboardChart => CanUseSqlCharts && !Locked && !AgentLoading && !ChartQuerySaving
		&& Tiles.Charts.Count < DashboardLayout.MaxCharts;
	private IReadOnlyList<DashboardChartSource> _chartSources = [];

	public async Task<IReadOnlyList<DashboardChartSource>> LoadDashboardChartSourcesAsync(CancellationToken ct)
	{
		_chartSources = [];
		var version = _chartVersion;
		var projectId = Conversation.ProjectId;
		if (!CanAddDashboardChart || !await CanReadDashboardChartDataAsync(ct))
			return [];

		var schemas = await service.ListProjectTableSchemasAsync(projectId, ct);
		var entities = await service.ListDataEntitiesAsync(projectId, ct);
		if (_disposed || version != _chartVersion || ct.IsCancellationRequested)
			return [];

		var byTable = schemas.ToDictionary(schema => schema.Name, StringComparer.Ordinal);
		var entitySources = entities.Where(entity => byTable.ContainsKey(entity.TableName))
			.OrderBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
			.Select(entity => new DashboardChartSource($"entity:{entity.Id:N}", entity.Name, byTable[entity.TableName], true))
			.ToArray();
		var mappedTables = entitySources.Select(source => source.Schema.Name).ToHashSet(StringComparer.Ordinal);
		var tableSources = schemas.Where(schema => !mappedTables.Contains(schema.Name))
			.OrderBy(schema => schema.Name, StringComparer.OrdinalIgnoreCase)
			.Select(schema => new DashboardChartSource($"table:{schema.Name}", schema.Name, schema, false));
		_chartSources = [.. entitySources, .. tableSources];
		return _chartSources;
	}

	private async Task<bool> CanReadDashboardChartDataAsync(CancellationToken ct = default) =>
		await permissions.HasAsync(Permission.ProjectsView, ct) && await permissions.HasAsync(Permission.DataRead, ct);

	public async Task UseDashboardChartRecipeAsync(string sourceKey, string fieldName, string chartType)
	{
		if (!CanAddDashboardChart)
			return;

		var version = _chartVersion;
		if (!await CanReadDashboardChartDataAsync() || version != _chartVersion || _disposed)
			return;
		var source = _chartSources.FirstOrDefault(source => source.Key == sourceKey);
		if (source is null || DashboardChartRecipes.Create(source.Schema, source.DisplayName, fieldName, chartType) is not { } recipe)
			return;

		var chart = new DashboardChart(ChartDefinition("New chart", recipe.Type).ToJson(), "Tenant SQL");
		await OpenChartQueryAsync(chart, creating: true, recipe.Title[..Math.Min(recipe.Title.Length, 200)], recipe.Sql);
	}

	public Task NewDashboardChartAsync()
	{
		if (!CanAddDashboardChart)
			return Task.CompletedTask;

		var chart = new DashboardChart(ChartDefinition("New chart").ToJson(), "Tenant SQL");
		return OpenChartQueryAsync(chart, creating: true);
	}

	public Task EditChartQueryAsync(DashboardChart chart)
		=> Locked || AgentLoading || ChartQuerySaving || !Tiles.Charts.Contains(chart)
			? Task.CompletedTask : OpenChartQueryAsync(chart, creating: false);

	private async Task OpenChartQueryAsync(DashboardChart chart, bool creating, string initialTitle = "", string? initialSql = null)
	{
		EditingChart = chart;
		CreatingDashboardChart = creating;
		var definition = ChartSpec.TryParse(chart.ChartJson);
		ChartTitleDraft = creating ? initialTitle : definition?.Title ?? "Chart";
		ChartViewDraft = definition?.Type ?? "line";
		ChartSqlDraft = initialSql ?? chart.Sql ?? "";
        ChartQueryError = null;
        ChartQueryTables = [];
        var projectId = Conversation.ProjectId;
        try
        {
            if (!await CanReadDashboardChartDataAsync())
                throw new UnauthorizedAccessException();
            var tables = await service.ListProjectTableSchemasAsync(projectId);
            if (Conversation.ProjectId == projectId && EditingChart == chart) ChartQueryTables = tables;
        }
        catch (Exception)
        {
            if (Conversation.ProjectId == projectId && EditingChart == chart)
                ChartQueryError = "Could not load the project's table schema. Check data access before saving.";
        }
    }

    public void CloseChartQuery()
    {
        if (!ChartQuerySaving) EditingChart = null;
    }

    public async Task SaveChartQueryAsync(string sql)
    {
        if (Locked || AgentLoading || ChartQuerySaving || EditingChart is not { } chart) return;
        ChartQuerySaving = true;
        ChartQueryError = null;
        ChartSqlDraft = sql;
        var projectId = Conversation.ProjectId;
        var version = _chartVersion;
        try
        {
            if (string.IsNullOrWhiteSpace(sql)) throw new ArgumentException("Enter a read-only SELECT query.");
			var title = ChartTitleDraft.Trim();
			if (title.Length is < 1 or > 200) throw new ArgumentException("Enter a title of up to 200 characters.");
			var creating = CreatingDashboardChart;
			var view = ChartViewDraft;
			var spec = await DashboardChartData.ReadAsync(service, permissions, projectId, title, view, sql);
            if (version != _chartVersion) return;
            var saved = JsonSerializer.Deserialize<DashboardSettings>(JsonSerializer.Serialize(Dashboard))!;
			var layout = saved.ForAgent(Conversation.AgentId);
			var charts = layout.Charts;
			var index = charts.FindIndex(c => c.Id == chart.Id);
			var updated = chart with { Sql = sql, Live = true, Source = "Tenant SQL",
				ChartJson = ChartDefinition(title, view).ToJson() };
			if (creating)
			{
				if (charts.Count >= DashboardLayout.MaxCharts)
					throw new InvalidOperationException($"This dashboard already has {DashboardLayout.MaxCharts} charts.");
				charts.Add(updated);
				if (view == "number" || (view == "line" && spec?.SingleValue is not null))
					layout.TileSizes[updated.Id.ToString()] = "square";
			}
			else
			{
				if (index < 0) throw new InvalidOperationException("This chart was removed. Close the editor and reload the dashboard.");
				charts[index] = updated;
			}
            await SaveDashboardAsync(saved);
            if (version != _chartVersion) return;
            if (!Tiles.Charts.Contains(updated)) throw new InvalidOperationException(Error ?? "Could not save the chart query.");
            DashboardChartResults[chart.Id] = new(spec, DateTimeOffset.UtcNow);
            if (ExpandedDashboardChartId == chart.Id && spec is not null) PreviewChart = new(spec, updated.Source, true, sql);
            EditingChart = null;
        }
        catch (Exception ex)
        {
            if (version == _chartVersion) ChartQueryError = ex.Message;
        }
        finally
        {
            if (version == _chartVersion)
            {
                ChartQuerySaving = false;
                NotifyStateChanged();
            }
        }
    }

    private void ResetDashboardCharts()
    {
        ++_chartVersion;
		_chartSources = [];
		_loadedDashboardChartLimit = DashboardChartPageSize;
        ChartsRefreshing = false;
        DashboardChartResults.Clear();
		CanUseSqlCharts = false;
        EditingChart = null;
        ChartQuerySaving = false;
    }

    public void OpenDashboardChart(DashboardChart chart)
    {
        if (DashboardChartResults.GetValueOrDefault(chart.Id)?.Spec is not { } spec) return;
        OpenChart(new(spec, chart.Source, chart.Live, chart.Sql));
        ExpandedDashboardChartId = chart.Id;
    }

    public async Task RefreshDashboardChartsAsync(CancellationToken ct = default, bool onlyMissing = false)
    {
        if (ChartsRefreshing || ChartQuerySaving) return;
        ChartsRefreshing = true;
        var version = _chartVersion;
        var projectId = Conversation.ProjectId;
        try
        {
			var allowed = await permissions.HasAsync(Permission.ProjectsView, ct)
				&& await permissions.HasAsync(Permission.DataRead, ct);
			if (version != _chartVersion || ct.IsCancellationRequested) return;
			CanUseSqlCharts = allowed;
			var loaded = LoadedDashboardChartKeys;
			foreach (var id in DashboardChartResults.Keys.Where(id => !loaded.Contains(id.ToString())).ToArray())
				DashboardChartResults.Remove(id);
			var visibleCharts = DisplayedTiles.Charts
				.Where(chart => loaded.Contains(chart.Id.ToString()) && (!onlyMissing || !allowed || !DashboardChartResults.ContainsKey(chart.Id)))
				.ToArray();
			NotifyStateChanged();
            foreach (var chart in visibleCharts)
            {
                ct.ThrowIfCancellationRequested();
                DashboardChartResult result;
                try
                {
					if (!allowed) throw new UnauthorizedAccessException();
					if (string.IsNullOrWhiteSpace(chart.Sql))
					{
						DashboardChartResults[chart.Id] = new(null, null, "Add a query to show this chart.");
						continue;
					}
                    var definition = ChartSpec.TryParse(chart.ChartJson)!;
                    var spec = await DashboardChartData.ReadAsync(service, permissions, projectId,
                        definition.Title ?? "Chart", definition.Type, chart.Sql, ct);
                    result = new(spec, DateTimeOffset.UtcNow);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    result = new(null, null, "Chart unavailable. Check data access and the saved query.");
                }
                if (version != _chartVersion || ct.IsCancellationRequested) return;
                if (!DisplayedTiles.Charts.Contains(chart) || !LoadedDashboardChartKeys.Contains(chart.Id.ToString())) continue;
                DashboardChartResults[chart.Id] = result;
				if (ExpandedDashboardChartId == chart.Id)
				{
					if (result.Spec is { } current) PreviewChart = new(current, chart.Source, chart.Live, chart.Sql);
					else CloseWorkspace();
				}
                NotifyStateChanged();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (version == _chartVersion)
            {
                ChartsRefreshing = false;
                NotifyStateChanged();
            }
        }
    }

	private static ChartSpec ChartDefinition(string title, string type = "line") => new(type, title, ["Value"], [new("Value", [0])]);
}
