using PlaceContext.Application.Dtos;

namespace PlaceContext.Host.Components.Models;

public sealed record DashboardActivityRows(
	IReadOnlyList<WorkflowActivityView>? Workflows, IReadOnlyList<DashboardJobActivityView>? Jobs);
