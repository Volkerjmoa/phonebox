// Settings › System › Translations: a read-only report of the interface texts of one language. It lists the strings the
// language ships no translation of, those that read the same as in English (names left out), and those whose English
// text it translates in more than one way. Nothing in it is saved.
const { test, expect } = require('@playwright/test');

async function openReport(page) {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/settings/#s/system/translations');
  await expect(page.locator('#trLang')).toBeVisible();
  await page.locator('#trLang').selectOption('fr');
  await expect(page.locator('.tr-row').first()).toBeVisible();
}
const row = (page, key) => page.locator(`.tr-row[data-key="${key}"]`);
const chipCount = async (page, filter) => Number((await page.locator(`#translationsSettings .pal-chip[data-filter="${filter}"] .pal-chip-n`).textContent()).replace(/\D/g, ''));

test('the report opened by its own link draws its list without an error', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/settings/#s/system/translations');
  await expect(page.locator('.tr-row').first()).toBeVisible();
  // the page is in English: the report starts on the first other language
  const first = await page.evaluate(() => window.PhoneBoxI18n.LANGUAGES.find((l) => l.code !== 'en').code);
  await expect(page.locator('#trLang')).toHaveValue(first);
  expect(errors).toEqual([]);
});

test('the report follows the page language until another one is picked', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/settings/#s/system/translations');
  await expect(page.locator('.tr-row').first()).toBeVisible();
  // as when the saved language arrives with the settings, or the user changes the page's language
  await page.evaluate(() => applyLanguageUi('vi'));
  await expect(page.locator('#trLang')).toHaveValue('vi');
  await page.locator('#trLang').selectOption('de');
  await page.evaluate(() => applyLanguageUi('fr'));
  await expect(page.locator('#trLang')).toHaveValue('de');
});

test('an entry the language does not translate is not counted as one of its translations', async ({ page }) => {
  await openReport(page);
  // an English text that French translates in one entry and leaves in English in another
  const pair = await page.evaluate(() => {
    const by = new Map();
    for (const k of trKeys()) (by.get(trEnglish(k)) || by.set(trEnglish(k), []).get(trEnglish(k))).push(k);
    for (const keys of by.values()) {
      const shipped = keys.filter((k) => trShippedOwn('fr', k) !== undefined);
      const missing = keys.filter((k) => trShippedOwn('fr', k) === undefined && !trNames().has(k));
      if (shipped.length === 1 && missing.length) return { shipped: shipped[0], missing: missing[0] };
    }
    return null;
  });
  expect(pair).not.toBeNull();
  const info = (key) => page.evaluate((key) => { const x = trInfo(key, trVariants()); return { missing: x.missing, inconsistent: x.inconsistent }; }, key);
  expect(await info(pair.shipped)).toEqual({ missing: false, inconsistent: false });
  expect(await info(pair.missing)).toEqual({ missing: true, inconsistent: false });
  await page.locator('#trSearch').fill(pair.missing);
  await expect(row(page, pair.missing)).toContainText('Not translated yet');
  await expect(row(page, pair.missing).locator('.tr-incon')).toHaveCount(0);
});

test('names are not counted as strings left in English, and a translation that reads like the English one is', async ({ page }) => {
  await openReport(page);
  const info = (key) => page.evaluate((key) => { const x = trInfo(key, trVariants()); return { missing: x.missing, same: x.same }; }, key);
  // a name, a product and a unit: no language translates them
  for (const key of ['tc:Claude', 'tc:Jellyfin', 'tp:CPU']) expect(await info(key)).toEqual({ missing: false, same: false });
  // a French word that reads like the English one may be right: it is listed, but as a translation
  expect(await info('s.mqtt.payload')).toEqual({ missing: false, same: true });
  const counts = await page.evaluate(() => {
    const all = trAll();
    return { all: all.length, missing: all.filter((x) => x.missing).length, unshipped: all.filter((x) => x.missing && trShippedOwn('fr', x.key) !== undefined).length };
  });
  expect(counts.unshipped).toBe(0);
  await expect(page.locator('.tr-meter-text')).toContainText(`${Math.floor((counts.all - counts.missing) / counts.all * 100)}%`);
});

