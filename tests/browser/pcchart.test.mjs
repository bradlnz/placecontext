import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../../src/PlaceContext.Host/wwwroot/pcchart.js', import.meta.url), 'utf8');
const spec = { type: 'bar', title: 'Counts', labels: ['A', 'B'], series: [{ name: 'Count', values: [3, 7] }] };

function setup() {
  class Element {
    constructor(tag) {
      this.tag = tag;
      this.attributes = {};
      this.children = [];
      this.clientWidth = 500;
      this.clientHeight = 280;
    }
    setAttribute(name, value) { this.attributes[name] = String(value); }
    getAttribute(name) { return this.attributes[name]; }
    contains(element) { return this === element || this.children.some(child => child.contains(element)); }
    addEventListener(type, callback) { this['on' + type] = callback; }
    appendChild(child) { child.parentElement = this; this.children.push(child); return child; }
    replaceChildren(...children) {
      for (const child of this.children) {
        child.parentElement = null;
      }
      this.children = [];
      for (const child of children) {
        this.appendChild(child);
      }
    }
    remove() {
      if (this.parentElement) {
        this.parentElement.children = this.parentElement.children.filter(child => child !== this);
        this.parentElement = null;
      }
    }
    find(tag) { return this.children.flatMap(child => [...(child.tag === tag ? [child] : []), ...child.find(tag)]); }
  }
  const elements = new Map();
  const shell = new Element('div');
  shell.setAttribute('data-theme', 'light');
  elements.set('dcshell', shell);
  let mutation, resize;
  const observed = new Set();
  const context = {
    console, queueMicrotask, Intl, clearTimeout, setTimeout, addEventListener() {},
    document: {
      documentElement: { dataset: {} },
      getElementById: id => elements.get(id),
      createElementNS: (_, tag) => new Element(tag),
    },
    MutationObserver: class {
      constructor(callback) { mutation = callback; }
      observe() {}
    },
    ResizeObserver: class {
      constructor(callback) { resize = callback; }
      observe(element) { observed.add(element); }
      unobserve(element) { observed.delete(element); }
    },
  };
  context.window = context;
  runInNewContext(source, context);
  return {
    api: context.pcchart, observed,
    host(id, width = 500) {
      const element = new Element('div');
      Object.assign(element, { id, clientWidth: width });
      elements.set(id, element);
      mutation();
      return element;
    },
    rename(element, id) { elements.delete(element.id); element.id = id; elements.set(id, element); mutation(); },
    resize(element, width) { element.clientWidth = width; resize([{ target: element }]); },
    theme(value) { shell.setAttribute('data-theme', value); mutation(); },
  };
}

const flush = () => new Promise(resolve => queueMicrotask(resolve));

test('renders real SVG bars with labels and accessible values, without a chart library', () => {
  const h = setup(), host = h.host('chart');
  h.api.render('chart', JSON.stringify(spec));
  assert.equal(host.find('svg').length, 1);
  assert.equal(host.find('rect').length, 2);
  assert.equal(host.find('rect')[1].getAttribute('aria-label'), 'Count · B: 7');
  assert.ok(Number(host.find('rect')[1].getAttribute('height')) > Number(host.find('rect')[0].getAttribute('height')));
});

test('late containers and replacements render without another interop call', async () => {
  const h = setup();
  h.api.render('chart', spec);
  const old = h.host('chart');
  await flush();
  assert.equal(old.find('rect').length, 2);
  const replacement = h.host('chart');
  await flush();
  assert.equal(old.find('svg').length, 0);
  assert.equal(replacement.find('rect').length, 2);
  assert.equal(h.observed.has(old), false);
});

test('reused hosts release the old chart before rendering the whole batch', async () => {
  const h = setup(), first = h.host('a'), second = h.host('b');
  h.api.renderAll(['a', 'b'].map(id => ({ id, spec })));
  h.rename(first, 'c');
  h.rename(second, 'd');
  h.api.renderAll(['c', 'd'].map(id => ({ id, spec: { ...spec, type: 'line' } })));
  await flush();
  for (const host of [first, second]) {
    assert.equal(host.find('svg').length, 1);
    assert.equal(host.find('polyline').length, 1);
  }
});

test('hidden charts recover their dimensions on reveal and colors on theme changes', async () => {
  const h = setup(), host = h.host('chart', 0);
  h.api.render('chart', spec);
  const before = host.find('svg')[0];
  const color = host.find('rect')[0].getAttribute('fill');
  h.resize(host, 360);
  assert.match(host.find('svg')[0].getAttribute('viewBox'), /^0 0 360 /);
  assert.notEqual(host.find('svg')[0], before);
  h.theme('dark');
  await flush();
  assert.notEqual(host.find('rect')[0].getAttribute('fill'), color);
});

