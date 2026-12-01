using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Auth;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.ProjectData;
using PlaceContext.Application.SavedQueries;
using PlaceContext.Application.Tenancy;
using PlaceContext.Application.Workload;
using PlaceContext.Infrastructure.CodeSync;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.Infrastructure.ProjectData;
using PlaceContext.Infrastructure.Tests.AgentWorkflows;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class SdkDataQueryPostgresTests
{
	[AgentPostgresFact]
	public async Task Named_reads_enforce_lease_project_tenant_actor_and_approved_sql_revision()
	{
		var schema = "sdk_data_test_" + Guid.NewGuid().ToString("N");
		var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES"))
		{
			SearchPath = schema,
		};
		builder.Password ??= "isolated-test-db-password";
		await using var connection = new NpgsqlConnection(builder.ConnectionString);
		await connection.OpenAsync();
		await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", connection))
		{
			await create.ExecuteNonQueryAsync();
		}
		var tenant = Guid.NewGuid();
		var projectId = Guid.NewGuid();
		var otherProject = Guid.NewGuid();
		var accountId = Guid.NewGuid();
		var operatorId = Guid.NewGuid();
		var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
		AppDbContext Db(Guid? tenantId = null) => new(options, new FakeCurrentTenant(tenantId ?? tenant));
		var permissions = new Permissions(accountId);
		var encryptor = new FakeDataEncryptor();
		const string querySql = "SELECT address FROM sites WHERE address = @address";
		const string address = "O'Brien Road";
		var grant = new SdkDataQueryGrant
		{
			ProjectId = projectId, Package = "feasibility", Function = "prepare",
			SavedQueryId = Guid.NewGuid(), SqlSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(querySql))),
		};
		var config = new ConfigurationBuilder().AddInMemoryCollection(
			new Dictionary<string, string?> { ["PlaceContext:ConnectionString"] = builder.ConnectionString }).Build();
		var projectData = new SqlProjectDataStore(config);
		var configuredGrants = new StaticOptions<SdkDataQueryOptions>(new() { Grants = [grant] });
		var grantPolicy = new ConfiguredSdkDataQueryPolicy(configuredGrants);

		async Task<SdkInvocation> Claim(ICurrentUser? caller)
		{
			await using var db = Db();
			var queue = new EfSdkWorkQueue(db, encryptor, caller, permissions, grantPolicy);
			var id = await queue.EnqueueAsync(new WorkloadRunRequest(null, "{}", new Dictionary<string, string>(), [],
				Guid.NewGuid().ToString(), null, null, null, ProjectId: projectId, SdkPackage: grant.Package, SdkFunction: grant.Function), default);
			var work = await queue.ClaimAsync(projectId, grant.Package, default);
			Assert.Equal(id, work!.Id);
			return work;
		}

		async Task<ProjectQueryResult> Read(SdkInvocation work, Guid project, Guid? tenantOverride = null,
			Guid? lease = null, string? name = null, string input = address, ISdkProjectDataReader? reader = null)
		{
			await using var db = Db(tenantOverride);
			var handler = new QuerySdkDataHandler(new EfSdkInvocationDataAccess(db, permissions),
				new EfSavedQueryStore(db), reader ?? projectData, grantPolicy, permissions);
			return await handler.HandleAsync(new QuerySdkDataCommand(project, work.Id, lease ?? work.Lease,
				name ?? "site-address", new Dictionary<string, JsonElement> { ["address"] = JsonSerializer.SerializeToElement(input) }));
		}

		try
		{
			await using (var seed = Db())
			{
				await seed.Database.MigrateAsync();
				seed.Projects.AddRange(new ProjectRow { Id = projectId, Name = "Allowed", Path = "sdk-data-allowed" },
					new ProjectRow { Id = otherProject, Name = "Unrelated", Path = "sdk-data-unrelated" });
				seed.Users.AddRange(new UserRow { Id = accountId, Email = "reader@example.test", Role = "Member", AssignedProjectIds = [projectId] },
					new UserRow { Id = operatorId, Email = TrustedServicePrincipals.LocalOperatorEmail, Role = "Owner" });
				seed.CodePackages.Add(new() { ProjectId = projectId, Name = grant.Package });
				await seed.SaveChangesAsync();
				var queries = new EfSavedQueryStore(seed);
				await queries.SaveAsync(new SavedQueryRecord(grant.SavedQueryId, projectId, "site-address", querySql, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
			}
			await projectData.ExecuteAsync(projectId, "CREATE TABLE sites(address text); INSERT INTO sites VALUES ('O''Brien Road')");
			await projectData.ExecuteAsync(otherProject, "CREATE TABLE sites(address text); INSERT INTO sites VALUES ('not visible')");

			permissions.AllowRead = false;
			var formerlyDenied = await Claim(new TestUser(accountId, "Member"));
			permissions.AllowRead = true;
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(formerlyDenied, projectId));
			var withoutUser = await Claim(null);
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(withoutUser, projectId));
			var ownerWorker = await Claim(new TestUser(TrustedServicePrincipals.ManagementApiUserId, "Owner"));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(ownerWorker, projectId));
			var machineOperator = await Claim(new TestUser(operatorId, "Owner"));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(machineOperator, projectId));

			var work = await Claim(new TestUser(accountId, "Member"));
			var result = await Read(work, projectId);
			Assert.Equal(address, Assert.Single(Assert.Single(result.Rows)));
			Assert.Empty((await Read(work, projectId, input: "unknown' address")).Rows);
			await Assert.ThrowsAsync<SdkProjectDataQueryException>(() => projectData.QueryManagedAsync(projectId,
				$"SELECT address FROM \"{SqlProjectDataStore.SchemaFor(otherProject)}\".sites", new Dictionary<string, JsonElement>(), default));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, otherProject));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId, Guid.NewGuid()));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId, lease: Guid.NewGuid()));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId, name: "SELECT address FROM sites"));
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId,
				reader: new SqlProjectDataStore(config, new ExternalDatabase())));
			permissions.AllowRead = false;
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId));
			permissions.AllowRead = true;

			await using (var db = Db())
			{
				var user = await db.Users.SingleAsync(row => row.Id == accountId);
				user.AssignedProjectIds = [otherProject];
				await db.SaveChangesAsync();
			}
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId));

			await using (var db = Db())
			{
				var user = await db.Users.SingleAsync(row => row.Id == accountId);
				user.AssignedProjectIds = [projectId];
				await db.SaveChangesAsync();
				var update = new EfSavedQueryStore(db);
				var saved = (await update.GetAsync(grant.SavedQueryId))!;
				await update.SaveAsync(saved with { Sql = "SELECT address FROM sites" });
			}
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(work, projectId));

			await using (var db = Db())
			{
				var queue = new EfSdkWorkQueue(db, encryptor);
				var row = await db.Set<SdkInvocationRow>().SingleAsync(item => item.Id == work.Id);
				row.LeaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
				await db.SaveChangesAsync();
				var access = new EfSdkInvocationDataAccess(db, permissions);
				Assert.Null(await access.FindAuthorizedAsync(projectId, work.Id, work.Lease, default));
			}
		}
		finally
		{
			// Only schemas/roles generated from this fixture's random project IDs.
			await using var cleanup = new NpgsqlCommand($"""
				DROP SCHEMA IF EXISTS "{SqlProjectDataStore.SchemaFor(projectId)}" CASCADE;
				DROP SCHEMA IF EXISTS "{SqlProjectDataStore.SchemaFor(otherProject)}" CASCADE;
				DROP SCHEMA IF EXISTS "{schema}" CASCADE;
				""", connection);
			await cleanup.ExecuteNonQueryAsync();
		}
	}

	private sealed record TestUser(Guid UserId, string Role) : ICurrentUser { public bool IsAuthenticated => true; }
	private sealed class ExternalDatabase : IProjectDatabaseConnectionResolver
	{
		public Task<ProjectDatabaseConnection> ResolveAsync(Guid projectId, CancellationToken ct = default)
			=> Task.FromResult(new ProjectDatabaseConnection("not a connection string", IsExternal: true));
	}
	private sealed class Permissions(Guid member) : IPermissionService
	{
		public bool AllowRead { get; set; } = true;
		public Task<bool> HasAsync(string permission, CancellationToken ct = default)
			=> Task.FromResult(permission == Permission.JobsRun || (permission == Permission.DataRead && AllowRead));
		public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default)
			=> GetEffectivePermissionsForUserAsync(member, "Member", ct);
		public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default)
			=> Task.FromResult<IReadOnlySet<string>>(AllowRead && userId == member ? new HashSet<string> { Permission.JobsRun, Permission.DataRead } : new HashSet<string>());
	}
	private sealed class StaticOptions<T>(T value) : IOptionsMonitor<T>
	{
		public T CurrentValue => value;
		public T Get(string? name) => value;
		public IDisposable? OnChange(Action<T, string?> listener) => null;
	}
}
