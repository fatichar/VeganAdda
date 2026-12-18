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
