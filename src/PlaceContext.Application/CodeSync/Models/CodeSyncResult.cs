namespace PlaceContext.Application.CodeSync;
public sealed record CodeSyncResult(string Package, IReadOnlyList<CodeSyncItem> Items);
