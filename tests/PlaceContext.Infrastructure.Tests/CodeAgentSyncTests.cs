using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PlaceContext.Application.Access;
using PlaceContext.Application.Build;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Features;
using PlaceContext.Application.Tenancy;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.Build;
using PlaceContext.Infrastructure.CodeSync;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.Infrastructure.Security;
using PlaceContext.Infrastructure.Scheduling;
using PlaceContext.Infrastructure.Tests.AgentWorkflows;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class CodeAgentSyncTests
{
	[AgentPostgresFact]
	public async Task Stable_parent_child_bindings_are_idempotent_drift_aware_project_scoped_and_nondestructive()
	{
		var schema = "sdk_agents_" + Guid.NewGuid().ToString("N");
		var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES"))
		{
			SearchPath = schema
		}.ConnectionString;
		await using var connection = new NpgsqlConnection(cs);
		await connection.OpenAsync();
		await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", connection))
			await create.ExecuteNonQueryAsync();
		try
		{
			var tenant = new FakeCurrentTenant(Guid.NewGuid());
			var project = Guid.NewGuid();
			var otherProject = Guid.NewGuid();
			var foreignMcp = Guid.NewGuid();
			var localMcp = Guid.NewGuid();
			var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options;
			var encryption = new DataProtectionEncryptor(new EphemeralDataProtectionProvider());
			var clock = new FakeClock(DateTimeOffset.UtcNow);
			const string purpose = "project.agents.v1";
			AppDbContext Db() => new(options, tenant);
			var store = new DbProjectAgentStore(null!, new SignedInUser(), tenant, new Permissions(), encryption, new AgentTestModel());
			await using (var seed = Db())
			{
				await seed.Database.MigrateAsync();
				typeof(PlaceContext.Infrastructure.DependencyInjection).GetMethod(
					"EnsureRpcChainSubmissionSchema", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
					.Invoke(null, [seed]);
				seed.Projects.AddRange(new ProjectRow { Id = project, Name = "Reports", Path = "/reports" }, new ProjectRow { Id = otherProject, Name = "Separate project", Path = "/separate" });
				seed.McpConnections.AddRange(
					new McpConnectionRow { Id = localMcp, ProjectId = project, Name = "Project MCP", Transport = "http", Enabled = true },
					new McpConnectionRow { Id = foreignMcp, ProjectId = otherProject, Name = "Foreign MCP", Transport = "http", Enabled = true });
				await seed.SaveChangesAsync();
			}
			async Task<CodeSyncResult> Sync(CodeManifest manifest, bool overwrite = false)
			{
				CodeManifestMapping.Validate(manifest);
				await using var db = Db();
				var jobs = new EfJobRepository(db, encryption);
				var chains = new EfJobChainRepository(db);
				var sync = new EfCodeSyncStore(db, new CreateJobHandler(jobs, db, clock), new UpdateJobHandler(jobs, db, clock),
					new CreateJobChainHandler(chains, jobs, db, clock), new UpdateJobChainHandler(chains, jobs, db, clock),
					new DbChainQueueService(db, tenant, new Permissions(),
						new DbJobChainSubmissionQueue(db, tenant, new SignedInUser(), encryption, new Permissions()), encryption), agentStore: store);
				return await sync.ApplyAsync(project, manifest, overwrite, default);
			}
			ProjectAgentCatalog Read(ProjectRow row) => JsonSerializer.Deserialize<ProjectAgentCatalog>(encryption.Unprotect(row.AgentSettings!, purpose))!;
			var parent = new CodeAgentDefinition("parent", "Parent", Instructions: "Review the report");
			var child = new CodeAgentDefinition("child", "Child", ParentKey: parent.Key, WorkflowAccess: "read", WorkflowKeys: ["flow"], McpConnectionIds: [localMcp]);
			var task = new CodeWorkflowStep("agentTask", Instructions: "Read", ResponseField: "report",
				ConnectionId: Guid.NewGuid(), Model: "runner-model", Key: "review", AgentKey: "child", Mcp: new AgentStepMcp(localMcp, ["lookup"]));
			var manifest = new CodeManifest(7, "reports", [], [new("flow", "Flow", null, [task])],
				Queues: [new("intake", "flow", "Report intake")], Agents: [parent, child]);
			var first = await Sync(manifest);
			Assert.All(first.Items, item => Assert.Equal("created", item.Status));
			var second = await Sync(manifest);
			Assert.Equal(first.Items.Select(x => x.Id), second.Items.Select(x => x.Id));
			Assert.All(second.Items, item => Assert.Equal("unchanged", item.Status));
			var parentId = Assert.Single(first.Items, item => item.Key == "parent").Id;
			var childId = Assert.Single(first.Items, item => item.Key == "child").Id;
			var workflowId = Assert.Single(first.Items, item => item.Key == "flow").Id;
			await using (var db = Db())
			{
				var row = await db.Projects.SingleAsync(p => p.Id == project);
				var catalog = Read(row);
				Assert.DoesNotContain(parent.Instructions, row.AgentSettings!);
				var actual = Assert.Single(catalog.Agents, profile => profile.Id == childId);
				Assert.Equal(parentId, actual.ParentAgentId);
				Assert.Equal(workflowId, Assert.Single(actual.WorkflowIds));
				Assert.Equal("none", actual.DataAccess);
				Assert.Equal(1, row.AgentSettingsVersion);
				var workflow = await new EfJobChainRepository(db).GetByIdAsync(workflowId);
				var action = Assert.IsType<LoopChainAction>(workflow!.Stages[0].Action);
				Assert.Equal(childId, action.AgentId);
				Assert.Equal(localMcp, action.Mcp!.ConnectionId);
				Assert.Single(first.Items, item => item.Kind == "queue");
				Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Agents = [parent, child with { McpConnectionIds = [] }] }));
				actual.Name = "Manual change";
				row.AgentSettings = encryption.Protect(JsonSerializer.Serialize(catalog), purpose);
				row.AgentSettingsVersion++;
				await db.SaveChangesAsync();
			}
			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(manifest));
			var overwritten = await Sync(manifest, overwrite: true);
			Assert.Equal(childId, Assert.Single(overwritten.Items, item => item.Key == "child").Id);
			var omitChild = manifest with { Workflows = [], Queues = null, Agents = [parent] };
			await Sync(omitChild);
			await Assert.ThrowsAsync<ArgumentException>(() => Sync(omitChild with { Package = "not-owner" }, overwrite: true));
			await Assert.ThrowsAsync<ArgumentException>(() => Sync(omitChild with { Agents = [parent with { McpConnectionIds = [foreignMcp] }] }));
			await using (var db = Db())
			{
				var catalog = Read(await db.Projects.SingleAsync(p => p.Id == project));
				Assert.Equal(2, catalog.Agents.Count);
				Assert.Equal("Child", Assert.Single(catalog.Agents, profile => profile.Id == childId).Name);
				Assert.Empty(Assert.Single(catalog.Agents, profile => profile.Id == parentId).McpConnectionIds);
				Assert.Null((await db.Projects.SingleAsync(p => p.Id == otherProject)).AgentSettings);
			}
		}
		finally
		{
			await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", connection);
			await drop.ExecuteNonQueryAsync();
		}
	}

	private sealed class SignedInUser : ICurrentUser
	{
		public Guid UserId { get; } = Guid.NewGuid();
		public string Role => "Admin";
		public bool IsAuthenticated => true;
	}

	private sealed class Permissions : IPermissionService
	{
		public Task<bool> HasAsync(string permission, CancellationToken ct = default) => Task.FromResult(true);
		public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default) => throw new NotSupportedException();
		public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default) => throw new NotSupportedException();
	}
}
