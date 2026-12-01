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

export class App {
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

  job(key, fn, { name = key, description = null, parameters = [], defaults = {}, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep } = {}) {
    const step = this.#register(key, { type: 'job', job: key });
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    this.#jobs.set(key, { fn, definition: { key, name, description, parameters, defaults } });
    return step;
  }

  human(key, { instructions, responseField, responseType = 'text', order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep }) {
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'humanInput', instructions, responseField, responseType, agentProvider: 'external' });
  }

  agent(key, { instructions, responseField, agentProvider = 'automatic', connectionId, model, agentId, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep }) {
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'agentInput', instructions, responseField, agentProvider, connectionId, model, agentId });
  }

  agentTask(key, { instructions, responseField, connectionId, model, agentId, order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep }) {
    if (!connectionId || !model) throw new Error('Agent tasks require connectionId and model');
    this.#place(key, { order, when, stepKey, nextStep, elseStep, delaySeconds, responseTimeoutSeconds, onTimeoutStep });
    return this.#register(key, { type: 'agentTask', instructions, responseField, connectionId, model, agentId, agentProvider: 'automatic' });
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

  manifest() {
    if (this.#placements.some(p => !this.#workflows.has(p.workflow))) throw new Error('A step references an undeclared workflow');
	for (const { key, delaySeconds, stepKey, when, responseTimeoutSeconds, onTimeoutStep } of this.#placements) {
		if (delaySeconds !== undefined && (!Number.isInteger(delaySeconds) || delaySeconds < 1
			|| delaySeconds > 2147483647 || stepKey === undefined || when != null))
			throw new Error('A positive delaySeconds requires a named step without when');
		if (responseTimeoutSeconds !== undefined || onTimeoutStep !== undefined) {
			const { type, agentProvider } = this.#steps.get(key);
			if (!Number.isInteger(responseTimeoutSeconds) || responseTimeoutSeconds < 1 || responseTimeoutSeconds > 2147483647
				|| stepKey === undefined || onTimeoutStep === '' || onTimeoutStep === '$end'
				|| !(type === 'humanInput' || (type === 'agentInput' && agentProvider === 'external')))
				throw new Error('A positive response timeout and optional named timeout route require a named human or external agent step');
		}
	}
	const version = this.#placements.some(p => p.responseTimeoutSeconds !== undefined) ? 4
		: this.#placements.some(p => p.delaySeconds !== undefined) ? 3 : this.#placements.some(p => p.stepKey !== undefined) ? 2 : 1;
    return { version, package: this.package,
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
    // Keep local CLI JSON output separate from function logging.
    const log = console.log;
    console.log = (...args) => process.stderr.write(format(...args) + '\n');
    try { return await job.fn(values, context); } finally { console.log = log; }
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
