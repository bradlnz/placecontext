# Ecommerce demo

## Industrial site monitoring demo

```sh
python3 scripts/demo/seed_site_monitoring.py          # preview; no database changes
python3 scripts/demo/seed_site_monitoring.py --apply  # populate and verify the local demo
python3 scripts/demo/seed_site_monitoring.py --verify # read-only query checks
```

Creates **SiteWatch · Industrial monitoring demo** in the default workspace of
`devcontext-validation-postgres`. The local app must have run its migrations.
Open the dashboard URL printed by the script. All 20 SQL widgets are pinned for
existing workspace users and also available in Charts, with their queries in Data.
The dashboard loads 15 initially; scroll down or choose **Load more charts** for all 20.

The fictional dataset contains 12 industrial sites, 240 assets, 518,400 hourly
asset readings, 25,920 environmental readings, roughly 3,240 shifts, and 1,800
alerts across 90 days. Four counters, three gauges, and thirteen charts cover
fleet availability, inductions, inspections, energy, water, temperature, dust,
noise, staffing and alerts. Each widget queries the underlying tables on refresh.
Times are UTC; the final day can be partial. Workforce counts represent shift
attendances, not unique people. The dataset is historical and synthetic; it does
not poll sensors. Environmental values are illustrative, not safety thresholds.

The seed uses an isolated project/schema, deterministic IDs, the original time
anchor, and a transaction. Reruns preserve rows, charts, views and user dashboard
edits. Newly created workspace users can pin the saved charts themselves.
The script's `--verify` checks all 20 SQL result shapes and gauge ranges.
For the real-browser smoke check, set `PC_PROJECT_ID` to the printed project ID and
run `node tests/browser/site-monitoring.browser.mjs` with Playwright installed
(or set `PLAYWRIGHT_MODULE` to an existing installation's `index.mjs`).

## Ecommerce seed

For separate PostgreSQL, MySQL, SQL Server, RabbitMQ, and Redis source fixtures, see
[Local demo sources](../../deploy/demo-sources/README.md).

Seeds a separate **Harbour & Pine · Ecommerce demo** project in the default workspace of the local `devcontext-validation-postgres` development container. The app's database migrations must already have run.

```sh
python3 -m unittest discover -s scripts/demo -p 'test_*.py'
python3 scripts/demo/seed_ecommerce.py         # validate and preview counts
python3 scripts/demo/seed_ecommerce.py --apply # populate the local database
```

Includes 2,000 customers, 180 products, 8,000 orders, about 24,000 order lines, payments, shipments, returns, inventory, and support tickets across six months. Five reporting views, eight saved queries, and six dashboard charts help explore the data. Prices are in AUD; monetary columns use integer cents, and order totals include GST.

Six workflows use eight editable Python jobs with 360 simulated workflow runs and linked job logs/results. Historical outputs are explicitly marked simulated. New runs process an embedded 25-order sample without external connections; they do not update the business tables, charge cards, issue refunds, or send messages. Run artifacts are attached to job results, not uploaded to the global artifact store. Charts retain SQL definitions and refresh from the underlying tables in Analytics and the dashboard.

The script uses deterministic IDs and a transaction. Reruns preserve existing rows and views, including edits, and reuse the original project's timestamp. It creates an isolated project schema and database role; it never clears existing projects or data. Fictional customer emails use `example.test`.

Open the dashboard URL printed after seeding, or select **Harbour & Pine · Ecommerce demo** in the project menu. Use **Charts** for reporting, **Runs** for recent activity, **Data** for SQL and saved queries, and **Workflows** for the canvas and run history.
