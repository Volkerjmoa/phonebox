const { test, expect } = require('@playwright/test');

// The panel's feed proxy is the only route a phone without internet of its own has to Open-Meteo, Hacker News, the
// exchange rates and the crypto prices. Two things made it useless on iOS:
//   1. the retry reused the caller's AbortController, which had already fired — the very case the proxy exists for
//      (a direct attempt that hit its 8 s deadline) aborted the retry before it left the page;
//   2. the iOS shell had no deadline header, so the agent's own answer could arrive after the phone gave up.
test('safeFetch falls back to the feed proxy after the direct attempt aborts', async ({ page }) => {
  await page.goto('/panel/');
  const result = await page.evaluate(async () => {
    const { safeFetch } = await import('/panel/main.js');
    const original = window.fetch;
    const calls = [];
    window.fetch = (input, init) => {
      const url = typeof input === 'string' ? input : input.url;
      // record what the call carried, not the signal object: an AbortSignal does not survive serialisation
      calls.push({ url, aborted: init?.signal?.aborted ?? null, hasSignal: !!init?.signal, timeout: init?.headers?.['X-PhoneBox-Timeout'] });
      if (!url.includes('/agent/api/proxy')) {
        // the direct attempt: refuse like a phone that cannot reach Open-Meteo
        return Promise.reject(new TypeError('Load failed'));
      }
      return Promise.resolve(Response.json({ current: { temperature_2m: 1 } }));
    };
    const ctl = new AbortController();
    ctl.abort(); // the caller's deadline already fired, as loadWeather's 8 s cap does
    let payload = null, failed = null;
    try {
      const r = await safeFetch('https://api.open-meteo.com/v1/forecast?latitude=1&longitude=2', { signal: ctl.signal });
      payload = await r.json();
    } catch (e) { failed = String(e && e.message); }
    window.fetch = original;
    return { calls, payload, failed };
  });
  expect(result.failed, 'the proxy retry must not inherit the aborted signal').toBe(null);
  expect(result.payload).toEqual({ current: { temperature_2m: 1 } });
  expect(result.calls).toHaveLength(2);
  expect(result.calls[1].url).toContain('/agent/api/proxy?url=' + encodeURIComponent('https://api.open-meteo.com/v1/forecast?latitude=1&longitude=2'));
  // the retry brings its own controller, so it can still be cancelled
  expect(result.calls[1].hasSignal).toBe(true);
  expect(result.calls[1].aborted).toBe(false);
  expect(result.calls[1].timeout).toBe('20000');
});

test('safeFetch does not proxy a url the agent would refuse, and keeps non-HTTPS out', async ({ page }) => {
  await page.goto('/panel/');
  const result = await page.evaluate(async () => {
    const { safeFetch } = await import('/panel/main.js');
    const original = window.fetch;
    const seen = [];
    window.fetch = (input) => {
      seen.push(typeof input === 'string' ? input : input.url);
      return Promise.reject(new TypeError('offline'));
    };
    const out = {};
    for (const url of ['http://insecure.invalid/x', 'data:text/plain,hi']) {
      try { await safeFetch(url); out[url] = 'resolved'; } catch (e) { out[url] = 'threw'; }
    }
    window.fetch = original;
    return { seen, out };
  });
  expect(result.out).toEqual({ 'http://insecure.invalid/x': 'threw', 'data:text/plain,hi': 'threw' });
  expect(result.seen.every((u) => !u.includes('/agent/api/proxy'))).toBe(true);
});

test('a weather place without coordinates asks for nothing instead of latitude=undefined', async ({ page }) => {
  await page.goto('/panel/');
  const result = await page.evaluate(async () => {
    const mod = await import('/panel/main.js');
    const original = window.fetch;
    const asked = [];
    window.fetch = (input) => {
      asked.push(typeof input === 'string' ? input : input.url);
      return Promise.resolve(Response.json({ current: {}, daily: {} }));
    };
    // the widget must be mounted for loadWeather to consider a request at all; call it with the place broken
    mod.cfg.weather = { ...mod.cfg.weather, city: 'Nowhere', lat: NaN, lon: NaN };
    await mod.loadWeather(true);
    const after = mod.D.weather;
    window.fetch = original;
    return { asked, after };
  });
  expect(result.asked.filter((u) => u.includes('open-meteo'))).toHaveLength(0);
  expect(result.after).toBe(false);
});
