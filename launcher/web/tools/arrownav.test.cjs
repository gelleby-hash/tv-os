// Runs PageScripts.ArrowNav (read from the C# file, so there is one copy) against a fake page laid out like Disney+'s
// home page: a top bar fixed to the screen, rows of tiles in sideways scrollers, a menu clipped out of sight, the
// rows' arrow buttons at opacity 0. The geometry is given, as getBoundingClientRect would report it.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', '..', 'src', 'TvLauncher', 'Apps', 'PageScripts.cs'), 'utf8');
const script = (() => {
  const m = source.match(/ArrowNavScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'ArrowNavScript raw string found in PageScripts.cs');
  assert.ok(m[1].includes('__AFTER_PLAYER__'), 'with the place for FocusAfterPlayer');
  return m[1];
})();

class El {
  constructor(tag, attrs = {}, rect = [0, 0, 0, 0], style = {}) {
    this.tagName = tag.toUpperCase();
    this.attrs = attrs;
    this.rect = rect;
    this.style = Object.assign({ visibility: 'visible', display: 'block', opacity: '1', overflowX: 'visible', overflowY: 'visible', position: 'static' }, style);
    this.parentElement = null;
    this.children = [];
    this.disabled = false;
    this.isContentEditable = false;
    this.shadowRoot = null;
    this.scrolled = null;
    this.isConnected = true;
    // What the script sets on the element itself with style.setProperty: name to value, with ' !important'.
    this.inline = {};
    Object.defineProperties(this.style, {
      setProperty: { value: (n, v, pri) => { this.inline[n] = v + (pri ? ' !' + pri : ''); } },
      removeProperty: { value: (n) => { delete this.inline[n]; } },
    });
    // Only what the script uses: add, remove, contains.
    const el = this;
    const names = () => (el.attrs.class || '').split(' ').filter(Boolean);
    this.classList = {
      add: (n) => { if (!names().includes(n)) el.attrs.class = names().concat(n).join(' '); },
      remove: (n) => { el.attrs.class = names().filter(x => x !== n).join(' '); },
      contains: (n) => names().includes(n),
    };
  }
  // A shadow root's children have no parent element; holder is where they are kept.
  add(...kids) { for (const k of kids) { k.parentElement = this.host ? null : this; k.holder = this; this.children.push(k); } return this; }
  // As attachShadow gives: querySelectorAll from outside does not see into it, and getRootNode() inside gives it.
  attachShadow() { const s = new El('#shadow'); s.host = this; s.activeElement = null; this.shadowRoot = s; return s; }
  getRootNode() { let e = this; while (e.parentElement) e = e.parentElement; return e.holder && e.holder.host ? e.holder : page.document; }
  // Out of the page, as remove() does.
  remove() { const h = this.holder; if (h) h.children.splice(h.children.indexOf(this), 1); this.parentElement = this.holder = null; this.isConnected = false; }
  appendChild(k) { return this.add(k), k; }
  get parentNode() { return this.parentElement; }
  getAttribute(n) { return n in this.attrs ? String(this.attrs[n]) : null; }
  setAttribute(n, v) { this.attrs[n] = String(v); }
  removeAttribute(n) { delete this.attrs[n]; }
  hasAttribute(n) { return n in this.attrs; }
  // As in a browser, an element in something not displayed measures nothing.
  getBoundingClientRect() {
    for (let e = this; e; e = e.parentElement || (e.holder && e.holder.host)) if (e.style.display === 'none') return { left: 0, top: 0, width: 0, height: 0, right: 0, bottom: 0 };
    const [left, top, width, height] = this.rect; return { left, top, width, height, right: left + width, bottom: top + height };
  }
  contains(o) { for (let p = o; p; p = p.parentElement) if (p === this) return true; return false; }
  closest(sel) {
    // Only the selectors the script uses: [attr], [attr="value"], [attr*="part"] (a PlayerLayer selector) and .class.
    const cls = sel.match(/^\.([\w-]+)$/);
    if (cls) { for (let p = this; p; p = p.parentElement) if ((p.attrs.class || '').split(' ').includes(cls[1])) return p; return null; }
    const m = sel.match(/^\[([\w-]+)(?:(\*?)="([^"]*)")?\]$/);
    for (let p = this; p; p = p.parentElement)
      if (m[1] in p.attrs && (m[3] === undefined || (m[2] ? String(p.attrs[m[1]]).includes(m[3]) : p.attrs[m[1]] === m[3]))) return p;
    return null;
  }
  // Only the selector the script uses: links, buttons, form fields, the roles, and a tabindex other than -1.
  picked() {
    const t = this.tagName, a = this.attrs;
    return (t === 'A' && ('href' in a || 'data-testid' in a)) || ['BUTTON', 'INPUT', 'SELECT', 'TEXTAREA'].includes(t)
      || ['button', 'tab', 'link'].includes(a.role) || ('tabindex' in a && String(a.tabindex) !== '-1');
  }
  // The script's item selector, a tag name ('video', 'iframe', a PlayerControls element), '*', [attr="value"] (a
  // FocusAfterPlayer selector) or [attr*="part"] (a PlayerControls selector).
  querySelectorAll(sel) {
    const attr = sel.match(/^\[([\w-]+)="([^"]*)"\]$/), part = sel.match(/^\[([\w-]+)\*="([^"]*)"\]$/);
    const want = sel === '*' ? () => true : /^[a-z][\w-]*$/.test(sel) ? (k) => k.tagName === sel.toUpperCase() : attr ? (k) => k.attrs[attr[1]] === attr[2]
      : part ? (k) => String(k.attrs[part[1]] || '').includes(part[2]) : (k) => k.picked();
    const out = []; const walk = (e) => { for (const k of e.children) { if (want(k)) out.push(k); walk(k); } }; walk(this); return out;
  }
  // As in a browser, only an item, or an element with a tabindex (even -1), takes the focus.
  // Inside a shadow root, the root's activeElement is the element and the document's is the outermost host.
  focus(opts) {
    if (!this.picked() && !this.hasAttribute('tabindex')) return;
    let e = this;
    for (let root = e.getRootNode(); root !== page.document; root = e.getRootNode()) { root.activeElement = e; e = root.host; }
    page.document.activeElement = e; this.focusOpts = opts;
  }
  blur() {
    let e = this;
    for (let root = e.getRootNode(); root !== page.document; root = e.getRootNode()) { if (root.activeElement !== e) return; root.activeElement = null; e = root.host; }
    if (page.document.activeElement === e) page.document.activeElement = page.document.body;
  }
  // Records what the script sends it: a pointer as type@x,y, a key as type:key.
  dispatchEvent(e) { (this.events = this.events || []).push(e.key !== undefined ? e.type + ':' + e.key : e.type + '@' + e.clientX + ',' + e.clientY); return true; }
  scrollIntoView(opts) { this.scrolled = opts; }
  click() { this.clicks = (this.clicks || 0) + 1; }
}

let page;

// The home page: a fixed top bar, then a row at y 300 and a row at y 700, each tile 360 wide on a 1920 x 1080 screen.
function homePage({ pathname = '/en-gb/home', carousel = false } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);

  const bar = new El('nav', {}, [0, 0, 1920, 70], { position: 'fixed' });
  const home = new El('a', { href: '/home', 'aria-label': 'Home' }, [680, 15, 100, 40]);
  const search = new El('a', { href: '/search', 'aria-label': 'Search' }, [1840, 15, 50, 40]);
  // The For You / Disney+ / hulu pills, fixed at the top centre over the page.
  // As Disney+ marks them (2026-11-15): a tab, the one shown selected.
  const pill = new El('a', { href: '/en-gb/browse/disneyplus', 'aria-label': 'Pill', role: 'tab', 'aria-selected': 'true' }, [810, 85, 300, 50]);
  bar.add(home, search, pill);

  // The hero: the slide shown, and the next slide waiting beside it, outside the hero's clipping box.
  const heroBox = new El('div', {}, [0, 100, 1920, 180], { overflowX: 'hidden', overflowY: 'hidden' });
  const hero = new El('a', { href: '/hero', 'aria-label': 'Hero' }, [70, 150, 400, 80]);
  const slide = new El('a', { href: '/slide', 'aria-label': 'Hidden slide' }, [-500, 150, 400, 80]);
  // Its scroll arrow, a strip down the left edge: invisible until the mouse pointer rests on the banner.
  const heroArrow = new El('button', { 'aria-label': 'left arrow', 'aria-controls': 'hero-1' }, [0, 100, 71, 180], { opacity: '0' });
  heroBox.add(slide, hero, heroArrow);

  const row = (y, names) => {
    const scroller = new El('div', {}, [0, y, 1920, 400], { overflowX: 'auto', overflowY: 'auto' });
    const tiles = names.map((n, i) => {
      const x = 70 + i * 360;
      const onScreen = x + 360 > 0 && x < 1920;
      return new El('a', { 'data-testid': 'set-item', 'aria-label': n, tabindex: onScreen ? 0 : -1 }, [x, y, 340, 400]);
    });
    // The empty div Disney+ gives listeners: no tabindex, never a target.
    const filler = new El('div', {}, [0, y, 60, 400]);
    const arrow = new El('button', { 'aria-label': 'right arrow', 'aria-controls': 'shelf-' + y }, [1860, y + 150, 60, 100], { opacity: '0' });
    scroller.add(filler, ...tiles, arrow);
    return { scroller, tiles, arrow };
  };
  const top = row(300, ['A1', 'A2', 'A3', 'A4', 'A5', 'A6', 'A7']);
  const low = row(720, ['B1', 'B2', 'B3', 'B4', 'B5', 'B6', 'B7']);

  // With carousel, a row as Channel 4 builds it (measured 2026-11-02): a Swiper carousel that clips its tiles and moves them with a
  // transform, not by scrolling. Each tile is a link in a slide, 289 wide every 297; past the edge, tabindex -1.
  const carouselBox = new El('div', { class: 'swiper swiper-initialized swiper-horizontal' }, [0, 1100, 1920, 460], { overflowX: 'hidden', overflowY: 'hidden' });
  const wrapper = new El('div', { class: 'swiper-wrapper' }, [0, 1100, 1920, 460]);
  const slides = ['C1', 'C2', 'C3', 'C4', 'C5', 'C6', 'C7', 'C8', 'C9'].map((n, i) => {
    const x = 72 + i * 297;
    const link = new El('a', { href: '/programmes/' + n, 'aria-label': n, tabindex: x + 289 <= 1920 ? 0 : -1 }, [x, 1100, 289, 453]);
    return new El('div', { class: 'swiper-slide' }, [x, 1100, 289, 453]).add(link);
  });
  wrapper.add(...slides);
  carouselBox.add(wrapper);
  carouselBox.swiper = { slides, slid: [], slideTo(i) { this.slid.push(i); } };
  const c4 = { box: carouselBox, tiles: slides.map(s => s.children[0]) };
  body.add(bar, heroBox, top.scroller, low.scroller);
  if (carousel) body.add(carouselBox);
  return run(doc, pathname, { home, search, pill, hero, heroArrow, top, low, c4 });
}

// Prime Video's title page as measured on 2026-11-14 (1920 x 1080): a channel logo link stretched across the page, a
// row of round buttons, Play, and the synopsis (a span with tabindex 0) to the right of Play and below it.
function titlePage({ afterPlayer = null } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const logo = new El('a', { 'data-testid': 'channelLogo-link', 'aria-label': 'Logo' }, [72, 80, 1776, 35]);
  const trailer = new El('a', { href: '/trailer', 'aria-label': 'Watch trailer' }, [72, 684, 48, 48]);
  const like = new El('button', { 'aria-label': 'Like' }, [192, 684, 48, 48]);
  const play = new El('a', { href: '/play', role: 'button', 'aria-label': 'Play', 'data-testid': 'dp-atf-play-button' }, [72, 748, 348, 62]);
  const adFree = new El('a', { href: '/adfree', 'aria-label': 'Go ad free' }, [72, 824, 348, 62]);
  const synopsis = new El('span', { tabindex: 0, 'aria-label': 'Synopsis' }, [448, 815, 950, 75]);
  body.add(logo, trailer, like, play, adFree, synopsis);
  // The player, there all along and shown over the page while a video plays: a fixed layer that takes the focus
  // (tabindex -1), the video filling it, and an element inside that Prime focuses when it opens the player itself.
  const layer = new El('div', { id: 'dv-web-player', tabindex: -1 }, [0, 0, 0, 0], { position: 'fixed', display: 'none' });
  const video = new El('video', {}, [0, 0, 0, 0], { position: 'absolute' });
  const inside = new El('div', { tabindex: -1, 'aria-label': 'Rating' }, [0, 0, 0, 0]);
  body.add(layer.add(video, inside));
  const p = run(doc, '/detail/0FKWLNTAYMFTSZ7TRZSPLG84NM', { logo, trailer, play, synopsis, layer, video, inside }, undefined, afterPlayer);
  p.showPlayer = () => { layer.style.display = 'block'; layer.rect = video.rect = [0, 0, 1920, 1080]; };
  p.hidePlayer = () => { layer.style.display = 'none'; layer.rect = video.rect = [0, 0, 0, 0]; };
  return p;
}

// Prime Video's home page as measured on 2026-11-15 in Edge at the mini PC's 1280 x 720 (300% scaling), signed in: a
// menu bar fixed to the screen, a banner of five slides stacked in one place, each in a list item at opacity 0 but the
// one shown, each with a link stretched behind its title and buttons (tabindex -1, no focus ring), then rows of tiles
// (links with tabindex -1) with a small "See more" link between the rows.
function primeHome({ shown = 'Pacers' } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const bar = new El('nav', {}, [0, 0, 1280, 60], { position: 'fixed' });
  const sports = new El('a', { href: '/sports', 'data-testid': 'pv-nav-home-sports', 'aria-label': 'Sports' }, [391, 9, 74, 42]);
  bar.add(new El('a', { href: '/home', 'aria-label': 'Home' }, [149, 9, 69, 42]), sports,
    new El('a', { href: '/prime', 'aria-label': 'Prime' }, [548, 9, 71, 42]));
  const slide = (name, x, title, buttons) => {
    const li = new El('li', {}, [x, 0, 1280, 480], { opacity: name === shown ? '1' : '0' });
    const image = new El('a', { href: '/detail/' + name, 'data-testid': 'image-link', tabindex: -1, 'aria-label': name + ' banner' }, [x, 0, 1280, 480]);
    const link = new El('a', { href: '/detail/' + name, tabindex: -1, 'aria-label': name + ' title' }, title);
    li.add(image, link, ...buttons.map(([tag, label, rect, testid]) => new El(tag, Object.assign({ 'aria-label': label + ' ' + name }, tag === 'a' ? { href: '/x' } : {}, testid ? { 'data-testid': testid } : {}), rect)));
    return { li, image, link };
  };
  const slides = {
    Girls: slide('Girls', 0, [44, 233, 461, 129], [['button', 'Rent', [44, 404, 151, 86]], ['button', 'Buy', [211, 404, 151, 86]],
      ['button', 'Watchlist', [379, 417, 61, 61]], ['a', 'Details', [444, 417, 61, 61]]]),
    Rocky: slide('Rocky', -20, [4, 264, 461, 88], [['a', 'Watch now', [4, 428, 192, 62], 'play'], ['button', 'Watchlist', [220, 429, 61, 61]],
      ['a', 'Details', [285, 429, 61, 61]]]),
    Pacers: slide('Pacers', 0, [44, 334, 461, 33], [['a', 'Details', [44, 428, 157, 62], 'details-cta'], ['button', 'Watchlist', [217, 429, 61, 61]]]),
  };
  const banner = new El('ul', {}, [0, 0, 1280, 480]).add(...Object.values(slides).map(s => s.li),
    new El('button', { 'data-testid': 'left-arrow', 'aria-label': 'Move back' }, [6, 253, 33, 33]),
    new El('button', { 'data-testid': 'right-arrow', 'aria-label': 'Move forward' }, [1227, 253, 33, 33]));
  const row = (y, names) => names.map((n, i) => new El('a', { href: '/detail/' + n, tabindex: -1, 'aria-label': n }, [44 + i * 304, y, 280, 158]));
  const top = row(621, ['LOL', 'Love in Disguise', 'The Grand Tour', 'Pingu', 'Helluva Boss']);
  const seeMore = new El('a', { href: '/collection/action', 'data-testid': 'see-more', 'aria-label': 'See more' }, [342, 817, 114, 24]);
  const low = row(855, ['Project Hail Mary', 'The Mongoose', 'Shelter', 'The Mask', 'Heads of State']);
  body.add(bar, banner, ...top, seeMore, ...low);
  return run(doc, '/region/eu/storefront', { sports, slides, top, low, seeMore }, [1280, 720]);
}

