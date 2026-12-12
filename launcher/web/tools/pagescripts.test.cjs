// Runs PageScripts.HideScrollbars (read from the C# file, so there is one copy) against a fake document, because
// the C# test can only read its text. In Chromium a document-created script sees documentElement and head both null.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', '..', 'src', 'TvLauncher', 'Apps', 'PageScripts.cs'), 'utf8');
const script = (() => {
  const m = source.match(/HideScrollbars = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'HideScrollbars raw string found in PageScripts.cs');
  return m[1];
})();

// A document that starts without a root element, like a document-created script sees it.
function fakeDocument(withRoot) {
  const doc = {
    documentElement: withRoot ? { children: [], appendChild(n) { this.children.push(n); } } : null,
    head: null,
    created: 0,
    createElement(tag) { doc.created++; return { tag, textContent: '' }; }
  };
  const observers = [];
  class FakeObserver {
    constructor(cb) { this.cb = cb; this.disconnected = false; this.target = null; this.options = null; observers.push(this); }
    observe(target, options) { this.target = target; this.options = options; }
    disconnect() { this.disconnected = true; }
  }
  const warnings = [];
  const ctx = vm.createContext({ document: doc, MutationObserver: FakeObserver, console: { warn: (...a) => warnings.push(a) } });
  return { doc, observers, warnings, run: () => vm.runInContext(script, ctx, { filename: 'HideScrollbars' }) };
}

test('scrollbars: no root element yet, the style waits for it and is added once', () => {
  const f = fakeDocument(false);
  f.run();
  assert.equal(f.doc.created, 0, 'nothing is created before the root element exists');
  assert.equal(f.observers.length, 1);
  assert.equal(f.observers[0].target, f.doc, 'it watches the document');
  assert.equal(f.observers[0].options.childList, true);

  // The parser creates <html>: the observer fires.
  f.doc.documentElement = { children: [], appendChild(n) { this.children.push(n); } };
  f.observers[0].cb();
  assert.equal(f.doc.documentElement.children.length, 1, 'exactly one style');
  assert.equal(f.doc.documentElement.children[0].tag, 'style');
  assert.equal(f.observers[0].disconnected, true);
  assert.deepEqual(f.warnings, []);
});

test('scrollbars: the observer firing for another reason before the root exists adds nothing', () => {
  const f = fakeDocument(false);
  f.run();
  f.observers[0].cb();
  assert.equal(f.doc.created, 0);
  assert.equal(f.observers[0].disconnected, false);
});

test('scrollbars: a root element already there gets the style at once, without an observer', () => {
  const f = fakeDocument(true);
  f.run();
  assert.equal(f.doc.documentElement.children.length, 1);
  assert.equal(f.observers.length, 0);
});

test('scrollbars: the style has the three rules', () => {
  const f = fakeDocument(true);
  f.run();
  const css = f.doc.documentElement.children[0].textContent;
  assert.ok(css.includes('scrollbar-width: none'));
  assert.ok(css.includes('::-webkit-scrollbar { display: none; width: 0; height: 0; }'));
});

test('scrollbars: a page without MutationObserver does not throw', () => {
  const doc = { documentElement: null, head: null, createElement() { return {}; } };
  const warnings = [];
  const ctx = vm.createContext({ document: doc, console: { warn: (...a) => warnings.push(a) } });
  assert.doesNotThrow(() => vm.runInContext(script, ctx));
});

// PageScripts.HidePlayReady, run against a fake navigator: Channel 4 asks for PlayReady first and falls back to
// Widevine when it is refused (measured 2026-11-02).
const hidePlayReady = (() => {
  const m = source.match(/HidePlayReady = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'HidePlayReady raw string found in PageScripts.cs');
  return m[1];
})();

function fakeNavigator() {
  const calls = [];
  const navigator = { requestMediaKeySystemAccess(keySystem, configs) { calls.push({ self: this, keySystem, configs }); return Promise.resolve('access ' + keySystem); } };
  class DOMException extends Error { constructor(message, name) { super(message); this.name = name; } }
  const ctx = vm.createContext({ navigator, DOMException, Promise, console: { warn() {} } });
  vm.runInContext(hidePlayReady, ctx, { filename: 'HidePlayReady' });
  return { navigator, calls };
}

