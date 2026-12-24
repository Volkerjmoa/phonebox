const { test, expect } = require('@playwright/test');

// The "window in front has a title" and "a website is open in front" conditions in Settings > Rules (#943).
test('the title and the website are two conditions of their own, and either can be enough', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(async () => {
    localStorage.clear();
    const config = await (await fetch('/api/settings')).json();
    config.display.language = 'en';
    config.rules = [{ id: 'nas', name: 'NAS', enabled: true, when: 'any', then: 'notify', whileActive: false,
      conditions: [{ when: 'title-in-front', match: 'Tower' }, { when: 'idle', value: 5 }] }];
    localStorage.setItem('pb-demo-config', JSON.stringify(config));
  });
  await page.goto('/settings/#rules');
  const card = page.locator('#ruleList > .rule').first();
  const line = card.locator('.rgroup > .line').nth(1);
  await line.locator('select').selectOption('url-in-front');
  const address = card.locator('.rgroup > .line').nth(1).locator('input.match, input[type="text"]').first();
  await expect(address).toHaveAttribute('placeholder', 'address, e.g. 192.168.1.50|github.com/pulls');
  await address.fill('192.168.1.50');
  await expect(card.locator(':scope > .rsentence')).toHaveText(
    'When the window in front has a title (matching Tower) or a website is open in front (matching 192.168.1.50), show a notification.');
});
