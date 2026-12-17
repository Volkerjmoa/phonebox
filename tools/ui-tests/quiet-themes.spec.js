// The quiet themes (Umber, Slate, Paper) and the Font choice (Settings › Display). Contrast is measured from the
// colours the panel computes, not from a list typed here, so a palette edit that drops text below 4.5:1 fails.
const { test, expect } = require('@playwright/test');
const fs = require('fs');
const path = require('path');

const FONT = fs.readFileSync(path.resolve(__dirname, '..', '..', 'android', 'app', 'src', 'main', 'assets', 'www', 'fonts', 'JetBrainsMono.ttf'));
const loaded = (page) => page.evaluate(() => [...document.fonts].some((f) => f.family.replace(/"/g, '') === 'PB Custom' && f.status === 'loaded'));

async function show(page, { display = {}, customFont, widgets = [] } = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate(({ display, customFont, widgets }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], customFont,
      display: { idleReturnSec: 0, ...display },
      pages: [{ id: 'quiet', title: 'Quiet', widgets: [
        { id: 'cpu', type: 'stat', x: 0, y: 0, w: 4, h: 3, options: { metric: 'cpu' } },
        { id: 'gauge', type: 'gauge', x: 4, y: 0, w: 4, h: 3, options: { metric: 'gpu' } },
        { id: 'note', type: 'note', x: 8, y: 0, w: 4, h: 3, options: { text: 'Font sample' } },
        ...widgets,
      ] }] }));
  }, { display, customFont, widgets });
  await page.goto('/panel/');
  await expect(page.locator('.w-stat').first()).toBeVisible();
}

// Every colour the panel computes for a theme: the variables as rgba, so the test follows whatever the CSS says.
async function palette(page) {
  return page.evaluate(() => {
    const rgba = (expr) => {
      const probe = document.createElement('span');
      probe.style.color = expr;
      document.body.appendChild(probe);
      const c = getComputedStyle(probe).color;
      probe.remove();
      const [r, g, b, a = 1] = c.match(/[\d.]+/g).map(Number);
      return { r, g, b, a };
    };
    const css = getComputedStyle(document.body);
    const card = document.querySelector('.w-stat');
    return {
      bg: rgba('var(--bg)'), text: rgba('var(--text)'), muted: rgba('var(--muted)'), dim: rgba('var(--dim)'),
      card: rgba('var(--card)'), accent: rgba('var(--accent)'),
      cardPaint: getComputedStyle(card).backgroundColor, bodyBg: css.backgroundColor,
    };
  });
}

// A translucent colour laid over an opaque one, as the panel paints a card over the page.
function over(top, under) {
  return { r: top.r * top.a + under.r * (1 - top.a), g: top.g * top.a + under.g * (1 - top.a), b: top.b * top.a + under.b * (1 - top.a), a: 1 };
}