// afterPlayer: the app's FocusAfterPlayer selector, put in the script as the launcher does (PageScripts.ArrowNav);
// playerLayer, focusFirst, playerExpand and playerControls likewise its PlayerLayer, FocusFirst, PlayerExpand and PlayerControls.
function run(doc, pathname, parts, [width, height] = [1920, 1080], afterPlayer = null, { playerLayer = null, focusFirst = null, playerExpand = null, playerControls = null } = {}) {
  doc.head = new El('head');
  doc.documentElement.add(doc.head);
  doc.createElement = (tag) => new El(tag);
  doc.querySelector = (s) => doc.body.querySelectorAll(s)[0] || null;
  const handlers = [];
  const warnings = [];
  const scrolls = [];
  const ctx = vm.createContext({
    document: doc,
    window: { addEventListener: (type, fn, capture) => handlers.push({ type, fn, capture }), scrollBy: (o) => scrolls.push(o),
      chrome: { webview: { postMessage: (m) => page.posted.push(m) } } },
    location: { pathname },
    innerWidth: width,
    innerHeight: height,
    getComputedStyle: (e) => e.style,
    MouseEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    KeyboardEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    PointerEvent: class { constructor(type, init) { this.type = type; Object.assign(this, init); } },
    console: { warn: (...a) => warnings.push(a) },
    Math,
    scrollY: 0,
    // A clock that moves on a second at each look, so presses are far apart unless a test sets page.tick.
    performance: { now: () => (page.clock += page.tick) },
    // Kept until a test runs them with page.runTimers().
    setTimeout: (fn) => { page.timers.push(fn); return page.timers.length; },
  });
  page = Object.assign({ document: doc, handlers, warnings, scrolls, clock: 0, tick: 1000, timers: [], posted: [] }, parts);
  page.runTimers = () => { const t = page.timers.splice(0); for (const fn of t) fn(); };
  vm.runInContext(script.replace('__AFTER_PLAYER__', JSON.stringify(afterPlayer)).replace('__PLAYER_LAYER__', JSON.stringify(playerLayer))
    .replace('__FOCUS_FIRST__', JSON.stringify(focusFirst))
    .replace('__PLAYER_EXPAND__', JSON.stringify(playerExpand)).replace('__PLAYER_CONTROLS__', JSON.stringify(playerControls)), ctx, { filename: 'ArrowNav' });
  return page;
}

function press(p, key) {
  const ev = { key, altKey: false, ctrlKey: false, metaKey: false, shiftKey: false, prevented: false, stopped: false,
    preventDefault() { this.prevented = true; }, stopImmediatePropagation() { this.stopped = true; } };
  for (const h of p.handlers) if (h.type === 'keydown') h.fn(ev);
  return ev;
}
const focused = (p) => p.document.activeElement.getAttribute('aria-label');

test('arrows: listens on window, in the capture phase, so it runs before the page', () => {
  const p = homePage();
  const keys = p.handlers.filter(h => h.type === 'keydown');
  assert.equal(keys.length, 1);
  assert.equal(keys[0].capture, true);
});

test('arrows: Right and Left move one tile at a time, and the page never sees the key', () => {
  const p = homePage();
  p.top.tiles[0].focus();
  for (const want of ['A2', 'A3', 'A4']) {
    const ev = press(p, 'ArrowRight');
    assert.equal(focused(p), want);
    assert.ok(ev.prevented && ev.stopped, 'neither Disney+ nor spatial navigation acts on it');
  }
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'A3');
  assert.equal(JSON.stringify(p.top.tiles[2].scrolled), JSON.stringify({ block: 'center', inline: 'nearest', behavior: 'smooth' }));
});

test('arrows: Right at the screen edge reaches the next tile off screen, never the invisible arrow button', () => {
  const p = homePage();
  p.top.tiles[4].focus();   // A5, the last tile wholly on screen
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'A6', 'off screen (tabindex -1) but in the scroller: reachable');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'A7');
  const ev = press(p, 'ArrowRight');
  assert.equal(focused(p), 'A7', 'the end of the row: focus stays');
  assert.ok(ev.prevented, 'and the page does not scroll');
});

// Since 2026-11-21 (owner) the next row starts at its left, not under the tile in focus.
test('arrows: Down and Up go to the next row and start at its leftmost tile', () => {
  const p = homePage();
  p.top.tiles[2].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'B1');
  p.low.tiles[3].focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'A1');
});

test('arrows: Up from the page goes to the page above first, the fixed top bar last', () => {
  const p = homePage();
  p.top.tiles[2].focus();   // A3, right under the pills: on screen they are nearer than the hero
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Hero');
  p.top.tiles[0].focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Hero', 'the hero, though the bar is nearer on screen');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Home', 'nothing left in the page above: the bar');
});

test('arrows: Left and Right stay in the row they are in', () => {
  const p = homePage();
  p.search.focus();
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Search', 'nothing to the right in the bar: no jump into a row below');
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Home');
});

test('arrows: an item clipped out of sight is never chosen', () => {
  const p = homePage();
  p.hero.focus();
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Hero', 'the next slide waits outside the clipping box');
});

test('arrows: Right past the edge of a carousel row reaches the next tile and slides the carousel to it', () => {
  const p = homePage({ carousel: true });
  p.c4.tiles[6].focus();   // C7, cut by the screen edge but in sight
  const ev = press(p, 'ArrowRight');
  assert.equal(focused(p), 'C8', 'clipped by the carousel, which moves it in');
  assert.ok(ev.prevented && ev.stopped);
  assert.deepEqual(p.c4.box.swiper.slid, [7], 'the carousel is told to show slide 7');
  assert.equal(JSON.stringify(p.c4.tiles[7].focusOpts), JSON.stringify({ preventScroll: true }));
  assert.equal(p.c4.tiles[7].scrolled, null, 'no scrollIntoView, which would scroll the clipping box behind the carousel');
});

test('arrows: Right onto a carousel tile cut by the edge slides the carousel too, so the tile is wholly in sight', () => {
  const p = homePage({ carousel: true });
  p.c4.tiles[5].focus();   // C6, the last tile wholly in sight
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'C7', 'cut by the edge, 66 of 289 px in sight');
  assert.deepEqual(p.c4.box.swiper.slid, [6]);
  assert.equal(p.c4.tiles[6].scrolled, null);
});

test('arrows: Right inside a carousel row moves like any row, without touching the carousel', () => {
  const p = homePage({ carousel: true });
  p.c4.tiles[1].focus();
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'C3');
  assert.deepEqual(p.c4.box.swiper.slid, []);
  assert.ok(p.c4.tiles[2].scrolled, 'scrolled into view as usual');
});

test('arrows: Down and Up never jump to a carousel tile out of sight', () => {
  const p = homePage({ carousel: true });
  p.low.tiles[4].focus();   // B5, over C6
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'C1', 'the row\'s leftmost tile in sight, not C8 or C9 out of sight');
  assert.deepEqual(p.c4.box.swiper.slid, []);
});

test('arrows: with nothing focused, the first press starts at the top left of the page, not in the bar', () => {
  const p = homePage();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Hero');
});

test('arrows: the player keeps its own keys', () => {
  const p = homePage({ pathname: '/en-gb/play/0818ff05' });
  p.top.tiles[0].focus();
  const ev = press(p, 'ArrowRight');
  assert.equal(ev.prevented || ev.stopped, false);
  assert.equal(focused(p), 'A1');
});

test('arrows: in a text box Left and Right move the caret, Up and Down still move focus', () => {
  const p = homePage();
  const box = new El('input', { 'aria-label': 'Search box' }, [70, 600, 600, 60]);
  p.document.body.add(box);
  box.focus();
  assert.equal(press(p, 'ArrowLeft').prevented, false);
  assert.equal(focused(p), 'Search box');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'B1');
});

test('arrows: other keys and modified arrows pass through', () => {
  const p = homePage();
  p.top.tiles[0].focus();
  assert.equal(press(p, 'Enter').prevented, false);
  const shifted = press(p, 'ArrowRight');
  assert.equal(focused(p), 'A2');
  const ev = { key: 'ArrowRight', shiftKey: true, prevented: false, preventDefault() { this.prevented = true; }, stopImmediatePropagation() {} };
  p.handlers.find(h => h.type === 'keydown').fn(ev);
  assert.equal(ev.prevented, false);
  assert.ok(shifted.prevented);
});

test('arrows: Down goes to a tile in sight, not one the row has scrolled off screen', () => {
  const p = homePage();
  // The lower row scrolled along: B1 has left the screen on the left, B2 is the only tile in sight.
  p.low.tiles.forEach((t, i) => { t.rect = [i === 0 ? -400 : 1500 + (i - 1) * 360, 720, 340, 400]; });
  p.top.tiles[0].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'B2');
});

test('arrows: carousel scroll arrows are never targets, even shown under the mouse; tabs that switch a panel are', () => {
  const p = homePage();
  // The pointer rests on the banner and the rows: Disney+ fades their scroll arrows in.
  p.heroArrow.style.opacity = '1';
  p.top.arrow.style.opacity = '1';
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Hero', 'the first press, though the arrow strip starts higher up');
  p.top.tiles[4].focus();
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'A6', 'the next tile, not the row arrow over it');

  const tab = new El('button', { role: 'tab', 'aria-controls': 'panel-pixar', 'aria-label': 'Pixar' }, [70, 1150, 200, 60]);
  p.document.body.add(tab);
  p.low.tiles[0].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Pixar');
});

// Disney+'s player draws its control bar only for a pointer, never for a key (measured 2026-10-31: a Down key showed
// nothing; a mouse move made by a script showed Back, the timeline and the progress bar).
test('arrows: in the player every key still reaches the player and also nudges a pointer, so its controls show', () => {
  const p = homePage({ pathname: '/en-gb/play/0818ff05' });
  for (const key of ['ArrowRight', 'Enter', ' ']) {
    const ev = press(p, key);
    assert.equal(ev.prevented || ev.stopped, false, key + ' goes on to the player');
  }
  const moves = p.document.body.events || [];
  const mouse = moves.filter(m => m.startsWith('mousemove@'));
  assert.equal(mouse.length, 3, 'one mouse move per key');
  assert.ok(moves.some(m => m.startsWith('pointermove@')), 'and a pointer move');
  assert.notEqual(mouse[0], mouse[1], 'a pixel apart each time, so each one is a movement');
});

test('arrows: away from the player no pointer nudge is made', () => {
  const p = homePage();
  p.top.tiles[0].focus();
  press(p, 'ArrowRight');
  press(p, 'Enter');
  assert.ok(!(p.document.body.events || []).some(m => m.startsWith('pointermove@')));
});

test('arrows: Down from an item stretched across the page goes to the nearest item below, not the one under its middle', () => {
  const p = titlePage();
  p.logo.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Watch trailer', 'the row of buttons, the nearest below, at its left; not the synopsis under the middle of the logo link');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Play');
});

// Prime Video plays in a layer fixed over its title page, at the same address (measured 2026-11-14): the arrows took
// focus to the cast links behind the video, and the player never saw them.
test('arrows: a video filling the screen in a fixed layer is the player, which keeps its keys', () => {
  const p = titlePage();
  p.showPlayer();
  p.inside.focus();
  const ev = press(p, 'ArrowRight');
  assert.equal(ev.prevented || ev.stopped, false, 'Right goes on to the player');
  assert.equal(focused(p), 'Rating', 'and focus stays where it was, inside the player');
  assert.ok((p.document.body.events || []).some(m => m.startsWith('mousemove@')), 'a pointer nudge, as in any player');
});

// Prime's player listens for keys only with the focus inside it. Started by loading a play address (?autoplay=1) the
// focus stays on the page body, so Space, the remote's OK and the launcher's own pause press on Home all reached
// nothing, and the video played on behind the home screen (measured 2026-11-14). Prime takes a key a script sends.
test('arrows: a key while the focus is outside the player layer moves the focus into it and goes to the player there', () => {
  const p = titlePage();
  p.showPlayer();
  for (const key of [' ', 'Enter', 'ArrowRight']) {
    p.document.activeElement = p.document.body;
    const ev = press(p, key);
    assert.ok(ev.prevented && ev.stopped, key + ': the copy on the body goes no further');
    assert.equal(p.document.activeElement, p.layer, key + ': the focus is in the player now');
    assert.equal(p.layer.events.at(-1), 'keydown:' + key, key + ': the player gets the key');
  }
  assert.equal(p.layer.focusOpts.preventScroll, true);
});

test('arrows: a player layer that cannot take the focus is left alone, and the key goes on as before', () => {
  const p = titlePage();
  delete p.layer.attrs.tabindex;
  p.showPlayer();
  const ev = press(p, ' ');
  assert.equal(ev.prevented || ev.stopped, false);
  assert.equal(p.document.activeElement, p.document.body);
  assert.equal(p.layer.events, undefined);
});

test('arrows: a video that is hidden, or not fixed over the page (a trailer on a home page), is not the player', () => {
  const p = titlePage();
  p.trailer.focus();
  assert.ok(press(p, 'ArrowDown').prevented, 'the player layer is there but hidden');
  assert.equal(focused(p), 'Play');
  p.layer.style.position = 'static';
  p.layer.style.display = 'block';
  p.layer.rect = p.video.rect = [0, 0, 1920, 1080];
  p.video.style.position = 'static';
  assert.ok(press(p, 'ArrowUp').prevented, 'a big video in the page itself');
  assert.equal(focused(p), 'Watch trailer', 'the row of buttons over Play, at its left');
});

// On the mini PC Down from a tile went to the next row's "See more" link, and from a banner's title to its small
// Watchlist button, skipping Watch now (2026-11-15): from the 2026-11-14 scoring on, whatever lay across from the
// current item counted as straight ahead, so the nearest edge won.
test('arrows: Down from a tile goes to the next row of tiles, not the small link between the rows', () => {
  const p = primeHome();
  p.top[1].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Project Hail Mary', 'the next row, at its left');
  p.low[2].focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'LOL');
});

test('arrows: Down from a banner title goes to the wide Watch now button under it, not the small button beside that', () => {
  const p = primeHome({ shown: 'Rocky' });
  p.slides.Rocky.link.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Watch now Rocky');
});

test('arrows: an item in a part of the page at opacity 0 (a banner slide not shown) is never chosen', () => {
  const p = primeHome();
  p.sports.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Pacers title', 'the slide shown, not a button of a slide stacked under it');
});

