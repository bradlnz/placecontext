using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Application.Features;

public sealed record ListDashboardJobActivityQuery(Guid ProjectId, int Limit = 5)
	: IQuery<IReadOnlyList<DashboardJobActivityView>>, IRequiresPermission
{
	public string RequiredPermission => Permission.JobsView;
}
