import test from 'node:test';
import assert from 'node:assert/strict';
import { App, PlaceContextEvent } from '@placecontext/sdk';

test('a job receives all preceding workflow data as its first argument', async () => {
	const app = new App('function-input');
	app.job('complete', input => input, {
		parameters: [{ name: 'currency', type: 'string', required: false },
			{ name: 'note', type: 'string', required: false }],
		defaults: { currency: 'AUD', note: 'default' },
	});
	const payload = { customer: { id: 17 }, quantity: 4, note: null, input: 'literal' };
	assert.deepEqual(await app.invoke('complete', payload), { currency: 'AUD', ...payload });
	assert.deepEqual(app.manifest().jobs[0].parameters.map(p => p.name), ['currency', 'note']);
	app.job('snapshot', input => input);
	assert.deepEqual(await app.invoke('snapshot', {}), {});
});

test('event mode snapshots effective data without changing manifest or context', async () => {
	const options = {
		parameters: [{ name: 'currency', required: true }, { name: 'note', required: false }],
		defaults: { currency: 'AUD', note: 'default', preferences: { region: 'AU' } },
	};
	const raw = new App('function-input');
	raw.job('complete', input => input, options);
	const typed = new App('function-input');
	const context = { signal: new AbortController().signal };
	typed.job('complete', (event, actualContext) => {
		assert.ok(event instanceof PlaceContextEvent);
		assert.equal(actualContext, context);
		assert.deepEqual(Object.keys(event), ['data']);
		assert.deepEqual(event.data, {
			currency: 'AUD', note: null, preferences: { region: 'AU' }, customer: { id: 17 },
		});
		event.data.customer.id++;
		event.data.preferences.region = 'NZ';
		return event.data;
	}, { ...options, input: 'event' });
	const payload = { note: null, customer: { id: 17 } };
	assert.equal((await typed.invoke('complete', payload, context)).customer.id, 18);
	assert.equal(payload.customer.id, 17);
	assert.equal(options.defaults.preferences.region, 'AU');
	assert.deepEqual(typed.manifest(), raw.manifest());
	await assert.rejects(typed.invoke('complete', { currency: null }, context), /Missing input: currency/);
	assert.throws(() => typed.job('invalid', x => x, { input: 'typo' }), /input mode/);
});

test('connected worker uses the same event shape and leaves transport unwrapped', async t => {
	const project = '10000000-0000-0000-0000-000000000001';
	const id = '20000000-0000-0000-0000-000000000002';
	const lease = '30000000-0000-0000-0000-000000000003';
	const input = { customer: 'Ada', review: { cleared: true } };
	const seen = [];
	t.mock.method(globalThis, 'fetch', async (url, { body }) => {
		const path = new URL(url).pathname.split('/').slice(5).join('/');
		seen.push(path);
		if (path === 'sdk/claim') return Response.json({ work: { id, lease, function: 'complete', input } });
		if (path === 'sdk/complete') {
			assert.deepEqual(JSON.parse(body), { id, lease, output: { customer: 'Ada', approved: true } });
			return Response.json({});
		}
		if (path === 'code/sync') {
			assert.deepEqual(JSON.parse(body).jobs, [{
				key: 'complete', name: 'complete', description: null, parameters: [], defaults: { approved: true },
			}]);
			return Response.json({});
		}
		assert.fail(`Unexpected worker call: ${path}`);
	});
	const app = new App('function-input');
	app.job('complete', (event, context) => {
		assert.ok(event instanceof PlaceContextEvent);
		assert.deepEqual(event.data, { approved: true, ...input });
		assert.ok(context.signal instanceof AbortSignal);
		assert.equal(typeof context.queryData, 'function');
		return { customer: event.data.customer, approved: event.data.approved };
	}, { input: 'event', defaults: { approved: true } });
	await app.serve('https://example.test', project, 'test-only', { once: true });
	assert.deepEqual(seen, ['code/sync', 'sdk/claim', 'sdk/complete']);
});
