using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;
using PlaceContext.TestSupport;

namespace PlaceContext.Application.Tests;

public sealed class DashboardJobActivityTests
{
	[Theory]
	[InlineData(Permission.ProjectsView, false, false)]
	[InlineData(Permission.JobsView, false, false)]
	[InlineData(Permission.JobsManage, true, false)]
	[InlineData(null, true, true)]
	public async Task Checks_view_permission_and_only_requests_approvals_for_managers(
		string? denied, bool shouldRead, bool shouldReadApprovals)
	{
		var permissions = new WorkflowActivityTestPermissions();
		if (denied is not null)
		{
			permissions.Denied = denied;
		}
		var reader = new RecordingReader();
		var now = DateTimeOffset.UtcNow;
		var project = Guid.NewGuid();
		var handler = new ListDashboardJobActivityHandler(reader, permissions, new FakeClock(now));

		await handler.HandleAsync(new(project));

		Assert.Equal(shouldRead, reader.Call is not null);
		if (shouldRead)
		{
			Assert.Equal((project, now, shouldReadApprovals, 5), reader.Call!.Value);
		}
	}

	[Fact]
	public async Task Expanded_read_is_capped_without_changing_approval_access()
	{
		var permissions = new WorkflowActivityTestPermissions { Denied = Permission.JobsManage };
		var reader = new RecordingReader();
		var now = DateTimeOffset.UtcNow;
		var project = Guid.NewGuid();
		await new ListDashboardJobActivityHandler(reader, permissions, new FakeClock(now))
			.HandleAsync(new(project, int.MaxValue));
		Assert.Equal((project, now, false, 25), reader.Call!.Value);
	}

	private sealed class RecordingReader : IDashboardJobActivityReader
	{
		public (Guid, DateTimeOffset, bool, int)? Call { get; private set; }

		public Task<IReadOnlyList<DashboardJobActivityView>> ListAsync(Guid projectId, DateTimeOffset now,
			bool includeApprovals, CancellationToken ct, int take = 5)
		{
			Call = (projectId, now, includeApprovals, take);
			return Task.FromResult<IReadOnlyList<DashboardJobActivityView>>([]);
		}
	}
}
