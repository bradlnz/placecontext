using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Application.Features;

/// <summary>Returns the bounded list of recent run identities and details only for changed revisions.</summary>
public sealed record PollChainRunsQuery(
    Guid ChainId, IReadOnlyDictionary<Guid, string> KnownRevisions, int Take = 20)
    : IQuery<IReadOnlyList<ChainRunPollView>>;
