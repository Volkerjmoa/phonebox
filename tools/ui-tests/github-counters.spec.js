const { test, expect } = require('@playwright/test');

// The GitHub widget counters are controlled by options on the existing GitHub widget.
// With all counter options off and layout = lists (default), the widget shows today's card unchanged.
// The demo's work feed carries counters data when options are enabled.
const PAGES = (options, h = 8) => [{ id: 'gh', title: 'GitHub', icon: '', enabled: true,
  widgets: [{ id: 'g', type: 'github', x: 0, y: 0, w: 12, h, options }] }];

async function open(page, options, { h = 8, language } = {}) {
  // Capture console errors
  page.on('console', msg => {
    if (msg.type() === 'error') {
      console.log('Console error:', msg.text());
    }
  });
  await page.goto('/panel/');
  await page.evaluate(({ pages, language }) => {
    const cfg = JSON.parse(localStorage.getItem('pb-demo-config') || 'null') || {};
    const display = { ...(cfg.display || {}), ...(language ? { language } : {}) };
    localStorage.setItem('pb-demo-config', JSON.stringify({ ...cfg, display, pages, rules: [], shortcuts: cfg.shortcuts || [] }));
  }, { pages: PAGES(options, h), language });
  await page.reload();
  // Wait for the widget to be visible - check for either PR rows or counter row
  const layout = options?.layout || 'lists';
  const hasCounters = options?.countToReview === true || options?.countMyPrs === true || options?.countNeedsMe === true || options?.countCiFailed === true || options?.countMentions === true;
  if (layout === 'counters' && hasCounters) {
    // When layout is counters, wait for counter row
    await expect(page.locator('.w-github .gh-counters')).toBeVisible();
  } else {
    // Otherwise wait for PR rows
    await expect(page.locator('.w-github .gh-pr .rp').first()).toBeVisible();
  }
}

// Helper to check if counter row is visible
function counterRow(page) {
  return page.locator('.w-github .gh-counters');
}

// Helper to get counter values
function toReviewCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: 'To review' });
}

function myPrsCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /My PRs|PR'larım/ });
}

function needsMeCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /Needs me|Beni gerektiren/ });
}

function ciFailedCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /CI failed|CI başarısız/ });
}

function mentionsCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /Mentions|Bahsetmeler/ });
}

// Helper to check list sections
function reviewRequestsSection(page) {
  return page.locator('.w-github .gh-sec', { hasText: 'Review requests' });
}

function myPullRequestsSection(page) {
  return page.locator('.w-github .gh-sec', { hasText: 'My pull requests' });
}

