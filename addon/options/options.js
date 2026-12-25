// Options page (Hungarian UI). Reads/writes storage.local directly; the background picks changes up on its next run.
import { createApi } from '../src/core/api.js';
import { DEFAULT_OPTIONS, loadConfig, saveOptions } from '../src/core/config.js';

const HOST_PERMISSION = { origins: ['http://127.0.0.1/*'] };
const STATUS_LABELS = {
  queued: 'sorban',
  processing: 'feldolgozás alatt',
  done: 'kész',
  needs_review: 'ellenőrzendő',
  failed: 'hiba',
};

const $ = (id) => document.getElementById(id);

function setStatus(element, text, kind) {
  element.textContent = text;
  element.className = `status ${kind ?? ''}`;
}

async function render() {
  const config = await loadConfig(messenger);
  const managed = config.managed.length > 0;
  $('managed-info').hidden = !managed;
  $('serverUrl').value = config.serverUrl;
  $('token').value = config.token;
  $('serverUrl').readOnly = config.managed.includes('serverUrl');
  $('token').readOnly = config.managed.includes('token');
  $('enabled').checked = config.enabled;
  $('backfillDays').value = String(config.backfillDays);
  await renderFolders(config.watchedFolderIds);
  await renderHistory();
  $('permission-box').hidden = await messenger.permissions.contains(HOST_PERMISSION);
}

async function renderFolders(selected) {
  const container = $('folders');
  container.textContent = '';
  const [accounts, folders] = await Promise.all([messenger.accounts.list(false), messenger.folders.query({})]);
  const accountNames = Object.fromEntries(accounts.map((a) => [a.id, a.name]));
  const usable = folders.filter((f) => !f.isRoot && !f.isVirtual && !f.isUnified && !f.isTag);
  let lastAccount = null;
  for (const folder of usable.sort((a, b) => `${a.accountId}${a.path}`.localeCompare(`${b.accountId}${b.path}`))) {
    if (folder.accountId !== lastAccount) {
      const heading = document.createElement('div');
      heading.className = 'account';
      heading.textContent = accountNames[folder.accountId] ?? folder.accountId;
      container.append(heading);
      lastAccount = folder.accountId;
    }
    const isInbox = (folder.specialUse ?? []).includes('inbox');
    const label = document.createElement('label');
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.value = folder.id;
    box.checked = isInbox || selected.includes(folder.id);
    box.disabled = isInbox;
    label.append(box, document.createTextNode(isInbox ? `${folder.path} (mindig figyelt)` : folder.path));
    container.append(label);
  }
  if (!usable.length) container.textContent = 'Nincs elérhető mappa.';
  // Kept until somebody decides: the account may only be away for now.
  for (const id of selected.filter((s) => !folders.some((f) => f.id === s))) {
    const label = document.createElement('label');
    label.className = 'status error';
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.value = id;
    box.checked = true;
    label.append(box, document.createTextNode(`${id.replace(/^[^:]*:\/\//, '')} (ez a mappa már nincs meg, nem figyelem)`));
    container.append(label);
  }
}

async function renderHistory() {
  const { history = [], outbox = [], openJobs = {} } = await messenger.storage.local.get(['history', 'outbox', 'openJobs']);
  const body = $('history');
  body.textContent = '';
  if (!history.length) {
    const row = body.insertRow();
    const cell = row.insertCell();
    cell.colSpan = 4;
    cell.className = 'muted';
    cell.textContent = 'Még nem volt beküldés.';
  }
  for (const entry of history) {
    const row = body.insertRow();
    row.insertCell().textContent = new Date(entry.at).toLocaleString('hu-HU');
    const subject = row.insertCell();
    subject.textContent = entry.subject;
    if (entry.error) {
      const reason = document.createElement('div');
      reason.className = 'muted';
      reason.textContent = entry.error;
      subject.append(reason);
    }
    row.insertCell().textContent = entry.ruleId ?? '';
    const badge = document.createElement('span');
    badge.className = `badge ${entry.status}`;
    badge.textContent = STATUS_LABELS[entry.status] ?? entry.status;
    row.insertCell().append(badge);
  }
  $('queue-info').textContent =
    `Feldolgozásra vár: ${Object.keys(openJobs).length} levél. Kimenő sorban (az EfMailAgent nem volt elérhető): ${outbox.length} levél.`;
}

