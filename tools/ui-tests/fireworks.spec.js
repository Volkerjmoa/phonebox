const { test, expect } = require('@playwright/test');

// New Year fireworks (fireworks.js): a one-minute show over the pages in the first minutes of 1 January, once a year,
// never on the night screen or with reduced motion, and never in the way of a touch.
test.use({ timezoneId: 'UTC', locale: 'en-US' });

async function open(page, time, { night = { enabled: false }, played = null } = {}) {
  await page.clock.install({ time: new Date(time) });
  await page.addInitScript(({ night, played }) => {
    const config = JSON.stringify({
      display: { language: 'en', idleReturnSec: 0 }, night, rules: [], shortcuts: [],
      pages: [{ id: 'one', title: 'One', widgets: [{ id: 'n1', type: 'note', x: 0, y: 0, w: 6, h: 6, options: { text: 'Page one' } }] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
    if (played != null) localStorage.setItem('fireworksYear', JSON.stringify(played));
  }, { night, played });
  await page.goto('/panel/');
  await expect(page.locator('.w-note').first()).toBeVisible();
}

const show = (page) => page.locator('#fireworks');
// how many of the canvas's pixels are lit: the show draws something, and the layer around the sparks stays see-through
const litPixels = (page) => page.locator('#fireworks canvas').evaluate((c) => {
  const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
  let n = 0;
  for (let i = 3; i < d.length; i += 4) if (d[i] > 0) n++;
  return { lit: n, all: d.length / 4 };
});

test('plays at midnight on 1 January with the new year, lets touches through and ends after a minute', async ({ page }) => {
  await open(page, '2026-12-31T23:59:30Z');
  await page.clock.pauseAt(new Date('2026-12-31T23:59:58Z')); // the clock runs while the page loads
  await page.clock.runFor(1_500);
  await expect(show(page)).toHaveCount(0); // not a second early

  await page.clock.runFor(2_000);
  await expect(show(page)).toBeVisible();
  await expect(show(page).locator('.fw-year')).toHaveText('2027');
  expect(await page.evaluate(() => localStorage.getItem('fireworksYear'))).toBe('2027');

  // the panel under it stays usable: a touch reaches the widget, not the show
  await expect(show(page)).toHaveCSS('pointer-events', 'none');
  const box = await page.locator('.w-note').first().boundingBox();
  const hit = await page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.closest('#fireworks') == null,
    [box.x + box.width / 2, box.y + box.height / 2]);
  expect(hit).toBe(true);

  // rockets go up and burst: after a few seconds the canvas has sparks on it, and most of it is still clear
  await page.clock.runFor(5_000);
  const { lit, all } = await litPixels(page);
  expect(lit).toBeGreaterThan(0);
  expect(lit).toBeLessThan(all / 2);

  await page.clock.runFor(30_000);
  await expect(show(page)).toBeVisible();
  await page.clock.runFor(25_000);
  await expect(show(page)).toHaveCount(0);
});

test('plays once a year: not again after a restart, but a panel that comes back by 00:10 still gets it', async ({ page }) => {
  await open(page, '2027-01-01T00:00:30Z', { played: 2027 });
  await page.clock.runFor(2_000);
  await expect(show(page)).toHaveCount(0);

  // last year's show doesn't count for this one
  await page.evaluate(() => localStorage.setItem('fireworksYear', '2026'));
  await page.clock.setSystemTime(new Date('2027-01-01T00:09:30Z'));
  await page.clock.runFor(2_000);
  await expect(show(page)).toBeVisible();
  await expect(show(page).locator('.fw-year')).toHaveText('2027');
});

test('does not play on other days, later in the night or after 00:10', async ({ page }) => {
  await open(page, '2027-01-02T00:00:30Z');
  await page.clock.runFor(2_000);
  await expect(show(page)).toHaveCount(0);
  for (const time of ['2027-01-01T00:10:00Z', '2027-01-01T01:00:00Z', '2027-01-01T12:00:00Z', '2027-02-01T00:00:30Z']) {
    await page.clock.setSystemTime(new Date(time));
    await page.clock.runFor(2_000);
    await expect(show(page), time).toHaveCount(0);
  }
  expect(await page.evaluate(() => localStorage.getItem('fireworksYear'))).toBeNull();
});

test('stays away with reduced motion', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await open(page, '2026-12-31T23:59:58Z');
  await page.clock.runFor(3_000);
  await expect(show(page)).toHaveCount(0);

  await page.emulateMedia({ reducedMotion: 'no-preference' });
  await page.clock.runFor(2_000);
  await expect(show(page)).toBeVisible(); // still in the first minutes once the motion is allowed again
});

test('the night screen keeps it away', async ({ page }) => {
  await open(page, '2026-12-31T23:59:58Z', { night: { enabled: true, start: '23:00', end: '07:00' } });
  await expect(page.locator('body')).toHaveClass(/(^|\s)night($|\s)/);
  await page.clock.runFor(3_000);
  await expect(show(page)).toHaveCount(0);
  expect(await page.evaluate(() => localStorage.getItem('fireworksYear'))).toBeNull();
});

test('AOD turned on during the show ends it, and it does not come back', async ({ page }) => {
  await open(page, '2026-12-31T23:59:59Z');
  await page.clock.runFor(2_000);
  await expect(show(page)).toBeVisible();

  // the overview and its AOD button work under the show
  await page.keyboard.press('o');
  await page.locator('#ovAod').click();
  await expect(page.locator('body')).toHaveClass(/(^|\s)night($|\s)/);
  await page.clock.runFor(1_100);
  await expect(show(page)).toHaveCount(0);

  await page.mouse.click(200, 200); // a tap in AOD shows the way out
  await page.locator('#nAodExit').click();
  await expect(page.locator('body')).not.toHaveClass(/(^|\s)night($|\s)/);
  await page.clock.runFor(2_000);
  await expect(show(page)).toHaveCount(0);
});
