// Runs the real Resources/shell.js in a minimal fake page with a fake WebView2 bridge and a fake
// Stremio core (state shapes copied from the live web.stremio.com player model).
// Usage (Node 18+, from the repo root): node tests/shell-session.test.js
'use strict';
const fs = require('fs');
const vm = require('vm');

const path = require('path');
const source = fs.readFileSync(process.argv[2] || path.join(__dirname, '..', 'StremioXbox', 'Resources', 'shell.js'), 'utf8');

// ---- Fake page: hash history with async popstate/hashchange like a browser ----
const winListeners = {};
function fire(type, event) { event = event || { type: type }; (winListeners[type] || []).forEach(function (f) { f(event); }); return event; }
function keyEvent(key, keyCode) {
    return { type: 'keydown', key: key, keyCode: keyCode, isTrusted: true, target: {}, prevented: false, stopped: false,
        preventDefault: function () { this.prevented = true; }, stopImmediatePropagation: function () { this.stopped = true; } };
}
let stack = [''];
let idx = 0;
function hashOf(url) { const i = String(url).indexOf('#'); return i >= 0 ? String(url).slice(i) : ''; }
const location = {
    get hash() { return stack[idx]; },
    set hash(v) {
        v = String(v);
        v = v.charAt(0) === '#' ? v : '#' + v;
        stack = stack.slice(0, idx + 1); stack.push(v); idx++;
        setTimeout(function () { fire('popstate'); fire('hashchange'); }, 0);
    },
    replace: function (url) {
        stack[idx] = hashOf(url);
        setTimeout(function () { fire('popstate'); fire('hashchange'); }, 0);
    },
    href: 'https://web.stremio.com/'
};
const history = {
    pushState: function (s, t, url) { stack = stack.slice(0, idx + 1); stack.push(hashOf(url)); idx++; },
    replaceState: function (s, t, url) { stack[idx] = hashOf(url); },
    back: function () { if (idx > 0) { idx--; setTimeout(function () { fire('popstate'); }, 0); } }
};
// A controller is connected, as on an Xbox: Stremio Web's own gamepad support would see it.
function Navigator() {}
Navigator.prototype.getGamepads = function () { return [{ id: 'Xbox Controller', buttons: [], axes: [0, 0] }]; };
const navigator = new Navigator();
navigator.userAgent = 'test';
const classes = {};
const docEvents = {};
function focusField(field) {
    document.activeElement = field;
    (docEvents.focusin || []).forEach(fn => fn({ target: field }));
    return postsOf('textFocus').slice(-1)[0]?.id;
}
const document = {
    addEventListener: function (type, fn) { (docEvents[type] ||= []).push(fn); }, querySelectorAll: function () { return []; }, querySelector: function () { return null; }, getElementById: function () { return null; },
    activeElement: null, body: {}, documentElement: { classList: { add: function (c) { classes[c] = true; }, remove: function (c) { delete classes[c]; } } }, head: { appendChild: function () {} },
    createElement: function () { return { classList: { add: function () {}, remove: function () {} } }; }
};

// ---- Fake WebView2 bridge ----
let posts = [];
const hostListeners = [];
const webview = {
    postMessage: function (m) { posts.push(JSON.parse(m)); },
    addEventListener: function (t, f) { hostListeners.push(f); }
};
function send(m) { hostListeners.forEach(function (f) { f({ data: JSON.stringify(m) }); }); }

// ---- Fake Stremio core ----
let coreLog = [];
let loaded = null;
function playerState() {
    if (!loaded) { return { selected: null, metaItem: null, libraryItem: null, nextVideo: null, seriesInfo: null }; }
    return {
        selected: loaded,
        title: 'Breaking Bad - Pilot (1x1)',
        metaItem: { type: 'Ready', content: { name: 'Breaking Bad', background: 'https://img.example/bg.jpg',
            videos: [{ id: 'tt0903747:1:1', title: 'Pilot', season: 1, episode: 1 }, { id: 'tt0903747:1:2', title: "Cat's in the Bag...", season: 1, episode: 2 }] } },
        seriesInfo: { season: 1, episode: 1 },
        introOutro: { intro: { from: 5000, to: 62000, duration: 57000 }, outro: null },
        libraryItem: { _id: 'tt0903747', state: { video_id: 'tt0903747:1:1', timeOffset: 1500000 } },
        nextVideo: { id: 'tt0903747:1:2', title: "Cat's in the Bag...", season: 1, episode: 2,
            deepLinks: { player: null, metaDetailsStreams: '#/detail/series/tt0903747/tt0903747%3A1%3A2' } }
    };
}
const core = {
    dispatch: function (action, field) {
        coreLog.push(JSON.parse(JSON.stringify({ action: action, field: field })));
        if (action.action === 'Load' && action.args.model === 'Player') { loaded = action.args.args; }
        if (action.action === 'Unload') { loaded = null; }
        return Promise.resolve();
    },
    getState: function (model) {
        if (model === 'player') { return Promise.resolve(playerState()); }
        if (model === 'ctx') { return Promise.resolve({ profile: { settings: { bingeWatching: true, subtitlesLanguage: 'eng', audioLanguage: 'ita' } } }); }
        return Promise.reject(new Error('unknown model'));
    }
};

