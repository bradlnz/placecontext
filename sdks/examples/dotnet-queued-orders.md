# Demo: From intake queue to artifacts

This demo uses a disposable PlaceContext project. A .NET SDK workflow takes
synthetic orders from a named queue, verifies a proposed label, and writes
approved labels to a project table. The recording used the matching SDK source
and simulated Noul scores. For live verification, add your
[TypeSafe API key](https://docs.typesafe.ai/introduction/quickstart) to the
project Vault as `TYPESAFE_API_KEY`. The example selects Jev in code. See
[Jev setup](../../docs/job-chain-inputs.md#jev-verification-in-an-agent-step).

Create a .NET 10 console project and add the SDK:

```sh
dotnet new console -n OrdersDemo
cd OrdersDemo
dotnet add package PlaceContext.Sdk --version 0.5.0
```

**`Orders.cs`**

```csharp
using PlaceContext.Sdk;

[Workflow("order", Name = "Order intake (.NET)")]
[Queue("order-intake", Name = "Order intake", Enabled = true)]
public sealed class Orders
{
	[Job("validate-order"), Step("validate", NextStep = "verify")]
	public static OrderReceived Validate(string orderId, string region, string category, string orderedOn, int quantity)
		=> new(orderId, region, category, orderedOn, quantity, quantity >= 5 ? "needs-review" : "standard");

	[AgentInTheLoop("verify-label", "Is the proposed label appropriate for the order and the stated quantity rule?", "verification", Provider = "jev")]
	[Step("verify", NextStep = "record")]
	public static void VerifyLabel() { }

	[Job("record-order")]
	[Step("record", When = "gte:verification.noul:0.90", NextStep = "$end", ElseStep = "review")]
	[Step("record-reviewed", When = "eq:labelApproved:true", NextStep = "$end", ElseStep = "$end")]
	public static OrderRecorded Record(string orderId, string region, string category, string orderedOn, int quantity, string proposedLabel)
		=> new(orderId, region, category, orderedOn, quantity,
		       [proposedLabel is "needs-review" or "standard" ? proposedLabel : throw new ArgumentException("Unknown label.")]);

	[HumanInTheLoop("review-label", "Confidence was below 0.90. Confirm the proposed order label?", "labelApproved", ResponseType = "yesNo")]
	[Step("review", NextStep = "record-reviewed")]
	public static void ReviewLabel() { }
}
```

Put each record in its own file: `OrderReceived.cs` declares
`public sealed record OrderReceived(string OrderId, string Region, string Category, string OrderedOn, int Quantity, string ProposedLabel);`
and `OrderRecorded.cs` declares
`public sealed record OrderRecorded(string OrderId, string Region, string Category, string OrderedOn, int Quantity, string[] Tags);`.

In `Program.cs`, run
`await new PlaceContextApp("orders-dotnet").Register<Orders>().RunAsync(args);`
with `using PlaceContext.Sdk;`.

## Try the first job without a model

From your .NET console project, pass a synthetic order to the validation job:

```sh
printf '%s\n' '{"orderId":"ORD-1042","region":"Brisbane","category":"Workshop","orderedOn":"2026-11-16","quantity":7}' \
  | dotnet run -- invoke validate-order
```

The job returns the order with `"proposedLabel":"needs-review"`. This command
does not call Jev, submit queue work, or write to PlaceContext.

## Run the queued workflow

Follow the
[.NET worker setup](dotnet-release-approval.md#run-the-workflow-in-the-portal)
to sync the package and start its worker.

The candidate is limited to `needs-review` or `standard`. Jev evaluates
whether the candidate is appropriate and returns `verification.noul`; it does
not return a new category. At `0.90` or above, the job writes the agreed label.
Below that, a human must approve it before a row is written. A declined review
or a failed verification writes no label.

1. In **Data → Data map**, map the `record-order` job to `mapped_orders`. Map
   `orderId` to `order_id`, `region` to `region`, `category` to `category`, and
   `orderedOn` to `ordered_on` (all text, with an ISO date). Map `quantity`
   to `quantity` (integer) and `tags` to `data_labels` using the **Labels**
   field and add the fixed label `queue-intake`.
2. In **Queues**, get the **Order intake** queue ID. Use a personal API token
   with queue-submit access in the disposable project. Set the URL, queue ID,
   and token in your shell without saving the token in source.

   ```sh
   curl --fail-with-body -sS "$PLACECONTEXT_URL/api/v1/queues/$QUEUE_ID/messages" \
     -H "Authorization: Bearer $PLACECONTEXT_USER_TOKEN" \
     -H "Content-Type: application/json" \
     -H "Idempotency-Key: ORD-1042" \
     --data '{"orderId":"ORD-1042","region":"Brisbane","category":"Workshop","orderedOn":"2026-11-16","quantity":7}'
   ```

3. Open the workflow run from the queue receipt. Once it succeeds and the map
   has ingested the result, query the project data:

   ```sql
   SELECT order_id, category, region, quantity
   FROM mapped_orders
   WHERE data_labels @> '["needs-review"]'::jsonb
   ORDER BY order_id;
   ```

   The sample order matches. Orders with fewer than five units have the
   `standard` label instead. The recording submits 120 orders across six synthetic product categories,
   five regions and ten order dates. Of those, 49 are labelled `needs-review`.

## Add dashboard charts

In **Dashboard → Add chart**, choose the `mapped_orders` table and the
`category` field, select **Bars**, and review the starter query before saving.
For a heatmap, choose **Write SQL instead**, set the visualization to
**Heatmap**, and use both labels as separate count series:

```sql
SELECT category,
       count(*) FILTER (WHERE data_labels @> '["needs-review"]'::jsonb) AS "Needs review",
       count(*) FILTER (WHERE data_labels @> '["standard"]'::jsonb) AS "Standard"
FROM mapped_orders
GROUP BY category
ORDER BY category;
```

For an order count, select `mapped_orders` and `order_id`, then choose
**Count**. The starter query counts non-null order IDs and displays a Stat.

For a capacity gauge, select the numeric `quantity` field and choose
**Gauge**. The starter totals the field and proposes a scale and thresholds.
Replace the starter SQL with these fixed thresholds for the demo:

```sql
SELECT sum(quantity) AS units,
       500 AS warning_at,
       650 AS critical_at,
       750 AS gauge_max
FROM mapped_orders;
```

The demo batch totals 517 of 750 units, putting the dashboard gauge in the
warning band alongside the order counts.

## Route a saved order to a downstream workflow

The recording registers `mapped_orders` as an Orders entity. A demo adapter
reads back the saved row through the entity API, checks that it has exactly
one routing label, and posts an explicit event to the matching queue:

```json
{"eventType":"entity.created","orderId":"ORD-1042","region":"Brisbane","category":"Workshop","quantity":7,"labels":["queue-intake","needs-review"]}
```

- `needs-review` goes to the `entity-events` queue. The .NET summary workflow
  generates a PDF with the order value, location, quantity, and reason for review.
- `standard` goes to the `standard-orders` queue. The .NET fulfilment workflow
  prepares the order and returns `ready-to-fulfil`; it does not ship anything.

If the routing label is missing or ambiguous, publish neither event. The demo
uses a separate idempotency key per entity event and destination.

The PDF workflow uses the existing PlaceContext Context logo. Return the PDF
as an embedded artifact in the SDK job result:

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
