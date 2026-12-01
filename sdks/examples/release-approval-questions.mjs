import { createServer } from 'node:http';
import { pathToFileURL } from 'node:url';
import { questions } from './release-approval.mjs';

// Fixed local responses for the host's question interface only. No model or external calls.
export function createQuestionFixture() {
	return createServer(async (request, response) => {
		if (request.method !== 'POST' || request.url !== '/v1/chat/completions') {
			response.writeHead(404).end();
			return;
		}
		try {
			let body = '';
			for await (const chunk of request) {
				body += chunk;
				if (body.length > 100_000) {
					response.writeHead(413).end();
					return;
				}
			}
			const messages = JSON.parse(body).messages;
			const question = JSON.parse(messages.findLast(message => message.role === 'user').content).reviewInstructions;
			if (!Object.values(questions).includes(question)) {
				response.writeHead(422).end();
				return;
			}
			response.writeHead(200, { 'Content-Type': 'application/json' });
			response.end(JSON.stringify({
				choices: [{ message: { tool_calls: [{
					function: { name: 'ask_question', arguments: JSON.stringify({ question }) },
				}] } }],
			}));
		} catch {
			response.writeHead(400).end();
		}
	});
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
	const port = Number(process.env.PORT ?? 7711);
	createQuestionFixture().listen(port, '127.0.0.1', () =>
		console.log(`Synthetic questions only: http://127.0.0.1:${port}/v1/chat/completions`));
}