const sandbox = {
    chrome: { webview: webview }, core: core, location: location, history: history, document: document,
    addEventListener: function (t, f) { (winListeners[t] = winListeners[t] || []).push(f); },
    console: { log: function () {}, info: function () {}, warn: function () {}, error: function () {} },
    setTimeout: setTimeout, clearTimeout: clearTimeout, setInterval: setInterval, clearInterval: clearInterval,
    atob: atob, btoa: btoa, Blob: Blob, Response: Response, DecompressionStream: DecompressionStream,
    AbortController: AbortController, fetch: function () { return Promise.reject(new Error('no network in test')); },
    localStorage: { getItem: function () { return null; } }, navigator: navigator, Navigator: Navigator,
    innerWidth: 1920, innerHeight: 1080, KeyboardEvent: function () {}
};
sandbox.window = sandbox;
vm.createContext(sandbox);
// Exercise the private scrolling function without exporting it to the real page.
vm.runInContext(source.replace('var glides = [];', 'var glides = []; window.testGlide = glide;'), sandbox, { filename: 'shell.js' });
fire('DOMContentLoaded');

// ---- Helpers ----
function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
function waitFor(pred, ms) {
    const start = Date.now();
    return new Promise(function (resolve) {
        (function check() { const v = pred(); if (v || Date.now() - start > ms) { resolve(v); } else { setTimeout(check, 25); } })();
    });
}
async function encodeStream(obj) {
    const deflated = new Blob([new TextEncoder().encode(JSON.stringify(obj))]).stream().pipeThrough(new CompressionStream('deflate'));
    const buf = Buffer.from(await new Response(deflated).arrayBuffer());
    return encodeURIComponent(buf.toString('base64'));
}
const results = [];
function check(name, ok, detail) { results.push((ok ? 'PASS ' : 'FAIL ') + name + (ok ? '' : '  -> ' + JSON.stringify(detail))); }
function postsOf(type) { return posts.filter(function (p) { return p.type === type; }); }
function actions() { return coreLog.map(function (c) { return c.action.action === 'Player' ? 'Player.' + c.action.args.action : c.action.action; }); }
const base = encodeURIComponent('https://v3-cinemeta.strem.io/manifest.json');
async function openPlayer() {
    const enc = await encodeStream({ url: 'https://cdn.example/Breaking.Bad.S01E01.2160p.mkv', name: 'TB 4K', behaviorHints: { filename: 'Breaking.Bad.S01E01.2160p.mkv' } });
    sandbox.history.pushState(null, '', '#/detail/series/tt0903747/tt0903747%3A1%3A1');
    sandbox.history.pushState(null, '', '#/player/' + enc + '/' + base + '/' + base + '/series/tt0903747/' + encodeURIComponent('tt0903747:1:1'));
}

