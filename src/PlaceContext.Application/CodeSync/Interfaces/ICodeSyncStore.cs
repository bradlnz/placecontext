namespace PlaceContext.Application.CodeSync;
public interface ICodeSyncStore
{
    Task EnsureProjectAccessAsync(Guid projectId, CancellationToken ct);
    Task<Guid> ResolveAsync(Guid projectId, string package, string kind, string key, CancellationToken ct);
    Task CancelSubmissionAsync(Guid projectId, string kind, Guid trackingId, CancellationToken ct);
    Task<CodeSyncResult> ApplyAsync(Guid projectId, CodeManifest manifest, bool overwrite, CancellationToken ct);
}
