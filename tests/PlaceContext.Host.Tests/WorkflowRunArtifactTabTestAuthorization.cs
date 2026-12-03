using System.Security.Claims;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using PlaceContext.Application.Access.Models;

namespace PlaceContext.Host.Tests;

internal sealed class WorkflowRunArtifactTabTestAuthorization : IAuthorizationService
{
	private readonly Channel<TaskCompletionSource<AuthorizationResult>> _pending = Channel.CreateUnbounded<TaskCompletionSource<AuthorizationResult>>();
	private bool _delay;

	public int Checks { get; private set; }

	public void Delay() => _delay = true;
	public Task<TaskCompletionSource<AuthorizationResult>> NextCheck() =>
		_pending.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

	public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
	{
		Assert.Equal(Permission.ArtifactsView, policyName);
		Checks++;
		if (!_delay) return Task.FromResult(AuthorizationResult.Success());

		var decision = new TaskCompletionSource<AuthorizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
		Assert.True(_pending.Writer.TryWrite(decision));
		return decision.Task;
	}

	public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
		=> throw new NotSupportedException();
}