(async function run() {
    // A: picking a stream -> loading screen at once, then play with Stremio's info.
    posts = []; coreLog = [];
    await openPlayer();
    const prep = await waitFor(function () { return postsOf('preparing')[0]; }, 3000);
    check('A preparing posted at once', !!prep, posts);
    let play = await waitFor(function () { return postsOf('play')[0]; }, 12000) || {};
    check('A play posted', !!play.type, posts.map(function (p) { return p.type; }));
    check('A same session id', prep && play.session === prep.session, [prep, play.session]);
    check('A title', play.title === 'Breaking Bad', play.title);
    check('A episode line', play.subtitle === 'S1 E1 · Pilot', play.subtitle);
    check('A resume position', play.startPosition === 1500000, play.startPosition);
    check('A intro timing (Skip intro)', play.introFrom === 5000 && play.introTo === 62000, [play.introFrom, play.introTo]);
    check('A next label', play.next === "S1 E2 · Cat's in the Bag...", play.next);
    check('A binge + subtitle + audio language', play.binge === true && play.subtitlesLanguage === 'eng' && play.audioLanguage === 'ita', [play.binge, play.subtitlesLanguage, play.audioLanguage]);
    check('A backdrop', play.background === 'https://img.example/bg.jpg', play.background);
    check('A url/filename kept', play.url === 'https://cdn.example/Breaking.Bad.S01E01.2160p.mkv' && play.filename === 'Breaking.Bad.S01E01.2160p.mkv', play);
    check('A left the web player route', !/^#\/player\//.test(location.hash), location.hash);
    const load = coreLog.filter(function (c) { return c.action.action === 'Load'; })[0];
    const la = load && load.action.args.args;
    check('A Load args like Stremio Web', !!la && load.field === 'player' && la.streamRequest.path.id === 'tt0903747:1:1' &&
        la.metaRequest.path.id === 'tt0903747' && la.streamRequest.base === 'https://v3-cinemeta.strem.io/manifest.json' &&
        la.subtitlesPath.id === 'tt0903747:1:1' && la.stream.url === play.url, load);

    // B: progress, pause, zero time ignored, other session ignored, stop -> TimeChanged / PausedChanged / Unload.
    coreLog = [];
    const sid = play.session;
    send({ type: 'player', event: 'progress', session: sid, time: 600000, duration: 2900000, paused: false });
    send({ type: 'player', event: 'progress', session: sid, time: 0, duration: 2900000, paused: false });
    send({ type: 'player', event: 'progress', session: sid + 1, time: 700000, duration: 2900000, paused: false });
    send({ type: 'player', event: 'progress', session: sid, time: 610000, duration: 2900000, paused: true });
    await sleep(50);
    const times = coreLog.filter(function (c) { return c.action.args && c.action.args.action === 'TimeChanged'; }).map(function (c) { return c.action.args.args.time; });
    check('B TimeChanged only for real times of this session', JSON.stringify(times) === '[600000,610000]', times);
    const pauses = coreLog.filter(function (c) { return c.action.args && c.action.args.action === 'PausedChanged'; }).map(function (c) { return c.action.args.args.paused; });
    check('B PausedChanged false then true', pauses.join() === 'false,true', actions());
    check('B device name', coreLog[0].action.args.args.device === 'Stremio-XBOX', coreLog[0]);
    coreLog = [];
    send({ type: 'player', event: 'stopped', session: sid, time: 620000, duration: 2900000, paused: true });
    await sleep(50);
    check('B stop saves then unloads', actions().join() === 'Player.TimeChanged,Unload', actions());
    send({ type: 'player', event: 'progress', session: sid, time: 630000, duration: 2900000, paused: false });
    await sleep(50);
    check('B nothing after stop', actions().join() === 'Player.TimeChanged,Unload', actions());

    // C: playback ended, binge on, next episode without a binge stream -> its stream list + playerIdle.
    posts = []; coreLog = [];
    await openPlayer();
    play = await waitFor(function () { return postsOf('play')[0]; }, 12000) || {};
    coreLog = []; posts = [];
    send({ type: 'player', event: 'ended', session: play.session, time: 2899000, duration: 2900000, paused: true });
    await waitFor(function () { return postsOf('playerIdle')[0]; }, 3000);
    check('C Ended then Unload', actions().filter(function (a) { return a !== 'Player.PausedChanged'; }).join() === 'Player.TimeChanged,Player.Ended,Unload', actions());
    check('C opened next episode stream list', location.hash === '#/detail/series/tt0903747/tt0903747%3A1%3A2', location.hash);
    check('C playerIdle posted', postsOf('playerIdle').length === 1, posts);

    // A failed settings refresh must not turn automatic playback back on.
    const normalGetState = core.getState;
    for (const event of ['ended', 'next']) {
        posts = [];
        core.getState = model => model === 'ctx'
            ? Promise.resolve({ profile: { settings: { bingeWatching: false } } })
            : normalGetState(model);
        await openPlayer();
        const disabled = await waitFor(() => postsOf('play')[0], 3000);
        check('C automatic playback disabled at start for ' + event, disabled && disabled.binge === false);
        const beforeEnd = location.hash;
        let settingsReads = 0;
        core.getState = model => {
            if (model !== 'ctx') return normalGetState(model);
            settingsReads++;
            return Promise.resolve(null);
        };
        posts = [];
        coreLog = [];
        send({ type: 'player', event, session: disabled.session });
        await waitFor(() => postsOf('playerIdle').length, 3000);
        const expected = event === 'ended' ? beforeEnd : '#/detail/series/tt0903747/tt0903747%3A1%3A2';
        check('C lost settings preserve intent for ' + event, location.hash === expected &&
            postsOf('playerIdle').length === 1 && !postsOf('play').length, location.hash);
        check('C no settings wait for ' + event, settingsReads === 0, settingsReads);
        check('C saves correct end state for ' + event, actions().join() ===
            (event === 'ended' ? 'Player.Ended,Unload' : 'Unload'), actions());
    }
    core.getState = normalGetState;

    // D: B on the loading screen -> no play for that session, nothing left loaded.
    posts = []; coreLog = [];
    const previousFetch = sandbox.fetch;
    const previousProfile = sandbox.localStorage.getItem;
    const pendingRequests = [];
    sandbox.localStorage.getItem = () => JSON.stringify({ addons: ['one', 'two'].map(name => ({
        transportUrl: 'https://' + name + '.example/manifest.json', manifest: { resources: ['subtitles'] }
    })) });
    sandbox.fetch = (url, options) => {
        pendingRequests.push(options.signal);
        const wait = () => new Promise((resolve, reject) => {
            options.signal.addEventListener('abort', () => reject(new Error('aborted')));
        });
        return url.includes('one.example') ? Promise.resolve({ ok: true, json: wait }) : wait();
    };
    await openPlayer();
    const prep2 = await waitFor(function () { return postsOf('preparing')[0]; }, 3000);
    send({ type: 'player', event: 'ended', session: prep2.session - 1 });
    check('D stale end cannot dismiss new loading screen', postsOf('playerIdle').length === 0, posts);
    check('D stale events leave both providers and metadata running',
        pendingRequests.length === 3 && pendingRequests.every(signal => !signal.aborted), pendingRequests.length);
    send({ type: 'player', event: 'cancel', session: prep2.session });
    check('D cancellation immediately aborts pending headers and response bodies',
        pendingRequests.length === 3 && pendingRequests.every(signal => signal.aborted));
    sandbox.fetch = previousFetch;
    sandbox.localStorage.getItem = previousProfile;
    await sleep(6000);
    check('D cancelled stream never posts play', postsOf('play').length === 0, posts.map(function (p) { return p.type; }));
    const acts = actions();
    check('D nothing left loaded', acts.indexOf('Load') === -1 || acts.lastIndexOf('Unload') > acts.lastIndexOf('Load'), acts);

    // E: next for an unknown session -> playerIdle, so the app leaves its loading screen.
    posts = [];
    send({ type: 'player', event: 'next', session: 12345 });
    await sleep(50);
    check('E next for unknown session answers playerIdle', postsOf('playerIdle').length === 1, posts);

    // F: next episode requested with a binge stream available -> navigates to its player route, which starts a new session.
    posts = []; coreLog = [];
    await openPlayer();
    play = await waitFor(function () { return postsOf('play')[0]; }, 12000) || {};
    const encNext = await encodeStream({ url: 'https://cdn.example/Breaking.Bad.S01E02.mkv', name: 'TB 4K' });
    const nextPlayer = '#/player/' + encNext + '/' + base + '/' + base + '/series/tt0903747/' + encodeURIComponent('tt0903747:1:2');
    const realState = playerState;
    playerState = function () { const s = realState(); if (s.nextVideo) { s.nextVideo.deepLinks.player = nextPlayer; } return s; };
    posts = []; coreLog = [];
    send({ type: 'player', event: 'next', session: play.session, time: 2800000, duration: 2900000, paused: false });
    const prep3 = await waitFor(function () { return postsOf('preparing')[0]; }, 3000);
    check('F next episode opens its binge stream', !!prep3 && prep3.session !== play.session, posts);
    check('F no playerIdle when a player route opens', postsOf('playerIdle').length === 0, posts);
    const play3 = await waitFor(function () { return postsOf('play')[0]; }, 12000) || {};
    check('F next episode plays', play3.url === 'https://cdn.example/Breaking.Bad.S01E02.mkv', play3);
    check('F first session saved and unloaded before the next Load', actions().filter(function (a) { return a !== 'Player.PausedChanged'; }).slice(0, 3).join() === 'Player.TimeChanged,Unload,Load', actions());

    // Some core builds emit stremio:/// links. A valid player handoff must keep the native loading screen.
    function requestNext(session, link) {
        playerState = function () {
            const state = realState();
            if (state.nextVideo) { state.nextVideo.deepLinks.player = link; }
            return state;
        };
        posts = [];
        coreLog = [];
        send({ type: 'player', event: 'next', session });
    }
    const episode4 = await encodeStream({ url: 'https://cdn.example/episode4.mkv' });
    requestNext(play3.session, 'stremio:///player/' + episode4);
    const next4 = await waitFor(() => postsOf('play')[0], 2500);
    check('F stremio link reaches the native player without dismissing loading',
        next4 && next4.url === 'https://cdn.example/episode4.mkv' && !postsOf('playerIdle').length, posts);

    // A web-only stream must release the previous episode's native loading screen.
    const external = await encodeStream({ externalUrl: 'https://example.org/video' });
    requestNext(next4.session, '#/player/' + external);
    await waitFor(() => postsOf('playerIdle').length, 1000);
    check('F web-only next episode releases loading', postsOf('playerIdle').length === 1 && !postsOf('preparing').length, posts);
    history.back();
    await sleep(50);

    await openPlayer();
    const next5 = await waitFor(() => postsOf('play')[0], 2500);
    requestNext(next5.session, '#/player/%XX');
    await waitFor(() => postsOf('playerIdle').length, 1000);
    check('F malformed next link releases loading', postsOf('playerIdle').length === 1 && !postsOf('preparing').length, posts);
    history.back();
    await sleep(50);
    posts = [];
    await openPlayer();
    const next6 = await waitFor(() => postsOf('play')[0], 2500);
    let finishDecoding;
    sandbox.Response = class extends Response {
        text() { return new Promise(resolve => { finishDecoding = resolve; }); }
    };
    requestNext(next6.session, '#/player/' + episode4);
    await waitFor(() => finishDecoding, 1000);
    send({ type: 'player', event: 'cancel', session: next6.session });
    finishDecoding(JSON.stringify({ url: 'https://cdn.example/episode4.mkv' }));
    sandbox.Response = Response;
    await sleep(550);
    check('F Back during next episode decode cancels handoff', !postsOf('preparing').length &&
        !postsOf('play').length && !location.hash.startsWith('#/player/'), posts);
    playerState = realState;

    // I: Stremio put its player page in the history twice (Continue Watching): the one step back lands on
    // it again, so the page goes back to where the viewer was, and that never starts a second playback.
    posts = []; coreLog = [];
    const encI = await encodeStream({ url: 'https://cdn.example/Breaking.Bad.S01E03.mkv', name: 'TB', behaviorHints: { filename: 'Breaking.Bad.S01E03.mkv' } });
    const playerI = '#/player/' + encI + '/' + base + '/' + base + '/series/tt0903747/' + encodeURIComponent('tt0903747:1:3');
    sandbox.history.pushState(null, '', '#/continue');
    fire('popstate');
    await sleep(50);
    sandbox.history.pushState(null, '', playerI);
    sandbox.history.pushState(null, '', playerI);
    fire('popstate');
    await waitFor(function () { return postsOf('play')[0]; }, 12000);
    await sleep(1800);
    check('I left a doubled player page for the page before it', location.hash === '#/continue', location.hash);
    check('I one playback only', postsOf('play').length === 1, posts.map(function (p) { return p.type; }));
    const playI = postsOf('play')[0];
    if (playI) {
        send({ type: 'player', event: 'stopped', session: playI.session, time: 1000, duration: 2000, paused: false });
        await sleep(50);
    }
    posts = [];
    sandbox.history.pushState(null, '', playerI);
    const replay = await waitFor(() => postsOf('play')[0], 2500);
    check('I immediate replay allowed after stopping a doubled route', replay && replay.session !== playI.session, posts);
    if (replay) { send({ type: 'player', event: 'stopped', session: replay.session }); }

    posts = [];
    await openPlayer();
    const finalEpisode = await waitFor(() => postsOf('play')[0], 2500);
    const savedGetState = core.getState;
    core.getState = () => new Promise(() => {});
    coreLog = [];
    const ended = { type: 'player', event: 'ended', session: finalEpisode.session };
    send(ended);
    send(ended);
    const delayed = { type: 'player', event: 'progress', session: finalEpisode.session,
        time: 12000, duration: 2900000, paused: true };
    send(delayed);
    check('I queued progress cannot overwrite a completed episode', actions().join() === 'Player.Ended', actions());
    await waitFor(() => postsOf('playerIdle').length, 4500);
    check('I stalled next state releases loading and unloads once', postsOf('playerIdle').length === 1 &&
        actions().join() === 'Player.Ended,Unload', actions());
    core.getState = savedGetState;

    posts = [];
    // Hold the page fallback until another request has opened the exact same stream.
    const schedule = sandbox.setTimeout;
    let previousCleanup;
    sandbox.setTimeout = function (callback, delay, ...args) {
        if (delay === 1200) {
            previousCleanup = callback;
            return;
        }
        return schedule(callback, delay, ...args);
    };
    await openPlayer();
    const leaving = await waitFor(() => postsOf('play')[0], 2500);
    sandbox.setTimeout = schedule;
    coreLog = [];
    const previousRoute = location.hash;
    send({ type: 'player', event: 'next', session: leaving.session, time: 2800000, duration: 2900000 });
    send({ ...delayed, session: leaving.session });
    send({ ...delayed, session: leaving.session, event: 'stopped' });
    await sleep(100);
    check('I stop during next cancels navigation and keeps the final position',
        location.hash === previousRoute && actions().join() === 'Player.TimeChanged,Unload' &&
        coreLog[0].action.args.args.time === 2800000, actions());

    // G: one controller input. The page sees no gamepad, and connect events never reach Stremio.
    check('G page sees no gamepad', sandbox.navigator.getGamepads().length === 0, sandbox.navigator.getGamepads());
    const connected = fire('gamepadconnected', { type: 'gamepadconnected', stopped: false, stopImmediatePropagation: function () { this.stopped = true; } });
    check('G gamepadconnected stopped', connected.stopped === true, connected);
    check('G controller styling on (Stremio focus ring hidden)', classes['__sx-nav'] === true, classes);

    // H: on Xbox (no keyboard navigation) arrow keys from WebView2 are swallowed before Stremio's own
    // spatial navigation sees them; on PC they drive the app's navigation; Esc goes back.
    send({ type: 'config', nativePlayer: true, keyboardNav: false });
    let k = fire('keydown', keyEvent('ArrowDown', 40));
    check('H Xbox: arrow swallowed', k.prevented && k.stopped, k);
    // What the console really sends (from its log): key "Unidentified" with arrow / Enter / gamepad key codes.
    [40, 37, 13, 207].forEach(function (code) {
        const x = fire('keydown', keyEvent('Unidentified', code));
        check('H Xbox: Unidentified keyCode ' + code + ' swallowed', x.prevented && x.stopped, x);
    });
    send({ type: 'config', nativePlayer: true, keyboardNav: true });
    k = fire('keydown', keyEvent('ArrowRight', 39));
    check('H PC: arrow handled by the app', k.prevented && k.stopped, k);
    sandbox.history.pushState(null, '', '#/detail/series/tt0903747');
    const before = location.hash;
    await sleep(600); // __sxBack ignores a second back within 500 ms
    k = fire('keydown', keyEvent('Escape', 27));
    await sleep(50);
    check('H PC: Esc goes back', k.prevented && location.hash !== before, [k.prevented, before, location.hash]);
    k = fire('keydown', keyEvent('a', 65));
    check('H PC: other keys untouched', !k.prevented && !k.stopped, k);

    // A subtitle provider can return headers immediately and then stall indefinitely.
    sandbox.localStorage.getItem = function () {
        return JSON.stringify({ addons: [
            { transportUrl: 'https://broken.example/manifest.json', manifest: { resources: [null] } },
            { transportUrl: 'https://slow.example/manifest.json', manifest: { resources: ['subtitles'] } }
        ] });
    };
    let aborted = false;
    sandbox.fetch = function (url, options) {
        if (!url.startsWith('https://slow.example/')) { return Promise.reject(new Error('offline')); }
        return Promise.resolve({ ok: true, json: function () {
            return new Promise(function (_, reject) {
                options.signal.addEventListener('abort', function () {
                    aborted = true;
                    reject(new Error('timeout'));
                });
            });
        } });
    };
    posts = [];
    await openPlayer();
    const replayRoute = location.hash;
    previousCleanup();
    check('J old page cleanup leaves a same-stream retry alone', location.hash === replayRoute, location.hash);
    const recovered = await waitFor(function () { return postsOf('play')[0]; }, 6500);
    check('J stalled subtitle body aborted', aborted, [location.hash, posts.map(p => p.text || p.type), actions()]);
    check('J playback continues after subtitle timeout', !!recovered);
    if (recovered) { send({ type: 'player', event: 'stopped', session: recovered.session }); }

    // Turning external subtitles off should avoid waiting for providers entirely.
    posts = [];
    const requested = [];
    sandbox.fetch = url => {
        requested.push(url);
        return Promise.resolve({ ok: true, json: () => ({ meta: { country: 'France' }, subtitles: [] }) });
    };
    send({ type: 'config', nativePlayer: true, externalSubtitles: false });
    await openPlayer();
    const noCaptions = await waitFor(() => postsOf('play')[0], 2500);
    check('J disabled subtitles skip providers and preserve country lookup', noCaptions &&
        noCaptions.country === 'France' && !noCaptions.subtitles.length &&
        requested.length === 1 && requested[0].includes('/meta/'), requested);
    if (noCaptions) { send({ type: 'player', event: 'stopped', session: noCaptions.session }); }
    posts = [];
    requested.length = 0;
    send({ type: 'config', nativePlayer: true, externalSubtitles: true });
    await openPlayer();
    const restoredCaptions = await waitFor(() => postsOf('play')[0], 2500);
    check('J enabling subtitles restores provider lookup on the next stream',
        restoredCaptions && requested.filter(url => url.includes('/subtitles/')).length === 1, requested);
    if (restoredCaptions) { send({ type: 'player', event: 'stopped', session: restoredCaptions.session }); }
    sandbox.fetch = previousFetch;

    // Standalone videos have no catalog id, but still need subtitle filtering and limits.
    posts = [];
    const captions = ['a', 'a', 'b', 'c', 'd'].map(function (id) {
        return { url: 'https://example.org/' + id + '.srt', lang: 'en' };
    });
    captions.push({ url: 'file:///ignored.srt', lang: 'fr' }, null);
    const standalone = await encodeStream({ url: 'https://example.org/sample.mp4', subtitles: captions });
    sandbox.history.pushState(null, '', '#/player/' + standalone);
    const sample = await waitFor(function () { return postsOf('play')[0]; }, 3000);
    check('K standalone captions are unique, valid and limited', sample &&
        sample.subtitles.map(function (sub) { return sub.url.split('/').pop(); }).join() === 'a.srt,b.srt,c.srt', sample);
    if (sample) { send({ type: 'player', event: 'stopped', session: sample.session }); }

    // Core settings can be newer than the cached profile. Keep preferred and English
    // tracks even when more than 20 other languages arrive first.
    const beforeLanguage = core.getState;
    core.getState = model => model === 'ctx'
        ? Promise.resolve({ profile: { settings: { subtitlesLanguage: 'fra' } } }) : beforeLanguage(model);
    sandbox.localStorage.getItem = () => JSON.stringify({ settings: { subtitlesLanguage: 'deu' } });
    const languages = 'de es da it zh ru no sv ja nl fi el ar he cs tr hi ko ro pl fr_CA FR fre fra en-US ENG English en'.split(' ');
    const many = await encodeStream({ url: 'https://example.org/many.mp4',
        subtitles: languages.map((lang, i) => ({ lang, url: 'https://example.org/' + i + '.srt' })) });
    posts = [];
    sandbox.history.pushState(null, '', '#/player/' + many);
    const ranked = await waitFor(() => postsOf('play')[0], 2500);
    const sorted = ranked && ranked.subtitles.map(sub => Number(sub.url.split('/').pop().split('.')[0]));
    check('K prioritize live language preference and English before limiting tracks',
        sorted && sorted.length === 20 && sorted.slice(0, 6).join() === '20,21,22,24,25,26', sorted);
    check('K equivalent tags share a three-track allowance',
        sorted && sorted.filter(i => i >= 20).length === 6, sorted);
    if (ranked) { send({ type: 'player', event: 'stopped', session: ranked.session }); }
    posts = [];
    core.getState = model => model === 'ctx'
        ? Promise.resolve({ profile: { settings: { subtitlesLanguage: 'pob' } } }) : beforeLanguage(model);
    const regional = await encodeStream({ url: 'https://example.org/region.mp4',
        subtitles: ['por', 'pt-PT', 'pt', 'pt_BR', 'pob'].map((lang, i) => ({ lang, url: 'https://example.org/' + i })) });
    sandbox.history.pushState(null, '', '#/player/' + regional);
    const brazilian = await waitFor(() => postsOf('play')[0], 2500);
    check('K explicit regional preference precedes base language fallbacks', brazilian &&
        brazilian.subtitles.map(sub => sub.lang).join() === 'pt_BR,pob,por', brazilian);
    if (brazilian) { send({ type: 'player', event: 'stopped', session: brazilian.session }); }
    core.getState = beforeLanguage;

    sandbox.localStorage.getItem = () => JSON.stringify({ addons: [
        { transportUrl: 'https://bad.example/manifest.json', manifest: { resources: ['subtitles'], types: {} } },
        { transportUrl: 'https://bad2.example/manifest.json', manifest: { resources: ['subtitles'], idPrefixes: 'tt' } },
        { transportUrl: 'https://good.example/manifest.json', manifest: { resources: ['subtitles'] } }
    ] });
    sandbox.fetch = url => Promise.resolve({ ok: true, json: () => ({ subtitles: [
        { url: 'https://example.org/good.srt', lang: 'eng' },
        { url: 'https://example.org/unknown.srt', lang: { toString: false } }
    ] }) });
    posts = [];
    await openPlayer();
    const resilient = await waitFor(() => postsOf('play')[0], 2500);
    check('K malformed manifests and tags cannot block a working provider',
        resilient && resilient.subtitles.some(sub => sub.url.endsWith('/good.srt')), posts.map(p => p.type));
    if (resilient) { send({ type: 'player', event: 'stopped', session: resilient.session }); }
    else if (postsOf('preparing')[0]) { send({ type: 'player', event: 'cancel', session: postsOf('preparing')[0].session }); }

    // A never-settled Load dispatch must not strand the native preparation screen.
    sandbox.localStorage.getItem = () => null;
    sandbox.fetch = () => Promise.reject(new Error('offline'));
    const dispatchModel = core.dispatch;
    let finishLoad;
    core.dispatch = function (action, field) {
        dispatchModel(action, field);
        return action.action === 'Load' ? new Promise(resolve => { finishLoad = resolve; }) : Promise.resolve();
    };
    posts = []; coreLog = [];
    await openPlayer();
    const loadTimeout = await waitFor(() => postsOf('play')[0], 5000);
    check('M stalled Load falls back to playback', !!loadTimeout);
    if (loadTimeout) send({type:'player', event:'stopped', session:loadTimeout.session});
    core.dispatch = dispatchModel;
    if (finishLoad) finishLoad();
    await sleep(300);
    check('M late completion cannot launch a second player', !!loadTimeout && postsOf('play').length === 1);
    if (!loadTimeout && postsOf('play')[0]) send({type:'player',event:'stopped',session:postsOf('play')[0].session});

    // Missing state during a transient poll must not clear known next/intro controls.
    posts = [];
    await openPlayer();
    const transient = await waitFor(() => postsOf('play')[0], 2500);
    const savedRead = core.getState;
    let polls = 0;
    core.getState = model => {
        if (model !== 'player') return savedRead(model);
        polls++;
        return Promise.resolve(null);
    };
    await waitFor(() => polls, 5500);
    await sleep(100);
    check('N unavailable state keeps episode controls', transient && transient.next && polls &&
        !postsOf('nextInfo').length && !postsOf('introInfo').length);
    if (transient) {
        send({type:'player',event:'next',session:transient.session});
        await waitFor(() => postsOf('playerIdle').length, 1200);
        check('N manual next uses last known episode when state unavailable',
            location.hash === '#/detail/series/tt0903747/tt0903747%3A1%3A2', location.hash);
    }
    core.getState = savedRead;
    posts = [];
    let stalePolls = 0;
    core.getState = model => {
        if (model !== 'player') return savedRead(model);
        const state = playerState();
        if (!stalePolls++) {
            state.selected = {streamRequest:{path:{id:'unrelated'}}};
            state.metaItem = {type:'Ready',content:{name:'Wrong episode'}};
        }
        return Promise.resolve(state);
    };
    await openPlayer();
    const fresh = await waitFor(() => postsOf('play')[0], 3000);
    check('O previous episode cannot supply title or progress', stalePolls > 1 &&
        fresh && fresh.title === 'Breaking Bad' && fresh.startPosition === 1500000);
    if (fresh) send({type:'player',event:'stopped',session:fresh.session});
    core.getState = savedRead;

    const focusedFields = [];
    function field(type) {
        const el = { tagName: 'INPUT', type, isConnected: true, value: '', classList: { contains: () => false },
            getAttribute: () => null, getBoundingClientRect: () => ({ width: 300, height: 40 }),
            focus: () => { focusedFields.push(type); focusField(el); } };
        return el;
    }
    const restore = id => send({ type: 'refocusField', id });
    const search = field('search');
    const input = field('text');
    const a = focusField(search);
    const b = focusField(input);
    restore(a);
    restore(b);
    restore(b);
    check('L only newest typing request restores once', a && b && a !== b && focusedFields.join() === 'text', focusedFields);
    const c = focusField(search);
    restore(c);
    check('L another field opens immediately', focusedFields.join() === 'text,search');
    const d = focusField(input);
    input.isConnected = false;
    restore(d);
    const hidden = field('password');
    const e = focusField(hidden);
    hidden.disabled = true;
    restore(e);
    check('L removed or disabled fields cannot take focus', focusedFields.length === 2);
    const f = focusField(search);
    history.pushState(null, '', '#/discover');
    restore(f);
    check('L navigation cancels pending focus', focusedFields.length === 2);
    const n = postsOf('textFocus').length;
    focusField(field('checkbox'));
    check('L checkbox does not request keyboard', postsOf('textFocus').length === n);

    const fieldQueries = document.querySelectorAll;
    const modal = { children: [{}], contains: element => element === inDialog };
    const inDialog = field('email');
    const behind = focusField(search);
    document.querySelectorAll = selector => selector === '.modals-container' ? [modal] : [];
    restore(behind);
    check('L a new dialog blocks a delayed search keyboard', focusedFields.length === 2);
    const beforeInside = focusedFields.length;
    const inside = focusField(inDialog);
    restore(inside);
    check('L a field inside the dialog can still focus', focusedFields.slice(beforeInside).join() === 'email');
    document.querySelectorAll = fieldQueries;
    const beforeChanged = focusedFields.length;
    const changed = field('text');
    const oldText = focusField(changed);
    changed.type = 'checkbox';
    restore(oldText);
    check('L a repurposed field ignores stale keyboard replies', focusedFields.length === beforeChanged);

    // A pointer click changes the target even while a keyboard reply is in flight.
    const clicks = [];
    function button(textContent) {
        const styles = new Set();
        return {
            tagName: 'BUTTON', textContent, isConnected: true,
            classList: { contains: c => styles.has(c), add: (...cs) => cs.forEach(c => styles.add(c)),
                remove: (...cs) => cs.forEach(c => styles.delete(c)), toggle: (c, on) => on ? styles.add(c) : styles.delete(c) },
            getAttribute: () => null, closest: () => null, querySelector: () => null, scrollIntoView() {},
            getBoundingClientRect: () => ({ top: 50, left: 50, bottom: 90, width: 150, height: 40 }),
            focus() { document.activeElement = this; }, click() { clicks.push(textContent); }
        };
    }
    const oldTarget = button('First'), newTarget = button('Second');
    const queryAll = document.querySelectorAll, queryOne = document.querySelector;
    document.querySelectorAll = selector => selector.includes('button') ? [oldTarget, newTarget] : [];
    document.querySelector = selector => selector === '.__sx-focus' && oldTarget.classList.contains('__sx-focus') ? oldTarget : null;
    sandbox.__sxFocus('First');
    const mouseDown = trusted => docEvents.mousedown.forEach(fn => fn({ target: newTarget, isTrusted: trusted }));
    mouseDown(false);
    check('Pointer synthetic press leaves controller focus intact', oldTarget.classList.contains('__sx-focus') && classes['__sx-nav']);
    const pending = focusField(search);
    mouseDown(true);
    newTarget.focus();
    restore(pending);
    check('Pointer cancels pending keyboard reply', document.activeElement === newTarget);
    check('Pointer clears controller highlight', !oldTarget.classList.contains('__sx-focus') && !classes['__sx-nav']);
    send({ type: 'nav', action: 'activate' });
    check('Controller activates the clicked target after handoff', classes['__sx-nav'] && clicks.join() === 'Second', clicks);
    document.querySelectorAll = queryAll;
    document.querySelector = queryOne;
    document.activeElement = null;

    const scroller = { scrollTop: 0, scrollLeft: 0, scrollHeight: 900, clientHeight: 300, scrollWidth: 700, clientWidth: 300, style: {} };
    send({ type: 'config', nativePlayer: true, reduceMotion: false });
    sandbox.testGlide(scroller, 'y', 300);
    check('P normal scrolling is animated', scroller.scrollTop === 0);
    send({ type: 'config', nativePlayer: true, reduceMotion: true });
    check('P reducing motion finishes active scroll immediately', classes['__sx-reduced'] && scroller.scrollTop === 300);
    sandbox.testGlide(scroller, 'x', 900);
    sandbox.testGlide(scroller, 'y', -75);
    await sleep(80);
    check('P reduced scrolling clamps both axes and cancels old frames', scroller.scrollLeft === 400 && scroller.scrollTop === 225);
    send({ type: 'config', nativePlayer: true, reduceMotion: false });
    sandbox.testGlide(scroller, 'y', 120);
    await waitFor(() => scroller.scrollTop === 345, 1500);
    check('P animations can resume', !classes['__sx-reduced'] && scroller.scrollTop === 345);

    console.log(results.join('\n'));
    const failed = results.filter(function (r) { return r.indexOf('PASS') !== 0; }).length;
    console.log(failed ? failed + ' FAILED' : 'ALL ' + results.length + ' PASSED');
    process.exit(failed ? 1 : 0);
})().catch(function (e) { console.log(results.join('\n')); console.log('ERROR', e && e.stack || e); process.exit(2); });
