using Microsoft.EntityFrameworkCore;
using Npgsql;
using PlaceContext.Domain.Entities;
using PlaceContext.Infrastructure.Persistence;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

public sealed class DashboardJobActivityPostgresTests
{
	[ChainInputResumeTests.PostgresFact]
	public async Task Shows_only_project_jobs_and_unexpired_actionable_approvals()
	{
		var schema = "action_board_" + Guid.NewGuid().ToString("N");
		var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES"))
		{
			SearchPath = schema
		}.ConnectionString;
		await using var connection = new NpgsqlConnection(cs);
		await connection.OpenAsync();
		await using var setup = new NpgsqlCommand($"""
			CREATE SCHEMA {schema};
			{PostgresProjectAccess.Schema}
			CREATE TABLE jobs ("Id" uuid PRIMARY KEY,"TenantId" uuid,"ProjectId" uuid,"Name" text);
			CREATE TABLE job_runs ("Id" uuid PRIMARY KEY,"TenantId" uuid,"JobId" uuid,"ProjectId" uuid,
				"Status" text,"StartedAt" timestamptz,"FinishedAt" timestamptz);
			CREATE TABLE execution_approvals ("TenantId" uuid,"ProjectId" uuid,"RunId" uuid,"Status" text,"ExpiresAt" timestamptz);
			""", connection);
		await setup.ExecuteNonQueryAsync();

		try
		{
			var tenant = new FakeCurrentTenant(Guid.NewGuid());
			var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options;
			await using var db = new AppDbContext(options, tenant);
			var now = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
			var project = Guid.NewGuid();
			var busy = await SeedAsync(tenant.TenantId, project, "Running", now.AddMinutes(-10));
			var queued = await SeedAsync(tenant.TenantId, project, "Queued", now.AddMinutes(-1));
			var done = await SeedAsync(tenant.TenantId, project, "Succeeded", now.AddMinutes(-1));
			var foreignProject = await SeedAsync(tenant.TenantId, Guid.NewGuid(), "Running", now.AddMinutes(-1));
			var foreignTenant = await SeedAsync(Guid.NewGuid(), project, "Running", now.AddMinutes(-1));
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				INSERT INTO execution_approvals VALUES
				({tenant.TenantId},{project},{busy},'Pending',{now.AddMinutes(8)}),
				({tenant.TenantId},{project},{busy},'Pending',{now.AddMinutes(3)}),
				({tenant.TenantId},{project},{queued},'Pending',{now}),
				({tenant.TenantId},{project},{queued},'Approved',{now.AddMinutes(5)}),
				({tenant.TenantId},{project},{done},'Pending',{now.AddMinutes(2)});
				""");

			var reader = new DbDashboardJobActivityReader(db);
			var reviewer = await reader.ListAsync(project, now, includeApprovals: true, default);
			Assert.Equal(new[] { busy, queued }, reviewer.Select(row => row.RunId));
			Assert.Equal(now.AddMinutes(3), reviewer[0].ApprovalDeadline);
			Assert.Equal(JobRunStatus.Queued, reviewer[1].Status);
			Assert.Null(reviewer[1].ApprovalDeadline);
			Assert.DoesNotContain(reviewer, row => row.RunId == foreignProject || row.RunId == foreignTenant);

			var observer = await reader.ListAsync(project, now, includeApprovals: false, default);
			Assert.Equal(new[] { queued, busy }, observer.Select(row => row.RunId));
			Assert.All(observer, row => Assert.Null(row.ApprovalDeadline));

			async Task<Guid> SeedAsync(Guid owner, Guid scope, string status, DateTimeOffset started)
			{
				var jobId = Guid.NewGuid();
				var runId = Guid.NewGuid();
				await db.Database.ExecuteSqlInterpolatedAsync($"""
					INSERT INTO jobs VALUES ({jobId},{owner},{scope},'Fixture job');
					INSERT INTO job_runs VALUES ({runId},{owner},{jobId},{scope},{status},{started},
						{(status == "Succeeded" ? (DateTimeOffset?)now : null)});
					""");
				return runId;
			}
		}
		finally
		{
			await using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
			await cleanup.ExecuteNonQueryAsync();
		}
	}
}
