import assert from 'node:assert/strict';
import { once } from 'node:events';
import { createServer } from 'node:http';
import { test } from 'node:test';
import { App } from '@placecontext/sdk';

const project = '10000000-0000-0000-0000-000000000001';
const id = '20000000-0000-0000-0000-000000000002';
const lease = '30000000-0000-0000-0000-000000000003';
const credential = 'sdk-worker-test';
const prefix = `/api/v1/projects/${project}/`;
const expiresIn = { timeout: 8000 };

function send(response, status, payload) {
	response.writeHead(status, { 'Content-Type': 'application/json' });
	response.end(JSON.stringify(payload));
}

async function workerServer(t, query, { heartbeat = 200 } = {}) {
	const requests = [];
	const serverErrors = [];
	const server = createServer(async (request, response) => {
		try {
			let body = '';
			for await (const chunk of request) body += chunk;
			const payload = JSON.parse(body);
			assert.equal(request.method, 'POST');
			assert.equal(request.headers.authorization, `Bearer ${credential}`);
			assert.ok(request.url.startsWith(prefix));
			const path = request.url.slice(prefix.length);
			requests.push({ path, payload });

			if (path === 'code/sync?overwrite=false') send(response, 200, {});
			else if (path === 'sdk/claim') send(response, 200, {
				work: { id, lease, function: 'prepare', input: { address: 'Example site' } },
			});
			else if (path === 'sdk/data/query') query(payload, response);
			else if (path === 'sdk/heartbeat') send(response, heartbeat, { message: 'internal heartbeat data' });
			else if (path === 'sdk/complete') send(response, 200, {});
			else throw new Error(`Unexpected worker path: ${path}`);
		} catch (error) {
			serverErrors.push(error);
			if (!response.headersSent) send(response, 500, {});
		}
	});
	server.listen(0, '127.0.0.1');
	await once(server, 'listening');
	t.after(async () => {
		server.closeAllConnections();
		await new Promise(resolve => server.close(resolve));
		assert.deepEqual(serverErrors, []);
	});
	return { url: `http://127.0.0.1:${server.address().port}`, requests };
}

test('connected worker sends only the claimed lease, saved name and scalar parameters', expiresIn, async t => {
	const parameters = { address: 'Example site', count: 4, active: true, tag: null };
	const result = { columns: ['address', 'zone'], rows: [['Example site', null]], truncated: true };
	const { url, requests } = await workerServer(t, (_, response) =>
		send(response, 200, { ...result, affectedRows: 0 }));
	const app = new App('feasibility');
	let queryAfterJob;
	app.job('prepare', async (_input, context) => {
		assert.deepEqual(Object.keys(context).sort(), ['queryData', 'signal']);
		queryAfterJob = context.queryData;
		return context.queryData('site-address', parameters);
	});
	await app.serve(url, project, credential, { once: true });
	assert.deepEqual(requests.map(({ path }) => path), [
		'code/sync?overwrite=false', 'sdk/claim', 'sdk/data/query', 'sdk/complete',
	]);
	assert.deepEqual(requests[0].payload, app.manifest());
	assert.equal(requests[0].payload.version, 1);
	assert.deepEqual(requests[2].payload, { id, lease, queryName: 'site-address', parameters });
	assert.deepEqual(requests[3].payload, { id, lease, output: result });
	await assert.rejects(queryAfterJob('site-address'), /no longer active/);
	assert.equal(requests.length, 4);
});

test('local invocation does not get a project data capability', async () => {
	const app = new App('feasibility', { endpoint: 'https://example.invalid', projectId: project, apiKey: credential });
	app.job('prepare', (_, context) => context.queryData('site-address'));
	await assert.rejects(app.invoke('prepare', {}), /active connected worker invocation/);
});

test('invalid input never leaves the worker, and denial details stay private', expiresIn, async t => {
	const { url, requests } = await workerServer(t, (_, response) =>
		send(response, 403, { error: 'internal query/credential details' }));
	const app = new App('feasibility');
	app.job('prepare', async (_, { queryData }) => {
		await assert.rejects(queryData(' '), /saved query name/);
		for (const invalid of [
			[], { address: {} }, { number: Infinity }, { text: 'x'.repeat(4097) },
			{ invalid$key: true }, { address: 'a', Address: 'b' },
			Object.fromEntries(Array.from({ length: 33 }, (_, i) => [`p${i}`, i])),
		]) await assert.rejects(queryData('site-address', invalid), /scalar SQL parameters/);
		const unavailable = /saved query was unavailable/i;
		await assert.rejects(queryData('site-address'), { message: unavailable, status: 403 });
		return queryData('site-address');
	});
	await app.serve(url, project, credential, { once: true });
	const queries = requests.filter(({ path }) => path === 'sdk/data/query');
	assert.equal(queries.length, 2);
	assert.equal(queries[0].payload.parameters, null);
	assert.deepEqual(requests.at(-1).payload, {
		id, lease, error: 'The saved query was unavailable for this SDK invocation.',
	});
});

test('caller cancellation interrupts the read without ending the worker lease', expiresIn, async t => {
	const abort = new AbortController();
	let closed;
	const closedRequest = new Promise(resolve => { closed = resolve; });
	const { url, requests } = await workerServer(t, (_, response) => {
		response.on('close', closed);
		abort.abort();
	});
	const app = new App('feasibility');
	app.job('prepare', async (_, context) => {
		await assert.rejects(context.queryData('site-address', {}, { signal: abort.signal }), { name: 'AbortError' });
		assert.equal(context.signal.aborted, false);
		return 'cancelled read';
	});
	await app.serve(url, project, credential, { once: true });
	await closedRequest;
	assert.equal(requests.at(-1).payload.output, 'cancelled read');
});

test('lease cancellation interrupts an in-flight query and suppresses job completion', expiresIn, async t => {
	let closed;
	const closedRequest = new Promise(resolve => { closed = resolve; });
	const { url, requests } = await workerServer(t, (_, response) => {
		response.on('close', closed);
	}, { heartbeat: 409 });
	const app = new App('feasibility');
	let queryError;
	app.job('prepare', async (_, { queryData }) => {
		try { await queryData('site-address'); } catch (error) { queryError = error; }
		return 'ignored';
	});
	await app.serve(url, project, credential, { once: true });
	await closedRequest;
	assert.equal(queryError?.name, 'AbortError');
	assert.doesNotMatch(queryError.message, /internal/);
	assert.deepEqual(requests.map(({ path }) => path), [
		'code/sync?overwrite=false', 'sdk/claim', 'sdk/data/query', 'sdk/heartbeat',
	]);
});

test('non-loopback HTTP is rejected for query data before transport', async t => {
	const paths = [];
	t.mock.method(globalThis, 'fetch', async (input, { body }) => {
		const path = new URL(input).pathname.slice(prefix.length);
		paths.push(path);
		if (path === 'sdk/complete')
			assert.deepEqual(JSON.parse(body), { id, lease, error: 'SDK data queries require HTTPS outside local loopback.' });
		return Response.json(path === 'sdk/claim' ? { work: { id, lease, function: 'prepare', input: {} } } : {});
	});
	const app = new App('feasibility');
	app.job('prepare', (_, { queryData }) => queryData('site-address'));
	await app.serve('http://example.invalid', project, credential, { once: true });
	assert.deepEqual(paths, ['code/sync', 'sdk/claim', 'sdk/complete']);
});
