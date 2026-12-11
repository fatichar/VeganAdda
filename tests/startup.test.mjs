import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../src/VeganAdda.UI/wwwroot/startup.js', import.meta.url), 'utf8');

// Runs startup.js against a fake page. Timers run only when the test asks, and
// fetch answers from the list of responses given, one per call.
function startup({ responses = [], storage = {}, interactive = false, startFails = false, now = 12345, blazor = true } = {}) {
    const elements = {
        '[data-startup-screen]': {},
        '[data-startup-status]': { textContent: 'Loading…' },
        '[data-startup-reload]': { dataset: {} },
        '[data-startup-spinner]': { hidden: false }
    };
    if (interactive) for (const key of Object.keys(elements)) delete elements[key];
    const timers = [];
    const fetches = [];
    let reloads = 0;
    let options;
    const reports = [];
    let observer;
    const window = {
        setTimeout: (callback, delay) => { timers.push({ callback, delay }); return timers.length; },
        clearTimeout: () => { },
        sessionStorage: {
            getItem: key => storage[key] ?? null,
            setItem: (key, value) => { storage[key] = value; },
            removeItem: key => { delete storage[key]; }
        },
        location: { reload: () => { reloads++; } },
        navigator: {
            connection: { effectiveType: '3g' },
            sendBeacon: (url, blob) => { reports.push({ url, blob }); return true; }
        },
        performance: { now: () => now },
        MutationObserver: class { constructor(callback) { observer = callback; } observe() { } disconnect() { } },
        fetch: async (url, init) => {
            fetches.push({ url, init });
            const next = responses.shift() ?? 'fail';
            if (next === 'fail') throw new TypeError('network error');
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
    vm.runInNewContext(source, { window, document, AbortController, Response: FakeResponse, Blob, JSON, Date, Error, Promise, TypeError, Object, Math, String, Set });
    // Pauses between attempts resolve straight away; the status timers are kept for the tests.
    const statusTimers = timers.splice(0);
    window.setTimeout = (callback, delay) => { if (delay < 30000) queueMicrotask(callback); return 0; };
    const load = (type, name, url) => options.webAssembly.loadBootResource(type, name, url, 'sha256-test');
    // The app takes over: its first render removes the loading screen.
    const finish = () => { for (const key of Object.keys(elements)) delete elements[key]; observer(); };
    const sent = () => reports.map(r => ({ url: r.url, ...JSON.parse(r.blob.text) }));
    return { elements, statusTimers, fetches, load, storage, finish, sent, get reloads() { return reloads; } };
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
    const [slow, stuck] = page.statusTimers;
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
    assert.deepEqual({ ...report, url: undefined }, { url: undefined, outcome: 'recovered', seconds: 12, retries: 1, reloads: 0, connection: '3g' });
});

test('a quick start-up sends nothing, and a slow one says how slow', async () => {
    const quick = startup({ responses: [200], now: 1500 });
    await quick.load('assembly', 'App.wasm', '_framework/App.abc.wasm');
    quick.finish();
    assert.equal(quick.sent().length, 0);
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
    page.statusTimers[1].callback();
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
