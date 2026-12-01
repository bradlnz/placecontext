using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Domain.Repositories;

namespace PlaceContext.Application.Features;

public sealed class PollChainRunsHandler(IChainRunRepository runs)
    : IQueryHandler<PollChainRunsQuery, IReadOnlyList<ChainRunPollView>>
{
    public async Task<IReadOnlyList<ChainRunPollView>> HandleAsync(PollChainRunsQuery query, CancellationToken ct = default)
        => (await runs.PollForChainAsync(query.ChainId, query.Take, query.KnownRevisions, ct))
            .Select(item => new ChainRunPollView(item.Id, item.Revision,
                item.Run is null ? null : ChainRunMapper.ToView(item.Run))).ToArray();
}
