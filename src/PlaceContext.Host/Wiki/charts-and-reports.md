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

Analytics uses the same visualization options as the Dashboard below. Pick the saved default
in the SQL editor, or switch views on a chart without rerunning its query.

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

Choose **Dashboard → Add chart**, then select an entity or table and a field. The
picker offers compatible chart types based on the field's database type. Its
miniatures use sample data. **Continue to SQL** opens an editable read-only
starter query without running it. Use **Write SQL instead** for custom queries
or chart types. The chosen visualization is saved with
the query. The view menu on the tile switches to other compatible views without rerunning
the query or changing the saved default. A dashboard shows the first 15 unhidden charts
in the saved order. Scroll to the bottom or choose **Load more charts** for the next
15, up to 45 saved charts per dashboard. Charts that have not been loaded don't run
their SQL on refresh.

| Views | Query shape |
| --- | --- |
| Line, Area, Time bars | Return ordered ISO 8601 timestamps with explicit offsets for a time axis, plus numeric series. |
| Bars, Stacked bars | Return one label and one or more numeric values per row. Stacks require non-negative values. |
| Stat, Gauge, Bar gauge | Stat shows one number. Gauge takes one percentage (0–100). Bar gauge takes one percentage per label. |
| Pie, Donut | Return one non-negative value per category. |
| Histogram | Return one column of raw numeric samples. The chart counts values into equal-width buckets. |
| Heatmap | Return a time bucket or category label and non-negative numeric series. All cells share the same intensity scale. |
| State timeline, Status history | Return ordered, evenly spaced time buckets and state codes: 0 down, 1 degraded, 2 healthy. Timeline joins adjacent identical states; Status history shows each bucket. |
| Trend, XY scatter | Return a numeric X column first, followed by numeric Y columns. Order by X for a connected trend line. |
| Candlestick | Return a label, then numeric columns named `open`, `high`, `low`, and `close` in that order. |
| Table | Shows the chart's underlying labels and numeric values. |

Return at most 24 rows and aggregate in SQL first if needed. Dashboard charts display up to
three numeric series, except Candlestick, which takes four. Do not replace missing data with
zero unless zero is the intended business value.

### Heatmap colours and count thresholds

**Add chart → Heatmap** starts with record counts by day for date and timestamp fields,
or by value for categorical fields.

Heatmaps use green for low values, amber for the midpoint, and red for high values on
the panel's visible 0-to-maximum scale. Colour represents relative magnitude, not
health. Use the labelled cells or Table view to inspect exact values.

For a **Stat** or **Gauge**, return optional `warning_at` and `critical_at` columns
alongside one non-negative numeric value. Values below warning are green (Normal),
values at or above warning are amber (Warning), and values at or above critical are
red (Critical). A compact gauge shows the current value on its inner arc and these
thresholds on the outer ring. Without thresholds, the count is not assigned a status. A gauge
defaults to 0–100% when no `gauge_max` is set. Set `gauge_max` to use counts instead;
values over its maximum remain visible as numbers even though the arc is full.

```sql
SELECT count(*) AS failed_orders, 10 AS warning_at, 25 AS critical_at, 50 AS gauge_max
FROM orders
WHERE status = 'failed';
```
