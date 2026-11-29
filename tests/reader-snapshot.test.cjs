const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../src/PersonalRSS.Web/Program.cs'), 'utf8');
const loadFunction = source.slice(source.indexOf('async function load(resetOrder='), source.indexOf('function visibleStateTargets'));
const readerStartup = source.slice(source.indexOf('const readerReady=start()'), source.indexOf('</script>', source.indexOf('const readerReady=start()')));
const selectFunctions = source.slice(source.indexOf('function selectAllFeeds('), source.indexOf('function showWelcome('));
const refreshFunction = source.slice(source.indexOf('let lastFeedRefresh='), source.indexOf('renameForm.onsubmit'));
const bandFunction = source.slice(source.indexOf('async function setBand('), source.indexOf('function setDisplayOptions'));
const topicBusyFunctions = source.slice(source.indexOf('function syncTopicControls('), source.indexOf('async function refreshAfterTopicRescore('));

function reader(allFeeds) {
  const context = vm.createContext({
    allFeeds, feed: { id: 'feed' }, articles: [], requests: 0, renders: 0, counts: 0,
    renderedArticleIds: [], bandSwitchInFlight: false,
    response: [{ id: 'unread' }],
    fetch: async () => { context.requests++; return { ok: true, json: async () => context.response }; },
    refreshFeedState: async () => { context.counts++; },
    prepareDisplayOrder: () => {}, render: () => { context.renders++; }
  });
  vm.runInContext(loadFunction, context);
  return context;
}

test('background rescore keeps session-read cards, their objects and order in All feeds', async () => {
  const page = reader(true);
  page.response = [{ id: 'read-later', isUnread: true }, { id: 'unread', isUnread: true }];
  await page.load(true);
  const snapshot = page.articles;
  snapshot[0].isUnread = false;
  page.response = [{ id: 'new-unread' }, { id: 'unread' }];
  await page.load(false);
  assert.equal(page.articles, snapshot);
  assert.deepEqual(page.articles.map(x => x.id), ['read-later', 'unread']);
  assert.equal(page.renders, 1);
  assert.equal(page.requests, 1);
  assert.equal(page.counts, 1);
});

test('a new All feeds session fetches the latest unread snapshot', async () => {
  const page = reader(true);
  await page.load(true);
  const previous = page.articles;
  page.response = [{ id: 'new-unread' }];
  await page.load(true);
  assert.notEqual(page.articles, previous);
  assert.equal(page.requests, 2);
  assert.equal(page.renders, 2);
});

test('single-feed background reload still updates its articles', async () => {
  const page = reader(false);
  await page.load(false);
  assert.equal(page.requests, 1);
  assert.equal(page.renders, 1);
});

test('a sidebar refresh loads new posts into an empty reader after its initial load', async () => {
  for (const allFeeds of [true, false]) {
    const page = reader(allFeeds);
    let finishStartup;
    let onMessage;
    const parent = {};
    Object.assign(page, {
      start: () => new Promise(resolve => { finishStartup = resolve; }),
      embedded: true, parent, location: { origin: 'http://localhost' },
      addEventListener: (type, listener) => { assert.equal(type, 'message'); onMessage = listener; }
    });
    vm.runInContext(readerStartup, page);
    onMessage({ source: parent, origin: page.location.origin, data: { type: 'personalrss-feeds-refreshed' } });
    assert.equal(page.requests, 0);
    finishStartup();
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(page.articles, page.response);
    assert.equal(page.counts, 1);
    assert.equal(page.renders, 1);
  }
});

test('a sidebar refresh keeps visible cards and skips a pending update if cards appear', async () => {
  const page = reader(true);
  page.renderedArticleIds = ['already-visible'];
  await page.refreshEmptyReader();
  assert.equal(page.requests, 0);
  assert.equal(page.counts, 0);

  page.renderedArticleIds = [];
  let finishRequest;
  const requestStarted = new Promise(started => {
    page.fetch = () => new Promise(resolve => { finishRequest = resolve; started(); });
  });
  const refresh = page.refreshEmptyReader();
  await requestStarted;
  page.articles = [{ id: 'already-visible' }];
  page.renderedArticleIds = ['already-visible'];
  finishRequest({ ok: true, json: async () => page.response });
  await refresh;
  assert.deepEqual(page.articles, [{ id: 'already-visible' }]);
  assert.equal(page.renders, 0);
});

test('switching relevance refreshes the snapshot and resets the posts page to the top', async () => {
  let scrolls = 0;
  let loads = 0;
  const button = () => ({ setAttribute: () => {} });
  const context = vm.createContext({
    bandMode: 'high', viewMode: 'unread', bandHigh: button(), bandMaybe: button(), bandFiltered: button(),
    sessionRead: new Set(['read-during-previous-band']),
    temporarilyVisible: new Set(), readLimit: 25, bandSwitchInFlight: false, localStorage: { setItem: () => {} },
    render: () => {}, load: async () => { loads++; }, setStatus: () => {},
    window: { scrollTo: (x, y) => { scrolls++; assert.equal(x, 0); assert.equal(y, 0); } }
  });
  vm.runInContext(bandFunction, context);
  await context.setBand('maybe');
  assert.equal(scrolls, 1);
  assert.equal(loads, 1);
  assert.equal(context.sessionRead.size, 0);
  await context.setBand('maybe');
  assert.equal(scrolls, 1);
  assert.equal(loads, 1);
});

