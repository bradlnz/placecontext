using System.Text.Json;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;

namespace PlaceContext.Application.CodeSync;
public sealed record SdkWorkerCommand(Guid ProjectId, string Action, string? Package = null, Guid Id = default, Guid Lease = default, JsonElement Output = default, string? Error = null) : ICommand<SdkWorkerReply>, IRequiresPermission
{
    public string RequiredPermission => Permission.JobsRun;
}
