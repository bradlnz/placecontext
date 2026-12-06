# Data platform and modelling requirements

PlaceContext should take operational data from source to a versioned model that SQL, workflows, and people can use. Project tables are the durable data layer. Queues carry work, and search and vector indexes remain rebuildable from approved data.

## What exists today

[Project data](../src/PlaceContext.Host/Wiki/project-data.md) already supports connected sources and event feeds, field selection and basic preparation, project SQL tables and saved queries, typed output mappings, entity views and relationships, and SQL charts. The **Query Data** step can pass selected results into a workflow as evidence. These pieces do not yet constitute the versioned modelling and publication contract below.

## First slice: model orders from two sources

Read synthetic customers from PostgreSQL and orders from an event feed. Define `customers` and `orders` in an editable, exportable model. Preview how source fields map to column names and types, link `orders.customer_id` to `customers.id`, and publish valid records as queryable project tables. Route only unmatched or invalid orders for review. An operator must be able to see what was rejected, why, and which model revision produced the row used in a workflow.

| Requirement | Acceptance |
| --- | --- |
| Model contract | Define typed fields, nullability, stable primary keys and explicit relationships. Save a draft, preview it and publish it as a named revision. Export deterministic YAML with no credentials or records; import it into a disposable project. |
| Mapping and validation | Map selected source fields and apply explicit casts and normalisation. Check required values, duplicate keys and references before publication. Excluded fields never reach downstream outputs; rejected records carry a reason and are kept out of the published model. |
| Repeatable ingestion | Distinguish event retries, upstream updates and explicit deletes. Replaying an identical input under the same model revision creates no duplicate rows or downstream runs. Retain the previous published data if a batch fails before publication. |
| Query and lineage | Browse and query published tables with bounded, read-only SQL. A published row or an exception can be traced to source record identity, processing run and model revision. Distinguish this targeted evidence trail from full column-level lineage. |
| Safe changes | Show a model diff before publishing. Additive changes can be published without breaking existing queries; incompatible key/type changes are rejected unless an explicit migration is reviewed and tested. Keep the previous revision available for comparison. |
| Isolation and operations | Keep model, data and run visibility scoped to the owning project. Use least-privilege access, audit metadata rather than row values, bound query time and result size, and verify a synthetic restore. Test managed and customer-provided PostgreSQL separately; do not silently fall back between them. |

Prove this with a small disposable fixture: one valid order, one bad type, one missing customer, one excluded field, a retry and an explicit update/delete. Verify valid SQL output, no duplicate downstream actions and a run receipt tied to its input revision. Test an incompatible model edit and a second isolated project. Use mocks for notifications and external actions.

## Not in the first slice

Do not build a new warehouse engine, CDC, cross-tenant joins, or a full enterprise catalogue for this slice. Start with the existing Sources, Tables, Entities, Data Map and workflow surfaces. Measure ingest freshness, query latency and recovery on the pilot before publishing a capacity or availability claim.
