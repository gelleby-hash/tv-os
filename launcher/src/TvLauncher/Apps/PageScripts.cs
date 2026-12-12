using System.Globalization;
using System.Text.Json;

namespace TvLauncher.Apps;

/// <summary>
/// The scripts the launcher runs inside an app's page, as tested in a spike on 2026-10-25.
/// Each walks shadow roots too, where players hide their video.
/// </summary>
internal static class PageScripts
{
    /// <summary>Whether a video with a picture is playing. Reads only: it never pauses or plays anything.</summary>
    public const string IsPlaying = "(() => { let p = false; const walk = (r) => { r.querySelectorAll('video').forEach(v => { if (v.videoWidth && !v.paused) p = true; }); r.querySelectorAll('*').forEach(e => e.shadowRoot && walk(e.shadowRoot)); }; walk(document); return p; })()";

    /// <summary>Pauses every video element. Only the YouTube fallback: YouTube's player survived a direct pause, Disney+'s did not.</summary>
    public const string DirectPause = "(() => { const walk = (r) => { r.querySelectorAll('video').forEach(v => v.pause()); r.querySelectorAll('*').forEach(e => e.shadowRoot && walk(e.shadowRoot)); }; walk(document); return 'paused'; })()";

    // Presses the player's own button with this label, its aria-label or its text: Channel 4's player ignores Space
    // and pauses from its Pause button (measured 2026-11-02). An element click, as a mouse click on it would be.
    private const string PressButtonScript = """
        (() => {
          const want = __LABEL__;
          let hit = null;
          const walk = (r) => {
            for (const b of r.querySelectorAll('button')) if (!hit && (b.getAttribute('aria-label') || b.textContent || '').trim() === want) hit = b;
            r.querySelectorAll('*').forEach(e => e.shadowRoot && walk(e.shadowRoot));
          };
          walk(document);
          if (hit) hit.click();
          return !!hit;
        })()
        """;

    /// <summary>Presses the button with this label. The label goes in as a JSON string, so no label can end the script.</summary>
    public static string PressButton(string label) => PressButtonScript.Replace("__LABEL__", JsonSerializer.Serialize(label));

    // The player layer, as ArrowNav finds it: a video filling the screen inside a layer fixed over the page, a player
    // that keeps the page's address (Prime Video, 2026-11-14), or inside the layer the app's PlayerLayer names (Plex's
    // is not fixed, 2026-11-29). A video that is not shown is none (Disney+'s, left in the page after Back,
    // 2026-12-02), nor one in a fixed layer behind the page (Disney+'s home trailer at z-index -20, 2026-12-12).
    // Null when there is none.
    private const string PlayerLayerScript = """
        const named = __PLAYER_LAYER__;
        const layer = (() => {
          for (const v of document.querySelectorAll('video')) {
            const r = v.getBoundingClientRect();
            if (r.width < innerWidth * 0.9 || r.height < innerHeight * 0.9) continue;
            if (getComputedStyle(v).visibility === 'hidden') continue;
            let fixed = null;
            for (let p = v; p && !fixed; p = p.parentElement) if (getComputedStyle(p).position === 'fixed') fixed = p;
            if (fixed && parseInt(getComputedStyle(fixed).zIndex, 10) < 0) continue;
            if (named) { const n = v.closest(named); if (n) return n; }
            if (fixed) return fixed;
          }
          return null;
        })();
        """;

    // Whether a player layer is open. Prime Video's player opens over the title page without a history entry, so
    // going back in history from it left the season picked for the series' first (2026-11-15); Escape closes it.
    private const string InPlayerScript = """
        (() => {
          __LAYER__
          return !!layer;
        })()
        """;

    // Presses a button of the player layer by its label, its aria-label or its text. Prime Video draws its controls
    // only after pointer activity (none in the page while idle, 2026-11-15), so a pointer move goes first and the
    // press a moment later. True when there is a player layer, whether or not it then has the button (an advert
    // shows Go ad free in place of Next Episode).
    private const string PlayerButtonScript = """
        (() => {
          const want = __LABEL__;
          __LAYER__
          if (!layer) return false;
          const at = { bubbles: true, composed: true, clientX: Math.round(innerWidth / 2) + 2, clientY: Math.round(innerHeight / 2) };
          const target = document.elementFromPoint(at.clientX, at.clientY) || document.body;
          target.dispatchEvent(new PointerEvent('pointermove', at));
          target.dispatchEvent(new MouseEvent('mousemove', at));
          // Pressed as a mouse would: Plex ignores a script's click() on its player buttons and takes a pointer press
          // (measured 2026-11-29); a plain button still gets its click.
          setTimeout(() => {
            for (const b of layer.querySelectorAll('button'))
              if ((b.getAttribute('aria-label') || b.textContent || '').trim() === want) {
                const r = b.getBoundingClientRect();
                const down = { bubbles: true, cancelable: true, composed: true, view: window, button: 0, buttons: 1, pointerId: 1, pointerType: 'mouse',
                  isPrimary: true, clientX: Math.round(r.left + r.width / 2), clientY: Math.round(r.top + r.height / 2) };
                const up = Object.assign({}, down, { buttons: 0 });
                b.dispatchEvent(new PointerEvent('pointerdown', down));
                b.dispatchEvent(new MouseEvent('mousedown', down));
                b.dispatchEvent(new PointerEvent('pointerup', up));
                b.dispatchEvent(new MouseEvent('mouseup', up));
                b.dispatchEvent(new MouseEvent('click', up));
                return;
              }
          }, 400);
          return true;
        })()
        """;

    /// <summary>Whether a player layer is open over the page (Prime Video's player).</summary>
    public static readonly string InPlayer = InPlayerWith(null);

    /// <summary>Whether a player layer is open, counting the one the app's PlayerLayer (a CSS selector, or null) names.</summary>
    public static string InPlayerWith(string? playerLayer) => InPlayerScript.Replace("__LAYER__", Layer(playerLayer));

    /// <summary>
    /// Presses the player layer's button with this label, after showing its controls; false when no player is open.
    /// PlayerLayer (a CSS selector, or null) names a player that is not fixed (Plex's).
    /// </summary>
    public static string PressPlayerButton(string label, string? playerLayer = null) =>
        PlayerButtonScript.Replace("__LAYER__", Layer(playerLayer)).Replace("__LABEL__", JsonSerializer.Serialize(label));

    // The selector goes in as a JSON string, so no selector can end the script.
    private static string Layer(string? playerLayer) => PlayerLayerScript.Replace("__PLAYER_LAYER__", Json(playerLayer));

    // Runs in every page before its own scripts, when the document has no root element at all (measured in Chromium:
    // documentElement and head are both null). So it waits for the root element, then adds the style once. WebView2
    // draws a classic 15 px scrollbar on Disney+ (measured), where Edge's app window did not; a TV has no use for one,
    // and the wheel and keys still scroll. Never throws, whatever the page is.
    public const string HideScrollbars = """
        (() => {
          const add = () => {
            try {
              const s = document.createElement('style');
              s.textContent = 'html, body { scrollbar-width: none; } ::-webkit-scrollbar { display: none; width: 0; height: 0; }';
              (document.head || document.documentElement).appendChild(s);
            } catch (e) { console.warn('tv scrollbars', e); }
          };
          try {
            if (document.documentElement) { add(); return; }
            const watch = new MutationObserver(() => {
              if (!document.documentElement) return;
              watch.disconnect();
              add();
            });
            watch.observe(document, { childList: true });
          } catch (e) { console.warn('tv scrollbars', e); }
        })();
        """;

    // Runs in every page of an app with ExitWhenEmpty, before the page's own scripts. Channel 4's TV app answers its own
    // "Are you sure you want to leave Channel 4? Yes" by emptying <div id="appRoot"> (unmountComponentAtNode) and then
    // calling a device exit that throws "exit is not supported" in a browser, which left a dark page (TV app code read
    // and owner's report, 2026-11-02). Once the element has had content and is empty again, the page tells the launcher
    // with a web message, which goes home (CloseRequested). window.close() does not do: the browser refuses it for a
    // page it did not open ("Scripts may close only the windows that were opened by them", 2026-11-02).
    // Never throws, whatever the page is.
    private const string ExitWhenEmptyScript = """
        (() => {
          const id = __ID__;
          let filled = false, closed = false;
          const check = () => {
            const root = document.getElementById(id);
            if (!root || closed) return;
            if (root.childElementCount > 0) { filled = true; return; }
            if (!filled) return;
            closed = true;
            watch.disconnect();
            window.chrome.webview.postMessage({ tvExit: 'empty' });
          };
          let watch;
          try {
            watch = new MutationObserver(() => { try { check(); } catch (e) { console.warn('tv exit', e); } });
            watch.observe(document, { childList: true, subtree: true });
          } catch (e) { console.warn('tv exit', e); }
        })();
        """;

    /// <summary>Tells the launcher the app exited once the element with this id has had content and is empty again. The id goes in as a JSON string.</summary>
    public static string ExitWhenEmpty(string elementId) => ExitWhenEmptyScript.Replace("__ID__", JsonSerializer.Serialize(elementId));

    // Runs in every page of an app with HidePlayReady, before the page's own scripts, and answers each PlayReady
    // request as a browser without PlayReady would. Channel 4 asks for PlayReady first; on a PC with a screen Edge's
    // PlayReady counts as unsafe (the dev PC's three monitors) it then refuses the programme ("Multiple Screens
    // Detected", channel4.com/4viewers/faqs?faqs=Edge). Refused, it falls back to Widevine, which plays: 1920x1080,
    // 0 dropped frames on the dev PC (2026-11-02). Never throws, whatever the page is.
    public const string HidePlayReady = """
        (() => {
          try {
            const original = navigator.requestMediaKeySystemAccess;
            if (typeof original !== 'function') return;
            navigator.requestMediaKeySystemAccess = function (keySystem, configs) {
              if (/playready/i.test(String(keySystem)))
                return Promise.reject(new DOMException('Unsupported keySystem or supportedConfigurations.', 'NotSupportedError'));
              return original.call(navigator, keySystem, configs);
            };
          } catch (e) { console.warn('tv playready', e); }
        })();
        """;

