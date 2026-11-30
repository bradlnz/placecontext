using System.Text.Json;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Access;

namespace PlaceContext.Application.CodeSync;
public sealed record InvokeCodePathCommand(Guid ProjectId, string Package, string Path, JsonElement Input) : ICommand<CodeRunReference>, IRequiresPermission
{
    public string RequiredPermission => Access.Models.Permission.JobsRun;
}
