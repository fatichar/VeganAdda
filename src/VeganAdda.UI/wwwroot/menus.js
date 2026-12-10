// A <details data-menu> acts as a dropdown: it closes on an outside press, on Escape,
// and once one of its items is chosen.
(() => {
    const open = () => document.querySelectorAll('details[data-menu][open]');
    document.addEventListener('pointerdown', e => {
        for (const menu of open()) if (!menu.contains(e.target)) menu.open = false;
    }, true);
    document.addEventListener('click', e => {
        for (const menu of open())
            if (!menu.contains(e.target) || e.target.closest('a, button')) menu.open = false;
    });
    document.addEventListener('keydown', e => {
        if (e.key !== 'Escape') return;
        for (const menu of open()) {
            if (menu.contains(document.activeElement)) menu.querySelector('summary')?.focus();
            menu.open = false;
        }
    });
})();
