using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Application.Features;

public sealed record ListWorkflowActivityQuery(Guid ProjectId, int Limit = 5) : IQuery<IReadOnlyList<WorkflowActivityView>>, IRequiresPermission
{
	public string RequiredPermission => Permission.ChainsManage;
}
