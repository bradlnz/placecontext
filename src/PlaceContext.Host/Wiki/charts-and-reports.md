# Charts and analytics

*Turn job results and project data into readable views.*

## Job output

Choose the job's return type to control its primary artifact:

| Return type | Result |
|---|---|
| **JSON** | Stored as JSON and displayed in a readable form |
| **Table** | Rendered as an HTML table report |
| **Chart** | Rendered as a chart artifact |
| **HTML** | Stored as an openable HTML document |
| **CSV** | Stored as a downloadable CSV |
| **Text** | Stored as plain text |
| **PDF / Image / Video** | Stores the matching file written by the job |

JSON results containing a small numeric series can also be charted directly in the run detail.
Keep standard output clean and send diagnostic messages to standard error.

## SQL analytics

Open **Data → Analytics** to create charts from project tables. A chart uses a read-only `SELECT`:

```sql
SELECT status, count(*)
FROM jobs
GROUP BY status
ORDER BY status;
```

The first column supplies labels and numeric columns supply the series. Charts can be displayed
as bar, line, or pie charts in Analytics.

Charts load their renderer on demand. Keep queries small and aggregate the data before charting it;
the page can display the chart as soon as its data and renderer are ready.

### TV mode

Choose **TV mode** in Analytics to present the current dashboard without navigation or
editing controls. Charts expand for a large display, and the existing live refresh keeps
running every 10 seconds. The header shows whether live refresh is active or paused.
Use **Exit TV mode** or **Escape** to return to the normal view.

The browser enters fullscreen when permitted. Otherwise the presentation fills the app
window. Dashboards with many charts remain scrollable; TV mode does not rotate charts
or change your live-refresh preference.

## Dashboard counts and charts

Choose **Dashboard → Add SQL chart**. Use a read-only query against a project table.
A single number opens as a compact count card. A result with labels and values opens
as a chart. Switch between Number (when available), Line, Bars and Table without
rerunning the query.

For example, with an `orders` table:

```sql
-- Orders awaiting review (Number)
SELECT count(*) AS orders FROM orders WHERE status = 'flagged';

-- Orders by outcome (Bars or Table)
SELECT status, count(*) AS orders
FROM orders
GROUP BY status
ORDER BY status
LIMIT 24;
```

For a Line view, group by ordered time buckets and return at most 24 rows.
