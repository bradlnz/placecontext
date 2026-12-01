using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Features;
using PlaceContext.Application.Tenancy;
using PlaceContext.Infrastructure.CodeSync;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.Infrastructure.Scheduling;
using PlaceContext.Infrastructure.Tests.AgentWorkflows;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class CodeQueueSyncTests
{
	[AgentPostgresFact]
	public async Task Queue_sync_is_atomic_stable_tenant_scoped_and_does_not_override_or_adopt()
	{
		var schema = "sdk_queues_" + Guid.NewGuid().ToString("N");
		var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES"))
		{
			SearchPath = schema
		}.ConnectionString;
		await using var connection = new NpgsqlConnection(cs);
		await connection.OpenAsync();
		await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", connection))
		{
			await create.ExecuteNonQueryAsync();
		}

		var tenant = new FakeCurrentTenant(Guid.NewGuid());
		var project = Guid.NewGuid();
		var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options;
		var permissions = new AgentTestPermissions();
		var encryption = new FakeDataEncryptor();
		var clock = new FakeClock(DateTimeOffset.UtcNow);
		CurrentUser.Set(new UserIdentity(Guid.NewGuid(), "Admin"));
		AppDbContext Db() => new(options, tenant);
		DbJobChainSubmissionQueue Submissions(AppDbContext database) =>
			new(database, tenant, new CurrentUser(), encryption, permissions);
		DbChainQueueService Queues(AppDbContext database) => new(database, tenant, permissions, Submissions(database), encryption);
		EfCodeSyncStore Store(AppDbContext database, FakeCurrentTenant? owner = null)
		{
			var jobs = new EfJobRepository(database, encryption);
			var chains = new EfJobChainRepository(database);
			var scope = owner ?? tenant;
			var submissions = new DbJobChainSubmissionQueue(database, scope, new CurrentUser(), encryption, permissions);
			return new(database, new CreateJobHandler(jobs, database, clock), new UpdateJobHandler(jobs, database, clock),
				new CreateJobChainHandler(chains, jobs, database, clock), new UpdateJobChainHandler(chains, jobs, database, clock),
				new DbChainQueueService(database, scope, permissions, submissions, encryption));
		}

		async Task<CodeSyncResult> Sync(CodeManifest manifest, bool overwrite = false)
		{
			CodeManifestMapping.Validate(manifest);
			await using var database = Db();
			return await Store(database).ApplyAsync(project, manifest, overwrite, default);
		}

		try
		{
			await using (var seed = Db())
			{
				await seed.Database.MigrateAsync();
				typeof(PlaceContext.Infrastructure.DependencyInjection).GetMethod(
					"EnsureRpcChainSubmissionSchema", BindingFlags.NonPublic | BindingFlags.Static)!
					.Invoke(null, [seed]);
				seed.Projects.Add(new() { Id = project, Name = "SDK queue test" });
				await seed.SaveChangesAsync();
			}

			var queue = new CodeQueueDefinition("intake", "feasibility", "Intake", Enabled: true,
				MessageTtlSeconds: 300, ReceiptRetentionDays: 60, MaxAttempts: 1, DeliveryDelaySeconds: 30);
			var manifest = new CodeManifest(5, "example", [],
				[new("feasibility", "Feasibility", null,
					[new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo")]),
				 new("other", "Other", null,
					[new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo")])],
				[queue]);
			var first = await Sync(manifest);
			var created = Assert.Single(first.Items, item => item.Kind == "queue");
			var target = Assert.Single(first.Items, item => item.Key == "feasibility").Id;
			Assert.Equal("created", created.Status);
			Assert.Equal(created.Id, Assert.Single((await Sync(manifest)).Items, item => item.Kind == "queue").Id);
			Assert.All((await Sync(manifest)).Items, item => Assert.Equal("unchanged", item.Status));

			await using (var read = Db())
			{
				var queues = Queues(read);
				var saved = Assert.Single(await queues.ListAsync(project));
				Assert.Equal(created.Id, saved.Id);
				Assert.Equal(target, saved.ChainId);
				Assert.Equal(300, saved.MessageTtlSeconds);
				Assert.Equal(30, saved.DeliveryDelaySeconds);
				Assert.Equal(60, saved.ReceiptRetentionDays);
				Assert.Equal(1, saved.MaxAttempts);

				// Same payload and key replay returns the accepted receipt after a lost response.
				// A route change would use another idempotency namespace and launch another run.
				var payload = JsonSerializer.SerializeToElement(new { reportId = "example" });
				var accepted = await queues.SubmitAsync(saved.Id, payload, "report:example");
				Assert.Equal(accepted.TrackingId,
					(await queues.SubmitAsync(saved.Id, payload, "report:example")).TrackingId);
				var direct = await Submissions(read).EnqueueAsync(project, target, payload.GetRawText(), "report:example");
				Assert.NotEqual(accepted.TrackingId, direct.TrackingId);
				await queues.SaveAsync(null, project, target, "Manual", false);
			}

			var retargeted = manifest with { Queues = [queue with { Workflow = "other" }] };
			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(retargeted, overwrite: true));
			var collision = manifest with
			{
				Queues = [queue with { Key = "must-roll-back", Name = "Unexpected" },
					queue with { Key = "conflicts-with-manual", Name = " manual " }]
			};
			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(collision, overwrite: true));
			await Sync(manifest with { Queues = [] });
			await using (var read = Db())
			{
				var saved = await Queues(read).ListAsync(project);
				Assert.Equal(2, saved.Count);
				Assert.Contains(saved, item => item.Id == created.Id);
				Assert.Contains(saved, item => item.Name == "Manual" && !item.Enabled);
			}

			var updated = await Sync(manifest with { Queues = [queue with { MessageTtlSeconds = 600 }] });
			Assert.Equal(created.Id, Assert.Single(updated.Items, item => item.Kind == "queue").Id);
			Assert.Equal("updated", Assert.Single(updated.Items, item => item.Kind == "queue").Status);
			await using (var read = Db())
			{
				var queues = Queues(read);
				Assert.Equal(600, Assert.Single(await queues.ListAsync(project), item => item.Id == created.Id).MessageTtlSeconds);
				await queues.SaveAsync(created.Id, project, target, "UI edit", false);
			}
			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(manifest, overwrite: true));

			permissions.Denied.Add(Permission.ChainsManage);
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Sync(manifest));
			permissions.Denied.Clear();
			var otherTenant = new FakeCurrentTenant(Guid.NewGuid());
			await using (var foreign = new AppDbContext(options, otherTenant))
			{
				await Assert.ThrowsAsync<KeyNotFoundException>(() =>
					Store(foreign, otherTenant).ApplyAsync(project, manifest, false, default));
			}

			await using (var read = Db())
			{
				var queues = Queues(read);
				Assert.Contains(await queues.ListAsync(project), item => item.Id == created.Id && item.Name == "UI edit" && !item.Enabled);
				await queues.DeleteAsync(created.Id);
			}
			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(manifest, overwrite: true));
			await using (var final = Db())
			{
				Assert.Equal("Manual", Assert.Single(await Queues(final).ListAsync(project)).Name);
			}
		}
		finally
		{
			CurrentUser.Clear();
			await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE", connection);
			await drop.ExecuteNonQueryAsync();
		}
	}
}
