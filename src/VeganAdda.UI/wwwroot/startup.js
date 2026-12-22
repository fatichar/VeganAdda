// Starts the app so that a weak mobile connection delays it instead of breaking it.
// The runtime downloads about 60 files. Its own loader retries a failed file twice,
// 100 ms apart, and never gives up on a download that stalls, so one dropped
// connection used to leave the page stuck until the member reloaded, sometimes
// several times. Here each file gets longer pauses between attempts and a stalled
// download is abandoned and tried again. A download counts as stalled only when no
// start-up file has received a byte for a while: a slow connection that is still
// delivering is waited for, because abandoning a large file restarts it from zero.
// A page left over from an earlier release
// asks for files that no longer exist, and only a fresh page knows the new names,
// so it reloads itself. Until the app responds, the server-rendered page shows under
// a clear guard with a progress bar: taps are caught and answered with "Starting…".
// If start-up takes more than a few seconds, or anything goes wrong, the guard becomes
// the full loading screen with its messages, so a page that looks ready but doesn't
// respond never lasts more than that.
// Every start-up is reported to the server logs with its outcome, counts, the file
// involved and how long each step took, never the page or the member.
(() => {
    const retryDelays = [1000, 3000, 6000];
    // A download is abandoned when no start-up file has received a byte for this long.
    // Progress on any file counts, because files share one connection and a slow link
    // can leave some of them waiting their turn while others arrive.
    const idleMs = 10000;
    const watchMs = 1000;
    // The guard becomes the full loading screen after this long (app.css does the same without this script).
    const fullMs = 3000;
    const slowMs = 8000;
    const stuckMs = 45000;
    const reloadsKey = 'veganadda-startup-reloads';
    const maxAutomaticReloads = 2;
    const reloadWindowMs = 2 * 60 * 1000;
    // A page waiting for its main content reports when it shows, or after this long.
    const contentWaitMs = 10000;
    let failed = false;
    let retries = 0;
    const startedAt = Date.now();
    const reported = new Set();
    let blockedTaps = 0;
    // Milliseconds since the page started loading, when each step of start-up finished.
    const marks = {};

    // Time since the page itself started loading, not just this script.
    const now = () => window.performance?.now?.() ?? (Date.now() - startedAt);
    const seconds = () => Math.round(now() / 1000);
    const mark = name => { if (marks[name] === undefined) marks[name] = Math.round(now()); };

    function previousReloads() {
        try {
            const record = JSON.parse(window.sessionStorage.getItem(reloadsKey));
            return record && Date.now() - record.since <= reloadWindowMs ? record.count : 0;
        } catch { return 0; }
    }
    const reloadsBefore = previousReloads();

    const round = value => typeof value === 'number' && value > 0 ? Math.round(value) : 0;

    // What the browser measured about this page load, as whole milliseconds and counts only.
    function phases() {
        const result = { ...marks, blockedTaps };
        try {
            const performance = window.performance;
            const entries = type => performance?.getEntriesByType?.(type) ?? [];
            const page = entries('navigation')[0];
            if (page) {
                Object.assign(result, {
                    navigation: page.type, worker: round(page.workerStart),
                    dns: round(page.domainLookupEnd - page.domainLookupStart), connect: round(page.connectEnd - page.connectStart),
                    firstByte: round(page.responseStart), html: round(page.responseEnd), domReady: round(page.domContentLoadedEventEnd)
                });
                for (const timing of page.serverTiming ?? []) {
                    if (timing.name === 'render') result.serverRender = round(timing.duration);
                    if (timing.name === 'reads') { result.serverReadsMs = round(timing.duration); result.serverReads = parseInt(timing.description, 10) || 0; }
                }
            }
            const paint = entries('paint').find(entry => entry.name === 'first-contentful-paint');
            if (paint) result.firstPaint = round(paint.startTime);
            const resources = entries('resource');
            const files = resources.filter(entry => String(entry.name).includes('/_framework/'));
            if (files.length) {
                const names = new Set(files.map(entry => fileName(entry.name)));
                const network = files.filter(entry => entry.transferSize > 0);
                Object.assign(result, {
                    files: names.size, duplicateFiles: files.length - names.size, networkFiles: network.length,
                    networkKb: Math.round(network.reduce((sum, entry) => sum + entry.transferSize, 0) / 1024),
                    slowestFile: Math.max(...files.map(entry => round(entry.duration)))
                });
            }
            if (marks.interactive !== undefined && marks.content !== undefined) {
                const api = resources.filter(entry => String(entry.name).includes('/api/')
                    && entry.startTime >= marks.interactive && entry.responseEnd <= marks.content);
                if (api.length) result.contentApi = Math.max(...api.map(entry => round(entry.duration)));
            }
            result.standalone = !!window.matchMedia?.('(display-mode: standalone)')?.matches;
            if (typeof window.navigator?.deviceMemory === 'number') result.deviceMemory = window.navigator.deviceMemory;
            if (typeof window.navigator?.hardwareConcurrency === 'number') result.cores = window.navigator.hardwareConcurrency;
        } catch { }
        return result;
    }

    // A beacon still goes out when the page reloads straight afterwards.
    function report(outcome, reason, file) {
        if (reported.has(outcome)) return;
        reported.add(outcome);
        const body = JSON.stringify({
            outcome, seconds: seconds(), retries, reloads: reloadsBefore, reason, file,
            connection: window.navigator?.connection?.effectiveType, phases: phases()
        });
        try {
            const sent = window.navigator?.sendBeacon?.('/api/startup-reports', new Blob([body], { type: 'application/json' }));
            if (!sent) window.fetch('/api/startup-reports', { method: 'POST', body, keepalive: true, headers: { 'Content-Type': 'application/json' } }).catch(() => { });
        } catch { }
    }
    const fileName = url => String(url).split('?')[0].split('/').pop();

    const screen = () => document.querySelector('[data-startup-screen]');
    // Turns the guard into the full loading screen.
    function full() {
        const guard = screen();
        if (!guard || guard.dataset.full) return;
        guard.dataset.full = 'true';
        mark('fullScreen');
    }
    function say(text, offerReload, stopped = false) {
        const status = document.querySelector('[data-startup-status]');
        const reload = document.querySelector('[data-startup-reload]');
        if (!screen() || !status) return;
        full();
        status.textContent = text;
        // The loading screen's CSS also shows it after a minute, in case this script never ran.
        if (offerReload && reload) reload.dataset.shown = 'true';
        // A spinner would suggest it is still trying.
        const spinner = document.querySelector('[data-startup-spinner]');
        if (stopped && spinner) spinner.hidden = true;
    }

    // Reloads at most twice in two minutes, so a lasting problem ends in a message, not a loop.
    function claimReload() {
        let record = { count: 0, since: 0 };
        try { record = JSON.parse(window.sessionStorage.getItem(reloadsKey)) || record; } catch { }
        const now = Date.now();
        if (now - record.since > reloadWindowMs) record = { count: 0, since: now };
        if (record.count >= maxAutomaticReloads) return false;
        record.count++;
        try { window.sessionStorage.setItem(reloadsKey, JSON.stringify(record)); } catch { return false; }
        return true;
    }

    function fail(reason, file) {
        if (failed) return;
        failed = true;
        const reloading = claimReload();
        report(reloading ? 'reloading' : 'failed', reason, file);
        if (reloading) window.location.reload();
        else say("VeganAdda couldn't finish loading. Check your connection and try again.", true, true);
    }

    const wait = ms => new Promise(resolve => window.setTimeout(resolve, ms));

    // Downloads in progress, and when any of them last received data.
    const active = new Set();
    let lastProgress = 0;
    let watcher = 0;
    function watchStalls() {
        const current = now();
        for (const item of active)
            if (current - Math.max(lastProgress, item.startedAt) >= idleMs) item.controller.abort();
    }
    function track(controller) {
        const item = { controller, startedAt: now() };
        active.add(item);
        if (!watcher) watcher = window.setInterval(watchStalls, watchMs);
        return () => {
            active.delete(item);
            if (!active.size && watcher) { window.clearInterval(watcher); watcher = 0; }
        };
    }

    // Reads the body chunk by chunk, so each chunk counts as progress.
    async function readBody(response) {
        const reader = response.body?.getReader?.();
        if (!reader) return response.arrayBuffer();
        const chunks = [];
        let size = 0;
        for (; ;) {
            const { done, value } = await reader.read();
            if (done) break;
            chunks.push(value);
            size += value.byteLength;
            lastProgress = now();
        }
        const body = new Uint8Array(size);
        let offset = 0;
        for (const chunk of chunks) { body.set(chunk, offset); offset += chunk.byteLength; }
        return body.buffer;
    }

    // A fetch given an integrity value holds back the whole body until it has checked it,
    // which would hide progress, so the check happens here when the browser can hash.
    const checksHere = () => !!window.crypto?.subtle && typeof window.btoa === 'function';
    const algorithms = { sha256: 'SHA-256', sha384: 'SHA-384', sha512: 'SHA-512' };
    async function intact(body, integrity) {
        const expected = String(integrity || '').trim().split(/\s+/)
            .map(token => { const dash = token.indexOf('-'); return [algorithms[token.slice(0, dash)], token.slice(dash + 1).split('?')[0]]; })
            .filter(([algorithm]) => algorithm);
        if (!expected.length) return true;
        for (const [algorithm, hash] of expected) {
            const digest = new Uint8Array(await window.crypto.subtle.digest(algorithm, body));
            if (window.btoa(String.fromCharCode(...digest)) === hash) return true;
        }
        return false;
    }

    // Optional files (debugging symbols) get one bounded attempt; the app starts without them.
    async function download(url, integrity, required = true) {
        for (let attempt = 0; ; attempt++) {
            const controller = new AbortController();
            const untrack = track(controller);
            const checkHere = !!integrity && checksHere();
            try {
                const response = await window.fetch(url, {
                    // A retry skips the HTTP cache in case it holds a damaged copy.
                    cache: attempt === 0 ? 'default' : 'reload',
                    integrity: checkHere ? undefined : integrity || undefined,
                    signal: controller.signal
                });
                lastProgress = now();
                if (response.status === 404) {
                    // This page belongs to an earlier release; retrying cannot help.
                    if (required) fail('missing', fileName(url));
                    return response;
                }
                if (response.ok) {
                    // Read the whole file while stalls are watched, then hand the runtime a complete copy.
                    const body = await readBody(response);
                    if (!checkHere || await intact(body, integrity)) {
                        if (required) marks.downloads = Math.round(now());
                        return new Response(body, { status: response.status, statusText: response.statusText, headers: response.headers });
                    }
                }
            } catch {
                // A dropped connection, a stalled download or a damaged copy: try again.
            } finally {
                untrack();
            }
            if (!required) return new Response(null, { status: 404, statusText: 'Not available' });
            if (attempt >= retryDelays.length) {
                fail('network', fileName(url));
                throw new Error(`Could not download ${url}`);
            }
            retries++;
            await wait(retryDelays[attempt]);
        }
    }

    // A tap on the page before it responds says why nothing happened.
    screen()?.addEventListener?.('pointerdown', () => {
        blockedTaps++;
        const guard = screen();
        if (guard) guard.dataset.tapped = 'true';
    });
    window.setTimeout(full, fullMs);
    window.setTimeout(() => say('Still loading. Your connection seems slow.', false), slowMs);
    window.setTimeout(() => {
        if (!screen()) return;
        say('This is taking longer than it should. Reload to try again.', true);
        report('stuck');
    }, stuckMs);

    // A page with a main content area (data-startup-awaits-content) calls
    // veganAddaStartup.content() once that content shows, so the report covers it too.
    let pendingOutcome = null;
    function sendPending() {
        if (pendingOutcome === null) return;
        const outcome = pendingOutcome;
        pendingOutcome = null;
        report(outcome);
    }
    window.veganAddaStartup = {
        // Called by the app's Main once the runtime has loaded.
        mark(name) { if (name === 'runtime') mark(name); },
        content() { if (marks.interactive === undefined) return; mark('content'); sendPending(); }
    };
    window.addEventListener?.('pagehide', sendPending);

    // The loading screen leaves when the app first responds, which is when start-up has finished.
    function started() {
        if (screen()) return false;
        mark('interactive');
        pendingOutcome = retries > 0 || reloadsBefore > 0 ? 'recovered' : marks.interactive >= slowMs ? 'slow' : 'ok';
        if (document.querySelector('[data-startup-awaits-content]')) window.setTimeout(sendPending, contentWaitMs);
        else sendPending();
        try { window.sessionStorage.removeItem(reloadsKey); } catch { }
        return true;
    }
    if (window.MutationObserver) {
        const watcher = new window.MutationObserver(() => { if (started()) watcher.disconnect(); });
        watcher.observe(document.documentElement, { childList: true, subtree: true });
    }

    // blazor.web.js itself failed to load, for example because a deploy replaced it.
    if (!window.Blazor) {
        fail('start');
        return;
    }
    mark('blazorStart');
    window.Blazor.start({
        webAssembly: {
            // The runtime loads its own script as a module. Debugging symbols exist only in development
            // builds, and their failure must not reload the page.
            loadBootResource: (type, name, defaultUri, integrity) =>
                type === 'dotnetjs' ? undefined : download(defaultUri, integrity, type !== 'pdb')
        }
    }).catch(() => fail('start'));
})();
