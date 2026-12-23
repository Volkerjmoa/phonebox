const { test, expect } = require('@playwright/test');

async function show(page, view) {
  await page.goto('/panel/');
  await page.evaluate(view => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      pages: [{ id: 'one', title: 'One', widgets: [{ id: 'tb', type: 'trello', x: 0, y: 0, w: 6, h: 5,
        options: { source: 'todo', view, open: true, boards: 'ignored', noDue: false } }] }],
    }));
  }, view);
  await page.reload();
  return page.locator('.w-trello');
}

test('a Microsoft board shows local due days, ignores Trello options and cannot open cards', async ({ page }) => {
  const box = await show(page, 'all');
  const rows = box.locator('.tb-row');
  await expect(rows).toHaveCount(4);
  await expect(rows.nth(0)).toHaveClass(/tb-overdue/);
  await expect(rows.nth(1)).toHaveClass(/tb-today/);
  await expect(rows.nth(1).locator('.tb-name')).toHaveText('★ Plan the weekend');
  await expect(rows.nth(1).locator('.tb-where')).toHaveText('Tasks');
  await expect(rows.nth(3)).toHaveClass(/tb-none/);
  await expect(box.locator('button, input')).toHaveCount(0);
});

for (const [view, count] of [['today', 1], ['important', 1], ['planned', 3], ['completed', 1]]) {
  test('Microsoft Task board view ' + view, async ({ page }) => {
    const board = await show(page, view);
    await expect(board.locator('.tb-row')).toHaveCount(count);
    await expect(board.locator('.tb-done')).toHaveCount(view === 'completed' ? 1 : 0);
  });
}

test('Microsoft reads wait for the board to come on screen', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en', homePage: 'one' },
      pages: [
        { id: 'one', title: 'One', widgets: [{ id: 'a', type: 'clock', x: 0, y: 0, w: 4, h: 2 }] },
        { id: 'two', title: 'Two', widgets: [{ id: 'b', type: 'trello', x: 0, y: 0, w: 5, h: 4, options: { source: 'todo', view: 'today' } }] },
      ],
    }));
  });
  await page.reload();
  await expect(page.locator('.w-clock').first()).toBeInViewport();
  await expect(page.locator('.w-trello')).not.toBeInViewport();
  await page.waitForTimeout(1300);
  await expect(page.locator('.w-trello .tb-row')).toHaveCount(0);
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('.w-trello .w-title')).toContainText('Due today');
  await expect(page.locator('.w-trello .tb-row')).toHaveCount(1);
});

test('desktop device sign-in shows only the short code and clears it after authorization', async ({ page }) => {
  await page.goto('/settings/');
  await expect(page.locator('#todoConnect')).toBeEnabled();
  await page.evaluate(() => {
    const previous = window.fetch;
    window.fetch = async (url, init) => {
      if (!String(url).includes('/api/todo-account/')) return previous(url, init);
      const result = String(url).includes('/connect?') ? { userCode: 'DEMO', interval: 1, attempt: 'test' }
        : { connected: String(url).includes('/poll?attempt=test') };
      return new Response(JSON.stringify(result), { headers: { 'content-type': 'application/json' } });
    };
    document.getElementById('todoConnect').click();
  });
  await expect(page.locator('#todoCode strong')).toHaveText('DEMO');
  await expect(page.locator('#todoStatus')).toHaveText('Connected');
  await expect(page.locator('#todoCode strong')).toBeEmpty();
  await page.locator('#todoDisconnect').evaluate(b => b.click());
  await expect(page.locator('#todoStatus')).toHaveText('Disconnected');
});