test('arrows: a link stretched behind other items (a banner image under its buttons) is never chosen, so the focus never vanishes', () => {
  const p = primeHome();
  press(p, 'ArrowDown');
  assert.ok(!focused(p).endsWith(' banner'), 'not the first press either: ' + focused(p));
  // With the banner just under the menu bar, the banner image is the nearest thing below the bar.
  p.slides.Pacers.image.rect = [0, 56, 1280, 480];
  p.sports.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Pacers title');
  // A tile is not a backdrop: it holds nothing, and the link of a tile holding its own button is still a target.
  const own = new El('button', { 'aria-label': 'Own button' }, [96, 880, 40, 40]);
  p.low[0].add(own);
  p.top[1].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Project Hail Mary');
});


// Scrolled up, Prime's tiles pass under the menu bar fixed to the screen, so a menu link lies inside a tile's box
// (measured 2026-11-15): that does not make the tile a backdrop.
test('arrows: a tile scrolled under the fixed menu bar is still a target, though a menu link lies inside its box', () => {
  const p = primeHome();
  // Scrolled that far, the banner and the "See more" link are out of the way.
  Object.values(p.slides).forEach(s => { s.li.style.opacity = '0'; });
  p.seeMore.style.display = 'none';
  p.top.forEach(t => { t.rect = [t.rect[0], -100, 280, 158]; });
  p.low.forEach(t => { t.rect = [t.rect[0], 140, 280, 158]; });
  p.low[1].focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'LOL', 'the row under the bar, at its left');
});

// Prime's title page under the buttons (measured 2026-11-15 at 1920 x 1080): the season selector, a checkbox moved
// far off the screen and drawn by its label, then the Episodes, Related and Details tabs.
function seasonPage() {
  const p = titlePage();
  const label = new El('label', { for: 'season', 'aria-hidden': 'true' }, [72, 966, 154, 48]);
  const box = new El('input', { id: 'season', role: 'button', 'aria-haspopup': 'listbox', 'aria-label': 'Season selector' }, [-99927, 966, 13, 13]);
  box.type = 'checkbox';
  box.labels = [label];
  box.click = function () { this.clicks = (this.clicks || 0) + 1; };
  const episodes = new El('button', { role: 'tab', 'aria-label': 'Episodes' }, [72, 1014, 82, 66]);
  p.document.body.add(new El('div', {}, [72, 966, 154, 48]).add(box, label), episodes);
  return Object.assign(p, { label, box, episodes });
}

test('arrows: Up from a tab under a wide button goes to that button, not past it to the small buttons above', () => {
  const p = titlePage();
  const episodes = new El('button', { role: 'tab', 'aria-label': 'Episodes' }, [72, 1014, 82, 66]);
  p.document.body.add(episodes);
  episodes.focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Go ad free');
});

test('arrows: a checkbox moved off the screen and drawn by its label is reached by its label, and OK ticks it', () => {
  const p = seasonPage();
  p.episodes.focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Season selector');
  assert.ok(p.label.scrolled, 'the label is scrolled into view, not the box far off the screen');
  const ok = press(p, 'Enter');
  assert.equal(p.box.clicks, 1, 'OK ticks it, as Space would');
  assert.ok(ok.prevented && ok.stopped);
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Episodes');
  press(p, 'Enter');
  assert.equal(p.box.clicks, 1, 'OK anywhere else is left to the page');
});

// A mouse pointer resting over the page: as the arrows scroll the page, Prime Video's tiles pass under it and open
// their hover cards, which took the focus from the tile the arrows had reached (to the page body, so the next press
// started again at the top) and made the rows grow (measured 2026-11-15 in the dev launcher and in Edge).
const mouse = (p, x, y) => { for (const h of p.handlers) if (h.type === 'mousemove') h.fn({ screenX: x, screenY: y, isTrusted: true }); };
const ignoresPointer = (p) => p.document.documentElement.classList.contains('tv-keys')
  && p.document.head.children.some(s => /html\.tv-keys \* \{ pointer-events: none !important; \}/.test(s.textContent || ''));

test('arrows: while the arrows are in use the page ignores a mouse pointer resting over it', () => {
  const p = primeHome();
  assert.equal(ignoresPointer(p), false, 'not before any key');
  press(p, 'ArrowDown');
  assert.equal(ignoresPointer(p), true);
  press(p, 'ArrowDown');
  assert.equal(p.document.head.children.length, 1, 'one style, however many keys');
});

test('arrows: moving the mouse gives the page the pointer back; a mouse event that does not move does not', () => {
  const p = primeHome();
  mouse(p, 500, 400);
  press(p, 'ArrowDown');
  mouse(p, 500, 400);
  assert.equal(ignoresPointer(p), true, 'the pointer did not move');
  mouse(p, 503, 400);
  assert.equal(p.document.documentElement.classList.contains('tv-keys'), false);
  press(p, 'ArrowDown');
  assert.equal(ignoresPointer(p), true, 'and the arrows take it again');
});

test('arrows: the player keeps the pointer, which shows its controls', () => {
  const p = titlePage();
  p.trailer.focus();
  press(p, 'ArrowDown');
  assert.equal(ignoresPointer(p), true);
  p.showPlayer();
  press(p, ' ');
  assert.equal(p.document.documentElement.classList.contains('tv-keys'), false);
});

// Prime Video adds rows only as the page nears its end. Pressing quickly, Down from the last row there was went to
// the footer's link some 3,900 px further down, out of sight, and the rows then loaded between (measured 2026-11-15).
test('arrows: Up and Down never jump more than a screen; with nothing nearer the page scrolls on and the focus stays', () => {
  const p = primeHome();
  const footer = new El('a', { href: '/terms', 'aria-label': 'Terms' }, [550, 4500, 171, 19]);
  p.document.body.add(footer);
  p.low[1].focus();
  const ev = press(p, 'ArrowDown');
  assert.equal(focused(p), 'The Mongoose', 'the focus stays');
  assert.ok(ev.prevented, 'and the page does not scroll by itself');
  assert.equal(p.scrolls.length, 1);
  assert.ok(p.scrolls[0].top > 0 && p.scrolls[0].top <= 720 / 2, 'the page is scrolled down a little: ' + JSON.stringify(p.scrolls[0]));
  footer.rect = [550, 1200, 171, 19];
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Terms', 'within a screen it is reached as usual');
  assert.equal(p.scrolls.length, 1);
});


// Down reached the footer while it was the end of the page; Prime then added rows above it, so the focus sat some
// 3,400 px below the screen and the next presses only scrolled toward it (measured 2026-11-15).
test('arrows: with the focus far out of sight (the page grew under it), a press starts again from what is on screen', () => {
  const fresh = primeHome();
  press(fresh, 'ArrowDown');
  const p = primeHome();
  const footer = new El('a', { href: '/terms', 'aria-label': 'Terms' }, [550, 4500, 171, 19]);
  p.document.body.add(footer);
  footer.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), focused(fresh), 'as the first press on that screen');
  assert.equal(p.scrolls.length, 0);
});

test('arrows: an item just out of sight, such as the next tile of a row while it slides in, is still where a press starts', () => {
  const p = homePage();
  p.top.tiles[5].focus();   // A6, off the right edge of the screen
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'A7');
});

// A held arrow repeats every 30 ms or so, and quick presses come faster than a smooth scroll: the focus ran ahead of
// the screen, and the rule that starts again from the screen when the focus is far out of sight sent Up round in a
// circle for two seconds (the owner's test in the dev launcher, 2026-11-15 17:37:31).
test('arrows: the focus running ahead of the scroll is still where the next press starts', () => {
  const p = primeHome();
  const more = [1089, 1323, 1557].map((y, i) => new El('a', { href: '/r' + i, tabindex: -1, 'aria-label': 'Row ' + (i + 3) }, [348, y, 280, 158]));
  p.document.body.add(...more);
  p.top[1].focus();
  for (let i = 0; i < 4; i++) press(p, 'ArrowDown');   // the fake page never scrolls: Row 5 is far below the screen
  assert.equal(focused(p), 'Row 5');
});

test('arrows: the page growing under the focus the arrows put there still counts as out of sight', () => {
  const fresh = primeHome();
  press(fresh, 'ArrowDown');
  const p = primeHome();
  const footer = new El('a', { href: '/terms', 'aria-label': 'Terms' }, [400, 1100, 171, 19]);
  p.document.body.add(footer);
  p.low[1].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Terms', 'the end of the page, for now');
  footer.rect = [400, 4500, 171, 19];   // rows added above it
  press(p, 'ArrowDown');
  assert.equal(focused(p), focused(fresh));
});

test('arrows: a lone press scrolls smoothly; a quick one, or a held key, scrolls at once so the screen keeps up', () => {
  const p = homePage();
  p.top.tiles[0].focus();
  press(p, 'ArrowRight');
  assert.equal(p.top.tiles[1].scrolled.behavior, 'smooth');
  p.tick = 120;
  press(p, 'ArrowRight');
  assert.equal(p.top.tiles[2].scrolled.behavior, 'instant');
  p.tick = 1000;
  press(p, 'ArrowRight');
  assert.equal(p.top.tiles[3].scrolled.behavior, 'smooth');
});


// Prime's episode cards (measured 2026-11-15 on The Legend of Vox Machina at 1920 x 1080): each one's only target is
// its play link, laid over the picture at opacity 0 (Prime fades it in under the pointer). Its tiles carry a hover
// button at opacity 0 too, which is not a target.
test('arrows: a link at opacity 0 laid over a card is a target; a button at opacity 0 is not', () => {
  const p = seasonPage();
  const play = new El('a', { href: '/detail/x?autoplay=1', 'data-testid': 'episodes-playbutton', role: 'button', 'aria-label': 'Play episode 1' }, [72, 1168, 422, 238], { opacity: '0' });
  const hover = new El('button', { 'aria-label': 'Hover card' }, [518, 1168, 422, 238], { opacity: '0' });
  p.document.body.add(new El('li', {}, [72, 1144, 422, 406]).add(play), hover);
  p.episodes.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Play episode 1');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Play episode 1', 'not the hover button beside it');
});

// With nothing under the Episodes tab that the arrows saw, Down scrolled the page until the tab lay above the menu
// bar fixed to the screen, and then went into the bar; the next Down came back to the page (the owner's test,
// 2026-11-15 17:42:31).
test('arrows: Down never goes from the page into a bar fixed to the screen', () => {
  const p = primeHome();
  const walk = (e) => { for (const k of e.children) { if (k.style.position !== 'fixed') { k.rect = [k.rect[0], k.rect[1] - 3000, k.rect[2], k.rect[3]]; walk(k); } } };
  walk(p.document.body);
  p.top[1].rect = [348, -213, 280, 158];   // scrolled up past the bar
  p.top[1].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Love in Disguise');
  assert.equal(p.scrolls.length, 1, 'the page moves on instead');
  // Down from the bar into the page: the test of the banner slides at opacity 0 (Sports, then the Pacers title).
});

// Prime's title page fades its details (title, buttons, season selector) out a few seconds after its trailer starts,
// and brings them back on activity. The arrows took every key before Prime saw it, so the details stayed hidden and
// at opacity 0 nothing could take the focus (owner, 2026-11-15; a scripted mouse move brings them back, measured).
test('arrows: every arrow tells the page someone is there, with a scripted mouse move that keeps the remote mode', () => {
  const p = primeHome();
  mouse(p, 500, 400);
  p.top[1].focus();
  press(p, 'ArrowDown');
  assert.ok((p.document.body.events || []).some(m => m.startsWith('mousemove@')), 'a mouse move on the page');
  for (const h of p.handlers) if (h.type === 'mousemove') h.fn({ screenX: 0, screenY: 0, isTrusted: false });
  assert.equal(ignoresPointer(p), true, 'a scripted move is not the mouse moving');
});

// With an episode focused, Prime opens its focus card, which puts the episode's Download button in the picture's top
// right corner: Up and Down from the episode went to it (owner's test, 2026-11-15 18:39).
function episodesPage() {
  const p = seasonPage();
  const related = new El('button', { role: 'tab', 'aria-label': 'Related' }, [182, 1014, 71, 66]);
  const details = new El('button', { role: 'tab', 'aria-label': 'Details' }, [281, 1014, 65, 66]);
  p.episodes.attrs['aria-selected'] = 'true';
  related.attrs['aria-selected'] = 'false';
  details.attrs['aria-selected'] = 'false';
  const ep = (n, x, y) => new El('li', {}, [x, y - 24, 426, 406]).add(
    new El('a', { href: '/play/' + n, 'data-testid': 'episodes-playbutton', 'aria-label': 'Episode ' + n }, [x, y, 426, 240]),
    new El('a', { href: 'web+primevideo://' + n, 'aria-label': 'Download ' + n }, [x + 370, y + 8, 48, 48], { display: 'none' }));
  p.document.body.add(related, details, ep(1, 72, 1168), ep(2, 522, 1168), ep(5, 72, 1600), ep(6, 522, 1600));
  // Only the episode in focus shows its Download button, in its focus card.
  const all = (label) => p.document.body.querySelectorAll('*').find(e => e.getAttribute('aria-label') === label)
    || [...function* walk(e) { for (const k of e.children) { yield k; yield* walk(k); } }(p.document.body)].find(e => e.getAttribute('aria-label') === label);
  p.open = (n) => { all('Download ' + n).style.display = 'block'; all('Episode ' + n).focus(); };
  return p;
}

test('arrows: an item laid over the one in focus (a button in its corner) is not above, below or beside it', () => {
  const p = episodesPage();
  const find = (label) => p.document.body.querySelectorAll('*').find(e => e.getAttribute('aria-label') === label);
  p.open(1);
  press(p, 'ArrowUp');
  assert.notEqual(focused(p), 'Download 1');
  p.open(1);
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Episode 2', 'not its own Download button on the way');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Episode 5', 'the next row of episodes, at its left');
});

test('arrows: Up or Down into a row of tabs lands on the selected tab', () => {
  const p = episodesPage();
  const find = (label) => p.document.body.querySelectorAll('*').find(e => e.getAttribute('aria-label') === label);
  p.open(2);
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Episodes');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Related', 'along the tabs, one at a time as before');
});

// The remote's 3-lines key (the launcher sends 'tv-menu'): Prime Video's hover card, with Resume, the trailer, its
// watchlist and hide buttons, opens only under a mouse resting on a tile (owner, 2026-11-15). Measured: a scripted
// hover opens it within 200 ms, and a scripted leave closes it.
function hoverPage() {
  const p = primeHome();
  const tile = p.top[1];   // Love in Disguise, 348,621 280x158
  const card = [
    new El('a', { href: '/detail/love', 'aria-label': 'Card picture' }, [330, 600, 320, 180]),
    new El('a', { href: '/play/love', 'aria-label': 'Resume' }, [368, 790, 200, 50]),
    new El('button', { 'aria-label': 'Trailer' }, [580, 790, 50, 50]),
  ];
  for (const c of card) c.style.display = 'none';
  p.document.body.add(...card, new El('a', { href: '/beside', 'aria-label': 'Beside' }, [100, 790, 100, 50]));
  tile.dispatchEvent = function (e) {
    (this.events = this.events || []).push(e.type);
    if (e.type === 'mouseover') for (const c of card) c.style.display = 'block';
    if (e.type === 'mouseleave') for (const c of card) c.style.display = 'none';
    return true;
  };
  return Object.assign(p, { tile, card });
}
const menu = (p) => { for (const h of p.handlers) if (h.type === 'tv-menu') h.fn(new Event('tv-menu')); };

