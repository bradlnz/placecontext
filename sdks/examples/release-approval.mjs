import { createHash } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { App } from '../node/index.mjs';

export const app = new App('release-approval-demo');

export const questions = Object.freeze({
	review: 'Review the synthetic release evidence. For this no-model demo, paste the labelled reviewer fixture from the runbook.',
	decision: 'Record an approval for this synthetic release? This records evidence only and does not publish or deploy anything.',
});

function collectEvidence() {
	const fixtureArtifact = 'PlaceContext synthetic release fixture; not a built artifact';
	return {
		evidence: {
			synthetic: true,
			candidate: 'demo-service 1.4.0-rc.2',
			ticket: 'DEMO-142',
			fixtureSha256: createHash('sha256').update(fixtureArtifact).digest('hex'),
			checks: [
				{ name: 'unit tests', status: 'pass', detail: '148 passed' },
				{ name: 'integration tests', status: 'pass', detail: '24 passed' },
				{ name: 'dependency scan', status: 'advisory', detail: 'No high or critical findings; one informational advisory' },
				{ name: 'rollback rehearsal', status: 'pass', detail: 'Previous image restored in a simulated 42 seconds' },
			],
		},
	};
}

function receipt({ evidence, review, approved }, expectedApproval) {
	if (evidence?.synthetic !== true || typeof review !== 'string' || !review.trim() || approved !== expectedApproval)
		throw new Error('A synthetic evidence record, reviewer response and matching human decision are required.');
	return {
		kind: 'synthetic-release-evidence',
		decision: approved ? 'approved' : 'declined',
		evidence,
		review,
		humanApproved: approved,
		published: false,
		deployed: false,
		signed: false,
	};
}

class ReleaseApproval {
	static evidence = app.job('collect-evidence', collectEvidence, {
		name: 'Collect synthetic release evidence', stepKey: 'evidence', nextStep: 'review',
	});

	static review = app.agent('review-evidence', {
		instructions: questions.review, responseField: 'review', agentProvider: 'external',
		stepKey: 'review', nextStep: 'decision',
	});

	static decision = app.human('approve-release', {
		instructions: questions.decision, responseField: 'approved', responseType: 'yesNo',
		stepKey: 'decision', nextStep: 'record-approval',
	});

	static approve = app.job('record-approval', input => receipt(input, true), {
		name: 'Record simulated approval', stepKey: 'record-approval',
		when: 'eq:approved:true', nextStep: '$end', elseStep: 'record-decline',
	});

	static decline = app.job('record-decline', input => receipt(input, false), {
		name: 'Record simulated decline', stepKey: 'record-decline', nextStep: '$end',
	});
}

app.workflow('release-approval', ReleaseApproval, {
	name: 'Synthetic release approval',
	description: 'Collect fake evidence, receive a mock reviewer response, and record a separate human decision.',
});

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await app.run();
