using System.Text.Json;
using PlaceContext.Application.Access;
using PlaceContext.Application.Build;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Mcp;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;

public sealed class AgentStepMcpTests
{
	[Fact]
	public void Restricted_task_requires_support_and_explicit_agent()
	{
		var binding = new AgentStepMcp(Guid.NewGuid(), ["report_lookup"]);
		var step = new CodeWorkflowStep(LoopChainAction.TaskType, Instructions: "Find the report",
			ResponseField: "report", Model: "test-model", ConnectionId: Guid.NewGuid(),
			AgentId: Guid.NewGuid(), Key: "lookup", Mcp: binding);
		var manifest = new CodeManifest(6, "reports", [], [new("report", "Report", null, [step])]);
		var roundtrip = JsonSerializer.Deserialize<CodeManifest>(
			JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
		CodeManifestMapping.Validate(roundtrip);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Version = 2 }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(step with { AgentId = null }, new Dictionary<string, Guid>()));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(step with { Type = LoopChainAction.AgentType }, new Dictionary<string, Guid>()));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(step with { Key = null }, new Dictionary<string, Guid>()));
		var action = Assert.IsType<LoopChainAction>(CodeManifestMapping.ToStage(roundtrip.Workflows[0].Steps[0], new Dictionary<string, Guid>()).Action);
		Assert.Equal(binding.ConnectionId, action.Mcp!.ConnectionId);
		Assert.True(action.Mcp.Allows("report_lookup"));
		Assert.False(action.Mcp.Allows("Report_Lookup"));
	}

	[Fact]
	public void V6_combines_queues_timed_input_and_a_delayed_restricted_agent_task()
	{
		var mcp = new AgentStepMcp(Guid.NewGuid(), ["lookup"]);
		var review = new CodeWorkflowStep(LoopChainAction.HumanType, Instructions: "Approve?", ResponseField: "approval",
			Key: "review", NextStep: "lookup", OnTimeoutStep: "expired", ResponseTimeoutSeconds: 30);
		var lookup = new CodeWorkflowStep(LoopChainAction.TaskType, Instructions: "Find the report", ResponseField: "report",
			Model: "test-model", ConnectionId: Guid.NewGuid(), AgentId: Guid.NewGuid(), Key: "lookup",
			Mcp: mcp, DelaySeconds: 45);
		var expired = new CodeWorkflowStep(LoopChainAction.HumanType, Instructions: "Flag expiry", ResponseField: "expiry",
			Key: "expired");
		var manifest = new CodeManifest(6, "reports", [], [new("report", "Report", null, [review, lookup, expired])],
			[new("intake", "report", "Intake")]);
		var roundtrip = JsonSerializer.Deserialize<CodeManifest>(
			JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
		CodeManifestMapping.Validate(roundtrip);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Version = 5 }));
		var noMcp = manifest with { Workflows = [new("report", "Report", null, [review, lookup with { Mcp = null }, expired])] };
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(noMcp));
		CodeManifestMapping.Validate(noMcp with { Version = 5 });
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(noMcp with { Version = 4 }));
		var lookupStage = CodeManifestMapping.ToStage(roundtrip.Workflows[0].Steps[1], new Dictionary<string, Guid>());
		Assert.IsType<WaitGate>(lookupStage.Gate);
		Assert.NotNull(Assert.IsType<LoopChainAction>(lookupStage.Action).Mcp);
		var reviewAction = Assert.IsType<LoopChainAction>(CodeManifestMapping.ToStage(roundtrip.Workflows[0].Steps[0], new Dictionary<string, Guid>()).Action);
		Assert.Equal(30, reviewAction.ResponseTimeoutSeconds);
		Assert.Equal("expired", reviewAction.OnTimeoutStep);
	}

	[Fact]
	public void Rejects_missing_duplicate_and_wildcard_tool_names()
	{
		var id = Guid.NewGuid();
		Assert.Throws<ArgumentException>(() => new AgentStepMcp(Guid.Empty, ["report"]));
		Assert.Throws<ArgumentException>(() => new AgentStepMcp(id, []));
		Assert.Throws<ArgumentException>(() => new AgentStepMcp(id, ["report", "report"]));
		Assert.Throws<ArgumentException>(() => new AgentStepMcp(id, ["*"]));
	}
	[Fact]
	public async Task Tool_discovery_and_use_are_restricted_before_transport()
	{
		var allowed = Guid.NewGuid();
		var unassigned = Guid.NewGuid();
		var other = Guid.NewGuid();
		var disabled = Guid.NewGuid();
		var project = Guid.NewGuid();
		var mcp = new FakeMcp(project, allowed, other, disabled);
		var restriction = new AgentStepMcp(allowed, ["lookup"]);
		var permissions = new ProjectPermission();
		var service = new PlaceContextService(new ProjectDispatcher(project), null!, null!, null!);
		var tools = new BuildTools(project, service, permissions, null!, mcp: mcp,
			mcpConnectionIds: new HashSet<Guid> { allowed, other, disabled, unassigned }, stepMcp: restriction);
		var args = JsonSerializer.SerializeToElement(new { });
		var available = JsonSerializer.Serialize(await tools.list_mcp_tools(allowed, default));
		Assert.Contains("lookup", available);
		Assert.DoesNotContain("send_report", available);
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.call_mcp_tool(allowed, "send_report", args, default));
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.call_mcp_tool(other, "lookup", args, default));
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.list_mcp_tools(other, default));
		var inaccessible = new BuildTools(project, service, permissions, null!, mcp: mcp,
			mcpConnectionIds: new HashSet<Guid> { other }, stepMcp: restriction);
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => inaccessible.call_mcp_tool(allowed, "lookup", args, default));
		var revoked = new BuildTools(project, service, permissions, null!, mcp: mcp,
			mcpConnectionIds: new HashSet<Guid> { disabled }, stepMcp: new AgentStepMcp(disabled, ["lookup"]));
		await Assert.ThrowsAsync<InvalidOperationException>(() => revoked.call_mcp_tool(disabled, "lookup", args, default));
		permissions.Allowed = false;
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.call_mcp_tool(allowed, "lookup", args, default));
		Assert.Equal(0, mcp.Calls);
		permissions.Allowed = true;
		await tools.call_mcp_tool(allowed, "lookup", args, default);
		Assert.Equal(1, mcp.Calls);
	}

	private sealed class ProjectDispatcher(Guid project) : IDispatcher
	{
		public Task<T> Send<T>(ICommand<T> command, CancellationToken ct = default) => throw new NotSupportedException();
		public Task<T> Query<T>(IQuery<T> query, CancellationToken ct = default) =>
			query is GetProjectByIdQuery
				? Task.FromResult((T)(object)new ProjectSummaryView(project, "test", "/test", "Registered", false, 0, 0, 0))
				: throw new NotSupportedException();
	}

	private sealed class ProjectPermission : IPermissionService
	{
		public bool Allowed { get; set; } = true;
		public Task<bool> HasAsync(string permission, CancellationToken ct = default) => Task.FromResult(Allowed);
		public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default) => throw new NotSupportedException();
		public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default) => throw new NotSupportedException();
	}

	private sealed class FakeMcp(Guid project, Guid allowed, Guid other, Guid disabled) : IMcpClientService
	{
		public int Calls { get; private set; }
		public Task<IReadOnlyList<McpConnectionInfo>> ListConnectionsAsync(Guid projectId, CancellationToken ct = default)
		{
			Assert.Equal(project, projectId);
			return Task.FromResult<IReadOnlyList<McpConnectionInfo>>([
				new(allowed, "Lookup", "http", null, true),
				new(other, "Other", "http", null, true),
				new(disabled, "Disabled", "http", null, false)
			]);
		}

		public Task<IReadOnlyList<McpToolDefinition>> ListToolsAsync(Guid connectionId, CancellationToken ct = default)
		{
			Assert.Equal(allowed, connectionId);
			return Task.FromResult<IReadOnlyList<McpToolDefinition>>([new("lookup", "", null), new("send_report", "", null)]);
		}

		public Task<McpToolResult> CallToolAsync(Guid connectionId, string toolName, JsonElement? arguments = null, CancellationToken ct = default)
		{
			Assert.Equal(allowed, connectionId);
			Assert.Equal("lookup", toolName);
			Calls++;
			return Task.FromResult(new McpToolResult(true, "found", null));
		}
	}
}
