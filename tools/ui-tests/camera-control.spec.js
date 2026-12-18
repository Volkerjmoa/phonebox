const { test, expect } = require('@playwright/test');

// The Camera widget as this computer's mouse and keyboard: the enlarged picture of the screen with its bar, taps and
// gestures sent through the app's bridge (faked here), the clipboard both ways, pinch zoom and two-finger scrolling.
const SCREEN = { id: 'screen00001', kind: 'desktop', name: '', url: '', transport: 'tcp', fps: 5 };

async function control(page, { width = 780, height = 360 } = {}) {
  await page.setViewportSize({ width, height });
  await page.addInitScript(() => {
    window.__pad = [];
    window.__copied = null;
    window.__pasted = [];
    window.Android = {
      trackpad: (key, type, dx, dy, delta) => { window.__pad.push({ type, dx, dy, delta }); },
      clipboardText: () => 'from the phone',
      setClipboardText: (key, text) => { window.__copied = text; return true; },
      haptic() {},
    };
    const wrap = () => {
      const f = window.fetch;
      if (!f || f.__ctl) return;
      const g = (input, init) => {
        const url = typeof input === 'string' ? input : input.url;
        if (url.includes('/dictate/clipboard') && init?.method === 'POST') window.__pasted.push(JSON.parse(init.body).text);
        return f(input, init);
      };
      g.__ctl = true;
      window.fetch = g;
    };
    setInterval(wrap, 10);
  });
  await page.goto('/panel/style.css');
  await page.evaluate((screen) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
      cameras: { ffmpeg: '', desktop: true, sources: [screen] },
      pages: [{ id: 'cams', title: 'Cams', enabled: true, widgets: [{ id: 'cam', type: 'camera', x: 0, y: 0, w: 6, h: 4,
        options: { camera: screen.id, control: true } }] }] }));
  }, SCREEN);
  await page.goto('/panel/');
  await page.locator('.w.cam-tap').click();
  const view = page.locator('.cam-big.cam-ctl');
  await expect(view).toBeVisible();
  // a picture of the screen to aim at
  await expect.poll(() => view.evaluate((v) => [...v.querySelectorAll('img.cam-img')].some((i) => i.naturalWidth > 0))).toBe(true);
  return view;
}

// one finger or two on the picture, as the pointer events a touch screen sends
async function touch(view, steps) {
  await view.evaluate(async (v, steps) => {
    const r = v.getBoundingClientRect();
    for (const [type, id, x, y] of steps) {
      v.dispatchEvent(new PointerEvent(type, { pointerId: id, pointerType: 'touch', isPrimary: id === 1, bubbles: true,
        clientX: r.left + x, clientY: r.top + y }));
      await new Promise((done) => requestAnimationFrame(done));
    }
  }, steps);
}

test('a tap on the picture moves the pointer there and clicks', async ({ page }) => {
  const view = await control(page);
  await touch(view, [['pointerdown', 1, 390, 150], ['pointerup', 1, 390, 150]]);
  const pad = await page.evaluate(() => window.__pad);
  const to = pad.find((m) => m.type === 'moveto');
  expect(to.dx).toBeGreaterThan(0.3);
  expect(to.dx).toBeLessThan(0.7);
  expect(pad.at(-1).type).toBe('click');
});

test('on a phone held upright the bar keeps its icons and stays on the screen', async ({ page }) => {
  const view = await control(page, { width: 360, height: 740 });
  const bar = view.locator('.cam-bar');
  const box = await bar.boundingBox();
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(360);
  await expect(bar.locator('.cam-btn > span').first()).toBeHidden();
  await expect(bar.getByRole('button', { name: 'Clipboard' })).toBeVisible();
});

test('the clipboard: the phone\'s text is pasted on the computer, the computer\'s copied to the phone', async ({ page }) => {
  const view = await control(page);
  await view.getByRole('button', { name: 'Clipboard' }).click();
  await expect(view).toHaveClass(/cam-clip-open/);
  await view.getByRole('button', { name: 'Paste on the computer' }).click();
  await expect.poll(() => page.evaluate(() => window.__pasted)).toEqual(['from the phone']);
  await view.getByRole('button', { name: 'Copy from the computer' }).click();
  await expect.poll(() => page.evaluate(() => window.__copied)).toBe('Copied on the demo computer');
  // the keyboard's row and the clipboard's take turns
  await view.getByRole('button', { name: 'Keyboard' }).click();
  await expect(view).not.toHaveClass(/cam-clip-open/);
  await expect(view).toHaveClass(/cam-keys-open/);
});

test('two fingers spread zoom the picture, and Fit puts it back', async ({ page }) => {
  const view = await control(page);
  const fit = view.getByRole('button', { name: 'Fit' });
  await expect(fit).toBeHidden();
  await touch(view, [['pointerdown', 1, 300, 150], ['pointerdown', 2, 400, 150],
    ['pointermove', 2, 450, 150], ['pointermove', 2, 520, 150], ['pointermove', 1, 260, 150],
    ['pointerup', 2, 520, 150], ['pointerup', 1, 260, 150]]);
  const scale = () => view.locator('img.cam-img').first().evaluate((i) => new DOMMatrix(getComputedStyle(i).transform).a);
  expect(await scale()).toBeGreaterThan(1.5);
  await expect(fit).toBeVisible();
  // zooming is not scrolling, and no click either
  expect((await page.evaluate(() => window.__pad)).filter((m) => m.type !== 'moveto')).toEqual([]);
  await fit.click();
  expect(await scale()).toBe(1);
  await expect(fit).toBeHidden();
});

test('two fingers moving together scroll the computer\'s page smoothly, and keep going after a flick', async ({ page }) => {
  const view = await control(page);
  const steps = [['pointerdown', 1, 300, 80], ['pointerdown', 2, 400, 80]];
  for (let y = 90; y <= 200; y += 10) steps.push(['pointermove', 1, 300, y], ['pointermove', 2, 400, y]);
  steps.push(['pointerup', 1, 300, 200]);
  await touch(view, steps);
  const during = (await page.evaluate(() => window.__pad)).filter((m) => m.type === 'scroll');
  // fingers down: the wheel up (positive), a notch (120) for every 30 pixels, in steps smaller than a notch
  expect(during.reduce((sum, m) => sum + m.delta, 0)).toBeGreaterThan(300);
  expect(Math.max(...during.map((m) => m.delta))).toBeLessThan(120);
  await touch(view, [['pointerup', 2, 400, 200]]);
  await expect.poll(async () => (await page.evaluate(() => window.__pad)).filter((m) => m.type === 'scroll').length)
    .toBeGreaterThan(during.length);
  expect((await page.evaluate(() => window.__pad)).some((m) => m.type === 'hscroll' || m.type === 'click' || m.type === 'rightClick')).toBe(false);
});
