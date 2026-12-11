// Starts the app so that a weak mobile connection delays it instead of breaking it.
// The runtime downloads about 60 files. Its own loader retries a failed file twice,
// 100 ms apart, and never gives up on a download that stalls, so one dropped
// connection used to leave the page stuck until the member reloaded, sometimes
// several times. Here each file gets longer pauses between attempts and a stalled
// download is abandoned and tried again. A page left over from an earlier release
// asks for files that no longer exist, and only a fresh page knows the new names,
// so it reloads itself. The loading screen stays up throughout, so nobody sees a
// page that looks ready but doesn't respond.
// Start-ups that were slow, needed retries, reloaded or failed are reported to the
// server logs with counts and the file involved, never the page or the member.
(() => {
    const retryDelays = [1000, 3000, 6000];
    // Long enough for the largest file on a slow 3G connection.
    const stallMs = 30000;
    const slowMs = 8000;
    const stuckMs = 45000;
    const reloadsKey = 'veganadda-startup-reloads';
    const maxAutomaticReloads = 2;
    const reloadWindowMs = 2 * 60 * 1000;
    let failed = false;
    let retries = 0;
    const startedAt = Date.now();
    const reported = new Set();

    // Seconds since the page itself started loading, not just this script.
    const seconds = () => Math.round((window.performance?.now?.() ?? (Date.now() - startedAt)) / 1000);

    function previousReloads() {
        try {
            const record = JSON.parse(window.sessionStorage.getItem(reloadsKey));
            return record && Date.now() - record.since <= reloadWindowMs ? record.count : 0;
        } catch { return 0; }
    }
    const reloadsBefore = previousReloads();

    // A beacon still goes out when the page reloads straight afterwards.
    function report(outcome, reason, file) {
        if (reported.has(outcome)) return;
        reported.add(outcome);
        const body = JSON.stringify({
            outcome, seconds: seconds(), retries, reloads: reloadsBefore, reason, file,
            connection: window.navigator?.connection?.effectiveType
        });
        try {
            const sent = window.navigator?.sendBeacon?.('/api/startup-reports', new Blob([body], { type: 'application/json' }));
            if (!sent) window.fetch('/api/startup-reports', { method: 'POST', body, keepalive: true, headers: { 'Content-Type': 'application/json' } }).catch(() => { });
        } catch { }
    }
    const fileName = url => String(url).split('?')[0].split('/').pop();

    const screen = () => document.querySelector('[data-startup-screen]');
    function say(text, offerReload, stopped = false) {
        const status = document.querySelector('[data-startup-status]');
        const reload = document.querySelector('[data-startup-reload]');
        if (!screen() || !status) return;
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

    // Optional files (debugging symbols) get one bounded attempt; the app starts without them.
    async function download(url, integrity, required = true) {
        for (let attempt = 0; ; attempt++) {
            const controller = new AbortController();
            const timer = window.setTimeout(() => controller.abort(), stallMs);
            try {
                const response = await window.fetch(url, {
                    // A retry skips the HTTP cache in case it holds a damaged copy.
                    cache: attempt === 0 ? 'default' : 'reload',
                    integrity: integrity || undefined,
                    signal: controller.signal
                });
                if (response.status === 404) {
                    // This page belongs to an earlier release; retrying cannot help.
                    if (required) fail('missing', fileName(url));
                    return response;
                }
                if (response.ok) {
                    // Read the whole file while the stall timer runs, then hand the runtime a complete copy.
                    const body = await response.arrayBuffer();
                    return new Response(body, { status: response.status, statusText: response.statusText, headers: response.headers });
                }
            } catch {
                // A dropped connection, a stalled download or a damaged copy: try again.
            } finally {
                window.clearTimeout(timer);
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

    window.setTimeout(() => say('Still loading. Your connection seems slow.', false), slowMs);
    window.setTimeout(() => {
        if (!screen()) return;
        say('This is taking longer than it should. Reload to try again.', true);
        report('stuck');
    }, stuckMs);

    // The loading screen leaves when the app first responds, which is when start-up has finished.
    function started() {
        if (screen()) return false;
        if (retries > 0 || reloadsBefore > 0) report('recovered');
        else if (seconds() * 1000 >= slowMs) report('slow');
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
    window.Blazor.start({
        webAssembly: {
            // The runtime loads its own script as a module. Debugging symbols exist only in development
            // builds, and their failure must not reload the page.
            loadBootResource: (type, name, defaultUri, integrity) =>
                type === 'dotnetjs' ? undefined : download(defaultUri, integrity, type !== 'pdb')
        }
    }).catch(() => fail('start'));
})();
