using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class ChainRunPollingTests
{
    [ChainInputResumeTests.PostgresFact]
    public async Task Poll_only_loads_changed_details_from_bounded_tenant_history()
    {
        var schema = "chain_poll_" + Guid.NewGuid().ToString("N");
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES"))
        {
            SearchPath = schema
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using (var setup = new NpgsqlCommand($"""
            CREATE SCHEMA {schema};
            {PostgresProjectAccess.Schema}
            CREATE TABLE chain_runs (
              "Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL, "ChainId" uuid NOT NULL, "ProjectId" uuid NOT NULL,
              "ChainName" text NOT NULL, "Status" text NOT NULL, "StepsJson" text NOT NULL, "FinalOutput" text,
              "StartedAt" timestamptz NOT NULL, "FinishedAt" timestamptz, "ResumeAt" timestamptz,
              "ResumeStageIndex" integer, "ContinuationClaimedBy" text, "ContinuationClaimedAt" timestamptz,
              "ContinuationOverrides" text, "InputRequest" text, "InitiatedBy" uuid);
            """, connection))
        {
            await setup.ExecuteNonQueryAsync();
        }
        try
        {
            var commands = new ReadCommands();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).AddInterceptors(commands).Options;
            var tenant = new FakeCurrentTenant(Guid.NewGuid());
            var otherTenant = new FakeCurrentTenant(Guid.NewGuid());
            var now = DateTimeOffset.UtcNow;
            var chain = JobChain.Create(Guid.NewGuid(), "workflow", null, new[] { Guid.NewGuid() }, now);
            var older = ChainRun.Start(chain, new[] { "action" }, now.AddMinutes(-1));
            var recent = ChainRun.Start(chain, new[] { "action" }, now);
            await using var owner = new AppDbContext(options, tenant);
            var runs = new EfChainRunRepository(owner, new FakeDataEncryptor());
            await runs.AddAsync(older);
            await runs.AddAsync(recent);
            await owner.SaveChangesAsync();
            await using var other = new AppDbContext(options, otherTenant);
            var otherRuns = new EfChainRunRepository(other, new FakeDataEncryptor());
            var foreign = ChainRun.Start(chain, new[] { "action" }, now.AddMinutes(1));
            await otherRuns.AddAsync(foreign);
            await other.SaveChangesAsync();

            var first = Assert.Single(await runs.PollForChainAsync(chain.Id, 1, new Dictionary<Guid, string>()));
            Assert.Equal(recent.Id, first.Id);
            Assert.Equal(ChainRunStatus.Running, first.Run!.Status);
            var known = Revisions(first);
            commands.Sql.Clear();
            Assert.Equal(first with { Run = null }, Assert.Single(await runs.PollForChainAsync(chain.Id, 1, known)));
            var idlePoll = Assert.Single(commands.Sql);
            Assert.DoesNotContain("StepsJson", idlePoll);
            Assert.DoesNotContain("FinalOutput", idlePoll);
            Assert.DoesNotContain("InputRequest", idlePoll);

            await using var worker = new AppDbContext(options, tenant);
            var workerRuns = new EfChainRunRepository(worker, new FakeDataEncryptor());
            var progress = (await workerRuns.GetByIdAsync(recent.Id))!;
            progress.SetCurrentPayload("new evidence without a status change");
            await workerRuns.UpdateAsync(progress);
            await worker.SaveChangesAsync();
            var evidence = Assert.Single(await runs.PollForChainAsync(chain.Id, 1, known));
            Assert.NotEqual(first.Revision, evidence.Revision);
            Assert.Equal(ChainRunStatus.Running, evidence.Run!.Status);
            Assert.Equal("new evidence without a status change", evidence.Run.FinalOutput);

            // Input/worker updates use SQL directly; their revisions must invalidate the UI cache too.
            await worker.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE chain_runs SET "Status" = 'AwaitingInput', "InputRequest" = {"{}"}
                WHERE "Id" = {recent.Id}
                """);
            var paused = Assert.Single(await runs.PollForChainAsync(chain.Id, 1, Revisions(evidence)));
            Assert.Equal(ChainRunStatus.AwaitingInput, paused.Run!.Status);
            Assert.Equal("{}", paused.Run.InputRequestJson);
            await worker.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE chain_runs SET "Status" = 'Cancelled', "InputRequest" = NULL WHERE "Id" = {recent.Id}
                """);
            var cancelled = Assert.Single(await runs.PollForChainAsync(chain.Id, 1, Revisions(paused)));
            Assert.Equal(ChainRunStatus.Cancelled, cancelled.Run!.Status);
            Assert.Equal(first.Id, cancelled.Id);
            Assert.Equal(foreign.Id, Assert.Single(await otherRuns.PollForChainAsync(chain.Id, 1, known)).Id);
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private sealed class ReadCommands : DbCommandInterceptor
    {
        public List<string> Sql { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Sql.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static Dictionary<Guid, string> Revisions(ChainRunPollSnapshot snapshot)
        => new() { [snapshot.Id] = Assert.IsType<string>(snapshot.Revision) };
}
