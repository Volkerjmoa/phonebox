// The Synced lyrics widget's Lyric styles (Thread, Sing, Poster, Flash, Neon, Vinyl, Scroll) against the web demo's made-up song. A style needs a graphics
// chip and is never drawn with reduced motion, the e-ink theme or Graphics: Safe: those get the list, whatever the option says.
const { test, expect } = require('@playwright/test');

async function showLyrics(page, options, { display = {}, hw = '1', safe = false } = {}) {
  await page.addInitScript(({ hw, safe }) => {
    try { localStorage.setItem('pb.hw', hw); } catch (_) { /* no storage */ }
    if (safe) document.addEventListener('DOMContentLoaded', () => document.documentElement.classList.add('safe-gfx'));
  }, { hw, safe });
  await page.goto('/panel/');
  await page.evaluate(({ options, display }) => {
    const cfg = JSON.parse(localStorage.getItem('pb-demo-config') || 'null') || {};
    localStorage.setItem('pb-demo-config', JSON.stringify({ ...cfg, night: { enabled: false }, display: { ...(cfg.display || {}), ...display },
      pages: [{ id: 'test', title: 'Test', icon: '', enabled: true, widgets: [{ id: 'l', type: 'lyrics', x: 0, y: 0, w: 12, h: 6, options: { lookup: true, ...options } }] }] }));
  }, { options, display });
  await page.reload();
  await expect(page.locator('.w-lyrics')).toHaveClass(/timed/);
}

const errorsOf = (page) => { const e = []; page.on('pageerror', (x) => e.push(String(x))); return e; };

for (const look of ['thread', 'sing', 'poster', 'flash', 'neon', 'vinyl', 'scroll']) {
  test(`${look}: the sung line is drawn by the style, its words light one by one and LRCLIB stays credited`, async ({ page }) => {
    const errors = errorsOf(page);
    await showLyrics(page, { style: look });
    const box = page.locator('.w-lyrics');
    await expect(box).toHaveClass(new RegExp(`staged.*lk-${look}|lk-${look}.*staged`));
    await expect(box.locator('.st')).toHaveCount(1);
    await expect(box.locator('.ly-line')).toHaveCount(0); // not the list
    // the demo song is part-way through a line: some words are sung, one is being sung
    await expect(box.locator('.st .past, .st .now').first()).toBeVisible();
    // the heading goes (the look draws the whole widget); the source line stays, in its corner
    await expect(box.locator('.w-title')).toBeHidden();
    await expect(box.locator('.ly-credit')).toBeVisible();
    await page.waitForTimeout(1500); // the clock moves on: the timer draws more words without errors
    expect(errors).toEqual([]);
  });
}

test('the list is the default, and a style the panel does not know stays the list', async ({ page }) => {
  await showLyrics(page, {});
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
  await expect(page.locator('.w-lyrics .ly-line')).toHaveCount(20);
  await showLyrics(page, { style: 'hologram' });
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
});

test('without a graphics chip the widget stays the list', async ({ page }) => {
  await showLyrics(page, { style: 'sing' }, { hw: '0' });
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
  await expect(page.locator('.w-lyrics .ly-line')).toHaveCount(20);
});

test('with Graphics: Safe the widget stays the list', async ({ page }) => {
  await showLyrics(page, { style: 'sing' }, { safe: true });
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
});

test('with the e-ink theme the widget stays the list', async ({ page }) => {
  await showLyrics(page, { style: 'sing' }, { display: { eInk: true } });
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
});

test('with reduced motion the widget stays the list', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await showLyrics(page, { style: 'sing' });
  await expect(page.locator('.w-lyrics')).not.toHaveClass(/staged/);
});

test('an Arabic line reads and fills from the right, with the looser type of a joining script', async ({ page }) => {
  await page.route('**/demo.js*', async (route) => {
    const res = await route.fetch();
    const lines = ['أحبك كثيرا يا قمر الليل', 'تحت سماء المدينة نغني', 'قلبي يعرف الطريق إليك', 'ما أجمل هذا المساء'];
    const arr = []; for (let i = 0; i < 20; i++) arr.push(`[${1 + i * 3}, ${JSON.stringify(lines[i % lines.length])}]`);
    await route.fulfill({ response: res, body: (await res.text()).replace(/const DEMO_LYRICS = \[[\s\S]*?\]\];/, `const DEMO_LYRICS = [${arr.join(',')}];`) });
  });
  await showLyrics(page, { style: 'sing' });
  const st = page.locator('.w-lyrics .st');
  await expect(st).toHaveAttribute('dir', 'rtl');
  await expect(st).toHaveClass(/cx/);
});

test('Scroll lists the whole song with the sung line in focus', async ({ page }) => {
  await showLyrics(page, { style: 'scroll' });
  await expect(page.locator('.w-lyrics .sc-l')).toHaveCount(21); // the title, then the 20 lines
  await expect(page.locator('.w-lyrics .sc-l.on')).toHaveCount(1);
});

test('Poster sets every row as large as the width allows, and the rows keep to the widget', async ({ page }) => {
  await showLyrics(page, { style: 'poster' });
  const rows = page.locator('.w-lyrics .po-rows.fit .po-row');
  await expect(rows.first()).toBeVisible();
  const sizes = await rows.evaluateAll((els) => els.map((e) => parseFloat(getComputedStyle(e).fontSize)));
  expect(sizes.length).toBeGreaterThan(0);
  for (const px of sizes) expect(px).not.toBe(60); // 60 is the size before the rows are fitted
  const fits = await page.evaluate(() => {
    const host = document.querySelector('.w-lyrics .st').getBoundingClientRect();
    return [...document.querySelectorAll('.w-lyrics .po-row')].every((r) => r.getBoundingClientRect().right <= host.right + 1);
  });
  expect(fits).toBe(true);
});

test('Flash shows one word at a time', async ({ page }) => {
  await showLyrics(page, { style: 'flash' });
  const box = page.locator('.w-lyrics');
  await expect(box.locator('.fl-word')).toHaveCount(1);
  const first = await box.locator('.fl-word').innerText();
  await expect(box.locator('.fl-word')).not.toHaveText(first, { timeout: 8000 }); // the next word replaces it
  await expect(box.locator('.fl-word')).toHaveCount(1);
});

test('Vinyl turns while the song plays, and the label is the cover', async ({ page }) => {
  await showLyrics(page, { style: 'vinyl' });
  const rec = page.locator('.w-lyrics .vy-rec');
  await expect(rec).toHaveClass(/\bon\b/);
  await expect(page.locator('.w-lyrics .vy-label')).toBeVisible();
  const turning = await page.locator('.w-lyrics .vy-disc').evaluate((e) => getComputedStyle(e).animationPlayState);
  expect(turning).toBe('running');
});
