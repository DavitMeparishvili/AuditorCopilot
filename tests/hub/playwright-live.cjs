/*
 * Live Phase 6 smoke test. Starts the real Electron renderer through Playwright's Electron driver;
 * the backend must already be running and have written its session file.
 */
const { _electron: electron } = require(`${process.cwd()}/node_modules/playwright-core`);
const path = require('path');

async function main() {
  const repoRoot = path.resolve(process.cwd(), '../..');
  const app = await electron.launch({
    args: [
      path.join(repoRoot, 'src/hub'),
      '--disable-gpu',
      '--disable-gpu-compositing',
      '--disable-software-rasterizer',
      '--no-sandbox',
    ],
    cwd: path.join(repoRoot, 'src/hub'),
    env: {
      ...process.env,
      NODE_ENV: 'test',
      AC_USER_DATA_DIR: process.env.AC_USER_DATA_DIR ?? path.join(repoRoot, '.electron-live'),
    },
    timeout: 30_000,
  });

  try {
    const page = await app.firstWindow({ timeout: 30_000 });
    const rendererErrors = [];
    page.on('console', (message) => {
      if (message.type() === 'error') rendererErrors.push(message.text());
      console.log(`[renderer:${message.type()}] ${message.text()}`);
    });
    page.on('pageerror', (error) => {
      rendererErrors.push(error.message);
      console.error(`[renderer:error] ${error.message}`);
    });
    page.on('requestfailed', (request) =>
      console.error(`[renderer:requestfailed] ${request.url()} ${request.failure()?.errorText ?? ''}`));
    await page.waitForLoadState('domcontentloaded');
    await page.waitForSelector('[data-testid="prompt-input"]', { timeout: 20_000 });

    const title = await page.title();
    const panes = await page.locator('[data-testid$="-pane"]').count();
    const inputVisible = await page.locator('[data-testid="prompt-input"]').isVisible();
    await page.waitForSelector('[data-testid="backend-status"][title="Backend: online"]', {
      timeout: 20_000,
    });
    const backendOnline = await page
      .locator('[data-testid="backend-status"]')
      .getAttribute('title') === 'Backend: online';

    if (!inputVisible) throw new Error('Chat input is not visible');
    if (!backendOnline) throw new Error('Hub did not connect to the live backend');

    await page.keyboard.press('Control+K');
    await page.waitForSelector('[data-testid="command-palette"]', { timeout: 5_000 });
    const paletteVisible = await page.locator('[data-testid="command-palette"]').isVisible();
    if (!paletteVisible) throw new Error('Command palette did not open');
    await page.keyboard.press('Escape');
    if (rendererErrors.some((message) => /WebSocket|SignalR|preload|AC_BOOTSTRAP/i.test(message))) {
      throw new Error(`Renderer session errors: ${rendererErrors.join(' | ')}`);
    }

    console.log(JSON.stringify({ title, panes, inputVisible, backendOnline, paletteVisible }));
  } finally {
    await app.close();
  }
}

main().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