test('playready: every PlayReady key system is refused as not supported, without asking the browser', async () => {
  const f = fakeNavigator();
  for (const k of ['com.microsoft.playready', 'com.microsoft.playready.recommendation', 'com.microsoft.playready.recommendation.3000', 'com.microsoft.PlayReady.hardware']) {
    await assert.rejects(f.navigator.requestMediaKeySystemAccess(k, []), e => e.name === 'NotSupportedError', k);
  }
  assert.equal(f.calls.length, 0);
});

test('playready: Widevine and the rest reach the browser unchanged, called on navigator', async () => {
  const f = fakeNavigator();
  const configs = [{ initDataTypes: ['cenc'] }];
  const request = f.navigator.requestMediaKeySystemAccess;
  assert.equal(await request('com.widevine.alpha', configs), 'access com.widevine.alpha');
  assert.equal(await f.navigator.requestMediaKeySystemAccess('org.w3.clearkey', configs), 'access org.w3.clearkey');
  assert.equal(f.calls.length, 2);
  assert.equal(f.calls[0].keySystem, 'com.widevine.alpha');
  assert.equal(f.calls[0].configs, configs);
  assert.equal(f.calls[0].self, f.navigator, 'a detached call still reaches the browser on navigator');
});

// PageScripts.HideElements and PageScripts.FocusRing share one script, run here against a fake document: Prime
// Video's cookie notice cannot be reached with the remote's arrows (measured 2026-11-07), so its entry hides it with a
// selector; Netflix's menu links and profiles showed only a faint background when focused (2026-11-21), so its entry
// rings them. The C# side puts the selector and the rule in as JSON strings.
const HIDE = 'display: none !important;';
const RING = 'outline: 3px solid #fff !important; outline-offset: 3px !important; box-shadow: 0 0 0 9px rgba(0, 0, 0, 0.75) !important;';
const selectorStyle = (selector, rule) => {
  const m = source.match(/SelectorStyleScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'SelectorStyleScript raw string found in PageScripts.cs');
  assert.ok(source.includes(JSON.stringify(rule).slice(1, -1)), 'the rule is the one PageScripts.cs uses: ' + rule);
  return m[1].replace('__SELECTOR__', JSON.stringify(selector)).replace('__RULE__', JSON.stringify(rule));
};

function runHideElements(selector, { withRoot = true, valid = () => true, rule = HIDE } = {}) {
  const f = fakeDocument(withRoot);
  const warnings = [];
  const CSS = { supports: (s) => valid(s) };
  const ctx = vm.createContext({ document: f.doc, MutationObserver: class { constructor(cb) { this.cb = cb; f.observers.push(this); } observe() {} disconnect() { this.disconnected = true; } }, CSS, console: { warn: (...a) => warnings.push(a) } });
  vm.runInContext(selectorStyle(selector, rule), ctx, { filename: 'SelectorStyle' });
  return { ...f, warnings };
}

test('focus ring: one style draws a white outline round what the selector matches', () => {
  const sel = ':is(:focus-visible:not([data-uia="player"]), :focus-visible + label)';
  const f = runHideElements(sel, { rule: RING });
  assert.equal(f.doc.documentElement.children.length, 1);
  assert.equal(f.doc.documentElement.children[0].textContent, sel + ' { ' + RING + ' }');
  assert.deepEqual(f.warnings, []);
});

test('hide elements: one style hides the selector, whatever the page sets', () => {
  const sel = '[data-testid="critical-notification"]:has(a[href*="privacyprefs"])';
  const f = runHideElements(sel);
  assert.equal(f.doc.documentElement.children.length, 1);
  assert.equal(f.doc.documentElement.children[0].textContent, sel + ' { ' + HIDE + ' }');
  assert.deepEqual(f.warnings, []);
});

test('hide elements: the browser asks to check the selector before anything is added', () => {
  const asked = [];
  runHideElements('div.notice', { valid: (s) => { asked.push(s); return true; } });
  assert.deepEqual(asked, ['selector(div.notice)']);
});

test('hide elements: a selector the browser does not take hides nothing, with a warning', () => {
  const f = runHideElements('div[', { valid: () => false });
  assert.equal(f.doc.created, 0);
  assert.equal(f.warnings.length, 1);
});

