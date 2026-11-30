using PlaceContext.Application.Cqrs;

namespace PlaceContext.Application.CodeSync;
public sealed record SyncCodeCommand(Guid ProjectId, CodeManifest Manifest, bool Overwrite = false) : ICommand<CodeSyncResult>;
