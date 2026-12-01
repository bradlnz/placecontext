# PlaceContext SDK

Declare jobs and human/agent workflow steps in your code. Configure your PlaceContext endpoint, project ID and API key, sync metadata, and run the SDK worker inside your application.

See the [SDK guide and examples](https://github.com/bradlnz/placecontext/tree/main/sdks) for configuration, named step routing, string-path invocation and cooperative cancellation. Named routes in version 0.2.0 need a PlaceContext server that accepts SDK manifest version 2; package files can be installed locally before registry publication.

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
