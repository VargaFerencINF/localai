'use strict';
// Colour style of the admin UI and the add-on. Loaded in <head> without defer, so the page never flashes in another style.
// The choice is a convenience of this browser (localStorage); without it the default style is used.
(() => {
  const THEMES = [['to', 'Tó'], ['nadas', 'Nádas'], ['alkony', 'Alkony'], ['rezorso', 'Rézorsó'], ['kavics', 'Kavics']];
  const MODES = [['auto', 'Mint a gépen'], ['light', 'Világos'], ['dark', 'Sötét']];
  const root = document.documentElement;

  const read = (key, allowed) => {
    try {
      const value = localStorage.getItem(`efmailagent.${key}`);
      return allowed.some(([id]) => id === value) ? value : allowed[0][0];
    } catch { return allowed[0][0]; }
  };
  const write = (key, value) => { try { localStorage.setItem(`efmailagent.${key}`, value); } catch { /* the choice lasts until the page is closed */ } };

  function apply(theme, mode) {
    root.dataset.theme = theme;
    if (mode === 'auto') delete root.dataset.mode; else root.dataset.mode = mode;
  }

  const make = (tag, props = {}, ...children) => {
    const node = Object.assign(document.createElement(tag), props);
    node.append(...children);
    return node;
  };

  function radio(name, value, checked, onPick) {
    const input = make('input', { type: 'radio', name, value, checked });
    input.addEventListener('change', onPick);
    return input;
  }

  /** The picker: five named samples, each drawn in its own colours, and the light / dark choice. */
  function picker() {
    let theme = read('theme', THEMES);
    let mode = read('mode', MODES);
    const update = () => { apply(theme, mode); write('theme', theme); write('mode', mode); };
    const samples = THEMES.map(([id, label]) => {
      const sample = make('span', { className: 'theme-sample' }, make('i'), make('span', {}, make('i'), make('i'), make('i')));
      sample.dataset.theme = id;
      return make('label', { className: 'theme-option' }, radio('ef-theme', id, id === theme, () => { theme = id; update(); }), sample, make('b', { textContent: label }));
    });
    const modes = MODES.map(([id, label]) => make('label', {}, radio('ef-mode', id, id === mode, () => { mode = id; update(); }), label));
    return make('div', { className: 'theme-picker' },
      make('fieldset', { className: 'theme-options' }, make('legend', { textContent: 'Színstílus' }), ...samples),
      make('fieldset', { className: 'mode-options' }, make('legend', { textContent: 'Világosság' }), ...modes));
  }

  apply(read('theme', THEMES), read('mode', MODES));
  window.EfTheme = { THEMES, picker };
})();
