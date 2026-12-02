using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PlaceContext.Application.Tenancy;
using PlaceContext.Infrastructure.Scheduling;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Workload;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.CodeSync;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.Infrastructure.Security;
using PlaceContext.Infrastructure.Tests.AgentWorkflows;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;
public sealed class CodeSyncTests
{
    [AgentPostgresFact]
    public async Task Sync_is_idempotent_conflict_safe_atomic_and_tenant_scoped()
    {
        var schema = "sdk_test_" + Guid.NewGuid().ToString("N");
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

        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options;
        var encryption = new DataProtectionEncryptor(new EphemeralDataProtectionProvider());
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        AppDbContext Db(Guid? tenantId = null) => new(options, new FakeCurrentTenant(tenantId ?? tenant));
        EfCodeSyncStore Store(AppDbContext db)
        {
            var jobs = new EfJobRepository(db, encryption);
            var chains = new EfJobChainRepository(db);
			var ownership = new FakeCurrentTenant(tenant);
			var permissions = new AgentTestPermissions();
			var submissions = new DbJobChainSubmissionQueue(db, ownership, new CurrentUser(), encryption, permissions);
			var queues = new DbChainQueueService(db, ownership, permissions, submissions, encryption);
			return new(db, new CreateJobHandler(jobs, db, clock), new UpdateJobHandler(jobs, db, clock),
				new CreateJobChainHandler(chains, jobs, db, clock), new UpdateJobChainHandler(chains, jobs, db, clock), queues);
        }

        async Task<CodeSyncResult> Sync(CodeManifest manifest, bool overwrite = false)
        {
            CodeManifestMapping.Validate(manifest);
            await using var db = Db();
            return await Store(db).ApplyAsync(project, manifest, overwrite, default);
        }

        try
        {
            await using (var seed = Db())
            {
                await seed.Database.MigrateAsync();
                seed.Projects.Add(new() { Id = project, Name = "SDK test" });
                await seed.SaveChangesAsync();
            }

            var manifest = new CodeManifest(1, "test", [new("prepare", "Prepare", null, [new JobParameterDto("customer", Required: false)], JsonSerializer.Deserialize<JsonElement>("{\"customer\":\"Ada\"}"))], [new("order", "Order", null, [new("job", Job: "prepare"), new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo"), new("agentInput", Instructions: "Review", ResponseField: "review", AgentProvider: "external"), new("job", Job: "prepare", When: "eq:approved:true")])]);
            var first = await Sync(manifest);
            Assert.All(first.Items, item => Assert.Equal("created", item.Status));
            await using (var paths = Db())
            {
                Assert.Equal(first.Items[0].Id, await Store(paths).ResolveAsync(project, "test", "job", "prepare", default));
                await Assert.ThrowsAsync<KeyNotFoundException>(() => Store(paths).ResolveAsync(project, "other", "job", "prepare", default));
                await Assert.ThrowsAsync<KeyNotFoundException>(() => Store(paths).ResolveAsync(Guid.NewGuid(), "test", "job", "prepare", default));
            }

            var second = await Sync(manifest);
            Assert.Equal(first.Items.Select(x => x.Id), second.Items.Select(x => x.Id));
            Assert.All(second.Items, item => Assert.Equal("unchanged", item.Status));
            await using (var edit = Db())
            {
                (await edit.Jobs.SingleAsync()).Name = "UI edit";
                await edit.SaveChangesAsync();
            }

            await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(manifest));
            await using (var paths = Db())
            {
                await Assert.ThrowsAsync<CodeSyncConflictException>(() => Store(paths).ResolveAsync(project, "test", "job", "prepare", default));
            }

            var overwritten = await Sync(manifest, true);
            Assert.Equal("updated", overwritten.Items[0].Status);
            Assert.Equal(first.Items[0].Id, overwritten.Items[0].Id);
            var changed = manifest with
            {
                Workflows = [manifest.Workflows[0] with
                {
                    Steps = [new("agentInput", Instructions: "New review", ResponseField: "review", AgentProvider: "external")]
                }

                ]
            };
            Assert.Equal("updated", (await Sync(changed)).Items[1].Status);
            // The second invalid job fails after the first was saved inside the transaction.
            var invalid = manifest with
            {
                Jobs = [manifest.Jobs[0] with
                {
                    Name = "Changed"
                }, manifest.Jobs[0] with
                {
                    Key = "broken",
                    RetryCount = -1
                }

                ]
            };
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Sync(invalid));
            await using (var check = Db())
            {
                Assert.Equal("Prepare", (await check.Jobs.SingleAsync()).Name);
                Assert.Equal("sdk", (await check.Jobs.SingleAsync()).MapSourceKind);
                Assert.Null((await check.Jobs.SingleAsync()).MapImage);
                Assert.Single(await check.CodePackages.ToListAsync());
            }

            await using (var foreign = Db(Guid.NewGuid()))
            {
                Assert.Empty(await foreign.CodePackages.ToListAsync());
                await Assert.ThrowsAsync<KeyNotFoundException>(() => Store(foreign).ResolveAsync(project, "test", "job", "prepare", default));
                await Assert.ThrowsAsync<KeyNotFoundException>(() => Store(foreign).ApplyAsync(project, manifest, true, default));
            }

            // Omissions retain prior registrations, so reintroducing them cannot bypass conflict checks.
            await Sync(manifest with { Jobs = [], Workflows = [] });
            await using (var edit = Db())
            {
                (await edit.JobChains.SingleAsync()).Name = "UI workflow edit";
                await edit.SaveChangesAsync();
            }

            await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(changed));

            var routed = manifest with
            {
                Version = 2,
                Workflows = [manifest.Workflows[0] with
                {
                    Steps =
                    [
                        new("job", Job: "prepare", Key: "prepare", NextStep: "approval"),
                        new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo", Key: "approval", NextStep: "complete"),
                        new("job", Job: "prepare", When: "eq:approved:true", Key: "complete", NextStep: "$end", ElseStep: "skip"),
                        new("job", Job: "prepare", Key: "skip")
                    ]
                }]
            };
            var routedSync = await Sync(routed, overwrite: true);
            Assert.Equal(first.Items[1].Id, routedSync.Items[1].Id);
            Assert.All((await Sync(routed)).Items, item => Assert.Equal("unchanged", item.Status));
            await using (var reload = Db())
            {
                var graph = await new EfJobChainRepository(reload).GetByIdAsync(first.Items[1].Id);
                Assert.NotNull(graph);
                Assert.Equal(new ChainStageRouting("prepare", "approval", null), graph.Stages[0].Routing);
                Assert.Equal(new ChainStageRouting("complete", "$end", "skip"), graph.Stages[2].Routing);
                Assert.Equal("eq:approved:true", Assert.IsType<ConditionGate>(graph.Stages[2].Gate).Expression);
                var row = await reload.JobChains.SingleAsync(item => item.Id == graph.Id);
                using var stages = JsonDocument.Parse(row.StagesJson);
                Assert.All(stages.RootElement.EnumerateArray(), persisted =>
                {
                    // The legacy reader only checks top-level jobs/action and rejects a stage with neither.
                    Assert.False(persisted.TryGetProperty("jobs", out _));
                    Assert.False(persisted.TryGetProperty("action", out _));
                    Assert.Equal(2, persisted.GetProperty("routingVersion").GetInt32());
                    Assert.True(persisted.GetProperty("namedSdkStage").TryGetProperty("jobs", out _));
                });
                Assert.Throws<ArgumentException>(() => new ChainStage([]));

                var editor = new UpdateJobChainHandler(new EfJobChainRepository(reload), new EfJobRepository(reload, encryption), reload, clock);
                var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    editor.HandleAsync(new UpdateJobChainCommand(graph.Id, graph.Name, null, graph.StepJobIds)));
                Assert.Contains("Update it through SDK code sync", blocked.Message);
            }
			var delayedSteps = routed.Workflows[0].Steps.ToArray();
			delayedSteps[1] = delayedSteps[1] with { DelaySeconds = 300 };
			var delayed = routed with { Version = 3, Workflows = [routed.Workflows[0] with { Steps = delayedSteps }] };
			Assert.Equal("updated", (await Sync(delayed)).Items[1].Status);
			Assert.All((await Sync(delayed)).Items, item => Assert.Equal("unchanged", item.Status));
			await using (var reload = Db())
			{
				var graph = await new EfJobChainRepository(reload).GetByIdAsync(first.Items[1].Id);
				Assert.NotNull(graph);
				Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsType<WaitGate>(graph.Stages[1].Gate).Duration);
				Assert.Equal("complete", graph.Stages[1].Routing!.NextStep);
				Assert.IsType<LoopChainAction>(graph.Stages[1].Action);
			}

			var timedSteps = delayedSteps.ToArray();
			timedSteps[1] = timedSteps[1] with { ResponseTimeoutSeconds = 60, OnTimeoutStep = "skip" };
			var timed = delayed with { Version = 4, Workflows = [delayed.Workflows[0] with { Steps = timedSteps }] };
			Assert.Equal("updated", (await Sync(timed)).Items[1].Status);
			Assert.All((await Sync(timed)).Items, item => Assert.Equal("unchanged", item.Status));
			await using (var reload = Db())
			{
				var graph = (await new EfJobChainRepository(reload).GetByIdAsync(first.Items[1].Id))!;
				Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsType<WaitGate>(graph.Stages[1].Gate).Duration);
				var action = Assert.IsType<LoopChainAction>(graph.Stages[1].Action);
				Assert.Equal(60, action.ResponseTimeoutSeconds);
				Assert.Equal("skip", action.OnTimeoutStep);
				var row = await reload.JobChains.SingleAsync(item => item.Id == graph.Id);
				using var stages = JsonDocument.Parse(row.StagesJson);
				Assert.Equal(3, stages.RootElement[1].GetProperty("routingVersion").GetInt32());
			}

