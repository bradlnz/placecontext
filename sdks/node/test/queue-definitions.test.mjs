import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { App } from '@placecontext/sdk';

function appWithWorkflow(app = new App('orders')) {
	class Orders {
		static review = app.human('review', {
			instructions: 'Approve?', responseField: 'approved', stepKey: 'review', nextStep: 'complete',
			responseTimeoutSeconds: 300, onTimeoutStep: 'complete',
		});
		static complete = app.job('complete', () => ({}), { stepKey: 'complete', delaySeconds: 120 });
	}
	app.workflow('orders', Orders);
	return app;
}

test('SDK CLI emits v5 with the Ruby-compatible default policy', () => {
	const program = `
		import { App } from '@placecontext/sdk';
		const app = new App('orders').queue('intake', { workflow: 'orders' });
		class Orders { static complete = app.job('complete', () => ({}), { order: 1 }); }
		app.workflow('orders', Orders);
		await app.run();
	`;
	const manifest = JSON.parse(execFileSync(process.execPath,
		['--input-type=module', '-e', program, '--', 'orders.mjs', 'manifest'],
		{ cwd: fileURLToPath(new URL('.', import.meta.url)), encoding: 'utf8' }));
	assert.equal(manifest.version, 5);
	assert.deepEqual(manifest.queues, [{
		key: 'intake', workflow: 'orders', name: 'intake', enabled: false, messageTtlSeconds: 86400,
		receiptRetentionDays: 30, maxAttempts: 3, retryDelaySeconds: 3, deliveryDelaySeconds: 0,
	}]);
});

test('queue settings compose with timeout, delay and v7 agents', () => {
	const app = appWithWorkflow();
	const before = app.manifest();
	assert.equal(before.version, 4);
	assert.equal(Object.hasOwn(before, 'queues'), false);
	assert.equal(new App('legacy').manifest().version, 1);
	app.queue('intake', {
		workflow: 'orders', name: ' Orders intake ', enabled: true, messageTtlSeconds: 1800,
		receiptRetentionDays: 90, maxAttempts: 1, retryDelaySeconds: 5, deliveryDelaySeconds: 120,
	});
	const queued = app.manifest();
	assert.equal(queued.version, 5);
	assert.equal(queued.workflows[0].steps[0].responseTimeoutSeconds, 300);
	assert.equal(queued.workflows[0].steps[0].onTimeoutStep, 'complete');
	assert.equal(queued.workflows[0].steps[1].delaySeconds, 120);
	assert.deepEqual(queued.queues[0], {
		key: 'intake', workflow: 'orders', name: 'Orders intake', enabled: true, messageTtlSeconds: 1800,
		receiptRetentionDays: 90, maxAttempts: 1, retryDelaySeconds: 5, deliveryDelaySeconds: 120,
	});
	app.agentProfile('reviewer');
	const withAgent = app.manifest();
	assert.equal(withAgent.version, 7);
	assert.equal(withAgent.agents[0].key, 'reviewer');
	assert.deepEqual(withAgent.queues, queued.queues);
	queued.queues[0].enabled = false;
	assert.equal(app.manifest().queues[0].enabled, true);
});

test('invalid keys, settings and undeclared targets are rejected', () => {
	const app = appWithWorkflow().queue('intake', { workflow: 'orders', name: 'Orders' });
	assert.throws(() => app.queue('intake', { workflow: 'orders' }), /Duplicate queue key/);
	assert.throws(() => app.queue('other', { workflow: 'orders', name: ' orders ' }), /Duplicate queue name/);
	assert.throws(() => app.queue('bad/', { workflow: 'orders' }), /Invalid queue key/);
	assert.throws(() => app.queue('other', { workflow: '' }), /Invalid queue workflow key/);
	assert.throws(() => app.queue('other', { workflow: 'orders', name: ' ' }), /Queue name/);
	assert.throws(() => app.queue('other', { workflow: 'orders', name: 'x'.repeat(121) }), /Queue name/);
	assert.throws(() => app.queue('other', { workflow: 'orders', enabled: 'false' }), /boolean/);
	for (const [field, values] of Object.entries({
		messageTtlSeconds: [0, 604801, 1.5], receiptRetentionDays: [0, 366, '1'], maxAttempts: [0, 11, true],
		retryDelaySeconds: [0, 86401, NaN], deliveryDelaySeconds: [-1, 604801, Infinity],
	})) {
		for (const value of values) {
			assert.throws(() => app.queue('other', { workflow: 'orders', [field]: value }), new RegExp(field));
		}
	}
	app.queue('missing', { workflow: 'another-package' });
	assert.throws(() => app.manifest(), /workflow declared in this manifest/);
});

test('manifests accept exactly 100 queues', () => {
	const app = appWithWorkflow();
	for (let i = 0; i < 100; i++) app.queue(`intake${i}`, { workflow: 'orders' });
	assert.throws(() => app.queue('overflow', { workflow: 'orders' }), /up to 100 queues/);
	assert.equal(app.manifest().queues.length, 100);
});

test('SDK sync sends the code-owned queue definition and does not submit work', async t => {
	const app = appWithWorkflow().queue('intake', { workflow: 'orders' });
	const project = '10000000-0000-0000-0000-000000000001';
	const fetch = t.mock.method(globalThis, 'fetch', async (url, { method, body }) => {
		assert.equal(url, `https://example.test/api/v1/projects/${project}/code/sync?overwrite=false`);
		assert.equal(method, 'POST');
		const manifest = JSON.parse(body);
		assert.equal(manifest.version, 5);
		assert.equal(manifest.queues[0].enabled, false);
		return Response.json({ items: [{ key: 'intake', status: 'Created' }] });
	});
	assert.deepEqual(await app.sync('https://example.test', project, 'test-only'), {
		items: [{ key: 'intake', status: 'Created' }],
	});
	assert.equal(fetch.mock.callCount(), 1);
});
