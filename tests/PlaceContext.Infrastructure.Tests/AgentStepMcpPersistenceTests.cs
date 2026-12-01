using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class AgentStepMcpPersistenceTests
{
	[Fact]
	public async Task Scoped_action_survives_ef_roundtrip_and_fails_if_restriction_is_lost()
	{
		var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
		await using var db = new AppDbContext(options, new FakeCurrentTenant(Guid.NewGuid()));
		var repository = new EfJobChainRepository(db);
		var mcp = new AgentStepMcp(Guid.NewGuid(), ["lookup"]);
		var action = new LoopChainAction(LoopChainAction.TaskType, "Find the report", "report",
			agentProvider: LoopChainAction.AutomaticAgent, connectionId: Guid.NewGuid(), model: "test-model",
			agentId: Guid.NewGuid(), mcp: mcp);
		var review = new LoopChainAction(LoopChainAction.HumanType, "Approve?", "approval",
			responseTimeoutSeconds: 30, onTimeoutStep: "lookup");
		var chain = JobChain.Create(Guid.NewGuid(), "Read report", null, [
			new ChainStage([], action: review, routing: new("review", "lookup", null)),
			new ChainStage([], action: action, routing: new("lookup", ChainStageRouting.End, null))
		], DateTimeOffset.UtcNow);
		await repository.AddAsync(chain);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		var loaded = (await repository.GetByIdAsync(chain.Id))!.Stages;
		var timed = Assert.IsType<LoopChainAction>(loaded[0].Action);
		Assert.Equal(30, timed.ResponseTimeoutSeconds);
		Assert.Equal("lookup", timed.OnTimeoutStep);
		var found = Assert.IsType<LoopChainAction>(loaded[1].Action);
		Assert.Equal(LoopChainAction.TaskType, found.Type);
		Assert.Equal(mcp.ConnectionId, found.Mcp!.ConnectionId);
		Assert.Equal("lookup", Assert.Single(found.Mcp.Tools));
		var row = await db.JobChains.SingleAsync();
		var stages = JsonNode.Parse(row.StagesJson)!;
		var persistedAction = stages[1]!["namedSdkStage"]!["action"]!.AsObject();
		Assert.Equal(AgentStepMcp.PersistedActionType, persistedAction["type"]!.GetValue<string>());
		persistedAction["mcp"] = null;
		row.StagesJson = stages.ToJsonString();
		await db.SaveChangesAsync();
		await Assert.ThrowsAsync<InvalidOperationException>(() => repository.GetByIdAsync(chain.Id));
	}
}
