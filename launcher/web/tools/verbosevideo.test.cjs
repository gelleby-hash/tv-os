// Runs PageScripts.VerboseReport (read from the C# file, so there is one copy) against a fake page: a fake document
// and window that record their listeners, a fake navigator.requestMediaKeySystemAccess, fake timers and a fake
// chrome.webview. The script reports videos, visibility, fullscreen, focus and the DRM the page asks for.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', '..', 'src', 'TvLauncher', 'Apps', 'PageScripts.cs'), 'utf8');
const script = (() => {
  const m = source.match(/VerboseReport = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(m, 'VerboseReport raw string found in PageScripts.cs');
  return m[1];
})();

function fakeVideo(over = {}) {
  return {
    tagName: 'VIDEO', paused: false, ended: false, currentTime: 12.34, videoWidth: 1920, videoHeight: 1080,
    readyState: 4, playbackRate: 1, isConnected: true,
    getVideoPlaybackQuality() { return { totalVideoFrames: 300, droppedVideoFrames: 2 }; },
    ...over
  };
}

function fakePage({ webview = true, post } = {}) {
  const posted = [];
  const docListeners = [];
  const winListeners = [];
  const timers = [];
  const mediaCalls = [];
  const warnings = [];
  const doc = {
    visibilityState: 'visible', fullscreenElement: null,
    hasFocus: () => true,
    addEventListener(type, fn, capture) { docListeners.push({ type, fn, capture }); }
  };
  const nav = {
    requestMediaKeySystemAccess(keySystem, configs) { mediaCalls.push({ self: this, args: [...arguments] }); return 'access'; }
  };
  const originalNav = nav.requestMediaKeySystemAccess;
  const ctx = vm.createContext({
    document: doc, navigator: nav, console: { warn: (...a) => warnings.push(a) },
    setInterval: (fn, ms) => { const t = { fn, ms, cleared: false }; timers.push(t); return t; },
    clearInterval: (t) => { if (t) t.cleared = true; }
  });
  ctx.window = ctx;
  ctx.addEventListener = (type, fn, capture) => winListeners.push({ type, fn, capture });
  if (webview) ctx.chrome = { webview: { postMessage: post || ((m) => posted.push(JSON.parse(JSON.stringify(m)))) } };
  const run = () => vm.runInContext(script, ctx, { filename: 'VerboseReport' });
  const fire = (type, target) => docListeners.filter(l => l.type === type).forEach(l => l.fn({ type, target }));
  const live = () => timers.filter(t => !t.cleared);
  return { ctx, doc, nav, originalNav, posted, docListeners, winListeners, timers, mediaCalls, warnings, run, fire, live };
}

test('posts_play_at_once', () => {
  const f = fakePage();
  f.run();
  const v = fakeVideo();
  f.fire('play', v);
  assert.equal(f.posted.length, 1);
  assert.deepEqual(f.posted[0], { tvVerbose: { kind: 'video', event: 'play', index: 0, time: 12.3, w: 1920, h: 1080 } });
  f.fire('pause', v);
  assert.equal(f.posted[1].tvVerbose.event, 'pause');
  assert.equal(f.posted[1].tvVerbose.index, 0, 'the same video keeps its index');
  f.fire('waiting', fakeVideo());
  assert.equal(f.posted[2].tvVerbose.index, 1, 'another video gets the next index');
  assert.ok(f.docListeners.filter(l => l.type === 'play').every(l => l.capture === true), 'media events do not bubble: captured');
  for (const e of ['play', 'pause', 'playing', 'waiting', 'stalled', 'error', 'resize', 'emptied', 'ended'])
    assert.ok(f.docListeners.some(l => l.type === e), e + ' is listened for');
});

test('ticks_once_a_second_while_playing_only', () => {
  const f = fakePage();
  f.run();
  assert.equal(f.timers.length, 0, 'no timer before any video plays');
  const v = fakeVideo();
  f.fire('play', v);
  f.fire('playing', v);
  assert.equal(f.live().length, 1, 'one timer however many events');
  assert.equal(f.live()[0].ms, 1000);
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted.length, 1, 'one message a tick');
  assert.deepEqual(f.posted[0].tvVerbose, {
    kind: 'videoTick', index: 0, time: 12.3, paused: false, ready: 4, w: 1920, h: 1080, shown: 300, dropped: 2, rate: 1, focus: true
  });
  v.paused = true;
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted.length, 0, 'a paused video is not reported');
  assert.equal(f.live().length, 0, 'the timer stops when nothing plays');
  f.fire('play', v);
  assert.equal(f.live().length, 1, 'and starts again on the next play');
});

