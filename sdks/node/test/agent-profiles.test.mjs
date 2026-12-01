import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { App } from '@placecontext/sdk';

const connectionId = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const mcpId = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';

test('manifest CLI emits v7 profiles and binds automatic steps to stable keys', () => {
	const program = `
		import { App } from '@placecontext/sdk';
		const app = new App('reports');
		app.agentProfile('reviewer', {
			name: 'Feasibility reviewer', instructions: 'Review findings', children: ['worker'],
			modelConnectionId: '${connectionId}', model: 'test-model',
			workflowAccess: 'run', workflowKeys: ['report'], tableAccess: 'read',
			sourceAccess: 'read', sourceCapabilities: ['metadata'], artifactAccess: 'read',
			mcpConnectionIds: ['${mcpId}'],
		});
		app.agentProfile('worker', { parent: 'reviewer' });
		class Report {
			static work = app.agentTask('work', {
				instructions: 'Do work', responseField: 'result', agentKey: 'worker',
				connectionId: '${connectionId}', model: 'test-model', stepKey: 'work', nextStep: 'review',
				delaySeconds: 2,
			});
			static review = app.agent('review', {
				instructions: 'Review', responseField: 'approval', agentKey: 'reviewer', stepKey: 'review',
			});
		}
		app.workflow('report', Report);
		await app.run();
	`;
	const result = JSON.parse(execFileSync(process.execPath,
		['--input-type=module', '-e', program, '--', 'example.mjs', 'manifest'],
		{ cwd: fileURLToPath(new URL('.', import.meta.url)), encoding: 'utf8' }));
	assert.equal(result.version, 7);
	assert.deepEqual(result.agents, [{
		key: 'reviewer', name: 'Feasibility reviewer', instructions: 'Review findings', parentKey: null,
		modelConnectionId: connectionId, model: 'test-model', workflowAccess: 'run', tableAccess: 'read',
		sourceAccess: 'read', artifactAccess: 'read', workflowKeys: ['report'], mcpConnectionIds: [mcpId],
		sourceCapabilities: ['metadata'],
	}, {
		key: 'worker', name: 'worker', instructions: '', parentKey: 'reviewer', modelConnectionId: null, model: null,
		workflowAccess: 'none', tableAccess: 'none', sourceAccess: 'none', artifactAccess: 'none',
		workflowKeys: [], mcpConnectionIds: [], sourceCapabilities: [],
	}]);
	const steps = result.workflows[0].steps;
	assert.deepEqual(steps.map(step => [step.key, step.agentKey]), [['work', 'worker'], ['review', 'reviewer']]);
	assert.equal(steps[0].nextStep, 'review');
	assert.equal(steps[0].delaySeconds, 2);
});

test('declaration and output arrays do not mutate stored profiles', () => {
	const children = ['child'];
	const app = new App('reports').agentProfile('parent', { children }).agentProfile('child');
	children.push('missing');
	const first = app.manifest();
	first.agents[1].mcpConnectionIds.push(mcpId);
	assert.equal(first.agents[1].parentKey, 'parent');
	assert.deepEqual(app.manifest().agents[1].mcpConnectionIds, []);
});

test('legacy manifest versions and serialized shapes remain unchanged', () => {
	for (const [options, version] of [
		[{ order: 1 }, 1], [{ stepKey: 'review' }, 2],
		[{ stepKey: 'review', delaySeconds: 5 }, 3], [{ stepKey: 'review', responseTimeoutSeconds: 30 }, 4],
	]) {
		const app = new App('legacy');
		class Review {
			static step = app.agent('review', {
				instructions: 'Review', responseField: 'answer', agentProvider: 'external', ...options,
			});
		}
		app.workflow('report', Review);
		const manifest = app.manifest();
		assert.equal(manifest.version, version);
		assert.equal(Object.hasOwn(manifest, 'agents'), false);
		assert.equal(Object.hasOwn(manifest.workflows[0].steps[0], 'agentKey'), false);
	}
});

test('invalid hierarchies and workflow allowlists are rejected', () => {
	assert.throws(() => new App('reports').agentProfile('child', { parent: 'unknown' }).manifest(), /profiles declared/);
	assert.throws(() => new App('reports').agentProfile('first', { children: ['child'] })
		.agentProfile('another').agentProfile('child', { parent: 'another' }).manifest(), /Conflicting parents/);
	assert.throws(() => new App('reports').agentProfile('first', { parent: 'second' })
		.agentProfile('second', { parent: 'first' }).manifest(), /cycles/);
	assert.throws(() => new App('reports').agentProfile('worker', { workflowKeys: ['missing'], workflowAccess: 'read' })
		.manifest(), /workflow allowlists/);
	for (const [options, reason] of [
		[{ model: 'test' }, /model connection/], [{ tableAccess: 'manage' }, /access level/],
		[{ workflowKeys: ['report', 'report'] }, /distinct/],
		[{ mcpConnectionIds: [mcpId, mcpId.toUpperCase()] }, /distinct/],
	]) {
		assert.throws(() => new App('reports').agentProfile('worker', options), reason);
	}
});

test('agentKey must select a local profile on an automatic step without agentId', () => {
	for (const options of [
		{ agentKey: 'missing' }, { agentKey: 'known', agentId: connectionId },
		{ agentKey: 'known', agentProvider: 'external' },
	]) {
		const app = new App('reports').agentProfile('known');
		class Report {
			static review = app.agent('review', { instructions: 'Review', responseField: 'out', order: 1, ...options });
		}
		app.workflow('report', Report);
		assert.throws(() => app.manifest(), /agentKey requires an automatic step/);
	}
});
