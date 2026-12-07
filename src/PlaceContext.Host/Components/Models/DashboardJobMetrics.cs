namespace PlaceContext.Host.Components.Models;

public sealed record DashboardJobMetrics(int Running, int Queued, int Succeeded, int Failed, DateTimeOffset UpdatedAt)
{
	public long OutcomeCount => (long)Succeeded + Failed;
}
