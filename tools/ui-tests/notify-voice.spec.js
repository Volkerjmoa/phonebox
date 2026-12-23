const { test, expect } = require('@playwright/test');

// Spoken notifications (notify-voice.js): a voice clip from the computer ("audio"), the phone's own text-to-speech
// ("speak"), one voice at a time, and silence where a voice would be wrong. Web Audio, the clip requests and the app's
// text-to-speech are faked, so the tests see what would have been heard.
const A = 'a'.repeat(32), B = 'b'.repeat(32);

async function load(page, { night = { enabled: false }, app = true, widget = null } = {}) {
  await page.addInitScript(({ night: n, app: inApp, widget: w }) => {
    window.__voice = []; // what was heard, in order
    if (inApp) {
      window.Android = {
        speakHaVoice: (key, text, lang) => { window.__voice.push(`say ${text}|${lang}`); return true; },
        stopHaVoice: () => { window.__voice.push('hush'); },
        canListen: () => true,
        listen: () => { window.__voice.push('listen'); return 7; },
        stopListening() {}, cancelListening() {},
      };
    }
    const param = { setValueAtTime() {}, linearRampToValueAtTime() {}, exponentialRampToValueAtTime() {} };
    window.AudioContext = class {
      constructor() { this.currentTime = 0; this.state = 'running'; this.destination = {}; }
      resume() { this.state = 'running'; return Promise.resolve(); }
      suspend() { this.state = 'suspended'; return Promise.resolve(); }
      createGain() { return { connect() {}, gain: { ...param } }; }
      createOscillator() { return { connect() {}, frequency: { ...param }, start() {}, stop() {} }; }
      decodeAudioData(data) { return Promise.resolve({ duration: 3, name: new TextDecoder().decode(data) }); }
      createBufferSource() {
        return { connect() {}, start() { window.__voice.push('play ' + this.buffer.name); }, stop() { window.__voice.push('stop ' + this.buffer.name); } };
      }
    };
    const config = JSON.stringify({ night: n, rules: [], shortcuts: [], display: {}, pages: [{ id: 'p', title: 'P', widgets: w ? [w] : [] }] });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  }, { night, app, widget });
  await page.goto('/panel/');
  await page.evaluate(async () => {
    await import('/panel/main.js');
    // each clip answers when the test says so
    window.__clips = {};
    const real = window.fetch;
    window.fetch = (url, init) => {
      const id = /\/api\/voice\/(\w+)$/.exec(String(url))?.[1];
      if (!id) return real(url, init);
      return new Promise((answer) => { window.__clips[id] = (status) => answer(new Response(status === 200 ? id[0] : '', { status })); });
    };
  });
}
// straight to the panel's event handler: the demo hands events over with its next poll, and a paused panel doesn't poll
const notify = (page, extra) => page.evaluate(async (x) => {
  (await import('/panel/main.js')).handleEvent({ kind: 'notify', data: { title: 'Build', text: 'done', ...x } });
}, extra);
const asked = (page, id) => expect.poll(() => page.evaluate((i) => i in window.__clips, id)).toBe(true);
const answer = (page, id, status = 200) => page.evaluate(([i, s]) => window.__clips[i](s), [id, status]);
const heard = (page) => page.evaluate(() => window.__voice);
const settled = async (page) => { await page.waitForTimeout(150); return heard(page); };

test('a plain notification says nothing', async ({ page }) => {
  await load(page);
  await notify(page, {});
  await expect(page.locator('#toast')).toContainText('done');
  expect(await settled(page)).toEqual([]);
});

for (const [name, extra, said] of [
  ['true reads the text', { speak: true, lang: 'tr-TR' }, ['say done|tr-TR']],
  ['true reads the title of a notification without a text', { speak: true, text: '' }, ['say Build|']],
  ['a string reads other words than the toast shows', { speak: ' The build is done ' }, ['say The build is done|']],
  ['anything else is ignored', { speak: { a: 1 }, audio: '../config' }, []],
]) test(`speak: ${name}`, async ({ page }) => {
  await load(page);
  await notify(page, extra);
  await expect(page.locator('#toast')).toContainText('Build');
  expect(await settled(page)).toEqual(said);
});

