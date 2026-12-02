# PlaceContext SDK for Ruby

Declare jobs, wire them into named workflow steps, and run the jobs inside your
application. PlaceContext coordinates routing, human and agent decisions, and
durable waits. Job output becomes context for subsequent steps.

## See a workflow run

![PlaceContext walkthrough: a .NET job, workflow editor, review and approval, run output and a project data map](https://raw.githubusercontent.com/bradlnz/placecontext/22d0ff1331cc5fbf978f1043880338114c0ed2e7/docs/images/dotnet-workflow-tour.gif)

[Open the workflow walkthrough](https://github.com/bradlnz/placecontext/blob/22d0ff1331cc5fbf978f1043880338114c0ed2e7/README.md#see-placecontext-in-action) if the image does not display.
The GIF uses .NET; the job and workflow concepts apply to every SDK.

## Install and connect

With Ruby 3.1+: `gem install placecontext -v 0.5.0`.

Save this as `orders.rb` in a new directory. It uses the installed gem, not
the SDK source checkout.

```ruby
require 'placecontext'

app = PlaceContext::App.new('orders-ruby')
app.job('inspect', defaults: { status: 'pending' }) do |event:|
	input = event.data
	{ order_id: input['order_id'], status: input['status'] }
end
app.run
```

```sh
ruby orders.rb manifest
printf '%s' '{"order_id":"order-42"}' | ruby orders.rb invoke inspect
```

The invocation returns `{"order_id":"order-42","status":"pending"}`. Neither
command requires a PlaceContext server or an API key.

For the example worker CLI, pass your server URL and project ID as arguments
and set `PLACECONTEXT_API_KEY` in the environment. Keep the key out of source
control. The [worker setup guide](https://github.com/bradlnz/placecontext/tree/main/sdks#run-examples)
covers worker startup for the repository's source-checkout examples. Choose a server that
supports the manifest version required by the features you use.

## What's new in 0.3.0

- Named-step delays use manifest v3; agent-response deadlines use v4.
- Code-defined intake queues use v5; automatic agent tasks with an explicit MCP tool allowlist use v6.
- Code-managed agent profiles and stable agent references use v7. Parent and child relationships do not inherit permissions.

Upgrade your PlaceContext server and executors before syncing manifests that use these features. Existing numbered and named workflows keep their earlier manifest versions if no newer feature is used.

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

## Define project agents in code

Use stable keys in the declaration and refer to the child key from an automatic
agent step. The parent relationship does not grant tool or data access.

```ruby
app.agent_profile('reviewer', name: 'Feasibility reviewer')
app.agent_profile('worker', name: 'Feasibility worker', parent: 'reviewer')
app.sync
```

## Read project data from a connected job

A Ruby job can declare the reserved `invocation_context:` keyword to call a
saved query approved for its package and function. Do not include it in the
job's input parameters or defaults.

```ruby
require 'placecontext'

app = PlaceContext::App.new('feasibility')
app.job('prepare', parameters: [{ name: 'address', type: 'string' }]) do |address:, invocation_context:|
	invocation_context.query_data('site-address', address: address)
end
app.run
```

The result has `columns`, `rows` and `truncated` string keys. The worker uses
the active invocation lease and the run initiator's project permissions.
Local `invoke` cannot supply a context, and a worker's management key does not
authorize reads on its own. Use HTTPS outside loopback. Set up the saved query
and grant on a compatible PlaceContext server; see the
[project data guide](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md).

## Read a function event

Declare `event:` to receive a `PlaceContext::PlaceContextEvent` in a connected
worker or local `invoke`. Ruby carries the whole effective JSON object in
`event.data`; use Ruby's normal duck typing rather than a type parameter.
There is no event metadata and the job does not need to declare individual
fields as parameters.

```ruby
app.job('prepare', defaults: { region: 'AU' }) do |event:|
	input = event.data
	{ region: input['region'], site: input['site'] }
end
```

Supplied fields replace top-level defaults, even when the supplied value is
`nil`. Fields absent from the declared schema remain visible in `data`, and
each read returns a detached JSON object. A JSON field called `event` is
ordinary data and cannot replace the injected object. If an existing job
explicitly declares `event` as a named parameter, it continues receiving that
named value instead.

## Run a child workflow

Declare the child by its workflow key in the same package. The parent can
continue to an approval after the child's output is merged into its context.

```ruby
orders = Class.new
orders.const_set(:Review,
	app.sub_workflow('run-review', child_workflow: 'review-order', step_key: 'review', next_step: 'approval'))
orders.const_set(:Approval,
	app.human('approve-order', instructions: 'Approve this order?', response_field: 'approved', step_key: 'approval'))
app.workflow('orders', orders)

review = Class.new
score = app.job('score-order', step_key: 'score') do |event:|
	{ reviewScore: event.data.fetch('units') * 2 }
end
review.const_set(:Score, score)
app.workflow('review-order', review)
```

Requires a host with manifest v8 support. Child workflows run automatically;
put waits and human approvals in the parent.
