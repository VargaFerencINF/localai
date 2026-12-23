import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { repoPath } from './helpers.js';

const css = readFileSync(repoPath('addon', 'ui', 'theme.css'), 'utf8');
const script = readFileSync(repoPath('addon', 'ui', 'theme.js'), 'utf8');

/** name -> [light, dark] for the light-dark() variables of one rule. */
const variables = (block) => Object.fromEntries([...block.matchAll(/--([\w-]+): light-dark\((#\w{6}), (#\w{6})\)/g)].map((m) => [m[1], [m[2], m[3]]]));
const blockOf = (selector) => css.slice(css.indexOf(`${selector} {`)).split('}')[0];

const luminance = (hex) => {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
const contrast = (a, b) => {
  const [x, y] = [luminance(a), luminance(b)].sort((p, q) => q - p);
  return (x + 0.05) / (y + 0.05);
};

const themes = [...script.matchAll(/\['(\w+)', '[^']+'\]/g)].map((m) => m[1]).filter((id) => !['auto', 'light', 'dark'].includes(id));

test('five colour styles, each defined in theme.css', () => {
  assert.equal(themes.length, 5);
  for (const id of themes) assert.ok(css.includes(`[data-theme="${id}"] {`), id);
});

test('texts are readable in every style, light and dark (WCAG AA, 4.5)', () => {
  const status = variables(blockOf(':root'));
  for (const id of themes) {
    const v = { ...status, ...variables(blockOf(`[data-theme="${id}"]`)) };
    const pairs = [['text', 'bg'], ['text', 'surface'], ['text', 'surface-2'], ['text', 'primary-soft'], ['muted', 'bg'], ['muted', 'surface'], ['muted', 'surface-2'], ['muted', 'primary-soft'],
      ['primary', 'surface'], ['primary-text', 'primary'], ...['ok', 'warn', 'error', 'info'].flatMap((s) => [[s, `${s}-soft`], [s, 'surface']])];
    for (const [fg, bg] of pairs) for (const mode of [0, 1]) {
      const ratio = contrast(v[fg][mode], v[bg][mode]);
      assert.ok(ratio >= 4.5, `${id} ${mode ? 'sötét' : 'világos'}: ${fg} / ${bg} = ${ratio.toFixed(2)}`);
    }
    for (const mode of [0, 1]) assert.ok(contrast('#ffffff', v['deep-active'][mode]) >= 4.5, `${id}: menü`);
  }
});

test('the options page loads the shared style before its own', () => {
  const html = readFileSync(repoPath('addon', 'options', 'options.html'), 'utf8');
  assert.ok(html.indexOf('../ui/theme.css') < html.indexOf('options.css"'));
  assert.ok(html.includes('../ui/theme.js'));
});
