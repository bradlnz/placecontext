using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;

namespace PlaceContext.Application.CodeSync;
public sealed class SyncCodeHandler(ICodeSyncStore store, IPermissionService permissions) : ICommandHandler<SyncCodeCommand, CodeSyncResult>
{
    public async Task<CodeSyncResult> HandleAsync(SyncCodeCommand command, CancellationToken ct = default)
    {
        foreach (var permission in new[]
        {
            Permission.ProjectsView,
            Permission.JobsEdit,
            Permission.ChainsManage
        }

        )
        {
            if (!await permissions.HasAsync(permission, ct))
            {
                throw new UnauthorizedAccessException($"Missing permission '{permission}'.");
            }
        }

        CodeManifestMapping.Validate(command.Manifest);
        return await store.ApplyAsync(command.ProjectId, command.Manifest, command.Overwrite, ct);
    }
}