    // Runs in every frame of an app view when Verbose.Video, Pages or Screen is on, after HidePlayReady so that it
    // reports what the page asked for even when HidePlayReady then refuses it. Posts {tvVerbose:{kind,...}} to the
    // launcher: video events at once (a playing video first seen by its timeupdate as "found"), one videoTick a second
    // while any video plays (the timer stops when none does),
    // visibility, fullscreen, focus, and the key system with the robustness strings of each
    // navigator.requestMediaKeySystemAccess call, which is passed through unchanged. Nothing else of the page's
    // calls is sent. Does nothing without chrome.webview, runs once a frame, and never throws into the page.
    public const string VerboseReport = """
        (() => {
          try {
            const webview = window.chrome && window.chrome.webview;
            if (!webview || typeof webview.postMessage !== 'function') return;
            const mark = Symbol.for('tvVerbose.report');
            if (window[mark]) return;
            const state = {};
            window[mark] = state;

            const post = (kind, fields) => {
              try { webview.postMessage({ tvVerbose: Object.assign({ kind: kind }, fields) }); } catch (err) { }
            };
            const num = (x, scale) => (typeof x === 'number' && isFinite(x)) ? Math.round(x * scale) / scale : null;

            let next = 0;
            const ids = new WeakMap();
            const live = new Set();
            const idOf = (v) => { let i = ids.get(v); if (i === undefined) { i = next++; ids.set(v, i); } return i; };
            state.liveCount = () => live.size;
            let timer = null;

            const tick = () => {
              try {
                live.forEach((v) => { if (v.isConnected === false) live.delete(v); });
                let playing = false;
                live.forEach((v) => { try { if (!v.paused && !v.ended) playing = true; } catch (err) { } });
                if (!playing) { clearInterval(timer); timer = null; return; }
                live.forEach((v) => {
                  try {
                    if (v.paused || v.ended) return;
                    let shown = null, dropped = null;
                    try {
                      const q = typeof v.getVideoPlaybackQuality === 'function' ? v.getVideoPlaybackQuality() : null;
                      if (q) { shown = num(q.totalVideoFrames, 1); dropped = num(q.droppedVideoFrames, 1); }
                    } catch (err) { }
                    // The first 8 buffered ranges: a hole ahead of the clock is a piece the player lost, not one it waits for.
                    let buffered;
                    try {
                      const b = v.buffered;
                      buffered = [];
                      for (let i = 0; i < Math.min(b.length, 8); i++) buffered.push([num(b.start(i), 10), num(b.end(i), 10)]);
                    } catch (err) { buffered = undefined; }
                    post('videoTick', {
                      index: idOf(v), time: num(v.currentTime, 10), paused: !!v.paused, ready: num(v.readyState, 1),
                      w: num(v.videoWidth, 1), h: num(v.videoHeight, 1), shown: shown, dropped: dropped,
                      rate: num(v.playbackRate, 100), focus: !!document.hasFocus(), buffered: buffered
                    });
                  } catch (err) { }
                });
              } catch (err) { }
            };

            const onMedia = (e) => {
              try {
                const v = e && e.target;
                if (!v || v.tagName !== 'VIDEO') return;
                // Netflix starts its video playing before the video is in the page, so play and playing never arrive here and
                // the video plays on with only timeupdate: a playing video not yet held is reported once as found.
                if (e.type === 'timeupdate') {
                  if (live.has(v) || v.paused || v.ended) return;
                  live.add(v);
                  post('video', { event: 'found', index: idOf(v), time: num(v.currentTime, 10), w: num(v.videoWidth, 1), h: num(v.videoHeight, 1) });
                  if (timer === null) timer = setInterval(tick, 1000);
                  return;
                }
                live.forEach((x) => { if (x.isConnected === false) live.delete(x); });
                // Held only while it plays, so a video that never plays or is replaced is not kept alive.
                if (e.type === 'play' || e.type === 'playing') live.add(v);
                else if (e.type === 'pause' || e.type === 'emptied' || e.type === 'ended') live.delete(v);
                const fields = { event: e.type, index: idOf(v), time: num(v.currentTime, 10), w: num(v.videoWidth, 1), h: num(v.videoHeight, 1) };
                if (e.type === 'error') fields.code = num(v.error && v.error.code, 1);
                post('video', fields);
                if ((e.type === 'play' || e.type === 'playing') && timer === null) timer = setInterval(tick, 1000);
              } catch (err) { }
            };
            ['play', 'pause', 'playing', 'waiting', 'stalled', 'error', 'resize', 'emptied', 'ended', 'timeupdate']
              .forEach((name) => document.addEventListener(name, onMedia, true));

            document.addEventListener('visibilitychange', () => {
              try { post('visibility', { hidden: document.visibilityState === 'hidden' }); } catch (err) { }
            });
            document.addEventListener('fullscreenchange', () => {
              try { post('fullscreen', { on: !!document.fullscreenElement }); } catch (err) { }
            });
            window.addEventListener('focus', () => post('focus', { focused: true }));
            window.addEventListener('blur', () => post('focus', { focused: false }));

            const original = navigator.requestMediaKeySystemAccess;
            if (typeof original === 'function') {
              navigator.requestMediaKeySystemAccess = function (keySystem, configs) {
                try {
                  const robustness = [];
                  if (Array.isArray(configs)) {
                    for (const config of configs) {
                      for (const list of [config && config.videoCapabilities, config && config.audioCapabilities]) {
                        if (!Array.isArray(list)) continue;
                        for (const capability of list) {
                          const r = capability && capability.robustness;
                          if (typeof r === 'string' && r && robustness.length < 8 && robustness.indexOf(r.slice(0, 64)) < 0)
                            robustness.push(r.slice(0, 64));
                        }
                      }
                    }
                  }
                  post('drm', { keySystem: String(keySystem).slice(0, 80), robustness: robustness });
                } catch (err) { }
                return original.apply(this, arguments);
              };
            }
          } catch (err) { }
        })();
        """;

    // Runs in every page of an app with HideElements or FocusRing, before the page's own scripts, and adds one style
    // for what the selector matches, as a userscript would. HideElements never shows it: Prime Video's cookie notice is
    // pinned to the bottom of the screen over a long page, so the remote's arrows go from tile to tile and never reach
    // it (measured 2026-11-07). FocusRing draws a white outline round it: Netflix's menu links and its profiles showed
    // only a faint background when focused, though Netflix defines a 3 px white outline it turns off (2026-11-21).
    // A selector the browser does not take adds nothing; one that no longer matches (the site changed) changes
    // nothing either, so the page is then as it was. The browser checks one selector, not a list: a list goes in
    // one :is(). Waits for the root element as HideScrollbars does. Never throws, whatever the page is.
    private const string SelectorStyleScript = """
        (() => {
          const sel = __SELECTOR__;
          try {
            if (!CSS.supports('selector(' + sel + ')')) { console.warn('tv style: not a selector the browser takes', sel); return; }
          } catch (e) { console.warn('tv style', e); return; }
          const add = () => {
            try {
              const s = document.createElement('style');
              s.textContent = sel + ' { ' + __RULE__ + ' }';
              (document.head || document.documentElement).appendChild(s);
            } catch (e) { console.warn('tv style', e); }
          };
          try {
            if (document.documentElement) { add(); return; }
            const watch = new MutationObserver(() => {
              if (!document.documentElement) return;
              watch.disconnect();
              add();
            });
            watch.observe(document, { childList: true });
          } catch (e) { console.warn('tv style', e); }
        })();
        """;

    private const string HideRule = "display: none !important;";
    // White with a dark band outside it, so it shows on a light page too: Netflix's language page is white, and the
    // white outline alone was invisible there (2026-11-21).
    private const string RingRule = "outline: 3px solid #fff !important; outline-offset: 3px !important; box-shadow: 0 0 0 9px rgba(0, 0, 0, 0.75) !important;";

    // The selector and the rule go in as JSON strings, so no selector can end the script.
    private static string SelectorStyle(string selector, string rule) =>
        SelectorStyleScript.Replace("__SELECTOR__", JsonSerializer.Serialize(selector)).Replace("__RULE__", JsonSerializer.Serialize(rule));

    /// <summary>Never shows what the CSS selector matches.</summary>
    public static string HideElements(string selector) => SelectorStyle(selector, HideRule);

    /// <summary>Draws a white outline round what the CSS selector matches (an app's focused items).</summary>
    public static string FocusRing(string selector) => SelectorStyle(selector, RingRule);

    /// <summary>Tells the page the remote's 3-lines key was pressed; the arrows' script opens the item's hover card.</summary>
    public const string ItemMenu = "window.dispatchEvent(new Event('tv-menu'))";

