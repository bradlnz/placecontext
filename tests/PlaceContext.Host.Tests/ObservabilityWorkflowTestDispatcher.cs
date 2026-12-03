using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;

namespace PlaceContext.Host.Tests;

internal sealed class ObservabilityWorkflowTestDispatcher(JobChainView? workflow) : IDispatcher
{
	public Guid RequestedWorkflowId { get; private set; }

	public Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default)
	{
		var request = Assert.IsType<GetJobChainQuery>(query);
		RequestedWorkflowId = request.ChainId;
		return Task.FromResult((TResult)(object?)workflow!);
	}

	public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default)
		=> throw new NotSupportedException();
}
