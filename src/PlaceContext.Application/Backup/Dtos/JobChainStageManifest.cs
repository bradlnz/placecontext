namespace PlaceContext.Application.Dtos;

/// <summary>Version-2 staged chain shape. Null preserves version-1 flat-manifest compatibility.</summary>
public sealed record JobChainStageManifest(
    IReadOnlyList<Guid> JobIds,
    ChainGateManifest? Gate = null,
    ChainActionManifest? Action = null,
    IReadOnlyList<JobChainStageManifest>? ElseBranch = null,
    PlaceContext.Domain.ValueObjects.StepExecutionPolicy? ExecutionPolicy = null,
    PlaceContext.Domain.ValueObjects.ChainStageRouting? Routing = null);
