import { readFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';
import { format } from 'node:util';

function namedWorkflowSteps(placements) {
  const byKey = new Map();
  for (const p of placements) {
    if (p.order !== undefined || typeof p.stepKey !== 'string' || !/^[a-zA-Z][a-zA-Z0-9_.-]{0,119}$/.test(p.stepKey) || byKey.has(p.stepKey))
      throw new Error('Named workflows require every step to have a unique key and no numeric order');
    if (p.elseStep !== undefined && !p.when?.trim()) throw new Error('elseStep requires when');
    byKey.set(p.stepKey, p);
  }
  const incoming = new Map([...byKey.keys()].map(key => [key, 0]));
  const successors = p => new Set([p.nextStep, p.elseStep, p.onTimeoutStep].filter(key => key !== undefined && key !== '$end'));
  for (const p of placements) {
    for (const target of successors(p)) {
      if (!byKey.has(target)) throw new Error(`Unknown next step: ${target}`);
      incoming.set(target, incoming.get(target) + 1);
    }
  }
  const ready = [...incoming].filter(([, count]) => count === 0).map(([key]) => key);
  if (ready.length !== 1) throw new Error('Named workflows require one starting step');
  const ordered = [];
  while (ready.length) {
    const p = byKey.get(ready.sort().shift());
    ordered.push(p);
    for (const target of successors(p)) {
      incoming.set(target, incoming.get(target) - 1);
      if (!incoming.get(target)) ready.push(target);
    }
  }
  if (ordered.length !== placements.length) throw new Error('Named workflows cannot contain cycles');
  return ordered;
}

const codeKey = /^[a-zA-Z][a-zA-Z0-9_.-]{0,119}$/;
const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

function validGuid(value) {
	return typeof value === 'string' && guid.test(value) && value !== '00000000-0000-0000-0000-000000000000';
}

function distinctList(values, max, validate, label, normalize = value => value) {
	if (!Array.isArray(values) || values.length > max || ![...values].every(validate)
		|| new Set(values.map(normalize)).size !== values.length)
		throw new Error(`Provide up to ${max} distinct valid ${label}`);
	return [...values];
}

const queryUnavailable = 'The saved query was unavailable for this SDK invocation.';
const invalidQueryParameters = 'Supply at most 32 uniquely named scalar SQL parameters.';

const localContext = Object.freeze({
	async queryData() {
		throw new Error('SDK data queries require an active connected worker invocation.');
	},
});

function queryParameters(parameters) {
	if (parameters == null) return null;
	if (typeof parameters !== 'object' ||
		![null, Object.prototype].includes(Object.getPrototypeOf(parameters)))
		throw new TypeError(invalidQueryParameters);
	const entries = Object.entries(parameters);
	const names = new Set();
	for (const [key, value] of entries) {
		const canonical = key.toLowerCase();
		const scalar = value === null || typeof value === 'boolean' || Number.isFinite(value)
			|| (typeof value === 'string' && value.length <= 4096);
		if (!/^[A-Za-z_][A-Za-z0-9_]{0,62}$/.test(key) || names.has(canonical) || !scalar)
			throw new TypeError(invalidQueryParameters);
		names.add(canonical);
	}
	if (names.size > 32) throw new TypeError(invalidQueryParameters);
	return Object.fromEntries(entries);
}

/**
 * A handler-local snapshot of the effective JSON input.
 * @template {object} [T=Record<string, unknown>]
 */
export class PlaceContextEvent {
	/** @param {T} data */
	constructor(data) {
		/** @type {T} */
		this.data = JSON.parse(JSON.stringify(data));
	}
}

export class App {
	#agents = new Map();
	#queues = new Map();
  #jobs = new Map();
  #workflows = new Map();
  #steps = new Map();
  #placements = [];
  #references = new Map();
  #config;

  constructor(packageName, config) {
    this.package = packageName;
    if (config) this.configure(config);
  }

  configure({ endpoint, projectId, apiKey }) {
    const base = new URL(endpoint);
    if (!['http:', 'https:'].includes(base.protocol) || base.username || base.password || base.search || base.hash
      || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(projectId)
      || projectId === '00000000-0000-0000-0000-000000000000' || !apiKey) throw new Error('SDK configuration requires an HTTP(S) endpoint, project ID and API key');
    this.#config = { endpoint, projectId, apiKey };
    return this;
  }

  #request(path, payload) {
    if (!this.#config) throw new Error('Configure the SDK endpoint, project ID and API key first');
    const { endpoint, projectId, apiKey } = this.#config;
    return this.#post(endpoint, projectId, apiKey, path, payload);
  }

  invokePath(path, input) { return this.#request('code/invoke', { package: this.package, path, input }); }
  cancel(run) { return this.#request('code/cancel', run); }
  getRun(run) { return this.#request('code/status', run); }

  #place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep } = {}) {
    if (stepKey === undefined && (nextStep !== undefined || elseStep !== undefined)) throw new Error("Routing requires stepKey");
	if (order !== undefined || stepKey !== undefined || delaySeconds !== undefined || responseTimeoutSeconds !== undefined || onTimeoutStep !== undefined) this.#placements.push({ key, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
  }

  #register(key, step) {
    if (this.#steps.has(key)) throw new Error(`Duplicate declaration: ${key}`);
    this.#steps.set(key, step);
    const reference = Object.freeze({ ...step });
    this.#references.set(reference, key);
    return reference;
  }

  job(key, fn, { name = key, description = null, parameters = [], defaults = {}, input = 'raw', order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep, mcp } = {}) {
	if (mcp != null) throw new Error('MCP restrictions require a named automatic agent task');
	if (input !== 'raw' && input !== 'event') throw new TypeError("Job input mode must be 'raw' or 'event'");
    const step = this.#register(key, { type: 'job', job: key });
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    this.#jobs.set(key, { fn, input, definition: { key, name, description, parameters, defaults } });
    return step;
  }

  human(key, { instructions, responseField, responseType = 'text', order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep, mcp }) {
	if (mcp != null) throw new Error('MCP restrictions require a named automatic agent task');
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'humanInput', instructions, responseField, responseType, agentProvider: 'external' });
  }

  agent(key, { instructions, responseField, agentProvider = 'automatic', connectionId, model, agentId, agentKey, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep, mcp }) {
	if (mcp != null) throw new Error('MCP restrictions require a named automatic agent task');
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'agentInput', instructions, responseField, agentProvider, connectionId, model, agentId,
		...(agentKey == null ? {} : { agentKey }) });
  }

  agentTask(key, { instructions, responseField, connectionId, model, agentId, agentKey, mcp, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep }) {
    if (!connectionId || !model) throw new Error('Agent tasks require connectionId and model');
	let binding;
	if (mcp != null) {
		if (typeof stepKey !== 'string' || !codeKey.test(stepKey) || order !== undefined
			|| (agentKey == null ? !validGuid(agentId) : typeof agentKey !== 'string' || !codeKey.test(agentKey) || agentId != null))
			throw new Error('MCP restrictions require a named agent task with one configured agent');
		if (typeof mcp !== 'object' || Array.isArray(mcp) || Object.keys(mcp).length !== 2
			|| !Object.hasOwn(mcp, 'connectionId') || !Object.hasOwn(mcp, 'tools') || !validGuid(mcp.connectionId)
			|| !Array.isArray(mcp.tools) || !mcp.tools.length)
			throw new Error('Provide a configured MCP connection ID and 1–32 distinct literal MCP tool names');
		const tools = distinctList(mcp.tools, 32,
			tool => typeof tool === 'string' && /^[A-Za-z0-9_.-]{1,200}$/.test(tool), 'literal MCP tool names');
		binding = Object.freeze({ connectionId: mcp.connectionId, tools: Object.freeze(tools) });
	}
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'agentTask', instructions, responseField, connectionId, model, agentId, agentProvider: 'automatic',
		...(agentKey == null ? {} : { agentKey }), ...(binding ? { mcp: binding } : {}) });
  }

	subWorkflow(key, { childWorkflow, stepKey, nextStep, when, elseStep, delaySeconds } = {}) {
		if (typeof childWorkflow !== 'string' || !codeKey.test(childWorkflow))
			throw new Error('Provide a child workflow key declared in this package');
		if (typeof stepKey !== 'string' || !codeKey.test(stepKey))
			throw new Error('Nested workflows require a named step');
		const step = this.#register(key, { type: 'subWorkflow', childWorkflow });
		this.#place(key, { stepKey, nextStep, when, elseStep, delaySeconds });
		return step;
	}

	// Project profiles are separate from the agent() workflow-step declaration.
	agentProfile(key, {
		name = key, instructions = '', parent, children = [], modelConnectionId = null, model = null,
		workflowAccess = 'none', tableAccess = 'none', sourceAccess = 'none', artifactAccess = 'none',
		workflowKeys = [], mcpConnectionIds = [], sourceCapabilities = [],
	} = {}) {
		const validKey = value => typeof value === 'string' && codeKey.test(value);
		if (!validKey(key) || (parent != null && !validKey(parent))) throw new Error('Invalid agent profile key or parent key');
		if (this.#agents.has(key)) throw new Error(`Duplicate agent profile: ${key}`);
		if (this.#agents.size >= 32) throw new Error('A manifest supports up to 32 agents');
		if (typeof name !== 'string' || !name.trim() || name.trim().length > 60
			|| typeof instructions !== 'string' || instructions.length > 8000)
			throw new Error('Provide an agent name up to 60 characters and instructions up to 8,000 characters');
		if (!(modelConnectionId == null && model == null)
			&& !(validGuid(modelConnectionId) && typeof model === 'string' && model.trim() && model.length <= 200))
			throw new Error('Specify both an existing model connection and model, or neither');
		if (!['none', 'read', 'run', 'manage'].includes(workflowAccess)
			|| !['none', 'read'].includes(tableAccess) || !['none', 'read', 'manage'].includes(sourceAccess)
			|| !['none', 'read'].includes(artifactAccess))
			throw new Error('Invalid agent profile access level');
		this.#agents.set(key, {
			parent, children: distinctList(children, 32, validKey, 'child agent keys'),
			definition: {
				key, name, instructions, modelConnectionId, model, workflowAccess, tableAccess, sourceAccess, artifactAccess,
				workflowKeys: distinctList(workflowKeys, 200, validKey, 'workflow keys'),
				mcpConnectionIds: distinctList(mcpConnectionIds, 32, validGuid, 'MCP connection IDs', id => id.toLowerCase()),
				sourceCapabilities: distinctList(sourceCapabilities, 4,
					value => ['metadata', 'search', 'connect', 'pipeline'].includes(value), 'source capabilities'),
			},
		});
		return this;
	}

	#agentManifest() {
		const parents = new Map();
		const names = new Set();
		const link = (child, parent) => {
			if (!this.#agents.has(child) || !this.#agents.has(parent))
				throw new Error('Agent relationships must reference profiles declared in this package');
			if (parents.has(child) && parents.get(child) !== parent) throw new Error(`Conflicting parents for '${child}'`);
			parents.set(child, parent);
		};
		for (const [key, { parent, children, definition }] of this.#agents) {
			const name = definition.name.trim().toUpperCase();
			if (names.has(name)) throw new Error('Agent profiles require unique names');
			names.add(name);
			const { workflowKeys, workflowAccess } = definition;
			if (workflowKeys.length && (workflowAccess === 'none' || workflowKeys.some(key => !this.#workflows.has(key))))
				throw new Error('Agent workflow allowlists require explicit workflow access and workflows declared in this package');
			if (parent != null) link(key, parent);
			for (const child of children) link(child, key);
		}
		for (const key of parents.keys()) {
			const visited = new Set([key]);
			for (let parent = parents.get(key); parent !== undefined; parent = parents.get(parent)) {
				if (visited.has(parent)) throw new Error('Agent parent relationships cannot contain cycles');
				visited.add(parent);
			}
		}
		return [...this.#agents].map(([key, { definition }]) => ({
			...definition, parentKey: parents.get(key) ?? null,
			workflowKeys: [...definition.workflowKeys], mcpConnectionIds: [...definition.mcpConnectionIds],
			sourceCapabilities: [...definition.sourceCapabilities],
		}));
	}

  workflow(key, type, { name = key, description = null } = {}) {
    if (typeof type !== 'function') throw new Error('Workflow metadata belongs to a class');
    this.#register(key, null);
    this.#workflows.set(key, { key, name, description });
    for (const descriptor of Object.values(Object.getOwnPropertyDescriptors(type))) {
      const member = this.#references.get(descriptor.value);
      for (const placement of this.#placements.filter(p => p.key === member)) {
        if (placement.workflow) throw new Error('A step already belongs to a workflow class');
        placement.workflow = key;
      }
    }
    return type;
  }

	// Declare intake for a workflow owned by this package; syncing does not enqueue work.
	queue(key, {
		workflow, name = key, enabled = false, messageTtlSeconds = 86400, receiptRetentionDays = 30,
		maxAttempts = 3, retryDelaySeconds = 3, deliveryDelaySeconds = 0,
	} = {}) {
		if (typeof key !== 'string' || !codeKey.test(key)) throw new Error('Invalid queue key');
		if (typeof workflow !== 'string' || !codeKey.test(workflow)) throw new Error('Invalid queue workflow key');
		if (this.#queues.has(key)) throw new Error(`Duplicate queue key: ${key}`);
		if (this.#queues.size >= 100) throw new Error('A manifest supports up to 100 queues');
		if (typeof name !== 'string' || !(name = name.trim()) || name.length > 120)
			throw new Error('Queue name must contain 1–120 characters');
		const canonicalName = name.toUpperCase();
		if ([...this.#queues.values()].some(queue => queue.name.toUpperCase() === canonicalName))
			throw new Error(`Duplicate queue name: ${name}`);
		if (typeof enabled !== 'boolean') throw new TypeError('Queue enabled must be a boolean');
		const policy = { messageTtlSeconds, receiptRetentionDays, maxAttempts, retryDelaySeconds, deliveryDelaySeconds };
		for (const [field, min, max] of [
			['messageTtlSeconds', 1, 604800],
			['receiptRetentionDays', 1, 365],
			['maxAttempts', 1, 10],
			['retryDelaySeconds', 1, 86400],
			['deliveryDelaySeconds', 0, 604800],
		]) {
			const value = policy[field];
			if (!Number.isInteger(value) || value < min || value > max)
				throw new RangeError(`Queue ${field} must be an integer between ${min} and ${max}`);
		}
		this.#queues.set(key, { key, workflow, name, enabled, ...policy });
		return this;
	}

  manifest() {
    if (this.#placements.some(p => !this.#workflows.has(p.workflow))) throw new Error('A step references an undeclared workflow');
	let usesMcp = false;
	let usesNesting = false;
	for (const { key, delaySeconds, stepKey, when, responseTimeoutSeconds, onTimeoutStep } of this.#placements) {
		const { type, agentProvider, agentKey, agentId, mcp, childWorkflow } = this.#steps.get(key);
		if (type === 'subWorkflow') {
			usesNesting = true;
			if (!this.#workflows.has(childWorkflow))
				throw new Error('Each child workflow must be declared in this package');
		}
		if (agentKey != null && (agentId != null || agentProvider !== 'automatic' || !this.#agents.has(agentKey)))
			throw new Error('agentKey requires an automatic step, an agent profile declared in this package, and no agentId');
		if (mcp) {
			usesMcp = true;
			if (agentKey != null && !this.#agents.get(agentKey).definition.mcpConnectionIds
				.some(id => id.toLowerCase() === mcp.connectionId.toLowerCase()))
				throw new Error('The MCP connection must be assigned to the code-defined agent selected by this step');
		}
		if (delaySeconds !== undefined && (!Number.isInteger(delaySeconds) || delaySeconds < 1
			|| delaySeconds > 2147483647 || stepKey === undefined || when != null))
			throw new Error('A positive delaySeconds requires a named step without when');
		if (responseTimeoutSeconds !== undefined || onTimeoutStep !== undefined) {
			if (!Number.isInteger(responseTimeoutSeconds) || responseTimeoutSeconds < 1 || responseTimeoutSeconds > 2147483647
				|| stepKey === undefined || onTimeoutStep === '' || onTimeoutStep === '$end'
				|| !(type === 'humanInput' || (type === 'agentInput' && agentProvider === 'external')))
				throw new Error('A positive response timeout and optional named timeout route require a named human or external agent step');
		}
	}
	if ([...this.#queues.values()].some(({ workflow }) => !this.#workflows.has(workflow)))
		throw new Error('Each queue must target a workflow declared in this manifest');
	const workflowVersion = this.#placements.some(p => p.responseTimeoutSeconds !== undefined) ? 4
		: this.#placements.some(p => p.delaySeconds !== undefined) ? 3 : this.#placements.some(p => p.stepKey !== undefined) ? 2 : 1;
	const version = Math.max(workflowVersion, this.#queues.size ? 5 : 1, usesMcp ? 6 : 1, this.#agents.size ? 7 : 1, usesNesting ? 8 : 1);
    return { version, package: this.package,
		...(this.#agents.size ? { agents: this.#agentManifest() } : {}),
		...(this.#queues.size ? { queues: [...this.#queues.values()].map(queue => ({ ...queue })) } : {}),
      jobs: [...this.#jobs.values()].map(({ definition }) => definition),
      workflows: [...this.#workflows.values()].map(w => {
        const placements = this.#placements.filter(p => p.workflow === w.key);
        if (placements.some(p => p.stepKey !== undefined)) {
          return { ...w, steps: namedWorkflowSteps(placements).map(p => ({
            ...this.#steps.get(p.key), key: p.stepKey, nextStep: p.nextStep ?? '$end', when: p.when,
            ...(p.when?.trim() ? { elseStep: p.elseStep ?? '$end' } : {}),
			...(p.delaySeconds === undefined ? {} : { delaySeconds: p.delaySeconds }),
			...(p.responseTimeoutSeconds === undefined ? {} : { responseTimeoutSeconds: p.responseTimeoutSeconds, onTimeoutStep: p.onTimeoutStep }),
          })) };
        }
        placements.sort((a, b) => a.order - b.order);
        if (!placements.length || placements.some(p => !Number.isInteger(p.order) || p.order < 1)
          || new Set(placements.map(p => p.order)).size !== placements.length) throw new Error(`Workflow '${w.key}' requires steps with unique positive orders`);
        return { ...w, steps: placements.map(p => ({ ...this.#steps.get(p.key), when: p.when })) };
      }) };
  }

  async sync(url, projectId, apiKey, { overwrite = false } = {}) {
    if (url !== undefined) this.configure({ endpoint: url, projectId, apiKey });
    return this.#request(`code/sync?overwrite=${overwrite === true}`, this.manifest());
  }

  async #post(url, projectId, apiKey, path, payload, { signal, redactError = false } = {}) {
    const base = new URL(url);
    if (!['http:', 'https:'].includes(base.protocol) || base.username || base.password || base.search || base.hash) {
      throw new Error('Provide an HTTP(S) server URL without credentials, query, or fragment');
    }
    if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(projectId)) throw new Error('Invalid project ID');
	const timeout = AbortSignal.timeout(60000);
    const response = await fetch(`${url.replace(/\/$/, '')}/api/v1/projects/${projectId}/${path}`, {
      method: 'POST', redirect: 'error', signal: signal ? AbortSignal.any([signal, timeout]) : timeout,
      headers: { Authorization: `Bearer ${apiKey}`, 'Content-Type': 'application/json' }, body: JSON.stringify(payload),
    });
	if (!response.ok) {
		const status = response.status;
		if (redactError) {
			void response.body?.cancel().catch(() => {});
			throw Object.assign(new Error(queryUnavailable), { status });
		}
		throw Object.assign(new Error(`PlaceContext request failed (${status}): ${await response.text()}`), { status });
	}
    return response.json();
  }

	async #queryData(url, projectId, apiKey, lease, name, parameters, signal) {
		const origin = new URL(url);
		if (origin.protocol !== 'https:' && origin.hostname !== 'localhost'
			&& origin.hostname !== '[::1]' && !/^127(?:\.\d{1,3}){3}$/.test(origin.hostname))
			throw new Error('SDK data queries require HTTPS outside local loopback.');
		if (typeof name !== 'string' || !name.trim() || name.length > 200)
			throw new TypeError('Provide a saved query name of up to 200 characters.');
		signal.throwIfAborted();
		const payload = { ...lease, queryName: name, parameters: queryParameters(parameters) };
		try {
			const result = await this.#post(url, projectId, apiKey, 'sdk/data/query', payload, { signal, redactError: true });
			signal.throwIfAborted();
			const { columns, rows, truncated } = result;
			if (!Array.isArray(columns) || columns.some(column => typeof column !== 'string')
				|| !Array.isArray(rows) || rows.some(row => !Array.isArray(row) || row.length !== columns.length
					|| row.some(cell => cell !== null && typeof cell !== 'string')) || typeof truncated !== 'boolean')
				throw new Error('Invalid SDK data query response.');
			return { columns, rows, truncated };
		} catch (error) {
			signal.throwIfAborted();
			const failure = new Error(queryUnavailable);
			if (Number.isInteger(error?.status)) failure.status = error.status;
			throw failure;
		}
	}

  async invoke(key, payload, context = localContext) {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) throw new Error('Job input must be a JSON object');
    const job = this.#jobs.get(key);
    if (!job) throw new Error(`Unknown job: ${key}`);
    const values = { ...job.definition.defaults, ...payload };
    for (const p of job.definition.parameters) {
      if (p.required !== false && (values[p.name] === undefined || values[p.name] === null)) throw new Error(`Missing input: ${p.name}`);
    }
	const input = job.input === 'event' ? new PlaceContextEvent(values) : values;
    // Keep local CLI JSON output separate from function logging.
    const log = console.log;
    console.log = (...args) => process.stderr.write(format(...args) + '\n');
    try { return await job.fn(input, context); } finally { console.log = log; }
  }

  async run() {
    if (['invoke-path', 'cancel', 'status'].includes(process.argv[2])) {
      const action = process.argv[2];
      if (process.argv.length !== (action === 'invoke-path' ? 6 : 5)) throw new Error('Usage: invoke-path URL PROJECT_ID PATH | cancel URL PROJECT_ID | status URL PROJECT_ID; JSON on stdin');
      this.configure({ endpoint: process.argv[3], projectId: process.argv[4], apiKey: process.env.PLACECONTEXT_API_KEY });
      const input = JSON.parse(readFileSync(0, 'utf8'));
      const result = action === 'invoke-path' ? await this.invokePath(process.argv[5], input) : action === 'cancel' ? await this.cancel(input) : await this.getRun(input);
      console.log(JSON.stringify(result));
      return;
    }
    if (process.argv[2] === 'sync') {
      if (![5, 6].includes(process.argv.length) || (process.argv.length === 6 && process.argv[5] !== '--overwrite') || !process.env.PLACECONTEXT_API_KEY) {
        throw new Error('Usage: sync URL PROJECT_ID [--overwrite]; set PLACECONTEXT_API_KEY');
      }
      console.log(JSON.stringify(await this.sync(process.argv[3], process.argv[4], process.env.PLACECONTEXT_API_KEY, { overwrite: process.argv[5] === '--overwrite' })));
      return;
    }
    if (process.argv[2] === 'manifest') {
      console.log(JSON.stringify(this.manifest(), null, 2));
      return;
    }
    if (process.argv[2] === 'worker') {
      if (![5, 6].includes(process.argv.length) || (process.argv.length === 6 && process.argv[5] !== '--once') || !process.env.PLACECONTEXT_API_KEY) {
        throw new Error('Usage: worker URL PROJECT_ID [--once]; set PLACECONTEXT_API_KEY');
      }
      await this.serve(process.argv[3], process.argv[4], process.env.PLACECONTEXT_API_KEY, { once: process.argv[5] === '--once' });
      return;
    }
    if (process.argv[2] === 'invoke' && process.argv.length === 4) {
      const result = JSON.stringify(await this.invoke(process.argv[3], JSON.parse(readFileSync(0, 'utf8'))));
      if (result === undefined) throw new Error('Jobs must return a JSON value');
      console.log(result);
      return;
    }
    throw new Error('Usage: manifest | sync URL PROJECT_ID [--overwrite] | worker URL PROJECT_ID [--once] | invoke FUNCTION');
  }

  async serve(url, projectId, apiKey, { once = false, signal } = {}) {
    await this.sync(url, projectId, apiKey);
    ({ endpoint: url, projectId, apiKey } = this.#config);
    console.error(`SDK '${this.package}' connected. Functions execute in this process.`);
    while (true) {
      signal?.throwIfAborted();
      const { work } = await this.#post(url, projectId, apiKey, 'sdk/claim', { package: this.package });
      if (!work) { await delay(1000, undefined, { signal }); continue; }
      const lease = { id: work.id, lease: work.lease };
      const cancellation = new AbortController();
      const jobSignal = signal ? AbortSignal.any([signal, cancellation.signal]) : cancellation.signal;
		const context = Object.freeze({
			signal: jobSignal,
			queryData: (name, parameters, { signal: querySignal } = {}) =>
				this.#queryData(url, projectId, apiKey, lease, name, parameters,
					querySignal ? AbortSignal.any([jobSignal, querySignal]) : jobSignal),
		});
      let heartbeatError;
      let beating = false;
      let pending;
      const timer = setInterval(() => {
        if (beating) return;
        beating = true;
        pending = this.#post(url, projectId, apiKey, 'sdk/heartbeat', lease)
          .catch(error => { heartbeatError = error; cancellation.abort(new DOMException('The SDK invocation could not retain its lease.', 'AbortError')); }).finally(() => { beating = false; });
      }, 2000);
      let completed;
      try {
        const output = await this.invoke(work.function, work.input, context);
        if (JSON.stringify(output) === undefined) throw new Error('Jobs must return a JSON value');
        completed = { ...lease, output };
      } catch (error) {
        completed = { ...lease, error: String(error?.message ?? error).slice(0, 4000) };
      } finally {
		cancellation.abort(new DOMException('The SDK invocation is no longer active.', 'AbortError'));
        clearInterval(timer);
        await pending;
      }
      signal?.throwIfAborted();
      if (heartbeatError?.status === 409) console.error(`SDK invocation cancelled: ${work.id}`);
      else {
        if (heartbeatError) throw heartbeatError;
        try { await this.#post(url, projectId, apiKey, 'sdk/complete', completed); }
        catch (error) { if (error.status !== 409) throw error; }
        console.error(`SDK finished ${work.function} (${work.id}).`);
      }
      if (once) return;
    }
  }
}
