import assert from 'node:assert/strict';
import test from 'node:test';
import { App } from '../index.mjs';

test('emits v8 for a named child declared after the parent', () => {
	const app = new App('orders');
	app.workflow('orders', class {
		static review = app.subWorkflow('run-review', {
			childWorkflow: 'review-order', stepKey: 'review', nextStep: 'approve',
		});
		static approve = app.human('approve-order', {
			stepKey: 'approve', instructions: 'Approve?', responseField: 'approved',
		});
	});
	app.workflow('review-order', class {
		static score = app.job('score-order', () => ({}), { stepKey: 'score' });
	});
	app.queue('inbox', { workflow: 'orders' });
	app.agentProfile('reviewer');
	const manifest = app.manifest();
	assert.equal(manifest.version, 8);
	assert.equal(manifest.queues[0].workflow, 'orders');
	assert.equal(manifest.agents[0].key, 'reviewer');
	assert.deepEqual(JSON.parse(JSON.stringify(manifest.workflows[0].steps[0])), {
		type: 'subWorkflow', childWorkflow: 'review-order', key: 'review', nextStep: 'approve',
	});
	assert.deepEqual(manifest.jobs.map(({ key }) => key), ['score-order']);
});

test('requires a valid same-package child and named placement', () => {
	const app = new App('orders');
	assert.throws(() => app.subWorkflow('broken', { childWorkflow: 'elsewhere/child', stepKey: 'run' }), /child workflow key/);
	assert.throws(() => app.subWorkflow('broken', { childWorkflow: 'missing' }), /named step/);
	app.workflow('orders', class {
		static review = app.subWorkflow('run-review', { childWorkflow: 'missing', stepKey: 'review' });
	});
	assert.throws(() => app.manifest(), /declared in this package/);
});