test('arrows: the menu key hovers the item in focus and moves the focus into the card it opens', () => {
  const p = hoverPage();
  p.tile.focus();
  menu(p);
  assert.ok(['pointerover', 'mouseover', 'mouseenter', 'mousemove'].every(t => p.tile.events.includes(t)), p.tile.events.join());
  p.runTimers();
  assert.equal(focused(p), 'Resume', 'the first of the card, not its picture over the tile');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Trailer');
  assert.ok(!p.tile.events.includes('mouseleave'), 'moving inside the card keeps it open');
});

test('arrows: the menu key again closes the card and gives the focus back to the item', () => {
  const p = hoverPage();
  p.tile.focus();
  menu(p);
  p.runTimers();
  menu(p);
  assert.ok(['mouseout', 'mouseleave', 'pointerleave'].every(t => p.tile.events.includes(t)));
  assert.equal(focused(p), 'Love in Disguise');
});

test('arrows: an arrow out of the card closes it', () => {
  const p = hoverPage();
  p.tile.focus();
  menu(p);
  p.runTimers();
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Beside');
  assert.ok(p.tile.events.includes('mouseleave'));
});

test('arrows: the menu key on an item with no hover card leaves things as they were', () => {
  const p = primeHome();
  p.top[0].focus();
  menu(p);
  p.runTimers();
  assert.equal(focused(p), 'LOL');
  p.document.activeElement = p.document.body;
  menu(p);
  p.runTimers();
  assert.equal(p.document.activeElement, p.document.body, 'nothing focused: nothing to hover');
});

// Prime Video's player as measured on 2026-11-15 at 1920 x 1080 (Vox Machina S1, near an episode's end): the layer
// fixed over the title page, its controls drawn only after pointer activity (none in the page while idle), a top bar,
// a bottom row (skip back, pause, skip forward), Next Episode at the bottom right and the Next Up card's Hide above
// it. In the player Prime takes Left and Right to seek and Up and Down for its own volume, so no key reached a button.
function playerPage(opts) {
  const p = titlePage(opts);
  p.showPlayer();
  const controls = new El('div', {}, [0, 0, 1920, 1080], { display: 'none' });
  const b = (label, rect) => new El('button', { 'aria-label': label }, rect);
  const close = b('Close player', [38, 29, 61, 61]), subtitles = b('Turn on subtitles', [1517, 29, 61, 61]);
  const back10 = b('Skip back 10 seconds', [844, 983, 61, 61]), pause = b('Pause', [919, 973, 82, 82]);
  const fwd10 = b('Skip forward 10 seconds', [1015, 983, 61, 61]), nextEp = b('Next Episode', [1694, 989, 174, 49]);
  const hide = b('Hide', [1823, 813, 58, 23]);
  p.layer.add(controls.add(close, subtitles, back10, pause, fwd10, nextEp, hide));
  Object.assign(p, { controls, close, subtitles, back10, pause, fwd10, nextEp, hide });
  p.showControls = () => { controls.style.display = 'block'; };
  p.inside.focus();
  return p;
}
const kept = (ev) => ev.prevented && ev.stopped;

test('player: Up or Down picks the button nearest the bottom middle, and the player never sees the key', () => {
  for (const key of ['ArrowDown', 'ArrowUp']) {
    const p = playerPage();
    p.showControls();
    const ev = press(p, key);
    assert.ok(kept(ev), key + ' is not the player volume');
    assert.equal(focused(p), 'Pause', key);
  }
});

test('player: with the controls not drawn yet, Up or Down shows them and picks once they are there', () => {
  const p = playerPage();
  const ev = press(p, 'ArrowDown');
  assert.ok(kept(ev));
  assert.ok((p.document.body.events || []).some(m => m.startsWith('mousemove@')), 'the pointer nudge that brings the controls');
  assert.equal(focused(p), 'Rating', 'nothing to pick yet');
  p.showControls();
  p.runTimers();
  assert.equal(focused(p), 'Pause');
});

test('player: with a button picked, the arrows move between the buttons and the player never sees them', () => {
  const p = playerPage();
  p.showControls();
  press(p, 'ArrowDown');
  const steps = [['ArrowRight', 'Skip forward 10 seconds'], ['ArrowRight', 'Next Episode'], ['ArrowUp', 'Hide'],
    ['ArrowDown', 'Next Episode'], ['ArrowLeft', 'Skip forward 10 seconds'], ['ArrowLeft', 'Pause'], ['ArrowLeft', 'Skip back 10 seconds']];
  for (const [key, want] of steps) {
    const ev = press(p, key);
    assert.ok(kept(ev), key);
    assert.equal(focused(p), want, key);
  }
});

test('player: OK presses the picked button, and the player never sees the key', () => {
  const p = playerPage();
  p.showControls();
  press(p, 'ArrowDown');
  press(p, 'ArrowRight');
  press(p, 'ArrowRight');
  const ev = press(p, 'Enter');
  assert.ok(kept(ev));
  assert.equal(p.nextEp.clicks, 1);
});

test('player: Up past the top row or Down past the bottom row goes back to watching, where Left and Right seek', () => {
  for (const [start, key] of [['close', 'ArrowUp'], ['pause', 'ArrowDown']]) {
    const p = playerPage();
    p.showControls();
    p[start].focus();
    assert.ok(kept(press(p, key)), key);
    assert.equal(p.document.activeElement, p.layer, key + ': the focus is on the player again');
    const ev = press(p, 'ArrowLeft');
    assert.equal(ev.prevented || ev.stopped, false, 'Left goes to the player, which seeks');
  }
});

test("player: while nothing is picked, Left, Right and OK are the player's; once the controls fade, so are they again", () => {
  const p = playerPage();
  p.showControls();
  for (const key of ['ArrowLeft', 'ArrowRight', 'Enter']) assert.equal(press(p, key).prevented, false, key);
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Pause');
  p.controls.style.display = 'none';
  const ev = press(p, 'ArrowRight');
  assert.equal(ev.prevented || ev.stopped, false, 'the controls faded: Right seeks');
  assert.equal(p.pause.clicks, undefined);
});

// Back from Prime's player (the launcher's Escape, PlayerEscape) left the focus on the page's body, so the next arrow
// started again at the top of the title page (measured 2026-11-21); the owner wants it on the Resume button.
const RESUME = '[data-testid="dp-atf-play-button"]';
const closedByBack = (p, { blurred = true } = {}) => {
  const ev = press(p, 'Escape');
  p.hidePlayer();
  // Chromium moves the focus off an element that is no longer shown; the first check may come before it does.
  if (blurred) p.document.activeElement = p.document.body;
  p.runTimers();
  return ev;
};

test('after the player: Back that closes the player layer puts the focus on the page button FocusAfterPlayer names', () => {
  for (const blurred of [true, false]) {
    const p = titlePage({ afterPlayer: RESUME });
    p.showPlayer();
    p.inside.focus();
    const ev = closedByBack(p, { blurred });
    assert.equal(ev.prevented || ev.stopped, false, 'Escape still goes to the player, which closes');
    assert.equal(focused(p), 'Play', blurred ? 'from the body' : 'from the hidden player');
    assert.equal(p.play.focusOpts.preventScroll, true);
    assert.equal(p.play.scrolled, null, 'on screen already: the page stays where it is');
  }
});

// Started from an episode card further down, the page was left scrolled there; scrolled only as far as showed it,
// Resume ended at the top edge of the screen, under Prime's fixed menu bar (measured 2026-11-21).
test('after the player: a button off the screen, or at its very edge, is scrolled to the middle as the arrows do', () => {
  for (const top of [-600, 1, 1500]) {
    const p = titlePage({ afterPlayer: RESUME });
    p.play.rect = [72, top, 348, 62];
    p.showPlayer();
    p.inside.focus();
    closedByBack(p);
    assert.equal(focused(p), 'Play', 'top ' + top);
    assert.equal(p.play.scrolled.block, 'center', 'top ' + top);
  }
});

// Prime redraws its title page after the player closes and drops the focus to the body again, about 100 ms after the
// script had put it on Resume (measured 2026-11-21: Resume at 281 ms, BODY at 361 ms after Escape).
test('after the player: a focus the page drops again within the next second or so is put back', () => {
  const p = titlePage({ afterPlayer: RESUME });
  p.showPlayer();
  p.inside.focus();
  closedByBack(p);
  assert.equal(focused(p), 'Play');
  p.document.activeElement = p.document.body;
  p.runTimers();
  assert.equal(focused(p), 'Play', 'put back');
  for (let i = 0; i < 5; i++) p.runTimers();
  assert.equal(p.timers.length, 0, 'and then it stops looking');
});

test('after the player: once the viewer moves on from it, it is left alone', () => {
  const p = titlePage({ afterPlayer: RESUME });
  p.showPlayer();
  p.inside.focus();
  closedByBack(p);
  press(p, 'ArrowDown');
  const moved = focused(p);
  assert.notEqual(moved, 'Play');
  p.runTimers();
  assert.equal(focused(p), moved);
  assert.equal(p.timers.length, 0);
});

test('after the player: OK on a picked button that closes the player (Close player) does the same', () => {
  const p = playerPage({ afterPlayer: RESUME });
  p.showControls();
  p.close.focus();
  press(p, 'Enter');
  assert.equal(p.close.clicks, 1);
  p.hidePlayer();
  p.document.activeElement = p.document.body;
  p.runTimers();
  assert.equal(focused(p), 'Play');
});

test('after the player: without FocusAfterPlayer the focus is left as the page leaves it', () => {
  const p = titlePage();
  p.showPlayer();
  p.inside.focus();
  closedByBack(p);
  assert.equal(p.document.activeElement, p.document.body);
  assert.equal(p.timers.length, 0);
});

test('after the player: a player layer still open after Escape is waited for a moment, then left alone', () => {
  const p = titlePage({ afterPlayer: RESUME });
  p.showPlayer();
  p.inside.focus();
  press(p, 'Escape');
  for (let i = 0; i < 5; i++) p.runTimers();
  assert.equal(p.timers.length, 0, 'it stops asking');
  assert.equal(focused(p), 'Rating');
  p.hidePlayer();
  p.runTimers();
  assert.equal(focused(p), 'Rating', 'a player closed much later is not its doing');
});

test('after the player: a focus the page or the viewer already put on an item is kept', () => {
  const p = titlePage({ afterPlayer: RESUME });
  p.showPlayer();
  p.inside.focus();
  press(p, 'Escape');
  p.hidePlayer();
  p.trailer.focus();
  p.runTimers();
  assert.equal(focused(p), 'Watch trailer');
});

test('after the player: a selector that matches nothing, or that the browser refuses, changes nothing and never throws', () => {
  for (const sel of ['[data-testid="gone"]', 'a[[']) {
    const p = titlePage({ afterPlayer: sel });
    p.document.querySelector = (s) => { if (s === 'a[[') throw new Error('SyntaxError'); return p.document.body.querySelectorAll(s)[0] || null; };
    p.showPlayer();
    p.inside.focus();
    closedByBack(p);
    assert.equal(p.document.activeElement, p.document.body, sel);
  }
});

test('player: a player page of its own (/play/) keeps Up and Down', () => {
  const p = homePage({ pathname: '/en-gb/play/0818ff05' });
  p.top.tiles[0].focus();
  const ev = press(p, 'ArrowDown');
  assert.equal(ev.prevented || ev.stopped, false);
});

// Prime draws its controls only for a real mouse move: a DevTools mouse move brought 13 buttons, scripted pointer and
// mouse events none (measured 2026-11-15). The page asks the launcher for one, at the middle of the screen.
test('player: each key in a player layer asks the launcher for a real mouse move, a pixel apart each time', () => {
  const p = playerPage();
  press(p, 'ArrowRight');
  press(p, 'ArrowDown');
  assert.equal(p.posted.length, 2);
  assert.equal(p.posted[0].tvPointer, 'wake');
  assert.ok(Math.abs(p.posted[0].x - 960) <= 2 && p.posted[0].y === 540, JSON.stringify(p.posted[0]));
  assert.notEqual(p.posted[0].x, p.posted[1].x);
});

test('player: no mouse move is asked for away from a player layer, or on a player page of its own', () => {
  const t = titlePage();
  t.trailer.focus();
  press(t, 'ArrowDown');
  const own = homePage({ pathname: '/en-gb/play/0818ff05' });
  press(own, 'ArrowRight');
  assert.deepEqual([t.posted, own.posted], [[], []]);
});

test('player: picking tries again a little later when the controls are slow to come', () => {
  const p = playerPage();
  press(p, 'ArrowDown');
  p.runTimers();
  assert.equal(focused(p), 'Rating', 'still nothing drawn at the first try');
  p.showControls();
  p.runTimers();
  assert.equal(focused(p), 'Pause');
});

