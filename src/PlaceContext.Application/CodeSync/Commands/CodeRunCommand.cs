using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Access;

namespace PlaceContext.Application.CodeSync;
public sealed record CodeRunCommand(Guid ProjectId, string Action, CodeRunReference Run) : ICommand<CodeRunReference>, IRequiresPermission
{
    public string RequiredPermission => Access.Models.Permission.JobsRun;
}
