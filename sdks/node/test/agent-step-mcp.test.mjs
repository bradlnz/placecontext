import assert from 'node:assert/strict';
import { test } from 'node:test';
import { App } from '@placecontext/sdk';

const modelId = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const mcpId = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const agentId = 'cccccccc-cccc-cccc-cccc-cccccccccccc';
const options = { instructions: 'Read the saved overview', responseField: 'overview',
	connectionId: modelId, model: 'review-model', agentId, stepKey: 'overview' };

function workflow(stepOptions, app = new App('reports')) {
	class Report {
		static overview = app.agentTask('lookup', { ...options, ...stepOptions });
	}
	app.workflow('report', Report);
	return app;
}

test('named automatic agent task serializes its immutable restriction and chooses v6 over v5', () => {
	const tools = ['get_overview', 'list-notes'];
	const mcp = { connectionId: mcpId, tools };
	const app = workflow({ mcp });
	app.queue('report-intake', { workflow: 'report' });
	tools.push('*');
	mcp.connectionId = modelId;
	const manifest = app.manifest();
	assert.equal(manifest.version, 6);
	assert.equal(manifest.queues[0].enabled, false);
	const step = manifest.workflows[0].steps[0];
	assert.equal(step.connectionId, modelId);
	assert.deepEqual(step.mcp, { connectionId: mcpId, tools: ['get_overview', 'list-notes'] });
	assert.throws(() => step.mcp.tools.push('another'), TypeError);
	const bare = workflow().manifest();
	assert.equal(bare.version, 2);
	assert.equal(Object.hasOwn(bare.workflows[0].steps[0], 'mcp'), false);
});

test('code-defined agent must already be assigned the MCP connection and retains v7', () => {
	const opts = { agentId: undefined, agentKey: 'worker', mcp: { connectionId: mcpId, tools: ['lookup'] } };
	const valid = new App('reports').agentProfile('worker', { mcpConnectionIds: [mcpId.toUpperCase()] });
	const manifest = workflow(opts, valid).manifest();
	assert.equal(manifest.version, 7);
	assert.equal(manifest.workflows[0].steps[0].agentKey, 'worker');
	assert.deepEqual(manifest.agents[0].mcpConnectionIds, [mcpId.toUpperCase()]);
	const missing = new App('reports').agentProfile('worker');
	assert.throws(() => workflow(opts, missing).manifest(), /connection must be assigned/);
	assert.throws(() => workflow({ ...opts, agentId }), /one configured agent/);
});

test('invalid bindings and non-task placements fail closed', () => {
	const mcp = { connectionId: mcpId, tools: ['lookup'] };
	for (const opts of [{ stepKey: undefined }, { agentId: undefined }, { order: 1 }])
		assert.throws(() => workflow({ mcp, ...opts }), /named agent task/);
	for (const value of [
		{ ...mcp, endpoint: 'https://example.test' },
		{ ...mcp, connectionId: '00000000-0000-0000-0000-000000000000' },
		{ ...mcp, tools: [] }, { ...mcp, tools: ['*'] }, { ...mcp, tools: ['same', 'same'] },
		{ ...mcp, tools: Array(1) }, { ...mcp, tools: Array.from({ length: 33 }, (_, index) => `tool${index}`) },
	]) assert.throws(() => workflow({ mcp: value }), /MCP .*names/);
	const app = new App('reports');
	assert.throws(() => app.agent('review', { ...options, mcp }), /named automatic agent task/);
	assert.throws(() => app.human('review', { ...options, mcp }), /named automatic agent task/);
	assert.throws(() => app.job('review', () => ({}), { mcp }), /named automatic agent task/);
});
