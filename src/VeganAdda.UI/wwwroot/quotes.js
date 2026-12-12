// Reads the text selected inside a forum post or chat message so that just that part can be quoted,
// and offers a Quote button next to the selection.
(() => {
    const selectedIn = id => {
        const body = document.getElementById(id);
        const selection = window.getSelection();
        if (!body || !selection || selection.isCollapsed) return '';
        if (body.contains(selection.anchorNode) && body.contains(selection.focusNode))
            return selection.toString().trim();
        // A selection that runs past the post keeps only the part inside it.
        const range = selection.getRangeAt(0).cloneRange();
        if (!range.intersectsNode(body)) return '';
        const whole = document.createRange();
        whole.selectNodeContents(body);
        if (range.compareBoundaryPoints(Range.START_TO_START, whole) < 0) range.setStart(whole.startContainer, whole.startOffset);
        if (range.compareBoundaryPoints(Range.END_TO_END, whole) > 0) range.setEnd(whole.endContainer, whole.endOffset);
        return range.toString().trim();
    };

    // Present only on posts that may be quoted.
    const quoteButton = id => document.querySelector(`[data-quote-post="${CSS.escape(id)}"]`);

    let popup = null, waiting;
    const hidePopup = () => {
        popup?.remove();
        popup = null;
    };
    const offerQuote = () => {
        const selection = window.getSelection();
        const anchor = selection?.anchorNode;
        const body = (anchor?.nodeType === Node.ELEMENT_NODE ? anchor : anchor?.parentElement)?.closest('.forum-body, [data-quote-body]');
        if (!body || !quoteButton(body.id) || !selectedIn(body.id)) {
            hidePopup();
            return;
        }
        if (!popup) {
            popup = document.createElement('button');
            popup.type = 'button';
            popup.className = 'forum-quote-popup';
            popup.innerHTML = '<span class="material-symbols-outlined" data-icon="format_quote" aria-hidden="true"></span>Quote';
            // Pressing it must not clear the selection it is about to quote.
            popup.addEventListener('mousedown', e => e.preventDefault());
            popup.addEventListener('click', e => {
                quoteButton(e.currentTarget.dataset.quote)?.click();
                window.getSelection().removeAllRanges();
                hidePopup();
            });
            document.body.append(popup);
        }
        popup.dataset.quote = body.id;
        // Under the selection, clear of the menu phones show above it.
        const place = selection.getRangeAt(0).getBoundingClientRect();
        const left = place.left + place.width / 2 - popup.offsetWidth / 2;
        popup.style.left = `${window.scrollX + Math.max(8, Math.min(left, document.documentElement.clientWidth - popup.offsetWidth - 8))}px`;
        popup.style.top = `${window.scrollY + place.bottom + 10}px`;
    };
    document.addEventListener('selectionchange', () => {
        clearTimeout(waiting);
        waiting = setTimeout(offerQuote, 200);
    });

    // Pressing a button can clear the selection before the click arrives, so read it on the way down.
    let pressed = null;
    document.addEventListener('pointerdown', e => {
        const id = e.target.closest?.('[data-quote]')?.dataset.quote;
        pressed = id ? { id, text: selectedIn(id) } : null;
    }, true);

    window.forumQuotes = {
        selection(id) {
            const text = pressed?.id === id ? pressed.text : selectedIn(id);
            pressed = null;
            return text;
        }
    };
})();
