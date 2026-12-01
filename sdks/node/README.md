# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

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
