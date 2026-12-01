using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;

public sealed class CodeAgentTests
{
	private static readonly CodeAgentDefinition Parent = new("parent", "Parent");
	private static readonly CodeAgentDefinition Child = new("child", "Child", ParentKey: "parent");
	private static CodeManifest Manifest(params CodeAgentDefinition[] agents) => new(7, "test", [], [], Agents: agents);

	[Fact]
	public void Profiles_use_no_access_defaults_and_scope_relationships_to_package()
	{
		CodeManifestMapping.Validate(Manifest(Parent, Child));
		var id = Guid.NewGuid();
		var profile = Child.ToProfile(Guid.NewGuid(), id, []);
		Assert.Equal(id, profile.ParentAgentId);
		Assert.Equal("none", profile.WorkflowAccess);
		Assert.Equal("none", profile.SourceAccess);
		Assert.Equal("none", profile.TableAccess);
		Assert.Equal("none", profile.ArtifactAccess);
		Assert.Empty(profile.McpConnectionIds);
		Assert.Empty(profile.SourceCapabilities!);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Child)));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Parent with { ParentKey = "child" }, Child)));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Parent, Child) with { Version = 4 }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Parent, Child) with { Version = 6 }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest()));
	}

	[Fact]
	public void Step_agent_key_maps_to_scoped_agent_and_cannot_be_mixed_with_id()
	{
		var id = Guid.NewGuid();
		var step = new CodeWorkflowStep("agentTask", Instructions: "Review", ResponseField: "result",
			Model: "test-model", ConnectionId: Guid.NewGuid(), Key: "review", AgentKey: "child");
		CodeManifestMapping.Validate(Manifest(Parent, Child) with { Workflows = [new("reports", "Reports", null, [step])] });
		var stage = CodeManifestMapping.ToStage(step, new Dictionary<string, Guid>(), new Dictionary<string, Guid> { ["child"] = id });
		Assert.Equal(id, Assert.IsType<LoopChainAction>(stage.Action).AgentId);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(step, new Dictionary<string, Guid>()));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(step with { AgentId = id },
			new Dictionary<string, Guid>(), new Dictionary<string, Guid> { ["child"] = id }));
	}

	[Fact]
	public async Task Agent_sync_needs_project_manage_as_well_as_existing_permissions()
	{
		var handler = new SyncCodeHandler(null!, new Permissions());
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.HandleAsync(new(Guid.NewGuid(), Manifest(Parent), false)));
	}

	private sealed class Permissions : IPermissionService
	{
		public Task<bool> HasAsync(string permission, CancellationToken ct = default) => Task.FromResult(permission != Permission.ProjectsManage);
		public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default) => throw new NotSupportedException();
		public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default) => throw new NotSupportedException();
	}
}