            // A later legacy sync may explicitly replace the graph, but ordinary UI edits cannot drop routes.
            Assert.Equal("updated", (await Sync(manifest)).Items[1].Status);

			var nested = manifest with
			{
				Version = 8,
				Workflows =
				[
					new("order", "Order", null,
					[
						new("subWorkflow", Key: "prepare", NextStep: "approve", ChildWorkflow: "order-check"),
						new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo", Key: "approve")
					]),
					new("order-check", "Order check", null, [new("job", Job: "prepare")])
				]
			};
			var withChild = await Sync(nested);
			Assert.Equal(new[] { "prepare", "order", "order-check" }, withChild.Items.Select(item => item.Key));
			Assert.Equal(first.Items[1].Id, withChild.Items[1].Id);
			Assert.Equal("created", withChild.Items[2].Status);
			Assert.All((await Sync(nested)).Items, item => Assert.Equal("unchanged", item.Status));

			await using (var childDb = Db())
			{
				var graph = (await new EfJobChainRepository(childDb).GetByIdAsync(withChild.Items[1].Id))!;
				Assert.Equal(withChild.Items[2].Id, Assert.IsType<SubWorkflowChainAction>(graph.Stages[0].Action).WorkflowId);
				await childDb.JobChains.Where(item => item.Id == withChild.Items[2].Id).ExecuteDeleteAsync();
			}

