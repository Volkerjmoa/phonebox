// The card about config.json on the settings page (ConfigLoad, ConfigStore): the values of the wrong type the agent left
// out, by path and line, and the earlier file it keeps as config.json.unreadable. The agent answers /api/settings/file
// only to this page on the computer; the demo has no agent, so the answer is made up here (window.__demoSettingsFile).
const { test, expect } = require('@playwright/test');

const ignored = {
  ignored: [
    { path: 'display.rotationSec', line: 12, expected: 'number', entry: null },
    { path: 'rules[2].enabled', line: 40, expected: 'value', entry: 'rules[2]' },
  ],
  kept: null,
};

async function open(page, answer) {
  await page.addInitScript((a) => { window.__demoSettingsFile = a; }, answer);
  await page.goto('/settings/#general');
}

test('the card lists what was left out, by path and line, and what the next save keeps', async ({ page }) => {
  await open(page, ignored);
  const card = page.locator('#settingsFileBanner');
  await expect(card).toBeVisible();
  await expect(card).toContainText('display.rotationSec');
  await expect(card).toContainText('line 12');
  await expect(card).toContainText('needs a number');
  await expect(card).toContainText('rules[2].enabled');
  await expect(card).toContainText('(the whole entry rules[2] is left out)');
  await expect(card).toContainText('config.json.unreadable');
  // it stays on every section
  await page.goto('/settings/#pages');
  await expect(card).toBeVisible();
});

test('the card names an earlier file that is kept, and follows the language', async ({ page }) => {
  await open(page, { ignored: [], kept: 'config.json.unreadable' });
  const card = page.locator('#settingsFileBanner');
  await expect(card).toContainText('An earlier settings file that could not be read in full is kept as config.json.unreadable');
  await page.locator('#langSel').selectOption('tr');
  await expect(card).toContainText('Tamamı okunamayan önceki bir ayar dosyası');
});

test('with nothing to say, or an answer of the wrong shape, there is no card', async ({ page }) => {
  await open(page, { ignored: [], kept: null });
  await expect(page.locator('#settingsFileBanner')).toBeHidden();
  await page.addInitScript(() => { window.__demoSettingsFile = { ignored: 'x', kept: 7 }; }); // runs after the first
  await page.reload();
  await expect(page.locator('#settingsFileBanner')).toBeHidden();
});

test('a file that could not be read is named by its setting and line, never its value', async ({ page }) => {
  await open(page, { unreadable: { setting: 'lan', line: 7 }, ignored: [], kept: null });
  const card = page.locator('#settingsFileBanner');
  await expect(card).toContainText('config.json could not be read because of lan (line 7)');
  await expect(card).toContainText('saving here first keeps the file as config.json.unreadable');
  await page.addInitScript(() => { window.__demoSettingsFile = { unreadable: { setting: null, line: 3 }, ignored: [], kept: null }; });
  await page.reload();
  await expect(card).toContainText('config.json is not valid JSON (line 3)');
});

test('a switch with a value that is not true or false says which side it took', async ({ page }) => {
  await open(page, { ignored: [{ path: 'claude.phoneApprovals', line: 9, expected: 'bool-off', entry: null }], kept: null });
  await expect(page.locator('#settingsFileBanner')).toContainText('needs true or false, so it is off');
});
