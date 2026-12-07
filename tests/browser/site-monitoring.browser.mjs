// Seed first: python3 scripts/demo/seed_site_monitoring.py --apply
// PC_PROJECT_ID=<printed project ID> PLAYWRIGHT_MODULE=<optional existing module> node tests/browser/site-monitoring.browser.mjs
import assert from 'node:assert/strict';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const project = process.env.PC_PROJECT_ID;
assert.match(project || '', /^[0-9a-f-]{36}$/i, 'Set PC_PROJECT_ID to the seeded demo project');
const browser = await chromium.launch({ headless: true, executablePath: process.env.CHROMIUM_PATH || '/usr/bin/chromium' });
const page = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
try {
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const target = `${process.env.PC_URL || 'http://localhost:7700'}/project/${project}/dashboard`;
  await page.goto(target);
  await page.locator('.build-chat').first().waitFor({ timeout: 60000 });
  if (new URL(page.url()).pathname !== new URL(target).pathname) await page.goto(target);
  assert.equal(new URL(page.url()).pathname, new URL(target).pathname);
  await page.locator('.dashboard-chart').first().waitFor({ timeout: 60000 });
  const more = page.getByRole('button', { name: 'Load more charts', exact: true });
  if (await more.count()) {
    await more.scrollIntoViewIfNeeded();
  }
  await page.waitForFunction(() => /^(\d+) of \1 charts shown$/.test(document.querySelector('.dashboard-chart-page-status')?.textContent.trim() || ''));
  const count = await page.locator('.dashboard-chart').count();
  assert.ok(count >= 15 && count <= 20, 'The demo shows 15–20 widgets, including any saved layout edits');
  await page.waitForFunction(() => [...document.querySelectorAll('.dashboard-chart')].every(chart => chart.querySelector('.chart-stat, .pc-chart svg')));
  assert.equal(await page.locator('.dashboard-chart-content [role="status"]').count(), 0);
  assert.match(await page.locator('.dashboard-chart').filter({ has: page.getByRole('heading', { name: 'Monitored sites', exact: true }) }).innerText(), /12/);
  for (const width of [1920, 390]) {
    await page.setViewportSize({ width, height: 1080 });
    await page.waitForTimeout(600);
    assert.equal(await page.locator('.dashboard-chart').evaluateAll(charts => charts.every(chart => {
      const bounds = chart.getBoundingClientRect();
      return bounds.left >= -1 && bounds.right <= innerWidth + 1;
    })), true, `Charts fit the ${width}px viewport`);
    assert.equal(await page.locator('.dashboard-chart[data-chart-size="compact"] .dashboard-chart-content').evaluateAll(nodes => nodes.every(n => n.scrollHeight <= n.clientHeight + 1)), true, 'Compact gauges and counts fit vertically');
  }
  await page.setViewportSize({ width: 1920, height: 1080 });
  await page.locator('.dashboard-chart').first().scrollIntoViewIfNeeded();
  await page.screenshot({ path: '/tmp/sitewatch-dashboard.png' });
  await page.locator('.build-chart[data-view="gauge"] svg').first().hover();
  await page.getByRole('tooltip').waitFor({ state: 'visible' });
  assert.match(await page.getByRole('tooltip').textContent(), /Fleet availability/);
  await page.screenshot({ path: '/tmp/sitewatch-tooltip.png' });
  await page.keyboard.press('Escape');
  await page.getByRole('tooltip').waitFor({ state: 'detached' });
  assert.deepEqual(errors, []);
  const agents = page.locator('.nav-list > a').filter({ hasText: 'Agents' });
  assert.equal(await agents.count(), 1, 'Agents is a top-level navigation link');
  await agents.click();
  await page.getByRole('heading', { name: 'Agents', exact: true }).waitFor();
  assert.equal(await page.getByRole('navigation', { name: 'Workflow sections' }).count(), 0);
  console.log(`${count} monitoring widgets rendered; desktop/phone fit and independent Agents navigation passed. Screenshot: /tmp/sitewatch-dashboard.png`);
} catch (error) {
  await page.screenshot({ path: '/tmp/sitewatch-dashboard-failure.png' });
  console.error('URL:', page.url());
  console.error(await page.locator('.dashboard-chart').evaluateAll(charts => charts.map(chart => ({
    title: chart.querySelector('h2')?.textContent,
    status: chart.querySelector('[role="status"]')?.textContent,
    rendered: !!chart.querySelector('.chart-stat, .pc-chart svg'),
  }))));
  throw error;
} finally {
  await browser.close();
}