			await Assert.ThrowsAsync<CodeSyncConflictException>(() => Sync(nested));
			var restoredChild = await Sync(nested, overwrite: true);
			Assert.Equal("updated", restoredChild.Items[1].Status);
			Assert.Equal("created", restoredChild.Items[2].Status);
			Assert.NotEqual(withChild.Items[2].Id, restoredChild.Items[2].Id);
			Assert.All((await Sync(nested)).Items, item => Assert.Equal("unchanged", item.Status));
			await using (var restoredDb = Db())
			{
				var graph = (await new EfJobChainRepository(restoredDb).GetByIdAsync(withChild.Items[1].Id))!;
				Assert.Equal(restoredChild.Items[2].Id, Assert.IsType<SubWorkflowChainAction>(graph.Stages[0].Action).WorkflowId);
			}
			await Assert.ThrowsAsync<ArgumentException>(() => Sync(nested with { Package = "foreign", Workflows = [nested.Workflows[0]] }));

            var invocationRequest = new WorkloadRunRequest(null, "{\"customer\":\"Ada\"}", new Dictionary<string, string> { ["SECRET"] = "must-not-be-dispatched" }, [], Guid.NewGuid().ToString(), null, null, null, ProjectId: project, SdkPackage: "test", SdkFunction: "prepare");
            Guid invocationId;
            await using (var enqueue = Db())
            {
                invocationId = await new EfSdkWorkQueue(enqueue, encryption).EnqueueAsync(invocationRequest, default);
                var stored = await enqueue.Set<SdkInvocationRow>().SingleAsync();
                Assert.DoesNotContain("Ada", stored.Input);
                Assert.DoesNotContain("must-not-be-dispatched", JsonSerializer.Serialize(stored));
            }

