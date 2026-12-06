using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Dtos;

public sealed record WorkflowActivityView(Guid RunId, Guid? WorkflowId, string WorkflowName, ChainRunStatus Status, DateTimeOffset StartedAt, string? Question = null, DateTimeOffset? ResponseDeadline = null);
