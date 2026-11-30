using PlaceContext.Domain.Entities;

namespace PlaceContext.Domain.Repositories;

public sealed record ChainRunPollSnapshot(Guid Id, string? Revision, ChainRun? Run);