test('reports_dropped_frames_from_getVideoPlaybackQuality', () => {
  const f = fakePage();
  f.run();
  const v = fakeVideo({ getVideoPlaybackQuality() { return { totalVideoFrames: 1234, droppedVideoFrames: 17 }; } });
  f.fire('playing', v);
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted[0].tvVerbose.shown, 1234);
  assert.equal(f.posted[0].tvVerbose.dropped, 17);
  const none = fakeVideo({ getVideoPlaybackQuality: undefined });
  const g = fakePage();
  g.run();
  g.fire('playing', none);
  g.posted.length = 0;
  g.live()[0].fn();
  assert.equal(g.posted[0].tvVerbose.shown, null);
  assert.equal(g.posted[0].tvVerbose.dropped, null);
});

// Plex's player on the box skipped whole pieces of a film that the server had sent and the box had downloaded
// (2026-12-12); the buffered ranges in each tick show whether a piece never got into the buffer or left it later.
const timeRanges = (pairs) => ({ length: pairs.length, start: (i) => pairs[i][0], end: (i) => pairs[i][1] });

test('a tick carries the video buffered ranges, rounded, at most 8', () => {
  const f = fakePage();
  f.run();
  const v = fakeVideo({ buffered: timeRanges([[1000.234, 1075.199], [1085.626, 1150.31]]) });
  f.fire('playing', v);
  f.posted.length = 0;
  f.live()[0].fn();
  assert.deepEqual(f.posted[0].tvVerbose.buffered, [[1000.2, 1075.2], [1085.6, 1150.3]]);
  v.buffered = timeRanges(Array.from({ length: 10 }, (_, i) => [i * 10, i * 10 + 5]));
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted[0].tvVerbose.buffered.length, 8, 'only the first 8 ranges');
  assert.deepEqual(f.posted[0].tvVerbose.buffered[7], [70, 75]);
  v.buffered = timeRanges([]);
  f.posted.length = 0;
  f.live()[0].fn();
  assert.deepEqual(f.posted[0].tvVerbose.buffered, [], 'nothing buffered is an empty list');
});

test('a tick leaves buffered out when the video cannot say', () => {
  const f = fakePage();
  f.run();
  const v = fakeVideo();
  Object.defineProperty(v, 'buffered', { get() { throw new Error('no'); } });
  f.fire('playing', v);
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted.length, 1, 'the tick is still sent');
  assert.ok(!('buffered' in f.posted[0].tvVerbose));
});

test('reports_drm_key_system_and_robustness_only', () => {
  const f = fakePage();
  f.run();
  const configs = [{
    initDataTypes: ['cenc'], label: 'secret-label',
    videoCapabilities: [{ contentType: 'video/mp4; codecs="avc1"', robustness: 'HW_SECURE_ALL' }, { contentType: 'video/mp4', robustness: 'SW_SECURE_DECODE' }],
    audioCapabilities: [{ contentType: 'audio/mp4', robustness: 'HW_SECURE_ALL' }]
  }];
  const result = f.nav.requestMediaKeySystemAccess('com.widevine.alpha', configs);
  assert.equal(result, 'access', 'the answer is the original one');
  assert.equal(f.mediaCalls.length, 1);
  assert.equal(f.mediaCalls[0].args[0], 'com.widevine.alpha');
  assert.equal(f.mediaCalls[0].args[1], configs, 'the configurations pass through unchanged');
  assert.equal(f.mediaCalls[0].self, f.nav, 'called on navigator');
  assert.deepEqual(f.posted, [{ tvVerbose: { kind: 'drm', keySystem: 'com.widevine.alpha', robustness: ['HW_SECURE_ALL', 'SW_SECURE_DECODE'] } }]);
  assert.ok(!JSON.stringify(f.posted).includes('secret-label'));
  assert.ok(!JSON.stringify(f.posted).includes('codecs'));
});

test('a refused or failing original answer is not changed', () => {
  const f = fakePage();
  f.nav.requestMediaKeySystemAccess = function () { throw new Error('no'); };
  f.run();
  assert.throws(() => f.nav.requestMediaKeySystemAccess('x', []), /no/);
  assert.equal(f.posted.length, 1, 'the ask was still reported');
});

test('reports page visibility, fullscreen and focus', () => {
  const f = fakePage();
  f.run();
  f.doc.visibilityState = 'hidden';
  f.fire('visibilitychange');
  f.doc.fullscreenElement = {};
  f.fire('fullscreenchange');
  f.winListeners.filter(l => l.type === 'blur').forEach(l => l.fn());
  f.winListeners.filter(l => l.type === 'focus').forEach(l => l.fn());
  assert.deepEqual(f.posted.map(p => p.tvVerbose), [
    { kind: 'visibility', hidden: true },
    { kind: 'fullscreen', on: true },
    { kind: 'focus', focused: false },
    { kind: 'focus', focused: true }
  ]);
});