            async Task<SdkInvocation?> Claim(Guid? scopeTenant = null)
            {
                await using var db = Db(scopeTenant);
                return await new EfSdkWorkQueue(db, encryption).ClaimAsync(project, "test", default);
            }

            Assert.Null(await Claim(Guid.NewGuid()));
            var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Claim()));
            var invocation = Assert.Single(claims, claim => claim is not null)!;
            Assert.Equal(invocationId, invocation.Id);
            Assert.Equal("Ada", invocation.Input.GetProperty("customer").GetString());
            var output = JsonSerializer.Deserialize<JsonElement>("{\"done\":true}");
            await using (var finish = Db())
            {
                var queue = new EfSdkWorkQueue(finish, encryption);
                Assert.False(await queue.CompleteAsync(project, invocation.Id, Guid.NewGuid(), output, null, default));
                Assert.False(await queue.CompleteAsync(Guid.NewGuid(), invocation.Id, invocation.Lease, output, null, default));
                Assert.True(await queue.HeartbeatAsync(project, invocation.Id, invocation.Lease, default));
                Assert.True(await queue.CompleteAsync(project, invocation.Id, invocation.Lease, output, null, default));
                Assert.True(await queue.CompleteAsync(project, invocation.Id, invocation.Lease, output, null, default));
                Assert.False(await queue.CompleteAsync(project, invocation.Id, invocation.Lease, invocation.Input, null, default));
                Assert.Equal(output.GetRawText(), (await queue.ResultAsync(invocation.Id, default))!.Artifact);
            }

            await using (var expiry = Db())
            {
                var queue = new EfSdkWorkQueue(expiry, encryption);
                var staleId = await queue.EnqueueAsync(invocationRequest with { CorrelationId = Guid.NewGuid().ToString() }, default);
                var stale = (await queue.ClaimAsync(project, "test", default))!;
                await expiry.Set<SdkInvocationRow>().Where(x => x.Id == staleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
                Assert.False(await queue.HeartbeatAsync(project, stale.Id, stale.Lease, default));
                Assert.Equal(1, (await queue.ResultAsync(stale.Id, default))!.ExitCode);
                Assert.False(await queue.CompleteAsync(project, stale.Id, stale.Lease, output, null, default));
                Assert.Null(await queue.ClaimAsync(project, "test", default));
                var cancelledRequest = invocationRequest with
                {
                    CorrelationId = Guid.NewGuid().ToString()
                };
                await queue.EnqueueAsync(cancelledRequest, default);
                Assert.True(await queue.CancelAsync(cancelledRequest.CorrelationId, default));
                Assert.Null(await queue.ClaimAsync(project, "test", default));
            }
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", connection);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
