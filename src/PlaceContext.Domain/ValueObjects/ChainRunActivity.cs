namespace PlaceContext.Domain.ValueObjects;

/// <summary>Metadata for the dashboard; excludes execution evidence and step output.</summary>
public sealed record ChainRunActivity(Guid RunId, string WorkflowName, ChainRunStatus Status, DateTimeOffset StartedAt, string? InputRequestJson);
