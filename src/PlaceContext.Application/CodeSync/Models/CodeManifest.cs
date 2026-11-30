namespace PlaceContext.Application.CodeSync;
public sealed record CodeManifest(int Version, string Package, IReadOnlyList<CodeJobDefinition> Jobs, IReadOnlyList<CodeWorkflowDefinition> Workflows);
