import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../src/VeganAdda.UI/wwwroot/startup.js', import.meta.url), 'utf8');

// Runs startup.js against a fake page. Timers run only when the test asks, and
// fetch answers from the list of responses given, one per call. A response may be
// a status, 'fail', or a function given the request's signal that returns the response.
function startup({ responses = [], storage = {}, interactive = false, startFails = false, now = 12345, blazor = true, entries = {}, awaitsContent = false, standalone = false, crypto = undefined } = {}) {
    const guardListeners = {};
    const elements = {
        '[data-startup-screen]': { dataset: {}, addEventListener: (name, callback) => { guardListeners[name] = callback; } },
        '[data-startup-status]': { textContent: 'Loading…' },
        '[data-startup-reload]': { dataset: {} },
        '[data-startup-spinner]': { hidden: false }
    };
    if (interactive) for (const key of Object.keys(elements)) delete elements[key];
    if (awaitsContent) elements['[data-startup-awaits-content]'] = {};
    const listeners = {};
    const clock = { now };
    const timers = [];
    const intervals = new Map();
    let nextInterval = 1;
    const fetches = [];
    let reloads = 0;
    let options;
    const reports = [];
    let observer;
    const window = {
        setTimeout: (callback, delay) => { timers.push({ callback, delay }); return timers.length; },
        clearTimeout: () => { },
        setInterval: callback => { intervals.set(nextInterval, callback); return nextInterval++; },
        clearInterval: id => { intervals.delete(id); },
        crypto,
        btoa: crypto ? globalThis.btoa : undefined,
        sessionStorage: {
            getItem: key => storage[key] ?? null,
            setItem: (key, value) => { storage[key] = value; },
            removeItem: key => { delete storage[key]; }
        },
        location: { reload: () => { reloads++; } },
        navigator: {
            connection: { effectiveType: '3g' }, deviceMemory: 4, hardwareConcurrency: 8,
            sendBeacon: (url, blob) => { reports.push({ url, blob }); return true; }
        },
        performance: { now: () => clock.now, getEntriesByType: type => entries[type] ?? [] },
        matchMedia: query => ({ matches: standalone && query === '(display-mode: standalone)' }),
        addEventListener: (name, callback) => { listeners[name] = callback; },
        MutationObserver: class { constructor(callback) { observer = callback; } observe() { } disconnect() { } },
        fetch: async (url, init) => {
            fetches.push({ url, init });
            const next = responses.shift() ?? 'fail';
            if (next === 'fail') throw new TypeError('network error');
            if (typeof next === 'function') return next(init.signal);
            return {
                ok: next >= 200 && next < 300, status: next, statusText: '', headers: {},
                arrayBuffer: async () => new ArrayBuffer(4)
            };
        },
        Blazor: blazor ? { start: opts => { options = opts; return startFails ? Promise.reject(new Error('boot failed')) : Promise.resolve(); } } : undefined
    };
    class FakeResponse { constructor(body, init) { this.body = body; this.status = init.status; } }
    class Blob { constructor(parts) { this.text = parts.join(''); } }
    const document = { querySelector: selector => elements[selector] ?? null };
    vm.runInNewContext(source, { window, document, AbortController, Response: FakeResponse, Blob, JSON, Date, Error, Promise, TypeError, Object, Math, String, Set, parseInt });
    // Pauses between attempts resolve straight away; the status timers are kept for the tests.
    const statusTimers = timers.splice(0);
    window.setTimeout = (callback, delay) => { if (delay < 30000) queueMicrotask(callback); return 0; };
    const load = (type, name, url) => options.webAssembly.loadBootResource(type, name, url, 'sha256-test');
    const loadWith = (type, name, url, integrity) => options.webAssembly.loadBootResource(type, name, url, integrity);
    // The app takes over: its first render removes the loading screen.
    const finish = () => { for (const key of Object.keys(elements)) if (key !== '[data-startup-awaits-content]') delete elements[key]; observer(); };
    const sent = () => reports.map(r => ({ url: r.url, ...JSON.parse(r.blob.text) }));
    const content = () => window.veganAddaStartup.content();
    const mark = name => window.veganAddaStartup.mark(name);
    const leave = () => listeners.pagehide?.();
    const tap = () => guardListeners.pointerdown();
    // Runs the stall watcher once, as its interval would.
    const watch = () => { for (const callback of [...intervals.values()]) callback(); };
    return { elements, statusTimers, tap, watch, loadWith, get watching() { return intervals.size > 0; }, fetches, load, storage, finish, sent, content, mark, leave, clock, get reloads() { return reloads; } };
}

