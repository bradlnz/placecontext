using Microsoft.Extensions.Configuration;
using Npgsql;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Infrastructure.ProjectData;
using PlaceContext.TestSupport;

namespace PlaceContext.Infrastructure.Tests;

[Collection(PostgresProjectRoleTestsCollection.Name)]
public sealed class DataMappingLabelsPostgresTests
{
	[ChainInputResumeTests.PostgresFact]
	public async Task Newly_mapped_labels_are_queryable_without_rewriting_existing_rows()
	{
		var connectionString = Environment.GetEnvironmentVariable("PLACECONTEXT_TEST_POSTGRES")!;
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["PlaceContext:ConnectionString"] = connectionString,
		}).Build();
		var projectId = Guid.NewGuid();
		var schema = SqlProjectDataStore.SchemaFor(projectId);
		var clock = new FakeClock(DateTimeOffset.UtcNow);
		var store = new SqlProjectDataStore(config);
		var repository = new InMemoryDataMappingRepository();
		var mapSpec = new MapSpec("test", ["{}"], new Dictionary<string, string>());
		var job = Job.Create(projectId, "label-source", null, mapSpec, null, 1,
			new ExitCodePolicy([0], []), clock.UtcNow);
		var fields = new[] { new DataFieldMapping("id", "id", "integer") };
		var mapping = DataMapping.Create(projectId, job.Id, "mapped_orders", null, fields, clock.UtcNow);
		await repository.AddAsync(mapping);
		var ingest = new DataMappingIngestionService(repository, store, clock);

		JobRun Run(string payload)
		{
			var run = JobRun.Start(job.Id, job.ProjectId, clock.UtcNow, WorkloadSnapshot.From(mapSpec, null, 1));
			run.Complete([new ShardResult(0, 0, WorkloadOutcome.Succeeded, payload, "ok")], null, clock.UtcNow);
			return run;
		}

		try
		{
			await ingest.IngestAsync(job, Run("""[{"id":1}]"""));
			var labels = new DataFieldMapping("meta.tags", "data_labels", "labels", ["  Imported  "]).ThrowIfInvalid();
			mapping.Update("mapped_orders", null, [.. fields, labels], true, clock.UtcNow);
			await repository.UpdateAsync(mapping);

			await ingest.IngestAsync(job, Run("""
				[{"id":2,"meta":{"tags":[" Needs-Review ", "needs-review", 42, "IMPORTED"]}},
				 {"id":3,"meta":{"tags":"routine"}},{"id":4}]
				"""));

			var matches = await store.QueryAsync(projectId, """
				SELECT id FROM mapped_orders
				WHERE data_labels @> '["imported", "needs-review"]'::jsonb
				ORDER BY id
				""");
			Assert.Equal("2", Assert.Single(matches.Rows)[0]);
			var rows = await store.QueryAsync(projectId, """
				SELECT id, data_labels::text FROM mapped_orders ORDER BY id
				""");
			Assert.Equal(4, rows.Rows.Count);
			Assert.Null(rows.Rows[0][1]);
			Assert.Equal("[\"imported\", \"needs-review\"]", rows.Rows[1][1]);
			Assert.Equal("[\"imported\", \"routine\"]", rows.Rows[2][1]);
			Assert.Equal("[\"imported\"]", rows.Rows[3][1]);
		}
		finally
		{
			NpgsqlConnection.ClearAllPools();
			await using var owner = new NpgsqlConnection(connectionString);
			await owner.OpenAsync();
			await new NpgsqlCommand($"""DROP SCHEMA IF EXISTS "{schema}" CASCADE; DROP OWNED BY "{schema}"; DROP ROLE "{schema}" """, owner).ExecuteNonQueryAsync();
		}
	}
}