test('hide elements: no root element yet, the style waits for it', () => {
  const f = runHideElements('div.notice', { withRoot: false });
  assert.equal(f.doc.created, 0);
  f.doc.documentElement = { children: [], appendChild(n) { this.children.push(n); } };
  f.observers[0].cb();
  assert.equal(f.doc.documentElement.children.length, 1);
});

test('hide elements: a quote in the selector stays inside the string', () => {
  const sel = 'a[title="x"]"; globalThis.broken = true; "';
  const f = runHideElements(sel);
  assert.equal(f.doc.documentElement.children[0].textContent, sel + ' { ' + HIDE + ' }');
});

// PageScripts.PressButton, run against a fake page: Channel 4's player ignores Space, and its own Pause button
// pauses it (measured 2026-11-02). The C# side puts the label in as a JSON string.
const pressButton = (label) => {
  const m = source.match(/PressButtonScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'PressButtonScript raw string found in PageScripts.cs');
  return m[1].replace('__LABEL__', JSON.stringify(label));
};

function fakePlayerPage() {
  const clicks = [];
  const button = (label, how) => ({ label, clicked: 0, shadowRoot: null,
    getAttribute: (n) => (n === 'aria-label' && how === 'aria' ? label : null),
    textContent: how === 'text' ? '  ' + label + '\n' : '',
    click() { this.clicked++; clicks.push(label); } });
  const root = (buttons, hosts = []) => ({
    querySelectorAll: (sel) => (sel === 'button' ? buttons : sel === '*' ? [...buttons, ...hosts] : []) });
  return { button, root, clicks };
}

test('pause button: presses the button with that label, found by its aria-label or its text, once', () => {
  const f = fakePlayerPage();
  const mute = f.button('Mute', 'aria'), pause = f.button('Pause', 'aria'), pause2 = f.button('Pause', 'text');
  const document = f.root([mute, pause, pause2]);
  const result = vm.runInContext(pressButton('Pause'), vm.createContext({ document }));
  assert.equal(result, true);
  assert.deepEqual(f.clicks, ['Pause']);
  assert.equal(pause.clicked, 1);
});

test('pause button: found inside a shadow root, and by its text', () => {
  const f = fakePlayerPage();
  const inner = f.button('Pause', 'text');
  const host = { shadowRoot: f.root([inner]), getAttribute: () => null };
  const document = f.root([f.button('Play next', 'aria')], [host]);
  assert.equal(vm.runInContext(pressButton('Pause'), vm.createContext({ document })), true);
  assert.equal(inner.clicked, 1);
});

test('pause button: no button with that exact label, nothing is pressed', () => {
  const f = fakePlayerPage();
  const document = f.root([f.button('Play', 'aria'), f.button('Pause ad', 'aria')]);
  assert.equal(vm.runInContext(pressButton('Pause'), vm.createContext({ document })), false);
  assert.deepEqual(f.clicks, []);
});

// PageScripts.ExitWhenEmpty, run against a fake page: Channel 4's TV app exits by emptying <div id="appRoot"> and
// then failing to exit (its exit throws "exit is not supported"), which left a dark page (2026-11-02).
const exitWhenEmpty = (id) => {
  const m = source.match(/ExitWhenEmptyScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'ExitWhenEmptyScript raw string found in PageScripts.cs');
  return m[1].replace('__ID__', JSON.stringify(id));
};

function fakeAppPage() {
  const page = { closed: 0, posted: [], observers: [], root: null };
  const document = { getElementById: (id) => (id === 'appRoot' ? page.root : null) };
  class FakeObserver {
    constructor(cb) { this.cb = cb; this.disconnected = false; page.observers.push(this); }
    observe(target, options) { this.target = target; this.options = options; }
    disconnect() { this.disconnected = true; }
  }
  const window = { chrome: { webview: { postMessage(m) { page.posted.push(m); if (m && m.tvExit === 'empty') page.closed++; } } } };
  const ctx = vm.createContext({ document, window, MutationObserver: FakeObserver, console: { warn() {} } });
  vm.runInContext(exitWhenEmpty('appRoot'), ctx, { filename: 'ExitWhenEmpty' });
  page.change = () => page.observers.filter(o => !o.disconnected).forEach(o => o.cb([]));
  return page;
}

