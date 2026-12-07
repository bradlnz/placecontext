// Render the existing data-only chart contract as responsive, accessible SVG.
window.pcchart = (() => {
  const NS = 'http://www.w3.org/2000/svg';
  const LIGHT = ['#2a78d6', '#1baf7a', '#eda100', '#008300', '#4a3aa7', '#e34948', '#e87ba4', '#eb6834'];
  const DARK = ['#3987e5', '#199e70', '#c98500', '#008300', '#9085e9', '#e66767', '#d55181', '#d95926'];
  const SQL_LIGHT = ['#176d52', '#1d65ba', '#ae5914', '#a33142'];
  const SQL_DARK = ['#7ee2b8', '#8cc8ff', '#ffd285', '#ff9aae'];
  const PLOT_TYPES = ['line', 'area', 'time-bars', 'bar', 'stacked', 'histogram', 'heatmap',
    'pie', 'donut', 'gauge', 'bar-gauge', 'timeline', 'status', 'trend', 'xy', 'candlestick'];
  const INDICATOR_COLORS = { Normal: 'var(--chart-low)', Warning: 'var(--chart-mid)', Critical: 'var(--chart-high)' };
  const charts = new Map();
  const format = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 4 });
  let queued = false;
  let theme;
  let tooltip, tooltipTarget, tooltipTimer;

  function hideTooltip() {
    clearTimeout(tooltipTimer);
    tooltip?.remove();
    tooltip = tooltipTarget = null;
  }

  function showTooltip(target) {
    clearTimeout(tooltipTimer);
    if (tooltipTarget === target) return;
    hideTooltip();
    tooltipTarget = target;
    tooltip = document.createElement('div');
    tooltip.className = 'pc-chart-tooltip';
    tooltip.setAttribute('role', 'tooltip');
    tooltip.setAttribute('popover', 'manual');
    tooltip.textContent = target.getAttribute('aria-label');
    tooltip.onpointerenter = () => clearTimeout(tooltipTimer);
    tooltip.onpointerleave = hideTooltip;
    (target.closest('#dcshell') || document.body).appendChild(tooltip);
    tooltip.showPopover();
    const bounds = target.getBoundingClientRect();
    const box = tooltip.getBoundingClientRect();
    tooltip.style.left = `${Math.max(8, Math.min(innerWidth - box.width - 8, bounds.left + bounds.width / 2 - box.width / 2))}px`;
    tooltip.style.top = `${Math.max(8, Math.min(innerHeight - box.height - 8,
      bounds.top >= box.height + 8 ? bounds.top - box.height - 4 : bounds.bottom + 4))}px`;
  }

  function enableTooltip(svg) {
    const show = event => {
      const target = event.target.closest('[tabindex="0"][aria-label]');
      if (!target) return;
      if (event.type === 'focusin') requestAnimationFrame(() => {
        if (document.activeElement === target) showTooltip(target);
      });
      else showTooltip(target);
    };
    svg.addEventListener('pointerover', show);
    svg.addEventListener('focusin', show);
    svg.onpointerout = event => {
      if (event.relatedTarget !== tooltip && !tooltip?.contains(event.relatedTarget)
        && tooltipTarget !== document.activeElement) tooltipTimer = setTimeout(hideTooltip, 120);
    };
    svg.addEventListener('focusout', hideTooltip);
  }

  window.addEventListener('keydown', event => { if (event.key === 'Escape') hideTooltip(); });
  window.addEventListener('scroll', hideTooltip, true);
  window.addEventListener('resize', hideTooltip);

  function node(tag, attributes = {}, text) {
    const element = document.createElementNS(NS, tag);
    for (const [name, value] of Object.entries(attributes)) {
      element.setAttribute(name, value);
    }
    if (text !== undefined) {
      element.textContent = text;
    }
    return element;
  }

  function label(svg, x, y, text, attributes = {}) {
    const element = node('text', { x, y, fill: 'var(--chart-axis-label, var(--text-2, #64748b))', ...attributes }, text);
    svg.appendChild(element);
    return element;
  }

  function number(value) {
    if (value !== 0 && (Math.abs(value) < 0.001 || Math.abs(value) >= 1e9)) {
      return value.toExponential(2);
    }
    return format.format(value);
  }

  function shorten(text, length) {
    return text.length > length ? text.slice(0, Math.max(1, length - 1)) + '…' : text;
  }

  function parse(raw) {
    try {
      const spec = typeof raw === 'string' ? JSON.parse(raw) : raw;
      if (!spec || !PLOT_TYPES.includes(spec.type)
        || !Array.isArray(spec.labels) || !Array.isArray(spec.series)) {
        return null;
      }
      if (spec.series.some(series => !series || !Array.isArray(series.values)
        || series.values.length !== spec.labels.length
        || series.values.some(value => typeof value !== 'number' || !Number.isFinite(value)))) {
        return null;
      }
      return {
        type: spec.type, title: String(spec.title || 'Chart'),
        gaugeMax: typeof spec.indicators?.gaugeMax === 'number' && Number.isFinite(spec.indicators.gaugeMax)
          && spec.indicators.gaugeMax > 0 ? spec.indicators.gaugeMax : null,
        warningAt: Number.isFinite(spec.indicators?.warningAt) ? spec.indicators.warningAt : null,
        criticalAt: Number.isFinite(spec.indicators?.criticalAt) ? spec.indicators.criticalAt : null,
        indicatorLevel: Object.hasOwn(INDICATOR_COLORS, spec.indicatorLevel) ? spec.indicatorLevel : null,
        labels: spec.labels.map(value => String(value ?? '')),
        series: spec.series.map(series => ({ name: String(series.name || 'Value'), values: [...series.values] })),
      };
    } catch {
      return null;
    }
  }

  function mark(svg, tag, attributes, description) {
    const element = node(tag, { ...attributes, tabindex: 0, role: 'img', 'aria-label': description });
    svg.appendChild(element);
  }

  function legend(svg, names, palette, width, top) {
    const columns = Math.max(1, Math.floor((width - 24) / 160));
    const cellWidth = (width - 24) / columns;
    names.forEach((name, index) => {
      const x = 12 + (index % columns) * cellWidth;
      const y = top + Math.floor(index / columns) * 20;
      svg.appendChild(node('circle', { cx: x + 4, cy: y - 4, r: 4, fill: palette[index % palette.length] }));
      const text = label(svg, x + 15, y, shorten(name, Math.floor((cellWidth - 20) / 6)));
      text.appendChild(node('title', {}, name));
    });
  }

  function cartesian(svg, spec, palette, width, bottom, dashboard) {
    const left = dashboard ? 44 : 64, right = width - 16, top = 16;
    const values = spec.series.flatMap(series => series.values);
    const magnitude = values.reduce((max, value) => Math.max(max, Math.abs(value)), 0) || 1;
    const low = values.reduce((min, value) => Math.min(min, value / magnitude), 0);
    const topValue = spec.type === 'stacked'
      ? Math.max(...spec.labels.map((_, i) => spec.series.reduce((sum, series) => sum + series.values[i] / magnitude, 0)))
      : values.reduce((max, value) => Math.max(max, value / magnitude), 0);
    const high = topValue || (low === 0 ? 1 : 0);
    const scaledY = value => bottom - ((value - low) / (high - low)) * (bottom - top);
    const y = value => scaledY(value / magnitude);
    const zero = y(0);
    for (let tick = 0; tick <= 4; tick++) {
      const fraction = tick / 4;
      const value = (low * (1 - fraction) + high * fraction) * magnitude;
      const position = bottom - fraction * (bottom - top);
      svg.appendChild(node('line', { x1: left, x2: right, y1: position, y2: position, stroke: dashboard ? 'var(--dashboard-grid)' : 'var(--border, #dbe2ea)' }));
      label(svg, left - 8, position + 4, number(value), { 'text-anchor': 'end' });
    }
    svg.appendChild(node('line', { x1: left, x2: right, y1: zero, y2: zero, stroke: 'var(--text-3, #94a3b8)' }));
    const slot = (right - left) / spec.labels.length;
    const axis = xPositions(spec, left, right, slot);
    const x = index => axis[index];
    const ordered = axis.toSorted((a, b) => a - b);
    const spacing = ordered.reduce((min, value, index) => index && value > ordered[index - 1]
      ? Math.min(min, value - ordered[index - 1]) : min, slot);
    const stride = Math.max(1, Math.ceil(spec.labels.length / Math.max(1, Math.floor((right - left) / 80))));
    spec.labels.forEach((name, index) => {
      if (index % stride !== 0) {
        return;
      }
      if (dashboard) svg.appendChild(node('line', { x1: x(index), x2: x(index), y1: top, y2: bottom, stroke: 'var(--dashboard-grid)' }));
      const text = label(svg, x(index), bottom + 20, shorten(axisLabel(name, spec.labels), 12), { 'text-anchor': 'middle' });
      text.appendChild(node('title', {}, name));
    });
    if (spec.type === 'candlestick') {
      candles(svg, spec, x, y, spacing, palette);
      return;
    }
    const stacks = Array(spec.labels.length).fill(0);
    spec.series.forEach((series, seriesIndex) => {
      const color = palette[seriesIndex % palette.length];
      if (['line', 'area', 'trend', 'xy'].includes(spec.type)) {
        const points = series.values.map((value, index) => `${x(index)},${y(value)}`).join(' ');
        if (spec.type === 'area' && series.values.length > 1) {
          svg.appendChild(node('polygon', {
            points: `${x(0)},${zero} ${points} ${x(series.values.length - 1)},${zero}`, fill: color, 'fill-opacity': 0.12,
          }));
        }
        if (spec.type !== 'xy') svg.appendChild(node('polyline', {
          points,
          fill: 'none', stroke: color, 'stroke-width': dashboard ? 2.25 : 2, 'stroke-linejoin': 'round',
        }));
        series.values.forEach((value, index) => mark(svg, 'circle',
          { cx: x(index), cy: y(value), r: dashboard ? 4.5 : 3, fill: color,
            ...(dashboard ? { stroke: 'var(--dashboard-plot)', 'stroke-width': 1.5 } : {}) }, `${series.name} · ${spec.labels[index]}: ${number(value)}`));
        return;
      }
      const stacked = spec.type === 'stacked';
      const groups = stacked ? 1 : spec.series.length;
      const barWidth = Math.min(36, spacing * 0.75 / groups);
      series.values.forEach((value, index) => {
        const base = stacked ? scaledY(stacks[index]) : zero;
        if (stacked) stacks[index] += value / magnitude;
        const end = stacked ? scaledY(stacks[index]) : y(value);
        mark(svg, 'rect', {
          x: x(index) - barWidth * groups / 2 + (stacked ? 0 : seriesIndex * barWidth),
          y: Math.min(base, end), width: Math.max(0.1, barWidth - Math.min(2, barWidth / 10)),
          height: Math.max(1, Math.abs(base - end)), rx: 2, fill: color,
        }, `${series.name} · ${spec.labels[index]}: ${number(value)}`);
      });
    });
  }

  function pie(svg, spec, palette, width, bottom) {
    const values = spec.series[0].values;
    if (values.some(value => value < 0)) {
      label(svg, width / 2, bottom / 2, 'Pie charts require non-negative values.', { 'text-anchor': 'middle' });
      return;
    }
    const maximum = values.reduce((max, value) => Math.max(max, value), 0);
    const total = values.reduce((sum, value) => sum + (maximum ? value / maximum : 0), 0);
    const donut = spec.type === 'donut';
    const radius = Math.max(20, Math.min(width / 2 - 20, bottom / 2 - (donut ? 27 : 10)));
    const cx = width / 2, cy = bottom / 2;
    const point = angle => [cx + radius * Math.cos(angle), cy + radius * Math.sin(angle)];
    if (total === 0) {
      svg.appendChild(node('circle', { cx, cy, r: radius, fill: 'none', stroke: 'var(--border, #dbe2ea)', 'stroke-width': 12 }));
      label(svg, cx, cy + 4, 'No non-zero values', { 'text-anchor': 'middle' });
      return;
    }
    let start = -Math.PI / 2;
    values.forEach((value, index) => {
      if (value === 0) {
        return;
      }
      const fraction = value / maximum / total;
      const end = start + fraction * Math.PI * 2;
      const description = `${spec.labels[index]}: ${number(value)} (${number(fraction * 100)}%)`;
      const fill = palette[index % palette.length];
      if (fraction >= 1) {
        mark(svg, 'circle', { cx, cy, r: radius, fill: donut ? 'none' : fill,
          ...(donut ? { stroke: fill, 'stroke-width': 22 } : {}) }, description);
        return;
      }
      mark(svg, 'path', {
        d: `M ${donut ? point(start).join(' ') : `${cx} ${cy} L ${point(start).join(' ')}`} A ${radius} ${radius} 0 ${fraction > 0.5 ? 1 : 0} 1 ${point(end).join(' ')}${donut ? '' : ' Z'}`,
        fill: donut ? 'none' : fill, stroke: donut ? fill : 'var(--card, #fff)', 'stroke-width': donut ? 22 : 1,
      }, description);
      start = end;
    });
  }

	function axisLabel(value, labels) {
		if (!/^\d{4}-\d\d-\d\dT\d\d:\d\d/.test(value)) return value;
		return labels.every(label => label.slice(0, 10) === value.slice(0, 10))
			? value.slice(11, 16) : value.slice(5, 16).replace('T', ' ');
	}

	function xPositions(spec, left, right, slot) {
		const numeric = ['xy', 'trend'].includes(spec.type);
		const timed = ['line', 'area', 'time-bars', 'candlestick'].includes(spec.type)
			&& spec.labels.every(label => /^\d{4}-\d\d-\d\dT.*(?:Z|[+-]\d\d:\d\d)$/i.test(label));
		if (!numeric && !timed) return spec.labels.map((_, i) => left + (i + 0.5) * slot);
		const values = spec.labels.map(label => numeric ? Number(label) : Date.parse(label));
		if (values.some(value => !Number.isFinite(value))) return spec.labels.map((_, i) => left + (i + 0.5) * slot);
		const magnitude = Math.max(...values.map(Math.abs)) || 1;
		const scaled = values.map(value => value / magnitude);
		const min = Math.min(...scaled), max = Math.max(...scaled);
		return scaled.map(value => max === min ? (left + right) / 2
			: left + slot / 2 + ((value - min) / (max - min)) * (right - left - slot));
	}

	function candles(svg, spec, x, y, slot, palette) {
		if (spec.series.length !== 4) return;
		const [opens, highs, lows, closes] = spec.series.map(series => series.values);
		const width = Math.min(25, slot * 0.65);
		spec.labels.forEach((name, i) => {
			const cx = x(i), color = closes[i] >= opens[i] ? palette[0] : palette[3];
			svg.appendChild(node('line', { x1: cx, x2: cx, y1: y(highs[i]), y2: y(lows[i]), stroke: color }));
			mark(svg, 'rect', { x: cx - width / 2, y: Math.min(y(opens[i]), y(closes[i])), width,
				height: Math.max(1, Math.abs(y(opens[i]) - y(closes[i]))), fill: color, rx: 1 },
				`${name}: open ${number(opens[i])}, high ${number(highs[i])}, low ${number(lows[i])}, close ${number(closes[i])}`);
		});
	}

	function histogram(spec) {
		const series = spec.series[0], values = series.values;
		const magnitude = Math.max(...values.map(Math.abs)) || 1;
		const scaled = values.map(value => value / magnitude);
		const min = Math.min(...scaled), max = Math.max(...scaled);
		const count = min === max ? 1 : Math.ceil(Math.sqrt(values.length));
		const step = (max - min) / count;
		const labels = Array.from({ length: count }, (_, i) => {
			const lower = number((min + step * i) * magnitude);
			const upper = number((i === count - 1 ? max : min + step * (i + 1)) * magnitude);
			return count === 1 ? lower : `${lower}–${upper}`;
		});
		const bins = Array(count).fill(0);
		scaled.forEach(value => bins[step ? Math.min(count - 1, Math.floor((value - min) / step)) : 0]++);
		return { ...spec, type: 'bar', labels, series: [{ name: 'Samples', values: bins }] };
	}

	function gaugePoint(x, y, radius, fraction) {
		const angle = Math.PI * fraction;
		return [x - radius * Math.cos(angle), y - radius * Math.sin(angle)];
	}

	function gaugeArc(x, y, radius, start, end) {
		return `M ${gaugePoint(x, y, radius, start).join(' ')} A ${radius} ${radius} 0 0 1 ${gaugePoint(x, y, radius, end).join(' ')}`;
	}

	function gauge(svg, spec, palette, width, height) {
		const value = spec.series[0].values[0];
		const max = spec.gaugeMax ?? 100;
		const suffix = spec.gaugeMax === null ? '%' : '';
		const radius = Math.min(78, width * 0.34, Math.max(26, (height - 45) * 0.8));
		const x = width / 2, y = (height - 26 + radius) / 2;
		const tone = INDICATOR_COLORS[spec.indicatorLevel] || palette[0];
		const valueLabel = `${suffix || !Number.isSafeInteger(value) || Math.abs(value) >= 1e9 ? number(value) : value.toLocaleString()}${suffix}`;
		const scaleLabel = `0${suffix}–${number(max)}${suffix}`;
		const hasThresholds = spec.warningAt !== null && spec.criticalAt !== null
			&& spec.warningAt >= 0 && spec.warningAt < spec.criticalAt && spec.criticalAt <= max;
		const cutoffs = hasThresholds ? `, warning at ${number(spec.warningAt)}${suffix}, critical at ${number(spec.criticalAt)}${suffix}` : '';
		svg.setAttribute('aria-label', `${spec.title}: ${valueLabel}, range ${scaleLabel}${spec.indicatorLevel ? ', ' + spec.indicatorLevel : ''}${cutoffs}`);
		svg.setAttribute('tabindex', '0');
		if (hasThresholds) {
			const boundaries = [0, spec.warningAt, spec.criticalAt, max];
			Object.entries(INDICATOR_COLORS).forEach(([level, color], index) => {
				const start = boundaries[index] / max;
				const end = boundaries[index + 1] / max;
				if (end <= start) return;
				const inset = Math.min(0.008, (end - start) / 4);
				svg.appendChild(node('path', {
					d: gaugeArc(x, y, radius + 8, start + inset, end - inset),
					fill: 'none', stroke: color, 'stroke-width': 3, 'data-threshold': level,
				}));
			});
		}
		const track = { fill: 'none', 'stroke-width': 7, 'stroke-linecap': 'round' };
		svg.appendChild(node('path', { ...track, d: gaugeArc(x, y, radius, 0, 1), stroke: 'var(--dashboard-grid)' }));
		if (value > 0) svg.appendChild(node('path', { ...track,
			d: gaugeArc(x, y, radius, 0, Math.min(1, value / max)), stroke: tone, 'data-gauge-value': '',
		}));
		label(svg, x, y - (spec.indicatorLevel ? 13 : 4), valueLabel,
			{ 'text-anchor': 'middle', 'font-size': radius < 50 ? 20 : 26, 'font-weight': 650,
				...(spec.indicatorLevel ? { fill: tone } : {}) });
		if (spec.indicatorLevel) label(svg, x, y + 1, spec.indicatorLevel, { 'text-anchor': 'middle', fill: tone });
		label(svg, x - radius, y + 17, `0${suffix}`, { 'text-anchor': 'middle' });
		label(svg, x + radius, y + 17, `${number(max)}${suffix}`, { 'text-anchor': 'middle' });
	}

	function barGauge(svg, spec, palette, width, bottom) {
		const left = Math.min(110, width * 0.31), barWidth = width - left - 55;
		const slot = Math.min(45, Math.max(5, (bottom - 16) / spec.labels.length));
		spec.series[0].values.forEach((value, i) => {
			const y = 12 + i * slot, h = Math.min(15, slot - 4);
			if (slot >= 12 || i % Math.ceil(12 / slot) === 0) label(svg, left - 8, y + h - 2, shorten(spec.labels[i], 16), { 'text-anchor': 'end' });
			svg.appendChild(node('rect', { x: left, y, rx: 3, width: barWidth, height: h, fill: 'var(--dashboard-grid)' }));
			mark(svg, 'rect', { x: left, y, rx: 3, width: barWidth * value / 100, height: h, fill: palette[i % palette.length] },
				`${spec.labels[i]}: ${number(value)}%`);
			if (slot >= 12 || i % Math.ceil(12 / slot) === 0) label(svg, left + barWidth + 7, y + h - 2, `${number(value)}%`);
		});
	}

	const STATE_NAMES = ['Down', 'Degraded', 'Healthy'];
	const statusPalette = palette => [palette[3], palette[2], palette[0]];

	function heatColor(ratio) {
		if (ratio <= 0) return INDICATOR_COLORS.Normal;
		if (ratio >= 1) return INDICATOR_COLORS.Critical;
		const low = ratio <= 0.5 ? INDICATOR_COLORS.Normal : INDICATOR_COLORS.Warning;
		const high = ratio <= 0.5 ? INDICATOR_COLORS.Warning : INDICATOR_COLORS.Critical;
		const weight = Math.round((ratio <= 0.5 ? ratio : ratio - 0.5) * 200);
		return ratio === 0.5 ? INDICATOR_COLORS.Warning : `color-mix(in srgb, ${low} ${100 - weight}%, ${high})`;
	}

	function heatScale(svg, left, right, y, max) {
		const steps = max > 0 ? 13 : 1;
		const size = (right - left) / steps;
		for (let i = 0; i < steps; i++) {
			svg.appendChild(node('rect', { x: left + i * size, y, width: size, height: 8,
				fill: heatColor(steps === 1 ? 0 : i / (steps - 1)) }));
		}
		label(svg, left, y + 23, 'Low · 0');
		if (max > 0) label(svg, right, y + 23, `High · ${number(max)}`, { 'text-anchor': 'end' });
	}

	function grid(svg, spec, palette, width, bottom) {
		const states = spec.type !== 'heatmap';
		const colors = statusPalette(palette);
		const max = Math.max(0, ...spec.series.flatMap(series => series.values));
		const left = Math.min(105, width * 0.32), slot = (width - left - 16) / spec.labels.length;
		const h = states ? Math.min(40, (bottom - 20) / spec.series.length)
			: (bottom - 46) / spec.series.length;
		const stride = Math.max(1, Math.ceil(65 / slot));
		spec.series.forEach((series, row) => {
			const y = 16 + row * h;
			label(svg, left - 8, y + h / 2 + 3, shorten(series.name, 15), { 'text-anchor': 'end' });
			for (let i = 0; i < series.values.length;) {
				const start = i, value = series.values[i++];
				while (spec.type === 'timeline' && series.values[i] === value) i++;
				const text = states ? STATE_NAMES[value] : number(value);
				const interval = i - start > 1 ? `${spec.labels[start]}–${spec.labels[i - 1]}` : spec.labels[start];
				mark(svg, 'rect', {
					x: left + start * slot, y, width: Math.max(1, slot * (i - start) - 2), height: h - 5, rx: 2,
					fill: states ? colors[value] : heatColor(max > 0 ? Math.max(0, value / max) : 0),
				}, `${series.name} · ${interval}: ${text}`);
			}
		});
		spec.labels.forEach((name, i) => {
			if (i % stride === 0) label(svg, left + (i + 0.5) * slot, 32 + spec.series.length * h,
				shorten(axisLabel(name, spec.labels), 10), { 'text-anchor': 'middle' });
		});
		if (!states) heatScale(svg, left, width - 16, bottom + 2, max);
	}

  function draw(state) {
    const { element, spec } = state;
    if (state.svg?.contains(tooltipTarget)) hideTooltip();
    const width = Math.max(240, element.clientWidth || 640);
    const composition = ['pie', 'donut'].includes(spec?.type);
    const statePlot = ['timeline', 'status'].includes(spec?.type);
    const matrix = statePlot || spec?.type === 'heatmap';
    const names = composition ? spec.labels : statePlot ? STATE_NAMES
      : (!matrix && spec?.type !== 'candlestick' && spec?.series.length > 1 ? spec.series.map(series => series.name) : []);
    const legendHeight = Math.ceil(names.length / Math.max(1, Math.floor((width - 24) / 160))) * 20;
    const height = Math.max(spec?.type === 'gauge' ? 100 : 180 + legendHeight, element.clientHeight || 280);
    const svg = node('svg', { viewBox: `0 0 ${width} ${height}`, width: '100%', height, role: 'img',
      'aria-label': spec?.title || 'Chart unavailable', style: 'display:block;font:11px var(--font-sans, sans-serif)' });
    svg.appendChild(node('title', {}, spec?.title || 'Chart unavailable'));
    if (!spec || !spec.labels.length || !spec.series.length) {
      label(svg, width / 2, height / 2, spec ? 'No chart data' : 'Chart data is invalid or unsupported.', { 'text-anchor': 'middle' });
    }
    if (spec?.labels.length && spec.series.length) {
      svg.appendChild(node('desc', {}, spec.series.map(series => `${series.name}: ${series.values.map((value, index) => `${spec.labels[index]} ${number(value)}`).join('; ')}`).join('. ')));
      const palette = state.dashboard ? (theme === 'dark' ? SQL_DARK : SQL_LIGHT) : (theme === 'dark' ? DARK : LIGHT);
      const bottom = height - legendHeight - 32;
      svg.setAttribute('data-chart-view', spec.type);
      if (composition) pie(svg, spec, palette, width, bottom);
      else if (matrix) grid(svg, spec, palette, width, bottom);
      else if (spec.type === 'gauge') gauge(svg, spec, palette, width, height);
      else if (spec.type === 'bar-gauge') barGauge(svg, spec, palette, width, bottom);
      else cartesian(svg, spec.type === 'histogram' ? histogram(spec) : spec, palette, width, bottom, state.dashboard);
      legend(svg, names, statePlot ? statusPalette(palette) : palette, width, height - legendHeight + 12);
    }
    state.width = element.clientWidth;
    state.height = element.clientHeight;
    state.svg = svg;
    enableTooltip(svg);
    element.replaceChildren(svg);
  }

  const resize = window.ResizeObserver ? new ResizeObserver(entries => {
    for (const entry of entries) {
      const state = charts.get(entry.target.id);
      if (state?.element === entry.target && (state.width !== entry.target.clientWidth || state.height !== entry.target.clientHeight)) {
        draw(state);
      }
    }
  }) : null;

  function detach(state) {
    if (state.element) {
      if (state.svg?.contains(tooltipTarget)) hideTooltip();
      resize?.unobserve(state.element);
      state.svg?.remove();
      state.element = null;
    }
  }

  function reconcileMounts() {
    const currentTheme = document.getElementById('dcshell')?.getAttribute('data-theme')
      || document.documentElement.dataset.pcTheme || 'light';
    const changedTheme = currentTheme !== theme;
    theme = currentTheme;
    for (const [id, state] of charts) {
      if (state.element && state.element !== document.getElementById(id)) {
        detach(state);
      }
    }
    for (const [id, state] of charts) {
      const element = document.getElementById(id);
      if (!element) {
        continue;
      }
      if (state.element !== element) {
        state.element = element;
        resize?.observe(element);
        draw(state);
        continue;
      }
      if (changedTheme || state.dirty || state.svg?.parentElement !== element) {
        state.dirty = false;
        draw(state);
      }
    }
  }

  function schedule() {
    if (queued) {
      return;
    }
    queued = true;
    queueMicrotask(() => {
      queued = false;
      reconcileMounts();
    });
  }

  new MutationObserver(schedule).observe(document.documentElement, {
    childList: true, subtree: true, attributes: true, attributeFilter: ['id', 'data-theme', 'data-pc-theme'],
  });

  function set(id, raw, dashboard = false) {
    const state = charts.get(id) || {};
    state.spec = parse(raw);
    state.dashboard = dashboard;
    state.dirty = true;
    charts.set(id, state);
  }

  return {
    render(id, raw, dashboard) {
      set(id, raw, dashboard);
      reconcileMounts();
    },
    renderAll(entries) {
      for (const entry of entries) {
        if (entry) {
          set(entry.id, entry.spec);
        }
      }
      reconcileMounts();
    },
    destroy(id) {
      const state = charts.get(id);
      if (state) {
        detach(state);
        charts.delete(id);
      }
    },
  };
})();
