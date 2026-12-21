// The app's version in the All pages overview (#2199): a read-only label from the app's own bridge.version(), absent
// where the app can't say (a browser panel, an app from before the call, the live preview).
const { test, expect } = require('@playwright/test');

/** The panel with its overview open. [version]: what the fake bridge answers (undefined: no such method). */
async function openOverview(page, { app = true, version } = {}) {
  if (app) {
    await page.addInitScript((v) => {
      window.Android = {};
      if (v !== undefined) window.Android.version = () => v;
    }, version);
  } else {
    // the demo panel gives a plain browser a pretend bridge of its own; keep window.Android absent, as on a paired browser
    await page.addInitScript(() => Object.defineProperty(window, 'Android', { get: () => undefined, set: () => {} }));
  }
  await page.goto('/panel/');
  await page.waitForFunction(() => typeof window.openOverview === 'function');
  await page.evaluate(() => window.openOverview());
  await expect(page.locator('#overview')).toBeVisible();
}

test('the overview shows the version the app reports', async ({ page }) => {
  await openOverview(page, { version: '0.12.0' });
  const label = page.locator('#ovVer');
  await expect(label).toBeVisible();
  await expect(label).toHaveText('PhoneBox 0.12.0');
  // read-only: not one of the header's buttons
  expect(await label.evaluate((el) => el.tagName)).toBe('SPAN');
});

test('no label when the app cannot tell its version', async ({ page }) => {
  await openOverview(page, { version: '' });
  await expect(page.locator('#ovVer')).toBeHidden();
});

test('no label in an app from before the bridge call', async ({ page }) => {
  await openOverview(page);
  await expect(page.locator('#ovVer')).toBeHidden();
});

test('no label in a browser panel', async ({ page }) => {
  await openOverview(page, { app: false });
  await expect(page.locator('#ovVer')).toBeHidden();
});
