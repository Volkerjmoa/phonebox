// A Smart Stack is one card (#2201): the stack's own card is the only frame, the card inside draws none of its own
// (background, border, radius, shadow, blur) in any theme, and the indicator dots sit inside the stack's card without a
// pill of their own.
const { test, expect } = require('@playwright/test');

async function layout(page, display = {}, stackAppearance = undefined) {
  await page.setViewportSize({ width: 900, height: 520 });
  await page.goto('/panel/style.css');
  await page.evaluate(({ display, stackAppearance }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], display,
      pages: [{ id: 'test', title: 'Test', enabled: true, widgets: [
        { id: 's', type: 'stack', x: 0, y: 0, w: 4, h: 3,
          ...(stackAppearance ? { appearance: stackAppearance } : {}),
          options: { interval: 0, widgets: [{ id: 'a', type: 'stat', options: { metric: 'cpu' } }, { id: 'b', type: 'clock' }] } },
      ] }] }));
  }, { display, stackAppearance });
  await page.goto('/panel/');
  await expect(page.locator('.w-stack .stack-item.active > .w')).toBeVisible();
}

const frames = (page) => page.evaluate(() => {
  const look = (el) => {
    const s = getComputedStyle(el);
    return { bg: s.backgroundColor, image: s.backgroundImage, border: s.borderTopWidth, shadow: s.boxShadow,
      blur: s.backdropFilter || s.webkitBackdropFilter || 'none', radius: s.borderTopLeftRadius };
  };
  const outer = document.querySelector('.w-stack');
  const inner = document.querySelector('.w-stack .stack-item.active > .w');
  const dots = document.querySelector('.w-stack .stack-dots');
  const o = outer.getBoundingClientRect(), d = dots.getBoundingClientRect();
  return { outer: look(outer), inner: look(inner), dots: look(dots),
    dotsInside: d.width > 0 && d.left >= o.left && d.right <= o.right && d.top >= o.top && d.bottom <= o.bottom };
});

for (const theme of ['dark', 'white', 'depth', 'neumorphism']) {
  test(`one frame and the dots inside the card (${theme})`, async ({ page }) => {
    await layout(page, { theme });
    const f = await frames(page);
    // the stack's card is a card: it has a face or an edge of its own
    expect(f.outer.bg !== 'rgba(0, 0, 0, 0)' || f.outer.border !== '0px' || f.outer.shadow !== 'none').toBe(true);
    // the card inside draws no frame of its own
    expect(f.inner).toMatchObject({ bg: 'rgba(0, 0, 0, 0)', image: 'none', border: '0px', shadow: 'none', blur: 'none', radius: '0px' });
    // the dots are part of the card: inside it, with no pill of their own
    expect(f.dotsInside).toBe(true);
    expect(f.dots).toMatchObject({ bg: 'rgba(0, 0, 0, 0)', blur: 'none', shadow: 'none' });
    await expect(page.locator('.w-stack .stack-dot')).toHaveCount(2);
  });
}

// a shadow chosen in Appearance, for every card or for the stack, is the stack's frame, not a second one inside it
for (const [name, display, own] of [['every card', { appearance: { shadow: true } }, undefined], ['the stack', {}, { shadow: true }],
  ['every card, neumorphism', { theme: 'neumorphism', appearance: { shadow: true } }, undefined]]) {
  test(`a shadow from Appearance stays on the stack's card (${name})`, async ({ page }) => {
    await layout(page, display, own);
    const f = await frames(page);
    expect(f.outer.shadow).not.toBe('none');
    expect(f.inner.shadow).toBe('none');
  });
}

test('the dots keep a halo of the background colour, so they read over a photo', async ({ page }) => {
  await layout(page);
  const { filter, bg } = await page.locator('.w-stack .stack-dots').evaluate((el) => {
    // the theme's background colour, resolved the way the filter resolves var(--bg)
    const probe = document.createElement('i');
    probe.style.color = 'var(--bg)';
    el.appendChild(probe);
    const bg = getComputedStyle(probe).color;
    probe.remove();
    return { filter: getComputedStyle(el).filter, bg };
  });
  expect(filter).toBe(`drop-shadow(${bg} 0px 0px 1px) drop-shadow(${bg} 0px 0px 2.5px)`);
});

test('a paused stack still says so: the dots get the amber outline', async ({ page }) => {
  await layout(page);
  await page.locator('.w-stack .stack-pause').click();
  const dots = page.locator('.w-stack .stack-dots');
  await expect(dots).toHaveClass(/\bpaused\b/);
  expect(await dots.evaluate((el) => getComputedStyle(el).borderTopColor)).toBe('rgba(245, 158, 11, 0.55)');
});

// Over a card that fills the stack edge to edge, a near-white or a near-black photo (agent-171's review): the dots and
// the pause icon take the text colour with a halo of the background colour, and those two contrast strongly, so
// whichever the photo is, one of them stands out against it.
const solid = (c) => 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" width="40" height="40"><rect width="40" height="40" fill="${c}"/></svg>`);
const luminance = (rgb) => {
  const [r, g, b] = rgb.match(/[\d.]+/g).slice(0, 3).map((v) => { const c = Number(v) / 255; return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4; });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
const contrast = (a, b) => { const [x, y] = [luminance(a), luminance(b)].sort((m, n) => n - m); return (x + 0.05) / (y + 0.05); };

for (const theme of ['dark', 'white']) {
  for (const photo of ['#f7f7f7', '#070707']) {
    test(`over a full-bleed photo (${photo}) the dots keep a contrasting edge (${theme})`, async ({ page }) => {
      await page.setViewportSize({ width: 900, height: 520 });
      await page.goto('/panel/style.css');
      await page.evaluate((theme) => {
        localStorage.clear();
        localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], display: { theme },
          pages: [{ id: 'test', title: 'Test', enabled: true, widgets: [{ id: 's', type: 'stack', x: 0, y: 0, w: 4, h: 3,
            options: { interval: 0, widgets: [{ id: 'p', type: 'photos', options: { interval: 3600 } }, { id: 'c', type: 'clock' }] } }] }] }));
      }, theme);
      await page.goto('/panel/');
      await expect(page.locator('.w-stack .stack-item.active .pf-img').first()).toBeAttached();
      await page.evaluate((src) => document.querySelectorAll('.w-stack .pf-img').forEach((img) => { img.src = src; }), solid(photo));
      const dots = page.locator('.w-stack .stack-dots');
      await expect(dots).toBeVisible();
      await expect(page.locator('.w-stack .stack-dot.active')).toBeVisible();
      await expect(page.locator('.w-stack .stack-pause')).toBeVisible();
      const { color, filter } = await dots.evaluate((el) => ({ color: getComputedStyle(el).color, filter: getComputedStyle(el).filter }));
      const halo = filter.match(/drop-shadow\((rgba?\([^)]*\))/)[1];
      expect(contrast(color, halo)).toBeGreaterThanOrEqual(4.5);
      // and one of the two stands out against this photo
      const photoRgb = photo === '#f7f7f7' ? 'rgb(247, 247, 247)' : 'rgb(7, 7, 7)';
      expect(Math.max(contrast(color, photoRgb), contrast(halo, photoRgb))).toBeGreaterThanOrEqual(4.5);
    });
  }
}
