// Settings › AI quotas & CodexBar: one CLI poll interval, and a 2×2 AI quotas tile.
const { test, expect } = require('@playwright/test');

test('the CLI interval field is shown and saved', async ({ page }) => {
  await page.goto('/settings/#general');
  const interval = page.locator('[data-bind="codexBar.cliIntervalMinutes"]');
  await expect(interval).toBeVisible();
  await expect(interval).toHaveValue('3');
  await expect(interval).toHaveAttribute('min', '3');
  await expect(interval).toHaveAttribute('max', '60');
  await expect(page.locator('label[for="cliIntervalMinutes"]')).toHaveText('Run these command-line tools every (minutes)');

  await page.evaluate(() => {
    const original = window.fetch;
    window.__savedBodies = [];
    window.fetch = (url, options) => {
      if (String(url).includes('/api/settings') && options?.method === 'PUT') window.__savedBodies.push(options.body);
      return original(url, options);
    };
  });
  await interval.fill('7');
  await page.locator('#save').click();
  await expect(page.locator('#toast')).toHaveText(/^Saved/);
  const saved = JSON.parse((await page.evaluate(() => window.__savedBodies))[0]);
  expect(saved.codexBar.cliIntervalMinutes).toBe(7);
});

async function showQuotas(page, { rotate, providers }) {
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
  await page.evaluate(({ rotate, providers }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { idleReturnSec: 0 },
      pages: [{ id: 'p', title: 'P', widgets: [{ id: 'w', x: 0, y: 0, w: 2, h: 2, type: 'quotas', options: { providers, rotate, pageSize: 2 } }] }],
    }));
  }, { rotate, providers: providers.map((p) => p.id) });
  await page.goto('/panel/');
  await expect(page.locator('.w-quotas')).toHaveCount(1);
  await page.evaluate(async (quotas) => {
    const { D, emit } = await import('/panel/main.js');
    D.quotas = quotas;
    emit('quotas');
  }, { providers });
  return now;
}

async function expectTileFits(page) {
  const tile = page.locator('.w-quotas');
  const card = page.locator('.w-quotas .q-card');
  await expect(card).toHaveCount(1);
  const overflow = await tile.evaluate((el) => {
    const box = el.getBoundingClientRect();
    const cards = [...el.querySelectorAll('.q-card, .q-label, .q-name, .q-pct, .q-err')];
    return {
      scroll: el.scrollHeight > el.clientHeight + 1 || el.scrollWidth > el.clientWidth + 1,
      outside: cards.some((node) => {
        const r = node.getBoundingClientRect();
        return r.width > 0 && (r.left < box.left - 1 || r.right > box.right + 1 || r.top < box.top - 1 || r.bottom > box.bottom + 1);
      }),
    };
  });
  expect(overflow.scroll).toBe(false);
  expect(overflow.outside).toBe(false);
}

const several = (now) => [
  { id: 'claude', name: 'Claude', plan: 'Max', updatedAt: now, limits: [{ label: '5-hour', percent: 40, resetsAt: now + 3600_000, windowSec: 18000 }, { label: 'Weekly', percent: 22, resetsAt: now + 86400_000, windowSec: 604800 }] },
  { id: 'codex', name: 'Codex', plan: 'Pro', updatedAt: now, limits: [{ label: '5-hour', percent: 55, resetsAt: now + 3600_000, windowSec: 18000 }] },
  { id: 'grok', name: 'Grok', plan: 'Premium', updatedAt: now, limits: [{ label: 'Weekly', percent: 69, resetsAt: now + 3600_000, windowSec: 604800 }] },
];

test('a 2 by 2 tile with several providers shows one card and keeps the window labels', async ({ page }) => {
  const now = Date.now();
  await showQuotas(page, { rotate: true, providers: several(now) });
  await expect(page.locator('.w-quotas .q-name')).toHaveText('Claude');
  await expect(page.locator('.w-quotas .q-label')).toHaveText(['5-hour', 'Weekly']);
  await expect(page.locator('.w-quotas .q-label').first()).toBeVisible();
  await expect(page.locator('.w-quotas .q-label').nth(1)).toBeVisible();
  await expectTileFits(page);
});

test('a 2 by 2 tile with rotate off still shows one card', async ({ page }) => {
  const now = Date.now();
  await showQuotas(page, { rotate: false, providers: several(now) });
  await expect(page.locator('.w-quotas .q-card')).toHaveCount(1);
  await expectTileFits(page);
});

test('a 2 by 2 tile keeps a provider error inside the card', async ({ page }) => {
  const now = Date.now();
  await showQuotas(page, { rotate: true, providers: [
    { id: 'grok', name: 'Grok', plan: 'Premium', updatedAt: now, limits: [], error: 'Could not read Grok usage from the Grok CLI' },
    { id: 'claude', name: 'Claude', plan: 'Max', updatedAt: now, limits: [{ label: 'Weekly', percent: 10, resetsAt: now + 3600_000, windowSec: 604800 }] },
  ] });
  await expect(page.locator('.w-quotas .q-err')).toHaveText('Could not read Grok usage from the Grok CLI');
  await expectTileFits(page);
});