test('clicking the active feed reloads its posts page', () => {
  let reloads = 0;
  const context = vm.createContext({
    localStorage: { setItem: () => {} }, history: { pushState: () => {} },
    list: { querySelectorAll: () => [] }, welcome: {}, innerWidth: 1000,
    frame: { hidden: false, src: 'http://localhost/preview/example?embedded=1', contentWindow: { location: { reload: () => reloads++ } } },
    encodeURIComponent, setTimeout
  });
  vm.runInContext(selectFunctions, context);
  context.selectFeed({ slug: 'example' }, true);
  assert.equal(reloads, 1);
  context.selectFeed({ slug: 'example' }, false);
  assert.equal(reloads, 1);
  context.frame.src = 'http://localhost/preview/all?embedded=1&all=1';
  context.selectAllFeeds(true);
  assert.equal(reloads, 2);
});

test('explicit feed refresh reloads an active All feeds page', async () => {
  let reloads = 0;
  const feeds = [{ id: 'feed', unreadCount: 1, maybeUnreadCount: 2 }];
  const context = vm.createContext({
    localStorage: { setItem: () => {} }, refreshButton: {}, message: {},
    getFeeds: async () => feeds, renderFeeds: () => {}, refreshFeeds: async () => [{ ok: true }],
    frame: { hidden: false, contentWindow: { location: { reload: () => reloads++ } } },
    selectedSlug: () => '*'
  });
  vm.runInContext(refreshFunction, context);
  await context.loadAndRefresh(true, true);
  assert.equal(reloads, 1);
});

test('returning to a stale visible dashboard refreshes feeds and signals the reader once', async () => {
  let now = 1000;
  let refreshes = 0;
  const messages = [];
  const context = vm.createContext({
    Date: { now: () => now }, document: { hidden: false }, refreshButton: {}, message: {},
    location: { origin: 'http://localhost' },
    getFeeds: async () => [{ unreadCount: 1 }], renderFeeds: () => {},
    refreshFeeds: async () => { refreshes++; return [{ ok: true }]; },
    frame: { hidden: false, contentWindow: { postMessage: (data, origin) => messages.push([data.type, origin]) } }
  });
  vm.runInContext(refreshFunction, context);
  await context.loadAndRefresh();
  now += 14 * 60 * 1000;
  context.refreshOnReturn();
  now += 60 * 1000;
  context.document.hidden = true;
  context.refreshOnReturn();
  assert.equal(refreshes, 1);
  context.document.hidden = false;
  context.refreshOnReturn();
  context.refreshOnReturn();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(refreshes, 2);
  assert.deepEqual(messages, [
    ['personalrss-feeds-refreshed', 'http://localhost'],
    ['personalrss-feeds-refreshed', 'http://localhost']
  ]);
});

test('topic recalculation clearly disables and restores both topic editors', () => {
  const preferredControls = [{}, {}, {}], avoidedControls = [{}, {}];
  const detail = controls => ({
    attributes: {}, querySelectorAll: () => controls,
    setAttribute(name, value) { this.attributes[name] = value; }
  });
  const context = vm.createContext({
    topicRescoreBusy: false,
    preferredTopicDetails: detail(preferredControls), avoidedTopicDetails: detail(avoidedControls),
    topicRescoreStatus: { hidden: true, classList: { toggle: () => {} } },
    topicRescoreSpinner: { hidden: true }, topicRescoreText: {}, topicRescoreRetry: { hidden: true }
  });
  vm.runInContext(topicBusyFunctions, context);

  context.setTopicRescoreState(true, 'Recalculating relevance…');
  assert.ok([...preferredControls, ...avoidedControls].every(control => control.disabled));
  assert.equal(context.preferredTopicDetails.attributes['aria-busy'], 'true');
  assert.equal(context.avoidedTopicDetails.attributes['aria-busy'], 'true');
  assert.equal(context.topicRescoreStatus.hidden, false);
  assert.equal(context.topicRescoreSpinner.hidden, false);

  context.setTopicRescoreState(false, 'Relevance is up to date.');
  assert.ok([...preferredControls, ...avoidedControls].every(control => !control.disabled));
  assert.equal(context.preferredTopicDetails.attributes['aria-busy'], 'false');
  assert.equal(context.topicRescoreSpinner.hidden, true);
});

test('topic mutations queue background rescoring instead of awaiting the full rescore', () => {
  const topicEndpoints = source.slice(
    source.indexOf('api.MapPost("/preferences/avoided-topics"'),
    source.indexOf('api.MapPost("/articles/{id:guid}/feedback"'));
  assert.match(topicEndpoints, /rescoring\.Request\(\)/);
  assert.doesNotMatch(topicEndpoints, /RescoreAsync/);
});