$('test').addEventListener('click', async () => {
  setStatus($('test-result'), 'Kapcsolódás…');
  try {
    const config = { ...(await loadConfig(messenger)), serverUrl: $('serverUrl').value.replace(/\/+$/, ''), token: $('token').value };
    const health = await createApi({ fetch, config }).health();
    const llm = health.llmReachable ? 'az AI elérhető' : 'az AI NEM érhető el';
    setStatus($('test-result'), `Kapcsolat rendben (EfMailAgent ${health.version}, ${llm}, sorban: ${health.queueLength}).`,
      health.llmReachable ? 'ok' : 'warn');
  } catch (error) {
    setStatus($('test-result'), error.message, 'error');
  }
});

$('grant').addEventListener('click', async () => {
  const granted = await messenger.permissions.request(HOST_PERMISSION);
  $('permission-box').hidden = granted;
});

$('save').addEventListener('click', async () => {
  const config = await loadConfig(messenger);
  const url = $('serverUrl').value.trim();
  if (!config.managed.includes('serverUrl') && url && !/^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?\/?$/.test(url)) {
    setStatus($('save-result'), 'Nincs mentve. A szerver címe ilyen legyen: http://127.0.0.1:47811', 'error');
    return;
  }
  const days = Number.parseInt($('backfillDays').value, 10);
  const options = {
    enabled: $('enabled').checked,
    backfillDays: Number.isFinite(days) ? Math.max(0, Math.min(60, days)) : DEFAULT_OPTIONS.backfillDays,
    watchedFolderIds: [...document.querySelectorAll('#folders input:checked:not(:disabled)')].map((i) => i.value),
  };
  if (!config.managed.includes('serverUrl')) options.serverUrl = $('serverUrl').value.trim() || DEFAULT_OPTIONS.serverUrl;
  if (!config.managed.includes('token')) options.token = $('token').value.trim();
  await saveOptions(messenger, options);
  const corrected = String(options.backfillDays) !== $('backfillDays').value.trim();
  $('backfillDays').value = String(options.backfillDays);
  setStatus($('save-result'), corrected ? `Mentve. A visszamenőleges keresés ${options.backfillDays} nap lett (0 és 60 között lehet).` : 'Mentve.', 'ok');
  messenger.runtime.sendMessage({ type: 'refreshMatchers' }).catch(() => {});
});

$('refresh').addEventListener('click', renderHistory);
$('rescan').addEventListener('click', async () => {
  setStatus($('rescan-result'), 'Keresés…');
  const result = await messenger.runtime.sendMessage({ type: 'backfill' }).catch(() => null);
  await renderHistory();
  if (result?.reason) setStatus($('rescan-result'), result.reason, 'warn');
  else if (result) {
    const notes = [`Átnézve: ${result.scanned} levél, beküldve: ${result.submitted}.`];
    if (result.queued) notes.push(`${result.queued} levél a kimenő sorban vár, mert a program nem érhető el, vagy most nincs rá szabály.`);
    if (result.rejected) notes.push(`${result.rejected} levél nem küldhető be, az okot az előzmények mutatják.`);
    setStatus($('rescan-result'), notes.join(' '), result.rejected || result.queued ? 'warn' : 'ok');
  }
  else setStatus($('rescan-result'), 'A keresés nem sikerült. Fut az EfMailAgent?', 'error');
});

$('style').append(window.EfTheme.picker());

render().catch((error) => setStatus($('test-result'), `Hiba a beállítások betöltésekor: ${error.message}`, 'error'));