test('a clip plays instead of the phone\'s voice', async ({ page }) => {
  await load(page);
  await notify(page, { audio: A, speak: true });
  await asked(page, A);
  await answer(page, A);
  expect(await settled(page)).toEqual(['play a']);
});

test('a clip that is gone falls back to the phone\'s voice, or to the toast alone without "speak"', async ({ page }) => {
  await load(page);
  await notify(page, { audio: A, speak: true });
  await asked(page, A);
  await answer(page, A, 404);
  await expect.poll(() => heard(page)).toEqual(['say done|']);
  await page.evaluate(() => { window.__voice = []; });
  await notify(page, { audio: B });
  await asked(page, B);
  await answer(page, B, 404);
  expect(await settled(page)).toEqual(['hush']); // the older voice ended when the new notification came
});

test('a newer notification replaces the voice, also when the older clip arrives last', async ({ page }) => {
  await load(page);
  await notify(page, { audio: A, speak: true });
  await asked(page, A);
  await notify(page, { audio: B, speak: true });
  await asked(page, B);
  await answer(page, B);
  await expect.poll(() => heard(page)).toEqual(['play b']);
  await answer(page, A);
  expect(await settled(page)).toEqual(['play b']);
  await notify(page, { speak: 'third' });
  expect(await settled(page)).toEqual(['play b', 'stop b', 'say third|']);
});

test('stopSpeaking ends a playing clip and one still loading', async ({ page }) => {
  await load(page);
  await notify(page, { audio: A });
  await asked(page, A);
  await answer(page, A);
  await expect.poll(() => heard(page)).toEqual(['play a']);
  await notify(page, { stopSpeaking: true });
  expect(await settled(page)).toEqual(['play a', 'stop a']);
  await notify(page, { audio: B, speak: true });
  await asked(page, B);
  await notify(page, { stopSpeaking: true });
  await answer(page, B);
  expect(await settled(page)).toEqual(['play a', 'stop a']);
});

test('the night screen stays silent, also when the notification wakes it', async ({ page }) => {
  await page.clock.install({ time: new Date(2026, 0, 1, 12, 0, 0).getTime() });
  await load(page, { night: { enabled: true, start: '11:00', end: '13:00' } });
  await expect(page.locator('body')).toHaveClass(/night/);
  await notify(page, { speak: true, wake: true });
  await expect(page.locator('body')).not.toHaveClass(/night/);
  expect(await heard(page)).toEqual([]);
});

test('a paused panel starts no voice, and pausing ends the one playing', async ({ page }) => {
  await load(page);
  await notify(page, { audio: A });
  await asked(page, A);
  await answer(page, A);
  await expect.poll(() => heard(page)).toEqual(['play a']);
  await page.evaluate(() => window.onAppPause(true));
  expect(await heard(page)).toEqual(['play a', 'stop a']);
  await notify(page, { speak: true });
  expect(await settled(page)).toEqual(['play a', 'stop a']);
});

test('nothing is spoken while a microphone is open', async ({ page }) => {
  await load(page);
  await page.evaluate(async () => (await import('/panel/widgets/dictation-session.js')).dictationSessions.set(7, () => {}));
  await notify(page, { speak: true });
  expect(await settled(page)).toEqual([]);
  await page.evaluate(async () => (await import('/panel/widgets/dictation-session.js')).dictationSessions.clear());
  await notify(page, { speak: true });
  expect(await settled(page)).toEqual(['say done|']);
});

test('opening a microphone ends the voice', async ({ page }) => {
  await load(page, { widget: { id: 'd', type: 'dictate', x: 0, y: 0, w: 6, h: 4, options: { control: true } } });
  await notify(page, { audio: A });
  await asked(page, A);
  await answer(page, A);
  await expect.poll(() => heard(page)).toEqual(['play a']);
  await page.locator('.w-dictate button').first().click();
  expect(await heard(page)).toEqual(['play a', 'stop a', 'listen']);
});

test('a browser panel plays clips and has no phone voice to fall back on', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  await load(page, { app: false });
  await notify(page, { speak: true });
  await notify(page, { audio: A, speak: true });
  await asked(page, A);
  await answer(page, A);
  expect(await settled(page)).toEqual(['play a']);
  expect(errors).toEqual([]);
});
