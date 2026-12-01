using System.Text.Json;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.CodeSync;

public sealed record QuerySdkDataCommand(Guid ProjectId, Guid Id, Guid Lease, string QueryName,
	IReadOnlyDictionary<string, JsonElement>? Parameters) : ICommand<ProjectQueryResult>, IRequiresPermission
{
	public string RequiredPermission => Permission.DataRead;
}