    // Runs in every page of an app with ArrowNav, before the page's own scripts, so its key listener comes first. The
    // remote's arrows move focus to the nearest link or button that way, one at a time. Disney+'s own handler pages a
    // row five tiles per press, and Chromium's spatial navigation stops on empty divs between tiles and scrolls the
    // page (both measured 2026-10-30); neither sees a key this takes. The player keeps its own keys (each also nudges
    // a pointer so its controls show), and so does a text box for Left and Right.
    private const string ArrowNavScript = """
        (() => {
          const AFTER_PLAYER = __AFTER_PLAYER__;
          const PLAYER_LAYER = __PLAYER_LAYER__;
          const FOCUS_FIRST = __FOCUS_FIRST__;
          const PLAYER_EXPAND = __PLAYER_EXPAND__;
          const PLAYER_CONTROLS = __PLAYER_CONTROLS__;
          const DIRS = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
          const PICK = 'a[href], a[data-testid], button, input, select, textarea, [role="button"], [role="tab"], [role="link"], [tabindex]:not([tabindex="-1"])';
          const deep = () => { let a = document.activeElement; while (a && a.shadowRoot && a.shadowRoot.activeElement) a = a.shadowRoot.activeElement; return a; };
          // A carousel's scroll arrow: it controls a region and is not a tab, a menu or an expander. It is the mouse's
          // way along a row (the tiles scroll it for the remote), and Disney+ fades it in under a resting pointer,
          // where it would win the first press (measured 2026-10-30).
          const scrollArrow = (e) => e.hasAttribute('aria-controls') && e.getAttribute('role') !== 'tab'
            && !e.hasAttribute('aria-expanded') && !e.hasAttribute('aria-haspopup');
          // A form field drawn by its label: moved off the screen sideways (Prime Video's season selector is a checkbox
          // far to the left of the page, 2026-11-15), or there but unseen, at opacity 0 or under 4 px (Netflix's
          // language checkboxes, 13 px at opacity 0 beside their labels, 2026-11-21). It is measured, and scrolled into
          // view, by its label.
          const unseenField = (e) => e.tagName === 'INPUT' && (e.type === 'checkbox' || e.type === 'radio')
            && (getComputedStyle(e).opacity === '0' || e.getBoundingClientRect().width < 4);
          const face = (e) => {
            const r = e.getBoundingClientRect();
            if (e.labels && (r.right <= 0 || r.left >= innerWidth || unseenField(e)))
              for (const l of e.labels) { const q = l.getBoundingClientRect(); if (q.width >= 4 && q.height >= 4) return l; }
            return e;
          };
          const usable = (e) => {
            if (e.disabled || e.getAttribute('aria-disabled') === 'true' || e.closest('[inert]') || scrollArrow(e)) return false;
            const r = face(e).getBoundingClientRect();
            if (r.width < 4 || r.height < 4) return false;
            const s = getComputedStyle(e);
            // At opacity 0 a button is not there yet (a carousel arrow, a hover card's button), but a link still leads
            // somewhere: Prime Video lays each episode's play link over its picture at opacity 0 (2026-11-15).
            // A field drawn by its label shows through the label.
            if (s.visibility === 'hidden' || s.display === 'none'
              || (s.opacity === '0' && !(e.tagName === 'A' && e.hasAttribute('href')) && face(e) === e)) return false;
            // Inside something at opacity 0: Prime Video stacks its banner's slides in one place and hides all but
            // one that way (measured 2026-11-15), and the focus would go to buttons nobody can see.
            for (let p = e.parentElement; p; p = p.parentElement) if (getComputedStyle(p).opacity === '0') return false;
            return true;
          };
          // The items that can take the focus in a part of the page. A link the page keeps out of the tab order
          // (tabindex -1) stretched behind other items it does not hold is left out: Prime Video's banner image lies
          // behind the banner's title and buttons and shows no focus ring, so on it the focus seemed gone (2026-11-15).
          // An item in a bar fixed to the screen is not on the page under it: scrolled up, Prime's tiles pass under
          // its menu bar. Nor is a row's own button laid over a tile: Prime Video's last tile in a row lies under its
          // "next 4 titles" once slid near the end, and was left out (2026-11-21). Each item measures the same for the
          // whole key press.
          const items = (root) => {
            const all = [];
            for (const e of root.querySelectorAll(PICK)) if (usable(e)) all.push({ e, r: face(e).getBoundingClientRect() });
            const behind = (a, b) => a !== b && !a.e.contains(b.e) && b.r.left >= a.r.left && b.r.right <= a.r.right
              && b.r.top >= a.r.top && b.r.bottom <= a.r.bottom && b.r.width * b.r.height * 2 < a.r.width * a.r.height
              && (b.pinned ??= pinned(b.e)) === (a.pinned ??= pinned(a.e)) && !overRow(b.e, a.e);
            return all.filter(a => a.e.getAttribute('tabindex') !== '-1' || !all.some(b => behind(a, b)));
          };
          // Cut out of sight by a parent that clips (a hidden slide). A parent that scrolls does not count: the next
          // tile off the edge of a row is reachable, and focusing it scrolls it in. Each way on its own: Plex's rows
          // scroll sideways and hide what spills up or down, which counted as cutting off the posters past the row's
          // right edge, and Right stopped at the 9th (2026-11-29). Past a parent that scrolls one way, its own parents
          // no longer count that way: they hold the scroller, which brings the tile in.
          const clipped = (e) => {
            const r = e.getBoundingClientRect();
            let across = true, down = true;
            for (let p = e.parentElement; p && p !== document.body && (across || down); p = p.parentElement) {
              const s = getComputedStyle(p), q = p.getBoundingClientRect();
              if (across && /hidden|clip/.test(s.overflowX) && (r.right <= q.left || r.left >= q.right)) return true;
              if (down && /hidden|clip/.test(s.overflowY) && (r.bottom <= q.top || r.top >= q.bottom)) return true;
              if (/auto|scroll/.test(s.overflowX)) across = false;
              if (/auto|scroll/.test(s.overflowY)) down = false;
            }
            return false;
          };
          // The Swiper carousel a tile is in (Channel 4's rows). It clips its tiles and moves them with a transform, not
          // by scrolling, so a tile past its edge is clipped, and focus alone leaves it out of sight (measured 2026-11-02).
          const carousel = (e) => { const c = e.closest('.swiper'); return c && c.swiper && typeof c.swiper.slideTo === 'function' ? c : null; };
          // A row that clips its tiles and slides them with a button of its own at each end, drawn only for a mouse:
          // Netflix's "See previous titles" and "See more titles" (2026-11-21). Focus alone leaves a tile past the edge
          // out of sight there (measured), and a click on the button slides the row a page. For a tile the row cuts
          // or hides on the side pressed (dir 1 right, -1 left), the button: one inside a box that clips the tile on
          // that side, level with the tile, wholly at that end of the box, and measuring something (Netflix's left one
          // measures nothing while no tile lies before the first). Null when there is none. A scroll arrow tied to a
          // region (aria-controls, Disney+'s) is not one: Disney+'s banner keeps its hidden slides out of reach.
          const pager = (e, dir) => {
            const r = face(e).getBoundingClientRect();
            for (let p = e.parentElement, n = 0; p && p !== document.body && n < 8; p = p.parentElement, n++) {
              if (!/hidden|clip/.test(getComputedStyle(p).overflowX)) continue;
              const q = p.getBoundingClientRect();
              if (dir > 0 ? r.right <= q.right + 1 : r.left >= q.left - 1) continue;
              for (const b of p.querySelectorAll('button')) {
                if (b.tagName !== 'BUTTON' || b.disabled || b.contains(e) || scrollArrow(b)) continue;
                const k = b.getBoundingClientRect();
                if (k.width < 4 || k.height < 4 || k.bottom <= r.top || k.top >= r.bottom) continue;
                // Wholly inside the box, in its last 150 px: Prime Video's tiles each hold a button of their own, and
                // the tile in focus a hover card reaching near the edge, all before the row's own (2026-11-21).
                if (dir > 0 ? k.left >= q.right - 150 && k.right <= q.right + 1 : k.right <= q.left + 150 && k.left >= q.left - 1) return b;
              }
            }
            return null;
          };
          // A button laid over the row the item is in: level with a box that holds the item and not the button, and
          // inside it from side to side. Buttons side by side (a title page's) lie beside each other's boxes, not over.
          const overRow = (b, cur) => {
            if (b.tagName !== 'BUTTON') return false;
            const k = b.getBoundingClientRect();
            for (let p = cur.parentElement, n = 0; p && p !== document.body && n < 8 && !p.contains(b); p = p.parentElement, n++) {
              const q = p.getBoundingClientRect();
              if (k.left >= q.left - 1 && k.right <= q.right + 1 && k.top < q.bottom && k.bottom > q.top) return true;
            }
            return false;
          };
          // A dialog the page marks modal and shows: the last one wins. Netflix's detail panel is one, and OK on a card
          // opens it with the focus left on the card behind, so the arrows moved between the cards under it
          // (2026-11-21). One that measures nothing is not open: Netflix keeps a privacy dialog in the page all along.
          const openModal = () => {
            const all = document.querySelectorAll('[aria-modal="true"]');
            for (let i = all.length - 1; i >= 0; i--) {
              const m = all[i], r = m.getBoundingClientRect(), s = getComputedStyle(m);
              if (r.width >= 4 && r.height >= 4 && s.visibility !== 'hidden' && s.display !== 'none' && s.opacity !== '0') return m;
            }
            return null;
          };
          // In a bar fixed to the screen (the top menu): always on screen, so it would always look near.
          const pinned = (e) => { for (let p = e; p; p = p.parentElement) { const s = getComputedStyle(p).position; if (s === 'fixed' || s === 'sticky') return true; } return false; };
          const onScreen = (r) => r.right > 0 && r.left < innerWidth && r.bottom > 0 && r.top < innerHeight;
          // Where Left and Right move a caret. A checkbox, radio or button input has none: Left and Right on Netflix's
          // language checkboxes went nowhere (2026-11-21).
          const typing = (e) => e && (e.isContentEditable || /^(TEXTAREA|SELECT)$/.test(e.tagName)
            || (e.tagName === 'INPUT' && !/^(checkbox|radio|button|submit|reset)$/.test(e.type)));

          // The best candidate: the closest one in sight, from the page before the top menu (unless already in it).
          // Along a row (along: 1 right, -1 left), a tile past a carousel's edge counts too, and one past the edge of a
          // row with a button on that side: the carousel is told to show it, or the button is pressed.
          const rank = (found, fromBar, along) => {
            found.sort((a, b) => a.score - b.score);
            const shown = found.filter(f => !clipped(face(f.e)) || (along && (carousel(f.e) || pager(f.e, along))));
            return (shown.find(f => fromBar || !pinned(f.e)) || shown[0] || {}).e;
          };

          // Up and Down start the next line at its left, as on a TV (owner, 2026-11-21: Netflix and Prime Video went to
          // the item in the same column of the next row, so after a few Rights a row too short to reach that column was
          // passed over). The scoring still picks the line; the press then lands on the leftmost item of that line of
          // the same size, wholly on screen (a row slid half a tile out at its left starts at the tile after). From a
          // tile to a tile, a nearer row of tiles the scoring passed over (one too short) is the line instead. Items of
          // another size level with it are not the line: Prime's banner title is not a row with its small buttons.
          const like = (r, c) => r.width >= c.width * 0.6 && r.width <= c.width / 0.6 && r.height >= c.height * 0.6 && r.height <= c.height / 0.6;
          const lineStart = (found, to, c, inRow, fromBar) => {
            let t = found.find(f => f.e === to);
            if (!t) return to;
            const shown = found.filter(f => !clipped(face(f.e)) && (fromBar || !pinned(f.e)));
            const level = (f, g) => { const m = f.r.top + f.r.height / 2; return m >= g.r.top && m <= g.r.bottom; };
            if (inRow && like(t.r, c)) {
              const near = shown.filter(f => like(f.r, c)).reduce((a, b) => (!a || b.ahead < a.ahead ? b : a), null);
              if (near && near.ahead < t.ahead && !level(near, t)) t = near;
            }
            const band = shown.filter(f => level(f, t) && like(f.r, t.r));
            if (!band.includes(t)) band.push(t);
            const whole = band.filter(f => f.r.left >= -1 && f.r.right <= innerWidth + 1);
            return (whole.length ? whole : band).reduce((a, b) => b.r.left < a.r.left ? b : a).e;
          };

          // list: the items to choose from, when not every item under root (a player's buttons).
          const next = (cur, d, root, list) => {
            const c = face(cur).getBoundingClientRect(), cx = c.left + c.width / 2, cy = c.top + c.height / 2;
            const found = [], fromBar = pinned(cur);
            const all = list || items(root || cur.closest('[role="dialog"]') || document);
            // A tile in a row of tiles: another item of about its size lies level with it.
            const inRow = d[1] !== 0 && !list && all.some(({ e, r }) => e !== cur && !e.contains(cur) && !cur.contains(e) && r.top <= cy && r.bottom >= cy && like(r, c));
            for (const { e, r } of all) {
              if (e === cur || e.contains(cur) || cur.contains(e)) continue;
              // Laid over the item in focus, not beside it: Prime Video's focus card puts the episode's Download button
              // in the corner of its picture (2026-11-15).
              if (r.left >= c.left && r.right <= c.right && r.top >= c.top && r.bottom <= c.bottom) continue;
              // How far it lies in the direction pressed (edge to edge), and how far off to the side (centre to centre).
              const ahead = d[0] > 0 ? r.left - c.right : d[0] < 0 ? c.left - r.right : d[1] > 0 ? r.top - c.bottom : c.top - r.bottom;
              if (ahead < -Math.min(c.width, c.height) / 2) continue;
              // Left and Right stay in the row; Up and Down only go to what is on screen across.
              if (d[0] !== 0 && (r.bottom <= c.top || r.top >= c.bottom)) continue;
              if (d[1] !== 0 && (r.right <= 0 || r.left >= innerWidth)) continue;
              // Never more than a screen away: Prime Video adds rows only as the page nears its end, and pressing
              // quickly, Down from the last row there was went to the footer far below (2026-11-15).
              if (d[1] !== 0 && ahead > innerHeight) continue;
              // Down never goes from the page into a bar fixed to the screen: with the page scrolled up past the menu
              // bar, the bar lies below what is focused (Prime Video, 2026-11-15). Up reaches it.
              if (d[1] > 0 && !fromBar && pinned(e)) continue;
              // How far off to the side: from its centre to the nearest edge of the current item, none when it lies
              // across from it, so from an item stretched across the page the nearest one ahead wins (Prime Video's
              // title page, 2026-11-14: its logo link spans the page, and the synopsis under its middle beat Play).
              // How far apart the centres are only breaks ties.
              const mid = d[0] !== 0 ? r.top + r.height / 2 : r.left + r.width / 2;
              // Also none when it spans the current item's middle: from a tab under a wide button, the button
              // (Prime's Go ad free over its Episodes tab, 2026-11-15).
              const spans = d[0] !== 0 ? r.top <= cy && r.bottom >= cy : r.left <= cx && r.right >= cx;
              const off = spans ? 0 : d[0] !== 0 ? Math.max(c.top - mid, mid - c.bottom, 0) : Math.max(c.left - mid, mid - c.right, 0);
              const centres = Math.abs(mid - (d[0] !== 0 ? cy : cx));
              // How well the two line up across: the share of the wider one that the other covers. Lining up with
              // none of it counts as much as lying one more of the current item's own sizes away, so the tile under a
              // tile beats a small link between the rows, and Watch now under a title beats the small Watchlist button
              // beside it (Prime Video, 2026-11-15). From an item stretched across the page, whose size that way is
              // small, the nearest one ahead still wins.
              const shared = d[0] !== 0 ? Math.min(r.bottom, c.bottom) - Math.max(r.top, c.top) : Math.min(r.right, c.right) - Math.max(r.left, c.left);
              const share = Math.max(shared, 0) / (d[0] !== 0 ? Math.max(r.height, c.height) : Math.max(r.width, c.width));
              const size = d[0] !== 0 ? c.width : c.height;
              found.push({ e, r, ahead: Math.max(ahead, 0), score: Math.max(ahead, 0) + off * 2 + centres / 10 + (1 - share) * size });
            }
            // Along a row, a button laid over the row the item is in (over a box that holds the item, not the button)
            // is the row's own, for a mouse, and never a target: the tile past it is, and pager presses the button for
            // it. Prime Video's search results show "next 5 titles" over the row's edge, nearer than the tile it cuts,
            // and the focus stopped on it with the row never sliding; at the row's end it stays (2026-11-21).
            if (d[0] !== 0) for (let i = found.length - 1; i >= 0; i--) if (overRow(found[i].e, cur)) found.splice(i, 1);
            // Not among a player's buttons (list): Up there goes to the button above, as before.
            const ranked = rank(found, fromBar, d[0]);
            const to = d[1] !== 0 && !list && ranked ? lineStart(found, ranked, c, inRow, fromBar) : ranked;
            // Up and Down never pass a row of tabs, which switches what is shown under it: they stop on its selected
            // tab, as on a TV. From Prime Video's episodes, Up went to whichever of Episodes, Related and Details lay
            // nearest, or over them to the wide synopsis above (2026-11-15).
            if (d[1] !== 0 && to && cur.getAttribute('role') !== 'tab' && !(to.getAttribute('role') === 'tab' && to.getAttribute('aria-selected') === 'true')) {
              const past = found.find(f => f.e === to).ahead;
              // Tabs in a bar fixed to the screen are a menu, not a row in the page (Disney+'s For You, Disney+ and Hulu).
              const tab = found.find(f => f.e.getAttribute('role') === 'tab' && f.e.getAttribute('aria-selected') === 'true' && f.ahead <= past
                && (fromBar || !pinned(f.e)));
              if (tab) return tab.e;
            }
            return to;
          };

          // Nothing focused yet (a page just opened): start at the top left of the page, not in the top menu. In a
          // dialog, on its first item, as a browser focuses a dialog it opens: Netflix's panel has Play first and its
          // close button higher up, to the right.
          const first = (root) => {
            const found = [];
            let i = 0;
            for (const { e, r } of items(root || document)) if (onScreen(r)) found.push({ e, score: root ? i++ : r.top + r.left / 4 });
            return rank(found, false);
          };

          // A page whose items are all inside a frame of its own: Plex's sign-in (app.plex.tv/auth) holds Continue with
          // Google, Apple and Email in an auth-form frame while the focus stays on the outer page's body, so the arrows
          // found nothing (2026-11-29). The first button of a visible frame from the same site (its first link when it has
          // no button), in page order; the frame's own copy of this script takes the keys once the focus is inside.
          const intoFrame = () => {
            for (const f of document.querySelectorAll('iframe')) {
              const r = f.getBoundingClientRect();
              if (r.width < 4 || r.height < 4 || !onScreen(r)) continue;
              let d = null;
              try { d = f.contentDocument; } catch (e) { continue; }
              if (!d || !d.body) continue;
              const all = items(d);
              if (!all.length) continue;
              const order = (i) => (i.e.tagName === 'A' ? 1e6 : 0) + i.r.top + i.r.left / 4;
              return all.reduce((a, b) => (order(b) < order(a) ? b : a)).e;
            }
            return null;
          };

          // The player draws its control bar only for a pointer, never for a key (measured 2026-10-31), so in the player
          // each key also nudges a pointer at the middle of the screen, a pixel to one side and then the other.
          let side = 1;
          const nudge = () => {
            try {
              side = -side;
              const at = { bubbles: true, composed: true, clientX: Math.round(innerWidth / 2) + side, clientY: Math.round(innerHeight / 2) };
              const target = document.elementFromPoint(at.clientX, at.clientY) || document.body;
              target.dispatchEvent(new PointerEvent('pointermove', at));
              target.dispatchEvent(new MouseEvent('mousemove', at));
            } catch (e) { console.warn('tv nudge', e); }
          };

          // A video filling the screen inside a layer fixed over the page: a player that keeps the page's address
          // (Prime Video plays over its title page, 2026-11-14). Returns that layer. A trailer in the page itself is
          // not fixed, and the hidden layer measures nothing. On Netflix's player page (/watch/) nothing is fixed; its
          // player is the element round the video that takes the focus, and it holds the controls (2026-11-21).
          // PLAYER_LAYER (an app's PlayerLayer, a CSS selector) names the player round such a video where nothing tells:
          // Plex's is a layer that is not fixed, at the title page's address (2026-11-29). Minimised, its video is
          // small and it is no player. Nor is a video that is not shown: after Back from a film, Disney+'s new player
          // stays in every page, fixed, its video at the mini PC's full 1280 x 720 with visibility hidden, and every
          // page counted as a player, so the arrows moved nothing (2026-12-02). Nor is a layer behind the page (a
          // negative z-index): Disney+'s home page plays its banner's trailer, without sound, in that same element at z-index
          // -20, filling the mini PC's window under the page, so the arrows browsed nothing and Down in the profile
          // menu picked the trailer's Unmute (2026-12-12); a film plays in it at z-index 61.
          const playerLayer = () => {
            const watch = /\/watch\//.test(location.pathname);
            for (const v of document.querySelectorAll('video')) {
              const r = v.getBoundingClientRect();
              if (r.width < innerWidth * 0.9 || r.height < innerHeight * 0.9) continue;
              if (getComputedStyle(v).visibility === 'hidden') continue;
              let fixed = null;
              for (let p = v; p && !fixed; p = p.parentElement) if (getComputedStyle(p).position === 'fixed') fixed = p;
              if (fixed && parseInt(getComputedStyle(fixed).zIndex, 10) < 0) continue;
              if (PLAYER_LAYER) { const named = v.closest(PLAYER_LAYER); if (named) return named; }
              if (fixed) return fixed;
              if (watch) for (let p = v.parentElement; p; p = p.parentElement)
                if (p.hasAttribute('tabindex') && p.getAttribute('tabindex') !== '-1') return p;
            }
            return null;
          };

          // Prime's player listens for keys only with the focus inside it, and started from a play address the focus
          // stays on the page, so the remote's keys and the launcher's pause press reached nothing (2026-11-14). The
          // focus goes into the layer, and the key with it: Prime takes a key a script sends (measured).
          const intoPlayer = (layer, ev) => {
            if (layer.contains(deep())) return;
            layer.focus({ preventScroll: true });
            if (document.activeElement !== layer) return;
            ev.preventDefault();
            ev.stopImmediatePropagation();
            layer.dispatchEvent(new KeyboardEvent('keydown', { key: ev.key, code: ev.code, keyCode: ev.keyCode, which: ev.which,
              altKey: ev.altKey, ctrlKey: ev.ctrlKey, metaKey: ev.metaKey, shiftKey: ev.shiftKey, bubbles: true, cancelable: true, composed: true }));
          };

          // The buttons in a player layer, picked with Up and Down. Prime Video's player takes Left and Right to seek and
          // Up and Down for its own volume, so no key reached its buttons: Next Episode, the Next Up card's Hide, Like
          // (owner, 2026-11-15; the remote has its own volume keys). It draws them only after pointer activity, which
          // each key in the player sends. Up or Down picks the one nearest the bottom middle (pause), then the arrows
          // move between them and OK presses one; Up past the top row or Down past the bottom row goes back to
          // watching. Left, Right and OK stay the player's while nothing is picked, and again once the controls fade.
          // A player's buttons: an item holding other items is a box of them, not one (Netflix focuses its controls box
          // itself after a key, and Left and Right must still seek then, 2026-11-21).
          // PLAYER_CONTROLS (an app's PlayerControls, a CSS selector) names elements outside the layer that hold the
          // player's buttons. Disney+'s new player keeps its controls in an element beside the one the video is in,
          // each in a shadow root, so no button was ever found and Up and Down did nothing; Plex draws the list a
          // setting opens (its subtitles) under the page's body, and the arrows moved between the buttons behind it
          // (owner, 2026-12-02). While such an element shows buttons (the last one that does), they are the player's
          // buttons, and the arrows stay among them; with none, the layer's own, as before.
          const through = (root) => {
            const all = items(root);
            for (const e of [root, ...root.querySelectorAll('*')]) if (e.shadowRoot) all.push(...through(e.shadowRoot));
            return all;
          };
          const outside = (layer) => {
            if (!PLAYER_CONTROLS) return null;
            try {
              const roots = document.querySelectorAll(PLAYER_CONTROLS);
              for (let i = roots.length - 1; i >= 0; i--) {
                if (layer.contains(roots[i])) continue;
                const all = through(roots[i]);
                if (all.length) return all;
              }
            } catch (e) { console.warn('tv player controls', e); }
            return null;
          };
          // Inside something the page marks as turned off: the bare button inside a control Disney+ has disabled.
          const turnedOff = (e) => { for (let p = e.parentElement; p; p = p.parentElement) if (p.getAttribute('aria-disabled') === 'true') return true; return false; };
          const controls = (layer) => {
            const all = (outside(layer) || items(layer)).filter(a => !turnedOff(a.e));
            const held = (a) => all.filter(b => b !== a && a.e.contains(b.e));
            // A button drawn as a box (role button) round one bare button out of the tab order is that button:
            // Disney+'s controls, where the box has the label, the focus and the disabled state (2026-12-02).
            const shells = all.filter(a => { if (a.e.getAttribute('role') !== 'button') return false; const k = held(a); return k.length === 1 && k[0].e.getAttribute('tabindex') === '-1'; });
            return all.filter(a => shells.includes(a) || (!held(a).length && !shells.some(s => s.e.contains(a.e))));
          };
          const menuItem = (e) => /^menuitem/.test(e.getAttribute('role') || '');
          // An entry of a list: a menu's item, or one of a list of choices (Disney+'s subtitles are radio buttons).
          const entry = (e) => /^(menuitem|radio$|option$)/.test(e.getAttribute('role') || '');
          // Pause or Play first where there is one: Netflix has no button at the bottom middle, and the nearest was Next
          // episode, which a stray OK would press (2026-11-21). With a menu open, its first entry.
          const startIn = (layer) => {
            const shown = controls(layer).filter(c => onScreen(c.r)), menu = shown.some(c => menuItem(c.e));
            const found = shown.map(({ e, r }) => ({ e, score: menu ? (menuItem(e) ? 0 : 1e6) + r.top + r.left / 4
              : /^(pause|play)$/i.test((e.getAttribute('aria-label') || '').trim()) ? -1
              : Math.hypot(r.left + r.width / 2 - innerWidth / 2, r.top + r.height / 2 - innerHeight) }));
            return rank(found, true);
          };
          // A press as a mouse makes it. Plex takes one on its Expand Player button and on a menu's entries, where a
          // script's click() does nothing (measured 2026-11-29 and 2026-12-02); Disney+'s entries take one too.
          const mousePress = (b) => {
            const r = b.getBoundingClientRect();
            const at = { bubbles: true, cancelable: true, composed: true, view: window, button: 0, buttons: 1, pointerId: 1, pointerType: 'mouse',
              isPrimary: true, clientX: Math.round(r.left + r.width / 2), clientY: Math.round(r.top + r.height / 2) };
            const up = Object.assign({}, at, { buttons: 0 });
            b.dispatchEvent(new PointerEvent('pointerdown', at));
            b.dispatchEvent(new MouseEvent('mousedown', at));
            b.dispatchEvent(new PointerEvent('pointerup', up));
            b.dispatchEvent(new MouseEvent('mouseup', up));
            b.dispatchEvent(new MouseEvent('click', up));
          };
          // Prime draws no focus mark on its player buttons (outline none, a clear background, 2026-11-15): the
          // picked one gets the launcher's own.
          let marked = null;
          const pickStyle = document.createElement('style');
          // While a button is picked, no other shows a focus ring: Netflix keeps the focus, and its ring, on its play
          // button, so two buttons looked picked (2026-11-21).
          pickStyle.textContent = '[data-tv-pick] { outline: 3px solid #fff !important; outline-offset: 4px !important; }'
            + ' html:has([data-tv-pick]) :focus:not([data-tv-pick]) { outline: none !important; }';
          // A page's style does not reach into a shadow root (Disney+'s buttons): there the outline goes on the button
          // itself.
          const shadowed = (e) => e.getRootNode() !== document;
          const mark = (e) => {
            if (marked && marked !== e) {
              marked.removeAttribute('data-tv-pick');
              if (shadowed(marked)) { marked.style.removeProperty('outline'); marked.style.removeProperty('outline-offset'); }
            }
            marked = e;
            if (!e) return;
            if (!pickStyle.parentNode) (document.head || document.documentElement).appendChild(pickStyle);
            e.setAttribute('data-tv-pick', '');
            if (shadowed(e)) { e.style.setProperty('outline', '3px solid #fff', 'important'); e.style.setProperty('outline-offset', '4px', 'important'); }
          };
          const pickOn = (to, layer) => {
            to.focus({ preventScroll: true });
            mark(to);
            // An entry below the edge of a list that scrolls (Plex's subtitles) is brought into view.
            if (!layer.contains(to)) face(to).scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
          };
          // What OK on a picked button did, looked at a moment later. opened: the button stayed and more buttons came
          // (Plex's Settings panel, well to the left of its button), so Up and Down from it go into them first. opener:
          // the button went and a list's entries came (Plex's subtitles in place of the player's buttons, Disney+'s
          // in place of its Settings list), so the pick moves into the list, on the entry marked as chosen or else
          // the first, and back to the button once the list has gone and the button is there again. Nothing when the
          // viewer has moved the pick meanwhile.
          let opened = null, opener = null;
          const settle = (layer, pressed, before) => {
            const was = new Set(before.map(i => i.e));
            const later = (waits) => setTimeout(() => {
              try {
                if (marked && marked !== pressed) return;
                const now = controls(layer), has = (e) => now.some(i => i.e === e);
                const more = () => { if (waits.length > 1) later(waits.slice(1)); };
                if (has(pressed)) {
                  const fresh = now.filter(i => !was.has(i.e));
                  if (fresh.length) opened = { by: pressed, items: new Set(fresh.map(i => i.e)) }; else more();
                } else if (opener && has(opener)) { const to = opener; opener = null; pickOn(to, layer); }
                else {
                  const fresh = now.filter(i => !was.has(i.e) && entry(i.e) && onScreen(i.r));
                  if (!fresh.length) { more(); return; }
                  const order = (i) => (i.e.getAttribute('aria-checked') === 'true' ? -1e6 : 0) + i.r.top + i.r.left / 4;
                  opener = pressed;
                  pickOn(fresh.reduce((a, b) => (order(b) < order(a) ? b : a)).e, layer);
                }
              } catch (e) { console.warn('tv player buttons', e); }
            }, waits[0]);
            later([150, 250, 400]);
          };
          // Escape (the remote's Back, where the launcher sends it) that closes a list the pick was in: a moment later
          // the pick is back on the button that opened it, as after OK on an entry. Not while the list is still there.
          const backToOpener = (layer) => {
            if (!opener) return;
            setTimeout(() => {
              try {
                const now = controls(layer), to = opener;
                if (!to || !now.some(i => i.e === to && onScreen(i.r)) || (marked && now.some(i => i.e === marked))) return;
                opener = null;
                pickOn(to, layer);
              } catch (e) { console.warn('tv player buttons', e); }
            }, 250);
          };
          const pickKey = (layer, ev) => {
            const d = DIRS[ev.key];
            if ((!d && ev.key !== 'Enter') || ev.altKey || ev.ctrlKey || ev.metaKey || ev.shiftKey) return false;
            // The picked button is the one the launcher marked, not the focus: Netflix keeps the focus on its play button,
            // and a script's focus() on another of its buttons does nothing (measured 2026-11-21), so the next press
            // started from Pause again. Once the controls fade the marked button is no longer one of them. With none
            // marked, a player button with the focus counts, as before (Prime).
            const buttons = controls(layer);
            // On the screen: Plex slides its control bar below the screen's edge when it fades, where its buttons
            // still measure, and a button picked before that held the arrows and OK unseen (2026-12-02).
            const there = (e) => e && e !== layer && buttons.some(i => i.e === e);
            const own = (e) => e && e !== layer && buttons.some(i => i.e === e && onScreen(i.r));
            // Back to watching: the focus on the layer, or off the button when the layer cannot take it (Disney+'s).
            const watch = (held) => { layer.focus({ preventScroll: true }); const on = deep(); if (held(on)) on.blur(); mark(null); };
            // The marked button has gone, faded or left the screen: the pick is over, so it is not there again,
            // unasked, when the controls come back.
            if (marked && !(marked.isConnected && own(marked))) { if (there(deep()) && !own(deep())) watch(there); else mark(null); }
            const cur = marked ? marked : own(deep()) ? deep() : null;
            const picked = !!cur;
            if (!picked && (!d || d[1] === 0)) return false;
            ev.preventDefault();
            ev.stopImmediatePropagation();
            if (picked && !d) {
              if (entry(cur)) mousePress(cur); else cur.click();
              settle(layer, cur, buttons);
              afterPlayer(layer);
              return true;
            }
            if (picked) {
              const into = d[1] !== 0 && opened && opened.by === cur ? buttons.filter(i => opened.items.has(i.e)) : [];
              const to = (into.length && next(cur, d, layer, into)) || next(cur, d, layer, buttons);
              if (to) pickOn(to, layer);
              // Past the top or bottom row: back to watching. Not out of a list, which stays open. A layer that
              // cannot take the focus (Disney+'s) leaves it on the button, which then gives it up.
              else if (d[1] !== 0 && !entry(cur)) watch(own);
              return true;
            }
            // The controls come a moment after the launcher's mouse move, so a press with none yet tries again.
            const pick = () => { const to = startIn(layer); if (to) pickOn(to, layer); return !!to; };
            const later = (waits) => setTimeout(() => {
              try { if (!pick() && waits.length > 1) later(waits.slice(1)); } catch (e) { console.warn('tv player buttons', e); }
            }, waits[0]);
            if (!pick()) later([250, 350]);
            return true;
          };

          // Once the player layer closes (Back, or its own Close player picked with OK), the focus goes to the page
          // button FocusAfterPlayer names. Prime Video left it on the page's body, so the next arrow started again at
          // the top of the title page (2026-11-21); the owner wants its Resume button. Only while nothing on the page
          // has the focus, and only for a layer that closes within about a second. Prime then redraws the page and
          // drops the focus to the body again (Resume 281 ms, BODY 361 ms after Back), so it looks again until about
          // 1.4 s, and stops once anything else has the focus (the viewer moved on).
          const afterPlayer = (layer) => {
            if (!AFTER_PLAYER) return;
            const later = (waits) => setTimeout(() => {
              try {
                const more = () => { if (waits.length > 1) later(waits.slice(1)); };
                if (playerLayer()) { more(); return; }
                const cur = deep(), to = document.querySelector(AFTER_PLAYER);
                if (cur && cur === to) { more(); return; }
                if (cur && cur !== document.body && cur !== document.documentElement && !layer.contains(cur)) return;
                if (!to || !usable(to)) return;
                to.focus({ preventScroll: true });
                const r = face(to).getBoundingClientRect();
                placed = { e: to, y: r.top + scrollY };
                // Well on screen it stays put; else to the middle, as the arrows do: scrolled only as far as showed it,
                // Resume ended under Prime's fixed menu bar (back from an episode further down, 2026-11-21).
                if (r.top < innerHeight * 0.1 || r.bottom > innerHeight * 0.9)
                  face(to).scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
                more();
              } catch (e) { console.warn('tv after player', e); }
            }, waits[0]);
            later([150, 250, 400, 600]);
          };
          // Prime Video draws its controls only for a real mouse move: a DevTools mouse move brought them, scripted
          // pointer and mouse events did not (measured 2026-11-15). So the page asks the launcher for one, at the
          // middle of the screen and a pixel to one side and then the other, so each one is a movement.
          let wakeSide = 1;
          const wake = () => {
            const wv = window.chrome && window.chrome.webview;
            if (!wv) return;
            wakeSide = -wakeSide;
            wv.postMessage({ tvPointer: 'wake', x: Math.round(innerWidth / 2) + wakeSide, y: Math.round(innerHeight / 2) });
          };

          // A mouse pointer resting over the page does not mix with the arrows: as they scroll the page, the tiles
          // pass under it and the page reacts to it. Prime Video's hover cards took the focus from the tile the
          // arrows had reached, so the next press started again at the top, and made the rows grow (2026-11-15).
          // While the arrows are in use the page ignores the pointer; moving the mouse gives it back. A mouse event
          // whose screen position has not changed is not a move.
          const remote = document.createElement('style');
          remote.textContent = 'html.tv-keys, html.tv-keys * { pointer-events: none !important; }';
          const keysMode = (on) => {
            const html = document.documentElement;
            if (!html) return;
            if (on && !remote.parentNode) (document.head || html).appendChild(remote);
            if (on) html.classList.add('tv-keys'); else html.classList.remove('tv-keys');
          };
          // Where on the page (not on the screen) the arrows last put the focus, and when the last arrow came.
          let placed = null, last = -Infinity;

          // A list of a menu's entries open on the page, outside a player: Plex's sort, type and filter lists, opened
          // by OK on a button, in a Menu-menuPortal element under the body, with the focus left on the body. The
          // arrows went to the top bar, and from an entry Down went to the sidebar link level with the next entry
          // (owner, 2026-12-12). While one shows, a press with nothing focused starts on its chosen entry (marked as
          // checked, selected or current, or by Plex's isSelected class, its only mark), else the first; in it the
          // arrows move among its entries only, as in a player's list. Once it has gone, a press with nothing focused
          // goes back to the button that opened it.
          let listFrom = null;
          const pageList = () => { const all = items(document).filter(i => menuItem(i.e) && onScreen(i.r)); return all.length ? all : null; };
          const chosen = (e) => ['aria-checked', 'aria-selected', 'aria-current'].some(a => e.getAttribute(a) === 'true')
            || /isSelected/.test(e.getAttribute('class') || '');
          // The press handled by a list, or by going back to its button: true when it was.
          const listKey = (cur, d, nothing) => {
            const list = pageList();
            if (list && list.some(i => i.e === cur)) {
              const to = next(cur, d, null, list);
              if (to) { to.focus({ preventScroll: true }); face(to).scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' }); }
              return true;
            }
            if (!nothing) { listFrom = null; return false; }
            if (list) {
              if (placed && placed.e.isConnected && !list.some(i => i.e === placed.e)) listFrom = placed.e;
              const order = (i) => (chosen(i.e) ? -1e6 : 0) + i.r.top + i.r.left / 4;
              const to = list.reduce((a, b) => (order(b) < order(a) ? b : a)).e;
              to.focus({ preventScroll: true });
              face(to).scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
              placed = { e: to, y: face(to).getBoundingClientRect().top + scrollY };
              return true;
            }
            const back = listFrom;
            listFrom = null;
            if (!back || !back.isConnected || !usable(back) || !onScreen(face(back).getBoundingClientRect())) return false;
            back.focus({ preventScroll: true });
            placed = { e: back, y: face(back).getBoundingClientRect().top + scrollY };
            return true;
          };
          let at = null;
          window.addEventListener('mousemove', (ev) => {
            if (!ev.isTrusted) return;
            const now = ev.screenX + ',' + ev.screenY;
            if (at !== null && now !== at) keysMode(false);
            at = now;
          }, true);

          // The remote's 3-lines key (the launcher's ItemMenu sends 'tv-menu'): the hover card a page shows for the item
          // under a resting mouse, opened for the item in focus, with the focus moved into it; pressed again, or an
          // arrow out of the card, closes it. Prime Video shows Resume, the trailer, its watchlist and hide buttons
          // only there (owner, 2026-11-15; a scripted hover opens it within 200 ms, a scripted leave closes it).
          let card = null;
          const point = (e, types, x, y) => {
            for (const t of types)
              e.dispatchEvent(new (t.startsWith('pointer') ? PointerEvent : MouseEvent)(t, { bubbles: !/enter|leave/.test(t), cancelable: true,
                composed: true, clientX: x, clientY: y, view: window, relatedTarget: /out|leave/.test(t) ? document.body : null }));
          };
          const LEAVE = ['pointerout', 'pointerleave', 'mouseout', 'mouseleave'];
          const closeCard = (refocus) => {
            if (!card) return;
            const e = card.e;
            card = null;
            point(e, LEAVE, 0, 0);
            if (refocus && e.isConnected) e.focus({ preventScroll: true });
          };
          window.addEventListener('tv-menu', () => {
            try {
              if (card) { closeCard(true); return; }
              const e = deep();
              if (!e || e === document.body || e === document.documentElement) return;
              const before = new Set(items(document).map(i => i.e));
              const r = face(e).getBoundingClientRect();
              point(e, ['pointerover', 'pointerenter', 'mouseover', 'mouseenter', 'pointermove', 'mousemove'],
                Math.round(r.left + r.width / 2), Math.round(r.top + r.height / 2));
              setTimeout(() => {
                try {
                  const fresh = items(document).filter(i => !before.has(i.e));
                  if (!fresh.length) { point(e, LEAVE, 0, 0); return; }
                  card = { e, items: new Set(fresh.map(i => i.e)) };
                  // The first of the card, not the picture it lays over the item.
                  const apart = fresh.filter(i => i.r.top >= r.bottom || i.r.bottom <= r.top || i.r.left >= r.right || i.r.right <= r.left);
                  const pick = (apart.length ? apart : fresh).sort((a, b) => (a.r.top + a.r.left / 4) - (b.r.top + b.r.left / 4))[0];
                  pick.e.focus({ preventScroll: true });
                  placed = { e: pick.e, y: pick.r.top + scrollY };
                } catch (err) { console.warn('tv menu', err); }
              }, 300);
            } catch (err) { console.warn('tv menu', err); }
          });

          // PLAYER_EXPAND (an app's PlayerExpand, a CSS selector) names the button that turns the app's small player
          // into its full one. Plex starts new playback in the state its player is in, so while its bar at the bottom
          // is open (a film restored from the last visit, or one left playing with Back) a film the viewer starts plays
          // there, and the bar's Expand Player is at opacity 0, for a mouse (2026-11-29). A video that starts within
          // 15 s of the viewer's OK, with no player filling the screen, presses it once, as a mouse would: Plex takes a
          // script's pointer press, not a click() or a script's Enter (measured). Playback the viewer did not start
          // with OK (left playing by Back, the next advert) stays where it is. Resume on the film already in the bar
          // starts nothing (Plex leaves it paused there), so OK on the FOCUS_FIRST item (Plex's Play or Resume) that
          // 1.5 s later still has the focus, with the player still small, presses it too; Plex's own "Resume from"
          // choice takes the focus, and then the film starts from there.
          let okAt = -Infinity;
          const expandPlayer = () => {
            const b = PLAYER_EXPAND && !playerLayer() ? document.querySelector(PLAYER_EXPAND) : null;
            if (!b) return;
            okAt = -Infinity;
            mousePress(b);
          };
          window.addEventListener('play', (ev) => {
            try {
              if (ev.target && ev.target.tagName === 'VIDEO' && performance.now() - okAt <= 15000) expandPlayer();
            } catch (e) { console.warn('tv player expand', e); }
          }, true);
          const okPressed = () => {
            const at = okAt = performance.now(), on = deep();
            if (!PLAYER_EXPAND || !FOCUS_FIRST || !on || on !== document.querySelector(FOCUS_FIRST)) return;
            setTimeout(() => {
              try { if (okAt === at && deep() === on) expandPlayer(); } catch (e) { console.warn('tv player expand', e); }
            }, 1500);
          };

          // The key-up of a key the picker took is kept from the page too: Disney+'s buttons act on it as well, so OK
          // pressed and let go at once on Settings opened its list and shut it again (measured 2026-12-02).
          let taken = null;
          window.addEventListener('keyup', (ev) => {
            if (ev.key !== taken) return;
            taken = null;
            ev.preventDefault();
            ev.stopImmediatePropagation();
          }, true);

          window.addEventListener('keydown', (ev) => {
            if (ev.key === 'Enter') try { okPressed(); } catch (e) { console.warn('tv player expand', e); }
            const layer = playerLayer();
            // A player page of its own: Disney+'s /play/, Netflix's /watch/ (Netflix seeks on Left and Right and sets
            // its volume on Up and Down itself; its video is in layers that are not fixed, 2026-11-21).
            if (/\/(play|watch)\//.test(location.pathname) || document.fullscreenElement || layer) {
              try { keysMode(false); } catch (e) { console.warn('tv pointer', e); }
              nudge();
              try { if (layer) wake(); } catch (e) { console.warn('tv player wake', e); }
              if (layer && ev.key === 'Escape') { afterPlayer(layer); backToOpener(layer); }
              try { if (layer && pickKey(layer, ev)) { taken = ev.key; return; } } catch (e) { console.warn('tv player buttons', e); }
              try { if (layer) intoPlayer(layer, ev); } catch (e) { console.warn('tv player focus', e); }
              return;
            }
            if (ev.altKey || ev.ctrlKey || ev.metaKey || ev.shiftKey) return;
            const cur = deep();
            // OK on a checkbox ticks it: a page ticks one with Space, not Enter, and the remote has no Space.
            if (ev.key === 'Enter' && cur && cur.tagName === 'INPUT' && (cur.type === 'checkbox' || cur.type === 'radio')) {
              ev.preventDefault();
              ev.stopImmediatePropagation();
              cur.click();
              return;
            }
            const d = DIRS[ev.key];
            if (!d) return;
            if (typing(cur) && d[0] !== 0) return;
            ev.preventDefault();
            ev.stopImmediatePropagation();
            try { keysMode(true); } catch (e) { console.warn('tv pointer', e); }
            // Someone is there: Prime Video fades its title page's details out while the trailer plays and brings them
            // back on a mouse move, but the arrows take the key before the page sees it (2026-11-15). A scripted move,
            // so the remote mode stays.
            try { document.body.dispatchEvent(new MouseEvent('mousemove', { bubbles: true, clientX: Math.round(innerWidth / 2), clientY: Math.round(innerHeight / 2) })); }
            catch (e) { console.warn('tv wake', e); }
            try {
              // Far out of sight counts as nothing focused when the page grew or moved under the focus: Prime Video
              // adds rows above its footer, which Down had reached while it was the end of the page (2026-11-15). Not
              // when the arrows only ran ahead of the scroll (a held key): the focus is where they put it on the page.
              const now = performance.now(), quick = now - last < 400;
              last = now;
              const nothing = !cur || cur === document.body || cur === document.documentElement;
              if (listKey(cur, d, nothing)) return;
              const c = nothing ? null : face(cur).getBoundingClientRect();
              const away = c && (c.top > innerHeight * 1.5 || c.bottom < -innerHeight / 2)
                && !(placed && placed.e === cur && Math.abs(c.top + scrollY - placed.y) < innerHeight / 2);
              // A modal dialog open with the focus outside it: start in the dialog.
              const modal = openModal(), outside = modal && !(cur && modal.contains(cur));
              const start = nothing || away || outside;
              // Nothing focused yet: the item FOCUS_FIRST (an app's FocusFirst, a CSS selector) names, when the page
              // shows it. Plex's title page opens with nothing focused, and Play took 5 to 7 presses (2026-11-29).
              const named = start && !outside && FOCUS_FIRST ? document.querySelector(FOCUS_FIRST) : null;
              const to = named && usable(named) && onScreen(face(named).getBoundingClientRect()) ? named
                : start ? first(outside ? modal : null) : next(cur, d);
              // Nothing on the page at all: into a frame that holds the page's items (Plex's sign-in).
              const framed = !to && start ? intoFrame() : null;
              if (framed) { framed.focus({ preventScroll: true }); return; }
              // Nothing within a screen up or down: the page moves on a little, so it can show more.
              if (!to && !start && d[1] !== 0) window.scrollBy({ top: d[1] * Math.round(innerHeight / 3), behavior: quick ? 'instant' : 'smooth' });
              if (!to) return;
              if (card && !card.items.has(to)) closeCard(false);
              // A carousel tile not wholly in the carousel's box (hidden, or cut by its edge) is slid into sight.
              // Scrolling into view would scroll the carousel's clipping box itself, behind the carousel's back.
              const box = carousel(to), r = face(to).getBoundingClientRect(), q = box && box.getBoundingClientRect();
              const cut = box && (r.left < q.left - 1 || r.right > q.right + 1);
              const slide = cut ? Array.prototype.indexOf.call(box.swiper.slides, to.closest('.swiper-slide')) : -1;
              // A tile past the edge of a row with its own button on that side: the button slides the row.
              const rowButton = !box && !start && d[0] !== 0 ? pager(to, d[0]) : null;
              to.focus({ preventScroll: true });
              placed = { e: to, y: r.top + scrollY };
              // A smooth scroll lags behind quick presses and a held key, so those scroll at once.
              if (slide >= 0) box.swiper.slideTo(slide);
              else if (rowButton) rowButton.click();
              else face(to).scrollIntoView({ block: 'center', inline: 'nearest', behavior: quick ? 'instant' : 'smooth' });
            } catch (e) { console.warn('tv arrows', e); }
          }, true);
        })();
        """;