test('does_nothing_without_webview', () => {
  const f = fakePage({ webview: false });
  f.run();
  assert.equal(f.docListeners.length, 0);
  assert.equal(f.winListeners.length, 0);
  assert.equal(f.nav.requestMediaKeySystemAccess, f.originalNav, 'navigator untouched');
  assert.deepEqual(f.warnings, []);
});

test('runs_once_in_a_frame', () => {
  const f = fakePage();
  f.run();
  const count = f.docListeners.length;
  f.run();
  assert.equal(f.docListeners.length, count, 'a second run adds no listeners');
  f.nav.requestMediaKeySystemAccess('a', []);
  assert.equal(f.posted.length, 1, 'and no second report');
});

test('survives_a_video_that_throws', () => {
  const f = fakePage({ post: () => { throw new Error('closed'); } });
  assert.doesNotThrow(() => f.run());
  const bad = fakeVideo();
  Object.defineProperty(bad, 'currentTime', { get() { throw new Error('boom'); } });
  assert.doesNotThrow(() => f.fire('play', bad), 'a throwing getter in an event');
  const worse = fakeVideo({ getVideoPlaybackQuality() { throw new Error('quality'); } });
  assert.doesNotThrow(() => f.fire('playing', worse));
  for (const t of f.live()) assert.doesNotThrow(() => t.fn(), 'a tick with a failing video and a failing post');
  assert.doesNotThrow(() => f.nav.requestMediaKeySystemAccess('a', null), 'odd configurations');
  assert.equal(f.mediaCalls.length, 1, 'the page call still went through');
  assert.doesNotThrow(() => f.fire('play', null));
  assert.doesNotThrow(() => f.fire('play', { tagName: 'DIV' }));
});

test('ticks only the playing video, one message a second', () => {
  const f = fakePage();
  f.run();
  const playing = fakeVideo();
  const advert = fakeVideo();
  f.fire('playing', playing);
  f.fire('playing', advert);
  advert.paused = true;
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted.length, 1);
  assert.equal(f.posted[0].tvVerbose.index, 0);
  playing.ended = true;
  advert.paused = false;
  f.posted.length = 0;
  f.live()[0].fn();
  assert.deepEqual(f.posted.map(p => p.tvVerbose.index), [1], 'an ended video is not ticked either');
});

test('never holds a video that is not playing or is detached', () => {
  const f = fakePage();
  f.run();
  const count = () => vm.runInContext("window[Symbol.for('tvVerbose.report')].liveCount()", f.ctx);
  const broken = fakeVideo();
  f.fire('error', broken);
  f.fire('waiting', broken);
  f.fire('resize', broken);
  assert.equal(count(), 0, 'events other than play do not hold a video');
  const v = fakeVideo();
  f.fire('play', v);
  assert.equal(count(), 1);
  f.fire('pause', v);
  assert.equal(count(), 0, 'pause releases it');
  f.fire('play', v);
  f.fire('ended', v);
  assert.equal(count(), 0, 'ended releases it');
  f.fire('playing', v);
  f.fire('emptied', v);
  assert.equal(count(), 0, 'emptied releases it');
  f.fire('playing', v);
  v.isConnected = false;
  f.fire('error', fakeVideo());
  assert.equal(count(), 0, 'a detached video is pruned on the next event');
});

// Netflix calls play() on its video before the video is in the page, so play and playing never reach the
// document's listeners; once added, the video plays on and only timeupdate arrives (measured 2026-11-29 in a bare
// WebView2 host on Netflix: play() with isConnected false, then no event at all while it played at 407 s).
test('a playing video whose play event was missed is found by its timeupdate', () => {
  const f = fakePage();
  f.run();
  assert.ok(f.docListeners.some(l => l.type === 'timeupdate' && l.capture === true), 'timeupdate is captured');
  const v = fakeVideo({ currentTime: 407.06 });
  f.fire('timeupdate', v);
  assert.deepEqual(f.posted, [{ tvVerbose: { kind: 'video', event: 'found', index: 0, time: 407.1, w: 1920, h: 1080 } }]);
  assert.equal(f.live().length, 1, 'the tick timer starts');
  f.fire('timeupdate', v);
  assert.equal(f.posted.length, 1, 'a video already held is not reported again');
  f.posted.length = 0;
  f.live()[0].fn();
  assert.equal(f.posted[0].tvVerbose.kind, 'videoTick');
  f.fire('pause', v);
  f.posted.length = 0;
  v.paused = true;
  f.fire('timeupdate', v);
  assert.deepEqual(f.posted, [], 'a paused video is not found (seeking while paused fires timeupdate)');
  const known = fakeVideo();
  f.fire('play', known);
  f.posted.length = 0;
  f.fire('timeupdate', known);
  assert.deepEqual(f.posted, [], 'a video whose play event came is not reported twice');
});
