const { test, expect } = require('@playwright/test');

async function show(page) {
  const metric = 'pcbattery';
  const widgets = [
    { id: 'tile', type: 'stat', x: 0, y: 0, w: 3, h: 2, options: { metric } },
    { id: 'gauge', type: 'gauge', x: 3, y: 0, w: 3, h: 3, options: { metric } },
    { id: 'chart', type: 'chart', x: 6, y: 0, w: 6, h: 3, options: { metrics: [metric] } },
    { id: 'mixed', type: 'chart', x: 0, y: 3, w: 6, h: 3, options: { metrics: ['cpu', metric] } },
  ];
  await page.goto('/panel/style.css');
  await page.evaluate(widgets => localStorage.setItem('pb-demo-config', JSON.stringify({
    night: { enabled: false }, pages: [
      { id: 'battery', title: 'Battery', widgets },
      { id: 'clock', title: 'Clock', widgets: [{ id: 'clock', type: 'clock', x: 0, y: 0, w: 4, h: 2 }] },
    ],
  })), widgets);
  await page.goto('/panel/');
}

const report = (page, battery) => page.evaluate(async battery => {
  const { D, applyState, hist } = await import('/panel/main.js');
  applyState({ ...D.state, ts: Math.max(Date.now() + 8000, D.state.ts + 1),
    pc: { ...D.state.pc, seq: D.state.pc.seq + 1, battery } });
  return hist.pcbattery;
}, battery);

test('computer battery shows charge, status and reported lifetime on all three widgets', async ({ page }) => {
  await show(page);
  const tile = page.locator('.w-stat'), gauge = page.locator('.w-gauge');
  const charts = page.locator('.w-chart');
  const single = charts.nth(0), mixed = charts.nth(1);
  await expect(tile.locator('.t-val')).toHaveText('72%');
  await expect(gauge.locator('.g-val')).toHaveText('72%');
  await expect(single.locator('.s-main b')).toHaveText('72');
  for (const el of [tile.locator('.t-sub'), gauge.locator('.g-sub'), single.locator('.chip'), mixed.locator('.s-name')]) {
    await expect(el).toHaveText(/^On battery · .*2.*15/);
  }

  expect((await report(page, { percent: 98, status: 'charging' })).at(-1)).toBe(98);
  await expect(gauge.locator('.g-sub')).toHaveText('Charging');
  expect(await gauge.locator('.g-dial').evaluate(el => el.style.getPropertyValue('--qc'))).toBe('var(--q)');
  await report(page, { percent: 100, status: 'plugged' });
  await expect(tile.locator('.t-sub')).toHaveText('Plugged in');

  expect(await report(page, null)).toEqual([]);
  await expect(tile.locator('.t-val')).toHaveText('—');
  await expect(gauge.locator('.g-val')).toHaveText('—');
  await expect(single.locator('.s-main b')).toHaveText('—');
  await expect(tile.locator('.t-sub')).toHaveText('No computer battery data');
});

test('only requests battery samples while the battery page is showing', async ({ page }) => {
  await show(page);
  const requests = await page.evaluate(() => {
    window.batteryPolls = { sample: 0, state: 0 };
    const fetch = window.fetch;
    window.fetch = (url, opts) => {
      if (String(url).includes('/state?pcBattery=true')) window.batteryPolls.sample++;
      else if (/\/state(?:\?|$)/.test(url)) window.batteryPolls.state++;
      return fetch(url, opts);
    };
    return window.batteryPolls;
  });
  const counts = () => page.evaluate(() => window.batteryPolls);
  await expect.poll(async () => (await counts()).sample).toBeGreaterThan(requests.sample);
  await page.evaluate(async () => (await import('/panel/main.js')).goPage(1, true));
  const away = await counts();
  await expect.poll(async () => (await counts()).state).toBeGreaterThanOrEqual(away.state + 2);
  expect((await counts()).sample).toBe(away.sample);
});

test('a battery widget on a closed sub page requests no samples until the sub page opens', async ({ page }) => {
  await page.goto('/panel/style.css');
  await page.evaluate(() => localStorage.setItem('pb-demo-config', JSON.stringify({
    night: { enabled: false }, pages: [
      { id: 'home', title: 'Home', widgets: [{ id: 'clock', type: 'clock', x: 0, y: 0, w: 4, h: 2 }] },
      { id: 'battery', title: 'Battery', subPage: true,
        widgets: [{ id: 'tile', type: 'stat', x: 0, y: 0, w: 3, h: 2, options: { metric: 'pcbattery' } }] },
    ],
  })));
  await page.goto('/panel/');
  await expect(page.locator('.page.sub-page .pc-battery-metric')).toHaveCount(1);
  await page.evaluate(() => {
    window.batteryPolls = { sample: 0, state: 0 };
    const fetch = window.fetch;
    window.fetch = (url, opts) => {
      if (String(url).includes('/state?pcBattery=true')) window.batteryPolls.sample++;
      else if (/\/state(?:\?|$)/.test(url)) window.batteryPolls.state++;
      return fetch(url, opts);
    };
  });
  const counts = () => page.evaluate(() => window.batteryPolls);
  await expect.poll(async () => (await counts()).state).toBeGreaterThanOrEqual(2);
  expect((await counts()).sample).toBe(0);
  await page.evaluate(async () => (await import('/panel/main.js')).openSubPage('battery'));
  await expect.poll(async () => (await counts()).sample).toBeGreaterThan(0);
});

test('every language has the battery catalog, panel and status strings', async ({ page }) => {
  await page.goto('/panel/');
  expect(await page.evaluate(() => {
    const { LANGUAGES, CATALOG, PANEL, STRINGS } = window.PhoneBoxI18n;
    // English reads the literal, as tp() returns it when PANEL has no English table.
    return LANGUAGES.filter(({ code }) => !CATALOG[code]?.['Computer battery (Windows)'] ||
      (code !== 'en' && !PANEL[code]?.['Computer battery']) ||
      ['charging', 'plugged', 'onBattery', 'empty'].some(key =>
        !STRINGS[code]?.[`w.pcBattery.${key}`]));
  })).toEqual([]);
});