    /// <summary>
    /// The arrows' script. Each setting is a CSS selector, or null: FocusAfterPlayer names the page button that takes
    /// the focus once the player layer closes, PlayerLayer the player round a video filling the screen, FocusFirst
    /// the item the first press goes to when nothing has the focus, PlayerExpand the button that turns a small player
    /// into the full one, PlayerControls the elements outside the player layer that hold the player's buttons. Each
    /// goes in as a JSON string, so no selector can end the script.
    /// </summary>
    public static string ArrowNav(string? focusAfterPlayer, string? playerLayer = null, string? focusFirst = null, string? playerExpand = null,
        string? playerControls = null) =>
        ArrowNavScript.Replace("__AFTER_PLAYER__", Json(focusAfterPlayer)).Replace("__PLAYER_LAYER__", Json(playerLayer))
            .Replace("__FOCUS_FIRST__", Json(focusFirst)).Replace("__PLAYER_EXPAND__", Json(playerExpand))
            .Replace("__PLAYER_CONTROLS__", Json(playerControls));

    private static string Json(string? selector) => selector is null ? "null" : JsonSerializer.Serialize(selector);

    // Runs in every YouTube page with PhoneMic, before the page's own scripts, and hands YouTube's voice search the
    // phone's sound in place of a microphone. Measured in a spike on 2026-10-31:
    // YouTube asks getUserMedia for audio and recognises whatever stream comes back, here a 16 kHz
    // MediaStreamAudioDestinationNode fed with the samples; it hides its microphone unless enumerateDevices lists an
    // audioinput, and the mini PC has none, so one is always listed. The launcher arms the next audio request and
    // then sends the key that makes YouTube listen (VK 12290). The "start" message and the key travel on different
    // channels, so the launcher arms through window[Symbol.for('tvMic.arm')] with ExecuteScriptAsync and presses the
    // key only once that returns true; "start" does the same. YouTube ended the listening about 0.6 s after the
    // speech ended (spike, item 8), but whether it calls stop() on the track was not checked: if it does, the page
    // posts "stopped"; if not, the stream ends only on "end" (the phone's stop or the launcher's 15 s limit).
    // Without chrome.webview (no launcher) it changes nothing, and while idle it does no work. Never throws,
    // whatever the message.
    public const string PhoneMic = """
        (() => {
          try {
            const wv = window.chrome && window.chrome.webview;
            const md = navigator.mediaDevices;
            if (!wv || !md || typeof md.getUserMedia !== 'function') return;
            const RATE = 16000, HOLD = 15 * RATE;
            let armed = false, held = [], heldSamples = 0, live = null;

            const warn = (e) => console.warn('tv mic', e);
            // PCM16 little-endian mono in base64, as samples from -1 to 1; null for anything else.
            const decode = (pcm) => {
              if (typeof pcm !== 'string') return null;
              const bin = atob(pcm), n = bin.length >> 1;
              if (!n) return null;
              const f = new Float32Array(n);
              for (let i = 0; i < n; i++) {
                const v = bin.charCodeAt(2 * i) | (bin.charCodeAt(2 * i + 1) << 8);
                f[i] = (v > 32767 ? v - 65536 : v) / 32768;
              }
              return f;
            };
            // Each piece starts where the last one ends, or now after a gap in the network.
            const play = (s, f) => {
              const b = s.ctx.createBuffer(1, f.length, RATE);
              b.getChannelData(0).set(f);
              const src = s.ctx.createBufferSource();
              src.buffer = b;
              src.connect(s.dest);
              const at = Math.max(s.next, s.ctx.currentTime);
              src.start(at);
              s.next = at + f.length / RATE;
            };
            const disarm = () => { armed = false; held = []; heldSamples = 0; };
            // Ends the stream YouTube has, once, however it ends; tells the launcher unless it asked for a new one.
            const finish = (s, tell) => {
              if (!s || s.done) return;
              s.done = true;
              if (live === s) live = null;
              try { s.stops.forEach(stop => stop()); } catch (e) { warn(e); }
              try { s.ctx.close().catch(() => {}); } catch (e) { warn(e); }
              if (tell) { try { wv.postMessage({ tvMic: 'stopped' }); } catch (e) { warn(e); } }
            };
            const open = () => {
              const ctx = new AudioContext({ sampleRate: RATE });
              const dest = ctx.createMediaStreamDestination();
              const s = { ctx, dest, next: 0, done: false, stops: [] };
              for (const t of dest.stream.getTracks()) {
                const stop = t.stop.bind(t);
                s.stops.push(stop);
                t.stop = () => { stop(); finish(s, true); };
              }
              if (ctx.state === 'suspended') ctx.resume().catch(() => {});
              live = s;
              // Sound the phone sent before YouTube asked: the key and YouTube's request race the phone.
              held.forEach(f => play(s, f));
              disarm();
              return dest.stream;
            };

            // A stream still open is closed without telling the launcher, which has just started a new session.
            const arm = () => { finish(live, false); disarm(); armed = true; return true; };
            Object.defineProperty(window, Symbol.for('tvMic.arm'), { value: arm, enumerable: false, writable: false });

            const realGetUserMedia = md.getUserMedia;
            md.getUserMedia = function (c) {
              if (armed && c && c.audio && !c.video) {
                try { return Promise.resolve(open()); } catch (e) { warn(e); disarm(); }
              }
              return realGetUserMedia.apply(this, arguments);
            };

            const phone = Object.create(typeof MediaDeviceInfo === 'function' ? MediaDeviceInfo.prototype : Object.prototype, {
              deviceId: { value: 'tv-phone', enumerable: true },
              kind: { value: 'audioinput', enumerable: true },
              label: { value: 'Phone', enumerable: true },
              groupId: { value: 'tv-phone', enumerable: true },
              toJSON: { value: () => ({ deviceId: 'tv-phone', kind: 'audioinput', label: 'Phone', groupId: 'tv-phone' }) },
            });
            const realEnumerate = md.enumerateDevices;
            md.enumerateDevices = function () {
              let real;
              try { real = Promise.resolve(realEnumerate.apply(this, arguments)); } catch (e) { real = Promise.resolve([]); }
              return real.catch(() => []).then(list => Array.from(list || []).concat(phone));
            };

            // YouTube never asked in the spike; answered anyway, as a box with a microphone would.
            const perms = navigator.permissions;
            if (perms && typeof perms.query === 'function') {
              const realQuery = perms.query;
              perms.query = function (d) {
                if (d && d.name === 'microphone') {
                  return Promise.resolve({ name: 'microphone', state: 'granted', onchange: null,
                    addEventListener() {}, removeEventListener() {}, dispatchEvent() { return false; } });
                }
                return realQuery.apply(this, arguments);
              };
            }

            wv.addEventListener('message', (e) => {
              try {
                const m = e && e.data;
                if (!m || typeof m !== 'object') return;
                if (m.tvMic === 'start') {
                  arm();
                } else if (m.tvMic === 'audio') {
                  if (!live && !armed) return;
                  const f = decode(m.pcm);
                  if (!f) return;
                  if (live) play(live, f);
                  else if (heldSamples + f.length <= HOLD) { held.push(f); heldSamples += f.length; }
                } else if (m.tvMic === 'end') {
                  disarm();
                  finish(live, true);
                }
              } catch (err) { warn(err); }
            });
          } catch (e) { console.warn('tv mic', e); }
        })();
        """;

