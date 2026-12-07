using PlaceContext.Application.Dtos;

namespace PlaceContext.Application.Jobs;

public interface IDashboardJobActivityReader
{
	Task<IReadOnlyList<DashboardJobActivityView>> ListAsync(Guid projectId, DateTimeOffset now,
		bool includeApprovals, CancellationToken ct, int take = 5);
}
