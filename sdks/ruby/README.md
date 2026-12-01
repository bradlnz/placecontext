# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

## Submit to an existing workflow queue

Use a personal API token with permission to run and view jobs in the intended
PlaceContext environment. The queue must already exist. Pass a stable
idempotency key and reuse the same payload and key if submission has to be
retried.

```ruby
require 'placecontext'

queue = PlaceContext::QueueClient.new(
	endpoint: ENV.fetch('PLACECONTEXT_URL'),
	token: ENV.fetch('PLACECONTEXT_QUEUE_TOKEN'),
	queue_id: ENV.fetch('PLACECONTEXT_QUEUE_ID')
)
receipt = queue.submit({ order_id: 'order-42' }, idempotency_key: 'order-42')
snapshot = queue.status(receipt.fetch('trackingId'))
```

Pass `execute_at: Time.now + 300` to `submit` to schedule a message. Submission
returns a durable receipt, not a completed workflow. Store the tracking ID:
the workflow may be waiting or may retry with a new chain-run ID. Queue status
does not list stage details or downloadable artifacts. This client does not
provision queues.

## Declare intake queues in code

Add a queue after declaring the workflow in the same SDK package:

```ruby
app.queue('feasibility-intake', workflow: 'feasibility', name: 'Feasibility intake',
	enabled: false, message_ttl_seconds: 1800, receipt_retention_days: 90,
	max_attempts: 1, retry_delay_seconds: 3, delivery_delay_seconds: 0)
```

These definitions require a server with manifest version 5 or higher support and a
credential permitted to manage workflow queues. Sync returns the queue ID for
the stable code key. Intake is disabled by default; set `enabled: true` in
code once the workflow and producer configuration are ready. Definition sync
does not delete omitted queues, adopt manual queues by name, overwrite UI
edits, or repoint a queue at a different workflow. To change the target,
declare another queue and drain the original. Message TTL applies before
dispatch and is separate from workflow waits.
