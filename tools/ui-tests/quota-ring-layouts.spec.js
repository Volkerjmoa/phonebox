const { test, expect } = require('@playwright/test');

async function openRing(page, widgets, size = { width: 780, height: 360 }) {
  await page.setViewportSize(size);
  await page.goto('/panel/style.css');
  await page.evaluate((widgets) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      shortcuts: [],
      display: { language: 'en', idleReturnSec: 0 },
      pages: [{ id: 'q', title: 'Quotas', widgets }],
    }));
  }, widgets);
  await page.goto('/panel/');
  await expect(page.locator('.w-quotaring')).toHaveCount(widgets.length);
  await expect(page.locator('.w-quotaring').first()).toHaveAttribute('data-layout', /.+/);
}

async function checkNoClipping(ring) {
  const issues = await ring.evaluate((box) => {
    const out = [];
    const b = box.getBoundingClientRect();
    if (box.scrollWidth > box.clientWidth + 1) out.push(`box scrollWidth ${box.scrollWidth} > ${box.clientWidth}`);
    if (box.scrollHeight > box.clientHeight + 1) out.push(`box scrollHeight ${box.scrollHeight} > ${box.clientHeight}`);
    const dial = box.querySelector('.g-dial');
    const d = dial ? dial.getBoundingClientRect() : null;
    const hit = (a, c) => a.left < c.right - 1 && c.left < a.right - 1 && a.top < c.bottom - 1 && c.top < a.bottom - 1;
    const els = box.querySelectorAll('.g-label, .g-sub, .g-val, .qr-name, .qr-bar-lbl, .qr-bar-pct, .qr-bar-reset, .qr-empty');
    for (const el of els) {
      if (!el.getClientRects().length) continue;
      const r = el.getBoundingClientRect();
      if (r.height === 0 && r.width === 0) continue;
      if (el.scrollWidth > el.clientWidth + 1) out.push(`${el.className} clipped horizontally (${el.scrollWidth} > ${el.clientWidth})`);
      if (r.left < b.left - 1 || r.right > b.right + 1 || r.top < b.top - 1 || r.bottom > b.bottom + 1) {
        out.push(`${el.className} outside box`);
      }
      if (d && !dial.contains(el) && hit(d, r)) out.push(`${el.className} overlaps dial`);
    }
    return out;
  });
  expect(issues).toEqual([]);
}

test('single layout keeps the existing ring behaviour and fits at 2x2', async ({ page }) => {
  await openRing(page, [
    { id: 'r1', type: 'quotaring', x: 0, y: 0, w: 3, h: 3, options: { provider: 'claude', limit: '0' } },
    { id: 'r2', type: 'quotaring', x: 3, y: 0, w: 2, h: 2, options: { provider: 'claude', layout: 'single', limit: '0' } },
  ]);
  for (const ring of [page.locator('.w-quotaring').nth(0), page.locator('.w-quotaring').nth(1)]) {
    await expect(ring).toHaveAttribute('data-layout', 'single');
    await expect(ring.locator('.g-dial svg circle.fg')).toHaveCount(1);
    await expect(ring.locator('.g-dial svg line.pace')).toHaveCount(1);
    await expect(ring.locator('.g-val')).toHaveText('34%');
    await expect(ring.locator('.g-label')).toContainText('5-hour session');
    await expect(ring.locator('.g-sub')).not.toBeEmpty();
    await checkNoClipping(ring);
  }
});

test('dual layout renders two concentric rings with pace markers and fits at 2x2', async ({ page }) => {
  await openRing(page, [
    { id: 'd1', type: 'quotaring', x: 0, y: 0, w: 3, h: 3, options: { provider: 'claude', layout: 'dual', limit: '0', limit2: '1' } },
    { id: 'd2', type: 'quotaring', x: 3, y: 0, w: 2, h: 2, options: { provider: 'claude', layout: 'dual', limit: '0', limit2: '1' } },
    { id: 'd3', type: 'quotaring', x: 5, y: 0, w: 2, h: 2, options: { provider: 'grok', layout: 'dual', limit: '0' } },
  ]);
  for (const ring of [page.locator('.w-quotaring').nth(0), page.locator('.w-quotaring').nth(1)]) {
    await expect(ring).toHaveAttribute('data-layout', 'dual');
    await expect(ring.locator('.qr-dual-dial svg circle.fg')).toHaveCount(2);
    await expect(ring.locator('.qr-dual-dial svg line.pace')).toHaveCount(2);
    await expect(ring.locator('.qr-v1')).toHaveText('34%');
    await expect(ring.locator('.qr-v2')).toHaveText('52%');
    await expect(ring.locator('.qr-dual-sub')).toHaveCount(2);
    await expect(ring.locator('.qr-dot')).toHaveCount(2);
    await checkNoClipping(ring);

    // Each ring has its own tone; its number and reset dot repeat that tone; markers stay on their own track.
    const info = await ring.evaluate((box) => {
      const cs = (el, p) => getComputedStyle(el)[p];
      const out = box.querySelector('circle.fg.qr-out'), inn = box.querySelector('circle.fg.qr-in');
      const lines = [...box.querySelectorAll('.qr-dual-dial svg line.pace')];
      const radii = (l) => ['1', '2'].map((n) => Math.hypot(+l.getAttribute('x' + n) - 50, +l.getAttribute('y' + n) - 50));
      const dots = [...box.querySelectorAll('.qr-dot')].map((d) => cs(d, 'backgroundColor'));
      return {
        outer: cs(out, 'stroke'), inner: cs(inn, 'stroke'),
        v1: cs(box.querySelector('.qr-v1'), 'color'), v2: cs(box.querySelector('.qr-v2'), 'color'),
        dots, outR: radii(lines[0]), inR: radii(lines[1]),
      };
    });
    expect(info.outer).not.toBe(info.inner);
    expect(info.v1).toBe(info.outer);
    expect(info.v2).toBe(info.inner);
    expect(info.dots).toEqual([info.outer, info.inner]);
    for (const r of info.outR) { expect(r).toBeGreaterThan(38.5); expect(r).toBeLessThan(47.5); }
    for (const r of info.inR) { expect(r).toBeGreaterThan(26.5); expect(r).toBeLessThan(35.5); }
  }
  const oneLimit = page.locator('.w-quotaring').nth(2);
  await expect(oneLimit.locator('.g-dial svg circle.fg')).toHaveCount(1);
  await expect(oneLimit.locator('.g-val')).toHaveText('41%');
  await checkNoClipping(oneLimit);
});