// Prime draws no focus mark on its player buttons (the picked one measured outline none and a clear background,
// 2026-11-15), so a picked button was invisible: the launcher marks it.
test('player: the picked button carries the mark, which moves with it and goes when watching again', () => {
  const p = playerPage();
  p.showControls();
  press(p, 'ArrowDown');
  assert.ok(p.pause.hasAttribute('data-tv-pick'));
  assert.ok(p.document.head.children.some(c => /\[data-tv-pick\][^{]*\{[^}]*outline/.test(c.textContent || '')), 'a style draws it');
  press(p, 'ArrowRight');
  assert.ok(p.fwd10.hasAttribute('data-tv-pick') && !p.pause.hasAttribute('data-tv-pick'));
  press(p, 'ArrowDown');
  assert.equal(p.document.activeElement, p.layer);
  assert.ok(!p.fwd10.hasAttribute('data-tv-pick'));
});

// Netflix's home page as measured on 2026-11-21 (1920 x 1080, signed in): rows of cards (links, 250 wide every 256)
// moved by a transform inside a box that clips them (overflow clip), with "See previous titles" and "See more titles"
// buttons at opacity 0 at the box's edges, drawn only for a mouse. With nothing before the first card the left button
// measures nothing. A click on "See more titles" slides the row seven cards, so the card cut by the right edge becomes
// the first. OK on a card opens its detail panel, a dialog marked aria-modal, with Play first in it and the close
// button above it to the right, while the focus stays on the card behind. A privacy dialog, also aria-modal, is in the
// page all along and measures nothing. The player has its own page, /watch/<id>, whose video fills the screen in layers
// that are not fixed; Netflix focuses its player element and takes the arrows itself (Left and Right seek 10 s).
function netflixPage({ pathname = '/browse' } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const bar = new El('div', {}, [0, 0, 1920, 80], { position: 'fixed' });
  bar.add(new El('a', { href: '/browse', 'aria-label': 'Home' }, [160, 20, 76, 40]));
  const names = ['Young Sheldon', 'Avatar', 'Raw', 'War Machine', 'Wednesday', 'ONE PIECE', 'One Piece', 'Stranger Things',
    'The Middle', 'Black Clover', 'Stargate', 'Jujutsu Kaisen', '2 Broke Girls'];
  const scroller = new El('section', { 'data-uia': 'carousel-scroller' }, [0, 470, 1920, 141], { overflowX: 'clip', overflowY: 'clip' });
  const track = new El('div', {}, [0, 470, 1920, 141], { overflowX: 'clip', overflowY: 'clip' });
  const cards = names.map((n, i) => new El('a', { href: '/title/' + i, 'data-uia': 'standard-card', 'aria-label': n }, [60 + i * 256, 470, 250, 141]));
  track.add(...cards);
  const prev = new El('button', { 'aria-label': 'See previous titles', tabindex: -1 }, [0, 0, 0, 0], { opacity: '0' });
  const more = new El('button', { 'aria-label': 'See more titles' }, [1831, 512, 28, 56], { opacity: '0' });
  const shift = (by) => {
    for (const c of cards) c.rect = [c.rect[0] + by, c.rect[1], c.rect[2], c.rect[3]];
    prev.rect = cards[0].rect[0] < 0 ? [46, 512, 28, 56] : [0, 0, 0, 0];
  };
  more.click = function () { this.clicks = (this.clicks || 0) + 1; shift(-7 * 256); };
  prev.click = function () { this.clicks = (this.clicks || 0) + 1; shift(7 * 256); };
  scroller.add(track, prev, more);
  // A row with one card (a short My List), then a full row under it.
  const below = new El('a', { href: '/title/below', 'data-uia': 'standard-card', 'aria-label': 'Below' }, [60, 692, 250, 141]);
  const third = [1, 2, 3, 4, 5, 6, 7].map((n, i) => new El('a', { href: '/title/r3-' + n, 'data-uia': 'standard-card', 'aria-label': 'Third ' + n }, [60 + i * 256, 914, 250, 141]));
  // The privacy dialog, there all along: marked aria-modal, measuring nothing.
  const privacy = new El('div', { role: 'dialog', 'aria-modal': 'true' }, [0, 0, 0, 0]);
  privacy.add(new El('button', { 'aria-label': 'Close preference center' }, [0, 0, 0, 0]));
  body.add(bar, scroller, below, ...third, privacy);
  // The detail panel, added when OK opens it.
  const panel = new El('div', { role: 'dialog', 'aria-modal': 'true', tabindex: -1 }, [431, 32, 1058, 1900]);
  const play = new El('button', { 'data-uia': 'play-button', 'aria-label': 'Play' }, [483, 519, 92, 40]);
  const myList = new El('button', { 'aria-label': 'Add to My List' }, [585, 519, 40, 40]);
  const close = new El('button', { 'aria-label': 'Close' }, [1430, 46, 48, 48]);
  const episode = new El('a', { href: '/watch/1', 'aria-label': 'Episode 1' }, [479, 943, 962, 130]);
  panel.add(play, myList, close, episode);
  // The player page: Netflix's player element, focused, over a video filling the screen; nothing in it is fixed.
  const player = new El('div', { 'data-uia': 'player', tabindex: 0, 'aria-label': 'Player' }, [0, 0, 1920, 1080], { position: 'absolute' });
  const video = new El('video', { tabindex: -1 }, [0, -3, 1920, 1087], { position: 'absolute' });
  // Its controls, drawn only after a real mouse move (measured 2026-11-21): Back to Browse and Report at the top, a
  // timeline knob, then one bottom row with Pause at its left and Next episode on the right, inside a box Netflix
  // focuses itself after a key (controls-standard, tabindex 0).
  const button = (uia, label, x, y, w = 44, h = 44, more = {}) => new El('button', Object.assign({ 'data-uia': uia, 'aria-label': label }, more), [x, y, w, h]);
  const backToBrowse = button('control-nav-back', 'Back to Browse', 30, 30);
  const report = button('control-flag', 'Report a playback problem', 1838, 30);
  const knob = button('timeline-knob', 'Seek time scrubber', 69, 930, 15, 15, { tabindex: 0, role: 'slider' });
  const pause = button('control-play-pause-pause', 'Pause', 20, 979);
  const back10 = button('control-back10', 'Seek back', 102, 979);
  const fwd10 = button('control-forward10', 'Seek forward', 184, 979);
  const nextEpisode = button('control-next', 'Next episode', 1490, 979);
  const episodes = button('control-episodes', 'Episodes', 1572, 979);
  const controlsBox = new El('div', { 'data-uia': 'controls-standard', tabindex: 0, 'aria-label': 'Controls' }, [0, 927, 1920, 135]);
  controlsBox.add(knob, pause, back10, fwd10, nextEpisode, episodes);
  if (pathname.startsWith('/watch/')) { body.children.length = 0; body.add(player.add(video)); }
  const p = run(doc, pathname, { cards, prev, more, below, third, panel, play, myList, close, episode, player, video,
    backToBrowse, knob, pause, back10, fwd10, nextEpisode, controlsBox });
  p.openPanel = () => body.add(panel);
  p.showControls = () => player.add(backToBrowse, report, controlsBox);
  return p;
}

test('netflix: in the player (/watch/) Left, Right and OK stay Netflix\'s while no button is picked', () => {
  const p = netflixPage({ pathname: '/watch/80018499' });
  p.showControls();
  p.player.focus();
  for (const key of ['ArrowRight', 'ArrowLeft', 'Enter']) {
    const ev = press(p, key);
    assert.equal(ev.prevented || ev.stopped, false, key + ' goes on to Netflix, which seeks or pauses');
    assert.equal(focused(p), 'Player', key + ': the focus stays on the player');
  }
  // Netflix moves the focus to its controls box itself after a key: that box is not a picked button.
  p.controlsBox.focus();
  assert.equal(press(p, 'ArrowRight').prevented || false, false, 'still a seek');
});

// Owner, 2026-11-21: in Netflix's player Left and Right seek and Up and Down set the volume, so its on-screen
// controls (Next episode, Episodes, subtitles) could not be reached. As in Prime's player, Up or Down picks a button.
test('netflix: in the player Up or Down picks Pause first, not the nearest button, and Netflix never sees the key', () => {
  const p = netflixPage({ pathname: '/watch/80018499' });
  p.showControls();
  p.player.focus();
  const ev = press(p, 'ArrowDown');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Pause', 'Pause, so a stray OK does not skip to the next episode');
  assert.ok(p.pause.hasAttribute('data-tv-pick'));
  assert.ok(p.posted.some(m => m.tvPointer === 'wake'), 'the launcher is asked for a real mouse move, so the controls show');
});

test('netflix: in the player, with a button picked, Right moves along the buttons and OK presses one', () => {
  const p = netflixPage({ pathname: '/watch/80018499' });
  p.showControls();
  p.player.focus();
  press(p, 'ArrowDown');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Seek back');
  const ev = press(p, 'Enter');
  assert.ok(ev.prevented && ev.stopped, 'Netflix does not also get OK');
  assert.equal(p.back10.clicks, 1);
});

// Netflix keeps the focus on its play button: a script's focus() on another of its buttons does nothing (measured
// 2026-11-21), so the picked button is the marked one, not the focus.
test('netflix: in the player the arrows move the pick though Netflix keeps the focus on Pause, and OK presses the picked one', () => {
  const p = netflixPage({ pathname: '/watch/80018499' });
  p.showControls();
  for (const b of [p.back10, p.fwd10, p.nextEpisode]) b.focus = () => {};
  p.player.focus();
  press(p, 'ArrowDown');
  press(p, 'ArrowRight');
  assert.ok(p.back10.hasAttribute('data-tv-pick'), 'Seek back marked');
  press(p, 'ArrowRight');
  assert.ok(p.fwd10.hasAttribute('data-tv-pick') && !p.back10.hasAttribute('data-tv-pick'), 'then Seek forward');
  assert.equal(focused(p), 'Pause', 'the focus stayed where Netflix keeps it');
  assert.ok(p.document.head.children.some(c => /html:has\(\[data-tv-pick\]\) :focus:not\(\[data-tv-pick\]\) \{ outline: none/.test(c.textContent || '')),
    'its focus ring is hidden while another button is picked');
  const ev = press(p, 'Enter');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(p.fwd10.clicks, 1, 'the marked button is pressed');
  assert.equal(p.pause.clicks, undefined, 'not the focused one');
});

test('netflix: in the player Down past the bottom row goes back to watching, where Left and Right seek again', () => {
  const p = netflixPage({ pathname: '/watch/80018499' });
  p.showControls();
  p.player.focus();
  press(p, 'ArrowDown');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Player');
  assert.ok(!p.pause.hasAttribute('data-tv-pick'));
  assert.equal(press(p, 'ArrowLeft').prevented || false, false);
});

// Owner, 2026-11-21: Up or Down went to the item in the same column of the next row, so after a few Rights a row
// shorter than that was passed over, its one card never reached. A TV goes to the next row and starts at its left.
test('rows: Down from a card goes to the next row, even one with a single card at its left', () => {
  const p = netflixPage();
  p.cards[3].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Below', 'not the card under it two rows down');
});

test('rows: Up and Down land on the leftmost card of the next row, not the one in the same column', () => {
  const p = netflixPage();
  p.third[5].focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Below');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Third 1');
  press(p, 'ArrowRight');
  press(p, 'ArrowRight');
  press(p, 'ArrowUp');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Young Sheldon');
});

test('rows: the leftmost card wholly on screen, not one the row has slid half out at its left', () => {
  const p = netflixPage();
  p.cards[6].focus();
  press(p, 'ArrowRight');   // the row slides; One Piece is cut at the left edge now
  press(p, 'ArrowDown');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Stranger Things');
});

// Netflix's "Which languages do you like to watch series and films in?" (/profiles/languagesetup, shown once for a
// profile without them; measured 2026-11-21 at 1280 x 720): each language is a checkbox at opacity 0, 13 px square,
// drawn by the label beside it, with Next below. The arrows reached only Next and the page's links.
function languagePage() {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const langs = ['English', 'Čeština', 'Dansk', 'Deutsch'].map((n, i) => {
    const y = 205 + i * 45;
    const input = new El('input', { type: 'checkbox', 'aria-label': n }, [629, y, 13, 13], { opacity: '0' });
    input.type = 'checkbox';
    const label = new El('label', { for: 'lang' + i }, [650, y - 4, 120, 22]);
    input.labels = [label];
    return { input, label, row: new El('div', {}, [629, y - 4, 200, 22]).add(input, label) };
  });
  const next = new El('button', { 'aria-label': 'Next' }, [940, 648, 184, 48]);
  body.add(...langs.map(l => l.row), next);
  return run(doc, '/profiles/languagesetup', { langs, next });
}

test('arrows: checkboxes drawn by their labels at opacity 0 are reached by the labels, and OK ticks them', () => {
  const p = languagePage();
  p.next.focus();
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Deutsch', 'the language nearest above Next');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Dansk');
  const ev = press(p, 'Enter');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(p.langs[2].input.clicks, 1, 'ticked');
});

test('arrows: Left and Right move off a checkbox, which has no caret, to the language beside it', () => {
  const p = languagePage();
  const suomi = new El('input', { type: 'checkbox', 'aria-label': 'Suomi' }, [904, 205, 13, 13], { opacity: '0' });
  suomi.type = 'checkbox';
  suomi.labels = [new El('label', {}, [925, 201, 120, 22])];
  p.document.body.add(new El('div', {}, [904, 201, 200, 22]).add(suomi, suomi.labels[0]));
  p.langs[0].input.focus();
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Suomi');
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'English');
});

test('arrows: a button at opacity 0 is still never a target, though a checkbox with a label is', () => {
  const p = languagePage();
  const hidden = new El('button', { 'aria-label': 'Hidden' }, [940, 560, 184, 48], { opacity: '0' });
  p.document.body.add(hidden);
  p.next.focus();
  press(p, 'ArrowUp');
  assert.notEqual(focused(p), 'Hidden');
});

test('netflix: a page whose address only has "watch" in it is not the player', () => {
  const p = netflixPage({ pathname: '/browse/my-list/watchlist' });
  p.cards[0].focus();
  assert.ok(press(p, 'ArrowRight').prevented);
  assert.equal(focused(p), 'Avatar');
});

test('netflix: with the detail panel open and the focus behind it, the next press starts on the panel\'s first item, Play', () => {
  const p = netflixPage();
  p.cards[6].focus();
  p.openPanel();
  const ev = press(p, 'ArrowDown');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Play', 'the first item in the panel, not the close button higher up');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Add to My List', 'then the arrows move inside the panel');
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Episode 1');
});

test('netflix: a dialog marked aria-modal that measures nothing (a hidden privacy dialog) does not take the arrows', () => {
  const p = netflixPage();
  p.cards[0].focus();
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Avatar');
});

test('netflix: Right onto the card cut by the row\'s edge presses the row\'s own "See more titles", which slides it in', () => {
  const p = netflixPage();
  p.cards[6].focus();   // the 7th, the last card wholly in sight
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Stranger Things');
  assert.equal(p.more.clicks, 1, 'the row slid');
  assert.equal(p.cards[7].rect[0], 60, 'the cut card is now the first');
  assert.equal(JSON.stringify(p.cards[7].focusOpts), JSON.stringify({ preventScroll: true }));
  assert.equal(p.cards[7].scrolled, null, 'no scrollIntoView, which would scroll the clipping box behind the row\'s back');
});

test('netflix: after a slide, Right moves on along the cards in sight without pressing again; Left past the first slides back', () => {
  const p = netflixPage();
  p.cards[6].focus();
  press(p, 'ArrowRight');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'The Middle');
  assert.equal(p.more.clicks, 1);
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Stranger Things');
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'One Piece', 'the card before, out of sight to the left');
  assert.equal(p.prev.clicks, 1, '"See previous titles" slid it back');
  assert.equal(p.cards[6].rect[0], 1596);
});

test('netflix: Left from the first card, with nothing before it, stays put and presses nothing', () => {
  const p = netflixPage();
  p.cards[0].focus();
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Young Sheldon');
  assert.equal(p.prev.clicks, undefined);
});

test('netflix: Down never jumps to a card out of sight, and presses no row button', () => {
  const p = netflixPage();
  p.cards[0].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Below');
  assert.equal(p.more.clicks, undefined);
});

// Prime Video's search results as measured on 2026-11-21 (1920 x 1080, "batman", signed in): a row of tiles (links,
// 276 wide every 300) in a list that scrolls sideways inside a box that clips at the screen's edge, with the row's own
// "previous 5 titles" and "next 5 titles" buttons at its ends, shown (opacity 1, tabindex 0). The left one measures
// nothing while nothing lies before the first tile. A click on "next 5 titles" slides the row 1800 px, so the tile cut
// by the right edge becomes the first.
function primeSearch() {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const names = ['Gotham Knights', 'Batman & Robin', 'The Killing Joke', 'Mask of the Phantasm', 'SubZero', 'Batman Beyond',
    'Batman', 'Justice League', 'The Dark Knight Returns', 'The Long Halloween', 'Superman', 'Batwheels', 'Caped Crusader'];
  const box = new El('div', {}, [0, 463, 1905, 155], { overflowX: 'hidden', overflowY: 'hidden' });
  const list = new El('ul', { 'data-testid': 'card-container-list' }, [0, 463, 1905, 155], { overflowX: 'scroll', overflowY: 'auto' });
  const tiles = names.map((n, i) => new El('a', { href: '/detail/' + i, 'aria-label': n }, [72 + i * 300, 463, 276, 155]));
  // Each tile has a button of its own over it (opacity 0), and the tile in focus a hover card, a button wider than
  // the tile (opacity 1), all before the row's own buttons in the page. Measured with Batman Beyond focused.
  const items = [];
  list.add(...tiles.map((t, i) => {
    const own = new El('button', { 'aria-label': names[i] }, t.rect.slice(), { opacity: '0' });
    items.push(own, t);
    const li = new El('li', {}, t.rect.slice()).add(own, t);
    if (i === 5) { const card = new El('button', { 'aria-label': names[i] }, [1417, 419, 431, 242]); items.push(card); li.add(card); }
    return li;
  }));
  const prev = new El('button', { 'data-testid': 'left-arrow', 'aria-label': 'previous 5 titles', tabindex: -1 }, [0, 463, 0, 155]);
  const more = new El('button', { 'data-testid': 'right-arrow', 'aria-label': 'next 5 titles', tabindex: 0 }, [1857, 463, 48, 155]);
  const shift = (by) => {
    for (const t of items) t.rect = [t.rect[0] + by, t.rect[1], t.rect[2], t.rect[3]];
    const before = tiles[0].rect[0] < 0;
    prev.rect = [0, 463, before ? 48 : 0, 155];
    prev.attrs.tabindex = before ? 0 : -1;
  };
  more.click = function () { this.clicks = (this.clicks || 0) + 1; shift(-1800); };
  prev.click = function () { this.clicks = (this.clicks || 0) + 1; shift(1800); };
  box.add(list, prev, more);
  body.add(box);
  return run(doc, '/search/ref=atv_nb_sug', { tiles, prev, more });
}

