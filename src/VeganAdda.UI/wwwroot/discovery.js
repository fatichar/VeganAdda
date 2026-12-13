export { loadViewState, saveViewState } from './view-state.js';
let trigger;
const placeKey = 'veganadda-discovery-place';

// Copies of the saved place and the tab's Discover view, so the server can render the same
// search into the page and people show before the app starts. The place is kept like the
// localStorage copy; the view only for the browser session, like its sessionStorage copy.
const placeCookie = 'veganadda-discover-place';
const viewCookie = 'veganadda-discover-view';
function setCookie(name, value, persistent) {
    try {
        document.cookie = `${name}=${encodeURIComponent(JSON.stringify(value))}; path=/; SameSite=Lax`
            + (location.protocol === 'https:' ? '; Secure' : '') + (persistent ? '; Max-Age=31536000' : '');
    } catch { }
}
export function loadPlace() {
    try {
        const place = JSON.parse(localStorage.getItem(placeKey) || 'null');
        // A place saved before the cookie existed.
        if (place) setCookie(placeCookie, { country: place.country, state: place.state, city: place.city }, true);
        return place;
    }
    catch { return null; }
}
export function savePlace(place) {
    try { localStorage.setItem(placeKey, JSON.stringify(place)); }
    catch { }
    setCookie(placeCookie, { country: place.country, state: place.state, city: place.city }, true);
}
export function saveDiscoverViewCookie(account, state) {
    // The shuffle seed stays with the tab; the server picks a new one per launch.
    setCookie(viewCookie, { account: account || 'visitor', view: { ...state, seed: 0 } }, false);
}
export function openPanel(panel) {
    trigger = document.activeElement;
    document.body.style.overflow = 'hidden';
    panel.focus();
}
export function closePanel() {
    document.body.style.overflow = '';
    if (trigger?.isConnected) trigger.focus();
    trigger = null;
}
export function focusPanel(panel, edge) {
    const controls = [...panel.querySelectorAll('button:not(:disabled), input:not(:disabled), select:not(:disabled), a[href]')];
    (edge === 'last' ? controls.at(-1) : controls[0])?.focus();
}
export async function currentPosition() {
    if (!window.isSecureContext || !navigator.geolocation)
        return {error:'Nearby search needs HTTPS (or localhost). Choose a city instead.'};
    let timer;
    try {
        const position = await new Promise((resolve, reject) => {
            timer = setTimeout(() => reject({code:3}), 20000);
            navigator.geolocation.getCurrentPosition(resolve, reject, {enableHighAccuracy:true,timeout:20000,maximumAge:60000});
        });
        return {latitude:position.coords.latitude,longitude:position.coords.longitude,error:''};
    } catch (e) {
        return {error:e.code === 1 ? 'Location permission was denied. Allow it in your browser settings, or choose a city.'
            : e.code === 3 ? 'Finding your location took too long. Try again or choose a city.'
            : "Your device couldn't determine its location. Try again or choose a city."};
    } finally {clearTimeout(timer);}
}

const searchListeners = new Map();
export function watchSearch(form, dotNetHelper) {
    unwatchSearch(form);
    if (!form) return;
    const listener = event => {
        if (event.composedPath().includes(form)) return;
        unwatchSearch(form);
        dotNetHelper.invokeMethodAsync('CloseSearchOnOutsideClick').catch(() => {});
    };
    searchListeners.set(form, listener);
    document.addEventListener('click', listener, true);
}
export function unwatchSearch(form) {
    const listener = searchListeners.get(form);
    if (!listener) return;
    document.removeEventListener('click', listener, true);
    searchListeners.delete(form);
}

const scrollObservers = new Map();
export function observeScroll(element, dotNetHelper, enabled = true) {
    unobserveScroll(element);
    if (!element || !enabled || typeof IntersectionObserver === 'undefined') return;
    const observer = new IntersectionObserver(entries => {
        if (entries.some(entry => entry.isIntersecting) && scrollObservers.get(element) === observer) {
            unobserveScroll(element);
            // The component rearms after rendering; one observation loads one page.
            dotNetHelper.invokeMethodAsync('LoadNextPage').catch(() => {});
        }
    }, { rootMargin: '400px' });
    observer.observe(element);
    scrollObservers.set(element, observer);
}
export function unobserveScroll(element) {
    const observer = scrollObservers.get(element);
    if (observer) {
        observer.disconnect();
        scrollObservers.delete(element);
    }
}
