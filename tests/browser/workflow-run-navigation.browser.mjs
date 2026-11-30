// Read-only live check: supply PLACECONTEXT_RUN_URL for an existing workflow run.
import assert from 'node:assert/strict';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const runUrl = new URL(process.env.PLACECONTEXT_RUN_URL);
const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || '/usr/bin/chromium', headless: true });
try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${runUrl.origin}/auth/portal?returnUrl=${encodeURIComponent(runUrl.pathname)}`);
    const dialog = page.getByRole('dialog', { name: 'Workflow canvas', exact: true });
    await dialog.getByRole('button', { name: 'All runs', exact: true }).click();
    await page.waitForURL(/\/runs$/);
    const run = dialog.getByRole('button', { name: /^Open .* run from / }).first();
    await run.focus();
    await page.keyboard.press('Enter');
    await dialog.getByRole('button', { name: 'All runs', exact: true }).waitFor();
    await page.waitForURL(/\/runs\/[0-9a-f-]+$/);
    assert.equal(await page.getByText('Current workflow layout · recorded results from this run.', { exact: false }).count(), 0);
    const openedUrl = page.url();
    assert.match(openedUrl, /\/runs\/[0-9a-f-]+$/);

    for (const width of [1440, 600, 390]) {
        await page.setViewportSize({ width, height: 1000 });
        const panes = dialog.locator('.workflow-editor-split > .split-pane');
        const left = await panes.nth(0).boundingBox();
        const right = await panes.nth(1).boundingBox();
        assert.ok(left.height >= 250 && right.height >= 250, 'Both panes have usable height');
        if (width <= 700) {
            assert.ok(left.width >= width - 110, 'The canvas uses the available mobile width');
            assert.ok(right.y >= left.y + left.height, 'Output stacks below the canvas');
            assert.equal(await dialog.getByRole('separator').count(), 0, 'The hidden desktop splitter leaves the keyboard order');
            await panes.nth(1).scrollIntoViewIfNeeded();
            const output = await panes.nth(1).boundingBox();
            assert.ok(output.y >= 0 && output.y + output.height <= 1000, 'Output can be scrolled into view');
        } else {
            assert.ok(right.x >= left.x + left.width, 'Desktop panes remain side by side');
        }
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
        console.log(`${width}px: run details remain readable and reachable`);
    }

    await page.reload();
    await dialog.getByRole('button', { name: 'All runs', exact: true }).waitFor();
    assert.equal(page.url(), openedUrl, 'Reload preserves the selected run');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await dialog.getByRole('button', { name: 'All runs', exact: true }).click();
    await page.waitForURL(/\/runs$/);
    const historyUrl = page.url();
    await dialog.getByRole('button', { name: /^Open .* run from / }).first().focus();
    await page.keyboard.press('Space');
    await dialog.getByRole('button', { name: 'All runs', exact: true }).waitFor();
    await page.goBack();
    await dialog.getByRole('button', { name: /^Open .* run from / }).first().waitFor();
    assert.equal(page.url(), historyUrl, 'Browser Back returns to history');
    assert.deepEqual(errors, []);
    console.log('Passed: Enter, Space, run details, reload, and browser Back');
} finally {
    await browser.close();
}
