// Settings › AI quotas & CodexBar: the Codex CLI and Grok CLI poll intervals, and a 2×2 AI quotas tile.
const { test, expect } = require('@playwright/test');

test('the CLI interval fields are shown and saved', async ({ page }) => {
  await page.goto('/settings/#general');
  const codex = page.locator('[data-bind="codexBar.codexLiveIntervalMinutes"]');
  const grok = page.locator('[data-bind="codexBar.grokCliIntervalMinutes"]');
  await expect(codex).toBeVisible();
  await expect(grok).toBeVisible();
  await expect(codex).toHaveValue('3');
  await expect(grok).toHaveValue('3');

  await page.evaluate(() => {
    const original = window.fetch;
    window.__savedBodies = [];
    window.fetch = (url, options) => {
      if (String(url).includes('/api/settings') && options?.method === 'PUT') window.__savedBodies.push(options.body);
      return original(url, options);
    };
  });
  await codex.fill('7');
  await grok.fill('12');
  await page.locator('#save').click();
  await expect(page.locator('#toast')).toHaveText(/^Saved/);
  const saved = JSON.parse((await page.evaluate(() => window.__savedBodies))[0]);
  expect(saved.codexBar.codexLiveIntervalMinutes).toBe(7);
  expect(saved.codexBar.grokCliIntervalMinutes).toBe(12);
});

test('an AI quotas tile at 2 by 2 still shows a readable card', async ({ page }) => {
  const now = Date.now();
  await page.addInitScript(() => {
    const orig = window.fetch.bind(window);
    const isQuotas = (u) => String(u && u.url ? u.url : u).includes('/quotas');
    let wrapped = (u, o) => (isQuotas(u) ? Promise.reject(new Error('offline')) : orig(u, o));
    Object.defineProperty(window, 'fetch', {
      configurable: true,
      get: () => wrapped,
      set: (fn) => { wrapped = (u, o) => (isQuotas(u) ? Promise.reject(new Error('offline')) : fn(u, o)); },
    });
  });
  await page.setViewportSize({ width: 780, height: 360 });
  await page.goto('/panel/style.css');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { idleReturnSec: 0 },
      pages: [{ id: 'p', title: 'P', widgets: [{ id: 'w', x: 0, y: 0, w: 2, h: 2, type: 'quotas', options: { providers: ['grok'], rotate: false, pageSize: 1 } }] }],
    }));
  });
  await page.goto('/panel/');
  await expect(page.locator('.w-quotas')).toHaveCount(1);
  await page.evaluate(async (quotas) => {
    const { D, emit } = await import('/panel/main.js');
    D.quotas = quotas;
    emit('quotas');
  }, { providers: [{ id: 'grok', name: 'Grok', plan: 'Premium', updatedAt: now, limits: [{ label: 'Weekly', percent: 69, resetsAt: now + 3600_000, windowSec: 604800 }] }] });

  const card = page.locator('.w-quotas .q-card');
  await expect(card).toHaveCount(1);
  await expect(card.locator('.q-name')).toHaveText('Grok');
  await expect(card.locator('.q-pct')).toContainText('69');
  const box = await card.boundingBox();
  expect(box.width).toBeGreaterThan(40);
  expect(box.height).toBeGreaterThan(40);
});
