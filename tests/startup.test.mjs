import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../src/VeganAdda.UI/wwwroot/startup.js', import.meta.url), 'utf8');

// Runs startup.js against a fake page. Timers run only when the test asks, and
// fetch answers from the list of responses given, one per call.
function startup({ responses = [], storage = {}, interactive = false, startFails = false } = {}) {
    const elements = {
        '[data-startup-screen]': {},
        '[data-startup-status]': { textContent: 'Loading…' },
        '[data-startup-reload]': { hidden: true },
        '[data-startup-spinner]': { hidden: false }
    };
    if (interactive) for (const key of Object.keys(elements)) delete elements[key];
    const timers = [];
    const fetches = [];
    let reloads = 0;
    let options;
    const window = {
        setTimeout: (callback, delay) => { timers.push({ callback, delay }); return timers.length; },
        clearTimeout: () => { },
        sessionStorage: {
            getItem: key => storage[key] ?? null,
            setItem: (key, value) => { storage[key] = value; }
        },
        location: { reload: () => { reloads++; } },
        fetch: async (url, init) => {
            fetches.push({ url, init });
            const next = responses.shift() ?? 'fail';
            if (next === 'fail') throw new TypeError('network error');
            return {
                ok: next >= 200 && next < 300, status: next, statusText: '', headers: {},
                arrayBuffer: async () => new ArrayBuffer(4)
            };
        },
        Blazor: { start: opts => { options = opts; return startFails ? Promise.reject(new Error('boot failed')) : Promise.resolve(); } }
    };
    class FakeResponse { constructor(body, init) { this.body = body; this.status = init.status; } }
    const document = { querySelector: selector => elements[selector] ?? null };
    vm.runInNewContext(source, { window, document, AbortController, Response: FakeResponse, JSON, Date, Error, Promise, TypeError, Object });
    // Pauses between attempts resolve straight away; the status timers are kept for the tests.
    const statusTimers = timers.splice(0);
    window.setTimeout = (callback, delay) => { if (delay < 30000) queueMicrotask(callback); return 0; };
    const load = (type, name, url) => options.webAssembly.loadBootResource(type, name, url, 'sha256-test');
    return { elements, statusTimers, fetches, load, storage, get reloads() { return reloads; } };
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
    assert.equal(page.elements['[data-startup-reload]'].hidden, false);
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
    assert.equal(page.elements['[data-startup-reload]'].hidden, true);
    assert.equal(stuck.delay, 45000);
    stuck.callback();
    assert.equal(page.elements['[data-startup-reload]'].hidden, false);
    // It may still finish, so the spinner keeps turning.
    assert.equal(page.elements['[data-startup-spinner]'].hidden, false);
});

test('once the app is running the timers change nothing', () => {
    const page = startup({ interactive: true });
    for (const timer of page.statusTimers) assert.doesNotThrow(() => timer.callback());
});
