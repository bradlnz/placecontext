import test from 'node:test';
import assert from 'node:assert/strict';
import { App } from '../index.mjs';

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
