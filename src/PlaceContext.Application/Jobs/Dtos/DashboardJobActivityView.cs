using PlaceContext.Domain.Entities;

namespace PlaceContext.Application.Dtos;

public sealed record DashboardJobActivityView(Guid RunId, Guid JobId, string JobName,
	JobRunStatus Status, DateTimeOffset StartedAt, DateTimeOffset? ApprovalDeadline);