test('a file that fails to download is tried again, skipping the HTTP cache', async () => {
    const page = startup({ responses: ['fail', 503, 200] });
    const response = await page.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    assert.equal(response.status, 200);
    assert.deepEqual(page.fetches.map(f => f.init.cache), ['default', 'reload', 'reload']);
    assert.equal(page.fetches[0].init.integrity, 'sha256-test');
    assert.equal(page.reloads, 0);
});

test('the runtime script itself is left to the runtime', () => {
    const page = startup();
    assert.equal(page.load('dotnetjs', 'dotnet.js', '_framework/dotnet.js'), undefined);
    assert.equal(page.fetches.length, 0);
});

test('a page from an earlier release reloads itself instead of retrying', async () => {
    const page = startup({ responses: [404] });
    await page.load('assembly', 'App.wasm', '_framework/App.old.wasm');
    assert.equal(page.fetches.length, 1);
    assert.equal(page.reloads, 1);
});

test('a download that keeps failing reloads the page', async () => {
    const page = startup({ responses: ['fail', 'fail', 'fail', 'fail'] });
    await assert.rejects(page.load('assembly', 'App.wasm', '_framework/App.abc.wasm'));
    assert.equal(page.fetches.length, 4);
    assert.equal(page.reloads, 1);
});

test('after two automatic reloads the member is asked to reload instead of looping', async () => {
    const storage = { 'veganadda-startup-reloads': JSON.stringify({ count: 2, since: Date.now() }) };
    const page = startup({ responses: [404], storage });
    await page.load('assembly', 'App.wasm', '_framework/App.old.wasm');
    assert.equal(page.reloads, 0);
    assert.match(page.elements['[data-startup-status]'].textContent, /couldn't finish loading/);
    assert.equal(page.elements['[data-startup-reload]'].dataset.shown, 'true');
    assert.equal(page.elements['[data-startup-spinner]'].hidden, true);
});

test('automatic reloads are allowed again after a while', async () => {
    const storage = { 'veganadda-startup-reloads': JSON.stringify({ count: 2, since: Date.now() - 10 * 60 * 1000 }) };
    const page = startup({ responses: [404], storage });
    await page.load('assembly', 'App.wasm', '_framework/App.old.wasm');
    assert.equal(page.reloads, 1);
});

test('a runtime that fails to start reloads the page', async () => {
    const page = startup({ startFails: true });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(page.reloads, 1);
});

test('a slow start says so, and a stuck one offers a reload', () => {
    const page = startup();
    const [full, slow, stuck] = page.statusTimers;
    assert.equal(full.delay, 3000);
    assert.equal(slow.delay, 8000);
    slow.callback();
    assert.match(page.elements['[data-startup-status]'].textContent, /connection seems slow/);
    assert.equal(page.elements['[data-startup-reload]'].dataset.shown, undefined);
    assert.equal(stuck.delay, 45000);
    stuck.callback();
    assert.equal(page.elements['[data-startup-reload]'].dataset.shown, 'true');
    // It may still finish, so the spinner keeps turning.
    assert.equal(page.elements['[data-startup-spinner]'].hidden, false);
});

test('once the app is running the timers change nothing', () => {
    const page = startup({ interactive: true });
    for (const timer of page.statusTimers) assert.doesNotThrow(() => timer.callback());
});

test('a start-up that needed retries reports that it recovered, with counts only', async () => {
    const page = startup({ responses: ['fail', 200] });
    await page.load('assembly', 'App.wasm', '_framework/App.abc.wasm?x=1');
    page.finish();
    const [report] = page.sent();
    assert.equal(report.url, '/api/startup-reports');
    assert.deepEqual({ ...report, url: undefined, phases: undefined }, { url: undefined, phases: undefined, outcome: 'recovered', seconds: 12, retries: 1, reloads: 0, connection: '3g' });
});

test('a quick start-up reports ok, and a slow one says how slow', async () => {
    const quick = startup({ responses: [200], now: 1500 });
    await quick.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    quick.finish();
    assert.deepEqual(quick.sent().map(r => [r.outcome, r.seconds]), [['ok', 2]]);
    const slow = startup({ responses: [200], now: 12345 });
    await slow.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    slow.finish();
    assert.deepEqual(slow.sent().map(r => [r.outcome, r.seconds, r.retries]), [['slow', 12, 0]]);
});

test('a reload names the reason and file, and the final failure is reported once', async () => {
    const page = startup({ responses: [404] });
    await page.load('assembly', 'App.wasm', '_framework/App.old.wasm');
    assert.deepEqual(page.sent().map(r => [r.outcome, r.reason, r.file]), [['reloading', 'missing', 'App.old.wasm']]);

    const storage = { 'veganadda-startup-reloads': JSON.stringify({ count: 2, since: Date.now() }) };
    const last = startup({ responses: ['fail', 'fail', 'fail', 'fail'], storage });
    await assert.rejects(last.load('assembly', 'App.wasm', '_framework/App.abc.wasm'));
    assert.deepEqual(last.sent().map(r => [r.outcome, r.reason, r.file, r.reloads]), [['failed', 'network', 'App.abc.wasm', 2]]);
});

test('a page that recovers after automatic reloads says so and clears the count', () => {
    const storage = { 'veganadda-startup-reloads': JSON.stringify({ count: 1, since: Date.now() }) };
    const page = startup({ storage });
    page.finish();
    assert.deepEqual(page.sent().map(r => [r.outcome, r.reloads]), [['recovered', 1]]);
    assert.equal(storage['veganadda-startup-reloads'], undefined);
});

test('a stuck start-up is reported while the loading screen is up', () => {
    const page = startup();
    page.statusTimers[2].callback();
    assert.deepEqual(page.sent().map(r => r.outcome), ['stuck']);
});

test('debugging symbols get one bounded attempt, and their failure neither retries nor reloads', async () => {
    const page = startup({ responses: ['fail'] });
    const response = await page.load('pdb', 'App.pdb', '_framework/App.abc.pdb');
    assert.equal(response.status, 404);
    assert.equal(page.fetches.length, 1);
    assert.ok(page.fetches[0].init.signal, 'the download can be abandoned when it stalls');
    assert.equal(page.reloads, 0);
    assert.equal(page.sent().length, 0);

    const missing = startup({ responses: [404] });
    await missing.load('pdb', 'App.pdb', '_framework/App.old.pdb');
    assert.equal(missing.reloads, 0);
});

test('a page whose Blazor script never loaded reloads itself', () => {
    const page = startup({ blazor: false });
    assert.equal(page.reloads, 1);
    assert.deepEqual(page.sent().map(r => [r.outcome, r.reason]), [['reloading', 'start']]);
});

test('the report says how long each step took, from the browser\'s own measurements', async () => {
    const page = startup({
        now: 4200, standalone: true, responses: [200],
        entries: {
            navigation: [{
                type: 'navigate', workerStart: 0, domainLookupStart: 10, domainLookupEnd: 30.4, connectStart: 30, connectEnd: 130,
                responseStart: 2400.6, responseEnd: 2500, domContentLoadedEventEnd: 2700,
                serverTiming: [{ name: 'render', duration: 812.3, description: '' }, { name: 'reads', duration: 640, description: '3' }]
            }],
            paint: [{ name: 'first-contentful-paint', startTime: 2600 }],
            resource: [
                { name: 'https://x/_framework/dotnet.native.abc.wasm', transferSize: 0, duration: 40 },
                { name: 'https://x/_framework/App.abc.wasm', transferSize: 3072, duration: 300 },
                { name: 'https://x/_framework/App.abc.wasm', transferSize: 0, duration: 5 },
                { name: 'https://x/_content/VeganAdda.UI/app.css', transferSize: 100000, duration: 900 }
            ]
        }
    });
    await page.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    page.mark('runtime');
    page.mark('anything');
    page.finish();
    const [{ phases }] = page.sent();
    assert.deepEqual(phases, {
        blazorStart: 4200, downloads: 4200, runtime: 4200, interactive: 4200,
        navigation: 'navigate', worker: 0, dns: 20, connect: 100, firstByte: 2401, html: 2500, domReady: 2700,
        serverRender: 812, serverReadsMs: 640, serverReads: 3, firstPaint: 2600,
        files: 2, duplicateFiles: 1, networkFiles: 1, networkKb: 3, slowestFile: 300, blockedTaps: 0,
        standalone: true, deviceMemory: 4, cores: 8
    });
});

test('a page with main content reports once it shows, with the API time before it', async () => {
    const entries = { resource: [] };
    const page = startup({ awaitsContent: true, now: 3000, entries });
    page.finish();
    assert.equal(page.sent().length, 0);
    entries.resource.push({ name: 'https://x/api/people?page=1', startTime: 3100, responseEnd: 3500, duration: 400 });
    page.clock.now = 3600;
    page.content();
    page.content();
    const reports = page.sent();
    assert.deepEqual(reports.map(r => r.outcome), ['ok']);
    assert.equal(reports[0].phases.contentApi, 400);
    assert.equal(reports[0].phases.content, 3600);
    assert.equal(reports[0].phases.interactive, 3000);
});

test('a page whose content never shows still reports, after a wait or when it is left', async () => {
    const page = startup({ awaitsContent: true });
    page.finish();
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(page.sent().map(r => [r.outcome, r.phases.content]), [['slow', undefined]]);

    const left = startup({ awaitsContent: true });
    left.leave();
    assert.equal(left.sent().length, 0, 'nothing is reported before start-up finishes');
});

test('content shown before start-up finished is ignored', () => {
    const page = startup();
    page.content();
    assert.equal(page.sent().length, 0);
});

test('the page shows under a guard that becomes the full loading screen after three seconds', () => {
    const page = startup();
    const guard = page.elements['[data-startup-screen]'];
    assert.equal(guard.dataset.full, undefined);
    page.statusTimers[0].callback();
    assert.equal(guard.dataset.full, 'true');
});

test('any message shows the full loading screen at once', () => {
    const page = startup();
    const guard = page.elements['[data-startup-screen]'];
    page.statusTimers[1].callback();
    assert.equal(guard.dataset.full, 'true');
    assert.match(page.elements['[data-startup-status]'].textContent, /connection seems slow/);
});

test('a tap before the app responds is caught, explained and counted', () => {
    const page = startup({ now: 1500 });
    const guard = page.elements['[data-startup-screen]'];
    page.tap();
    page.tap();
    assert.equal(guard.dataset.tapped, 'true');
    assert.equal(guard.dataset.full, undefined, 'a tap alone does not hide the page');
    page.finish();
    const [{ phases }] = page.sent();
    assert.equal(phases.blockedTaps, 2);
    assert.equal(phases.fullScreen, undefined);
});

test('the report says when the full loading screen appeared', () => {
    const page = startup({ now: 3100 });
    page.statusTimers[0].callback();
    page.finish();
    assert.equal(page.sent()[0].phases.fullScreen, 3100);
});

// A response whose body arrives in chunks the test sends, and stops if the download is abandoned.
function streamed(signal) {
    const pending = [];
    const waiting = [];
    let aborted = false;
    signal.addEventListener('abort', () => { aborted = true; for (const w of waiting.splice(0)) w.reject(new Error('aborted')); });
    const reader = {
        read: () => pending.length ? Promise.resolve(pending.shift())
            : aborted ? Promise.reject(new Error('aborted'))
                : new Promise((resolve, reject) => waiting.push({ resolve, reject }))
    };
    const deliver = item => { const w = waiting.shift(); if (w) w.resolve(item); else pending.push(item); };
    return {
        response: { ok: true, status: 200, statusText: '', headers: {}, body: { getReader: () => reader } },
        send: bytes => deliver({ done: false, value: Uint8Array.from(bytes) }),
        end: () => deliver({ done: true }),
        get aborted() { return aborted; }
    };
}
const settle = () => new Promise(resolve => setImmediate(resolve));

test('a slow download that keeps arriving is never abandoned', async () => {
    let stream;
    const page = startup({ now: 1000, responses: [signal => (stream = streamed(signal)).response] });
    const loading = page.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    await settle();
    for (let i = 0; i < 6; i++) {
        page.clock.now += 9000;
        stream.send([i]);
        await settle();
        page.watch();
    }
    stream.end();
    const response = await loading;
    assert.equal(response.status, 200);
    assert.equal(new Uint8Array(response.body).length, 6);
    assert.equal(stream.aborted, false);
    assert.equal(page.fetches.length, 1);
    assert.equal(page.watching, false, 'the watcher stops once nothing is downloading');
});

test('a download that receives nothing for ten seconds is abandoned and tried again', async () => {
    let stream;
    const page = startup({ now: 1000, responses: [signal => (stream = streamed(signal)).response, 200] });
    const loading = page.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    await settle();
    page.clock.now += 9999;
    page.watch();
    assert.equal(stream.aborted, false);
    page.clock.now += 1;
    page.watch();
    assert.equal(stream.aborted, true);
    const response = await loading;
    assert.equal(response.status, 200);
    assert.deepEqual(page.fetches.map(f => f.init.cache), ['default', 'reload']);
});

test('a file waiting its turn is kept while another start-up file is arriving', async () => {
    let first, second;
    const page = startup({ now: 1000, responses: [signal => (first = streamed(signal)).response, signal => (second = streamed(signal)).response] });
    const a = page.load('assembly', 'A.wasm', '_framework/A.abc.wasm');
    const b = page.load('assembly', 'B.wasm', '_framework/B.abc.wasm');
    await settle();
    page.clock.now += 8000;
    first.send([1]);
    await settle();
    page.clock.now += 8000;
    page.watch();
    assert.equal(second.aborted, false);
    first.end();
    second.end();
    await Promise.all([a, b]);
    assert.equal(page.fetches.length, 2);
});

test('where the browser can hash, the file is checked here and a damaged copy is fetched again', async () => {
    const bytes = [1, 2, 3];
    const digest = new Uint8Array(await globalThis.crypto.subtle.digest('SHA-256', Uint8Array.from(bytes)));
    const integrity = 'sha256-' + Buffer.from(digest).toString('base64');
    let damaged, good;
    const page = startup({ crypto: globalThis.crypto, responses: [signal => (damaged = streamed(signal)).response, signal => (good = streamed(signal)).response] });
    const loading = page.loadWith('assembly', 'App.wasm', '_framework/App.abc.wasm', integrity);
    await settle();
    damaged.send([9, 9, 9]);
    damaged.end();
    while (!good) await settle();
    good.send(bytes);
    good.end();
    const response = await loading;
    assert.deepEqual([...new Uint8Array(response.body)], bytes);
    assert.equal(page.fetches.length, 2);
    assert.equal(page.fetches[0].init.integrity, undefined, 'the browser is not asked to hold the body back');
});
