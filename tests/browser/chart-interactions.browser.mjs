// PLAYWRIGHT_MODULE can point to an existing Playwright index.mjs.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const root = new URL('../../src/PlaceContext.Host/', import.meta.url);
const [script, dashboardCss, chartCss, appCss] = await Promise.all([
  'wwwroot/pcchart.js', 'Components/Pages/BuildChat.razor.css',
  'Components/Shared/BuildChart.razor.css', 'wwwroot/app.css',
].map(path => readFile(new URL(path, root), 'utf8')));
const browser = await chromium.launch({ headless: true, executablePath: '/usr/bin/chromium' });
try {
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.setContent(`<style>${appCss}\n${dashboardCss.replaceAll('::deep ', '')}\n${chartCss.replaceAll('::deep ', '')}
    * { box-sizing:border-box } body { margin:0 } #dcshell { padding:12px;min-height:180vh }
  </style><div id="dcshell" data-theme="dark"><div class="chat-welcome"><div class="dashboard-actions"></div></div></div>`);
  await page.addScriptTag({ content: script });
  await page.evaluate(() => {
    const grid = document.querySelector('.dashboard-actions');
    for (const [index, type] of ['number', 'gauge'].entries()) {
      const tile = document.createElement('article');
      tile.className = 'dashboard-tile dashboard-chart tile-square';
      tile.dataset.chartSize = 'compact';
      tile.innerHTML = `<div class="dashboard-move"><button class="dashboard-drag-handle">Move</button></div>
        <div class="dashboard-chart-heading"><h2>${type === 'number' ? 'Open critical alerts' : 'Inspection pass rate · %'}</h2><button class="chat-icon-button">↗</button></div>
        <small class="dashboard-chart-date">Updated 2026-12-07 15:00</small>
        <div class="dashboard-chart-content"><figure class="build-chart switchable-chart" data-view="${type}">
        <div class="chart-view-control"><select aria-label="Chart view"><option>${type}</option></select></div>
        ${type === 'number' ? '<div class="chart-stat"><strong>12,345</strong><span class="chart-stat-status">Critical</span></div>' : `<div class="chart-plot"><div class="pc-chart" id="chart-${index}"></div></div>`}
        </figure></div>`;
      grid.appendChild(tile);
    }
    window.pcchart.render('chart-1', { type:'gauge',title:'Inspection pass rate',labels:['Passed'],series:[{name:'Rate',values:[92.6]}] }, true);
  });
  for (const width of [1920, 1100, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await page.waitForTimeout(150);
    assert.equal(await page.locator('.dashboard-chart-content').evaluateAll(nodes => nodes.every(n => n.scrollHeight <= n.clientHeight + 1)), true, `Compact values fit vertically at ${width}px`);
  }
  const svg = page.locator('#chart-1 svg');
  await svg.focus();
  const tooltip = page.getByRole('tooltip');
  await tooltip.waitFor({ state: 'visible' });
  assert.match(await tooltip.textContent(), /Inspection pass rate: 92.6%/);
  await page.keyboard.press('Escape');
  await tooltip.waitFor({ state: 'detached' });
  await page.evaluate(() => window.pcchart.render('chart-1', {
    type:'bar', title:'Counts', labels:['<img src=x onerror=alert(1)>','B'], series:[{name:'Count',values:[3,7]}],
  }, true));
  const mark = page.locator('#chart-1 rect[tabindex]').first();
  await mark.hover();
  await tooltip.waitFor({ state: 'visible' });
  assert.equal(await tooltip.textContent(), 'Count · <img src=x onerror=alert(1)>: 3');
  assert.equal(await tooltip.locator('img').count(), 0);
  const bounds = await tooltip.boundingBox();
  assert.ok(bounds.x >= 0 && bounds.x + bounds.width <= 390 && bounds.y >= 0);
  await tooltip.hover();
  await page.waitForTimeout(200);
  assert.equal(await tooltip.isVisible(), true, 'Overlay remains visible when hovered');
  await page.keyboard.press('Escape');
  await tooltip.waitFor({ state: 'detached' });
  await page.mouse.move(1, 1);
  await mark.hover();
  await tooltip.waitFor({ state: 'visible' });
  await page.mouse.move(1, 1);
  await tooltip.waitFor({ state: 'detached' });
  await mark.focus();
  await tooltip.waitFor({ state: 'visible' });
  await page.evaluate(() => window.pcchart.destroy('chart-1'));
  await tooltip.waitFor({ state: 'detached' });
  assert.deepEqual(errors, []);
  console.log('Compact gauge/count fit, hover, keyboard, Escape, safe text, viewport bounds and cleanup passed.');
} finally {
  await browser.close();
}