test('exit when empty: the app filled its root and then emptied it, the page is closed once', () => {
  const p = fakeAppPage();
  p.root = { childElementCount: 0 };
  p.change();
  assert.equal(p.closed, 0, 'empty before the app mounted: not an exit');
  p.root.childElementCount = 3;
  p.change();
  assert.equal(p.closed, 0);
  p.root.childElementCount = 0;
  p.change();
  assert.equal(p.closed, 1);
  p.change();
  assert.equal(p.closed, 1, 'once only');
  assert.equal(JSON.stringify(p.posted), JSON.stringify([{ tvExit: 'empty' }]), 'the launcher is told by a web message');
});

test('exit when empty: a root that never fills, or never appears, closes nothing', () => {
  const p = fakeAppPage();
  p.change();
  p.root = { childElementCount: 0 };
  p.change();
  p.change();
  assert.equal(p.closed, 0);
});

test('exit when empty: it watches the whole document, so a root added later is seen', () => {
  const p = fakeAppPage();
  assert.equal(p.observers.length, 1);
  assert.equal(p.observers[0].options.subtree, true);
  assert.equal(p.observers[0].options.childList, true);
});

// PageScripts.InPlayer and PageScripts.PressPlayerButton, run against a fake page. Prime Video plays in a layer fixed
// over its title page, at the page's own address, so going back in history from its player left the season the
// viewer had picked for the series' first (2026-11-15); Escape closes the player and keeps the page. Its controls are
// in the page only after pointer activity (measured 2026-11-15), so a button is pressed a moment after a pointer move.
const playerScript = (name, label, named = null) => {
  const layer = source.match(/PlayerLayerScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  const m = source.match(new RegExp(name + String.raw` = """\r?\n([\s\S]*?)\r?\n\s*""";`));
  assert.ok(layer && m, name + ' and PlayerLayerScript found in PageScripts.cs');
  return m[1].replace('__LAYER__', layer[1].replace('__PLAYER_LAYER__', JSON.stringify(named))).replace('__LABEL__', JSON.stringify(label));
};

function fakeLayerPage({ fixed = true, size = [1920, 1080], controls = [], layerClass = '', visibility = 'visible', zIndex = 'auto' } = {}) {
  const el = (tag, style = {}, rect = [0, 0, 0, 0]) => ({ tagName: tag, style: Object.assign({ position: 'static', zIndex: 'auto' }, style), parentElement: null, events: [],
    getBoundingClientRect: () => ({ width: rect[2], height: rect[3] }), dispatchEvent(e) { this.events.push(e.type); return true; } });
  const body = el('BODY');
  const layer = el('DIV', { position: fixed ? 'fixed' : 'static', zIndex });
  layer.parentElement = body;
  const video = el('VIDEO', { visibility }, [0, 0, ...size]);
  video.parentElement = layer;
  layer.className = layerClass;
  // Only the selector the tests use: [class*="part"].
  video.closest = (sel) => { const m = sel.match(/^\[class\*="([^"]*)"\]$/); for (let e = video; e; e = e.parentElement) if (m && (e.className || '').includes(m[1])) return e; return null; };
  const buttons = controls.map(label => Object.assign(el('BUTTON', {}, [0, 0, 30, 30]), { label, clicked: 0, textContent: '', getAttribute: (n) => (n === 'aria-label' ? label : null),
    click() { this.clicked++; }, dispatchEvent(e) { this.events.push(e.type); if (e.type === 'click') this.clicked++; return true; } }));
  layer.querySelectorAll = (sel) => (sel === 'button' ? page.shown ? buttons : [] : []);
  const timers = [];
  const page = { shown: false, body, layer, buttons, timers };
  page.ctx = vm.createContext({
    document: { body, querySelectorAll: (sel) => (sel === 'video' ? [video] : []), elementFromPoint: () => body },
    innerWidth: 1920, innerHeight: 1080, Math, window: {},
    getComputedStyle: (e) => e.style,
    MouseEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    PointerEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    setTimeout: (fn, ms) => { timers.push({ fn, ms }); return timers.length; },
  });
  page.run = (script) => vm.runInContext(script, page.ctx);
  return page;
}

test('in player: a video filling the screen in a fixed layer is a player; a big video in the page, or a small one, is not', () => {
  assert.equal(fakeLayerPage().run(playerScript('InPlayerScript')), true);
  assert.equal(fakeLayerPage({ fixed: false }).run(playerScript('InPlayerScript')), false);
  assert.equal(fakeLayerPage({ size: [1280, 720] }).run(playerScript('InPlayerScript')), false);
});

// Disney+'s new player leaves its video in every page after Back, fixed and filling the mini PC's window, with
// visibility hidden (2026-12-02): as in the arrows' script, that is no player.
test('in player: a video that is not shown (visibility hidden) is no player, and no button is pressed', () => {
  assert.equal(fakeLayerPage({ visibility: 'hidden' }).run(playerScript('InPlayerScript')), false);
  const p = fakeLayerPage({ visibility: 'hidden', controls: ['Close Player'] });
  assert.equal(p.run(playerScript('PlayerButtonScript', 'Close Player')), false);
  assert.equal(p.timers.length, 0);
});

// Disney+'s home page plays its banner's trailer in a fixed layer filling the window at z-index -20, behind the page
// (2026-12-12); a film plays in the same layer at z-index 61.
test('in player: a fixed layer behind the page (negative z-index) is no player; at a positive z-index it is', () => {
  assert.equal(fakeLayerPage({ zIndex: '-20' }).run(playerScript('InPlayerScript')), false);
  assert.equal(fakeLayerPage({ zIndex: '61' }).run(playerScript('InPlayerScript')), true);
});

test('player button: brings the controls with a pointer move, then presses the button with that label', () => {
  const p = fakeLayerPage({ controls: ['Pause', 'Next Episode'] });
  assert.equal(p.run(playerScript('PlayerButtonScript', 'Next Episode')), true, 'there is a player');
  assert.ok(p.body.events.includes('mousemove') && p.body.events.includes('pointermove'));
  assert.equal(p.buttons[1].clicked, 0, 'not before the controls are drawn');
  p.shown = true;
  assert.ok(p.timers.length === 1 && p.timers[0].ms >= 300);
  p.timers[0].fn();
  assert.deepEqual(p.buttons.map(b => b.clicked), [0, 1]);
});

test('player button: no player, nothing is moved or pressed', () => {
  const p = fakeLayerPage({ fixed: false, controls: ['Next Episode'] });
  assert.equal(p.run(playerScript('PlayerButtonScript', 'Next Episode')), false);
  assert.deepEqual(p.body.events, []);
  assert.equal(p.timers.length, 0);
});

test('player button: no button with that label once the controls are there (an advert), nothing is pressed', () => {
  const p = fakeLayerPage({ controls: ['Go ad free'] });
  p.run(playerScript('PlayerButtonScript', 'Next Episode'));
  p.shown = true;
  p.timers[0].fn();
  assert.equal(p.buttons[0].clicked, 0);
});

// Plex's player is a layer that is not fixed, at the title page's address (2026-11-29): the app's PlayerLayer names it,
// so Back can press its Close Player.
test('in player: a video filling the screen in the layer PlayerLayer names is a player, though not fixed; small, or without the setting, not', () => {
  const named = '[class*="Player-fullPlayerContainer"]';
  assert.equal(fakeLayerPage({ fixed: false, layerClass: 'Player-fullPlayerContainer-wBDz23' }).run(playerScript('InPlayerScript', undefined, named)), true);
  assert.equal(fakeLayerPage({ fixed: false, layerClass: 'Player-fullPlayerContainer-wBDz23' }).run(playerScript('InPlayerScript')), false);
  assert.equal(fakeLayerPage({ fixed: false, layerClass: 'Player-miniPlayerContainer-mixkS9', size: [142, 80] }).run(playerScript('InPlayerScript', undefined, named)), false);
});

test('player button: in the layer PlayerLayer names, Close Player is pressed after the pointer move', () => {
  const p = fakeLayerPage({ fixed: false, layerClass: 'Player-fullPlayerContainer-wBDz23', controls: ['Pause', 'Close Player'] });
  assert.equal(p.run(playerScript('PlayerButtonScript', 'Close Player', '[class*="Player-fullPlayerContainer"]')), true);
  p.shown = true;
  p.timers[0].fn();
  assert.deepEqual(p.buttons.map(b => b.clicked), [0, 1]);
  // Plex ignores a script's click() on its player buttons and takes a pointer press (measured 2026-11-29).
  assert.deepEqual(p.buttons[1].events, ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click']);
});