test('prime search: Right onto the tile cut by the row\'s edge goes to the tile, not the row\'s "next 5 titles", and presses it', () => {
  const p = primeSearch();
  p.tiles[5].focus();   // Batman Beyond, the last tile wholly in sight
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Batman', 'the next tile, though the button lies nearer');
  assert.equal(p.more.clicks, 1, 'the row slid');
  assert.equal(p.tiles[6].rect[0], 72, 'the cut tile is now the first');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Justice League', 'and Right moves on along the row');
  assert.equal(p.more.clicks, 1);
});

test('prime search: Left from the first tile after a slide goes to the tile before, not "previous 5 titles", and slides back', () => {
  const p = primeSearch();
  p.tiles[5].focus();
  press(p, 'ArrowRight');
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Batman Beyond');
  assert.equal(p.prev.clicks, 1, '"previous 5 titles" slid it back');
  assert.equal(p.tiles[5].rect[0], 1572);
});

test('prime search: Right from the last tile of the row stays put, never on "next 5 titles", and presses nothing', () => {
  const p = primeSearch();
  p.more.click();
  p.more.click();   // the row at its end: the last tile wholly in sight, nothing after it, the button still shown
  p.tiles[12].focus();
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Caped Crusader');
  assert.equal(p.more.clicks, 2);
});

test('prime search: Right reaches the last tile when it lies under "next 5 titles", and presses the button to show it', () => {
  const p = primeSearch();
  p.more.click();
  for (const t of p.tiles) t.attrs.tabindex = -1;   // as Prime marks its tiles
  // Slid so the last tile is cut by the edge with the button over it (measured: tile 1674 to 1950, button 1857 to 1905).
  for (const t of p.tiles) t.rect = [t.rect[0] - 198, t.rect[1], t.rect[2], t.rect[3]];
  p.tiles[11].focus();   // Batwheels, 1374 to 1650
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Caped Crusader', 'a tile is not a banner image behind the row\'s own button');
  assert.equal(p.more.clicks, 2, 'the button slid the rest of the row in');
});

// Plex Web 4.163.0 as measured in the launcher on 2026-11-29 (1920 x 1080): a sidebar and a Collapse button at the top
// left (not fixed), the page content in a box that hides what spills sideways, and rows of posters in scrollers that
// scroll sideways and hide what spills up or down (overflow-x scroll, overflow-y hidden). A row builds the posters
// near the screen only, but those past its right edge are there. The title page has Play right of its poster. The
// player is a layer filling the screen (Player-fullPlayerContainer-<hash>, absolute, not fixed) holding the video and
// its buttons; minimised, the video sits in a bar at the bottom (Player-miniPlayerContainer-<hash>).
const PLEX_LAYER = '[class*="Player-fullPlayerContainer"]';
const PLEX_FIRST = '[data-testid="preplay-play"]';
const PLEX_EXPAND = '[data-testid="expandPlayerButton"]';
function plexPage({ title = false, player = null, playerLayer = PLEX_LAYER, focusFirst = PLEX_FIRST, playerExpand = PLEX_EXPAND, playerControls = null } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const collapse = new El('button', { 'aria-label': 'Collapse' }, [8, 12, 56, 40]);
  const home = new El('a', { href: '#!/', 'data-testid': 'sidebarHome', 'aria-label': 'Home' }, [8, 64, 260, 50]);
  const content = new El('div', { class: 'PageContent-pageContentScroller-dvaH3C' }, [268, 56, 1652, 1024], { overflowX: 'hidden', overflowY: 'auto' });
  const scroller = new El('div', { class: 'VirtualHubScroller-hubScroller-gv2_Qy' }, [268, 473, 1637, 300], { overflowX: 'scroll', overflowY: 'hidden' });
  const names = ['Die Hard 2', 'Jingle All the Way', 'Die Hard', 'Harry Potter', 'Home Alone 3', 'Shazam!', 'Iron Man 3',
    'Batman Returns', 'Harold & Kumar', 'Elf', 'Krampus', 'Gremlins'];
  const posters = names.map((n, i) => new El('a', { href: '#!/details/' + i, 'aria-label': n }, [308 + i * 195, 473, 165, 247]));
  scroller.add(...posters);
  content.add(scroller);
  const poster = new El('a', { href: '#!/poster', 'aria-label': 'Poster' }, [308, 154, 250, 375]);
  const play = new El('button', { 'data-testid': 'preplay-play', 'aria-label': 'Play' }, [606, 326, 94, 40]);
  const bookmark = new El('button', { 'aria-label': 'Add to Watchlist' }, [716, 326, 40, 40]);
  if (title) { content.children.length = 0; content.add(poster, play, bookmark); }
  body.add(collapse, home, content);
  // The player: the layer, its video, and its buttons along the bottom.
  const full = player === 'full';
  const layer = new El('div', { class: (full ? 'Player-fullPlayerContainer-wBDz23' : 'Player-miniPlayerContainer-mixkS9') },
    full ? [0, 0, 1920, 1080] : [0, 980, 1920, 100], { position: full ? 'absolute' : 'relative' });
  const video = new El('video', {}, full ? [0, 0, 1920, 1080] : [8, 992, 142, 80], { position: 'relative' });
  const b = (label, x) => new El('button', { 'aria-label': label }, [x, 1017, 30, 30]);
  const back10 = b('Skip Back 10 Seconds', 900), pause = b('Pause', 935), fwd30 = b('Skip Forward 30 Seconds', 970), close = b('Close Player', 1040);
  const minimise = new El('button', { 'aria-label': 'Minimise Player' }, [10, 20, 30, 30]);
  // In the bar, Expand Player lies over the video's thumbnail at opacity 0, for a mouse.
  const expand = new El('button', { 'data-testid': 'expandPlayerButton', 'aria-label': 'Expand Player' }, [8, 992, 142, 80], { opacity: '0' });
  if (player === 'mini') layer.add(expand);
  if (player) { layer.add(video, minimise, back10, pause, fwd30, close); body.add(new El('div', { class: 'PlayerContainer-container-DtCwJl' }, [0, 0, 1920, 1080]).add(layer)); }
  return run(doc, '/desktop/', { collapse, home, posters, scroller, content, poster, play, bookmark, layer, video, minimise, back10, pause, fwd30, close, expand },
    undefined, null, { playerLayer, focusFirst, playerExpand, playerControls });
}

// Owner, 2026-11-29: Right stopped at about the 9th poster, so the rest of every row was out of reach. The row's
// scroller hides what spills up or down, and that counted as cutting off the posters past its right edge.
test('plex: Right goes on past the screen edge along a row that scrolls sideways and hides only up and down', () => {
  const p = plexPage();
  p.posters[8].focus();   // Harold & Kumar, the last one showing (1868 to 2033)
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Elf', 'the poster past the edge, which Plex has already built');
  assert.equal(p.posters[9].scrolled && p.posters[9].scrolled.inline, 'nearest', 'scrolled into view, which scrolls the row');
  press(p, 'ArrowLeft');
  assert.equal(focused(p), 'Harold & Kumar');
});

test('plex: a box that hides what spills sideways still hides a tile it cuts off sideways (a hidden slide)', () => {
  const p = homePage();
  p.hero.focus();
  press(p, 'ArrowLeft');
  assert.notEqual(focused(p), 'Hidden slide');
});

// The title page opens with nothing focused, and the first press went to Collapse at the top left; Play took 5 to 7
// presses (2026-11-29).
test('plex: with FocusFirst, the first press on a title page lands on Play', () => {
  const p = plexPage({ title: true });
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Play');
});

test('plex: FocusFirst that matches nothing on the page (the home page) starts as before, at the top left', () => {
  const p = plexPage();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Collapse');
});

test('plex: without FocusFirst, the first press starts at the top left as before', () => {
  const p = plexPage({ title: true, focusFirst: null });
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Collapse');
});

test('plex: FocusFirst counts only when nothing has the focus, not after the viewer has moved', () => {
  const p = plexPage({ title: true });
  p.poster.focus();
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Play', 'Right from the poster, as before');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Add to Watchlist');
});

// In Plex's player the arrow script took every arrow: Left and Right did not seek, Up focused Minimise Player
// (2026-11-29). Plex's player is a layer that is not fixed, at the title page's own address; PlayerLayer names it.
test('plex: in the player named by PlayerLayer, Left and Right go on to Plex, which seeks', () => {
  const p = plexPage({ title: true, player: 'full' });
  for (const key of ['ArrowLeft', 'ArrowRight']) {
    const ev = press(p, key);
    assert.equal(ev.prevented || ev.stopped, false, key + ' reaches Plex');
  }
  assert.ok(p.posted.some(m => m.tvPointer === 'wake'), 'the launcher is asked for a mouse move, so the controls show');
});

test('plex: in the player Down picks Pause, the arrows move along the buttons, OK presses one', () => {
  const p = plexPage({ title: true, player: 'full' });
  const ev = press(p, 'ArrowDown');
  assert.ok(ev.prevented && ev.stopped, 'not the volume in Plex');
  assert.ok(p.pause.hasAttribute('data-tv-pick'), 'Pause (Play while paused), so OK resumes a film paused by Home');
  press(p, 'ArrowLeft');
  assert.ok(p.back10.hasAttribute('data-tv-pick'));
  const ok = press(p, 'Enter');
  assert.ok(ok.prevented && ok.stopped);
  assert.equal(p.back10.clicks, 1);
});

test('plex: without PlayerLayer the player is not one, and the arrows move the focus as on a page', () => {
  const p = plexPage({ title: true, player: 'full', playerLayer: null });
  assert.ok(press(p, 'ArrowLeft').prevented, 'taken, as before the setting');
});

test('plex: minimised to the bar at the bottom, the video is not a player, and the arrows browse the page', () => {
  const p = plexPage({ title: true, player: 'mini' });
  p.poster.focus();
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented);
  assert.equal(focused(p), 'Play');
});

// Plex opens new playback in the state its player is in: in its bar at the bottom while that bar is open (a film
// restored from the last visit, or one left playing with Back), and its Expand Player button there is at opacity 0,
// for a mouse, so the remote could not open the full player (2026-11-29). Plex takes a script's pointer press on it,
// not a click() or a script's Enter (measured).
const playEvent = (p, target) => { for (const h of p.handlers) if (h.type === 'play') h.fn({ type: 'play', target }); };
const pressed = (b) => ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'].every(t => (b.events || []).some(e => e.startsWith(t + '@')));

test('plex: playback starting in the bar after the viewer\'s OK opens the full player, with a pointer press on Expand Player', () => {
  const p = plexPage({ title: true, player: 'mini' });
  assert.ok(p.handlers.some(h => h.type === 'play' && h.capture), 'listens for play on window, in the capture phase (play does not bubble)');
  p.play.focus();
  press(p, 'Enter');
  playEvent(p, p.video);
  assert.ok(pressed(p.expand), 'pressed as a mouse would');
  playEvent(p, p.video);
  assert.equal(p.expand.events.filter(e => e.startsWith('click@')).length, 1, 'once per OK');
});

test('plex: playback the viewer did not start with OK (left playing in the bar by Back, the next advert) stays in the bar', () => {
  const p = plexPage({ title: true, player: 'mini' });
  playEvent(p, p.video);
  assert.equal(p.expand.events, undefined);
  press(p, 'ArrowDown');
  playEvent(p, p.video);
  assert.equal(p.expand.events, undefined, 'an arrow is not OK');
});

test('plex: playback starting long after the OK stays in the bar', () => {
  const p = plexPage({ title: true, player: 'mini' });
  press(p, 'Enter');
  p.clock += 20000;
  playEvent(p, p.video);
  assert.equal(p.expand.events, undefined);
});

test('plex: without PlayerExpand, or with the player already full, nothing is pressed', () => {
  const p = plexPage({ title: true, player: 'mini', playerExpand: null });
  press(p, 'Enter');
  playEvent(p, p.video);
  assert.equal(p.expand.events, undefined);
  const full = plexPage({ title: true, player: 'full' });
  const expand = new El('button', { 'data-testid': 'expandPlayerButton' }, [8, 992, 142, 80], { opacity: '0' });
  full.document.body.add(expand);
  press(full, 'Enter');
  playEvent(full, full.video);
  assert.equal(expand.events, undefined, 'the full player needs no expanding');
});

// Resume on the film already in the bar starts nothing: Plex leaves it paused there, so no video starts (2026-11-29).
test('plex: OK on Play that starts nothing, with the film in the bar, opens the full player a moment later', () => {
  const p = plexPage({ title: true, player: 'mini' });
  p.play.focus();
  press(p, 'Enter');
  assert.equal(p.expand.events, undefined, 'not at once');
  p.runTimers();
  assert.ok(pressed(p.expand));
});

test('plex: OK on Play that opens Plex\'s Resume choice (the focus moves into it) leaves the bar alone', () => {
  const p = plexPage({ title: true, player: 'mini' });
  p.play.focus();
  press(p, 'Enter');
  p.bookmark.focus();   // stands in for Plex's "Resume from" choice taking the focus
  p.runTimers();
  assert.equal(p.expand.events, undefined);
});

test('plex: OK on anything but the FocusFirst button leaves the bar alone', () => {
  const p = plexPage({ title: true, player: 'mini' });
  p.poster.focus();
  press(p, 'Enter');
  p.runTimers();
  assert.equal(p.expand.events, undefined);
});

test('plex: OK on Play whose film then starts presses Expand Player once, not again a moment later', () => {
  const p = plexPage({ title: true, player: 'mini' });
  p.play.focus();
  press(p, 'Enter');
  playEvent(p, p.video);
  p.runTimers();
  assert.equal(p.expand.events.filter(e => e.startsWith('click@')).length, 1);
});

// Plex's sign-in (app.plex.tv/auth) holds its buttons in a frame of its own (app.plex.tv/auth-form), and the focus stays
// on the outer page's body, so the remote's arrows found nothing: Continue with Google, Apple or Email needed the air
// mouse (owner, 2026-11-29; measured in a fresh profile). The frame has its own copy of the script, which takes the
// keys once the focus is inside.
function signInPage({ crossOrigin = false, hidden = false } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const inner = new El('body');
  const innerDoc = { body: inner, documentElement: new El('html'), querySelectorAll: (s) => inner.querySelectorAll(s) };
  innerDoc.documentElement.add(inner);
  // Inside the frame, measured from its own top left (the frame is 440 x 443 at 740, 369).
  const terms = new El('a', { href: '/terms', 'aria-label': 'Terms of Service' }, [180, 175, 110, 20]);
  const google = new El('button', { 'aria-label': 'Continue with Google' }, [0, 239, 440, 50]);
  const apple = new El('button', { 'aria-label': 'Continue with Apple' }, [0, 306, 440, 50]);
  const email = new El('button', { 'aria-label': 'Continue with Email' }, [0, 373, 440, 50]);
  inner.add(terms, google, apple, email);
  const frame = new El('iframe', { src: 'https://app.plex.tv/auth-form/' }, hidden ? [0, 0, 0, 0] : [740, 369, 440, 443]);
  Object.defineProperty(frame, 'contentDocument', { get() { if (crossOrigin) throw new Error('Blocked a frame from accessing a cross-origin frame'); return innerDoc; } });
  body.add(frame);
  return run(doc, '/auth/', { frame, terms, google, apple, email });
}

