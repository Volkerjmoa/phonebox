// A shortcut's icon style (settings › Shortcuts › Icon style): "tile" draws the key's line icon on a rounded tile in the
// key's colour, drawn by the panel, with a glyph colour that reads on that colour; "plain" (the default) is unchanged.
const { test, expect } = require('@playwright/test');

async function open(page, shortcuts, display) {
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', config), JSON.stringify({
    night: { enabled: false }, rules: [], ...(display ? { display } : {}),
    shortcuts: shortcuts.map((s) => ({ cmd: 'builtin:keys', label: 'Key', ...s })),
    pages: [{ id: 'tile-test', title: 'Keys', widgets: [{ id: 's0', type: 'shortcuts', x: 0, y: 0, w: 4, h: 6, options: { columns: 3 } }] }],
  }));
  await page.goto('/panel/');
  return page.locator('[data-id="tile-test"] .key');
}

test('a tile key draws its line icon on a tile in the key colour; a plain key does not', async ({ page }) => {
  const keys = await open(page, [
    { id: 'a', icon: '🎵', color: '#2563eb', iconStyle: 'tile' },
    { id: 'b', icon: '🎵', color: '#2563eb' },
  ]);
  await expect(keys).toHaveCount(2);
  await expect(keys.nth(0)).toHaveClass(/\bk-tile\b/);
  await expect(keys.nth(0).locator('.k-tilebg svg.ico')).toHaveCount(1);
  await expect(keys.nth(1)).not.toHaveClass(/k-tile/);
  await expect(keys.nth(1).locator('.k-tilebg')).toHaveCount(0);
  await expect(keys.nth(1).locator('.k-icon svg.ico')).toHaveCount(1);
});

test('the tile is a square with rounded corners and the glyph fits inside it', async ({ page }) => {
  const keys = await open(page, [{ id: 'a', icon: '🔒', color: '#16a34a', iconStyle: 'tile' }]);
  const tile = keys.first().locator('.k-tilebg');
  await expect(tile).toBeVisible();
  const [t, g] = await Promise.all([tile.boundingBox(), tile.locator('svg').boundingBox()]);
  expect(Math.abs(t.width - t.height)).toBeLessThan(1);
  expect(t.width).toBeGreaterThanOrEqual(24);
  expect(g.width).toBeLessThan(t.width);
  expect(g.x).toBeGreaterThan(t.x);
  expect(g.x + g.width).toBeLessThan(t.x + t.width);
  expect(await tile.evaluate((n) => parseFloat(getComputedStyle(n).borderTopLeftRadius))).toBeGreaterThan(t.width * 0.2);
});

test('the glyph is white on a dark colour and near black on a light one', async ({ page }) => {
  const keys = await open(page, [
    { id: 'd', icon: '🎵', color: '#1e3a8a', iconStyle: 'tile' },
    { id: 'l', icon: '🎵', color: '#facc15', iconStyle: 'tile' },
    { id: 'x', icon: '🎵', color: 'not-a-colour', iconStyle: 'tile' },
  ]);
  const fg = (i) => keys.nth(i).locator('.k-tilebg').evaluate((n) => getComputedStyle(n).color);
  expect(await fg(0)).toBe('rgb(255, 255, 255)');
  expect(await fg(1)).toBe('rgb(17, 24, 39)');
  expect(await fg(2)).toBe('rgb(255, 255, 255)');
});

test('text, an emoji without a line icon and several emoji stay as they were', async ({ page }) => {
  const keys = await open(page, [
    { id: 't', icon: 'AB', color: '#2563eb', iconStyle: 'tile' },
    { id: 'u', icon: '🦄', color: '#2563eb', iconStyle: 'tile' },
    { id: 'm', icon: '🎵🎮', color: '#2563eb', iconStyle: 'tile' },
  ]);
  await expect(keys).toHaveCount(3);
  for (let i = 0; i < 3; i++) {
    await expect(keys.nth(i)).not.toHaveClass(/k-tile/);
    await expect(keys.nth(i).locator('.k-tilebg')).toHaveCount(0);
  }
  await expect(keys.nth(0).locator('.k-icon')).toHaveText('AB');
});

test('a tile and the icon size work together and stay inside the key', async ({ page }) => {
  for (const size of ['m', 'l', 'max']) {
    const keys = await open(page, [{ id: 'a', icon: '🎮', color: '#7c3aed', iconStyle: 'tile', iconSize: size }]);
    const [k, t] = await Promise.all([keys.first().boundingBox(), keys.first().locator('.k-tilebg').boundingBox()]);
    expect(t.width).toBeLessThanOrEqual(k.width + 1);
    expect(t.height).toBeLessThanOrEqual(k.height + 1);
    expect(t.width).toBeGreaterThan(26);
  }
});

test('a tile key keeps a readable name and a visible frame in the white theme', async ({ page }) => {
  const keys = await open(page, [{ id: 'a', label: 'Music', icon: '🎵', color: '#2563eb', iconStyle: 'tile' }], { theme: 'white' });
  await expect(keys.first().locator('.k-label')).toHaveText('Music');
  await expect(keys.first().locator('.k-tilebg')).toBeVisible();
});

test('in a right-to-left language the tile is centred above the name', async ({ page }) => {
  const keys = await open(page, [{ id: 'a', icon: '🎵', color: '#2563eb', iconStyle: 'tile' }], { language: 'ar' });
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
  const [k, t] = await Promise.all([keys.first().boundingBox(), keys.first().locator('.k-tilebg').boundingBox()]);
  expect(Math.abs((t.x + t.width / 2) - (k.x + k.width / 2))).toBeLessThan(2);
});

test('the settings card and its Icon style control show the same tile', async ({ page }) => {
  await page.goto('/settings/#shortcuts');
  await page.waitForFunction(() => document.querySelectorAll('#deck .key:not(.add)').length > 0);
  await page.locator('#deck .key:not(.add)').first().click();
  const seg = page.getByRole('group', { name: 'Icon style' });
  await expect(seg.getByRole('button', { name: 'Plain' })).toHaveAttribute('aria-pressed', 'true');
  await seg.getByRole('button', { name: 'Tile' }).click();
  await expect(seg.getByRole('button', { name: 'Tile' })).toHaveAttribute('aria-pressed', 'true');
  const card = page.locator('#deck .key:not(.add)').first();
  // the first demo key's emoji has a line icon; a card with one gets the tile
  await expect(card.locator('.k-tilebg')).toHaveCount(1);
  await seg.getByRole('button', { name: 'Plain' }).click();
  await expect(card.locator('.k-tilebg')).toHaveCount(0);
});
