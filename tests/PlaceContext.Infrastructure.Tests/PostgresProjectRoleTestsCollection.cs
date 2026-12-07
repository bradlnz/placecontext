namespace PlaceContext.Infrastructure.Tests;

// Role provisioning and DROP OWNED can update the same PostgreSQL catalog
// entries even when tests use distinct project schemas.
[CollectionDefinition(PostgresProjectRoleTestsCollection.Name, DisableParallelization = true)]
public sealed class PostgresProjectRoleTestsCollection
{
	public const string Name = "PostgreSQL project role lifecycle";
}