test('dual layout ignores a third limit kept from Bars and falls back to one ring', async ({ page }) => {
  await openRing(page, [
    { id: 'd3', type: 'quotaring', x: 0, y: 0, w: 3, h: 3, options: { provider: 'claude', layout: 'dual', limit: '0', limit2: '', limit3: '2' } },
  ]);
  const ring = page.locator('.w-quotaring').first();
  await expect(ring).toHaveAttribute('data-layout', 'dual');
  await expect(ring.locator('.qr-dual-dial')).toHaveCount(0);
  await expect(ring.locator('.g-dial svg circle.fg')).toHaveCount(1);
  await expect(ring.locator('.g-val')).toHaveText('34%');
});

test('bars layout renders up to three horizontal bars with reset times and pace markers and fits at 2x2', async ({ page }) => {
  await openRing(page, [
    { id: 'b1', type: 'quotaring', x: 0, y: 0, w: 6, h: 3, options: { provider: 'claude', layout: 'bars', limit: '0', limit2: '1', limit3: '2' } },
    { id: 'b2', type: 'quotaring', x: 6, y: 0, w: 2, h: 2, options: { provider: 'claude', layout: 'bars', limit: '0', limit2: '1', limit3: '2' } },
    { id: 'b3', type: 'quotaring', x: 8, y: 0, w: 2, h: 2, options: { provider: 'claude', layout: 'bars', limit: '0' } },
  ]);
  const wide = page.locator('.w-quotaring').nth(0);
  await expect(wide).toHaveAttribute('data-layout', 'bars');
  await expect(wide.locator('.qr-bar-row')).toHaveCount(3);
  await expect(wide.locator('.qr-bar-lbl')).toHaveText(['5-hour session', 'Weekly', 'Weekly · Fable']);
  await expect(wide.locator('.qr-bar-pct')).toHaveText(['34%', '52%', '9%']);
  await expect(wide.locator('.qr-bar-reset')).toHaveCount(3);
  await expect(wide.locator('.qr-bar-pace')).toHaveCount(3);
  await checkNoClipping(wide);

  // With room the bars grow (up to 10 px) and the rows stay together instead of spreading to the edges.
  const geo = (box) => box.evaluate((el) => {
    const rows = [...el.querySelectorAll('.qr-bar-row')].map((r) => r.getBoundingClientRect());
    return {
      track: el.querySelector('.qr-bar-track').getBoundingClientRect().height,
      span: rows[rows.length - 1].top - rows[0].top,
      box: el.getBoundingClientRect().height,
    };
  });
  const gw = await geo(wide), gs = await geo(page.locator('.w-quotaring').nth(1));
  expect(gw.track).toBeGreaterThan(gs.track);
  expect(gw.track).toBeLessThanOrEqual(10.5);
  expect(gw.span).toBeLessThan(gw.box * 0.7);

  const smallThree = page.locator('.w-quotaring').nth(1);
  await expect(smallThree.locator('.qr-bar-row')).toHaveCount(3);
  await expect(smallThree.locator('.qr-bar-pace')).toHaveCount(3);
  await checkNoClipping(smallThree);

  const smallOne = page.locator('.w-quotaring').nth(2);
  await expect(smallOne.locator('.qr-bar-row')).toHaveCount(1);
  await expect(smallOne.locator('.qr-bar-reset')).toHaveCount(1);
  await checkNoClipping(smallOne);
});

test('auto layout chooses bars for wide shapes and dual or single for square shapes without clipping', async ({ page }) => {
  await openRing(page, [
    { id: 'a1', type: 'quotaring', x: 0, y: 0, w: 4, h: 2, options: { provider: 'claude', layout: 'auto', limit: '0', limit2: '1', limit3: '2' } },
    { id: 'a2', type: 'quotaring', x: 4, y: 0, w: 3, h: 3, options: { provider: 'claude', layout: 'auto', limit: '0', limit2: '1' } },
    { id: 'a3', type: 'quotaring', x: 7, y: 0, w: 2, h: 2, options: { provider: 'claude', layout: 'auto', limit: '0' } },
  ]);
  const wide = page.locator('.w-quotaring').nth(0);
  await expect(wide).toHaveAttribute('data-layout', 'bars');
  await expect(wide.locator('.qr-bar-row')).toHaveCount(3);
  await checkNoClipping(wide);

  const squareDual = page.locator('.w-quotaring').nth(1);
  await expect(squareDual).toHaveAttribute('data-layout', 'dual');
  await expect(squareDual.locator('.qr-dual-dial svg circle.fg')).toHaveCount(2);
  await checkNoClipping(squareDual);

  const squareSingle = page.locator('.w-quotaring').nth(2);
  await expect(squareSingle).toHaveAttribute('data-layout', 'single');
  await expect(squareSingle.locator('.g-dial svg circle.fg')).toHaveCount(1);
  await checkNoClipping(squareSingle);
});