// WCAG contrast ratio of two opaque colours.
function ratio(a, b) {
  const lum = ({ r, g, b }) => {
    const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
    return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
  };
  const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

const THEMES = [
  { id: 'umber', dark: true, accent: 'rgb(214, 160, 110)' },
  { id: 'slate', dark: true, accent: 'rgb(122, 162, 196)' },
  { id: 'paper', dark: false, accent: 'rgb(15, 118, 110)' },
];

for (const theme of THEMES) {
  test(`${theme.id}: text stays readable on the page and on a card (4.5:1 body, 3:1 UI)`, async ({ page }) => {
    await show(page, { display: { theme: theme.id } });
    const p = await palette(page);
    const bg = p.bg;
    // the card's own paint is what the widget shows, so the measured surface is the one on screen, laid over the page
    const [r, g, b, a = 1] = p.cardPaint.match(/[\d.]+/g).map(Number);
    const onCard = over({ r, g, b, a }, bg);
    expect(ratio(p.text, bg)).toBeGreaterThanOrEqual(4.5);
    expect(ratio(p.text, onCard)).toBeGreaterThanOrEqual(4.5);
    expect(ratio(p.muted, bg)).toBeGreaterThanOrEqual(4.5);
    expect(ratio(p.muted, onCard)).toBeGreaterThanOrEqual(4.5);
    expect(ratio(p.dim, bg)).toBeGreaterThanOrEqual(3);
    // the accent colours controls and the page dots: 3:1, as for any UI part
    expect(ratio(p.accent, bg)).toBeGreaterThanOrEqual(3);
    // the card is a flat surface, no glow behind the pages
    expect(await page.evaluate(() => getComputedStyle(document.body, '::before').display)).toBe('none');
  });

  test(`${theme.id}: applies its palette, its own corners and the stock accent becomes its accent`, async ({ page }) => {
    await show(page, { display: { theme: theme.id } });
    if (theme.id === 'paper') {
      // Paper is drawn as the White theme with its own colours
      await expect(page.locator('body')).toHaveAttribute('data-theme', 'white');
      await expect(page.locator('body')).toHaveAttribute('data-palette', 'paper');
      await expect(page.locator('html')).toHaveAttribute('data-theme', 'white');
    } else {
      await expect(page.locator('html')).toHaveAttribute('data-theme', theme.id);
      expect(await page.locator('body').getAttribute('data-palette')).toBeNull();
    }
    expect(await page.evaluate(() => document.documentElement.style.getPropertyValue('--accent'))).toBe(theme.accent);
    expect(await page.locator('.w-stat').first().evaluate((n) => getComputedStyle(n).borderTopLeftRadius)).toBe('10px');
  });

  test(`${theme.id}: a chosen accent colour is kept`, async ({ page }) => {
    await show(page, { display: { theme: theme.id, accent: '#ff8800' } });
    expect(await page.evaluate(() => document.documentElement.style.getPropertyValue('--accent'))).toBe('rgb(255, 136, 0)');
  });
}

test('the default theme and the older themes keep their colours', async ({ page }) => {
  const expected = {
    default: 'rgb(6, 8, 11)', graphite: 'rgb(22, 24, 28)', amoled: 'rgb(0, 0, 0)', white: 'rgb(255, 255, 255)',
  };
  for (const [id, bg] of Object.entries(expected)) {
    await show(page, { display: { theme: id } });
    expect(await page.evaluate(() => getComputedStyle(document.body).backgroundColor), id).toBe(bg);
  }
  // the default keeps its teal accent, and no quiet theme leaks into it
  await show(page, { display: { theme: 'default' } });
  expect(await page.evaluate(() => document.documentElement.style.getPropertyValue('--accent'))).toBe('rgb(45, 212, 191)');
  expect(await page.locator('body').getAttribute('data-palette')).toBeNull();
});

test('Font: System keeps the panel font, and each choice sets the panel font variable', async ({ page }) => {
  await show(page, { display: { fontStyle: 'system' } });
  await expect(page.locator('html')).toHaveAttribute('data-font-style', 'system');
  expect(await page.locator('body').evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^Roboto/);
  expect(await page.locator('.w-note').first().evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^Roboto/);

  await show(page, { display: { fontStyle: 'serif' } });
  await expect(page.locator('html')).toHaveAttribute('data-font-style', 'serif');
  expect(await page.locator('.w-note').first().evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^"?Noto Serif"?, Georgia/);

  await show(page, { display: { fontStyle: 'mono' } });
  expect(await page.locator('.w-note').first().evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^"?Roboto Mono"?, "Droid Sans Mono"/);

  await show(page, { display: { fontStyle: 'rounded' } });
  expect(await page.locator('.w-note').first().evaluate((n) => getComputedStyle(n).fontFamily)).toContain('Trebuchet MS');
});

test('Font: a widget with a font of its own keeps it over the Font choice', async ({ page }) => {
  await show(page, { display: { fontStyle: 'serif' }, widgets: [
    { id: 'mono-note', type: 'note', x: 0, y: 3, w: 4, h: 3, options: { text: 'Mono' }, appearance: { font: 'mono' } },
  ] });
  expect(await page.locator('.w-note').nth(0).evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/Noto Serif/);
  expect(await page.locator('.w-note').nth(1).evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^"?Roboto Mono"?/);
});

test('Font: an uploaded font still wins where a widget chooses Custom font', async ({ page }) => {
  await page.route('**/agent/api/font*', (route) => route.fulfill({ body: FONT, contentType: 'font/ttf' }));
  await show(page, { display: { fontStyle: 'serif' }, customFont: { rev: '11', variable: true }, widgets: [
    { id: 'custom-note', type: 'note', x: 0, y: 3, w: 4, h: 3, options: { text: 'Uploaded' }, appearance: { font: 'custom' } },
  ] });
  await expect.poll(() => loaded(page)).toBe(true);
  expect(await page.locator('.w-note').nth(1).evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/^"?PB Custom"?/);
  expect(await page.locator('.w-note').nth(0).evaluate((n) => getComputedStyle(n).fontFamily)).toMatch(/Noto Serif/);
});
