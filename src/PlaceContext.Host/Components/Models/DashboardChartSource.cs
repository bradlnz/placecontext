using PlaceContext.Application.ProjectData;

namespace PlaceContext.Host.Components.Models;

public sealed record DashboardChartSource(string Key, string DisplayName, ProjectTableSchema Schema, bool IsEntity);
