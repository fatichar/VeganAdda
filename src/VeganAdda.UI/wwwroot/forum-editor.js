// The formatted text box for forum posts. The browser edits rich text; what is saved is plain text
// with **bold**, _italic_, ++underline++, ~~strikethrough~~ and quotes as lines starting with ">".
// The server code turns that text back into the box's contents.
(() => {
    const marks = { bold: '**', italic: '_', underline: '++', strikeThrough: '~~' };
    const boxes = new Map();

    const escape = text => text.replace(/[\\*_+~]/g, '\\$&');

    const styleOf = (element, inherited) => {
        const style = { ...inherited };
        const tag = element.tagName;
        const css = element.style;
        const decoration = `${css.textDecoration} ${css.textDecorationLine}`;
        if (tag === 'B' || tag === 'STRONG' || css.fontWeight === 'bold' || Number(css.fontWeight) >= 600) style.bold = true;
        if (tag === 'I' || tag === 'EM' || css.fontStyle === 'italic') style.italic = true;
        if (tag === 'U' || decoration.includes('underline')) style.underline = true;
        if (tag === 'S' || tag === 'STRIKE' || tag === 'DEL' || decoration.includes('line-through')) style.strikeThrough = true;
        return style;
    };

    const writeLine = runs => {
        let text = '';
        const open = [];
        for (const run of runs) {
            const wanted = Object.keys(marks).filter(name => run.style[name]);
            while (open.some(name => !wanted.includes(name))) text += marks[open.pop()];
            for (const name of wanted.filter(name => !open.includes(name))) {
                text += marks[name];
                open.push(name);
            }
            text += escape(run.text);
        }
        while (open.length) text += marks[open.pop()];
        return text;
    };

    // Whether nothing follows this node inside its line's element.
    const endsBlock = node => {
        for (let current = node; current.parentElement && !current.nextSibling;) {
            current = current.parentElement;
            if (/^(DIV|P|LI)$/.test(current.nodeName)) return true;
        }
        return false;
    };

    // The text of some nodes, one entry per line on screen.
    const linesOf = nodes => {
        const lines = [[]];
        let started = false, ended = false;
        const newLine = () => lines.push([]);
        const resume = () => {
            if (ended) newLine();
            ended = false;
            started = true;
        };
        const walk = (node, style) => {
            if (node.nodeType === Node.TEXT_NODE) {
                // A line break at the very end of a block, typed or <br>, only holds that line open.
                const value = endsBlock(node) ? node.nodeValue.replace(/\n$/, '') : node.nodeValue;
                value.replace(/\u00a0/g, ' ').split('\n').forEach((part, index) => {
                    if (index) { resume(); newLine(); }
                    if (!part) return;
                    resume();
                    lines.at(-1).push({ text: part, style });
                });
            } else if (node.nodeName === 'IMG') {
                // An emoji picture stands for its character.
                resume();
                if (node.alt) lines.at(-1).push({ text: node.alt, style });
            } else if (node.nodeName === 'BR') {
                resume();
                if (!endsBlock(node)) newLine();
            } else if (node.nodeType === Node.ELEMENT_NODE) {
                const block = /^(DIV|P|LI|UL|OL|H[1-6])$/.test(node.nodeName);
                if (block) {
                    if (started) newLine();
                    started = true;
                    ended = false;
                }
                node.childNodes.forEach(child => walk(child, styleOf(node, style)));
                if (block) ended = true;
            }
        };
        nodes.forEach(node => walk(node, {}));
        return lines.map(writeLine);
    };

    const read = box => {
        const parts = [];
        let own = [];
        const finishOwn = () => {
            const text = linesOf(own).join('\n').replace(/^\n+|\n+$/g, '');
            if (text.trim()) parts.push(text);
            own = [];
        };
        const visit = node => {
            if (node.nodeName === 'BLOCKQUOTE') {
                finishOwn();
                const body = node.querySelector('.quote-text') ?? node;
                const lines = linesOf([...body.childNodes]);
                if (!lines.some(line => line.trim())) return;
                const { author, link } = node.dataset;
                const header = author ? [`${author} wrote${link ? ` (${link})` : ''}:`] : [];
                parts.push([...header, ...lines].map(line => line ? `> ${line}` : '>').join('\n'));
            } else if (node.nodeType === Node.ELEMENT_NODE && node.querySelector('blockquote')) {
                node.childNodes.forEach(visit);
            } else {
                own.push(node);
            }
        };
        box.childNodes.forEach(visit);
        finishOwn();
        return parts.join('\n\n');
    };

    const markEmpty = box => box.toggleAttribute('data-empty', !box.textContent && !box.querySelector('blockquote, img'));

    const caretToEnd = element => {
        const range = document.createRange();
        range.selectNodeContents(element);
        range.collapse(false);
        const selection = window.getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
    };

    const quoteAtCaret = box => {
        const node = window.getSelection()?.anchorNode;
        const element = node?.nodeType === Node.ELEMENT_NODE ? node : node?.parentElement;
        const text = element?.closest('.quote-text');
        return text && box.contains(text) ? text : null;
    };

    // Enter on an empty last line of a quote leaves the quote, so the answer can be typed under it.
    const enterInQuote = (box, text) => {
        const selection = window.getSelection();
        const after = document.createRange();
        after.selectNodeContents(text);
        after.setStart(selection.focusNode, selection.focusOffset);
        const atEnd = !after.toString().replace(/\n/g, '');
        const lines = linesOf([...text.childNodes]);
        if (!atEnd || lines.length < 2 || lines.at(-1) !== '') {
            document.execCommand('insertLineBreak');
            return;
        }
        // Drop the empty line from the quote.
        for (let last = text.lastChild; last; last = text.lastChild) {
            if (last.nodeType === Node.TEXT_NODE) last.nodeValue = last.nodeValue.replace(/\n+$/, '');
            if (last.textContent.replace(/\n/g, '')) break;
            last.remove();
        }
        const quote = text.closest('blockquote');
        const line = document.createElement('div');
        line.append(document.createElement('br'));
        quote.after(line);
        const range = document.createRange();
        range.setStart(line, 0);
        selection.removeAllRanges();
        selection.addRange(range);
    };

    const showPressed = (root, box) => {
        if (!box.contains(window.getSelection()?.anchorNode ?? null)) return;
        root.querySelectorAll('[data-format]').forEach(button =>
            button.setAttribute('aria-pressed', document.queryCommandState(button.dataset.format)));
    };

    window.forumEditor = {
        attach(root, dotnet) {
            const box = root.querySelector('.forum-input');
            const emojis = root.querySelector('.forum-emojis');
            const listening = new AbortController();
            const on = (target, type, handler) => target.addEventListener(type, handler, { signal: listening.signal });
            const changed = () => {
                markEmpty(box);
                dotnet.invokeMethodAsync('Changed', read(box));
            };
            // Keeps the cursor where it was when a toolbar button is pressed.
            const returnToBox = () => {
                if (!box.contains(window.getSelection()?.anchorNode ?? null)) {
                    box.focus();
                    caretToEnd(box.lastElementChild ?? box);
                }
            };

            on(root, 'mousedown', e => {
                if (e.target.closest('.forum-toolbar button, .forum-emojis button')) e.preventDefault();
            });
            on(root, 'click', e => {
                const button = e.target.closest('button');
                // Links in quotes are labels while writing.
                if (e.target.closest('.quote-title a')) e.preventDefault();
                if (!button) return;
                if (button.dataset.format) {
                    returnToBox();
                    document.execCommand('styleWithCSS', false, false);
                    document.execCommand(button.dataset.format);
                    showPressed(root, box);
                    changed();
                } else if (button.hasAttribute('data-emoji-toggle')) {
                    emojis.hidden = !emojis.hidden;
                    button.setAttribute('aria-expanded', !emojis.hidden);
                } else if (button.dataset.emoji) {
                    returnToBox();
                    const picture = button.querySelector('img').cloneNode();
                    picture.removeAttribute('loading');
                    // Keeps only what the text box needs, not the styling hooks of the picker.
                    [...picture.attributes].filter(a => !['class', 'src', 'alt'].includes(a.name)).forEach(a => picture.removeAttribute(a.name));
                    picture.className = 'emoji';
                    document.execCommand('insertHTML', false, picture.outerHTML);
                } else if (button.hasAttribute('data-remove-quote')) {
                    button.closest('blockquote').remove();
                    changed();
                }
            });
            on(box, 'input', changed);
            on(box, 'keydown', e => {
                if (e.key !== 'Enter' || e.isComposing) return;
                const quote = quoteAtCaret(box);
                if (!quote) return;
                e.preventDefault();
                enterInQuote(box, quote);
                changed();
            });
            // Pasted and dropped content arrives as plain text, without the styling of where it came from.
            on(box, 'paste', e => {
                e.preventDefault();
                document.execCommand('insertText', false, e.clipboardData.getData('text/plain'));
            });
            on(box, 'drop', e => e.preventDefault());
            on(document, 'selectionchange', () => showPressed(root, box));
            // Turning a style on or off from the keyboard does not move the selection.
            on(box, 'keyup', () => showPressed(root, box));

            boxes.set(root, listening);
            markEmpty(box);
        },
        set(root, html) {
            const box = root.querySelector('.forum-input');
            // Built by the server code, which encodes everything a member typed.
            box.innerHTML = html;
            markEmpty(box);
        },
        focusEnd(root) {
            const box = root.querySelector('.forum-input');
            box.focus({ preventScroll: true });
            caretToEnd(box.lastElementChild ?? box);
            box.scrollTop = box.scrollHeight;
            box.scrollIntoView({ block: 'center' });
        },
        detach(root) {
            boxes.get(root)?.abort();
            boxes.delete(root);
        }
    };
})();
