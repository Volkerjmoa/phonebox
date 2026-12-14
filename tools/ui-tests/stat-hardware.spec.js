const { test, expect } = require('@playwright/test');

// The CPU and GPU metric tiles name the model in their label, so the line below holds the sensors; the GPU tile adds a
// line for memory and clock, and the GPU chart shows them as chips. The demo reports a Ryzen 9 7950X and an RTX 4080.
async function show(page, widgets) {
  await page.goto('/panel/style.css');
  await page.evaluate((widgets) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      pages: [{ id: 'metrics', title: 'Metrics', widgets }] }));
  }, widgets);
  await page.goto('/panel/');
}

const fits = (locator) => locator.evaluate((e) => getComputedStyle(e).display !== 'none' && e.scrollWidth <= e.clientWidth + 1);

test('home-size CPU and GPU tiles carry the model, the sensors and the GPU memory without cutting text', async ({ page }) => {
  await show(page, [
    { id: 'cpu', type: 'stat', x: 0, y: 4, w: 3, h: 2, options: { metric: 'cpu' } },
    { id: 'gpu', type: 'stat', x: 3, y: 4, w: 3, h: 2, options: { metric: 'gpu' } },
  ]);
  const cpu = page.locator('.w-stat').nth(0), gpu = page.locator('.w-stat').nth(1);
  await expect(cpu.locator('.t-label')).toHaveText('CPU · Ryzen 9 7950X');
  await expect(cpu.locator('.t-sub')).toHaveText(/^\d+°C · \d+ W$/);
  await expect(gpu.locator('.t-label')).toHaveText('GPU · RTX 4080');
  await expect(gpu.locator('.t-sub').first()).toHaveText(/^\d+°C · \d+ W · Fan 34%$/);
  await expect(gpu.locator('.t-sub2')).toHaveText(/^\d+(\.\d)?\/16 GB · 2520 MHz$/);
  for (const line of [cpu.locator('.t-label'), cpu.locator('.t-sub'), gpu.locator('.t-label'), gpu.locator('.t-sub').first(), gpu.locator('.t-sub2')])
    expect(await fits(line)).toBe(true);
});

test('a one-row GPU tile drops the memory line', async ({ page }) => {
  await show(page, [{ id: 'gpu', type: 'stat', x: 0, y: 0, w: 3, h: 1, options: { metric: 'gpu' } }]);
  await expect(page.locator('.w-stat .t-label')).toHaveText('GPU · RTX 4080');
  await expect(page.locator('.w-stat .t-sub2')).toBeHidden();
});

test('a GPU that reports only memory shows it once, on the tile and on the chart', async ({ page }) => {
  await show(page, [
    { id: 'gpu', type: 'stat', x: 0, y: 4, w: 3, h: 2, options: { metric: 'gpu' } },
    { id: 'g', type: 'chart', x: 0, y: 0, w: 6, h: 3, options: { metrics: ['gpu'] } },
  ]);
  await expect(page.locator('.w-chart .chip')).toHaveCount(3);
  // an Apple GPU: load and memory, no temperature, power, fan or clock; the ts stays ahead of the demo's states
  await page.evaluate(async () => {
    const m = await import('/panel/main.js');
    const gpu = { name: 'Apple M2', util: 20, vramUsed: 3, vramTotal: 16, temp: null, power: null, powerPct: null, fan: null, fanRpm: null, clock: null };
    m.applyState({ ...m.D.state, ts: Date.now() + 8000, pc: { ...m.D.state.pc, gpu, gpus: [gpu] } });
  });
  const tile = page.locator('.w-stat');
  await expect(tile.locator('.t-label')).toHaveText('GPU · Apple M2');
  await expect(tile.locator('.t-sub').first()).toHaveText(/GB/);
  await expect(tile.locator('.t-sub2')).not.toHaveText(/GB/);
  await expect(page.locator('.w-chart .chip')).toHaveCount(1);
  await expect(page.locator('.w-chart .chip')).toHaveText(/GB/);
});

test('the GPU chart shows clock, fan and memory as chips next to temperature and power', async ({ page }) => {
  await show(page, [{ id: 'g', type: 'chart', x: 0, y: 0, w: 6, h: 3, options: { metrics: ['gpu'] } }]);
  const chips = page.locator('.w-chart .chip');
  await expect(chips).toHaveCount(3);
  await expect(chips.nth(0)).toHaveText(/^\d+°C · \d+ W$/);
  await expect(chips.nth(1)).toHaveText('2520 MHz · Fan 34%');
  await expect(chips.nth(2)).toHaveText(/^VRAM \d+(\.\d)?\/16 GB$/);
});