test('single-point lines, zero bars and negative values retain visible marks', () => {
  const h = setup(), host = h.host('chart');
  h.api.render('chart', { type: 'line', labels: ['A'], series: [{ name: 'Count', values: [7] }] });
  assert.equal(host.find('circle').length, 1);
  h.api.render('chart', { ...spec, labels: ['negative', 'zero', 'positive'], series: [{ name: 'Value', values: [-3, 0, 7] }] });
  const bars = host.find('rect');
  assert.equal(bars.length, 3);
  assert.ok(Number(bars[0].getAttribute('y')) > Number(bars[2].getAttribute('y')));
  assert.ok(Number(bars[1].getAttribute('height')) > 0);
});

test('pie charts support slices, a single full circle and empty values', () => {
  const h = setup(), host = h.host('chart');
  h.api.render('chart', { ...spec, type: 'pie' });
  assert.equal(host.find('path').length, 2);
  h.api.render('chart', { type: 'pie', labels: ['All'], series: [{ name: 'Total', values: [7] }] });
  assert.equal(host.find('circle').filter(circle => circle.getAttribute('role') === 'img').length, 1);
  h.api.render('chart', { ...spec, type: 'pie', series: [{ name: 'Total', values: [0, 0] }] });
  assert.ok(host.find('text').some(text => text.textContent === 'No non-zero values'));
});

test('invalid data is visible and does not prevent later charts rendering', () => {
  const h = setup(), invalid = h.host('invalid'), valid = h.host('valid');
  h.api.renderAll([{ id: 'invalid', spec: '{' }, { id: 'valid', spec }]);
  assert.ok(invalid.find('text').some(text => text.textContent.includes('invalid')));
  assert.equal(valid.find('rect').length, 2);
  h.api.render('invalid', { ...spec, series: [{ name: 'Bad', values: [1, Infinity] }] });
  assert.equal(invalid.find('rect').length, 0);
});

test('untrusted labels are text and extreme finite values produce finite coordinates', () => {
  const h = setup(), host = h.host('chart');
  h.api.render('chart', { ...spec, labels: ['<script>alert(1)</script>', 'B'], series: [{ name: 'Large', values: [-1e308, 1e308] }] });
  assert.equal(host.find('script').length, 0);
  assert.match(host.find('desc')[0].textContent, /<script>/);
  for (const bar of host.find('rect')) {
    assert.ok(Number.isFinite(Number(bar.getAttribute('y'))));
    assert.ok(Number.isFinite(Number(bar.getAttribute('height'))));
  }
});

test('destroy clears the output, observer and pending render', async () => {
  const h = setup(), host = h.host('chart');
  h.api.render('chart', spec);
  h.api.destroy('chart');
  assert.equal(host.find('svg').length, 0);
  assert.equal(h.observed.has(host), false);
  h.api.render('pending', spec);
  h.api.destroy('pending');
  const pending = h.host('pending');
  await flush();
  assert.equal(pending.find('svg').length, 0);
});

test('dashboard series use labelled markers without changing the values when switching to bars', () => {
  const h = setup(), host = h.host('dashboard');
  h.api.render('dashboard', { ...spec, type: 'line' }, true);
  assert.equal(host.find('polygon').length, 0);
  h.api.render('dashboard', { ...spec, type: 'area' }, true);
  assert.equal(host.find('polygon').length, 1);
  assert.ok(host.find('line').some(line => line.getAttribute('x1') === line.getAttribute('x2')));
  const marker = host.find('circle')[1];
  assert.equal(marker.getAttribute('aria-label'), 'Count · B: 7');
  assert.equal(marker.getAttribute('tabindex'), '0');
  assert.equal(typeof host.find('svg')[0].onfocusin, 'function');
  h.api.render('dashboard', spec, true);
  assert.equal(host.find('polygon').length, 0);
  assert.equal(host.find('rect')[1].getAttribute('aria-label'), 'Count · B: 7');
});


test('dashboard plots use their own brighter dark series and grid without changing other charts', async () => {
  const h = setup(), dashboard = h.host('dashboard'), standard = h.host('standard');
  h.theme('dark');
  await flush();
  const line = { ...spec, type: 'line' };
  h.api.render('dashboard', line, true);
  h.api.render('standard', line);
  assert.equal(dashboard.find('polyline')[0].getAttribute('stroke'), '#7ee2b8');
  assert.equal(standard.find('polyline')[0].getAttribute('stroke'), '#3987e5');
  assert.ok(dashboard.find('line').some(line => line.getAttribute('stroke') === 'var(--dashboard-grid)'));
  assert.ok(standard.find('line').every(line => line.getAttribute('stroke') !== 'var(--dashboard-grid)'));
});

test('time series and XY use proportional positions, not ordinal indexes', () => {
	const h = setup(), host = h.host('chart');
	const labels = ['2026-12-01T09:00:00Z', '2026-12-01T09:01:00Z', '2026-12-01T09:31:00Z'];
	const series = [{ name: 'Requests', values: [1, 2, 3] }];
	for (const [type, input] of [['line', labels], ['xy', ['0', '1', '31']]]) {
		h.api.render('chart', { type, labels: input, series }, true);
		const [a, b, c] = host.find('circle').map(circle => Number(circle.getAttribute('cx')));
		assert.ok(Math.abs((c - b) / (b - a) - 30) < 1e-4);
		if (type === 'xy') assert.equal(host.find('polyline').length, 0);
	}
});