test('each filter lists its strings, and the search and the place narrow the list', async ({ page }) => {
  await openReport(page);
  const total = async () => Number((await page.locator('#translationsSettings .pal-count').textContent()).split(' of ')[1].replace(/\D/g, ''));

  await page.locator('#translationsSettings .pal-chip[data-filter="missing"]').click();
  expect(await total()).toBe(await chipCount(page, 'missing'));
  const missing = page.locator('.tr-row .tr-badge');
  await expect(missing.first()).toHaveText('Not translated yet');
  expect(await page.locator('.tr-row').count()).toBe(await page.locator('.tr-row .tr-badge.en').count());

  await page.locator('#translationsSettings .pal-chip[data-filter="same"]').click();
  expect(await total()).toBe(await chipCount(page, 'same'));
  await expect(page.locator('.tr-row').first()).toContainText('Same as English');

  // "Clear" is a weather word and a button: the weather one is listed with the other translation
  await page.locator('#translationsSettings .pal-chip[data-filter="inconsistent"]').click();
  expect(await total()).toBe(await chipCount(page, 'inconsistent'));
  await page.locator('#trSearch').fill('wx.clear');
  const button = await page.evaluate(() => window.PhoneBoxI18n.STRINGS.fr['s.idx.clear']);
  await expect(row(page, 'wx.clear')).toContainText('“Clear” is also translated:');
  await expect(row(page, 'wx.clear').locator('.tr-incon q', { hasText: button })).toHaveCount(1);
  await expect(row(page, 'wx.clear')).toContainText('Widget: ');

  await page.locator('#translationsSettings .pal-chip[data-filter="all"]').click();
  await page.locator('#trSearch').fill('');
  await page.locator('#trArea').selectOption('catalog');
  expect(await page.evaluate(() => [...document.querySelectorAll('.tr-row')].every((r) => r.dataset.key.startsWith('tc:')))).toBe(true);
  await page.locator('#trSearch').fill('zzz no such string zzz');
  await expect(page.locator('.tr-list')).toContainText('No string matches.');
});

test('placeholders and tags are marked in the English text and in the translation', async ({ page }) => {
  await openReport(page);
  const key = await page.evaluate(() => trKeys().find((k) => /\{\w+\}/.test(trEnglish(k)) && trShippedOwn('fr', k) !== undefined && !k.startsWith('t')));
  await page.locator('#trSearch').fill(key);
  const token = await page.evaluate((key) => trEnglish(key).match(/\{\w+\}/)[0], key);
  await expect(row(page, key).locator('.tr-en mark', { hasText: token }).first()).toBeVisible();
  await expect(row(page, key).locator('.tr-text mark', { hasText: token }).first()).toBeVisible();
  await page.locator('#trSearch').fill('s.cal.hint');
  await expect(row(page, 's.cal.hint').locator('.tr-en mark.tag', { hasText: '<b>' }).first()).toBeVisible();
});

test('the report changes nothing: filters, search, place and language leave no unsaved change', async ({ page }) => {
  const writes = [];
  page.on('request', (r) => { if (r.method() !== 'GET' && r.url().includes('/api/')) writes.push(r.method() + ' ' + r.url()); });
  await openReport(page);
  await expect(page.locator('#save')).toBeDisabled();
  await page.locator('#translationsSettings .pal-chip[data-filter="inconsistent"]').click();
  await page.locator('#trSearch').fill('clock');
  await page.locator('#trArea').selectOption('');
  await page.locator('#trLang').selectOption('tr');
  await page.locator('#translationsSettings .pal-chip[data-filter="all"]').click();
  await page.locator('#trSearch').fill('');
  await page.locator('.tr-more button').click();
  await expect(page.locator('.tr-row')).toHaveCount(120);
  await expect(page.locator('#save')).toBeDisabled();
  expect(writes).toEqual([]);
});
