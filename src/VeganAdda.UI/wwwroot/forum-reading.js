// Tracks how far a discussion has been read: a reply counts once its bottom edge has been on screen.
(() => {
    let observer, listener, discussion, pending = null, timer;

    const flush = () => {
        clearTimeout(timer);
        const reply = pending;
        pending = null;
        return reply && listener ? listener.invokeMethodAsync('Seen', discussion, reply).catch(() => { }) : Promise.resolve();
    };
    const stop = () => {
        observer?.disconnect();
        const sent = flush();
        listener = null;
        return sent;
    };

    window.forumReading = {
        watch(dotnet, id) {
            stop();
            listener = dotnet;
            discussion = id;
            const ends = [...document.querySelectorAll('[data-read-post]')];
            let furthest = -1;
            observer = new IntersectionObserver(entries => {
                for (const entry of entries) {
                    const index = ends.indexOf(entry.target);
                    if (!entry.isIntersecting || index <= furthest) continue;
                    furthest = index;
                    pending = entry.target.dataset.readPost;
                    clearTimeout(timer);
                    timer = setTimeout(flush, 800);
                }
            });
            ends.forEach(end => observer.observe(end));
        },
        stop,
        show(id) { document.getElementById(id)?.scrollIntoView({ block: 'start' }); }
    };
})();
