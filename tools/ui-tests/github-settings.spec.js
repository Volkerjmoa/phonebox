const { test, expect } = require('@playwright/test');

for (const [scenario, selected, expected] of [
  ['implicit', null, ['github.com']],
  ['unavailable', ['github.example.com'], []],
  ['mixed-case import', ['Example.GHE.com', 'github.example.com'], ['example.ghe.com']],
  ['failed', ['github.example.com'], ['github.example.com']],
  ['pending', ['github.example.com'], ['github.example.com']],
]) {
  test(`ordinary Settings save with ${scenario} GitHub selection`, async ({ page }) => {
    await page.goto('/settings/#general');
    await expect(page.locator('[data-bind="display.theme"]')).toBeVisible();
    await page.evaluate(({ scenario, selected }) => {
      const original = window.fetch;
      window.fetch = (url, options) => {
        if (url === '/api/github/hosts') {
          if (scenario === 'pending') return new Promise(() => {});
          return Promise.resolve(Response.json({ supported: true, defaultHost: 'github.com', selected,
            hosts: [{ host: 'github.com' }, { host: 'example.ghe.com' }],
            error: scenario === 'failed' ? 'Could not list GitHub hosts.' : null }));
        }
        if (url === '/api/settings' && options?.method === 'PUT') window.submitted = JSON.parse(options.body);
        return original(url, options);
      };
      const draft = JSON.parse(JSON.stringify(cfg));
      draft.github = { hosts: selected };
      draft.display.theme = draft.display.theme === 'warm' ? 'graphite' : 'warm';
      document.getElementById('json').value = JSON.stringify(draft);
      document.getElementById('applyJson').click();
    }, { scenario, selected });
    if (scenario === 'failed') await expect(page.locator('#githubHostsError')).toHaveJSProperty('hidden', false);
    else if (scenario !== 'pending') {
      await expect(page.locator('#githubHosts input')).toHaveCount(2);
      expect(await page.locator('#githubHosts input:checked').evaluateAll(inputs => inputs.map(i => i.value))).toEqual(expected);
    }
    await page.locator('#save').click();
    await expect.poll(() => page.evaluate(() => window.submitted?.github?.hosts)).toEqual(expected);
  });
}
