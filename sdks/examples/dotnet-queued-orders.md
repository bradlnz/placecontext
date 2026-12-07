# Queue to Artifacts with the .NET SDK

This demo uses a disposable PlaceContext project. A .NET SDK workflow takes
synthetic orders from a named queue, tags each order, and writes the mapped
result to a project table. No model account is needed. The recording used a
sandbox build of PlaceContext and the matching SDK source. For the mapping
and dashboard steps, use a build that includes data labels and the chart picker.

**`Orders.cs`**

```csharp
using PlaceContext.Sdk;

[Workflow("order", Name = "Order intake (.NET)")]
[Queue("order-intake", Name = "Order intake", Enabled = true)]
public sealed class Orders
{
	[Job("validate-order"), Step("validate", NextStep = "record")]
	public static OrderReceived Validate(string orderId, string region, int quantity)
		=> new(orderId, region, quantity);

	[Job("record-order"), Step("record", NextStep = "$end")]
	public static OrderRecorded Record(string orderId, string region, int quantity)
		=> new(orderId, region, quantity, quantity >= 5 ? ["needs-review"] : ["standard"]);
}
```

Put each record in its own file: `OrderReceived.cs` declares
`public sealed record OrderReceived(string OrderId, string Region, int Quantity);`
and `OrderRecorded.cs` declares
`public sealed record OrderRecorded(string OrderId, string Region, int Quantity, string[] Tags);`.

In `Program.cs`, run
`await new PlaceContextApp("orders-dotnet").Register<Orders>().RunAsync(args);`
with `using PlaceContext.Sdk;`. Follow the
[.NET worker setup](dotnet-release-approval.md#run-the-workflow-in-the-portal)
to sync the package and start its worker.

1. In **Data → Data map**, map the `record-order` job to `mapped_orders`. Map
   `orderId` to `order_id` (text), `region` to `region` (text), and `quantity`
   to `quantity` (integer). Map `tags` to `data_labels` using the **Labels**
   field and add the fixed label `queue-intake`.
2. In **Queues**, get the **Order intake** queue ID. Use a personal API token
   with queue-submit access in the disposable project. Set the URL, queue ID,
   and token in your shell without saving the token in source.

   ```sh
   curl --fail-with-body -sS "$PLACECONTEXT_URL/api/v1/queues/$QUEUE_ID/messages" \
     -H "Authorization: Bearer $PLACECONTEXT_USER_TOKEN" \
     -H "Content-Type: application/json" \
     -H "Idempotency-Key: ORD-1042" \
     --data '{"orderId":"ORD-1042","region":"Brisbane","quantity":7}'
   ```

3. Open the workflow run from the queue receipt. Once it succeeds and the map
   has ingested the result, query the project data:

   ```sql
   SELECT order_id, region, quantity
   FROM mapped_orders
   WHERE data_labels @> '["needs-review"]'::jsonb
   ORDER BY order_id;
   ```

   The sample order matches. Orders with fewer than five units have the
   `standard` label instead. The recording submits 24 synthetic orders across
   Brisbane, Melbourne, Perth and Sydney. Use the same predicate in a dashboard count or group by
   `region` to show where orders are coming from.

## Add dashboard charts

In **Dashboard → Add chart**, choose the `mapped_orders` table and the
`region` field, select **Bars**, and review the starter query before saving.
For a heatmap, choose **Write SQL instead**, set the visualization to
**Heatmap**, and use both labels as separate count series:

```sql
SELECT region,
       count(*) FILTER (WHERE data_labels @> '["needs-review"]'::jsonb) AS "Needs review",
       count(*) FILTER (WHERE data_labels @> '["standard"]'::jsonb) AS "Standard"
FROM mapped_orders
GROUP BY region
ORDER BY region;
```

For an order count, select `mapped_orders` and `order_id`, then choose
**Count**. The starter query counts non-null order IDs and displays a Stat.

For a capacity gauge, select the numeric `quantity` field and choose
**Gauge**. The starter totals the field and proposes a scale and thresholds.
Replace the starter SQL with these fixed thresholds for the demo:

```sql
SELECT sum(quantity) AS units,
       100 AS warning_at,
       140 AS critical_at,
       160 AS gauge_max
FROM mapped_orders;
```

The demo batch totals 119 of 160 units, putting the dashboard gauge in the
warning band alongside the order counts.

## Generate an order summary from the mapped order

The recording registers `mapped_orders` as an Orders entity. A demo adapter
reads back `ORD-1042` through the registered entity API and posts this event to
a second SDK-defined queue:

```json
{"eventType":"entity.created","orderId":"ORD-1042","region":"Brisbane","quantity":7,"labels":["queue-intake","needs-review"]}
```

The second .NET workflow generates a one-page PDF with the order value, location,
quantity and reason for review. The recording uses the existing PlaceContext
Context logo. Return the PDF as an embedded artifact in the SDK job result:

```csharp
return new SummaryWritten(orderId, eventType,
	[new SummaryAttachment("order-summary.pdf", Convert.ToBase64String(pdfBytes))]);
```

Put the two result types in their own files: `SummaryWritten.cs` declares
`public sealed record SummaryWritten(string OrderId, string EventType, SummaryAttachment[] Artifacts);`
and `SummaryAttachment.cs` declares
`public sealed record SummaryAttachment(string FileName, string Base64);`.

With [S3-compatible object storage configured](../../deploy/release/README.md),
PlaceContext stores the attachment. Open the completed workflow run and select
**Artifacts → order-summary.pdf** to preview it. The adapter submits the event
explicitly; this example does not rely on a built-in entity creation trigger.
