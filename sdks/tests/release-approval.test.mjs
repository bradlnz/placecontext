import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { once } from 'node:events';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { questions } from '../examples/release-approval.mjs';
import { createQuestionFixture } from '../examples/release-approval-questions.mjs';

const program = fileURLToPath(new URL('../examples/release-approval.mjs', import.meta.url));
const run = (args, input) => JSON.parse(execFileSync(process.execPath, [program, ...args], {
	encoding: 'utf8',
	input: input === undefined ? undefined : JSON.stringify(input),
}));

test('SDK manifest encodes separate external review and human decisions with named branches', () => {
	const manifest = run(['manifest']);
	assert.equal(manifest.version, 2);
	const steps = manifest.workflows[0].steps;
	assert.deepEqual(steps.map(({ key, type, nextStep }) => [key, type, nextStep]), [
		['evidence', 'job', 'review'], ['review', 'agentInput', 'decision'],
		['decision', 'humanInput', 'record-approval'], ['record-approval', 'job', '$end'],
		['record-decline', 'job', '$end'],
	]);
	assert.equal(steps[1].agentProvider, 'external');
	assert.equal(steps[1].responseField, 'review');
	assert.equal(steps[2].responseField, 'approved');
	assert.equal(steps[2].responseType, 'yesNo');
	assert.equal(steps[3].when, 'eq:approved:true');
	assert.equal(steps[3].elseStep, 'record-decline');
});

test('local SDK jobs produce only synthetic receipts for the chosen decision', () => {
	const { evidence } = run(['invoke', 'collect-evidence'], {});
	assert.equal(evidence.synthetic, true);
	assert.match(evidence.fixtureSha256, /^[a-f0-9]{64}$/);
	assert.equal(evidence.checks.length, 4);
	const review = 'Mock reviewer fixture.';
	for (const [command, approved, decision] of [
		['record-approval', true, 'approved'], ['record-decline', false, 'declined'],
	]) {
		assert.deepEqual(run(['invoke', command], { evidence, review, approved }), {
			kind: 'synthetic-release-evidence', decision, evidence, review, humanApproved: approved,
			published: false, deployed: false, signed: false,
		});
	}
});

test('local question fixture serves only the two predefined demo questions', async t => {
	const server = createQuestionFixture().listen(0, '127.0.0.1');
	await once(server, 'listening');
	t.after(async () => {
		server.closeAllConnections();
		await new Promise(resolve => server.close(resolve));
	});
	const url = `http://127.0.0.1:${server.address().port}/v1/chat/completions`;
	const request = question => fetch(url, {
		method: 'POST',
		body: JSON.stringify({ messages: [{ role: 'user', content: JSON.stringify({ reviewInstructions: question }) }] }),
	});
	for (const question of Object.values(questions)) {
		const reply = await request(question);
		assert.equal(reply.status, 200);
		const tool = (await reply.json()).choices[0].message.tool_calls[0].function;
		assert.equal(tool.name, 'ask_question');
		assert.deepEqual(JSON.parse(tool.arguments), { question });
	}
	assert.equal((await request('some other workflow')).status, 422);
});
