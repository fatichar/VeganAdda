// Spotlight carousel: step between slides and remember "hide for today".
export function step(track, direction) {
    if (!track) return;
    const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
    track.scrollBy({ left: direction * track.clientWidth, behavior: reduce ? 'auto' : 'smooth' });
}

// The server reads the cookie while prerendering; the browser reads localStorage. Both hold a UTC date.
export function hide(key, day) {
    try { localStorage.setItem(key, day); } catch { }
    document.cookie = `${key}=${day}; path=/; max-age=172800; samesite=lax${location.protocol === 'https:' ? '; secure' : ''}`;
}

// Close the greeting flyout on a press outside it. Its opener is ignored so pressing it doesn't close and reopen.
let outside;
export function attachOutside(dotnet) {
    detachOutside();
    outside = e => {
        if (e.target instanceof Element && e.target.closest('.spotlight-flyout, .spotlight [aria-haspopup="dialog"]')) return;
        dotnet.invokeMethodAsync('CloseFlyoutFromOutside').catch(() => { });
    };
    document.addEventListener('pointerdown', outside, true);
}

export function detachOutside() {
    if (!outside) return;
    document.removeEventListener('pointerdown', outside, true);
    outside = undefined;
}