test('frames: a press that finds nothing on the page goes into a visible frame from the same site, on its first button', () => {
  const p = signInPage();
  const ev = press(p, 'ArrowDown');
  assert.ok(ev.prevented);
  assert.equal(focused(p), 'Continue with Google', 'its first button, not the Terms of Service link in the text above');
});

test('frames: a frame from another site, or one that measures nothing, is left alone', () => {
  for (const opts of [{ crossOrigin: true }, { hidden: true }]) {
    const p = signInPage(opts);
    press(p, 'ArrowDown');
    assert.equal(p.document.activeElement, p.document.body, JSON.stringify(opts));
  }
});

test('frames: a page with items of its own keeps the arrows on them, never jumping into a frame', () => {
  const p = signInPage();
  const own = new El('button', { 'aria-label': 'Own button' }, [100, 100, 200, 50]);
  p.document.body.add(own);
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Own button');
});

// Disney+'s new site (measured 2026-12-02 at the mini PC's 1280 x 720): after Back from a film, its player element
// stays in every page, fixed, holding a video of 1280 x 720 with no source and visibility hidden. It filled the
// window, so every page counted as an open player and the arrows moved nothing (owner, 2026-12-02).
function leftOverPlayer({ visibility = 'hidden' } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const tiles = ['T1', 'T2', 'T3'].map((n, i) => new El('a', { 'data-testid': 'set-item', 'aria-label': n }, [48 + i * 300, 147, 292, 426]));
  const layer = new El('dwp-player-everywhere', {}, [0, 0, 1280, 720], { position: 'fixed' });
  const video = new El('video', {}, [0, 0, 1280, 720], { visibility });
  body.add(...tiles, layer.add(video));
  return run(doc, '/en-gb/browse/entity-2fdd0e1d', { tiles, layer, video }, [1280, 720]);
}

test('arrows: a video left in a fixed layer but not shown (visibility hidden) is not a player, and the arrows browse the page', () => {
  const p = leftOverPlayer();
  p.tiles[0].focus();
  const ev = press(p, 'ArrowRight');
  assert.ok(ev.prevented && ev.stopped, 'the arrows take the key, as on any page');
  assert.equal(focused(p), 'T2');
  assert.equal(p.posted.length, 0, 'and the launcher is asked for no mouse move');
});

test('arrows: the same video shown is the player, which keeps its keys', () => {
  const p = leftOverPlayer({ visibility: 'visible' });
  p.tiles[0].focus();
  const ev = press(p, 'ArrowRight');
  assert.equal(ev.prevented || ev.stopped, false);
  assert.equal(focused(p), 'T1');
});

// Disney+'s new player (measured 2026-12-02 at 1280 x 720): the video is in dwp-player-everywhere, fixed, which cannot
// take the focus, and the controls are in another fixed element beside it, disney-web-player-ui, each in a shadow
// root of its own: a div (role button, tabindex 0, the label) round a button out of the tab order. A control Disney
// has turned off is marked aria-disabled with tabindex -1; the layouts not in use measure nothing; the title at the
// top is one such div round two buttons, Back and the title. Disney removes the controls from the layout when they
// fade. The player picker looked for buttons inside the video's layer only, found none, and kept Up and Down from the
// page (owner, 2026-12-02: the controls at the bottom cannot be reached). PlayerControls names the element.
const DISNEY_UI = 'disney-web-player-ui';
function disneyPlayer({ playerControls = DISNEY_UI } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const layer = new El('dwp-player-everywhere', {}, [0, 0, 1280, 720], { position: 'fixed' });
  layer.add(new El('video', {}, [0, 0, 1280, 720]));
  const ui = new El('disney-web-player-ui', {}, [0, 0, 1280, 720]);
  const control = (tag, label, rect, { off = false } = {}) => {
    const wrap = new El('div', { role: 'button', 'aria-label': label, tabindex: off ? -1 : 0, 'aria-disabled': String(off) }, rect, off ? { opacity: '0.4' } : {});
    const host = new El(tag, {}, rect);
    host.attachShadow().add(new El('info-tooltip', {}, rect).add(wrap.add(new El('button', { tabindex: -1 }, rect))));
    ui.add(host);
    return wrap;
  };
  // The title: one div round Back and the title.
  const titleBox = new El('div', { role: 'button', tabindex: 0, 'aria-label': 'Title box' }, [36, 36, 1168, 58]);
  const back = new El('button', { role: 'button', 'aria-label': 'BACK' }, [36, 36, 40, 40]);
  const title = new El('button', { tabindex: -1, 'aria-label': 'Title' }, [100, 36, 620, 58]);
  const titleHost = new El('title-bug', {}, [36, 36, 1168, 58]);
  titleHost.attachShadow().add(titleBox.add(back, title));
  ui.add(titleHost);
  const timeline = new El('div', { role: 'slider', tabindex: 0, 'aria-label': 'Timeline' }, [36, 583, 1154, 24]);
  const bar = new El('progress-bar', {}, [36, 583, 1154, 24]);
  bar.attachShadow().add(timeline);
  ui.add(bar);
  // A layout not in use: the same controls, measuring nothing.
  control('toggle-play-pause', 'Pause', [0, 0, 0, 0]);
  const skipBack = control('quick-rewind', 'Skip back 10 seconds', [548, 644, 32, 32], { off: true });
  const pause = control('toggle-play-pause', 'Pause', [616, 636, 48, 48]);
  const skipAhead = control('quick-fast-forward', 'Skip ahead 10 seconds', [700, 644, 32, 32], { off: true });
  const mute = control('toggle-mute-button', 'Mute', [1056, 644, 32, 32]);
  const playNext = control('play-next', 'PLAY NEXT', [1108, 644, 32, 32]);
  const settings = control('settings-modal-control', 'Settings', [1160, 644, 32, 32]);
  const fullScreen = control('toggle-fullscreen', 'Full screen', [1212, 644, 32, 32]);
  body.add(new El('div', {}, [0, 0, 1280, 720]).add(layer), new El('div', {}, [0, 0, 1280, 720], { position: 'fixed' }).add(ui));
  const p = run(doc, '/en-gb/play/cd8f1a21', { layer, ui, titleBox, back, title, timeline, skipBack, pause, skipAhead, mute, playNext, settings, fullScreen },
    [1280, 720], null, { playerControls });
  p.fadeControls = () => { ui.style.display = 'none'; };
  return p;
}
// The element with the focus, through shadow roots, by its label.
const deepFocused = (p) => { let a = p.document.activeElement; while (a && a.shadowRoot && a.shadowRoot.activeElement) a = a.shadowRoot.activeElement; return a === p.document.body ? 'body' : a.getAttribute('aria-label'); };
const picked = (e) => e.hasAttribute('data-tv-pick');

