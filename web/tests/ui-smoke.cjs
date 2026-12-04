const { chromium } = require('playwright');

const base = process.env.ECONDATA_BASE_URL || 'http://127.0.0.1:5110';
const failures = [];
const check = (condition, message) => { if (!condition) failures.push(message); };

(async () => {
  const browser = await chromium.launch({ headless: true });
  const context = await browser.newContext();
  const page = await context.newPage();
  page.setDefaultTimeout(30000);

  async function goto(path) {
    const response = await page.goto(base + path, { waitUntil: 'domcontentloaded' });
    check(response && response.status() === 200, `${path} returned ${response && response.status()}`);
    await page.waitForLoadState('networkidle').catch(() => {});
  }

  try {
    await goto('/');
    check((await page.evaluate(() => typeof window.Blazor)) === 'undefined', 'window.Blazor must be undefined');
    check((await page.locator('script[src*="htmx"]').count()) > 0, 'HTMX script missing');
    check((await page.getByText('EconData Overview').count()) > 0, 'overview heading missing');

    for (const path of ['/runner', '/data', '/metrics', '/entities', '/chat', '/lake', '/runs', '/builder', '/not-found']) {
      await goto(path);
    }

    await goto('/entities');
    await page.getByLabel('Search entities').waitFor({ state: 'visible' });
    await page.getByLabel('Search entities').fill('USA');
    await page.waitForTimeout(700);
    check((await page.getByText('Showing').count()) > 0, 'entities count line missing');
    check((await page.locator('#entities-results tbody tr').count()) >= 1, 'entity rows missing after search');

    await goto('/chat');
    const chatInput = page.getByLabel('Ask the catalog');
    await chatInput.waitFor({ state: 'visible' });
    await chatInput.fill('What is GDP?');
    await page.getByRole('button', { name: 'Ask' }).click();
    await page.locator('div.bg-primary.text-white.rounded').first().waitFor({ state: 'visible' });

    await goto('/data');
    await page.getByLabel('Entity').selectOption('USA');
    await page.getByLabel('Metric').selectOption('gdp_usd');
    await page.getByRole('button', { name: 'Load' }).click();
    await page.getByText('Time Series: USA / gdp_usd').waitFor({ state: 'visible' });

    await goto('/runner');
    await page.getByRole('button', { name: 'Check DB' }).click();
    const badge = page.locator("div.card-header:has-text('Status') span.badge");
    let terminal = false;
    for (let i = 0; i < 60; i++) {
      const text = (await badge.textContent().catch(() => '')) || '';
      if (/Succeeded|Failed|Cancelled/.test(text)) { terminal = true; break; }
      await page.waitForTimeout(500);
    }
    check(terminal, 'job badge did not reach a terminal state');

    await goto('/builder');
    await page.locator('#dashboard-grid canvas').first().waitFor({ state: 'visible', timeout: 30000 });
    const before = await page.locator('#dashboard-grid canvas').count();
    await page.getByRole('button', { name: 'Refresh data' }).click();
    await page.waitForTimeout(1000);
    const after = await page.locator('#dashboard-grid canvas').count();
    check(before > 0 && before === after, `builder canvas count changed ${before} -> ${after}`);
  } catch (error) {
    failures.push(String(error && error.stack ? error.stack : error));
  } finally {
    await context.close();
    await browser.close();
  }

  if (failures.length > 0) {
    console.error('UI smoke failures:');
    for (const failure of failures) console.error(' - ' + failure);
    process.exit(1);
  }
  console.log('ui smoke: ok');
})();
