const { test, expect } = require('@playwright/test');

for (const [scenario, github, expected, shownCount] of [
  ['absent section', undefined, ['github.com'], 2],
  ['missing hosts', {}, ['github.com'], 2],
  ['implicit', { hosts: null }, ['github.com'], 2],
  ['malformed null section', null, [], 2],
  ['malformed array section', [], [], 2],
  ['malformed string section', 'oops', [], 2],
  ['unavailable', { hosts: ['github.example.com'] }, ['github.example.com'], 3],
  ['mixed-case import', { hosts: ['Example.GHE.com', 'github.example.com'] }, ['example.ghe.com', 'github.example.com'], 3],
  ['failed', { hosts: ['github.example.com'] }, ['github.example.com'], 0],
  ['pending', { hosts: ['github.example.com'] }, ['github.example.com'], 0],
]) {
  test(`ordinary Settings save with ${scenario} GitHub selection`, async ({ page }) => {
    await page.goto('/settings/#general');
    await expect(page.locator('[data-bind="display.theme"]')).toBeVisible();
    await page.evaluate(({ scenario, github }) => {
      const original = window.fetch;
      window.fetch = (url, options) => {
        if (url === '/api/github/hosts') {
          if (scenario === 'pending') return new Promise(() => {});
          return Promise.resolve(Response.json({ supported: true, defaultHost: 'github.com', selected: null,
            hosts: [{ host: 'github.com' }, { host: 'example.ghe.com' }],
            error: scenario === 'failed' ? 'Could not list GitHub hosts.' : null }));
        }
        if (url === '/api/settings' && options?.method === 'PUT') window.submitted = JSON.parse(options.body);
        return original(url, options);
      };
      const draft = JSON.parse(JSON.stringify(cfg));
      draft.github = github;
      draft.display.theme = draft.display.theme === 'warm' ? 'graphite' : 'warm';
      document.getElementById('json').value = JSON.stringify(draft);
      document.getElementById('applyJson').click();
    }, { scenario, github });
    if (scenario === 'failed') await expect(page.locator('#githubHostsError')).toHaveJSProperty('hidden', false);
    else if (scenario !== 'pending') {
      await expect(page.locator('#githubHosts input')).toHaveCount(shownCount);
      expect.soft(await page.locator('#githubHosts input:checked').evaluateAll(inputs => inputs.map(i => i.value))).toEqual(expected);
    }
    await page.locator('#save').click();
    await expect.poll(() => page.evaluate(() => window.submitted?.github)).toEqual(github);
  });
}

test('saving another setting does not write github.hosts when boxes were not changed', async ({ page }) => {
  await page.goto('/settings/#general');
  await expect(page.locator('[data-bind="display.theme"]')).toBeVisible();
  await page.evaluate(() => {
    const original = window.fetch;
    window.fetch = (url, options) => {
      if (url === '/api/github/hosts') return Promise.resolve(Response.json({
        supported: true, defaultHost: 'github.com', selected: null,
        hosts: [{ host: 'github.com' }], error: null,
      }));
      if (url === '/api/settings' && options?.method === 'PUT') window.submitted = JSON.parse(options.body);
      return original(url, options);
    };
    const draft = JSON.parse(JSON.stringify(cfg));
    draft.github = { hosts: ['example.ghe.com'] };
    draft.display.theme = draft.display.theme === 'warm' ? 'graphite' : 'warm';
    document.getElementById('json').value = JSON.stringify(draft);
    document.getElementById('applyJson').click();
  });
  await expect(page.locator('#githubHosts input')).toHaveCount(2);
  expect(await page.locator('#githubHosts input:checked').evaluateAll(inputs => inputs.map(i => i.value))).toEqual(['example.ghe.com']);
  await expect(page.locator('#githubHosts [data-i18n="s.github.notSignedIn"]')).toHaveCount(1);
  await page.locator('#save').click();
  await expect.poll(() => page.evaluate(() => window.submitted?.github)).toEqual({ hosts: ['example.ghe.com'] });
});

test('changing a box writes the checked hosts including a missing selected host', async ({ page }) => {
  await page.goto('/settings/#general');
  await expect(page.locator('[data-bind="display.theme"]')).toBeVisible();
  await page.evaluate(() => {
    const original = window.fetch;
    window.fetch = (url, options) => {
      if (url === '/api/github/hosts') return Promise.resolve(Response.json({
        supported: true, defaultHost: 'github.com', selected: null,
        hosts: [{ host: 'github.com' }], error: null,
      }));
      if (url === '/api/settings' && options?.method === 'PUT') window.submitted = JSON.parse(options.body);
      return original(url, options);
    };
    const draft = JSON.parse(JSON.stringify(cfg));
    draft.github = { hosts: ['example.ghe.com'] };
    document.getElementById('json').value = JSON.stringify(draft);
    document.getElementById('applyJson').click();
  });
  await expect(page.locator('#githubHosts input')).toHaveCount(2);
  await page.locator('#githubHosts input[value="github.com"]').check();
  await page.locator('#save').click();
  await expect.poll(() => page.evaluate(() => window.submitted?.github)).toEqual({
    hosts: ['github.com', 'example.ghe.com'],
  });
});
