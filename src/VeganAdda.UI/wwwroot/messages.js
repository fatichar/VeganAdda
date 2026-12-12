const preference = "veganadda.enterToSend";
const listeners = new WeakMap();
const inboxObservers = new WeakMap();
let menuOutsideClickHandler;

export function observeInbox(inbox) {
    if (!inbox || typeof IntersectionObserver === "undefined") return;
    inboxObservers.get(inbox)?.disconnect();
    const buttons = inbox.querySelectorAll("[data-inbox-more]:not(:disabled)");
    if (!buttons.length) return;
    const observer = new IntersectionObserver(entries => {
        const button = entries.find(entry => entry.isIntersecting && !entry.target.disabled)?.target;
        if (!button?.isConnected || inboxObservers.get(inbox) !== observer) return;
        observer.disconnect();
        button.click();
    }, { root: inbox, rootMargin: "0px 0px 96px" });
    inboxObservers.set(inbox, observer);
    buttons.forEach(button => observer.observe(button));
}

export function scrollToLatest(history) {
    if (history) history.scrollTop = history.scrollHeight;
}

export function showQuotedMessage(id) {
    const message = document.getElementById(id);
    message?.scrollIntoView({ block: "center" });
    message?.focus({ preventScroll: true });
}

export function attachMenuOutsideClick(menu, dotnet) {
    detachMenuOutsideClick();
    menuOutsideClickHandler = event => {
        if (!menu.isConnected) {
            detachMenuOutsideClick();
            return;
        }
        if (event.target instanceof Node && menu.contains(event.target)) return;
        detachMenuOutsideClick();
        dotnet.invokeMethodAsync("CloseMenuFromOutside").catch(() => {});
    };
    document.addEventListener("pointerdown", menuOutsideClickHandler, true);
}

export function detachMenuOutsideClick() {
    if (!menuOutsideClickHandler) return;
    document.removeEventListener("pointerdown", menuOutsideClickHandler, true);
    menuOutsideClickHandler = undefined;
}

export function attach(form) {
    if (listeners.has(form)) return;
    const checkbox = form.querySelector("[data-enter-send]");
    const textarea = form.querySelector("textarea");
    try { checkbox.checked = localStorage.getItem(preference) !== "false"; } catch { }
    const save = () => { try { localStorage.setItem(preference, String(checkbox.checked)); } catch { } };
    const emoji = attachEmojiPicker(form, textarea);
    const keydown = event => {
        if (event.key !== "Enter" || !checkbox.checked || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey || event.isComposing || event.keyCode === 229) return;
        event.preventDefault();
        if (!event.repeat) form.requestSubmit();
    };
    checkbox.addEventListener("change", save);
    textarea.addEventListener("keydown", keydown);
    listeners.set(form, { checkbox, textarea, save, keydown, emoji });
}

// Opens the emoji panel and puts the chosen emoji where the cursor is.
function attachEmojiPicker(form, textarea) {
    const toggle = form.querySelector("[data-emoji-toggle]");
    const panel = form.querySelector(".composer-emojis");
    const show = open => {
        panel.hidden = !open;
        toggle.setAttribute("aria-expanded", String(open));
    };
    // Pressing a button must not take the cursor out of the message, or close a phone's keyboard.
    const pointerdown = event => {
        if (event.target.closest("[data-emoji], [data-emoji-toggle]")) event.preventDefault();
    };
    const click = event => {
        if (event.target.closest("[data-emoji-toggle]")) {
            show(panel.hidden);
            return;
        }
        const chosen = event.target.closest("[data-emoji]")?.dataset.emoji;
        if (!chosen) return;
        const { selectionStart: start, selectionEnd: end, value, maxLength } = textarea;
        if (maxLength >= 0 && value.length - (end - start) + chosen.length > maxLength) return;
        textarea.setRangeText(chosen, start, end, "end");
        textarea.dispatchEvent(new Event("input", { bubbles: true }));
    };
    const outside = event => {
        if (!panel.hidden && !form.contains(event.target)) show(false);
    };
    const escape = event => {
        if (event.key !== "Escape" || panel.hidden) return;
        show(false);
        textarea.focus();
    };
    const submit = () => show(false);
    form.addEventListener("pointerdown", pointerdown);
    form.addEventListener("click", click);
    form.addEventListener("keydown", escape);
    form.addEventListener("submit", submit);
    document.addEventListener("pointerdown", outside, true);
    return () => {
        form.removeEventListener("pointerdown", pointerdown);
        form.removeEventListener("click", click);
        form.removeEventListener("keydown", escape);
        form.removeEventListener("submit", submit);
        document.removeEventListener("pointerdown", outside, true);
    };
}

export function detach(form) {
    const handlers = listeners.get(form);
    if (!handlers) return;
    handlers.checkbox.removeEventListener("change", handlers.save);
    handlers.textarea.removeEventListener("keydown", handlers.keydown);
    handlers.emoji();
    listeners.delete(form);
}
