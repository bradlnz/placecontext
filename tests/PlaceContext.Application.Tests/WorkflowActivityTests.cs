using System.Text.Json;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.TestSupport;

namespace PlaceContext.Application.Tests;

public sealed class WorkflowActivityTests
{
	[Fact]
	public async Task Dashboard_shows_open_human_requests_only_and_keeps_active_work_separate()
	{
		var now = DateTimeOffset.UtcNow;
		var project = Guid.NewGuid();
		var runs = new InMemoryChainRunRepository();
		var chain = JobChain.Create(project, "Scoped workflow", null, [Guid.NewGuid()], now);
		ChainRun Start() => ChainRun.Start(chain, ["step"], now);
		var pending = Start();
		var expired = Start();
		var answered = Start();
		var agent = Start();
		var running = Start();
		var pendingRequest = new ChainInputRequest(Guid.NewGuid(), [], Kind: LoopChainAction.HumanType, Instructions: "Ready?");
		pending.AwaitInput(0, null, JsonSerializer.Serialize(pendingRequest), null);
		expired.AwaitInput(0, null, JsonSerializer.Serialize(pendingRequest with { ResponseDeadline = now }), null, now);
		answered.AwaitInput(0, null, JsonSerializer.Serialize(pendingRequest with { SubmittedValues = "{}" }), null);
		agent.AwaitInput(0, null, JsonSerializer.Serialize(pendingRequest with { Kind = LoopChainAction.AgentType }), null);
		foreach (var run in new[] { pending, expired, answered, agent, running })
			await runs.AddAsync(run);

		var permissions = new WorkflowActivityTestPermissions();
		var handler = new ListWorkflowActivityHandler(runs, permissions, new FakeClock(now));
		var query = new ListWorkflowActivityQuery(project);
		var results = await handler.HandleAsync(query);
		Assert.Equal(new[] { pending.Id, running.Id }, results.Select(row => row.RunId));
		Assert.All(results, row => Assert.Equal(chain.Id, row.WorkflowId));
		Assert.Equal("Ready?", results[0].Question);
		Assert.Equal(ChainRunStatus.Running, results[1].Status);
		Assert.Empty(await handler.HandleAsync(new ListWorkflowActivityQuery(Guid.NewGuid())));
		Assert.Equal(Permission.ChainsManage, query.RequiredPermission);

		permissions.Denied = Permission.JobsRun;
		var visible = Assert.Single(await handler.HandleAsync(query));
		Assert.Equal(running.Id, visible.RunId);
		Assert.Null(visible.Question);

		permissions.Denied = Permission.ProjectsView;
		Assert.Empty(await handler.HandleAsync(query));
		permissions.Denied = Permission.ChainsManage;
		Assert.Empty(await handler.HandleAsync(query));
	}

	[Fact]
	public async Task Expanded_workflow_activity_can_show_more_than_the_preview_limit()
	{
		var now = DateTimeOffset.UtcNow;
		var project = Guid.NewGuid();
		var repository = new InMemoryChainRunRepository();
		var chain = JobChain.Create(project, "Scoped workflow", null, [Guid.NewGuid()], now);
		for (var i = 0; i < 32; i++)
			await repository.AddAsync(ChainRun.Start(chain, ["step"], now.AddMinutes(-i)));

		var handler = new ListWorkflowActivityHandler(repository, new WorkflowActivityTestPermissions(), new FakeClock(now));
		Assert.Equal(5, (await handler.HandleAsync(new(project))).Count);
		Assert.Equal(25, (await handler.HandleAsync(new(project, 100))).Count);
		Assert.Empty(await handler.HandleAsync(new(Guid.NewGuid(), 25)));
	}

}