test('disney: in the new player Down picks Pause, though the buttons are outside the layer the video is in, in shadow roots', () => {
  const p = disneyPlayer();
  const ev = press(p, 'ArrowDown');
  assert.ok(kept(ev));
  assert.equal(deepFocused(p), 'Pause');
  assert.ok(picked(p.pause), 'the div with the label, not the bare button inside it');
  assert.match(p.pause.inline.outline || '', /3px solid #fff !important/, 'the mark is on the button itself: a page style does not reach into a shadow root');
});

test('disney: the arrows move along the buttons, past the ones Disney has turned off, and OK presses the one picked', () => {
  const p = disneyPlayer();
  press(p, 'ArrowDown');
  assert.ok(kept(press(p, 'ArrowLeft')));
  assert.equal(deepFocused(p), 'Pause', 'Skip back is off, and so is the button inside it');
  for (const want of ['Mute', 'PLAY NEXT', 'Settings']) {
    assert.ok(kept(press(p, 'ArrowRight')), want);
    assert.equal(deepFocused(p), want);
  }
  assert.ok(picked(p.settings));
  assert.equal(picked(p.pause), false);
  assert.equal(p.pause.inline.outline, undefined, 'the mark left the button it was on');
  assert.ok(kept(press(p, 'Enter')));
  assert.equal(p.settings.clicks, 1);
});

test('disney: Up reaches the timeline and the top row, where the box round Back and the title is not a button', () => {
  const p = disneyPlayer();
  press(p, 'ArrowDown');
  press(p, 'ArrowUp');
  assert.equal(deepFocused(p), 'Timeline');
  press(p, 'ArrowUp');
  assert.equal(deepFocused(p), 'Title');
  press(p, 'ArrowLeft');
  assert.equal(deepFocused(p), 'BACK');
});

test('disney: Down past the bottom row goes back to watching, though the layer cannot take the focus: Left and Right seek again', () => {
  const p = disneyPlayer();
  press(p, 'ArrowDown');
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(deepFocused(p), 'body', 'no button keeps the focus');
  assert.equal(picked(p.pause), false);
  const ev = press(p, 'ArrowRight');
  assert.equal(ev.prevented || ev.stopped, false, 'Right goes to Disney, which seeks');
});

test('disney: once the controls fade, Left, Right and OK are the player\'s again', () => {
  const p = disneyPlayer();
  press(p, 'ArrowDown');
  p.fadeControls();
  for (const key of ['ArrowLeft', 'ArrowRight', 'Enter']) assert.equal(press(p, key).prevented, false, key);
  assert.equal(p.pause.clicks, undefined);
});

test('disney: without PlayerControls nothing outside the layer is picked, as before', () => {
  const p = disneyPlayer({ playerControls: null });
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(deepFocused(p), 'body');
  assert.equal(picked(p.pause), false);
});

// Disney+'s home page (measured 2026-12-12 at the mini PC's 1280 x 720): the banner's trailer plays, muted, in the same
// dwp-player-everywhere element as a film, fixed and 1265 x 712 under the 64 px top bar, so it filled the window and
// the page counted as an open player. But the element is at z-index -20, behind the page, which is drawn over it, with
// the trailer's Unmute (in disney-web-player-ui) the only player button. Down from the open profile menu's first
// profile picked Unmute, and on the banner Right went into the player. In a film the same element is at z-index 61.
function disneyHome({ zIndex = '-20', menu = false } = {}) {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const nav = new El('nav', {}, [0, 0, 1265, 64], { position: 'fixed' });
  const profile = new El('button', { 'aria-label': 'Profile' }, [17, 1, 76, 64]);
  nav.add(profile);
  const profiles = menu ? ['Profile 1', 'Profile 2', 'Profile 3', 'Profile 4'].map((n, i) => new El('button', { role: 'menuitem', tabindex: -1, 'aria-label': n }, [17, 66 + i * 52, 238, 52])) : [];
  if (menu) nav.add(new El('ul', { role: 'menu' }, [17, 66, 238, 502]).add(...profiles));
  const details = new El('a', { href: '/en-gb/browse/entity-cac75c8f', 'aria-label': 'Details' }, [58, 653, 105, 48]);
  const watchlist = new El('button', { 'aria-label': 'Watchlist' }, [183, 653, 48, 48]);
  const layer = new El('dwp-player-everywhere', {}, [0, 64, 1265, 712], { position: 'fixed', zIndex, pointerEvents: 'none' });
  layer.add(new El('video', {}, [0, 64, 1265, 712]));
  const ui = new El('disney-web-player-ui', {}, [0, 64, 1265, 712]);
  const unmute = new El('div', { role: 'button', 'aria-label': 'Unmute', tabindex: 0 }, [1154, 137, 52, 52]);
  const host = new El('vibe-full-bleed-controls-overlay', {}, [1154, 137, 52, 52]);
  host.attachShadow().add(unmute.add(new El('button', { tabindex: -1 }, [1166, 149, 28, 28])));
  ui.add(host);
  body.add(nav, details, watchlist, new El('div', {}, [0, 64, 1265, 712]).add(layer), new El('div', {}, [0, 64, 1265, 712], { position: 'fixed' }).add(ui));
  return run(doc, '/en-gb/home', { profile, profiles, details, watchlist, layer, unmute }, [1280, 720], null, { playerControls: DISNEY_UI });
}

test('disney: the home page\'s trailer, behind the page (a fixed layer at z-index -20), is no player: the arrows browse the page', () => {
  const p = disneyHome();
  p.details.focus();
  const ev = press(p, 'ArrowRight');
  assert.ok(kept(ev), 'the arrows take the key, as on any page');
  assert.equal(deepFocused(p), 'Watchlist');
  assert.equal(picked(p.unmute), false);
  assert.equal(p.posted.length, 0, 'and the launcher is asked for no mouse move');
});

test('disney: with the trailer playing, Down in the open profile menu goes to the next profile, not the trailer\'s Unmute', () => {
  const p = disneyHome({ menu: true });
  p.profiles[0].focus();
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(deepFocused(p), 'Profile 2');
  assert.equal(picked(p.unmute), false);
});

test('disney: the same layer over the page (z-index 61, a film) is still the player, where Down picks its buttons', () => {
  const p = disneyHome({ zIndex: '61' });
  p.details.focus();
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(deepFocused(p), 'Unmute');
  assert.ok(picked(p.unmute));
});

// Plex's Playback Settings (measured 2026-12-02 at 1280 x 720; here on the fake page's 1920 x 1080): OK on the player's
// Settings button opens a panel inside the player layer, well to the left of the button, and OK on its Subtitles row
// opens the list of subtitles in a Menu-menuPortal element under the page's body, outside the layer, as buttons with
// role menuitem in a box that scrolls. The focus drops to the body. The arrows then moved between the panel's rows
// behind the list and never reached an entry (owner, 2026-12-02), and Up from Settings jumped over the panel to the
// top row. Plex takes a mouse press on an entry (mousedown, mouseup, click), not a script's click() (measured).
const PLEX_MENU = '[class*="Menu-menuPortal"]';
function plexSettings({ playerControls = PLEX_MENU } = {}) {
  const p = plexPage({ title: true, player: 'full', playerControls });
  const settings = new El('button', { 'aria-label': 'Settings' }, [1700, 1017, 30, 30]);
  const selectPlayer = new El('button', { 'aria-label': 'Select Player' }, [1750, 15, 48, 40]);
  p.layer.add(settings, selectPlayer);
  const quality = new El('button', { 'aria-label': 'Quality', 'aria-haspopup': 'true' }, [1000, 760, 127, 22]);
  const subtitles = new El('button', { 'aria-label': 'Subtitles', 'aria-haspopup': 'true' }, [1000, 820, 45, 22]);
  const autoPlay = new El('button', { 'aria-label': 'Auto Play' }, [1000, 880, 60, 22]);
  p.openPanel = () => { p.layer.add(quality, subtitles, autoPlay); };
  // The list: 14 entries of 51 px in a scroller 600 px high, so the last ones lie below its edge until scrolled to.
  const portal = new El('div', { class: 'Menu-menuPortal-EGqW0f' }, [1000, 150, 180, 616]);
  const scroller = new El('div', { class: 'Menu-menuScroller-XtY7Ni' }, [1000, 158, 165, 600], { overflowY: 'auto' });
  const entries = ['None', 'English Forced', 'English', 'English SDH', 'Arabic', 'Czech', 'Danish', 'German', 'Greek', 'Spanish', 'Finnish', 'Filipino', 'French', 'Hebrew']
    .map((n, i) => new El('button', { role: 'menuitem', 'aria-label': n }, [1000, 158 + i * 51, 165, 51]));
  portal.add(scroller.add(...entries));
  p.openMenu = () => { p.document.body.add(new El('div', {}, [0, 0, 0, 0]).add(portal)); p.document.activeElement = p.document.body; };
  p.closeMenu = () => { portal.holder.remove(); };
  Object.assign(p, { settings, selectPlayer, quality, subtitles, autoPlay, entries });
  // OK on the panel's Subtitles row, the list opening a moment later.
  p.openList = () => { p.openPanel(); subtitles.focus(); press(p, 'Enter'); p.openMenu(); p.runTimers(); };
  return p;
}
const pick = (p) => { const m = [p.settings, p.selectPlayer, p.quality, p.subtitles, p.autoPlay, p.pause, p.close, ...p.entries].filter(picked); return m.map(e => e.getAttribute('aria-label')).join(','); };

test('plex: OK on a setting that opens a list outside the player moves the pick into the list, on its first entry', () => {
  const p = plexSettings();
  p.openPanel();
  p.subtitles.focus();
  assert.ok(kept(press(p, 'Enter')));
  assert.equal(p.subtitles.clicks, 1);
  p.openMenu();
  p.runTimers();
  assert.equal(pick(p), 'None');
  assert.equal(focused(p), 'None');
});

test('plex: with the list open the arrows move along its entries only, and the entry picked is scrolled into view', () => {
  const p = plexSettings();
  p.openList();
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(pick(p), 'English Forced');
  assert.equal(p.entries[1].scrolled && p.entries[1].scrolled.block, 'nearest');
  assert.ok(kept(press(p, 'ArrowLeft')), 'Left is not Plex\'s seek while the list is open');
  assert.equal(pick(p), 'English Forced', 'and goes nowhere: the panel behind the list is not part of it');
  press(p, 'ArrowUp');
  assert.ok(kept(press(p, 'ArrowUp')));
  assert.equal(pick(p), 'None', 'Up from the first entry stays on it, not back to watching');
  for (let i = 0; i < 20; i++) assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(pick(p), 'Hebrew', 'Down runs to the last entry, below the list\'s edge, and stays there');
});

test('plex: OK on an entry presses it as a mouse does, and once the list has closed the pick is back on the setting', () => {
  const p = plexSettings();
  p.openList();
  press(p, 'ArrowDown');
  assert.ok(kept(press(p, 'Enter')));
  const got = (p.entries[1].events || []).map(e => e.split('@')[0]);
  for (const t of ['mousedown', 'mouseup', 'click']) assert.ok(got.includes(t), t);
  p.closeMenu();
  p.runTimers();
  assert.equal(pick(p), 'Subtitles');
  assert.equal(focused(p), 'Subtitles');
});

test('plex: a list open with nothing picked: Down starts on its first entry, not the one nearest the bottom of the screen', () => {
  const p = plexSettings();
  p.openPanel();
  p.openMenu();
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(pick(p), 'None');
});

test('plex: after OK on Settings, Up from it goes into the panel it opened, not over it to the top row', () => {
  const p = plexSettings();
  for (const key of ['ArrowDown', 'ArrowRight', 'ArrowRight', 'ArrowRight']) press(p, key);
  assert.equal(pick(p), 'Settings');
  press(p, 'Enter');
  assert.equal(p.settings.clicks, 1);
  p.openPanel();
  p.runTimers();
  assert.equal(pick(p), 'Settings', 'OK leaves the pick where it is');
  press(p, 'ArrowUp');
  assert.equal(pick(p), 'Auto Play', 'the panel\'s nearest row');
  press(p, 'ArrowUp');
  assert.equal(pick(p), 'Subtitles');
});

test('plex: Up from a button that opened nothing goes to the nearest button above, as before', () => {
  const p = plexSettings();
  p.openPanel();
  p.settings.focus();
  press(p, 'ArrowUp');
  assert.equal(pick(p), 'Select Player');
});

test('plex: with PlayerControls and no list open, the player\'s buttons are picked as before', () => {
  const p = plexSettings();
  assert.ok(kept(press(p, 'ArrowDown')));
  assert.equal(pick(p), 'Pause');
});

// Measured live in Disney+'s player (2026-12-02): OK pressed and let go at once on Settings opened its list and shut it
// again, because the key-up still reached the page, where Disney's button acts on it too.
const release = (p, key) => {
  const ev = { key, altKey: false, ctrlKey: false, metaKey: false, shiftKey: false, prevented: false, stopped: false,
    preventDefault() { this.prevented = true; }, stopImmediatePropagation() { this.stopped = true; } };
  for (const h of p.handlers) if (h.type === 'keyup') h.fn(ev);
  return ev;
};

test('player: the key-up of a key the picker took is kept from the page too; any other key-up goes on', () => {
  const p = playerPage();
  p.showControls();
  const left = release(p, 'ArrowLeft');
  assert.equal(left.prevented || left.stopped, false, 'nothing picked: Left was the player\'s, and so is its key-up');
  press(p, 'ArrowDown');
  assert.ok(kept(release(p, 'ArrowDown')), 'the Down that picked Pause');
  press(p, 'Enter');
  assert.ok(kept(release(p, 'Enter')), 'the OK that pressed it');
  const again = release(p, 'Enter');
  assert.equal(again.prevented || again.stopped, false, 'only once per press');
});

// Disney+'s Settings (measured 2026-12-02): OK on Settings shows a list of entries (role menuitem) above it; OK on its
// "Subtitles, Off" swaps that list for the subtitles, buttons with role radio, the chosen one aria-checked, under a
// header with Back and Close. Disney takes a mouse press on an entry.
function disneyLists() {
  const p = disneyPlayer();
  const part = (tag, attrs, rect) => { const e = new El(tag, attrs, rect), host = new El('settings-part', {}, rect, { display: 'none' }); host.attachShadow().add(e); p.ui.add(host); return e; };
  const menu = ['Subtitles, Off', 'Audio Options, English', 'Subtitle styling'].map((n, i) => part('button', { role: 'menuitem', 'aria-label': n }, [848, 391 + i * 64, 338, 56]));
  const header = [part('div', { role: 'button', tabindex: 0, 'aria-label': 'Back to Settings' }, [848, 228, 40, 40]), part('div', { role: 'button', tabindex: 0, 'aria-label': 'Close' }, [1161, 228, 40, 40])];
  const radios = ['Off', 'Dansk', 'English [CC]', 'Deutsch'].map((n, i) => part('button', { role: 'radio', 'aria-label': n, 'aria-checked': String(n === 'English [CC]') }, [848, 275 + i * 66, 349, 56]));
  const show = (list, on) => { for (const e of list) e.holder.host.style.display = on ? 'block' : 'none'; };
  p.showMenu = () => { show(menu, true); };
  p.showSubtitles = () => { show(menu, false); show(header.concat(radios), true); };
  return Object.assign(p, { menu, header, radios });
}

test('disney: OK on an entry that swaps its list for another moves the pick into the new list, on the entry chosen there', () => {
  const p = disneyLists();
  for (const key of ['ArrowDown', 'ArrowRight', 'ArrowRight', 'ArrowRight']) press(p, key);
  assert.equal(deepFocused(p), 'Settings');
  press(p, 'Enter');
  p.showMenu();
  p.runTimers();
  press(p, 'ArrowUp');
  press(p, 'ArrowUp');
  press(p, 'ArrowUp');
  assert.equal(deepFocused(p), 'Subtitles, Off');
  assert.ok(kept(press(p, 'Enter')));
  assert.ok((p.menu[0].events || []).some(e => e.startsWith('mousedown@')), 'pressed as a mouse does');
  p.showSubtitles();
  p.runTimers();
  assert.equal(deepFocused(p), 'English [CC]', 'the one marked as chosen, not the first');
  assert.ok(picked(p.radios[2]));
  press(p, 'ArrowUp');
  assert.equal(deepFocused(p), 'Dansk');
  assert.ok(kept(press(p, 'Enter')));
  assert.ok((p.radios[1].events || []).some(e => e.startsWith('mousedown@')));
});

// Plex does not remove its control bar when it fades: it slides it below the screen's edge, where its buttons still
// measure (seen live 2026-12-02: the bar at y 757 in a window 720 high). A button picked before that still counted as
// picked, so the next arrow moved an unseen pick and OK would have pressed an unseen button.
test('plex: once the control bar has slid off the screen, the button picked on it no longer holds the arrows or OK', () => {
  const p = plexPage({ title: true, player: 'full' });
  press(p, 'ArrowDown');
  assert.ok(picked(p.pause));
  for (const b of [p.back10, p.pause, p.fwd30, p.close]) b.rect[1] = 1117;
  for (const key of ['ArrowLeft', 'ArrowRight', 'Enter']) {
    const ev = press(p, key);
    assert.equal(ev.prevented || ev.stopped, false, key + ' goes to Plex');
  }
  assert.equal(p.pause.clicks, undefined);
  assert.equal(picked(p.back10) || picked(p.fwd30), false, 'the pick did not move along the unseen bar');
  for (const b of [p.back10, p.pause, p.fwd30, p.close]) b.rect[1] = 1017;
  assert.ok(kept(press(p, 'ArrowDown')), 'with the bar back, Down picks again');
  assert.ok(picked(p.pause));
});

// Back with a list open is the launcher's Escape (BackEscape), which closes the list (measured in Plex, 2026-12-02).
test('plex: Escape that closes the list gives the pick back to the setting that opened it', () => {
  const p = plexSettings();
  p.openList();
  press(p, 'ArrowDown');
  assert.equal(pick(p), 'English Forced');
  const ev = press(p, 'Escape');
  assert.equal(ev.prevented || ev.stopped, false, 'Escape goes on to Plex, which closes the list');
  p.closeMenu();
  p.runTimers();
  assert.equal(pick(p), 'Subtitles');
  assert.equal(focused(p), 'Subtitles');
});

test('plex: Escape with no list open, or a list that stays open, moves no pick', () => {
  const p = plexSettings();
  press(p, 'ArrowDown');
  press(p, 'Escape');
  p.runTimers();
  assert.equal(pick(p), 'Pause');
  const q = plexSettings();
  q.openList();
  press(q, 'Escape');
  q.runTimers();
  assert.equal(pick(q), 'None', 'the list is still there, and so is the pick in it');
});

// Plex's library page with its sort list open (measured 2026-12-12 at the box's 1280 x 720, a Movies library): the
// sidebar's links down the left, the header's All, Movies and By Release Date (buttons with aria-haspopup), the
// posters, and the list OK on By Release Date opens, in a Menu-menuPortal element under the page's body: links with
// role menuitem, 180 x 30, the chosen one marked only by a class (SelectedMenuItem-isSelected-...). Plex leaves the
// focus on the body, so Down went to the top bar's Collapse; and from an entry, Down went to the sidebar's Game
// Movies, which lies level with the next entry and is near enough its size to count as the same line (owner,
// 2026-12-12: the drop-down menus cannot be reached with the arrows).
function plexLibrary() {
  const body = new El('body');
  const doc = { body, documentElement: new El('html'), activeElement: body, fullscreenElement: null, querySelectorAll: (s) => body.querySelectorAll(s),
    elementFromPoint: () => body };
  doc.documentElement.add(body);
  const collapse = new El('button', { 'aria-label': 'Collapse' }, [8, 12, 56, 40]);
  const side = ['Home', 'Watchlist', 'Shared Movies', 'Shared TV Shows', 'Game Movies', 'Movies & Shows', 'Movies', 'Series']
    .map((n, i) => new El('a', { href: '#!/side/' + i, 'aria-label': n }, [8, 64 + i * 50, i ? 226 : 260, 50]));
  const library = new El('a', { href: '#!/library', 'aria-label': 'Movies library' }, [308, 69, 50, 41]);
  const all = new El('button', { 'aria-haspopup': 'true', 'aria-label': 'All' }, [308, 114, 32, 50]);
  const type = new El('button', { 'aria-haspopup': 'true', 'aria-label': 'Movies type' }, [355, 114, 62, 50]);
  const sort = new El('button', { 'aria-haspopup': 'true', 'aria-label': 'By Release Date' }, [432, 114, 120, 50]);
  const posters = ['Street Fighter', 'Spider-Man', 'The Odyssey', 'The Death of Robin Hood', 'Masters of the Universe']
    .map((n, i) => new El('a', { href: '#!/details/' + i, 'aria-label': n }, [308 + i * 195, 180, 165, 247]));
  const content = new El('div', {}, [268, 56, 1012, 664], { overflowX: 'hidden', overflowY: 'auto' }).add(library, all, type, sort, ...posters);
  body.add(collapse, ...side, content);
  const portal = new El('div', { class: 'Menu-menuPortal-EGqW0f' }, [433, 164, 180, 470], { position: 'absolute' });
  const scroller = new El('div', { class: 'Menu-menuScroller-XtY7Ni' }, [433, 172, 180, 454], { overflowX: 'hidden', overflowY: 'auto' });
  const entries = ['Title', 'Year', 'Release Date', 'Critic Rating', 'Audience Rating', 'Rating', 'Content Rating', 'Duration', 'Progress',
    'Plays', 'Date Added', 'Date Viewed', 'Resolution', 'Bitrate', 'Randomly']
    .map((n, i) => new El('a', { href: '#!/sort/' + i, 'data-testid': 'dropdownItem', role: 'menuitem', 'aria-label': n,
      class: 'SelectedMenuItem-menuItemContainer-PNDPtO' + (n === 'Release Date' ? ' SelectedMenuItem-isSelected-eBXyQi' : '') + ' MenuItem-menuItem-C_KBbX' },
    [433, 172 + i * 30, 180, 30]));
  portal.add(scroller.add(...entries));
  const p = run(doc, '/desktop/', { collapse, side, library, all, type, sort, posters, entries }, [1280, 720]);
  // OK on the sort button: Plex opens the list and leaves the focus on the body.
  p.openList = () => { body.add(portal); doc.activeElement = body; };
  p.closeList = () => { portal.remove(); doc.activeElement = body; };
  return p;
}

test('plex library: with a list open and nothing focused, a press starts on the list\'s chosen entry', () => {
  const p = plexLibrary();
  p.sort.focus();
  p.openList();
  const ev = press(p, 'ArrowDown');
  assert.ok(ev.prevented && ev.stopped);
  assert.equal(focused(p), 'Release Date', 'the chosen entry, not the top bar or the sidebar');
});

test('plex library: Up and Down in an open list move along its entries, not to the sidebar link level with one', () => {
  const p = plexLibrary();
  p.openList();
  p.entries[2].focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Critic Rating');
  press(p, 'ArrowUp');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Year');
  press(p, 'ArrowUp');
  press(p, 'ArrowUp');
  assert.equal(focused(p), 'Title', 'Up from the first entry stays on it');
  for (let i = 0; i < 20; i++) press(p, 'ArrowDown');
  assert.equal(focused(p), 'Randomly', 'Down runs to the last entry and stays there');
});

test('plex library: Left and Right in an open list stay in it', () => {
  const p = plexLibrary();
  p.openList();
  p.entries[2].focus();
  assert.ok(press(p, 'ArrowLeft').prevented);
  assert.equal(focused(p), 'Release Date');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'Release Date');
});

test('plex library: once the list has closed with nothing focused, a press goes back to the button that opened it', () => {
  const p = plexLibrary();
  p.library.focus();
  press(p, 'ArrowDown');
  press(p, 'ArrowRight');
  press(p, 'ArrowRight');
  assert.equal(focused(p), 'By Release Date');
  p.openList();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Release Date');
  p.closeList();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'By Release Date');
});

test('plex library: with no list open, Down from the sort button goes to the posters, as before', () => {
  const p = plexLibrary();
  p.sort.focus();
  press(p, 'ArrowDown');
  assert.equal(focused(p), 'Street Fighter');
});
