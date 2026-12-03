// Read-only live check: use a project Data URL containing at least one table.
import assert from 'node:assert/strict';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const dataUrl = new URL(process.env.PLACECONTEXT_DATA_URL);
const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || '/usr/bin/chromium', headless: true });
try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    await page.goto(`${dataUrl.origin}/auth/portal?returnUrl=${encodeURIComponent(dataUrl.pathname)}`);
    await page.locator('.resource-item').first().click();
    await page.locator('.studio-tab.active').waitFor();
    const table = await page.locator('.studio-tab.active').getAttribute('title');
    await page.addInitScript(() => {
        window.dataLoading = { emptyShown: false, mainTops: [] };
        const sample = () => {
            const main = document.querySelector('.studio-main');
            if (main) {
                window.dataLoading.emptyShown ||= !!main.querySelector('.studio-empty');
                window.dataLoading.mainTops.push(main.getBoundingClientRect().top);
            }
            requestAnimationFrame(sample);
        };
        requestAnimationFrame(sample);
    });
    for (const width of [1440, 600, 390]) {
        await page.setViewportSize({ width, height: 900 });
        await page.reload();
        await page.locator('.studio-tab.active').waitFor();
        assert.equal(await page.locator('.studio-tab.active').getAttribute('title'), table);
        await page.waitForFunction(() => document.querySelector('#pcdata-sql-editor')?.childElementCount > 0);
        const loading = await page.evaluate(() => window.dataLoading);
        assert.equal(loading.emptyShown, false, 'Saved tables must not flash the empty studio during restoration');
        assert.ok(loading.mainTops.length > 0);
        assert.ok(Math.max(...loading.mainTops) - Math.min(...loading.mainTops) < 1,
            'The studio must stay in place as the table list and saved tabs load');
        if (width > 950) {
            const bounds = await page.locator('.sql-studio-page').boundingBox();
            const container = await page.locator('.sql-studio-page').evaluate(el => el.parentElement.getBoundingClientRect().bottom);
            assert.ok(bounds.y + bounds.height <= container + 1, 'Tables must fit the layout without an outer scrollbar');
        }
        console.log(`${width}px: stable table loading and saved-tab restoration`);
    }
    await page.evaluate(projectId => localStorage.removeItem(`pc-sql-studio-${projectId}`), dataUrl.pathname.split('/')[2]);
    await page.reload();
    await page.locator('.studio-empty').waitFor();
    assert.equal(await page.getByRole('status', { name: 'Loading SQL Studio' }).count(), 0,
        'A first visit must finish loading even without saved tabs');
    await page.goto(`${dataUrl.origin}${dataUrl.pathname}?table=${encodeURIComponent(table)}`);
    await page.locator('.studio-tab.active').waitFor();
    assert.equal(await page.locator('.studio-tab.active').getAttribute('title'), table,
        'Direct table links must still open the requested table');
    assert.equal(await page.evaluate(() => window.dataLoading.emptyShown), false);
    await page.getByRole('link', { name: 'Data map', exact: true }).click();
    await page.locator('.data-map-head').waitFor();
    assert.equal(await page.locator('.data-map-page > .tabs-strip').count(), 1);
} finally { await browser.close(); }
