// Use a disposable project containing two synthetic tables. Set PLACECONTEXT_DATA_URL,
// PLACECONTEXT_FIRST_TABLE, and PLACECONTEXT_SECOND_TABLE. Optional: MONACO_ASSET_DIR
// points to a local copy of Monaco's min/vs, so the check can run without internet access.
import assert from 'node:assert/strict';
import { join } from 'node:path';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const data = new URL(process.env.PLACECONTEXT_DATA_URL);
const [first, second] = [process.env.PLACECONTEXT_FIRST_TABLE, process.env.PLACECONTEXT_SECOND_TABLE];
assert.ok(first && second && first !== second, 'Provide two distinct synthetic tables');
const dashboard = data.pathname.replace(/\/data$/, '/dashboard');
const monacoAssets = process.env.MONACO_ASSET_DIR;
const monacoUrl = 'https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min/vs/';
const browser = await chromium.launch({
	executablePath: process.env.CHROMIUM_PATH || '/usr/bin/chromium',
	headless: true,
});
try {
	for (const scriptUnavailable of [false, true]) {
		const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
		if (monacoAssets) {
			await page.route(monacoUrl + '**', route => route.fulfill({
				path: join(monacoAssets, new URL(route.request().url()).pathname.split('/min/vs/')[1]),
			}));
		}
		if (scriptUnavailable) {
			await page.route(/\/pcmonaco[^/]*\.js$/, route => route.abort());
			await page.route(/\/pcstudio[^/]*\.js$/, route => route.abort());
		}
		const errors = [];
		page.on('pageerror', error => errors.push(error.message));
		await page.goto(new URL('/auth/portal?returnUrl=' + encodeURIComponent(dashboard), data).href);
		await page.locator('.build-body[aria-busy="false"]').waitFor();
		await page.locator(`a[href="${data.pathname}"]`).first().click();
		await page.waitForURL(data.href);
		const openTable = async name => {
			await page.locator('.studio-resource-list .resource-item')
				.filter({ has: page.getByText(name, { exact: true }) }).click();
			await page.locator('.studio-tab.active').getByText(name, { exact: true }).waitFor();
		};
		await openTable(first);

		const draft = 'SELECT 42 AS draft;';
		if (scriptUnavailable) {
			const editor = page.getByRole('textbox', { name: 'SQL query', exact: true });
			await editor.waitFor();
			assert.ok((await editor.inputValue()).includes(first));
			await editor.fill(draft);
			await openTable(second);
			assert.ok((await editor.inputValue()).includes(second));
			await openTable(first);
			assert.equal(await editor.inputValue(), draft);
		} else {
			const editor = page.locator('#pcdata-sql-editor .monaco-editor');
			await editor.waitFor();
			const readEditorIds = () => page.evaluate(() => window.monaco.editor.getEditors().map(editor => editor.getId()));
			const mountedEditors = await readEditorIds();
			assert.equal(mountedEditors.length, 1);
			await page.waitForFunction(name => window.pcmonaco.getValue('pcdata-sql-editor')?.includes(name), first);
			await page.evaluate(sql => window.pcmonaco.setValue('pcdata-sql-editor', sql, 'sql'), draft);
			await openTable(second);
			await page.waitForFunction(name => window.pcmonaco.getValue('pcdata-sql-editor')?.includes(name), second);
			await openTable(first);
			await page.waitForFunction(sql => window.pcmonaco.getValue('pcdata-sql-editor') === sql, draft);
			assert.deepEqual(await readEditorIds(), mountedEditors);
		}
		assert.deepEqual(errors, []);
		assert.equal(await page.evaluate(() => performance.getEntriesByType('navigation').length), 1);
		console.log(scriptUnavailable ? 'First click: editable fallback and drafts preserved' : 'First click: Monaco mounted once and drafts preserved');
		await page.close();
	}
} finally {
	await browser.close();
}