test('with all counter options off, counter row is hidden and today card is shown', async ({ page }) => {
  await open(page, {});
  // Counter row should exist but be hidden
  await expect(counterRow(page)).not.toBeVisible();
  // Should show the default lists layout
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('with countToReview on, the To review counter shows me / team values', async ({ page }) => {
  await open(page, { countToReview: true });
  await expect(counterRow(page)).toBeVisible();
  const tr = toReviewCounter(page);
  await expect(tr).toBeVisible();
  await expect(tr.locator('.gh-c-value')).toHaveText('3 me / 2 team');
});

test('with countToReview on and unavailable, shows unavailable', async ({ page }) => {
  // Use addInitScript with polling to catch demo.js's fetch override
  await page.addInitScript(function() {
    function wrapDemoFetch() {
      var f = window.fetch;
      if (!f || f.__gh_unav_wrapped) return;
      
      // Check if this is demo's fetch (has handle function reference)
      var fStr = f.toString();
      if (fStr.includes('handle(') || fStr.includes('/api/')) {
        var orig = f;
        window.fetch = function(input, init) {
          var u = typeof input === 'string' ? input : (input.url || String(input));
          if (String(u).includes('/api/work')) {
            var resp = orig.call(this, input, init);
            // For demo's internal responses, we need to transform the promise
            return resp.then(function(r) {
              return r.json().then(function(data) {
                if (data.github && data.github.counters && data.github.counters.toReview) {
                  data.github.counters.toReview = { 
                    me: data.github.counters.toReview.me, 
                    team: data.github.counters.toReview.team, 
                    available: false 
                  };
                }
                return new Response(JSON.stringify(data), {
                  status: r.status,
                  statusText: r.statusText,
                  headers: r.headers
                });
              });
            });
          }
          return orig.call(this, input, init);
        };
        window.fetch.__gh_unav_wrapped = true;
      }
    }
    
    // Poll to catch when demo.js sets up fetch
    setInterval(wrapDemoFetch, 10);
    // Also try immediately
    wrapDemoFetch();
  });
  
  await open(page, { countToReview: true });
  await expect(counterRow(page)).toBeVisible();
  const tr = toReviewCounter(page);
  await expect(tr).toBeVisible();
  // Should show the unavailable translation, not "0" and not the me/team format
  await expect(tr.locator('.gh-c-value')).toHaveText(/unavailable/);
});

test('with countMyPrs on, My PRs counter shows the count', async ({ page }) => {
  await open(page, { countMyPrs: true });
  await expect(counterRow(page)).toBeVisible();
  const mp = myPrsCounter(page);
  await expect(mp).toBeVisible();
  await expect(mp.locator('.gh-c-value')).toHaveText('4');
});

test('with countNeedsMe on, Needs me counter shows the sum', async ({ page }) => {
  await open(page, { countNeedsMe: true });
  await expect(counterRow(page)).toBeVisible();
  const nm = needsMeCounter(page);
  await expect(nm).toBeVisible();
  // changesRequested: 1 + unansweredThreads: 1 = 2
  await expect(nm.locator('.gh-c-value')).toHaveText('2');
});

test('with countCiFailed on, CI failed counter shows the count', async ({ page }) => {
  await open(page, { countCiFailed: true });
  await expect(counterRow(page)).toBeVisible();
  const cf = ciFailedCounter(page);
  await expect(cf).toBeVisible();
  await expect(cf.locator('.gh-c-value')).toHaveText('1');
});

test('with countMentions on, Mentions counter shows the count', async ({ page }) => {
  await open(page, { countMentions: true });
  await expect(counterRow(page)).toBeVisible();
  const mt = mentionsCounter(page);
  await expect(mt).toBeVisible();
  await expect(mt.locator('.gh-c-value')).toHaveText('2');
});

test('with all counters on, all counter elements are visible', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await expect(counterRow(page)).toBeVisible();
  await expect(toReviewCounter(page)).toBeVisible();
  await expect(myPrsCounter(page)).toBeVisible();
  await expect(needsMeCounter(page)).toBeVisible();
  await expect(ciFailedCounter(page)).toBeVisible();
  await expect(mentionsCounter(page)).toBeVisible();
});

test('layout counters: only counters shown, no lists', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'counters' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).not.toBeVisible();
  await expect(myPullRequestsSection(page)).not.toBeVisible();
});

test('layout counters falls back to lists when no counter options are on', async ({ page }) => {
  await open(page, { layout: 'counters' });
  // With no counter options on, it should fall back to lists
  await expect(counterRow(page)).not.toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('layout counters+lists: both counters and lists shown', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'counters+lists' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('layout lists (default): counters shown when enabled, lists always shown', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'lists' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('counters speak the panel language (Turkish)', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true }, { language: 'tr' });
  await expect(counterRow(page)).toBeVisible();
  // Check that the counter labels are in Turkish
  const trCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'İncelemek için' });
  await expect(trCounter).toBeVisible();
  const mpCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'PR' });
  await expect(mpCounter).toBeVisible();
  const nmCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'Beni gerektiren' });
  await expect(nmCounter).toBeVisible();
  const cfCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'CI başarısız' });
  await expect(cfCounter).toBeVisible();
  const mtCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'Bahsetmeler' });
  await expect(mtCounter).toBeVisible();
});

test('short widget (h=3) with counters still shows compact counter row', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true }, { h: 3 });
  await expect(counterRow(page)).toBeVisible();
});

test('counters+lists with h=3 ensures lists have at least 1 row each', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, layout: 'counters+lists' }, { h: 3 });
  await expect(counterRow(page)).toBeVisible();
  // Lists should still have at least 1 row each if space remains
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('PR list rows are rendered when counters are shown', async ({ page }) => {
  await open(page, { countToReview: true, layout: 'lists' });
  // PR rows should still be rendered
  const prRow = page.locator('.w-github .gh-pr', { hasText: 'api#409' });
  await expect(prRow).toBeVisible();
});

test('counters themselves are not tappable', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true });
  const counter = toReviewCounter(page);
  // Counters should not have link class or click handlers
  await expect(counter).not.toHaveClass(/link/);
});
