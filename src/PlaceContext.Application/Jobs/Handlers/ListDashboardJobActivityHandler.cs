using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Jobs;
using PlaceContext.Application.Shared;

namespace PlaceContext.Application.Features;

public sealed class ListDashboardJobActivityHandler(IDashboardJobActivityReader reader, IPermissionService permissions, IClock clock)
	: IQueryHandler<ListDashboardJobActivityQuery, IReadOnlyList<DashboardJobActivityView>>
{
	public async Task<IReadOnlyList<DashboardJobActivityView>> HandleAsync(ListDashboardJobActivityQuery query, CancellationToken ct = default)
	{
		if (!await permissions.HasAsync(Permission.ProjectsView, ct)
			|| !await permissions.HasAsync(Permission.JobsView, ct))
		{
			return [];
		}

		var canApprove = await permissions.HasAsync(Permission.JobsManage, ct);
		return await reader.ListAsync(query.ProjectId, clock.UtcNow, canApprove, ct, Math.Clamp(query.Limit, 1, 25));
	}
}
