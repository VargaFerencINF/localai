'use strict';
// EfMailAgent admin UI. Vanilla JS, no dependencies. Every text from the server is inserted with textContent
// (emails, prompts and model answers are untrusted data).

const STATUS_LABELS = { queued: 'sorban', processing: 'feldolgozás alatt', done: 'kész', needs_review: 'ellenőrzendő', failed: 'hiba' };
const ROW_STATUS_LABELS = { ok: 'rendben', ellenorzendo: 'ellenőrzendő' };
const PROVIDERS = { ollama: 'Helyi modell (Ollama)', openai_compatible: 'Helyi modell (OpenAI-kompatibilis)', claude_cli: 'Claude előfizetéssel', claude_api: 'Claude API-kulccsal', mistral_api: 'Mistral (EU)', alibaba_api: 'Alibaba (Qwen)', zai_api: 'Z.AI (GLM)', mock: 'Szimuláció (mock)' };
const CLAUDE_MODELS = [['claude-haiku-5-5', 'gyors, a legolcsóbb'], ['claude-sonnet-5-6', 'erősebb, drágább'], ['claude-opus-5-6', 'a legerősebb, a legdrágább']];
// Suggested models of the paid APIs with USD prices per million tokens (input, output), 2026-12.
const API_MODELS = {
  claude_api: [['claude-haiku-5-5', 0.1, 0.5, 'gyors, a legolcsóbb'], ['claude-sonnet-5-6', 2, 10, 'erősebb, drágább'], ['claude-opus-5-6', 4, 20, 'a legerősebb, a legdrágább']],
  mistral_api: [['mistral-5-nano', 0.1155, 0.33, 'a legolcsóbb'], ['mistral-5-flash', 0.231, 0.66, 'erősebb'], ['mistral-small-2603', 0.165, 0.66, 'régebbi, bevált']],
  zai_api: [['glm-5.3-flash', 0.15, 0.5, 'a jelenlegi kis modell'], ['glm-4.7-flashx', 0.07, 0.4, 'régebbi, olcsóbb'], ['glm-4.7-flash', 0, 0, 'régebbi, ingyenes']],
  alibaba_api: [['qwen3.7-flash', 0.03, 0.13, 'a legolcsóbb'], ['qwen3.8-flash', 0.15, 0.47, 'újabb, erősebb']],
};
const FILE_KINDS = { rule: 'szabály', prompt: 'prompt', skill: 'skill', base: 'rendszerprompt', other: 'egyéb' };

// ---------- helpers ----------

function el(tag, attrs = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs ?? {})) {
    if (value === undefined || value === null || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key.startsWith('on') && typeof value === 'function') node.addEventListener(key.slice(2), value);
    else if (key === 'dataset') Object.assign(node.dataset, value);
    else if (value === true) node.setAttribute(key, '');
    else node.setAttribute(key, String(value));
  }
  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    node.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return node;
}

const $ = (id) => document.getElementById(id);

/** Element.append() would print null as the text "null"; this skips empty children. */
function add(parent, ...children) {
  parent.append(...children.flat().filter((c) => c !== null && c !== undefined && c !== false));
}

class ApiError extends Error {
  constructor(status, body) {
    super(body?.error ?? body?.errors?.join(' ') ?? `HTTP ${status}`);
    this.status = status;
    this.body = body;
  }
}

/** Tells that the program does not answer, so that an old page is not taken for the present state. */
let lastContact = new Date();
let offlineTimer = null;
function connection(ok) {
  if (ok) lastContact = new Date();
  if (ok === (offlineTimer === null)) return;
  $('offline').hidden = ok;
  if (ok) {
    clearInterval(offlineTimer);
    offlineTimer = null;
    return;
  }
  $('offline-text').textContent = `Az itt látható adatok ekkoriak: ${formatDate(lastContact)}. Ha a program leállt, indítsd el újra a Start menüből.`;
  offlineTimer = setInterval(() => api('GET', '/session').catch(() => {}), 5000);
}

/** Every request goes through here: an unreachable program and an expired login look the same everywhere. */
async function send(path, options = {}) {
  const response = await fetch(`/admin/api${path}`, { credentials: 'same-origin', ...options }).catch((error) => {
    if (error.name === 'AbortError') throw error;
    connection(false);
    throw new ApiError(0, { error: 'A program nem érhető el. Lehet, hogy leállt.' });
  });
  connection(true);
  if (response.status === 401 && path !== '/login') {
    showLogin('Lejárt a belépés. Add meg újra a tokent, vagy nyisd meg újra a programot a Start menüből: ez az oldal ott folytatódik, ahol voltál.');
    throw new ApiError(401, { error: 'A munkamenet lejárt, jelentkezz be újra.' });
  }
  return response;
}

