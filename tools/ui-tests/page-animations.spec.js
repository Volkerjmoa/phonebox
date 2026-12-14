const { test, expect } = require('@playwright/test');

// #1044: fade/zoom animate programmatic page jumps (a far dot tap here), slide keeps today's smooth scroll.
// The animation must land on the page and finish back at full opacity / no transform.
async function show(page, pageAnimation) {
  await page.goto('/panel/style.css');
  await page.evaluate((pageAnimation) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      display: { idleReturnSec: 0, minDwellSec: 0, switchCountdownSec: 0, pageAnimation },
      pages: [1, 2, 3].map((n) => ({ id: 'p' + n, title: 'Page ' + n, widgets: [{ id: 'n' + n, type: 'note', x: 0, y: 0, w: 12, h: 6, options: { text: 'Page ' + n } }] })),
    }));
  }, pageAnimation);
  await page.goto('/panel/');
  await expect(page.locator('#dots .dot')).toHaveCount(3);
  await expect(page.locator('body')).not.toHaveClass(/night/);
}

const activeDot = (page) => page.locator('#dots i').evaluateAll((d) => d.findIndex((x) => x.classList.contains('on')));
const pagerStyle = (page) => page.locator('#pager').evaluate((e) => ({ opacity: getComputedStyle(e).opacity, transform: getComputedStyle(e).transform }));

for (const mode of ['fade', 'zoom']) {
  test(`a far dot jump fades/zooms to the page and settles (${mode})`, async ({ page }) => {
    await show(page, mode);
    await page.locator('#dots .dot').nth(2).click();
    await expect.poll(() => activeDot(page)).toBe(2);
    await expect.poll(async () => (await pagerStyle(page)).opacity).toBe('1');
    if (mode === 'zoom') await expect.poll(async () => (await pagerStyle(page)).transform).toBe('none');
  });
}

test('the default slide still lands on the jumped-to page', async ({ page }) => {
  await show(page, 'slide');
  await page.locator('#dots .dot').nth(2).click();
  await expect.poll(() => activeDot(page)).toBe(2);
});
