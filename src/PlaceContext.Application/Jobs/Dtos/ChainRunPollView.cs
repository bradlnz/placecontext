namespace PlaceContext.Application.Dtos;

/// <summary>A null Run means the caller's snapshot is still current for this revision.</summary>
public sealed record ChainRunPollView(Guid Id, string? Revision, ChainRunView? Run);
