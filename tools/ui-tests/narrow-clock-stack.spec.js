const { test, expect } = require('@playwright/test');

// #2276: in a narrow tile the Clock side by side keeps the date above the time and gives the weather its column, with no
// text cut and the status line's "waiting" readable; a Smart Stack leaves its dots a strip of their own, so they never lie
// over a stacked widget's buttons; and a stacked widget fills the stack at rest, with no second card inside it.

const SIZES = [[780, 360], [915, 412]];

async function open(page, [width, height], widgets, display = {}) {
  await page.setViewportSize({ width, height });
  await page.goto('/panel/style.css');
  await page.evaluate(({ widgets, display }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { idleReturnSec: 0, ...display },
      pages: [{ id: 'test', title: 'Test', enabled: true, widgets }],
    }));
  }, { widgets, display });
  await page.goto('/panel/');
}

/** The text boxes of a widget that leave its tile or are cut on their line, as "class: text". */
const overflowing = (loc) => loc.evaluate((tile) => {
  const room = tile.getBoundingClientRect();
  return [...tile.querySelectorAll('.status > span, .clock, .date, .wx-temp, .wx-meta span')].filter((e) => {
    const r = e.getBoundingClientRect();
    if (!r.width || !r.height) return false;
    const out = r.left < room.left - 1 || r.right > room.right + 1 || r.top < room.top - 1 || r.bottom > room.bottom + 1;
    // cut: a box that clips (an ellipsis, a line clamp) with more text than room; the time's tall digits overflow its
    // line box visibly, which is not a cut
    const cut = getComputedStyle(e).overflow !== 'visible' && (e.scrollWidth > e.clientWidth + 1 || e.scrollHeight > e.clientHeight + 1);
    return out || cut;
  }).map((e) => `${e.className}: ${e.textContent}`);
});

for (const size of SIZES) {
  test(`side by side in a three-column tile at ${size.join('x')}: date above the time, weather alone, nothing cut`, async ({ page }) => {
    await open(page, size, [{ id: 'c', type: 'clock', x: 0, y: 0, w: 3, h: 3, options: { layout: 'side' } }]);
    const tile = page.locator('.w-clock');
    await expect(tile.locator('.wx-desc')).not.toHaveText(/…|\.\.\./);
    await page.waitForTimeout(300); // the fit runs after the weather and the fonts arrive
    const [main, info, date, time] = await Promise.all(['.clock-main', '.clock-info', '.clock-main .date', '.clock-main .clock'].map((s) => tile.locator(s).boundingBox()));
    expect(date.y + date.height).toBeLessThanOrEqual(time.y + 1);    // the date above the time
    expect(main.x + main.width).toBeLessThanOrEqual(info.x + 1);     // the weather in the column beside them
    await expect(tile.locator('.clock-info .date')).toHaveCount(0);
    expect(await overflowing(tile)).toEqual([]);
    // the agent waiting is read whole: the line gives up the battery and the quotas first
    const waiting = tile.locator('.status .smini');
    await expect(waiting).toBeVisible();
    const [line, w] = [await tile.locator('.status').boundingBox(), await waiting.boundingBox()];
    expect(w.x + w.width).toBeLessThanOrEqual(line.x + line.width + 1);
  });

  test(`a Smart Stack's dots stay off a media widget's buttons at ${size.join('x')}`, async ({ page }) => {
    await open(page, size, [{ id: 's', type: 'stack', x: 0, y: 0, w: 4, h: 3, options: { interval: 0, widgets: [{ id: 'm', type: 'media' }, { id: 'k', type: 'clock' }] } }]);
    const stack = page.locator('.w-stack');
    await expect(stack.locator('.stack-dots')).toBeVisible();
    const hits = await stack.evaluate((s) => {
      const d = s.querySelector('.stack-dots').getBoundingClientRect();
      return [...s.querySelectorAll('.stack-item.active button, .stack-item.active [role="button"], .stack-item.active input')].filter((b) => {
        const r = b.getBoundingClientRect();
        return r.width && r.height && r.left < d.right && r.right > d.left && r.top < d.bottom && r.bottom > d.top;
      }).map((b) => b.className || b.tagName);
    });
    expect(hits).toEqual([]);
    await expect(stack).toHaveClass(/has-dots/);
  });
}

for (const [name, options, display, lang] of [['12-hour time', {}, { hour12: true }], ['without the weather', { weather: false }, {}],
  ['without the date', { date: false }, {}], ['right to left', {}, {}, 'ar']]) {
  test(`side by side ${name} in a three-column tile: inside the tile, nothing cut`, async ({ page }) => {
    await open(page, SIZES[0], [{ id: 'c', type: 'clock', x: 0, y: 0, w: 3, h: 3, options: { layout: 'side', ...options } }], { ...display, ...(lang ? { language: lang } : {}) });
    const tile = page.locator('.w-clock');
    await expect(tile).toHaveClass(/clock-side/);
    await page.waitForTimeout(500);
    expect(await overflowing(tile)).toEqual([]);
    if (options.weather === false) await expect(tile.locator('.clock-row > .clock + .clock-info > .date')).toHaveCount(1); // time | date, as before
    if (lang) {
      expect(await page.evaluate(() => document.documentElement.dir)).toBe('rtl');
      const [main, info] = [await tile.locator('.clock-main').boundingBox(), await tile.locator('.clock-info').boundingBox()];
      expect(info.x + info.width).toBeLessThanOrEqual(main.x + 1); // the weather on the left of the time in right to left
    }
  });
}

for (const [name, display] of [['Glass', { appearance: { style: 'glass' } }], ['Terminal', { theme: 'terminal' }], ['the default look', {}]]) {
  test(`a stacked widget fills the stack at rest, with no second card inside it (${name})`, async ({ page }) => {
    await open(page, SIZES[0], [{ id: 's', type: 'stack', x: 0, y: 0, w: 5, h: 4, options: { interval: 0, widgets: [{ id: 'p', type: 'pomodoro' }, { id: 'k', type: 'clock' }] } }], display);
    const stack = page.locator('.w-stack');
    await expect(stack.locator('.stack-item.active .w-pomodoro')).toBeVisible();
    const r = await stack.evaluate((s) => {
      const card = s.querySelector('.stack-item.active > .w');
      const a = s.getBoundingClientRect(), b = card.getBoundingClientRect(), c = getComputedStyle(card);
      const deco = (p) => { const x = getComputedStyle(card, p); return x.display !== 'none' && x.content !== 'none' && x.content !== 'normal'; };
      return { inset: Math.max(Math.abs(a.left - b.left), Math.abs(a.right - b.right), Math.abs(a.top - b.top)), radius: c.borderTopLeftRadius, before: deco('::before'), after: deco('::after') };
    });
    expect(r.inset).toBeLessThanOrEqual(2); // the stack's own 1px border at most
    expect(r.radius).toBe('0px');
    expect(r.before).toBe(false);
    expect(r.after).toBe(false);
  });
}

test('the default stacked clock is as it was: no side-by-side classes and no columns', async ({ page }) => {
  await open(page, SIZES[0], [{ id: 'c', type: 'clock', x: 0, y: 0, w: 3, h: 3 }]);
  const tile = page.locator('.w-clock');
  await expect(tile.locator('.wx-desc')).toBeVisible();
  await expect(tile).not.toHaveClass(/clock-side/);
  await expect(tile.locator('.clock-main, .clock-row')).toHaveCount(0);
});
