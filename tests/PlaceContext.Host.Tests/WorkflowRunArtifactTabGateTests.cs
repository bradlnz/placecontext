using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Host.Components.Shared;

namespace PlaceContext.Host.Tests;

public sealed class WorkflowRunArtifactTabGateTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Tab_rerenders_reuse_the_decision_and_security_scope_changes_fail_closed(bool changeProject)
	{
		var policy = new WorkflowRunArtifactTabTestAuthorization();
		await using var services = new ServiceCollection().AddLogging()
			.AddSingleton<IAuthorizationService>(policy).BuildServiceProvider();
		await using var renderer = new WorkflowRunArtifactTabTestRenderer(services, services.GetRequiredService<ILoggerFactory>());
		var root = await renderer.Dispatcher.InvokeAsync(renderer.Add);
		var project = Guid.NewGuid();
		var authentication = Authentication();

		await renderer.Dispatcher.InvokeAsync(() => renderer.Render(root, project, authentication, "inactive"));
		Assert.Equal(1, policy.Checks);
		Assert.Equal("inactive", await renderer.Dispatcher.InvokeAsync(() => renderer.TabContent));

		await renderer.Dispatcher.InvokeAsync(() => renderer.Render(root, project, authentication, "active"));
		Assert.Equal(1, policy.Checks);
		Assert.Equal("active", await renderer.Dispatcher.InvokeAsync(() => renderer.TabContent));

		policy.Delay();
		var firstProject = changeProject ? Guid.NewGuid() : project;
		var firstAuth = changeProject ? authentication : Authentication();
		var pending = renderer.Dispatcher.InvokeAsync(() => renderer.Render(root, firstProject, firstAuth, "pending"));
		var stale = await policy.NextCheck();
		Assert.Null(await renderer.Dispatcher.InvokeAsync(() => renderer.TabContent));

		var next = renderer.Dispatcher.InvokeAsync(() => renderer.Render(root, Guid.NewGuid(), Authentication(), "denied"));
		var latest = await policy.NextCheck();
		latest.SetResult(AuthorizationResult.Failed());
		await next.WaitAsync(TimeSpan.FromSeconds(5));
		stale.SetResult(AuthorizationResult.Success());
		await pending.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Null(await renderer.Dispatcher.InvokeAsync(() => renderer.TabContent));
	}

	private static Task<AuthenticationState> Authentication() =>
		Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity("test"))));
}