    // Runs in every page before its own scripts: each <video> is routed through a gain and a limiter when it
    // first plays, so the boost survives reloads and new titles.
    private const string BoostScript = """
        (() => {
          const state = window.__tvBoost = { gain: __GAIN__, nodes: [] };
          state.set = (g) => { state.gain = g; state.nodes.forEach(n => n.gain.value = g); return g; };
          const attach = (v) => {
            if (!(v instanceof HTMLVideoElement) || v.__tvBoost) return;
            v.__tvBoost = true;
            const ctx = new AudioContext();
            const src = ctx.createMediaElementSource(v);
            const gain = ctx.createGain(); gain.gain.value = state.gain;
            const lim = ctx.createDynamicsCompressor();
            lim.threshold.value = -3; lim.knee.value = 0; lim.ratio.value = 20; lim.attack.value = 0.003; lim.release.value = 0.25;
            src.connect(gain); gain.connect(lim); lim.connect(ctx.destination);
            state.nodes.push(gain);
            v.__tvCtx = ctx;
          };
          const play = HTMLMediaElement.prototype.play;
          HTMLMediaElement.prototype.play = function () {
            try { attach(this); if (this.__tvCtx) this.__tvCtx.resume(); } catch (e) { console.warn('tv boost', e); }
            return play.apply(this, arguments);
          };
        })();
        """;

    /// <summary>The boost script for new pages, starting at <paramref name="gain"/> (1 is no boost).</summary>
    public static string Boost(double gain) => BoostScript.Replace("__GAIN__", Number(gain));

    /// <summary>Changes the gain in the page already loaded; null when that page has no boost yet.</summary>
    public static string SetBoostGain(double gain) => $"window.__tvBoost ? window.__tvBoost.set({Number(gain)}) : null";

    // A German Windows would write 1.5 as "1,5", which is not a number in JavaScript.
    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
}
