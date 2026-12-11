// Starts the app so that a weak mobile connection delays it instead of breaking it.
// The runtime downloads about 60 files. Its own loader retries a failed file twice,
// 100 ms apart, and never gives up on a download that stalls, so one dropped
// connection used to leave the page stuck until the member reloaded, sometimes
// several times. Here each file gets longer pauses between attempts and a stalled
// download is abandoned and tried again. A page left over from an earlier release
// asks for files that no longer exist, and only a fresh page knows the new names,
// so it reloads itself. The loading screen stays up throughout, so nobody sees a
// page that looks ready but doesn't respond.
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

    const screen = () => document.querySelector('[data-startup-screen]');
    function say(text, offerReload, stopped = false) {
        const status = document.querySelector('[data-startup-status]');
        const reload = document.querySelector('[data-startup-reload]');
        if (!screen() || !status) return;
        status.textContent = text;
        if (offerReload && reload) reload.hidden = false;
        // A spinner would suggest it is still trying.
        const spinner = document.querySelector('[data-startup-spinner]');
        if (stopped && spinner) spinner.hidden = true;
    }

    // Reloads at most twice in two minutes, so a lasting problem ends in a message, not a loop.
    function reloadAutomatically() {
        let record = { count: 0, since: 0 };
        try { record = JSON.parse(window.sessionStorage.getItem(reloadsKey)) || record; } catch { }
        const now = Date.now();
        if (now - record.since > reloadWindowMs) record = { count: 0, since: now };
        if (record.count >= maxAutomaticReloads) return false;
        record.count++;
        try { window.sessionStorage.setItem(reloadsKey, JSON.stringify(record)); } catch { return false; }
        window.location.reload();
        return true;
    }

    function fail() {
        if (failed) return;
        failed = true;
        if (!reloadAutomatically())
            say("VeganAdda couldn't finish loading. Check your connection and try again.", true, true);
    }

    const wait = ms => new Promise(resolve => window.setTimeout(resolve, ms));

    async function download(url, integrity) {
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
                    fail();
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
            if (attempt >= retryDelays.length) {
                fail();
                throw new Error(`Could not download ${url}`);
            }
            await wait(retryDelays[attempt]);
        }
    }

    window.setTimeout(() => say('Still loading. Your connection seems slow.', false), slowMs);
    window.setTimeout(() => say('This is taking longer than it should. Reload to try again.', true), stuckMs);

    window.Blazor.start({
        webAssembly: {
            // The runtime's own script is loaded as a module; every other file comes through here.
            loadBootResource: (type, name, defaultUri, integrity) =>
                type === 'dotnetjs' ? undefined : download(defaultUri, integrity)
        }
    }).catch(fail);
})();
