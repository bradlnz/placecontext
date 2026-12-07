namespace PlaceContext.Host.Components.Models;

public sealed record DashboardActivityEntry(Guid RunId, string Name, string Status, DateTimeOffset StartedAt,
	string Route, string LinkLabel, string? ReviewType = null, string? Question = null, DateTimeOffset? DueAt = null);