test('histogram counts all samples and a status timeline joins only adjacent matching buckets', () => {
	const h = setup(), host = h.host('chart');
	const labels = ['A', 'B', 'C', 'D'];
	h.api.render('chart', { type: 'histogram', labels, series: [{ name: 'ms', values: [2, 3, 4, 8] }] }, true);
	assert.deepEqual(host.find('rect').map(rect => rect.getAttribute('aria-label').split(': ').at(-1)), ['3', '1']);
	for (const [type, expected] of [['timeline', 3], ['status', 4]]) {
		h.api.render('chart', { type, labels, series: [{ name: 'API', values: [0, 0, 1, 0] }] }, true);
		assert.equal(host.find('rect').length, expected);
	}
});

test('stacked bars share positions and candle tooltips describe all four values', () => {
	const h = setup(), host = h.host('chart');
	h.api.render('chart', { ...spec, type: 'stacked', series: [...spec.series, { name: 'Other', values: [2, 6] }] }, true);
	const bars = host.find('rect');
	assert.equal(bars[0].getAttribute('x'), bars[2].getAttribute('x'));
	assert.ok(+bars[2].getAttribute('y') < +bars[0].getAttribute('y'));
	h.api.render('chart', { type: 'candlestick', labels: ['09:00'], series:
		['open', 'high', 'low', 'close'].map((name, i) => ({ name, values: [[20, 30, 10, 25][i]] })) }, true);
	assert.equal(host.find('rect')[0].getAttribute('aria-label'), '09:00: open 20, high 30, low 10, close 25');
});

test('heatmaps show a green-to-red magnitude scale with exact labelled values', () => {
	const h = setup(), host = h.host('chart');
	h.api.render('chart', { type: 'heatmap', labels: ['Mon', 'Tue', 'Wed'],
		series: [{ name: 'Failures', values: [0, 10, 20] }] }, true);
	const marks = host.find('rect').filter(rect => rect.getAttribute('role') === 'img');
	assert.deepEqual(marks.map(rect => rect.getAttribute('fill')), [
		'var(--chart-low)', 'var(--chart-mid)', 'var(--chart-high)',
	]);
	assert.equal(marks[2].getAttribute('aria-label'), 'Failures · Wed: 20');
	assert.ok(host.find('text').some(text => text.textContent === 'High · 20'));
	h.api.render('chart', { type: 'heatmap', labels: ['Mon'], series: [{ name: 'Failures', values: [0] }] }, true);
	assert.ok(host.find('text').every(text => !text.textContent.includes('High')));
});

test('a count gauge uses its scale and keeps the actual red value visible over the maximum', () => {
	const h = setup(), host = h.host('chart');
	h.api.render('chart', { type: 'gauge', title: 'Failures', labels: ['Today'],
		series: [{ name: 'Failures', values: [28] }], indicators: { gaugeMax: 25, warningAt: 5, criticalAt: 20 }, indicatorLevel: 'Critical' }, true);
	assert.match(host.find('svg')[0].getAttribute('aria-label'), /28, range 0–25, Critical/);
	const paths = host.find('path');
	const bands = paths.filter(path => path.getAttribute('data-threshold'));
	assert.deepEqual(bands.map(path => path.getAttribute('stroke')), [
		'var(--chart-low)', 'var(--chart-mid)', 'var(--chart-high)',
	]);
	assert.deepEqual(bands.map(path => path.getAttribute('data-threshold')), ['Normal', 'Warning', 'Critical']);
	assert.match(host.find('svg')[0].getAttribute('aria-label'), /warning at 5, critical at 20/);
	const progress = paths.find(path => path.getAttribute('data-gauge-value') === '');
	assert.equal(progress.getAttribute('stroke'), 'var(--chart-high)');
	assert.equal(progress.getAttribute('d'), paths[3].getAttribute('d'));
	assert.ok(host.find('text').some(text => text.textContent === '28'));
	h.api.render('chart', { type: 'gauge', labels: ['Today'], series: [{ name: 'Rate', values: [90] }] }, true);
	assert.ok(host.find('text').some(text => text.textContent === '90%'));
});

test('heatmap rows fill the available height with the legend anchored near the bottom', () => {
	const h = setup(), host = h.host('chart');
	const spec = { type: 'heatmap', labels: ['A', 'B'], series: [{ name: 'Metric', values: [0, 10] }] };
	host.clientHeight = 340;
	h.api.render('chart', spec, true);
	const findMarks = () => host.find('rect').filter(rect => rect.getAttribute('role') === 'img');
	assert.ok(Number(findMarks()[0].getAttribute('height')) > 230);
	let highLabel = host.find('text').find(text => text.textContent === 'High · 10');
	assert.equal(+highLabel.getAttribute('y'), 333);
	host.clientHeight = 230;
	h.resize(host, 260);
	assert.ok(Number(findMarks()[0].getAttribute('height')) < 180);
	highLabel = host.find('text').find(text => text.textContent === 'High · 10');
	assert.equal(+highLabel.getAttribute('y'), 223);
});
