// Phone mic with a Bluetooth headset (phoneMic.bluetooth): the panel asks the app (setBluetoothMic) to hold the headset's
// call link only while the phone mic records for the computer and is not muted, as that link turns the headset's music
// into call-quality sound. The agent's state says it through phoneMic: null while the mic is off.
const { test, expect } = require('@playwright/test');

async function openPanel(page, phoneMic) {
  await page.addInitScript((mic) => {
    window.__bt = [];
    window.__demoPhoneMic = mic;
    window.Android = { setBluetoothMic: (key, on) => { window.__bt.push(on); } };
  }, phoneMic);
  await page.goto('/panel/style.css');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      pages: [{ id: 'one', title: 'One', enabled: true, widgets: [{ id: 'n', type: 'note', x: 0, y: 0, w: 6, h: 3, options: { text: 'loaded' } }] }] }));
  });
  await page.goto('/panel/');
  await expect(page.locator('.note-t')).toHaveText('loaded');
}

const calls = (page) => page.evaluate(() => window.__bt);

test('the headset link is held while the phone mic records and let go when it is muted or turned off', async ({ page }) => {
  await openPanel(page, { state: 'live', bluetooth: true, muted: false });
  await expect.poll(() => calls(page)).toEqual([true]);

  await page.evaluate(() => { window.__demoPhoneMic = { ...window.__demoPhoneMic, muted: true }; });
  await expect.poll(() => calls(page)).toEqual([true, false]);

  await page.evaluate(() => { window.__demoPhoneMic = { ...window.__demoPhoneMic, muted: false }; });
  await expect.poll(() => calls(page)).toEqual([true, false, true]);

  await page.evaluate(() => { window.__demoPhoneMic = null; }); // the mic turned off on the computer
  await expect.poll(() => calls(page)).toEqual([true, false, true, false]);
});

test('without the Bluetooth option, or with the mic off, the app is never asked for the link', async ({ page }) => {
  await openPanel(page, { state: 'live', bluetooth: false, muted: false });
  await page.waitForTimeout(2500); // a few states
  await page.evaluate(() => { window.__demoPhoneMic = { state: 'off', bluetooth: true, muted: false }; });
  await page.waitForTimeout(2500);
  expect(await calls(page)).toEqual([]);
});
