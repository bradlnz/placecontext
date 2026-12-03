using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;

namespace PlaceContext.Host.Tests;

internal sealed class WorkflowEntryPointTestDispatcher(Guid projectId, params TriggerView[] triggers) : IDispatcher
{
	public int Reads { get; private set; }
	public int QueueReads { get; private set; }
	public bool ProjectAccessible { get; init; } = true;
	public IReadOnlyList<ChainQueueDefinition> Queues { get; init; } = [];

	public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default)
		=> throw new InvalidOperationException("The canvas must not modify triggers.");

	public Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default)
	{
		switch (query)
		{
			case ListTriggersQuery schedules:
				Assert.Equal(projectId, schedules.ProjectId);
				Reads++;
				return Task.FromResult((TResult)(object)triggers);
			case GetProjectByIdQuery project:
				Assert.Equal(projectId, project.ProjectId);
				return Task.FromResult((TResult)(object?)(ProjectAccessible ? new ProjectSummaryView(projectId, "Demo", "/", "", false, 0, 0, 0) : null)!);
			case ListSourceQueuesQuery queues:
				Assert.Equal(projectId, queues.ProjectId);
				QueueReads++;
				return Task.FromResult((TResult)(object)Queues);
			default:
				throw new NotSupportedException(query.GetType().Name);
		}
	}
}