async function api(method, path, body, signal) {
  const binary = body instanceof Blob;
  const response = await send(path, {
    method,
    headers: { 'X-EfMailAgent-Admin': '1', ...(body !== undefined ? { 'Content-Type': binary ? 'application/zip' : 'application/json' } : {}) },
    body: body === undefined ? undefined : binary ? body : JSON.stringify(body),
    signal,
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  if (!response.ok) throw new ApiError(response.status, json);
  return json;
}

function toast(message, kind = 'info', ms = 4000) {
  const node = el('div', { class: `toast ${kind}`, role: 'status', text: message });
  (document.querySelector('dialog[open]') ?? document.body).append($('toasts')); // an open dialog covers everything else
  $('toasts').append(node);
  while ($('toasts').children.length > 3) $('toasts').firstChild.remove();
  setTimeout(() => node.remove(), ms);
}

function formatDate(value) {
  if (!value) return '–';
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? String(value) : d.toLocaleString('hu-HU', { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

const seconds = (ms) => `${(ms / 1000).toLocaleString('hu-HU', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} mp`;
const gbText = (value) => `${value.toLocaleString('hu-HU', { maximumFractionDigits: 1 })} GB`;
const providerName = (id) => PROVIDERS[id] ?? id;

/** Redraws a part of the page; the control that had the keyboard focus (data-key) gets it back. */
function keepFocus(root, draw) {
  const key = root.contains(document.activeElement) ? document.activeElement.dataset.key : null;
  draw();
  if (key) root.querySelector(`[data-key="${CSS.escape(key)}"]`)?.focus({ preventScroll: true });
}

function badge(status, labels = STATUS_LABELS) {
  return el('span', { class: `badge ${status}`, text: labels[status] ?? status });
}

function pretty(text) {
  if (text === null || text === undefined) return '';
  try { return JSON.stringify(JSON.parse(text), null, 2); } catch { return String(text); }
}

function cellText(value) {
  if (value === null || value === undefined) return '';
  return typeof value === 'object' ? JSON.stringify(value) : String(value);
}

function messageList(errors = [], warnings = [], ok = null) {
  const list = el('ul', { class: 'messages' });
  for (const e of errors) list.append(el('li', { class: 'error', text: e }));
  for (const w of warnings) list.append(el('li', { class: 'warn', text: w }));
  if (ok) list.append(el('li', { class: 'ok', text: ok }));
  return list;
}

/** Headings for the column names of the CSV; a rule's own columns keep their name. */
const COLUMN_LABELS = {
  partner_nev: 'Partner', partner_kod: 'Partnerkód', cikk_megnevezes: 'Cikk', cikkszam: 'Cikkszám', mennyiseg: 'Mennyiség', mennyisegi_egyseg: 'Egység', egysegar: 'Egységár', penznem: 'Pénznem',
  kert_szallitasi_datum: 'Szállítás', megjegyzes: 'Megjegyzés', bizonyossag: 'Bizonyosság', levelbeli_partnerkod: 'Partnerkód a levélben', levelbeli_cikkszam: 'Cikkszám a levélben',
};

/** As it is in the CSV: nothing is rounded, and only amounts are grouped (a number can also be an order number). */
function shown(value, name) {
  if (typeof value === 'boolean') return value ? 'igen' : 'nem';
  if (typeof value !== 'number') return cellText(value);
  return value.toLocaleString('hu-HU', { maximumFractionDigits: 20, useGrouping: ['mennyiseg', 'egysegar'].includes(name) });
}

/** The rows as an order: what is the same for every row stands above, empty columns are left out. */
function rowsTable(columns, rows) {
  if (!rows?.length) return el('p', { class: 'empty', text: 'Nincs sor.' });
  const names = columns.map((c) => c.name ?? c);
  const isOrder = names.includes('eredeti_szoveg');
  const filled = (n) => rows.some((row) => shown(row.values?.[n]) !== '');
  const partner = ['partner_nev', 'partner_kod'].filter((n) => names.includes(n) && rows.every((row) => shown(row.values?.[n]) === shown(rows[0].values?.[n])));
  // These stand next to the item they belong to instead of in a column of their own.
  const inline = isOrder ? ['eredeti_szoveg', 'levelbeli_cikkszam', 'megjegyzes', 'jeloltek', 'ellenorzes_oka', 'mennyisegi_egyseg', 'penznem'] : [];
  let body = names.filter((n) => filled(n) && !partner.includes(n) && !inline.includes(n));
  if (isOrder) body = ['cikkszam', 'cikk_megnevezes', 'mennyiseg', ...body.filter((n) => !['cikkszam', 'cikk_megnevezes', 'mennyiseg'].includes(n))];
  const cell = (row, n) => {
    const v = row.values ?? {};
    const unit = isOrder ? { mennyiseg: v.mennyisegi_egyseg, egysegar: v.penznem }[n] : null;
    const text = shown(v[n], n);
    return el('td', { dataset: { label: COLUMN_LABELS[n] ?? n }, class: typeof v[n] === 'number' ? 'num nowrap' : n === 'cikkszam' ? 'nowrap' : n === 'cikk_megnevezes' ? 'item' : '' }, text ? `${text}${unit ? ` ${unit}` : ''}` : el('span', { class: 'muted', text: '–' }),
      isOrder && n === 'cikk_megnevezes' && v.eredeti_szoveg && v.eredeti_szoveg !== v[n] ? el('div', { class: 'small muted', text: `„${v.eredeti_szoveg}”` }) : null,
      isOrder && n === 'cikk_megnevezes' && v.megjegyzes ? el('div', { class: 'small', text: `Megjegyzés: ${v.megjegyzes}` }) : null,
      isOrder && n === 'cikkszam' && v.levelbeli_cikkszam && v.levelbeli_cikkszam !== v[n] ? el('div', { class: 'small muted', text: `a levélben: ${v.levelbeli_cikkszam}` }) : null);
  };
  const partnerName = shown(rows[0].values?.partner_nev);
  const partnerCode = shown(rows[0].values?.partner_kod);
  return el('div', { class: 'order' },
    partner.length ? el('p', { class: 'order-partner' }, el('strong', { text: partnerName || 'Ismeretlen partner' }), partnerCode ? ` ${partnerCode}` : null) : null,
    el('div', { class: 'table-wrap' }, el('table', {},
      el('thead', {}, el('tr', {}, ...body.map((n) => el('th', { text: COLUMN_LABELS[n] ?? n })), el('th', { text: 'Állapot' }))),
      el('tbody', {}, rows.map((row) => el('tr', { class: row.status === 'ellenorzendo' ? 'row-review' : '' },
        ...body.map((n) => cell(row, n)),
        el('td', { class: 'row-state', dataset: { label: 'Állapot' } }, badge(row.status, ROW_STATUS_LABELS), row.reasons?.length ? el('div', { class: 'small', text: row.reasons.join(' ') }) : null,
          row.values?.jeloltek ? el('ul', { class: 'candidates' }, String(row.values.jeloltek).split(' | ').map((c) => el('li', { text: c }))) : null)))))));
}

function codeBlock(title, text, open = false) {
  if (text === null || text === undefined || text === '') return null;
  return el('details', { open }, el('summary', { text: title }), el('pre', { class: 'block', text }));
}

// ---------- login ----------

/** After an expired login the page stays in the background as it was, with everything typed into it. */
function showLogin(reason = '') {
  if (!$('login').hidden) return;
  for (const dialog of document.querySelectorAll('dialog[open]')) dialog.close();
  $('app').hidden = true;
  $('login').hidden = false;
  $('login-error').textContent = reason;
  $('login-token').focus();
  // Signing in elsewhere (start link, another tab) continues this page too.
  const look = async () => {
    if ($('login').hidden) { clearInterval(timer); return; }
    const session = await api('GET', '/session').catch(() => null);
    if (session?.authenticated && !$('login').hidden) showApp();
  };
  const timer = setInterval(look, 3000);
}

function forgetPage() {
  leavePage();
  testResult = null;
  llmRun = null;
  hasUnsavedChanges = () => false;
  $('page').textContent = '';
}

function showApp() {
  $('login').hidden = true;
  $('app').hidden = false;
  if (!$('page').childElementCount) route();
  else document.dispatchEvent(new CustomEvent('efm:login'));
}

$('login-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  $('login-error').textContent = '';
  try {
    await api('POST', '/login', { token: $('login-token').value });
    $('login-token').value = '';
    showApp();
  } catch (error) {
    $('login-error').textContent = error.status === 401 ? 'Hibás token.' : error.message;
  }
});

$('style-body').append(window.EfTheme.picker());
$('style').addEventListener('click', () => $('style-dialog').showModal());
$('style-close').addEventListener('click', () => $('style-dialog').close());

$('quit').addEventListener('click', async () => {
  if (!confirmLeave()) return;
  if (!confirm('Kilépsz az EfMailAgentből? A program leáll, és amíg újra el nem indítod, a beérkező levelek nem kerülnek feldolgozásra.')) return;
  try {
    await api('POST', '/quit');
  } catch (error) {
    toast(error.message, 'error', 8000);
    return;
  }
  forgetPage();
  closeDrawer();
  connection(true);
  $('app').hidden = true;
  $('login').hidden = true;
  $('stopped').hidden = false;
});

$('logout').addEventListener('click', async () => {
  if (!confirmLeave()) return;
  await api('POST', '/logout').catch(() => {});
  forgetPage();
  showLogin();
});

// ---------- router ----------

const PAGES = { attekintes: renderOverview, szabalyok: renderRules, tesztkonzol: renderTestConsole, teljesitmeny: renderPerf, beallitasok: renderSettings, naplo: renderLogs };
const UNSAVED = 'A módosítások nincsenek mentve. Biztosan továbblépsz?';
let cleanups = [];
/** Set by a page with an editor; navigation away asks before unsaved changes are lost. */
let hasUnsavedChanges = () => false;

function leavePage() {
  cleanups.forEach((fn) => fn());
  cleanups = [];
}

/** Repeats a refresh while the page is shown; the next one starts only after the last has finished. */
function every(ms, container, refresh) {
  let timer;
  let stopped = false;
  const next = () => {
    timer = setTimeout(async () => {
      if (!$('app').hidden) await refresh().catch(() => {});
      if (!stopped && container.isConnected) next();
    }, ms);
  };
  const stop = () => { stopped = true; clearTimeout(timer); };
  if (container.isConnected) { cleanups.push(stop); next(); }
  return stop;
}

/** Registers a document event listener that is removed when the page is left. */
function onPageEvent(type, handler) {
  document.addEventListener(type, handler);
  cleanups.push(() => document.removeEventListener(type, handler));
}

function confirmLeave() {
  return !hasUnsavedChanges() || confirm(UNSAVED);
}

function route() {
  closeDrawer();
  leavePage();
  hasUnsavedChanges = () => false;
  const [name, ...rest] = (location.hash.replace(/^#\/?/, '').split('?')[0] || 'attekintes').split('/');
  const page = PAGES[name] ? name : 'attekintes';
  for (const link of document.querySelectorAll('.topbar nav a')) {
    link.classList.toggle('active', link.dataset.page === page);
    if (link.dataset.page === page) link.setAttribute('aria-current', 'page'); else link.removeAttribute('aria-current');
  }
  document.querySelector('.topbar nav a.active')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  // A container of its own: what a slow answer draws for a page already left goes nowhere.
  const container = el('div');
  $('page').replaceChildren(container);
  PAGES[page](container, rest.map(decodeURIComponent)).catch((error) => {
    if (error.status === 401) container.remove(); // drawn again after the login
    else container.append(el('div', { class: 'card' }, messageList([error.message]), el('button', { type: 'button', onclick: route }, 'Újra')));
  });
  $('page').focus({ preventScroll: true });
}

/** Number of the present entry in the history, so that a refused step can be undone without losing entries. */
let position = history.state?.position ?? 0;
let undoing = false;
history.replaceState({ position }, '');
window.addEventListener('hashchange', () => {
  if (undoing) { undoing = false; return; }
  const next = history.state?.position ?? position + 1; // a new entry has no number yet
  if (!confirmLeave()) {
    undoing = next !== position;
    if (undoing) history.go(position - next); // back to the page with the edits
    return;
  }
  position = next;
  history.replaceState({ position }, '');
  route();
});
window.addEventListener('beforeunload', (event) => { if (hasUnsavedChanges()) event.preventDefault(); });

// ---------- Áttekintés ----------

async function renderOverview(container, args) {
  const params = new URLSearchParams(location.hash.split('?')[1] ?? '');
  let filter = params.get('allapot') ?? args[0] ?? '';
  let limit = 50;
  let run = 0;
  let drawn = null;
  const setFilter = (value) => {
    filter = value;
    limit = 50;
    history.replaceState(history.state, '', `#/attekintes${value ? `?allapot=${value}` : ''}`);
    refresh().catch(() => {});
  };
  const headline = el('h1', { text: 'Áttekintés' });
  const cards = el('div', { class: 'grid-cards route', 'aria-label': 'A levelek útja a programban' });
  const chips = el('div', { class: 'chips' });
  const table = el('div');
  const banner = el('div');
  container.append(
    el('div', { class: 'page-header overview-header' }, headline, el('button', { type: 'button', onclick: () => refresh().catch(() => {}) }, 'Frissítés')),
    banner,
    cards,
    el('div', { class: 'list-header' }, el('h2', { text: 'Levelek' }), chips),
    table);

  const drawChips = (counts = {}) => {
    chips.textContent = '';
    const total = Object.values(counts).reduce((a, b) => a + b, 0);
    for (const [value, label] of [['', 'Mind'], ['queued', 'Sorban'], ['processing', 'Feldolgozás alatt'], ['done', 'Kész'], ['needs_review', 'Ellenőrzendő'], ['failed', 'Hiba']]) {
      const count = value ? counts[value] ?? 0 : total;
      chips.append(el('button', { type: 'button', class: `chip ${filter === value ? 'active' : ''}`, 'aria-pressed': String(filter === value), dataset: { key: `chip-${value}` }, onclick: () => setFilter(value) }, label, ' ', el('span', { class: 'count', text: `(${count})` })));
    }
  };

  async function refresh() {
    const mine = ++run;
    const [overview, jobs] = await Promise.all([api('GET', '/overview'), api('GET', `/jobs?limit=${limit}${filter ? `&status=${filter}` : ''}`)]);
    if (mine !== run || !container.isConnected) return;
    // Unchanged: nothing is redrawn, so selected text stays selected.
    const state = JSON.stringify([overview, jobs, filter, limit, new Date().getDate()]);
    if (state === drawn) return;
    drawn = state;
    keepFocus(container, () => draw(overview, jobs));
  }

  const resume = async () => {
    try { await api('POST', '/llm/resume'); await refresh(); } catch (error) { toast(error.message, 'error', 8000); }
  };
  const listLink = (status, text) => el('a', { href: `#/attekintes?allapot=${status}`, dataset: { key: `link-${status}` }, onclick: (e) => { e.preventDefault(); setFilter(status); } }, text);

  function draw(overview, jobs) {
    $('version').textContent = `v${overview.version}`;
    banner.textContent = '';
    if (!overview.llm.substitute && (!overview.llm.reachable || noModel(overview.llm))) {
      banner.append(el('div', { class: 'banner warn', id: 'setup-banner' },
        el('div', {}, el('strong', { text: overview.llm.reachable ? 'Nincs kiválasztva AI modell.' : 'Az AI nem érhető el.' }),
          el('p', { text: overview.llm.reachable
            ? 'Add meg a Beállítások oldalon, melyik modellel dolgozzon a program.'
            
            : overview.llm.cloud ? `A beérkező levelek a sorban várnak. ${overview.llm.error ?? ''}` : 'A beérkező levelek a sorban várnak, amíg az AI el nem érhető. Indítsd el az Ollamát / LM Studiót, vagy add meg a helyes címet és modellt a Beállítások oldalon.' })),
        el('a', { class: 'button primary', href: '#/beallitasok', dataset: { key: 'settings' } }, 'Beállítások megnyitása')));
    }
    if (overview.llm.substitute) {
      banner.append(el('div', { class: 'banner warn', id: 'substitute-banner' }, el('div', {}, el('strong', { text: `Most a tartalék dolgozik: ${PROVIDERS[overview.llm.substitute.provider] ?? overview.llm.substitute.provider}.` }), el('p', { text: overview.llm.substitute.reason })),
        el('button', { type: 'button', dataset: { key: 'resume' }, onclick: resume }, 'Vissza a beállítottra')));
    }
    if (overview.outputProblem) {
      banner.append(el('div', { class: 'banner warn', id: 'output-banner' }, el('div', {}, el('strong', { text: 'A CSV mappája nem érhető el, a levelek a sorban várnak.' }), el('p', { text: `${overview.outputProblem} Amint elérhető, a feldolgozás magától folytatódik.` })),
        el('a', { class: 'button', href: '#/beallitasok', dataset: { key: 'output' } }, 'Mappa átállítása')));
    }
    if (overview.llm.pause) {
      const { message, until } = overview.llm.pause;
      banner.append(el('div', { class: 'banner warn', id: 'pause-banner' },
        el('div', {}, el('strong', { text: 'A feldolgozás szünetel, a levelek a sorban várnak.' }),
          el('p', { text: `${message}${until ? ` Automatikus folytatás: ${formatDate(until)}.` : ''}` })),
        el('button', { type: 'button', dataset: { key: 'resume' }, onclick: resume }, 'Folytatás most')));
    }
    if (overview.llm.warning) banner.append(el('div', { class: 'banner warn', id: 'login-banner' }, el('p', { text: overview.llm.warning })));
    headline.textContent = overviewHeadline(overview);
    cards.textContent = '';
    const { substitute } = overview.llm;
    const llmState = substitute ? 'warn' : overview.llm.reachable && !noModel(overview.llm) ? 'ok' : 'error';
    const review = overview.counts.needs_review ?? 0;
    const failed = overview.counts.failed ?? 0;
    const total = Object.values(overview.counts).reduce((a, b) => a + b, 0);
    const queue = station('Várósor', overview.llm.pause || overview.outputProblem ? 'error' : overview.queueLength > 0 ? 'warn' : 'ok', overview.queueLength ? `${overview.queueLength} levél` : 'üres',
      overview.llm.pause || overview.outputProblem ? 'A feldolgozás szünetel.' : overview.llm.outage ? 'A feldolgozás szünetel, amíg az AI nem érhető el.' : overview.queueLength ? 'várakozik vagy fut' : 'Nincs várakozó levél.');
    queue.classList.toggle('busy', overview.queueLength > 0 && (overview.llm.reachable || substitute) && !overview.llm.pause && !overview.llm.outage);
    // In the order a letter passes them.
    cards.append(waterline(),
      station('Thunderbird bővítmény', overview.addon.ok ? 'ok' : 'warn', overview.addon.ok ? 'rendben' : 'telepítendő', addonDetail(overview.addon)),
      station('Szabályok', overview.rules.invalid.length || !overview.rules.enabled ? 'error' : 'ok', `${overview.rules.enabled} bekapcsolva`,
        overview.rules.invalid.length ? `Hibás: ${overview.rules.invalid.join(', ')}` : overview.rules.enabled ? `${overview.rules.valid} érvényes szabály` : 'Így egyetlen levél sem kerül feldolgozásra.'),
      queue,
      station('AI', llmState, substitute ? 'tartalék' : !overview.llm.reachable ? 'nem érhető el' : noModel(overview.llm) ? 'nincs modell' : 'elérhető',
        substitute ? providerName(substitute.provider) : [providerName(overview.llm.provider), overview.llm.model, overview.llm.error].filter(Boolean).join(', ')),
      station('Ellenőrzendő', review + failed > 0 ? 'warn' : 'ok', review ? `${review} levél` : 'nincs',
        review + failed ? el('span', {}, review ? listLink('needs_review', 'Ellenőrzendők megnyitása') : null, review && failed ? el('br') : null, failed ? listLink('failed', `${failed} hibás levél`) : null)
          : total ? 'Minden levél egyértelmű volt.' : 'Még nem volt levél.'));
    drawChips(overview.counts);
    drawJobs(jobs, filter ? overview.counts[filter] ?? 0 : total);
  }

  function drawJobs(jobs, total) {
    table.textContent = '';
    if (!jobs.length) {
      table.append(el('div', { class: 'empty', text: filter ? 'Nincs ilyen állapotú levél.' : 'Még nem érkezett levél. Küldj egyet „Előrendelés” tárggyal a figyelt postafiókba, vagy próbáld ki a Tesztkonzolt.' }));
      return;
    }
    const severalRules = new Set(jobs.map((job) => job.ruleId)).size > 1;
    table.append(el('div', { class: 'table-wrap' }, el('table', { class: 'jobs' },
      el('colgroup', {}, ['c-date', 'c-letter', 'c-rows', 'c-status'].map((c) => el('col', { class: c }))),
      el('thead', {}, el('tr', {}, ...['Érkezett', 'Levél', 'Tételek', 'Állapot'].map((h) => el('th', { class: h === 'Tételek' ? 'num' : '', text: h })))),
      el('tbody', {}, jobs.map((job) => el('tr', { class: `clickable ${job.status}`, dataset: { id: job.id }, onclick: () => openJob(job.id) },
        el('td', { class: 'nowrap', title: formatDate(job.createdAt), text: shortDate(job.createdAt) }),
        el('td', {}, el('button', { type: 'button', class: 'open-letter ellipsis', dataset: { key: `job-${job.id}` }, title: job.subject ?? '', text: job.subject || '(nincs tárgy)' }),
          el('span', { class: 'muted ellipsis', title: job.sender ?? '', text: `${senderName(job.sender)}${severalRules ? `, ${job.ruleId}` : ''}` }), job.error ? el('span', { class: 'small error-line ellipsis', title: job.error, text: job.error }) : null),
        el('td', { class: 'num', text: job.rowCount ?? '–' }),
        el('td', {}, badge(job.status), job.attempts > 1 ? el('div', { class: 'small muted', text: `${job.attempts}. kísérlet` }) : null)))))));
    if (jobs.length < total) {
      table.append(el('div', { class: 'row more' }, el('span', { class: 'muted', text: `${jobs.length} / ${total} levél látszik` }),
        el('button', { type: 'button', dataset: { key: 'more' }, onclick: () => { limit += 100; refresh().catch(() => {}); } }, 'Továbbiak betöltése')));
    }
  }

  // After the job panel closes (possibly after a retry) the list is refreshed at once and the row gets the focus back.
  onPageEvent('efm:drawer-closed', async (event) => {
    await refresh().catch(() => {});
    const active = document.activeElement;
    if (!active || active === document.body || !active.isConnected) table.querySelector(`[data-key="${CSS.escape(`job-${event.detail.id}`)}"]`)?.focus();
  });
  await refresh();
  every(10_000, container, refresh);
}

/** What the operator has to know first, in one sentence. */
const noModel = (llm) => llm.provider !== 'mock' && !llm.model;

function overviewHeadline({ counts, queueLength, llm, rules, outputProblem }) {
  const waiting = (counts.needs_review ?? 0) + (counts.failed ?? 0);
  if (outputProblem || llm.pause || llm.outage) return queueLength ? `A feldolgozás áll, ${queueLength} levél várakozik.` : 'A feldolgozás áll.';
  if (!llm.substitute && !llm.reachable) return queueLength ? `Az AI nem érhető el, ${queueLength} levél várakozik.` : 'Az AI nem érhető el.';
  if (!llm.substitute && noModel(llm)) return 'Nincs kiválasztva AI modell.';
  if (!rules.enabled) return 'Egyetlen szabály sincs bekapcsolva.';
  if (waiting) return `${waiting} levél vár rád.`;
  if (queueLength) return `${queueLength} levél feldolgozása folyik.`;
  return Object.values(counts).some((n) => n > 0) ? 'Minden levél rendben van.' : 'Készen áll, várja az első levelet.';
}

function shortDate(value) {
  const d = new Date(value);
  if (!value || Number.isNaN(d.getTime())) return '–';
  const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(d).setHours(0, 0, 0, 0)) / 86_400_000);
  const time = d.toLocaleTimeString('hu-HU', { hour: '2-digit', minute: '2-digit' });
  if (days === 0) return `ma ${time}`;
  if (days === 1) return `tegnap ${time}`;
  return `${d.toLocaleDateString('hu-HU', { ...(d.getFullYear() !== new Date().getFullYear() ? { year: 'numeric' } : {}), month: 'short', day: 'numeric' })} ${time}`;
}

const senderName = (sender) => (/^\s*"?([^"<]+?)"?\s*</.exec(sender ?? '')?.[1] ?? sender) || 'ismeretlen feladó';

/** The surface of the water behind the stations. */
function waterline() {
  const root = svg('svg', { class: 'waterline', 'aria-hidden': 'true' });
  const pattern = svg('pattern', { id: 'wave', width: 160, height: 14, patternUnits: 'userSpaceOnUse' });
  pattern.append(svg('path', { d: 'M0 8q40-9 80 0t80 0v6H0z' }));
  const defs = svg('defs');
  defs.append(pattern);
  root.append(defs, svg('rect', { width: '100%', height: 14, fill: 'url(#wave)' }));
  return root;
}

/** One stop on the way of a letter: the float stands while all is well, leans when somebody should look, lies when it is stuck. */
function station(label, state, value, detail) {
  const float = svg('svg', { class: 'float', viewBox: '0 0 40 90', 'aria-hidden': 'true' });
  float.append(svg('path', { class: 'line', d: 'M20 0v26' }), svg('path', { class: 'top', d: 'M10 44c0-12 5-20 10-20s10 8 10 20z' }),
    svg('path', { class: 'bottom', d: 'M10 44c0 9 6 17 10 21 4-4 10-12 10-21z' }), svg('path', { class: 'keel', d: 'M20 65v18' }));
  return el('div', { class: `station ${state}` }, float,
    el('div', { class: 'label', text: label }), el('div', { class: 'value' }, value), el('div', { class: 'detail' }, detail));
}

function statCard(label, state, value, detail) {
  return el('div', { class: `stat ${state}` },
    el('div', { class: 'label', text: label }),
    el('div', { class: 'value' }, value),
    el('div', { class: 'detail' }, detail));
}

function addonDetail(addon) {
  if (addon.error) return addon.error;
  const parts = [];
  if (addon.installations?.length) parts.push(addon.installations.map((i) => `Thunderbird ${i.version ?? '?'}${i.entry ? '' : ' (nincs bejegyzés)'}`).join(', '));
  else parts.push('Thunderbird nem található');
  if (addon.installedVersion) parts.push(`bővítmény ${addon.installedVersion}${addon.bundledVersion && addon.bundledVersion !== addon.installedVersion ? `, frissíthető erre: ${addon.bundledVersion}` : ''}`);
  return parts.join(', ');
}

// ---------- job drawer ----------

let drawerJobId = null;
let drawerOpener = null;

function closeDrawer() {
  if ($('drawer').open) $('drawer').close();
}

$('drawer').addEventListener('close', () => {
  document.body.append($('toasts'));
  if (drawerOpener?.isConnected) drawerOpener.focus();
  drawerOpener = null;
  const id = drawerJobId;
  drawerJobId = null;
  if (id) document.dispatchEvent(new CustomEvent('efm:drawer-closed', { detail: { id } }));
});
$('drawer-close').addEventListener('click', closeDrawer);
$('drawer').addEventListener('click', (e) => { if (e.target === $('drawer') && e.clientX < $('drawer').getBoundingClientRect().left) closeDrawer(); }); // the backdrop

async function openJob(id) {
  const body = $('drawer-body');
  body.replaceChildren(el('div', { class: 'row' }, el('span', { class: 'spinner' }), 'Betöltés…'));
  $('drawer-title').textContent = 'Levél';
  if (!$('drawer').open) {
    drawerOpener = document.activeElement;
    $('drawer').showModal();
  }
  drawerJobId = id;
  $('drawer-close').focus();
  let drawn = null;
  // The panel follows the letter until it is finished.
  for (;;) {
    try {
      const job = await api('GET', `/jobs/${encodeURIComponent(id)}`);
      if (drawerJobId !== id) return;
      const state = `${job.status} ${job.attempts} ${job.error}`;
      if (state !== drawn) {
        const hadFocus = body.contains(document.activeElement);
        drawJob(body, job);
        if (hadFocus) $('drawer-close').focus();
        drawn = state;
      }
      if (job.status !== 'queued' && job.status !== 'processing') return;
    } catch (error) {
      if (drawerJobId !== id) return;
      body.replaceChildren(messageList([error.message]), el('button', { type: 'button', onclick: () => openJob(id) }, 'Újra'));
      return;
    }
    await new Promise((resolve) => { setTimeout(resolve, 2000); });
    if (drawerJobId !== id) return;
  }
}

function drawJob(body, job) {
  const { id } = job;
  const waiting = job.status === 'queued' || job.status === 'processing';
  $('drawer-title').textContent = job.subject || '(nincs tárgy)';
  const opened = [...body.querySelectorAll('details[open] > summary')].map((x) => x.textContent);
  body.textContent = '';
  const again = async (query, message) => {
    const buttons = body.querySelectorAll('.row button');
    buttons.forEach((b) => { b.disabled = true; });
    try {
      await api('POST', `/jobs/${encodeURIComponent(id)}/retry${query}`);
      toast(message, 'ok');
      if (drawerJobId === id) await openJob(id);
    } catch (error) {
      buttons.forEach((b) => { b.disabled = false; });
      toast(error.message, 'error', 8000);
    }
  };

  const canRetry = job.status === 'failed' || job.status === 'needs_review';
  const tokens = job.llmModel || job.tokensPerSecond ? `${job.llmModel ?? ''}${job.tokensPerSecond ? `, ${job.tokensPerSecond.toLocaleString('hu-HU')} token/mp` : ''}${job.outputTokens ? `, ${job.promptTokens ?? '?'} + ${job.outputTokens} token` : ''}` : '–';
  add(body,
    el('div', { class: 'row' }, badge(job.status), el('span', { class: 'spacer' }),
      job.exportedAt && !waiting ? el('button', { type: 'button', onclick: () => {
        if (confirm('A levél most látható sorai még egyszer bekerülnek a CSV-be. Az AI nem fut le újra.\n\nCsak akkor csináld, ha a korábbi sorokat már kitörölted a fájlból, különben kétszer lesznek benne. Folytatod?')) again('?writeAgain=true', 'A sorok hamarosan újra kiíródnak.');
      } }, 'Sorok újbóli kiírása') : null,
      canRetry ? el('button', { type: 'button', onclick: () => again('', 'A levél újra sorba került.') }, 'Újrafuttatás') : null),
    job.error ? messageList(job.status === 'failed' ? [job.error] : [], job.status !== 'failed' ? [job.error] : []) : null,
    waiting ? el('p', { class: 'muted', text: job.status === 'queued' ? 'A levél feldolgozásra vár.' : 'Az AI most dolgozik ezen a levélen.' })
      : job.parsedRows?.length ? rowsTable(Object.keys(job.parsedRows[0].values ?? {}), job.parsedRows) : el('p', { class: 'muted', text: 'Ebből a levélből nem lett tétel.' }),
    el('dl', { class: 'meta' }, ...((job.subject ?? '').length > 120 ? meta('Tárgy', job.subject) : []),
      ...(job.originalSender ? [...meta('Eredeti feladó', job.originalSender), ...meta('Továbbította', job.sender)] : meta('Feladó', job.sender)),
      ...meta('Érkezett', formatDate(job.receivedAt)), ...meta('CSV fájl', job.outputFile ?? '–'),
      ...(job.attachmentNames?.length ? meta('Mellékletek', `${job.attachmentNames.join(', ')} (a program csak a levél szövegét olvassa)`) : [])),
    codeBlock('A levél szövege', job.bodyText),
    el('details', {}, el('summary', { text: 'Technikai adatok' }), el('dl', { class: 'meta' },
      ...meta('Azonosító', job.id), ...meta('Szabály', job.ruleId), ...meta('Forrás', job.source === 'manual' ? 'kézi beküldés' : 'automatikus'),
      ...meta('Címzett', job.recipients), ...meta('Message-ID', job.messageId), ...meta('Postafiók, mappa', [job.account, job.folder].filter(Boolean).join(', ')),
      ...meta('Sorba került', formatDate(job.createdAt)), ...meta('Befejeződött', formatDate(job.finishedAt)),
      ...meta('Kísérletek', job.attempts), ...meta('Feldolgozási idő', job.durationMs ? seconds(job.durationMs) : '–'), ...meta('AI modell', tokens),
      ...(job.provider ? meta('Szolgáltató', `${PROVIDERS[job.provider] ?? job.provider}${job.costUsd ? `, becsült költség: ${job.costUsd.toLocaleString('hu-HU', { maximumFractionDigits: 5 })} USD` : ''}`) : []))),
    codeBlock('Nyers AI válasz', pretty(job.rawResponse), !job.parsedRows?.length),
    codeBlock('Javító hívás válasza', pretty(job.repairResponse)),
    codeBlock('Összeállított prompt: rendszer', job.promptSystem),
    codeBlock('Összeállított prompt: felhasználói üzenet', job.promptUser));
  for (const details of body.querySelectorAll('details')) if (opened.includes(details.querySelector('summary').textContent)) details.open = true;
}

function meta(label, value) {
  return [el('dt', { text: label }), el('dd', { text: value === null || value === undefined || value === '' ? '–' : String(value) })];
}

// ---------- Szabályok ----------

async function renderRules(container, args) {
  let rules = await api('GET', '/rules');
  if (!container.isConnected) return;
  let drawHead = () => {};
  // Saving a file and switching a rule both write rule.yaml, so they run one after the other.
  let turn = Promise.resolve();
  const inTurn = (fn) => { turn = turn.then(fn, fn); return turn; };
  let openYaml = null; // { folder, textarea } while a rule.yaml is open

  /** The switch in the list changes rule.yaml: the open text has to follow, or its next save would undo it. */
  function followSwitch(folder, on) {
    if (selected === folder && !openYaml && (currentFile ?? 'rule.yaml') === 'rule.yaml') { drawEditor(); return; } // still loading the old text
    if (openYaml?.folder !== folder) return;
    if (!dirty) { drawEditor(); return; }
    const { textarea } = openYaml;
    const [start, end] = [textarea.selectionStart, textarea.selectionEnd];
    const line = /^enabled[ \t]*:[^#\n]*/m;
    textarea.value = line.test(textarea.value) ? textarea.value.replace(line, (old) => `enabled: ${on}${/[ \t]*$/.exec(old)[0]}`) : `enabled: ${on}\n${textarea.value}`;
    textarea.setSelectionRange(start, end);
  }

  let editorRun = 0;
  let selected = args[0] ?? rules.find((r) => !r.isBase)?.folder ?? rules[0]?.folder;
  let currentFile = null;
  let dirty = false;
  hasUnsavedChanges = () => dirty;

  const list = el('div', { class: 'rule-list' });
  const editor = el('div', { class: 'card' });
  container.append(
    el('div', { class: 'page-header' },
      el('div', {}, el('h1', { text: 'Szabályok' }), el('p', { class: 'muted', text: 'A mentés azonnal érvényes (a szolgáltatás újratölti a szabályokat); minden mentés előtt .bak másolat készül.' })),
      el('button', { type: 'button', class: 'primary', onclick: () => newRuleDialog() }, 'Új szabály')),
    el('div', { class: 'split' }, list, editor),
    promptPackageCard(() => dirty, async () => { dirty = false; currentFile = null; rules = await api('GET', '/rules'); if (!rules.some((r) => r.folder === selected)) selected = rules.find((r) => !r.isBase)?.folder ?? rules[0]?.folder; drawList(); await drawEditor(); }));

  const drawList = () => keepFocus(list, fillList);

  function fillList() {
    list.textContent = '';
    for (const rule of rules) {
      const toggle = rule.isBase || !rule.valid ? null : el('label', { class: 'switch', title: rule.enabled ? 'Kikapcsolás' : 'Bekapcsolás', onclick: (e) => e.stopPropagation() },
        el('input', { type: 'checkbox', checked: rule.enabled, 'aria-label': `${rule.name ?? rule.folder} bekapcsolva`, dataset: { key: `on-${rule.folder}` }, onchange: (e) => { const wanted = e.target.checked; inTurn(async () => {
          try {
            const result = await api('POST', `/rules/${encodeURIComponent(rule.folder)}/enabled`, { enabled: wanted });
            toast(wanted ? `Bekapcsolva: ${rule.name}` : `Kikapcsolva: ${rule.name}`, 'ok');
            if (result.warnings?.length) toast(result.warnings.join(' '), 'warn');
            followSwitch(rule.folder, wanted);
          } catch (error) {
            e.target.checked = !e.target.checked;
            toast(error.message, 'error', 8000);
          }
          await reload().catch(() => {});
        }); } }));
      const state = rule.isBase ? null : !rule.valid ? badge('invalid', { invalid: 'hibás' }) : !rule.enabled ? badge('disabled', { disabled: 'kikapcsolva' }) : null;
      list.append(el('div', { class: `rule-item ${rule.folder === selected ? 'active' : ''}`, onclick: () => select(rule.folder) },
        el('div', { class: 'title' }, el('button', { type: 'button', class: 'open-rule', 'aria-current': rule.folder === selected ? 'true' : null, dataset: { key: `rule-${rule.folder}` }, title: rule.name ?? rule.folder, text: rule.name ?? rule.folder }),
          el('span', { class: 'small muted', text: rule.isBase ? 'minden szabály elé kerül' : `${rule.folder}${rule.priority !== null ? `, prioritás ${rule.priority}` : ''} ` }), state),
        toggle));
    }
  }

  async function reload() {
    rules = await api('GET', '/rules');
    drawList();
    drawHead();
  }

  function select(folder) {
    if (dirty && !confirm(UNSAVED)) return;
    selected = folder;
    currentFile = null;
    dirty = false;
    history.replaceState(history.state, '', `#/szabalyok/${encodeURIComponent(folder)}`);
    drawList();
    drawEditor();
  }

  async function drawEditor() {
    const mine = ++editorRun;
    drawHead = () => {};
    openYaml = null;
    editor.textContent = '';
    const rule = rules.find((r) => r.folder === selected);
    if (!rule) {
      editor.append(el('p', { class: 'empty', text: 'Válassz egy szabályt.' }));
      return;
    }
    currentFile ??= rule.files[0]?.path ?? (rule.isBase ? 'system.md' : 'rule.yaml');

    const file = currentFile;
    const tabs = el('div', { class: 'tabs' }, rule.files.map((f) => el('button', { type: 'button', class: `tab ${f.path === currentFile ? 'active' : ''}`, 'aria-current': f.path === currentFile ? 'true' : null, onclick: () => {
      if (dirty && !confirm(UNSAVED)) return;
      currentFile = f.path;
      dirty = false;
      drawEditor();
    } }, f.path, el('span', { class: 'kind', text: FILE_KINDS[f.kind] ?? '' }))));

    const textarea = el('textarea', { class: 'code', spellcheck: 'false', 'aria-label': currentFile });
    const status = el('div', { role: 'status' });
    const fileInfo = rule.files.find((f) => f.path === currentFile);
    let failed = null;
    try {
      textarea.value = (await api('GET', `/rules/${encodeURIComponent(rule.folder)}/file?path=${encodeURIComponent(currentFile)}`)).content;
    } catch (error) {
      if (error.status === 404) status.append(messageList([], ['A fájl még nem létezik; mentéskor létrejön.']));
      else failed = error;
    }
    if (mine !== editorRun || !container.isConnected) return;
    if (failed) {
      // No empty field here: saving it would wipe the file.
      add(editor, el('h2', { text: rule.name ?? rule.folder }), tabs, messageList([`A fájl nem tölthető be. ${failed.message}`]), el('button', { type: 'button', onclick: () => drawEditor() }, 'Újra'));
      if (failed.status === 401) document.addEventListener('efm:login', () => { if (mine === editorRun && container.isConnected) drawEditor(); }, { once: true });
      return;
    }
    if (file === 'rule.yaml') openYaml = { folder: rule.folder, textarea };
    textarea.addEventListener('input', () => { dirty = true; });
    let leaving = false;
    textarea.addEventListener('focus', () => { leaving = false; });
    textarea.addEventListener('keydown', (e) => {
      // Tab indents; Shift+Tab, or Esc and then Tab, leaves the field.
      if (e.key === 'Escape') { leaving = true; return; }
      if (e.key === 'Tab' && !e.shiftKey && !leaving) {
        e.preventDefault();
        const start = textarea.selectionStart;
        textarea.setRangeText('  ', start, textarea.selectionEnd, 'end');
        dirty = true;
      }
      if ((e.ctrlKey || e.metaKey) && e.key === 's') { e.preventDefault(); save(); }
    });

    const save = () => inTurn(saveNow);
    async function saveNow() {
      if (mine !== editorRun) return; // drawn again meanwhile, nothing was typed
      status.textContent = '';
      const content = textarea.value;
      try {
        const result = await api('PUT', `/rules/${encodeURIComponent(rule.folder)}/file?path=${encodeURIComponent(file)}`, { content });
        if (mine === editorRun) dirty = textarea.value !== content; // typed on while it was being saved
        status.append(messageList(result.errors, result.warnings, 'Mentve. A szabályok újratöltve.'));
      } catch (error) {
        status.append(messageList(error.body?.errors ?? [error.message], error.body?.warnings ?? []));
        status.prepend(el('p', { class: 'error-text', text: error.status === 422 ? 'Nem mentettem: a szabály hibás lenne.' : 'Nem mentettem.' }));
        return;
      }
      await reload().catch((error) => toast(error.message, 'error', 8000));
    }

    const head = el('div');
    drawHead = () => {
      const now = rules.find((x) => x.folder === rule.folder) ?? rule;
      head.textContent = '';
      add(head, el('div', { class: 'row' }, el('h2', { text: now.name ?? now.folder }), el('span', { class: 'spacer' }),
        now.isBase ? null : now.valid ? badge(now.enabled ? 'valid' : 'disabled', { valid: 'érvényes', disabled: 'kikapcsolva' }) : badge('invalid', { invalid: 'hibás' })),
      now.errors?.length || now.warnings?.length ? messageList(now.errors, now.warnings) : null);
    };
    drawHead();
    const actions = el('div', { class: 'row' },
      el('button', { type: 'button', class: 'primary', onclick: save }, 'Mentés'),
      rule.isBase ? null : el('button', { type: 'button', onclick: () => { location.hash = `#/tesztkonzol/${encodeURIComponent(rules.find((x) => x.folder === rule.folder)?.id ?? rule.folder)}`; } }, 'Tesztelés a Tesztkonzolban'),
      el('span', { class: 'spacer' }),
      rule.isBase ? null : el('button', { type: 'button', onclick: () => addSkillDialog(rule) }, '+ Skill fájl'),
      fileInfo?.kind === 'skill' ? el('button', { type: 'button', class: 'danger', onclick: async () => {
        if (!confirm(`Törlöd a(z) ${currentFile} skill fájlt? (a tartalma .bak fájlba kerül)`)) return;
        try {
          await api('DELETE', `/rules/${encodeURIComponent(rule.folder)}/file?path=${encodeURIComponent(currentFile)}`);
          toast('Skill törölve.', 'ok');
          currentFile = null;
          dirty = false;
          await reload();
          drawEditor();
        } catch (error) {
          toast(error.message, 'error', 8000);
        }
      } }, 'Skill törlése') : null,
      rule.isBase || !rule.valid ? null : el('button', { type: 'button', onclick: () => newRuleDialog(rule) }, 'Másolat készítése'));

    add(editor,
      head, tabs, textarea, status, actions, el('p', { class: 'muted small', text: 'Mentés: Ctrl+S. Billentyűzettel kilépés a szövegből: Shift+Tab, vagy Esc, majd Tab.' }));
  }

  async function addSkillDialog(rule) {
    if (dirty && !confirm(UNSAVED)) return;
    const name = prompt('Az új skill fájl neve (pl. cikklista.md):', 'uj-skill.md');
    if (!name) return;
    try {
      const result = await api('POST', `/rules/${encodeURIComponent(rule.folder)}/skills`, { fileName: name.trim(), content: `Ide írd a(z) ${name.trim()} tartalmát (pl. egy lista: név;kód soronként).\n` });
      toast('Skill hozzáadva a szabályhoz.', 'ok');
      currentFile = result.path;
      dirty = false;
      await reload();
      drawEditor();
    } catch (error) {
      toast(error.body?.errors?.join(' ') ?? error.message, 'error', 8000);
    }
  }

  async function newRuleDialog(copyFrom) {
    if (dirty && !confirm(UNSAVED)) return;
    const id = prompt(copyFrom ? `Az új szabály azonosítója (a(z) "${copyFrom.name}" másolata):` : 'Az új szabály azonosítója (kisbetű, szám, -, _; pl. arajanlat):', copyFrom ? `${copyFrom.folder}-masolat` : '');
    if (!id) return;
    const name = prompt('Az új szabály neve (magyarul, pl. Árajánlatkérés feldolgozás):', copyFrom ? `${copyFrom.name} (másolat)` : '');
    if (!name) return;
    try {
      await api('POST', '/rules', { id: id.trim(), name: name.trim(), copyFrom: copyFrom?.folder ?? null });
      toast('A szabály létrejött (kikapcsolva). Írd meg a promptot, teszteld, majd kapcsold be.', 'ok', 7000);
      rules = await api('GET', '/rules');
      dirty = false;
      select(id.trim());
    } catch (error) {
      toast(error.body?.errors?.join(' ') ?? error.message, 'error', 8000);
    }
  }

  drawList();
  await drawEditor();
}

const PACKAGE_CHANGES = { uj: 'új', modosult: 'módosult', torolve: 'törlődik' };

/** Saves, loads and restores the prompt package (everything the AI gets besides the letter). */
function promptPackageCard(isDirty, onChanged) {
  const result = el('div', { 'aria-live': 'polite' });
  const file = el('input', { type: 'file', accept: '.zip', class: 'visually-hidden', id: 'package-file', 'aria-label': 'Promptcsomag kiválasztása', tabindex: -1, onchange: () => { if (file.files[0]) preview(file.files[0]); file.value = ''; } });

  const guard = (fn) => async () => {
    if (isDirty() && !window.confirm('A szerkesztőben nem mentett módosítás van, ez elveszne. Folytatod?')) return;
    try { await fn(); } catch (error) { toast(error.message, 'error', 8000); }
  };
  const changeList = (changes) => changes.length
    ? el('ul', {}, changes.map((c) => el('li', {}, `${PACKAGE_CHANGES[c.kind] ?? c.kind}: `, el('code', { text: c.path }))))
    : el('p', { class: 'muted', text: 'A csomag megegyezik a jelenlegi állapottal.' });
  const show = (...nodes) => { result.textContent = ''; add(result, ...nodes); };

  async function download() {
    const response = await send('/prompt-package');
    if (!response.ok) throw new ApiError(response.status, null);
    const url = URL.createObjectURL(await response.blob());
    const name = /filename="?([^";]+)/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'efmailagent-prompt.zip';
    const link = el('a', { href: url, download: name });
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
    toast('Promptcsomag mentve.', 'ok');
  }

  /** picked: a package file, or null for the rule that comes with the program. */
  async function preview(picked) {
    const path = picked ? '/prompt-package' : '/prompt-package/built-in';
    try {
      const check = await api('POST', path, picked ?? undefined);
      show(el('h3', { text: check.valid ? `Betöltés előtt: ${picked?.name ?? 'gyári szabály'}` : 'Ez a csomag nem tölthető be' }),
        check.note && check.valid ? el('p', { text: check.note }) : null,
        check.errors.length || check.warnings.length ? messageList(check.errors, check.warnings) : null,
        check.valid ? changeList(check.changes) : null,
        el('div', { class: 'row' },
          check.valid && check.changes.length ? el('button', { type: 'button', class: 'primary', onclick: guard(async () => {
            const done = await api('POST', `${path}?apply=true`, picked ?? undefined);
            await finished(done, picked ? 'A promptcsomag betöltve, azonnal érvényes.' : 'A gyári szabály betöltve, azonnal érvényes.');
          }) }, 'Betöltés most') : null,
          el('button', { type: 'button', onclick: () => show() }, 'Mégse')));
    } catch (error) {
      toast(error.message, 'error', 8000);
    }
  }

  async function finished(done, message) {
    if (!done.applied && done.errors.length) { show(messageList(done.errors, done.warnings)); return; }
    show();
    toast(done.applied ? message : 'Nem volt mit cserélni, az állapot megegyezik.', 'ok', 6000);
    await onChanged();
  }

  async function backups() {
    const list = await api('GET', '/prompt-package/backups');
    show(el('h3', { text: 'Korábbi állapotok' }),
      list.length ? el('p', { class: 'muted small', text: 'Minden betöltés és visszaállítás előtt automatikus mentés készül. A visszaállítás minden szabályt a mentett állapotra cserél.' }) : el('p', { class: 'muted', text: 'Még nincs mentés. Az első betöltés előtt készül automatikusan.' }),
      list.length ? el('ul', { class: 'plain' }, list.map((b) => el('li', { class: 'row' }, el('span', { text: formatDate(b.createdAt) }),
        el('button', { type: 'button', 'aria-label': `Visszaállítás: ${formatDate(b.createdAt)}`, onclick: guard(async () => {
          if (!window.confirm(`Visszaállítod a ${formatDate(b.createdAt)} időpontban mentett promptot?`)) return;
          await finished(await api('POST', `/prompt-package/backups/${encodeURIComponent(b.name)}/restore`), 'A korábbi prompt visszaállítva.');
        }) }, 'Visszaállítás')))) : null,
      el('button', { type: 'button', onclick: () => show() }, 'Bezárás'));
  }

  return el('div', { class: 'card', id: 'prompt-package' },
    el('div', { class: 'row' },
      el('div', {}, el('h2', { text: 'Promptcsomag' }), el('div', { class: 'muted', text: 'Egy .zip fájl mindennel, amit a levél mellett az AI megkap: rendszerprompt, szabályok, skillek.' })),
      el('span', { class: 'spacer' }),
      el('button', { type: 'button', onclick: () => download().catch((e) => toast(e.message, 'error', 8000)) }, 'Mentés fájlba'),
      el('button', { type: 'button', onclick: () => file.click() }, 'Betöltés fájlból'),
      el('button', { type: 'button', onclick: () => preview(null) }, 'Gyári szabály betöltése'),
      el('button', { type: 'button', onclick: () => backups().catch((e) => toast(e.message, 'error', 8000)) }, 'Korábbi állapotok')),
    file, result);
}

// ---------- Tesztkonzol ----------

const testLetter = {};
/** Results outlive the page: a test can take minutes, and on a paid provider running it again costs again. */
let testResult = null;
let llmRun = null;

async function renderTestConsole(container, args) {
  const [rules, samples] = await Promise.all([api('GET', '/rules'), api('GET', '/samples').catch(() => [])]);
  if (!container.isConnected) return;
  const usable = rules.filter((r) => !r.isBase && r.valid);
  const ruleSelect = el('select', { id: 'test-rule' }, usable.map((r) => el('option', { value: r.id, text: `${r.name} (${r.id})${r.enabled ? '' : ' – kikapcsolva'}` })));
  const wantedRule = [args[0], testLetter.rule].find((id) => usable.some((x) => x.id === id));
  if (wantedRule) ruleSelect.value = wantedRule;
  cleanups.push(() => { testLetter.rule = ruleSelect.value; });
  const sampleSelect = el('select', { id: 'test-sample' }, el('option', { value: '', text: '– minta e-mail betöltése –' }), samples.map((s, i) => el('option', { value: i, text: `${s.file}, ${s.subject}` })));
  const subject = el('input', { id: 'test-subject', type: 'text', placeholder: 'pl. Fwd: Előrendelés tavaszra' });
  const from = el('input', { id: 'test-from', type: 'text', placeholder: 'Név <cim@example.hu>' });
  const body = el('textarea', { id: 'test-body', class: 'body', placeholder: 'Másold ide az e-mail szövegét…' });
  const run = el('button', { type: 'button', class: 'primary', id: 'test-run', disabled: testResult?.dataset.running === '1' }, 'Futtatás');
  const result = testResult ??= el('div', { class: 'stack' }, el('div', { class: 'card empty', text: 'Válassz szabályt, tölts be egy minta e-mailt vagy másolj be egyet, majd kattints a Futtatás gombra. Semmi nem kerül a sorba és a CSV-be.' }));

  sampleSelect.addEventListener('change', () => {
    const sample = sampleSelect.value === '' ? null : samples[Number(sampleSelect.value)];
    if (!sample) return;
    subject.value = sample.subject ?? '';
    from.value = sample.from ?? '';
    body.value = sample.body ?? '';
  });

  // Going to the rule and back is the normal way to work here: the letter stays.
  for (const field of [subject, from, body]) {
    field.value = testLetter[field.id] ?? '';
    cleanups.push(() => { testLetter[field.id] = field.value; });
  }

  container.append(
    el('div', { class: 'page-header' }, el('div', {}, el('h1', { text: 'Tesztkonzol' }),
      el('p', { class: 'muted', text: 'A szabály lefuttatása egy e-mailen az AI-val, mentett prompttal. A várósort és a CSV-t nem érinti.' }))),
    el('div', { class: 'split-test' },
      el('div', { class: 'card' },
        el('label', { class: 'field' }, el('span', { text: 'Szabály' }), ruleSelect),
        el('label', { class: 'field' }, el('span', { text: 'Minta e-mail' }), sampleSelect),
        el('label', { class: 'field' }, el('span', { text: 'Tárgy' }), subject),
        el('label', { class: 'field' }, el('span', { text: 'Feladó (továbbító)' }), from),
        el('label', { class: 'field' }, el('span', { text: 'E-mail szövege' }), body),
        el('div', { class: 'row' }, run, el('span', { class: 'muted small', text: 'Ctrl+Enter' }))),
      result));

  body.addEventListener('keydown', (e) => { if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') run.click(); });

  run.addEventListener('click', async () => {
    if (!ruleSelect.value) { toast('Nincs érvényes szabály.', 'warn'); return; }
    run.disabled = true;
    result.dataset.running = '1';
    const started = Date.now();
    const timer = el('span', { text: '0 mp' });
    result.textContent = '';
    result.append(el('div', { class: 'card row' }, el('span', { class: 'spinner' }), 'Az AI dolgozik… ', timer));
    const tick = setInterval(() => { timer.textContent = `${Math.round((Date.now() - started) / 1000)} mp`; }, 500);
    try {
      const r = await api('POST', '/test', { ruleId: ruleSelect.value, subject: subject.value, from: from.value, body: body.value });
      result.textContent = '';
      drawResult(r);
    } catch (error) {
      result.textContent = '';
      result.append(el('div', { class: 'card' }, messageList([error.message])));
    } finally {
      clearInterval(tick);
      delete result.dataset.running;
      if ($('test-run')) $('test-run').disabled = false;
    }
  });

  function drawResult(r) {
    const summary = `${providerName(r.provider)}${r.model ? `, ${r.model}` : ''}, ${seconds(r.durationMs)}`;
    if (!r.ok) {
      result.append(el('div', { class: 'card' }, el('h2', { text: 'Az AI nem válaszolt' }), messageList([r.transportError]),
        el('p', { class: 'muted', text: summary })));
      return;
    }
    const verdict = r.valid
      ? messageList([], r.status === 'needs_review' ? ['Érvényes válasz, de van ellenőrzendő sor (vagy nincs egy sor sem).'] : [], r.status === 'done' ? 'Érvényes válasz, minden sor rendben.' : null)
      : messageList(['A válasz a javító hívás után sem felel meg a sémának (a feladat „hiba” lenne):', ...r.finalErrors]);
    result.append(
      el('div', { class: 'card' },
        el('div', { class: 'row' }, el('h2', { text: 'Eredmény' }), el('span', { class: 'spacer' }), badge(r.status),
          el('span', { class: 'muted small', text: `${summary}${r.repairResponse ? ', javító hívással' : ''}` })),
        verdict,
        el('p', { class: 'muted small', text: `Eredeti feladó: ${r.originalSender ?? 'nem azonosítható'}${r.bodyTruncated ? ', a levél törzse le lett vágva' : ''}` }),
        r.valid ? rowsTable(r.columns, r.rows) : null),
      el('div', {},
        codeBlock('Nyers AI válasz', pretty(r.rawResponse), !r.valid),
        r.firstErrors?.length && r.repairResponse ? el('details', {}, el('summary', { text: 'Az első válasz hibái (ezek mentek a javító hívásba)' }), messageList(r.firstErrors)) : null,
        codeBlock('Javító hívás válasza', pretty(r.repairResponse)),
        codeBlock('Összeállított prompt: rendszer', r.prompt.system),
        codeBlock('Összeállított prompt: felhasználói üzenet', r.prompt.user)));
  }
}

// ---------- Beállítások ----------

/** The server names a setting as in appsettings.json; here it is called as on the page. */
const SETTING_LABELS = { Port: 'Port', TimeoutSeconds: 'Időkorlát', Temperature: 'Temperature', NumCtx: 'Kontextus', BaseUrl: 'Szerver címe', Model: 'Modell', MaxOutputTokens: 'Leghosszabb válasz',
  MonthlyBudgetUsd: 'Havi költségplafon', Prices: 'Bemenet és kimenet ára', Delimiter: 'Elválasztó', DecimalSeparator: 'Tizedesjel', Encoding: 'Kódolás', LockRetrySeconds: 'Zárolt fájl: várakozás',
  MockDir: 'Mock válaszok mappája', MockDelayMs: 'Mock késleltetés', Output: 'Kimeneti mappa' };
const PROVIDER_SECTIONS = { ClaudeCli: 'claude_cli', ClaudeApi: 'claude_api', MistralApi: 'mistral_api', AlibabaApi: 'alibaba_api', ZaiApi: 'zai_api' };
const settingsError = (text) => text.replace(/\bLlm\.(ClaudeCli|ClaudeApi|MistralApi|AlibabaApi|ZaiApi)\.(?=\w)/g, (all, section) => `${PROVIDERS[PROVIDER_SECTIONS[section]]}: Llm.`).replace(/\b(?:Server|Llm|Csv|Paths)(?:\.\w+)?\.(\w+)\b/g, (all, name) => (SETTING_LABELS[name] ? `„${SETTING_LABELS[name]}”` : all))
  .replace(/'(\w+)' szolgáltatónál/g, (all, id) => (PROVIDERS[id] ? `„${PROVIDERS[id]}” szolgáltatónál` : all));


async function renderSettings(container) {
  const [s, rules] = await Promise.all([api('GET', '/settings'), api('GET', '/rules')]);
  if (!container.isConnected) return;
  let dirty = false;
  hasUnsavedChanges = () => dirty || fileNames.isDirty() || Object.values(apis).some((a) => a.keyTyped());
  const field = (label, input, hint) => el('label', { class: 'field' }, el('span', {}, label, hint ? el('span', { class: 'hint', text: ` – ${hint}` }) : null), input);
  const input = (id, value, attrs = {}) => el('input', { id, value: value ?? '', ...attrs });

  const provider = el('select', { id: 'set-provider' },
    el('option', { value: 'ollama', text: 'Ollama' }), el('option', { value: 'openai_compatible', text: 'OpenAI-kompatibilis (LM Studio, llama.cpp)' }), el('option', { value: 'mock', text: 'Mock (fejlesztői szimuláció)' }));
  provider.value = s.llm.provider.startsWith('claude_') || s.llm.provider in API_MODELS ? s.llm.localProvider : s.llm.provider;
  const baseUrl = input('set-baseurl', s.llm.baseUrl, { type: 'url' });
  const model = input('set-model', s.llm.model, { list: 'model-list', placeholder: 'pl. qwen3.5:9b' });
  const modelList = el('datalist', { id: 'model-list' });
  const temperature = input('set-temperature', s.llm.temperature, { type: 'number', min: 0, max: 2, step: 0.1 });
  const timeout = input('set-timeout', s.llm.timeoutSeconds, { type: 'number', min: 1, max: 3600 });
  const numCtx = input('set-numctx', s.llm.numCtx, { type: 'number', min: 0, step: 1024 });
  const think = el('input', { id: 'set-think', type: 'checkbox', checked: s.llm.think });
  const mockDir = input('set-mockdir', s.llm.mockDir);
  const mockDelay = input('set-mockdelay', s.llm.mockDelayMs, { type: 'number', min: 0 });
  const mockFields = el('div', { class: 'form-grid' }, field('Mock válaszok mappája', mockDir), field('Mock késleltetés (ms)', mockDelay));
  const delimiter = el('select', { id: 'set-delimiter' }, el('option', { value: ';', text: '; (pontosvessző)' }), el('option', { value: ',', text: ', (vessző)' }), el('option', { value: '\t', text: 'tabulátor' }));
  delimiter.value = s.csv.delimiter;
  const decimal = el('select', { id: 'set-decimal' }, el('option', { value: ',', text: ', (vessző)' }), el('option', { value: '.', text: '. (pont)' }));
  decimal.value = s.csv.decimalSeparator;
  const encoding = el('select', { id: 'set-encoding' }, el('option', { value: 'utf-8-bom', text: 'UTF-8 BOM-mal (Excel)' }), el('option', { value: 'utf-8', text: 'UTF-8 BOM nélkül' }));
  encoding.value = s.csv.encoding;
  const lockRetry = input('set-lockretry', s.csv.lockRetrySeconds, { type: 'number', min: 0 });
  const output = input('set-output', s.outputFolder);
  const port = input('set-port', s.port, { type: 'number', min: 1, max: 65535 });
  const llmStatus = llmRun?.status ?? el('div');
  const saveStatus = el('div', { role: 'status' });

  const updateMock = () => { mockFields.hidden = provider.value !== 'mock'; baseUrl.disabled = provider.value === 'mock'; };
  provider.addEventListener('change', updateMock);
  updateMock();

  // ---- the chosen way of working: local model, Claude subscription, Claude API ----
  const cliPath = input('set-cli-path', s.llm.claudeCli.path, { placeholder: 'üresen: a program megkeresi' });
  const cliModel = input('set-cli-model', s.llm.claudeCli.model, { list: 'claude-models' });
  const cliExtra = el('input', { id: 'set-cli-extra', type: 'checkbox', checked: s.llm.claudeCli.allowExtraUsage });
  const claudeModels = el('datalist', { id: 'claude-models' }, CLAUDE_MODELS.map(([id, text]) => el('option', { value: id, text })));
  /** Key, model, prices and limit of one paid API. Ids start with "set-<prefix>-". */
  function paidApi(providerId, prefix, stored, { keyLabel, placeholder, address, notes = [] }) {
    const id = (name) => `set-${prefix}-${name}`;
    const models = API_MODELS[providerId];
    const list = el('datalist', { id: `${prefix}-models` }, models.map(([name, , , text]) => el('option', { value: name, text })));
    const modelInput = input(id('model'), stored.model, { list: list.id });
    const url = address ? input(id('url'), stored.baseUrl, { type: 'url' }) : null;
    const budget = input(id('budget'), stored.monthlyBudgetUsd, { type: 'number', min: 0, step: 0.01 });
    const inputPrice = input(id('input'), stored.inputPrice, { type: 'number', min: 0, step: 0.01 });
    const outputPrice = input(id('output'), stored.outputPrice, { type: 'number', min: 0, step: 0.01 });
    const max = input(id('max'), stored.maxOutputTokens, { type: 'number', min: 1000, max: 128000, step: 1000 });
    // The price belongs to the model: known ones are filled in, others have to be looked up.
    modelInput.addEventListener('change', () => {
      const name = modelInput.value.trim();
      const known = name === stored.model ? [name, stored.inputPrice, stored.outputPrice] : models.find(([m]) => m === name);
      inputPrice.value = known?.[1] ?? '';
      outputPrice.value = known?.[2] ?? '';
    });

    const keyState = el('p', { class: 'key-state' });
    const keyInput = el('input', { id: id('key'), type: 'password', placeholder, autocomplete: 'off', spellcheck: false });
    const keyMessage = el('div');
    async function saveKey(remove) {
      keyMessage.textContent = '';
      try {
        if (remove) { if (!confirm('Törlöd a tárolt API-kulcsot?')) return false; await api('DELETE', `/llm/keys/${providerId}`); } else await api('PUT', `/llm/keys/${providerId}`, { key: keyInput.value });
        keyInput.value = '';
        toast(remove ? 'A kulcs törölve.' : 'A kulcs titkosítva tárolva.', 'ok');
        await drawStatus().catch(() => {});
        return true;
      } catch (error) { keyMessage.append(messageList([error.message])); return false; }
    }
    const keyDelete = el('button', { type: 'button', class: 'danger', onclick: () => saveKey(true) }, 'Kulcs törlése');
    const number = (field) => (field.value === '' ? null : Number(field.value));
    return {
      node: el('div', { class: 'provider-panel', id: `${prefix}-panel` },
        notes.map((text) => el('p', { class: 'muted', text })),
        el('h3', { text: 'API-kulcs' }), keyState,
        el('div', { class: 'row bottom' }, el('label', { class: 'field grow' }, el('span', { text: keyLabel }), keyInput),
          el('button', { type: 'button', class: 'save-key', onclick: () => saveKey(false) }, 'Kulcs tárolása'), keyDelete),
        el('p', { class: 'muted small', text: 'A Windows titkosítva tárolja, csak az a felhasználó tudja megnyitni, amelyik a programot futtatja.' }), keyMessage,
        el('h3', { text: 'Modell és költség' }),
        url ? field('A szolgáltató címe', url, address) : null,
        el('div', { class: 'form-grid' }, field('Modell', modelInput), list, field('Havi költségplafon (USD)', budget, '0 = nincs'),
          field('Bemenet ára (USD)', inputPrice, '1 millió token'), field('Kimenet ára (USD)', outputPrice, '1 millió token'), field('Leghosszabb válasz (token)', max)),
        el('p', { class: 'muted small', text: 'Az árakból csak a becsült költség készül. A plafont elérve a feldolgozás a következő hónapig megáll.' })),
      keyTyped: () => keyInput.value.trim() !== '',
      saveKey: () => saveKey(false),
      saved: () => Object.assign(stored, { model: modelInput.value.trim(), inputPrice: inputPrice.value, outputPrice: outputPrice.value }),
      payload: () => ({ model: modelInput.value, maxOutputTokens: Number(max.value), monthlyBudgetUsd: Number(budget.value), inputPrice: number(inputPrice), outputPrice: number(outputPrice), baseUrl: url?.value ?? null }),
      drawKey: (st) => {
        keyState.textContent = st.keyError ?? (st.keyStored ? `Van tárolt kulcs, a vége: …${st.keyTail ?? ''}` : 'Még nincs tárolt kulcs.');
        keyDelete.hidden = !st.keyStored && !st.keyError;
      },
    };
  }
  const apis = {
    claude_api: paidApi('claude_api', 'api', s.llm.claudeApi, { keyLabel: 'Új kulcs a Claude Console oldaláról', placeholder: 'sk-ant-…' }),
    mistral_api: paidApi('mistral_api', 'mistral', s.llm.mistralApi, { keyLabel: 'Új kulcs a Mistral oldaláról', placeholder: 'API-kulcs',
      notes: ['A program csak a Mistral uniós végpontját használja (api.eu.mistral.ai). Az árakban benne van az ezért járó 10% felár.',
        'Valódi levelek előtt a Mistral fiókodban kapcsold ki, hogy az adataidon taníthassanak, és fogadd el az adatfeldolgozói szerződésüket.'] }),
    alibaba_api: paidApi('alibaba_api', 'ali', s.llm.alibabaApi, { keyLabel: 'Új kulcs az Alibaba Model Studio oldaláról', placeholder: 'sk-…', address: 'régiónként más, és a kulcs is a régióhoz tartozik',
      notes: ['A beírt cím a szingapúri régió. Frankfurti fiókhoz a Model Studio oldalán látható, saját címedet írd be.'] }),
    zai_api: paidApi('zai_api', 'zai', s.llm.zaiApi, { keyLabel: 'Új kulcs a z.ai oldaláról', placeholder: 'API-kulcs', address: 'általában nem kell átírni',
      notes: ['A Z.AI szingapúri cég. Normál API-kulcs és egyenleg kell, a kódoláshoz való előfizetésük (Coding Plan) ehhez nem jó.'] }),
  };
  let mode = s.llm.provider === 'claude_cli' || s.llm.provider in apis ? s.llm.provider : 'local';
  const selectedProvider = () => (mode === 'local' ? provider.value : mode);
  const llmPayload = () => ({
    provider: selectedProvider(), baseUrl: baseUrl.value, model: model.value, timeoutSeconds: Number(timeout.value), temperature: Number(temperature.value),
    numCtx: Number(numCtx.value), think: think.checked, mockDir: mockDir.value, mockDelayMs: Number(mockDelay.value), fallback: fallback.value, localProvider: provider.value === 'mock' ? null : provider.value,
    claudeCli: { path: cliPath.value, model: cliModel.value, allowExtraUsage: cliExtra.checked },
    claudeApi: apis.claude_api.payload(), mistralApi: apis.mistral_api.payload(), zaiApi: apis.zai_api.payload(), alibabaApi: apis.alibaba_api.payload(),
  });

  const fallback = el('select', { id: 'set-fallback' });
  let fallbackChoice = s.llm.fallback ?? '';
  fallback.addEventListener('change', () => { fallbackChoice = fallback.value; });
  function drawFallback() {
    const value = fallbackChoice;
    fallback.textContent = '';
    fallback.append(el('option', { value: '', text: 'Kikapcsolva' }));
    if (mode !== 'local') fallback.append(el('option', { value: 'local', text: 'Helyi modell' }));
    if (mode !== 'claude_cli') fallback.append(el('option', { value: 'claude_cli', text: 'Claude előfizetéssel' }));
    fallback.value = [...fallback.options].some((o) => o.value === value) ? value : '';
  }

  const statusBox = el('dl', { class: 'meta', id: 'llm-status' });
  async function drawStatus() {
    const st = await api('GET', '/llm/status');
    const usd = (v) => `${v.toLocaleString('hu-HU', { minimumFractionDigits: 2, maximumFractionDigits: 4 })} USD`;
    statusBox.textContent = '';
    statusBox.append(...(st.substitute ? [...meta('Most ez dolgozik', `${providerName(st.substitute.provider)} (tartalék)`), ...meta('Beállítva', `${providerName(st.provider)}: ${st.substitute.reason}`)]
      : meta('Most ez dolgozik', `${providerName(st.provider)}${st.model ? `, ${st.model}` : ''}`)),
      ...meta('Állapot', st.substitute ? 'a tartalék dolgozik' : st.pause ? `szünetel: ${st.pause.message}` : st.reachable ? 'használható' : st.error));
    if (st.claudeCli) statusBox.append(...meta('Claude-belépés', st.claudeCli.error ?? st.claudeCli.warning ?? `rendben${st.claudeCli.loginExpiresAt ? `, lejár: ${formatDate(st.claudeCli.loginExpiresAt)}` : ''} (Claude Code ${st.claudeCli.version})`));
    const paid = st.apis[st.provider];
    if (paid) statusBox.append(...meta('Költség ebben a hónapban', `${usd(paid.spentUsd)}${paid.budgetUsd > 0 ? `, plafon: ${usd(paid.budgetUsd)}` : ', nincs plafon'} (becslés)`));
    statusBox.append(...meta('Várósor', st.queueLength ? `${st.queueLength} levél` : 'üres'));
    for (const [id, panel] of Object.entries(apis)) panel.drawKey(st.apis[id]);
  }

  const localPanel = el('div', { class: 'provider-panel' });
  const cliPanel = el('div', { class: 'provider-panel', id: 'cli-panel' },
    el('p', {}, 'A gépre telepített Claude Code dolgozik, a saját előfizetésed keretéből. A bejelentkezést te végzed parancssorban, ', el('strong', { text: 'ugyanazzal a Windows-felhasználóval, amelyik ezt a programot futtatja' }), ':'),
    el('pre', { class: 'block', text: 'claude auth login' }),
    el('p', { class: 'muted', text: 'A Pro és Max csomag kerete egyéni használatra szól. Folyamatos, felügyelet nélküli munkához az Anthropic az API-kulcsot javasolja.' }),
    el('div', { class: 'form-grid' }, field('Modell', cliModel), field('A claude.exe helye', cliPath)),
    el('label', { class: 'switch' }, cliExtra, 'A keret elfogyása után is dolgozhat, ha a fiókon be van kapcsolva a külön fizetős használat'));
  // name, what it is, where the letters go, price of 1000 letters with the default model (measured token counts, 2026-12)
  const MODES = [
    ['local', 'Helyi modell', 'Ollama vagy LM Studio, videókártyával gyors', 'marad a gépen', 'ingyenes'],
    ['claude_cli', 'Claude előfizetéssel', 'a gépre telepített Claude Code', 'az Anthropichoz', 'az előfizetés kerete'],
    ['claude_api', 'Claude API-kulccsal', 'saját API-kulccsal', 'az Anthropichoz', 'kb. 1,35 USD'],
    ['mistral_api', 'Mistral (EU)', 'francia szolgáltató, saját API-kulccsal', 'a Mistralhoz, EU', 'kb. 1,20 USD'],
    ['alibaba_api', 'Alibaba (Qwen)', 'kínai szolgáltató, saját API-kulccsal', 'akár az EU-n kívülre', 'kb. 0,35 USD'],
    ['zai_api', 'Z.AI (GLM)', 'kínai hátterű szolgáltató, saját API-kulccsal', 'akár az EU-n kívülre', 'kb. 1,65 USD'],
  ];
  const modeBox = el('div', {}, el('fieldset', { class: 'mode-cards' }, el('legend', { class: 'visually-hidden', text: 'AI-szolgáltató' }),
    MODES.map(([id, title, text, where, price]) => el('label', { class: 'mode-card' },
      el('input', { type: 'radio', name: 'llm-mode', value: id, checked: id === mode, onchange: () => { mode = id; updateMode(); } }),
      el('strong', { text: title }), el('span', { class: 'what', text }),
      el('span', { class: 'fact' }, el('span', { text: 'A levél' }), where), el('span', { class: 'fact' }, el('span', { text: '1000 levél' }), price)))),
    el('p', { class: 'muted small', text: 'Az árak becslések az alapmodellel, átlagos rendelésekre.' }));
  function updateMode() {
    localPanel.hidden = mode !== 'local';
    cliPanel.hidden = mode !== 'claude_cli';
    for (const [id, panel] of Object.entries(apis)) panel.node.hidden = mode !== id;
    ollamaCard.hidden = mode !== 'local';
    if (llmRun && llmRun.mode !== mode) { // its result would stand under the wrong provider
      llmRun.abort();
      llmRun = null;
      llmStatus.textContent = '';
    }
    testButton.disabled = Boolean(llmRun?.running);
    drawFallback();
  }

  const testButton = el('button', { type: 'button', id: 'test-llm', onclick: testLlm }, 'Kapcsolat tesztelése');
  /** Local servers answer the short question first (and tell their models); then one built-in letter runs through. */
  async function testLlm() {
    llmStatus.textContent = '';
    const wrong = numberErrors();
    if (wrong.length) { llmStatus.append(messageList(wrong)); return; }
    const test = new AbortController();
    const mine = { mode, status: llmStatus, running: true, abort: () => test.abort() };
    llmRun = mine;
    testButton.disabled = true;
    const wait = (text) => { llmStatus.append(el('div', { class: 'row', id: 'llm-wait' }, el('span', { class: 'spinner' }), text)); };
    llmStatus.textContent = '';
    wait('Kapcsolódás…');
    try {
      if (mode === 'local') {
        const r = await api('POST', '/settings/test-llm', { provider: provider.value, baseUrl: baseUrl.value, mockDir: mockDir.value }, test.signal);
        llmStatus.textContent = '';
        modelList.textContent = '';
        for (const m of r.models ?? []) modelList.append(el('option', { value: m }));
        if (!r.reachable) { llmStatus.append(messageList([`Nem érhető el: ${r.error}`])); return; }
        llmStatus.append(messageList([], model.value && r.models?.length && !r.models.includes(model.value) ? [`A(z) "${model.value}" modell nincs a szerver listáján.`] : [],
          `Kapcsolat rendben (${r.durationMs} ms). Elérhető modellek: ${r.models?.length ? r.models.join(', ') : 'nincs'}.`));
        wait('Próbalevél feldolgozása… Helyi modellel ez percekig is tarthat.');
      } else {
        llmStatus.textContent = '';
        wait('Próbalevél feldolgozása…');
      }
      const t = await api('POST', '/llm/test', llmPayload(), test.signal);
      llmStatus.querySelector('#llm-wait')?.remove();
      if (!t.ok) { llmStatus.append(messageList([settingsError(t.error)])); return; }
      const cost = t.costUsd === null ? '' : `, becsült költség: ${t.costUsd.toLocaleString('hu-HU', { maximumFractionDigits: 5 })} USD`;
      const text = `A próbalevél feldolgozva: ${t.rows.length} tétel, ${seconds(t.durationMs)}${cost}.`;
      add(llmStatus, messageList([], t.asExpected === false ? ['A válasz formája jó, de a tartalma nem az, amit a próbalevélnél vártunk. Nézd át a sorokat.'] : [], text),
        t.rows.length ? rowsTable(['cikk_megnevezes', 'mennyiseg', 'mennyisegi_egyseg', 'levelbeli_cikkszam', 'megjegyzes'], t.rows) : null);
    } catch (error) {
      if (error.name === 'AbortError') return;
      llmStatus.textContent = '';
      llmStatus.append(messageList([error.message]));
    } finally {
      mine.running = false;
      if ((llmRun === mine || !llmRun) && $('test-llm')) $('test-llm').disabled = false;
    }
  }

  /** Empty or odd numbers, also on the tiles that are not shown now, named as on the page. */
  function numberErrors() {
    const errors = [];
    for (const node of container.querySelectorAll('.settings input[type=number]')) {
      if (node.closest('#ollama-wizard')) continue;
      const panel = Object.entries(apis).find(([, a]) => a.node.contains(node));
      const name = `${panel ? `${PROVIDERS[panel[0]]}: ` : ''}„${node.closest('label').firstChild.firstChild.textContent.trim()}”`;
      const { min, max } = node;
      if (node.validity.badInput || node.value.trim() === '') errors.push(`${name}: írj be egy számot${min === '0' ? ' (lehet 0 is)' : ''}.`);
      else if ((min !== '' && Number(node.value) < Number(min)) || (max !== '' && Number(node.value) > Number(max)) || Number(node.value) > 1e9) errors.push(`${name}: ${max !== '' ? `${min} és ${max} közötti szám kell` : Number(node.value) > 1e9 ? 'ez túl nagy szám' : `legalább ${min} legyen`}.`);
      else if (Number(node.step || 1) >= 1 && !Number.isInteger(Number(node.value))) errors.push(`${name}: egész szám kell.`);
    }
    return errors;
  }

  async function save() {
    saveStatus.textContent = '';
    const wrong = numberErrors();
    if (wrong.length) {
      saveStatus.append(messageList(wrong.map((text, i) => (i ? text : `Nincs mentve. ${text}`))));
      return;
    }
    // A typed key belongs to what is being saved.
    for (const [id, panel] of Object.entries(apis)) {
      if (panel.keyTyped() && !(await panel.saveKey())) {
        saveStatus.append(messageList([`Nincs mentve. ${PROVIDERS[id]}: a beírt API-kulcs nem jó.`]));
        return;
      }
    }
    edits = 0;
    try {
      const r = await api('PUT', '/settings', {
        llm: llmPayload(),
        csv: { delimiter: delimiter.value, decimalSeparator: decimal.value, encoding: encoding.value, lockRetrySeconds: Number(lockRetry.value) },
        outputFolder: output.value,
        port: Number(port.value),
      });
      const files = await fileNames.save();
      Object.values(apis).forEach((panel) => panel.saved());
      const notes = [];
      if (r.appliedNow.length) notes.push(`Azonnal érvényes: ${r.appliedNow.join(', ')}.`);
      saveStatus.append(messageList(files, r.restartRequired.map((x) => `Újraindítás szükséges: ${x}`), files.length ? 'A többi beállítás mentve.' : `Mentve. ${notes.join(' ')}`));
      dirty = edits > 0;
      const folder = (await api('GET', '/settings')).outputFolderResolved;
      currentFolder.textContent = `Jelenleg: ${folder}`;
      fileNames.setFolder(folder);
      await drawStatus();
    } catch (error) {
      saveStatus.append(messageList((error.body?.errors ?? [error.message]).map(settingsError)));
    }
  }

  let edits = 0;
  const currentFolder = el('p', { class: 'muted small', text: `Jelenleg: ${s.outputFolderResolved}` });
  const fileNames = outputRules(rules, s.outputFolderResolved);
  const ollamaCard = el('section', { class: 'card', id: 'ollama-wizard' });
  const addonCard = el('section', { class: 'card', id: 'addon-section' });
  const masterCard = el('section', { class: 'card', id: 'master-section' });
  container.append(
    el('div', { class: 'page-header' }, el('div', {}, el('h1', { text: 'Beállítások' }), el('p', { class: 'muted', text: `Fájl: ${s.settingsFile}` }))),
    el('div', { class: 'settings' },
      el('section', { class: 'card', id: 'provider-section' }, el('h2', { text: 'AI-szolgáltató' }), statusBox, modeBox, claudeModels, localPanel, cliPanel, ...Object.values(apis).map((a) => a.node),
        el('h3', { text: 'Minden szolgáltatónál' }),
        el('div', { class: 'form-grid' }, field('Időkorlát (mp)', timeout, 'egy levélre'), field('Tartalék szolgáltató', fallback, 'ha a beállított nem tud dolgozni')),
        el('p', { class: 'muted small', text: 'Tartalék nélkül a levelek megvárják a szolgáltatót. A program magától soha nem vált fizetős API-ra, ezért az itt nem választható.' }),
        el('div', { class: 'row' }, testButton,
          el('span', { class: 'muted small', text: 'Egy beépített próbalevelet küld el, a mentetlen beállításokkal is.' })),
        llmStatus),
      ollamaCard,
      masterCard,
      el('section', { class: 'card', id: 'output-section' }, el('h2', { text: 'Kimenet: hova kerülnek a CSV fájlok' }),
        field('Kimeneti mappa', output, 'teljes út, pl. D:\\CSV vagy \\\\szerver\\megosztas\\csv; a mentés ellenőrzi, hogy írható-e'),
        currentFolder,
        el('h3', { text: 'CSV fájlok szabályonként' }),
        fileNames.node),
      addonCard,
      el('section', { class: 'card' }, el('h2', { text: 'CSV formátum' }),
        el('div', { class: 'form-grid' }, field('Elválasztó', delimiter), field('Tizedesjel', decimal), field('Kódolás', encoding),
          field('Zárolt fájl: várakozás (mp)', lockRetry, 'utána _pending_ fájl'))),
      el('section', { class: 'card' }, el('h2', { text: 'Szolgáltatás' }),
        el('div', { class: 'form-grid' }, field('Port', port, 'újraindítás kell'),
          field('Token', el('input', { type: 'text', value: s.tokenPreview, readonly: true }), 'csak olvasható'),
          field('Időzóna', el('input', { type: 'text', value: s.timeZone, readonly: true })),
          field('Adatmappa', el('input', { type: 'text', value: s.dataDir, readonly: true })))),
      el('div', { class: 'save-bar' }, saveStatus,
        el('div', { class: 'row' }, el('button', { type: 'button', class: 'primary', onclick: save }, 'Mentés'), el('span', { class: 'muted small', text: 'Minden azonnal érvényes, csak a port változásához kell újraindítás.' })))));
  localPanel.append(
    el('p', { class: 'muted small', text: 'Ollamához a lenti telepítő mindent beállít. Itt kézzel is megadhatod.' }),
    el('div', { class: 'form-grid' }, field('Szerver típusa', provider), field('Szerver címe', baseUrl, 'Ollama: http://127.0.0.1:11434'), field('Modell', model), modelList,
      field('Temperature', temperature, '0 = determinisztikus'), field('Kontextus (num_ctx)', numCtx, 'Ollama, token')),
    el('label', { class: 'switch' }, think, 'Gondolkodó mód (think) – általában kikapcsolva'), mockFields);
  // These save themselves at once; everything else waits for the Mentés button.
  const changed = (e) => {
    if (e.target.closest('#ollama-wizard, #addon-section, #master-section') || e.target.type === 'password') return;
    if (e.target.closest('.output-rules')) { saveStatus.textContent = ''; return; } // knows by itself what is not saved
    dirty = true;
    edits += 1;
    saveStatus.textContent = '';
  };
  container.addEventListener('input', changed);
  container.addEventListener('change', changed);
  // The bar at the bottom must not cover the control that has the focus.
  const bar = container.querySelector('.save-bar');
  const watcher = new ResizeObserver(() => { document.documentElement.style.scrollPaddingBottom = `${bar.offsetHeight + 16}px`; });
  watcher.observe(bar);
  cleanups.push(() => { watcher.disconnect(); document.documentElement.style.scrollPaddingBottom = ''; });
  updateMode();
  drawStatus().catch((error) => statusBox.append(...meta('Állapot', error.message)));
  // The wizard saves the model itself; the fields here must show it, or the next save would put the old one back.
  ollamaCard.onModelSet = (name, address) => {
    [model.value, baseUrl.value, provider.value, mode] = [name, address, 'ollama', 'local'];
    modeBox.querySelector('input[value="local"]').checked = true;
    updateMock();
    updateMode();
    drawStatus().catch(() => {});
  };
  drawOllamaWizard(ollamaCard);
  drawAddonCard(addonCard);
  drawMasterCard(masterCard).catch((error) => masterCard.append(messageList([error.message])));
}

// ---------- Beállítások: cikktörzs és partnertörzs ----------

async function drawMasterCard(card) {
  const data = await api('GET', '/master-data');
  const message = el('div');
  const line = (title, list, header, unit) => {
    const file = el('input', { type: 'file', accept: '.csv,text/csv', hidden: true, id: `file-${list.file}`, onchange: async () => {
      const [picked] = file.files;
      file.value = '';
      if (!picked) return;
      message.textContent = '';
      try {
        await api('POST', `/master-data/${list.file}`, picked);
        toast(`${title} betöltve.`, 'ok');
        await drawMasterCard(card);
      } catch (error) { message.append(messageList([`${picked.name}: ${error.message}`])); }
    } });
    return el('div', { class: 'row' },
      el('div', { class: 'grow' }, el('strong', { text: title }),
        el('div', { class: list.error ? 'small error-text' : 'small muted', text: list.error ?? (list.exists ? `${list.count.toLocaleString('hu-HU')} ${unit}, frissítve: ${formatDate(list.changedAt)}` : `Nincs betöltve. Az első sor: ${header}`) })),
      file, el('button', { type: 'button', onclick: () => file.click() }, list.exists ? 'Csere fájlból' : 'Betöltés fájlból'));
  };
  card.textContent = '';
  card.append(el('h2', { text: 'Cikktörzs és partnertörzs' }),
    el('p', { class: 'muted', text: 'Ezekből keresi ki a program a cikkszámot és a partnerkódot. Csak az egyértelmű találatot tölti ki, a többi tétel ellenőrzendő lesz, a lehetséges cikkekkel. A törzs nem kerül az AI-hoz.' }),
    el('div', { class: 'stack' }, line('Cikktörzs', data.items, 'cikkszam;megnevezes;egyseg', 'cikk'), line('Partnertörzs', data.partners, 'partnerkod;nev;email', 'partner')),
    message, el('p', { class: 'muted small', text: `CSV fájl, Excelből is menthető. A mappa: ${data.folder}. Az itt kicserélt fájlt is azonnal használja.` }));
}

// ---------- Beállítások: Ollama varázsló ----------

function progressBar(percent, label) {
  const bar = el('progress', { max: 100, 'aria-label': label });
  if (percent !== null && percent !== undefined) bar.value = percent;
  return bar;
}

let pendingUpgrade = null; // model update in progress: { from, to } (download, then switch, then offer deleting the old one)

async function drawOllamaWizard(card, baseUrlOverride) {
  const mine = {};
  card.run = mine;
  card.textContent = '';
  card.append(el('h2', { text: 'AI telepítése és modellválasztás (Ollama)' }),
    el('p', { class: 'muted', text: 'Lépésről lépésre: az Ollama (helyi AI szerver) telepítése, egy modell letöltése, majd a program beállítása erre a modellre. A levelek ezen a gépen maradnak.' }),
    el('div', { class: 'row' }, el('span', { class: 'spinner' }), 'Ellenőrzés…'));
  let st;
  try {
    st = await api('GET', `/ollama${baseUrlOverride ? `?baseUrl=${encodeURIComponent(baseUrlOverride)}` : ''}`);
  } catch (error) {
    if (card.run !== mine) return;
    card.lastChild.replaceWith(messageList([error.message]));
    return;
  }
  if (card.run !== mine) return; // drawn again meanwhile
  card.lastChild.remove();

  const url = el('input', { id: 'ollama-url', type: 'url', value: st.baseUrl, 'aria-label': 'Az Ollama címe' });
  const recheck = el('button', { type: 'button', onclick: () => drawOllamaWizard(card, url.value) }, 'Újraellenőrzés');
  const taskArea = el('div', { id: 'ollama-task' });
  const step = (n, title, done, ...body) => el('div', { class: `wizard-step ${done ? 'done' : ''}` },
    el('div', { class: 'step-num', text: done ? '✓' : String(n) }), el('div', { class: 'step-body' }, el('h3', { text: title }), ...body));

  // 1. Ollama
  const step1 = st.reachable
    ? [el('p', { class: 'ok-text', text: `Az Ollama fut (verzió: ${st.version}).` })]
    : [messageList([], [`Az Ollama nem érhető el ezen a címen${st.error ? ` (${st.error})` : ''}.`]),
      st.installed ? el('p', { text: 'Az Ollama telepítve van, de nem fut: indítsd el a Start menüből (Ollama), majd kattints az Újraellenőrzésre.' }) : null,
      st.canInstall
        ? el('div', { class: 'row' }, el('button', { type: 'button', class: 'primary', id: 'ollama-install', onclick: async () => {
          try { await api('POST', '/ollama/install'); watchTask(); } catch (error) { toast(error.message, 'error', 8000); }
        } }, st.installed ? 'Ollama újratelepítése' : 'Ollama letöltése és telepítése'), el('span', { class: 'muted small', text: 'kb. 1 GB letöltés; rendszergazdai jog nem kell' }))
        : el('div', {}, el('p', { class: 'muted', text: st.cannotInstallReason }),
          el('a', { href: st.downloadPage, target: '_blank', rel: 'noopener' }, 'Az Ollama letöltése (ollama.com)'))];

  // 2. Model: recommendations for this machine
  const installedNames = new Set((st.models ?? []).map((m) => m.name));
  const isInstalled = (name) => installedNames.has(name) || installedNames.has(name.includes(':') ? name : `${name}:latest`);
  const advice = [...(st.advice ?? [])];
  for (const m of st.models ?? []) {
    if (!advice.some((a) => a.name === m.name)) advice.push({ name: m.name, title: m.name, description: m.successor ? `Régebbi modell; újabb: ${m.successor}.` : 'Letöltött modell.', downloadGb: m.sizeGb, hungarian: 0, fit: null, tags: [] });
  }
  let selected = st.currentProvider === 'ollama' && st.currentModel ? st.currentModel : (st.recommended ?? advice[0]?.name);
  const custom = el('input', { id: 'ollama-custom', type: 'text', placeholder: 'egyéb modell, pl. mistral-nemo:12b', 'aria-label': 'Egyéb modell neve', spellcheck: 'false' });
  const TAGS = { ajanlott: ['ajánlott ehhez a géphez', 'done'], gyorsabb: ['gyorsabb', 'queued'], pontosabb: ['pontosabb', 'processing'] };
  const FIT = { ok: ['elfér', 'valid'], tight: ['szűkös', 'warn'], no: ['nem fér el', 'invalid'] };
  const minutes = (sec) => sec < 90 ? `~${sec} mp/levél` : `~${(sec / 60).toLocaleString('hu-HU', { maximumFractionDigits: 1 })} perc/levél`;
  const rows = advice.map((c) => {
    const radio = el('input', { type: 'radio', name: 'ollama-model', value: c.name, 'aria-label': c.title, checked: c.name === selected, onchange: () => { selected = c.name; custom.value = ''; updateButtons(); } });
    const bench = isInstalled(c.name) ? el('button', { type: 'button', class: 'small-btn', title: 'Rövid mérés ezen a gépen: valós sebesség és becsült idő levelenként', onclick: async (e) => {
      e.target.disabled = true;
      e.target.textContent = 'Mérés…';
      try {
        const r = await api('POST', '/ollama/benchmark', { model: c.name, baseUrl: url.value });
        toast(`${c.name}: ${r.generationTokPerSec.toLocaleString('hu-HU')} token/mp, becsült ${minutes(r.secondsPerEmail)}`, 'ok', 8000);
        drawOllamaWizard(card, url.value);
      } catch (error) {
        toast(error.body?.error ?? error.message, 'error', 8000);
        e.target.disabled = false;
        e.target.textContent = 'Gyors próba';
      }
    } }, 'Gyors próba') : null;
    return el('tr', { class: c.fit === 'no' ? 'dim' : '' },
      el('td', {}, radio),
      el('td', {}, el('strong', { text: c.title }), ...(c.tags ?? []).map((t) => el('span', { class: `badge ${TAGS[t][1]}`, text: TAGS[t][0] })),
        isInstalled(c.name) ? el('span', { class: 'badge valid', text: 'letöltve' }) : null,
        el('div', { class: 'small muted', text: `${c.name}, ${c.description}` })),
      el('td', { class: 'small' }, c.fit ? el('span', { class: `badge ${FIT[c.fit][1]}`, title: c.fitText, text: FIT[c.fit][0] }) : null,
        c.secondsPerEmail ? el('div', { class: 'nowrap', title: c.measured ? 'Ezen a gépen mért sebesség alapján' : 'A gép adataiból becsülve', text: `${minutes(c.secondsPerEmail)}${c.measured ? ' (mért)' : ''}` }) : null),
      el('td', { class: 'nowrap small', title: 'Magyar nyelvi minőség (becslés)', text: c.hungarian ? '★'.repeat(c.hungarian) + '☆'.repeat(5 - c.hungarian) : '' }),
      el('td', { class: 'nowrap small', text: c.downloadGb ? `${String(c.downloadGb).replace('.', ',')} GB` : '' }),
      el('td', {}, bench));
  });
  let picked = null; // the row that was chosen before typing
  custom.addEventListener('input', () => {
    const radios = [...card.querySelectorAll('input[name=ollama-model]')];
    const typed = custom.value.trim();
    if (typed) {
      picked = radios.find((x) => x.checked) ?? picked;
      selected = typed;
      for (const x of radios) x.checked = false;
    } else {
      if (picked) picked.checked = true;
      selected = picked?.value ?? '';
    }
    updateButtons();
  });
  const pull = el('button', { type: 'button', id: 'ollama-pull', onclick: async () => {
    try { await api('POST', '/ollama/pull', { model: selected, baseUrl: url.value }); watchTask(); } catch (error) { toast(error.body?.error ?? error.message, 'error', 8000); }
  } }, 'Letöltés');
  const apply = el('button', { type: 'button', class: 'primary', id: 'ollama-apply', onclick: () => applyModel(selected) }, 'Használat ezzel a modellel');
  const applyStatus = el('div');
  async function applyModel(model, quiet) {
    if (!quiet && !confirmLeave()) return false; // the page is drawn again
    applyStatus.textContent = '';
    try {
      await api('POST', '/ollama/apply', { model, baseUrl: url.value });
      card.onModelSet?.(model, url.value);
      if (!quiet) toast(`Az AI beállítva: ${model}`, 'ok');
      if (!quiet) route(); // redraw the settings page with the new values
      return true;
    } catch (error) {
      applyStatus.append(messageList(error.body?.errors ?? [error.body?.error ?? error.message]));
      return false;
    }
  }
  function updateButtons() {
    const have = isInstalled(selected);
    pull.disabled = !st.reachable || have || !selected;
    apply.disabled = !st.reachable || !have;
    pull.textContent = selected ? `${selected} letöltése` : 'Letöltés';
  }
  updateButtons();

  const hw = st.hardware ?? {};
  const gpu = (hw.gpus ?? []).find((g) => g.discrete);
  const hwText = `Ez a gép: ${hw.cpuName ?? 'processzor'} (${hw.logicalCores} szál), ${Math.round(hw.totalRamGb)} GB memória, `
    + (gpu ? `videókártya: ${gpu.name}${gpu.dedicatedVramGb ? ` (${gbText(gpu.dedicatedVramGb)})` : ''}` : 'külön videókártya nélkül (az AI a processzoron fut)')
    + (hw.freeDiskGb ? `, szabad hely: ${Math.round(hw.freeDiskGb)} GB` : '') + '.';
  const step2 = st.reachable
    ? [el('p', { class: 'muted small', id: 'hw-summary', text: hwText }),
      el('p', { class: 'muted small', text: `Az ajánlás a gép memóriájából és a mért sebességből készül (modell-lista: ${st.catalogUpdated}). Az idő egy átlagos előrendelő levélre vonatkozik; a „Gyors próba” megméri a valós sebességet.` }),
      el('div', { class: 'table-wrap' }, el('table', { class: 'model-table' },
        el('thead', {}, el('tr', {}, ...['', 'Modell', 'Ezen a gépen', 'Magyar', 'Méret', ''].map((h) => el('th', { text: h })))),
        el('tbody', {}, rows))), custom,
      el('div', { class: 'row' }, pull, apply), applyStatus]
    : [el('p', { class: 'muted', text: 'Előbb az Ollamának futnia kell (1. lépés).' })];

  // 3. Downloaded models: delete (independently of updating), outdated ones, update to the successor
  const models = st.models ?? [];
  const checked = new Set();
  const bulk = el('button', { type: 'button', class: 'danger', id: 'models-delete-selected', disabled: true, onclick: () => deleteModels([...checked]) }, 'Kijelöltek törlése');
  const sizeOf = (names) => models.filter((m) => names.includes(m.name)).reduce((a, m) => a + (m.sizeGb ?? 0), 0);
  const gb = (v) => `${v.toLocaleString('hu-HU', { maximumFractionDigits: 1 })} GB`;
  const updateBulk = () => {
    bulk.disabled = checked.size === 0;
    bulk.textContent = checked.size ? `Kijelöltek törlése (${checked.size} db, ${gb(sizeOf([...checked]))})` : 'Kijelöltek törlése';
  };
  const modelRows = models.map((m) => el('tr', {},
    el('td', {}, el('input', { type: 'checkbox', 'aria-label': `${m.name} kijelölése`, onchange: (e) => { if (e.target.checked) checked.add(m.name); else checked.delete(m.name); updateBulk(); } })),
    el('td', {}, el('strong', { text: m.name }), m.inUse ? el('span', { class: 'badge done', text: 'használatban' }) : null,
      m.successor ? el('span', { class: 'badge warn', text: 'elavult', title: `Újabb modell: ${m.successor}` }) : null,
      el('div', { class: 'small muted', text: m.modifiedAt ? `letöltve: ${formatDate(m.modifiedAt)}` : '' })),
    el('td', { class: 'nowrap small', text: m.sizeGb ? gb(m.sizeGb) : '' }),
    el('td', { class: 'row-actions' },
      m.successor ? el('button', { type: 'button', class: 'small-btn', onclick: () => upgradeModel(m) }, m.successorInstalled ? `Átállás: ${m.successor}` : `Frissítés: ${m.successor}`) : null,
      el('button', { type: 'button', class: 'small-btn danger', 'data-delete': m.name, onclick: () => deleteModels([m.name]) }, 'Törlés'))));
  const outdatedGb = models.filter((m) => m.successor).reduce((a, m) => a + (m.sizeGb ?? 0), 0);
  const step3 = st.reachable && models.length
    ? [el('p', { class: 'muted small', text: 'Bármelyik modell törölhető, frissítés nélkül is. Az „elavult” jelölésűeknek van újabb változata; a frissítés letölti az újat, átállítja rá a programot, és felajánlja a régi törlését.' }),
      el('div', { class: 'table-wrap' }, el('table', { class: 'model-table', id: 'installed-models' }, el('tbody', {}, modelRows))),
      el('div', { class: 'row' }, bulk, outdatedGb > 0 ? el('span', { class: 'muted small', text: `Az elavult modellek törlésével kb. ${gb(outdatedGb)} szabadul fel.` }) : null)]
    : [el('p', { class: 'muted', text: st.reachable ? 'Még nincs letöltött modell.' : 'Előbb az Ollamának futnia kell (1. lépés).' })];

  async function deleteModels(names) {
    if (!names.length) return;
    const current = models.find((m) => m.inUse && names.includes(m.name));
    let switchTo = null;
    if (current) {
      const other = models.find((m) => !names.includes(m.name) && !m.successor) ?? models.find((m) => !names.includes(m.name));
      if (!other) {
        toast(`A program most a(z) ${current.name} modellt használja, és nincs másik letöltött modell, amire átállhatna. Előbb tölts le egy másikat.`, 'error', 9000);
        return;
      }
      if (!confirm(`A program most a(z) ${current.name} modellt használja.\nÁtállítsam erre: ${other.name}, és utána törlöm?`)) return;
      switchTo = other.name;
    }
    if (!confirm(`Törlöd ${names.length > 1 ? 'ezeket a modelleket' : 'ezt a modellt'}?\n\n${names.join('\n')}\n\nKb. ${gb(sizeOf(names))} szabadul fel. Később újra letölthető.`)) return;
    if (switchTo && !confirmLeave()) return;
    try {
      const r = await api('POST', '/ollama/delete', { models: names, switchTo, baseUrl: url.value });
      if (r.deleted.length) toast(`Törölve: ${r.deleted.join(', ')} (${gb(r.freedGb)} felszabadult)${r.switchedTo ? `; a program mostantól: ${r.switchedTo}` : ''}`, 'ok', 8000);
      if (r.errors.length) toast(r.errors.join(' '), 'error', 9000);
    } catch (error) {
      toast(error.body?.error ?? error.message, 'error', 9000);
    }
    if (switchTo) route(); else drawOllamaWizard(card, url.value);
  }

  async function upgradeModel(m) {
    if (m.successorInstalled) {
      await finishUpgrade(m.name, m.successor);
      return;
    }
    if (!confirm(`Letöltöm az újabb modellt: ${m.successor}?\nA letöltés után a program átáll rá, és megkérdezem, töröljem-e a régit (${m.name}).`)) return;
    try {
      pendingUpgrade = { from: m.name, to: m.successor, wasInUse: m.inUse };
      await api('POST', '/ollama/pull', { model: m.successor, baseUrl: url.value });
      watchTask();
    } catch (error) {
      pendingUpgrade = null;
      toast(error.body?.error ?? error.message, 'error', 8000);
    }
  }

  async function finishUpgrade(from, to) {
    if (!(await applyModel(to, true))) return;
    toast(`A program mostantól ezt használja: ${to}`, 'ok', 6000);
    if (confirm(`Az új modell (${to}) beállítva. Törlöd a régit (${from})?`)) {
      try {
        const r = await api('POST', '/ollama/delete', { models: [from], baseUrl: url.value });
        if (r.deleted.length) toast(`Törölve: ${from} (${gb(r.freedGb)} felszabadult)`, 'ok', 6000);
      } catch (error) {
        toast(error.body?.error ?? error.message, 'error', 8000);
      }
    }
    // Redrawing would drop what is typed into the other fields.
    if (hasUnsavedChanges()) drawOllamaWizard(card, url.value); else route();
  }

  const configured = st.currentProvider === 'ollama' && st.currentModel && isInstalled(st.currentModel);
  add(card, el('div', { class: 'row' }, el('label', { class: 'field grow' }, el('span', { text: 'Az Ollama címe' }), url), recheck),
    step(1, 'Ollama (helyi AI szerver)', st.reachable, ...step1),
    taskArea,
    step(2, 'Modell kiválasztása ehhez a géphez', configured, ...step2),
    configured ? el('p', { class: 'ok-text', text: `Kész: a program az Ollama ${st.currentModel} modelljével dolgozik. A Tesztkonzolban ki is próbálhatod.` }) : null,
    step(3, 'Letöltött modellek', false, ...step3));

  function drawTask(t) {
    taskArea.textContent = '';
    if (!t || t.phase === 'idle') return;
    add(taskArea, el('div', { class: `task-box ${t.failed ? 'failed' : ''}` },
      el('div', { class: 'row' }, t.running ? el('span', { class: 'spinner' }) : null, el('span', { text: t.message })),
      t.running ? progressBar(t.percent, t.message) : null));
  }
  async function watchTask() {
    for (;;) {
      let t;
      try { t = await api('GET', '/ollama/task'); } catch (error) {
        if (![0, 401].includes(error.status) || !card.isConnected) return;
        // The download goes on in the program; after an expired login the page continues with the next one.
        if (error.status === 401) await new Promise((resolve) => { document.addEventListener('efm:login', resolve, { once: true }); });
        else await new Promise((resolve) => { setTimeout(resolve, 2000); });
        continue;
      }
      if (!card.isConnected || card.run !== mine) return;
      drawTask(t);
      if (!t.running) {
        if (!t.failed && pendingUpgrade && t.kind === 'pull' && t.model === pendingUpgrade.to) {
          const u = pendingUpgrade;
          pendingUpgrade = null;
          await finishUpgrade(u.from, u.to);
          return;
        }
        pendingUpgrade = null;
        if (!t.failed) { await drawOllamaWizard(card, url.value); drawTaskAfter(t); }
        return;
      }
      await new Promise((r) => setTimeout(r, 1000));
    }
  }
  function drawTaskAfter(t) {
    const area = card.querySelector('#ollama-task');
    if (area) { area.textContent = ''; area.append(el('div', { class: 'task-box' }, el('span', { text: t.message }))); }
  }
  if (st.task?.running) watchTask();
  else {
    drawTask(st.task?.failed ? st.task : null);
    // The page was left during the download: the promised switch is done now.
    if (pendingUpgrade && st.task?.kind === 'pull' && st.task.model === pendingUpgrade.to) {
      const { from, to } = pendingUpgrade;
      pendingUpgrade = null;
      if (!st.task.failed) await finishUpgrade(from, to);
    }
  }
}

// ---------- Beállítások: Thunderbird bővítmény ----------

async function drawAddonCard(card, resultMessages) {
  const mine = {};
  card.run = mine;
  card.textContent = '';
  card.append(el('h2', { text: 'Thunderbird bővítmény' }));
  let st;
  try {
    st = await api('GET', '/addon');
    if (card.run !== mine) return;
  } catch (error) {
    if (card.run !== mine) return;
    card.append(messageList([error.message]));
    return;
  }
  const lines = el('dl', { class: 'meta' });
  const installs = st.installations ?? [];
  add(lines,
    ...meta('Állapot', st.ok ? 'rendben, telepítve' : installs.length ? 'nincs telepítve vagy javítandó' : 'a Thunderbird nem található ezen a gépen'),
    ...meta('Thunderbird', installs.length ? installs.map((i) => `${i.dir} (${i.version ?? '?'})${i.ok ? ' – rendben' : i.entry ? ' – javítandó' : ' – nincs telepítve'}`).join('; ') : '–'),
    ...meta('Bővítmény verzió', `${st.installedVersion ?? '–'} telepítve / ${st.bundledVersion ?? '–'} a programban`));
  const result = el('div');
  if (resultMessages) result.append(resultMessages);
  const button = el('button', { type: 'button', class: st.ok ? '' : 'primary', id: 'addon-install', onclick: async () => {
    button.disabled = true;
    result.textContent = '';
    result.append(el('div', { class: 'row' }, el('span', { class: 'spinner' }), st.needsElevation ? 'Telepítés… (fogadd el a Windows engedélykérését)' : 'Telepítés…'));
    let messages;
    try {
      const r = await api('POST', '/addon/install');
      messages = messageList([], [], r.messages.join(' '));
    } catch (error) {
      messages = messageList(error.body?.messages ?? [error.message]);
    }
    drawAddonCard(card, messages);
  } }, st.ok ? 'Újratelepítés / javítás' : 'Telepítés a Thunderbirdbe');
  add(card,
    el('p', { class: 'muted', text: 'A bővítmény figyeli a beérkező leveleket, és a megfelelő tárgyúakat elküldi a programnak. Egy gombnyomással telepíthető a gépen lévő Thunderbirdbe (a szerver címe és a token automatikusan beállítódik).' }),
    lines,
    st.thunderbirdRunning ? messageList([], ['A Thunderbird most fut: a telepítés után zárd be teljesen és indítsd újra.']) : null,
    st.error ? messageList([st.error]) : null,
    el('div', { class: 'row' }, button, st.needsElevation ? el('span', { class: 'muted small', text: 'A Windows rendszergazdai jóváhagyást fog kérni.' }) : null),
    result);
}

/** Per-rule CSV file name and mode (rule.yaml output.file / output.mode), saved one rule at a time. */
function outputRules(rules, folder) {
  const usable = rules.filter((r) => !r.isBase && r.valid);
  const entries = [];
  const actions = { save: async () => (await Promise.all(entries.map((e) => e.save()))).flat(), setFolder: (value) => { folder = value; entries.forEach((e) => e.update()); }, isDirty: () => entries.some((e) => e.isDirty()) };
  if (!usable.length) return { ...actions, node: el('p', { class: 'muted', text: 'Nincs érvényes szabály.' }) };
  const example = (pattern) => {
    const now = new Date();
    const pad = (n) => String(n).padStart(2, '0');
    return pattern.replaceAll('{yyyy}', String(now.getFullYear())).replaceAll('{MM}', pad(now.getMonth() + 1)).replaceAll('{dd}', pad(now.getDate()))
      .replaceAll('{jobId}', '<feladat-azonosító>');
  };
  const rows = usable.map((rule) => {
    const mode = el('select', { 'aria-label': `${rule.name}: mód` },
      el('option', { value: 'append', text: 'Egy közös fájl' }), el('option', { value: 'per_job', text: 'Levelenként egy fájl' }));
    mode.value = rule.outputMode ?? 'append';
    const file = el('input', { type: 'text', value: rule.outputFile ?? '', 'aria-label': `${rule.name}: fájlnév`, spellcheck: 'false' });
    const preview = el('div', { class: 'small muted' });
    const status = el('div', { class: 'small' });
    const update = () => {
      const sep = folder.includes('\\') ? '\\' : '/';
      preview.textContent = `Pl.: ${folder}${folder.endsWith(sep) ? '' : sep}${example(file.value.replaceAll('{ruleId}', rule.id))}`;
    };
    file.addEventListener('input', update);
    update();
    let stored = [mode.value, file.value];
    const write = async () => {
      status.textContent = '';
      const next = [mode.value, file.value];
      try {
        const r = await api('POST', `/rules/${encodeURIComponent(rule.folder)}/output`, { mode: next[0], file: next[1] });
        stored = next;
        status.append(messageList([], r.warnings ?? [], 'Mentve.'));
        return [];
      } catch (error) {
        const errors = (error.body?.errors ?? [error.message]).map((e) => e.replaceAll("az 'output.file'", 'a CSV fájl neve').replaceAll("Az 'output.file'", 'A CSV fájl neve'));
        status.append(messageList(errors));
        return errors.map((e) => `${rule.name}: ${e}`);
      }
    };
    const isDirty = () => stored[0] !== mode.value || stored[1] !== file.value;
    entries.push({ update, isDirty, save: async () => (isDirty() ? write() : []) });
    const save = el('button', { type: 'button', onclick: write }, 'Mentés');
    return el('tr', {},
      el('td', {}, el('strong', { text: rule.name ?? rule.folder }), rule.enabled ? null : el('div', { class: 'small muted', text: 'kikapcsolva' })),
      el('td', {}, mode),
      el('td', {}, file, preview, status),
      el('td', {}, save));
  });
  const node = el('div', {},
    el('div', { class: 'table-wrap' }, el('table', { class: 'output-rules' },
      el('thead', {}, el('tr', {}, ...['Szabály', 'Mód', 'Fájlnév', ''].map((h) => el('th', { text: h })))),
      el('tbody', {}, rows))),
    el('p', { class: 'muted small', text: 'Helyettesítők a fájlnévben: {yyyy} év, {MM} hónap, {dd} nap, {ruleId} a szabály azonosítója, {jobId} a feladat azonosítója (levelenkénti fájlhoz). Mappát nem tartalmazhat.' }));
  return { ...actions, node };
}

// ---------- Teljesítmény ----------

const SVG_NS = 'http://www.w3.org/2000/svg';
function svg(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, String(v));
  return node;
}

/** Line chart of percentages over the last 15 minutes; series: [{ label, cls, values: [{ t, v }] }]. */
function lineChart(series, width, windowMs = 15 * 60 * 1000) {
  const W = Math.max(280, Math.round(width || 720)), H = 190, L = 34, B = 20, T = 8;
  const root = svg('svg', { viewBox: `0 0 ${W} ${H}`, class: 'chart', role: 'img', 'aria-label': 'Terhelés az elmúlt 15 percben' });
  const now = Date.now();
  const x = (t) => L + (W - L - 6) * (1 - Math.min(windowMs, now - t) / windowMs);
  const y = (v) => T + (H - T - B) * (1 - v / 100);
  for (const v of [0, 25, 50, 75, 100]) {
    root.append(svg('line', { x1: L, x2: W - 6, y1: y(v), y2: y(v), class: 'grid' }));
    const label = svg('text', { x: L - 6, y: y(v) + 4, class: 'axis', 'text-anchor': 'end' });
    label.textContent = `${v}%`;
    root.append(label);
  }
  for (const [mins, anchor] of [[15, 'start'], [10, 'middle'], [5, 'middle'], [0, 'end']]) {
    const label = svg('text', { x: x(now - mins * 60000), y: H - 4, class: 'axis', 'text-anchor': anchor });
    label.textContent = mins ? `-${mins} perc` : 'most';
    root.append(label);
  }
  for (const s of series) {
    const points = s.values.filter((p) => p.v !== null && p.v !== undefined && now - p.t <= windowMs).map((p) => `${x(p.t).toFixed(1)},${y(Math.max(0, Math.min(100, p.v))).toFixed(1)}`);
    if (points.length > 1) root.append(svg('polyline', { points: points.join(' '), class: `line ${s.cls}` }));
  }
  return root;
}

async function renderPerf(container) {
  const cards = el('div', { class: 'grid-cards' });
  const warnings = el('div');
  const chartBox = el('div', { class: 'card' });
  const lower = el('div', { class: 'split-perf' });
  container.append(
    el('div', { class: 'page-header' }, el('div', {}, el('h1', { text: 'Teljesítmény' }),
      el('p', { class: 'muted', text: 'A gép terhelése és az AI sebessége élőben: az elmúlt 15 perc, 2 másodpercenként frissül.' }))),
    warnings, cards, chartBox, lower);

  let drawnLower = null;
  async function refresh() {
    const r = await api('GET', '/perf');
    if (!container.isConnected) return;
    const cur = r.current ?? {};
    const memPct = cur.memoryUsedGb && cur.memoryTotalGb ? Math.round((cur.memoryUsedGb / cur.memoryTotalGb) * 100) : null;
    const gpuDev = (r.hardware.gpus ?? []).find((g) => g.discrete) ?? (r.hardware.gpus ?? [])[0];
    const loaded = r.ollama.loaded ?? [];
    const PLACE = { cpu: 'processzoron fut', gpu: 'videókártyán fut', vegyes: 'részben videókártyán, részben processzoron' };
    cards.textContent = '';
    cards.append(
      statCard('Processzor', (cur.cpu ?? 0) > 90 ? 'warn' : 'ok', cur.cpu !== null && cur.cpu !== undefined ? `${Math.round(cur.cpu)}%` : '–', `${r.hardware.cpuName ?? ''}, ${r.hardware.logicalCores} szál`),
      statCard('Memória', (memPct ?? 0) > 90 ? 'warn' : 'ok', memPct !== null ? `${memPct}%` : '–',
        cur.memoryTotalGb ? `${cur.memoryUsedGb.toLocaleString('hu-HU', { maximumFractionDigits: 1 })} / ${Math.round(cur.memoryTotalGb)} GB használatban` : ''),
      statCard('Videókártya', 'ok', r.gpuMeasurable && cur.gpu !== null && cur.gpu !== undefined ? `${Math.round(cur.gpu)}%` : 'nem mérhető',
        gpuDev ? `${gpuDev.name}${gpuDev.dedicatedVramGb ? `, ${gbText(gpuDev.dedicatedVramGb)}` : ''}${gpuDev.discrete ? '' : ' (integrált)'}` : 'nincs adat'),
      statCard('AI modell', r.provider === 'ollama' && !r.ollama.reachable ? 'error' : 'ok',
        loaded.length ? loaded.map((m) => m.name).join(', ') : (r.model || providerName(r.provider)),
        loaded.length ? loaded.map((m) => `${gbText(m.sizeGb)}, ${PLACE[m.placement] ?? m.placement}`).join('; ')
          : r.provider === 'ollama' ? (r.ollama.reachable ? 'nincs betöltve (a következő levélnél töltődik be)' : 'az Ollama nem érhető el') : providerName(r.provider)));

    warnings.textContent = '';
    if (r.warnings.length) warnings.append(el('div', { class: 'banner warn' }, el('div', {}, el('strong', { text: 'Figyelem' }), messageList([], r.warnings))));

    const t = (p) => new Date(p.t).getTime();
    chartBox.textContent = '';
    chartBox.append(el('div', { class: 'row' }, el('h2', { text: 'Terhelés' }), el('span', { class: 'spacer' }),
      el('span', { class: 'legend cpu', text: 'Processzor' }), el('span', { class: 'legend mem', text: 'Memória' }),
      r.gpuMeasurable ? el('span', { class: 'legend gpu', text: 'Videókártya' }) : null),
      lineChart([
        { cls: 'cpu', values: r.samples.map((p) => ({ t: t(p), v: p.cpu })) },
        { cls: 'mem', values: r.samples.map((p) => ({ t: t(p), v: p.mem && p.memTotal ? (p.mem / p.memTotal) * 100 : null })) },
        { cls: 'gpu', values: r.samples.map((p) => ({ t: t(p), v: p.gpu })) },
      ], chartBox.clientWidth));

    const st = r.stats;
    const statLine = [
      `Ma ${st.todayCount} levél`,
      st.todayAvgSeconds ? `átlagosan ${seconds(st.todayAvgSeconds * 1000)} egy levél` : null,
      st.avgTokensPerSecond ? `átlag ${st.avgTokensPerSecond.toLocaleString('hu-HU')} token/mp` : null,
      st.slowest ? `leglassabb: ${seconds(st.slowest.seconds * 1000)} (${st.slowest.subject ?? ''})` : null,
    ].filter(Boolean).join(', ');
    // Only when something new finished: a table scrolled sideways must stay where it is.
    const state = JSON.stringify([r.jobs, r.stats, r.hardware]);
    if (state === drawnLower) return;
    drawnLower = state;
    lower.textContent = '';
    lower.append(
      el('div', { class: 'card' }, el('h2', { text: 'Feldolgozási sebesség' }), el('p', { class: 'muted small', text: statLine }),
        r.jobs.length ? el('div', { class: 'table-wrap' }, el('table', { class: 'perf' },
          el('colgroup', {}, ['c-date', 'c-letter', 'c-model', 'c-time', 'c-speed', 'c-tokens'].map((c) => el('col', { class: c }))),
          el('thead', {}, el('tr', {}, ...['Befejeződött', 'Tárgy', 'Modell', 'Idő', 'Token/mp', 'Tokenek'].map((h) => el('th', { text: h })))),
          el('tbody', {}, r.jobs.map((j) => el('tr', {},
            el('td', { class: 'nowrap', title: formatDate(j.finishedAt), text: shortDate(j.finishedAt) }),
            el('td', {}, el('span', { class: 'ellipsis', title: j.subject ?? '', text: j.subject ?? '' })),
            el('td', {}, el('span', { class: 'ellipsis', title: j.model ?? '', text: j.model ?? '–' })),
            el('td', { class: 'num nowrap', text: seconds(j.seconds * 1000) }),
            el('td', { class: 'num', text: j.tokensPerSecond ? j.tokensPerSecond.toLocaleString('hu-HU') : '–' }),
            el('td', { class: 'num nowrap', text: j.outputTokens ? `${j.promptTokens ?? '?'} + ${j.outputTokens}` : '–' })))))) : el('p', { class: 'empty', text: 'Még nincs feldolgozott levél.' })),
      el('div', { class: 'card' }, el('h2', { text: 'A gép' }), el('dl', { class: 'meta' },
        ...meta('Processzor', `${r.hardware.cpuName ?? '–'} (${r.hardware.logicalCores} szál)`),
        ...meta('Memória', `${Math.round(r.hardware.totalRamGb)} GB`),
        ...meta('Videókártya', (r.hardware.gpus ?? []).length ? r.hardware.gpus.map((g) => `${g.name}${g.dedicatedVramGb ? ` (${gbText(g.dedicatedVramGb)})` : ''}${g.discrete ? '' : ' – integrált'}`).join(', ') : '–'),
        ...meta('Szabad hely', r.hardware.freeDiskGb ? `${Math.round(r.hardware.freeDiskGb)} GB` : '–'),
        ...meta('Rendszer', r.hardware.os)),
        el('p', { class: 'muted small', text: 'Melyik modell illik ehhez a géphez: Beállítások › AI telepítése és modellválasztás.' })));
  }

  await refresh();
  every(2000, container, refresh);
}

// ---------- Napló ----------

async function renderLogs(container) {
  const level = el('select', { id: 'log-level', 'aria-label': 'Naplószint' }, el('option', { value: 'DBG', text: 'Debug és fölötte' }), el('option', { value: 'INF', text: 'Információ és fölötte' }),
    el('option', { value: 'WRN', text: 'Figyelmeztetés és hiba' }), el('option', { value: 'ERR', text: 'Csak hibák' }));
  level.value = 'INF';
  const lines = el('select', { id: 'log-lines', 'aria-label': 'Megjelenített sorok száma' }, ['100', '300', '1000'].map((n) => el('option', { value: n, text: `utolsó ${n}` })));
  lines.value = '300';
  const auto = el('input', { type: 'checkbox', id: 'log-auto' });
  const file = el('span', { class: 'muted small' });
  const log = el('div', { class: 'log', role: 'log', tabindex: 0 });
  let run = 0;
  const fit = () => { log.style.maxHeight = `${Math.max(260, window.innerHeight - log.getBoundingClientRect().top - window.scrollY - 28)}px`; };
  window.addEventListener('resize', fit);
  cleanups.push(() => window.removeEventListener('resize', fit));

  async function refresh() {
    const mine = ++run;
    const r = await api('GET', `/logs?level=${level.value}&lines=${lines.value}`);
    if (mine !== run || !container.isConnected) return;
    file.textContent = r.file ? `Fájl: ${r.file}` : 'Még nincs naplófájl.';
    const atBottom = log.scrollTop + log.clientHeight >= log.scrollHeight - 30;
    log.textContent = '';
    for (const entry of r.entries) {
      log.append(el('div', { class: `log-line ${entry.level}` }, el('span', { class: 'time', text: entry.time }), el('span', { class: 'lvl', text: entry.level }),
        el('span', { class: 'src', text: `${entry.source}: ` }), entry.message));
    }
    if (!r.entries.length) log.append(el('div', { class: 'empty', text: 'Nincs megjeleníthető bejegyzés.' }));
    if (atBottom) log.scrollTop = log.scrollHeight;
  }

  const reload = () => refresh().catch((error) => toast(error.message, 'error', 8000));
  level.addEventListener('change', reload);
  lines.addEventListener('change', reload);
  let stopAuto = null;
  auto.addEventListener('change', () => {
    stopAuto?.();
    stopAuto = auto.checked ? every(5000, container, refresh) : null;
  });

  container.append(
    el('div', { class: 'page-header' }, el('div', {}, el('h1', { text: 'Napló' }), file),
      el('div', { class: 'row' }, level, lines, el('label', { class: 'switch' }, auto, 'Automatikus frissítés'), el('button', { type: 'button', onclick: reload }, 'Frissítés'))),
    log);
  await refresh();
  fit();
  log.scrollTop = log.scrollHeight;
}

// ---------- start ----------

(async () => {
  try {
    const session = await api('GET', '/session');
    $('version').textContent = `v${session.version}`;
    $('quit').hidden = !session.canQuit;
    const expiredLink = new URLSearchParams(location.search).get('link') === 'lejart';
    if (expiredLink) history.replaceState(null, '', location.pathname + location.hash);
    if (session.authenticated) showApp();
    else {
      showLogin();
      if (expiredLink) $('login-error').textContent = 'Az indítási link lejárt vagy már felhasználták. Indítsd újra a programot (vagy a Start menü „EfMailAgent kezelőfelület” ikonját), vagy add meg a tokent.';
    }
  } catch {
    showLogin();
  }
})();
