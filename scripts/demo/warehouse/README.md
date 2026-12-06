# Publish one shared warehouse metric

This disposable PostgreSQL example is a first modelling slice, not a production
connector or a native model editor. It separates a typed published orders model
from the orders feed and exposes one metric for both Analytics and Query data.

## Set up a disposable project

Provision an empty PostgreSQL database with a dedicated non-superuser owner,
connect it to a dedicated PlaceContext sandbox project, and apply
[orders-v1.sql](orders-v1.sql) once as that owner in the schema used by the
project connection. Do not use a production project or grant superuser.
This example defines its own names and does not modify existing tables.

```bash
psql --set ON_ERROR_STOP=1 --file orders-v1.sql
psql --set ON_ERROR_STOP=1 --file test-orders-v1.sql
```

Set the standard PostgreSQL connection parameters for the disposable database
outside shell history. The test uses synthetic rows and rolls them back.

The model is one paid order per order ID, in AUD cents. The source adapter must
provide strictly increasing versions **per order**, including deletes. Model
version `orders-v1` is distinct from the publication revision, which increments
on each accepted change. The source timestamp records the latest accepted
observation, not a guarantee all upstream records have arrived. The app does
not need new credentials or permissions beyond the SQL project connection;
for shared deployments, provision and verify separate least-privilege reader and
writer roles before using this pattern. The function runs as its invoker.

## Read it in both places

Add a synthetic customer and event using the project owner:

```sql
INSERT INTO warehouse_customers_v1 VALUES ('demo-customer');
SELECT publish_warehouse_order_v1(
    'demo-order', 1, '2026-12-06 15:00Z',
    'demo-customer', '2026-12-06 15:00Z', 1000, false
);
```

In **Data → Analytics**, create a SQL chart with this query. In a workflow,
create a **Query data** step and use the same SQL to return the metric from
the same view. Both should report 1,000 cents for 7 December Brisbane time.

```sql
SELECT business_day, paid_order_total_cents
FROM warehouse_daily_paid_orders_v1
ORDER BY business_day DESC
LIMIT 24
```

To record lineage and check freshness before acting, the workflow can additionally
read `model_version`, `publication_revision`, `published_at`,
`source_observed_at`, and `refresh_failed` from that view. Stop before acting
if a refresh was rejected. The chart shows the last published value; it does
not yet render the model's freshness state automatically.

The acceptance fixture covers duplicate deliveries, late corrections, invalid
records, conflicting versions, deletes, and replay of an older correction after
a delete. A rejected event retains the previous measurement and marks the
publication as failed; a newer valid event clears that state. Transport errors
and database outages need independent monitoring, and tombstones are retained to
prevent stale events resurrecting deleted orders. This fixture accepts one
event per call; it does not perform source sync or implement full history,
arbitrary dimensions, BI access policy, or cross-project serving.
