// Keep icon ligatures hidden until the font can render them as symbols.
document.fonts.load('400 22px "Material Symbols Outlined"', 'explore').then(fonts => {
    if (fonts.length) document.documentElement.classList.add('material-symbols-ready');
}).catch(() => { });
