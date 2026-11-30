import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
const styles = await Promise.all([
  '../../src/PlaceContext.Host/wwwroot/app.css',
  '../../src/PlaceContext.Host/Components/Shared/ChainCanvas.razor.css',
  '../../src/PlaceContext.Host/Components/Pages/BuildChat.razor.css',
].map(path => readFile(new URL(path, import.meta.url), 'utf8')));
const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || '/usr/bin/chromium', headless: true });
try {
  for (const width of [1440, 600]) {
    const page = await browser.newPage({ viewport: { width, height: 900 } });
    await page.setContent(`<style>${styles.join('\n').replaceAll('::deep', '')}
      html,body{margin:0;height:100%;} .chat-header{min-height:64px;}
    </style><div class="build-chat conversation-active workspace-preview-open workflow-run-open">
      <div class="chat-main"><header class="chat-header">Workflow run</header><div class="build-body">
        <div class="chat-content">
          <div class="dctabs run-pane-tabs" role="tablist" aria-label="Workflow activity">
            <button class="dctab active" role="tab" aria-selected="true">Logs</button>
            <button class="dctab" role="tab" aria-selected="false">Chat</button>
          </div>
          <div class="run-pane-content" role="tabpanel"><div class="preview-content run-logs">Live logs</div>
            <div hidden class="chat-messages">Chat history</div><div hidden class="chat-bottom">Draft</div>
          </div>
        </div><div class="build-divider"></div>
        <section class="build-workspace"><header class="preview-heading"><h2>Review</h2></header>
          <div class="preview-content preview-workflow"><div class="preview-run-summary">Running</div>
            <div class="chain-canvas run-canvas"><div class="canvas-toolbar">Workflow run</div>
              <div class="canvas-viewport" tabindex="0"><div class="canvas-pipeline"><div class="start-node">Start</div>
                ${Array.from({ length: 8 }, (_, index) => `<div class="connector"></div><div class="canvas-stage"><div class="stage-head">Step ${index + 1}</div><div class="stage-paths">Output</div></div>`).join('')}
                <div class="finish-connector"></div><div class="finish-node">Finish</div>
              </div></div><div class="canvas-legend">Workflow status</div>
            </div>
          </div>
        </section>
      </div></div>
    </div>`);
    const viewport = page.locator('.canvas-viewport');
    assert.equal(await viewport.evaluate(el => getComputedStyle(el).overflowY), 'auto');
    const bounds = await viewport.boundingBox();
    assert.ok(bounds.height > 150, 'The canvas has usable height');
    assert.ok(bounds.y + bounds.height <= 900, 'The canvas stays inside the visible pane');
    await viewport.hover();
    await page.mouse.wheel(0, 10000);
    await page.waitForFunction(() => {
      const viewport = document.querySelector('.canvas-viewport').getBoundingClientRect();
      const finish = document.querySelector('.finish-node').getBoundingClientRect();
      return finish.top >= viewport.top && finish.bottom <= viewport.bottom;
    });
    const logs = await page.locator('.chat-content').boundingBox();
    const canvas = await page.locator('.build-workspace').boundingBox();
    assert.ok(width > 899 ? logs.x + logs.width <= canvas.x : logs.y + logs.height <= canvas.y);
    assert.equal(await page.locator('.chat-messages').isVisible(), false);
    assert.equal(await page.getByRole('tab', { name: 'Logs' }).evaluate(el => getComputedStyle(el).borderRadius), '0px');
    await page.close();
    console.log(`${width}px: tabs, pane layout, and scrolling to the final workflow step passed`);
  }
} finally { await browser.close(); }
