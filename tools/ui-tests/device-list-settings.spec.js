// The widget editor's "Devices to show" checklist on Microphone selection and Output selection (#1234). Against the
// web demo, whose /api/controls/state lists Desk speakers and Headphones as outputs and Desk microphone as an input.
const { test, expect } = require('@playwright/test');

async function editor(page) {
  await page.goto('/settings/#pages');
  await page.waitForFunction(() => typeof cfg === 'object' && cfg && typeof optionField === 'function' && typeof widgetDef === 'function' && widgetDef('audio-outputs'));
}

/** Draws the "devices" field of widget `w` into the page; keeps the widget in window.__w. */
async function inspect(page, w) {
  await page.evaluate((w) => {
    window.__w = w;
    document.getElementById('probe')?.remove();
    const box = document.createElement('div');
    box.id = 'probe';
    box.append(optionField(w, widgetDef(w.type).options.find((o) => o.key === 'devices')));
    document.body.prepend(box);
  }, w);
  return page.locator('#probe');
}

const saved = (page) => page.evaluate(() => window.__w.options.devices);

test('the checklist lists the live devices of the widget direction and saves the ticked ids', async ({ page }) => {
  await editor(page);
  const probe = await inspect(page, { type: 'audio-outputs', options: {} });
  await expect(probe.getByRole('checkbox')).toHaveCount(2);
  const speakers = probe.getByRole('checkbox', { name: 'Desk speakers' }), headphones = probe.getByRole('checkbox', { name: 'Headphones' });
  await expect(speakers).not.toBeChecked();
  await headphones.check();
  await speakers.check();
  expect(await saved(page)).toEqual(['headphones', 'speaker']);
  await headphones.uncheck();
  expect(await saved(page)).toEqual(['speaker']);

  const inputs = await inspect(page, { type: 'audio-inputs', options: {} });
  await expect(inputs.getByRole('checkbox')).toHaveCount(1);
  await expect(inputs.getByRole('checkbox', { name: 'Desk microphone' })).toBeVisible();
});

test('a picked device that is not connected stays ticked, is kept when another is ticked, and can be removed', async ({ page }) => {
  await editor(page);
  const probe = await inspect(page, { type: 'audio-outputs', options: { devices: ['gone-headset', 'speaker'] } });
  const gone = probe.getByRole('checkbox', { name: 'Unavailable: gone-headset' });
  await expect(gone).toBeChecked();
  await expect(probe.getByRole('checkbox', { name: 'Desk speakers' })).toBeChecked();
  await probe.getByRole('checkbox', { name: 'Headphones' }).check();
  expect(await saved(page)).toEqual(['gone-headset', 'speaker', 'headphones']);
  await gone.uncheck();
  expect(await saved(page)).toEqual(['speaker', 'headphones']);
});

test('when the agent does not answer, the saved devices are still listed and kept', async ({ page }) => {
  await editor(page);
  await page.evaluate(() => {
    const original = window.fetch;
    window.fetch = (url, init) => String(url).includes('/api/controls/state') ? Promise.reject(new TypeError('offline')) : original(url, init);
  });
  const probe = await inspect(page, { type: 'audio-outputs', options: { devices: ['headphones'] } });
  const box = probe.getByRole('checkbox', { name: 'headphones' });
  await expect(box).toBeChecked();
  await expect(probe.getByRole('checkbox')).toHaveCount(1);
  expect(await saved(page)).toEqual(['headphones']);
});

test('output icons can be changed and removed independently of the device filter', async ({ page }) => {
  await editor(page);
  const probe = await inspect(page, { type: 'audio-outputs', options: { outputIcons: { unplugged: '📺' } } });
  const open = name => probe.getByRole('button', { name: new RegExp(name) }).click();
  const icons = () => page.evaluate(() => window.__w.options.outputIcons);
  await expect(probe.getByRole('checkbox', { name: 'Unavailable: unplugged' })).not.toBeChecked();
  await open('Headphones');
  await probe.getByRole('button', { name: '🎧' }).click();
  expect(await icons()).toEqual({ unplugged: '📺', headphones: '🎧' });
  expect(await saved(page)).toBeUndefined();
  await probe.getByRole('checkbox', { name: 'Desk speakers' }).check();
  await open('unplugged');
  await probe.getByRole('button', { name: 'Remove' }).click();
  expect(await icons()).toEqual({ headphones: '🎧' });
  expect(await saved(page)).toEqual(['speaker']);
  const inputs = await inspect(page, { type: 'audio-inputs', options: {} });
  await expect(inputs.getByRole('checkbox')).toHaveCount(1);
  await expect(inputs.locator('.output-device')).toHaveCount(0);
});

test('an output picture is previewed locally and only its id is stored', async ({ page }) => {
  await editor(page);
  await page.evaluate(() => {
    const original = window.fetch;
    window.fetch = (url, init) => {
      if (url !== '/api/settings/output-icon') return original(url, init);
      if (init.method !== 'POST' || init.body.type !== 'image/svg+xml') return Promise.reject(new Error('Unexpected upload'));
      return Promise.resolve(new Response(JSON.stringify({ id: 'a'.repeat(64) })));
    };
  });
  const probe = await inspect(page, { type: 'audio-outputs', options: {} });
  const toggle = probe.getByRole('button', { name: /Desk speakers/ });
  await toggle.click();
  await probe.locator('.output-picker:not([hidden]) input[type=file]').setInputFiles({
    name: 'speaker.svg', mimeType: 'image/svg+xml', buffer: Buffer.from('<svg xmlns="http://www.w3.org/2000/svg"></svg>'),
  });
  await expect(toggle.locator('img')).toHaveAttribute('src', /^blob:/);
  expect(await page.evaluate(() => window.__w.options)).toEqual({ outputIcons: { speaker: 'a'.repeat(64) } });
});

test('output uploads infer missing or generic types from supported extensions only', async ({ page }) => {
  await editor(page);
  await page.evaluate(() => {
    const original = window.fetch;
    window.uploadTypes = [];
    window.fetch = (url, init) => {
      if (url !== '/api/settings/output-icon') return original(url, init);
      window.uploadTypes.push(new Request(url, init).headers.get('Content-Type'));
      return Promise.resolve(new Response(JSON.stringify({ id: 'a'.repeat(64) })));
    };
  });
  const probe = await inspect(page, { type: 'audio-outputs', options: {} });
  const toggle = probe.getByRole('button', { name: /Desk speakers/ });
  for (const [name, type] of [['a.PNG', ''], ['b.webp', 'application/octet-stream'], ['c.svg', ''], ['d.png', 'text/plain'], ['e.txt', '']]) {
    await toggle.click();
    await probe.locator('.output-picker:not([hidden]) input[type=file]').evaluate((input, file) => {
      const data = new DataTransfer();
      data.items.add(new File(['sample'], file.name, { type: file.type }));
      input.files = data.files;
      input.dispatchEvent(new Event('change'));
    }, { name, type });
    await expect(toggle).toBeEnabled();
  }
  expect(await page.evaluate(() => window.uploadTypes)).toEqual(['image/png', 'image/webp', 'image/svg+xml', 'text/plain', null]);
});
