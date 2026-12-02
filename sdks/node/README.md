# PlaceContext SDK for Node.js

Declare jobs, wire them into named workflow steps, and run the jobs inside your
application. PlaceContext coordinates routing, human and agent decisions, and
durable waits. Job output becomes context for subsequent steps.

## See a workflow run

![PlaceContext walkthrough: a .NET job, workflow editor, review and approval, run output and a project data map](https://raw.githubusercontent.com/bradlnz/placecontext/22d0ff1331cc5fbf978f1043880338114c0ed2e7/docs/images/dotnet-workflow-tour.gif)

[Open the workflow walkthrough](https://github.com/bradlnz/placecontext/blob/22d0ff1331cc5fbf978f1043880338114c0ed2e7/README.md#see-placecontext-in-action) if the image does not display.
The GIF uses .NET; the job and workflow concepts apply to every SDK.

## Install and connect

With Node.js 20.3+, install the [staged 0.4.0 tarball](https://github.com/bradlnz/placecontext/tree/main/sdks#packages). Use `npm install @placecontext/sdk@0.4.0` once the package is available publicly.

For the example worker CLI, pass your server URL and project ID as arguments
and set `PLACECONTEXT_API_KEY` in the environment. Keep the key out of source
control. The [worker setup guide](https://github.com/bradlnz/placecontext/tree/main/sdks#run-examples)
covers manifest inspection, sync and worker startup. Choose a server that
supports the manifest version required by the features you use.

## Use the whole workflow input

By default, a job receives the entire effective JSON object as its first argument.
It contains starting values and earlier merged output, including fields you did
not declare. Supplied top-level fields, including null, override named defaults.

To receive a `PlaceContextEvent` instead, opt in for that job:

```js
import { App } from '@placecontext/sdk';

const app = new App('orders');

/** @param {import('@placecontext/sdk').PlaceContextEvent<{ customer: string, approved: boolean }>} event */
const complete = event => ({ customer: event.data.customer, approved: event.data.approved });

app.job('complete', complete, { input: 'event' });
```

`event.data` is a JSON snapshot of the same effective object. Mutating it does
not change the caller's input or job defaults. Jobs without the option still
receive the raw object. The optional second argument still provides capabilities
such as cancellation and saved queries. Neither the manifest nor the wire
payload adds an event envelope.

## Define project agents

Use `agentProfile` to declare project agents and their approval hierarchy. In
contrast, `agent` and `agentTask` declare workflow steps. Stable `agentKey`
references select an agent in this package on an automatic step; do not combine
`agentKey` with `agentId`.

```js
import { App } from '@placecontext/sdk';

const app = new App('feasibility');
app.agentProfile('reviewer', {
	name: 'Feasibility reviewer',
	children: ['researcher'],
	workflowAccess: 'run',
	workflowKeys: ['site-review'],
});
app.agentProfile('researcher'); // Alternatively, set { parent: 'reviewer' } here.

class SiteReview {
	static review = app.agent('review', {
		agentKey: 'reviewer', stepKey: 'review',
		instructions: 'Review the site findings', responseField: 'review',
	});
}
app.workflow('site-review', SiteReview);
await app.run();
```

Save as `site-review.mjs` and run `node site-review.mjs manifest` to inspect the
definitions without connecting. Sync requires a server that accepts manifest
v7. A parent relationship does not grant access or inherit configuration;
workflow, table, source, artifact and MCP access are explicit. Set a
`modelConnectionId` and `model` together if assigning a model to a profile.

## Read an approved project query

A connected job can use its handler's `queryData` to execute a reviewed saved
query in its own project's managed database.

```js
import { App } from '@placecontext/sdk';

const app = new App('feasibility');
app.job('prepare', ({ address }, { queryData }) =>
	queryData('site-address', { address }));
await app.run();
```

The return value has `columns`, `rows` of nullable text, and a `truncated`
flag. The optional third argument, `{ signal }`, cancels an individual read
without cancelling the worker lease. Local `invoke` cannot read project data.
The handler can supply a saved query name and scalar parameters, not SQL,
credentials, or a project or connection override. Use HTTPS outside loopback.

Before running the connected worker, upgrade the server and approve the saved
query and its exact revision for the package/function. Start the workflow as an
authorized project member. See [server setup](https://github.com/bradlnz/placecontext/blob/main/docs/sdk-tenant-data.md).

## Declare a workflow queue

Declare intake for a workflow in the same SDK package:

```js
app.queue('orders-intake', {
	workflow: 'orders',
	name: 'Orders intake',
	messageTtlSeconds: 1800,
	receiptRetentionDays: 30,
	maxAttempts: 3,
	retryDelaySeconds: 10,
	deliveryDelaySeconds: 60,
});
```

Queues start disabled unless you explicitly set `enabled: true`. Adding a queue
raises the manifest to at least v5; it also works in v7 manifests with agent
profiles. Sync with a server that supports code-defined queues and a credential
that can manage them. Sync returns the queue ID; it does not submit a message.
Keep the queue key and workflow target stable. Omitting a queue does not delete
it, and sync does not adopt an existing manual queue by name. To change its
workflow target, declare a new queue and drain the original.

Message TTL limits how long work can wait before starting. Delivery delay
schedules the first attempt, retry delay applies between attempts, and receipt
retention governs completed tracking records. The respective defaults are
86,400 seconds, zero seconds, three seconds, and 30 days, with three total
attempts.

## Restrict an automatic agent task to named MCP tools

Set `mcp: { connectionId, tools }` on a named `agentTask` that selects an
existing agent by `agentId` or a code-owned one by `agentKey`. The MCP connection
must already be configured and assigned to that agent. The task's own
`connectionId` still selects its model connection.

```js
const step = app.agentTask('read-overview', {
	instructions: 'Read the saved project overview',
	responseField: 'overview',
	stepKey: 'read-overview',
	agentId,
	connectionId: modelConnectionId,
	model,
	mcp: { connectionId: mcpConnectionId, tools: ['get_overview'] },
});
```

The allowlist narrows access to that connection and those literal tool names.
It cannot grant access, configure an endpoint, or pass credentials. Restricted
tasks require manifest v6 or later.

## Run a child workflow

Declare the child by its workflow key in the same package. The parent can
continue to an approval after the child's output is merged into its context.

```js
app.workflow('orders', class {
	static review = app.subWorkflow('run-review', {
		childWorkflow: 'review-order', stepKey: 'review', nextStep: 'approval',
	});
	static approval = app.human('approve-order', {
		stepKey: 'approval', instructions: 'Approve this order?', responseField: 'approved',
	});
});
app.workflow('review-order', class {
	static score = app.job('score-order', ({ units }) => ({ reviewScore: units * 2 }), { stepKey: 'score' });
});
```

Requires a host with manifest v8 support. Child workflows run automatically;
put waits and human approvals in the parent.
