// Orchestration of the add-on: new mail, matchers, submissions, outbox, job polling, tags, backfill, context menu.
// Everything Thunderbird-specific comes in through the injected `messenger` object, so the same code runs against
// the real API (src/background.js) and against test/fake-messenger.js in Node. The MV3 background is an event page
// that can be unloaded at any time, so all state lives in storage.local, never in variables.

import { createApi, ApiError } from './api.js';
import { backoffMs } from './backoff.js';
import { loadConfig } from './config.js';
import { htmlToText } from './htmlToText.js';
import { compileMatcher, findBestMatch } from './normalize.js';
import { buildPayload, canonicalMessageId, collectInlineTextParts, cutText, decodePart, isHiddenText, matchContents, MAX_TEXT, mergeVersions, pickBodies, readTree, textParts } from './payload.js';
import { TAGS, hasAiTag, isTerminal, replaceAiTag, tagForStatus } from './tags.js';

export const ALARM_POLL = 'efmailagent-poll';
export const ALARM_MATCHERS = 'efmailagent-matchers';
export const MENU_ROOT = 'efmailagent-submit';
export const MENU_RULE_PREFIX = 'efmailagent-rule:';
export const OUTBOX_LIMIT = 500;
export const HISTORY_LIMIT = 20;
export const PENDING_LIMIT = 500;

export const REVIEW_LIMIT = 200;
const REVIEW_DAYS = 14;
const DAY_MS = 24 * 60 * 60 * 1000;
/** A letter that no rule takes just now is kept this long: the rule may only be broken for a while. */
export const NO_RULE_DAYS = 3;
/** A letter that Thunderbird cannot read is tried again for this long (the mail server may be away). */
export const REREAD_HOURS = 4;

export function createAgent({ messenger, fetch, log = console, now = () => Date.now() }) {
  // Serializes storage read-modify-write sequences within this page instance.
  let chain = Promise.resolve();
  const exclusive = (fn) => {
    const run = chain.then(fn, fn);
    chain = run.catch(() => {});
    return run;
  };

  const info = (...args) => log.info?.('[EfMailAgent]', ...args) ?? log.log?.('[EfMailAgent]', ...args);
  const warn = (...args) => log.warn?.('[EfMailAgent]', ...args);

  async function getState(key, fallback) {
    const result = await messenger.storage.local.get(key);
    return result[key] ?? fallback;
  }

  async function setState(key, value) {
    await messenger.storage.local.set({ [key]: value });
  }

  async function api() {
    return createApi({ fetch, config: await loadConfig(messenger) });
  }

  async function* iterateList(list) {
    let page = list;
    while (page) {
      for (const message of page.messages ?? []) yield message;
      page = page.id ? await messenger.messages.continueList(page.id) : null;
    }
  }

  // ---------- tags ----------

  /** Creates missing AI tags (distinct colors) and returns { name: key }. Reuses a user tag with the same label. */
  async function ensureTags() {
    const existing = await messenger.messages.tags.list();
    const keys = {};
    for (const [name, def] of Object.entries(TAGS)) {
      const found = existing.find((t) => t.key === def.key) ?? existing.find((t) => t.tag === def.tag);
      if (found) {
        keys[name] = found.key;
      } else {
        keys[name] = (await messenger.messages.tags.create(def.key, def.tag, def.color)) ?? def.key;
      }
    }
    await setState('tagKeys', keys);
    return keys;
  }

  async function tagKeys() {
    return (await getState('tagKeys', null)) ?? (await ensureTags());
  }

  /**
   * Thunderbird's own message number changes at every restart and when a letter is moved, so it is only a hint: the letter is
   * recognized by its Message-ID. Without that check a stranger's letter could get the tag.
   */
  async function findLetter(tbMessageIds, messageId) {
    const isIt = (header) => header && (!messageId || canonicalMessageId(header.headerMessageId) === messageId);
    const found = new Map();
    for (const id of [tbMessageIds].flat()) {
      const header = await messenger.messages.get(id).catch(() => null);
      if (isIt(header)) found.set(header.id, header);
    }
    if (found.size === [tbMessageIds].flat().length || !messageId) return [...found.values()];
    const search = async (query) => {
      for await (const hit of iterateList(await messenger.messages.query({ headerMessageId: messageId.slice(1, -1), ...query }))) if (isIt(hit)) found.set(hit.id, hit);
    };
    // Every folder of every account can take long, so the usual places come first.
    const folders = (await watchedFolders()).map((f) => f.id);
    if (folders.length) await search({ folderId: folders });
    if (!found.size) await search({});
    return [...found.values()];
  }

  async function setStatusTag(tbMessageIds, messageId, status) {
    const keys = await tagKeys();
    for (const header of await findLetter(tbMessageIds, messageId)) {
      await messenger.messages.update(header.id, { tags: replaceAiTag(header.tags, Object.values(keys), keys[tagForStatus(status)]) });
    }
  }

  // ---------- matchers & menus ----------

  async function refreshMatchers({ force = false } = {}) {
    const cached = await getState('matchers', null);
    const client = await api();
    const result = await client.matchers(force ? null : cached?.etag);
    if (result.notModified) return { changed: false, matchers: cached };
    const stored = { etag: result.etag, rulesVersion: result.rulesVersion, matchers: result.matchers ?? [], fetchedAt: now() };
    await setState('matchers', stored);
    if (cached?.rulesVersion !== stored.rulesVersion)
      info(`Szabályok frissítve (verzió ${stored.rulesVersion}, ${stored.matchers.length} szabály).`);
    await rebuildMenus(stored.matchers);
    await processPendingMatch();
    // Letters that came while a rule was missing (broken file, switched off) were passed over: they are looked for now.
    const fresh = cached ? stored.matchers.filter((m) => !cached.matchers.some((c) => c.ruleId === m.ruleId)) : [];
    if (fresh.length) await backfill({ matchers: fresh, since: cached.fetchedAt - 10 * 60_000 }).catch((e) => warn(`Pótló keresés sikertelen: ${e.message}`));
    return { changed: true, matchers: stored };
  }

  /** A search that could not run (no rules yet, add-on switched off) is made up for as soon as it can. */
  async function catchUp() {
    if (!(await getState('backfillDue', false)) || !(await getState('matchers', null)) || !(await loadConfig(messenger)).enabled) return;
    await setState('backfillDue', false);
    await backfill();
  }

  async function rebuildMenus(matchers) {
    await messenger.menus.removeAll();
    messenger.menus.create({ id: MENU_ROOT, title: 'Küldés AI feldolgozásra', contexts: ['message_list'] });
    if (!matchers?.length) {
      messenger.menus.create({ id: `${MENU_RULE_PREFIX}`, parentId: MENU_ROOT, title: '(nincs elérhető szabály)', enabled: false, contexts: ['message_list'] });
      return;
    }
    for (const matcher of matchers) {
      messenger.menus.create({ id: `${MENU_RULE_PREFIX}${matcher.ruleId}`, parentId: MENU_ROOT, title: matcher.name || matcher.ruleId, contexts: ['message_list'] });
    }
  }

  // ---------- submission ----------

  async function extractBodies(tbMessageId) {
    const toText = async (html) => (typeof messenger.messengerUtilities?.convertToPlainText === 'function'
      ? messenger.messengerUtilities.convertToPlainText(html)
      : htmlToText(html));
    const full = await messenger.messages.getFull(tbMessageId);
    const parts = typeof messenger.messages.listInlineTextParts === 'function'
      ? await messenger.messages.listInlineTextParts(tbMessageId)
      : collectInlineTextParts(full);
    // Not readable means that the letter is not submitted: a part must not get lost silently.
    const hidden = [];
    for (const part of textParts(full).filter(isHiddenText)) {
      const file = await messenger.messages.getAttachmentFile(tbMessageId, part.partName);
      hidden.push([part, await decodePart(part, file)]);
    }
    const { text, htmls } = pickBodies([...parts, ...hidden.map(([part, content]) => ({ contentType: part.contentType, content }))]);
    const contents = matchContents(full, parts);
    let bodyText = text ?? '';
    if (contents) {
      for (const [part, content] of hidden) contents.set(part, content);
      bodyText = await readTree(full, contents, toText);
    } else {
      for (const html of htmls) bodyText = mergeVersions(bodyText, await toText(html)); // the structure is unknown
    }
    const html = htmls.join('\n');
    return { bodyText: cutText(bodyText), bodyHtml: text === null && html && html.length <= MAX_TEXT ? html : null };
  }

  async function attachmentNames(tbMessageId) {
    try {
      const attachments = await messenger.messages.listAttachments(tbMessageId);
      return attachments.map((a) => a.name).filter(Boolean);
    } catch {
      return [];
    }
  }

  async function createPayload(header, folder, source, ruleId) {
    const bodies = await extractBodies(header.id);
    return buildPayload({ header, folder: folder ?? header.folder, ...bodies, attachmentNames: await attachmentNames(header.id), source, ruleId });
  }

  async function addHistory(entry) {
    const history = await getState('history', []);
    const index = history.findIndex((h) => h.jobId && h.jobId === entry.jobId);
    if (index >= 0) history.splice(index, 1);
    history.unshift(entry);
    await setState('history', history.slice(0, HISTORY_LIMIT));
  }

  async function updateHistoryStatus(jobId, status) {
    const history = await getState('history', []);
    const entry = history.find((h) => h.jobId === jobId);
    if (entry) {
      entry.status = status;
      await setState('history', history);
    }
  }

  const lettersOf = (entry) => entry.tbMessageIds ?? [entry.tbMessageId]; // one number up to 1.8.1

  /** After 200/202: tag the message (only now), remember open jobs for polling. */
  async function accepted(tbMessageId, payload, response) {
    // The exe has the letter now: a tag that cannot be set (moved or deleted message) must not send it again.
    await setStatusTag(tbMessageId, payload.messageId, response.status).catch((e) => warn(`Címke nem állítható: ${payload.subject}: ${e.message}`));
    if (!isTerminal(response.status)) {
      const open = await getState('openJobs', {});
      // The same letter can lie in several folders; every copy gets the final tag.
      const known = open[response.jobId]?.tbMessageIds ?? [];
      open[response.jobId] = { tbMessageIds: [...new Set([...known, tbMessageId])], messageId: payload.messageId, subject: payload.subject, since: now() };
      await setState('openJobs', open);
    } else {
      await watchForRerun(response.jobId, { tbMessageIds: [tbMessageId], messageId: payload.messageId, subject: payload.subject }, response.status);
    }
    await addHistory({ at: now(), jobId: response.jobId, ruleId: response.ruleId, status: response.status, subject: payload.subject, duplicate: Boolean(response.duplicate) });
    info(`Beküldve: ${payload.subject} -> feladat ${response.jobId} (${response.status}${response.duplicate ? ', már ismert' : ''}).`);
  }

  /** A failed or doubtful letter can be run again in the program; its tag has to follow for a while. */
  async function watchForRerun(jobId, letter, status) {
    const watched = await getState('reviewJobs', {});
    delete watched[jobId];
    if (status !== 'done') watched[jobId] = { ...letter, status, since: now() };
    const recent = Object.entries(watched).filter(([, w]) => w.since > now() - REVIEW_DAYS * DAY_MS).slice(-REVIEW_LIMIT);
    await setState('reviewJobs', Object.fromEntries(recent));
  }

  /** A 404 only means something when it comes from the EfMailAgent and not from another program on the port. */
  async function isOurProgram(client) {
    const health = await client.health().catch(() => null);
    return Boolean(health?.version && health.rulesVersion);
  }

  async function checkReruns() {
    const client = await api();
    for (const [id, letter] of Object.entries(await getState('reviewJobs', {}))) {
      const job = await client.job(id);
      if (!job && !(await isOurProgram(client))) return;
      if (job && !isTerminal(job.status)) continue; // running right now
      if (job && job.status !== letter.status) {
        await setStatusTag(lettersOf(letter), letter.messageId, job.status).catch((e) => warn(`Címke nem állítható (${id}): ${e.message}`));
        await updateHistoryStatus(id, job.status);
      }
      if (!job || job.status !== letter.status) await watchForRerun(id, letter, job?.status ?? 'done');
    }
  }

  /** A letter that will not be processed must be visible: tag and history entry. */
  async function notSubmitted(tbMessageId, messageId, subject, reason) {
    warn(`Nem küldhető be: ${subject}: ${reason}`);
    await setStatusTag(tbMessageId, messageId, 'failed').catch(() => {});
    await addHistory({ at: now(), status: 'failed', subject: subject ?? '', error: reason });
  }

  async function enqueueOutbox(tbMessageId, payload, error) {
    const outbox = await getState('outbox', []);
    const waiting = outbox.find((e) => e.payload.messageId === payload.messageId);
    if (waiting) {
      if (payload.source === 'manual') {
        waiting.payload = payload; // the rule chosen by hand counts
        await setState('outbox', outbox);
      }
      return 'queued';
    }
    if (outbox.length >= OUTBOX_LIMIT) {
      warn(`A kimenő sor megtelt (${OUTBOX_LIMIT} levél), ez a levél most nem kerül be: ${payload.subject}. A visszamenőleges keresés később pótolja.`);
      return 'outbox-full';
    }
    outbox.push({ tbMessageId, payload, attempts: 1, addedAt: now(), nextAttemptAt: now() + backoffMs(1), lastError: error.message });
    await setState('outbox', outbox);
    warn(`A levél most nem küldhető be, a kimenő sorba került: ${payload.subject} (${error.message})`);
    return 'queued';
  }

  /** Submits one payload. Returns 'accepted' | 'no-match' | 'rejected' | 'queued' | 'outbox-full'. */
  async function submitPayload(tbMessageId, payload) {
    const client = await api();
    try {
      const response = await client.submit(payload);
      await accepted(tbMessageId, payload, response);
      return 'accepted';
    } catch (error) {
      if (error instanceof ApiError && error.kind === 'rejected') {
        if (error.status === 422 && payload.source !== 'manual') return enqueueOutbox(tbMessageId, payload, error);
        await notSubmitted(tbMessageId, payload.messageId, payload.subject, `az EfMailAgent elutasította (HTTP ${error.status}): ${error.message}`);
        return 'rejected';
      }
      return enqueueOutbox(tbMessageId, payload, error);
    }
  }

  async function submitMessage(header, folder, { source, ruleId } = {}) {
    const payload = await createPayload(header, folder, source ?? 'auto', ruleId);
    if (!payload.messageId) {
      await notSubmitted(header.id, '', header.subject, 'a levélnek nincs Message-ID fejléce');
      return 'rejected';
    }
    return submitPayload(header.id, payload);
  }

  // ---------- matching ----------

  async function compiledMatchers() {
    const cached = await getState('matchers', null);
    if (!cached) return null;
    return cached.matchers.map((matcher) => {
      const compiled = compileMatcher(matcher);
      if (matcher.subjectRegex && !compiled.regex) warn(`A(z) ${matcher.name ?? matcher.ruleId} szabály reguláris kifejezése a Thunderbirdben nem használható: ${matcher.subjectRegex}`);
      return compiled;
    });
  }

  async function isWatched(folder) {
    if (!folder) return false;
    if ((folder.specialUse ?? []).includes('inbox')) return true;
    const config = await loadConfig(messenger);
    return config.watchedFolderIds.includes(folder.id);
  }

  /** New mail arrived before matchers were ever downloaded: remember it until they are. */
  async function rememberPending(header, since) {
    const pending = await getState('pendingMatch', []);
    if (pending.length >= PENDING_LIMIT || pending.some((p) => p.id === header.id)) return;
    pending.push({ id: header.id, messageId: canonicalMessageId(header.headerMessageId), since: since ?? now() });
    await setState('pendingMatch', pending);
  }

  async function processPendingMatch() {
    const pending = await getState('pendingMatch', []);
    if (!pending.length) return;
    await setState('pendingMatch', []);
    const matchers = await compiledMatchers();
    if (!matchers) {
      await setState('pendingMatch', pending);
      return;
    }
    for (const entry of pending) {
      const { id, messageId, since } = typeof entry === 'object' ? entry : { id: entry }; // up to 1.8.0 only the number was stored
      const [header] = messageId ? await findLetter(id, messageId).catch(() => []) : [];
      if (!header || !findBestMatch(header.subject, matchers)) continue;
      await submitMessage(header, header.folder, { source: 'auto' }).catch((e) => (now() - (since ?? 0) < REREAD_HOURS * 3_600_000
        ? rememberPending(header, since)
        : notSubmitted(header.id, messageId, header.subject, `a Thunderbird nem tudja beolvasni (${e.message})`)));
    }
  }

  async function handleCandidate(header, folder) {
    const matchers = await compiledMatchers();
    if (!matchers) {
      await rememberPending(header);
      return 'pending';
    }
    if (!findBestMatch(header.subject, matchers)) return 'no-match';
    return submitMessage(header, folder, { source: 'auto' });
  }

  // ---------- public handlers ----------

  async function onNewMail(folder, messageList) {
    return exclusive(async () => {
      const config = await loadConfig(messenger);
      if (!(await isWatched(folder))) return [];
      if (!config.enabled) {
        await setState('backfillDue', true);
        return [];
      }
      const results = [];
      for await (const header of iterateList(messageList)) {
        try {
          results.push(await handleCandidate(header, folder));
        } catch (error) {
          // One unreadable message must not stop the others; it is tried once more later.
          warn(`A levél most nem olvasható, később újra: ${header.subject}: ${error.message}`);
          await rememberPending(header);
          results.push('pending');
        }
      }
      return results;
    });
  }

  async function flushOutbox() {
    const outbox = await getState('outbox', []);
    if (!outbox.length) return;
    const remaining = [];
    let client = await api();
    let unreachable = false;
    for (const entry of outbox) {
      if (unreachable || entry.nextAttemptAt > now()) {
        remaining.push(entry);
        continue;
      }
      try {
        const response = await client.submit(entry.payload);
        await accepted(entry.tbMessageId, entry.payload, response);
      } catch (error) {
        const waits = error.status === 422 && entry.payload.source !== 'manual' && now() - (entry.addedAt ?? 0) < NO_RULE_DAYS * DAY_MS;
        if (error instanceof ApiError && error.kind === 'rejected' && !waits) {
          await notSubmitted(entry.tbMessageId, entry.payload.messageId, entry.payload.subject, `az EfMailAgent nem fogadta el: ${error.message}`);
          continue;
        }
        entry.attempts += 1;
        entry.nextAttemptAt = now() + backoffMs(entry.attempts);
        entry.lastError = error.message;
        remaining.push(entry);
        unreachable = error.kind === 'unreachable';
        client = await api();
      }
    }
    await setState('outbox', remaining);
  }

  async function pollJobs() {
    const open = await getState('openJobs', {});
    const ids = Object.keys(open);
    if (!ids.length) return;
    const client = await api();
    for (const id of ids) {
      let job;
      try {
        job = await client.job(id);
      } catch {
        return; // exe unreachable: try again on the next alarm
      }
      if (job === null) {
        if (!(await isOurProgram(client))) return;
        // The program has lost the job (its data was deleted): the letter goes in once more.
        const [header] = await findLetter(lettersOf(open[id]), open[id].messageId).catch(() => []);
        delete open[id];
        await setState('openJobs', open);
        if (header) {
          await submitMessage(header, header.folder, { source: 'auto' }).catch((e) => notSubmitted(header.id, '', header.subject, e.message));
          Object.assign(open, await getState('openJobs', {}));
        }
        continue;
      }
      if (isTerminal(job.status)) {
        await setStatusTag(lettersOf(open[id]), open[id].messageId, job.status).catch((e) => warn(`Címke nem állítható (${id}): ${e.message}`));
        await updateHistoryStatus(id, job.status);
        await watchForRerun(id, open[id], job.status);
        info(`Feladat ${id} befejeződött: ${job.status}.`);
        delete open[id];
      }
    }
    await setState('openJobs', open);
  }

  /** Cheap check on every poll: refresh matchers when the exe's rulesVersion changed. */
  async function checkRulesVersion() {
    const client = await api();
    const health = await client.health();
    const cached = await getState('matchers', null);
    if (!cached || cached.rulesVersion !== health.rulesVersion) await refreshMatchers();
  }

  async function onAlarm(alarm) {
    const name = typeof alarm === 'string' ? alarm : alarm?.name;
    return exclusive(async () => {
      if (name === ALARM_MATCHERS) {
        await refreshMatchers().catch((e) => warn(`Szabályok frissítése sikertelen: ${e.message}`));
        await catchUp().catch((e) => warn(`Pótló keresés sikertelen: ${e.message}`));
        await checkReruns().catch(() => {}); // the exe is not reachable: next time
        await processPendingMatch().catch((e) => warn(`A függő levelek beküldése sikertelen: ${e.message}`));
      } else if (name === ALARM_POLL) {
        await checkRulesVersion().catch(() => {});
        await catchUp().catch((e) => warn(`Pótló keresés sikertelen: ${e.message}`));
        await flushOutbox().catch((e) => warn(`Kimenő sor feldolgozása sikertelen: ${e.message}`));
        await pollJobs().catch((e) => warn(`Feladatok lekérdezése sikertelen: ${e.message}`));
      }
    });
  }

  async function watchedFolders() {
    const config = await loadConfig(messenger);
    const inboxes = (await messenger.folders.query({ specialUse: ['inbox'] })).filter((f) => !f.isUnified && !f.isVirtual);
    const extra = [];
    for (const id of config.watchedFolderIds) {
      if (inboxes.some((f) => f.id === id)) continue;
      const folder = await messenger.folders.get(id).catch(() => null);
      if (folder) extra.push(folder);
    }
    return [...inboxes, ...extra];
  }

  /** Startup scan of watched folders for the last N days: matching messages without any AI tag are submitted. */
  async function backfill({ matchers: only = null, since = 0 } = {}) {
    const config = await loadConfig(messenger);
    const none = { scanned: 0, submitted: 0, queued: 0, rejected: 0 };
    if (config.backfillDays <= 0) return { ...none, reason: 'A visszamenőleges keresés ki van kapcsolva (0 nap).' };
    if (!config.enabled) {
      await setState('backfillDue', true);
      return { ...none, reason: 'A bővítmény ki van kapcsolva.' };
    }
    const matchers = only ? only.map(compileMatcher) : await compiledMatchers();
    if (!matchers) {
      await setState('backfillDue', true);
      return { ...none, reason: 'Még nincs szabálylista, mert a program eddig nem volt elérhető. Amint elérhető, a keresés magától lefut.' };
    }
    if (!only) await setState('backfillDue', false);
    const keys = Object.values(await tagKeys());
    const outbox = await getState('outbox', []);
    const fromDate = new Date(Math.max(now() - config.backfillDays * DAY_MS, since));
    const result = { ...none };
    for (const folder of await watchedFolders()) {
      const list = await messenger.messages.query({ folderId: folder.id, fromDate });
      for await (const header of iterateList(list)) {
        result.scanned += 1;
        if (hasAiTag(header.tags, keys) || !findBestMatch(header.subject, matchers)) continue;
        if (outbox.some((e) => e.payload.messageId === canonicalMessageId(header.headerMessageId))) continue;
        try {
          const outcome = await submitMessage(header, folder, { source: 'auto' });
          result[{ accepted: 'submitted', queued: 'queued' }[outcome] ?? 'rejected'] += 1;
        } catch (error) {
          result.rejected += 1;
          warn(`A visszamenőleges keresés kihagyta ezt a levelet: ${header.subject}: ${error.message}`);
        }
      }
    }
    if (result.submitted) info(`Visszamenőleges keresés: ${result.scanned} levél átnézve, ${result.submitted} beküldve.`);
    return result;
  }

  async function onStartup() {
    return exclusive(async () => {
      messenger.alarms.create(ALARM_POLL, { periodInMinutes: 1 });
      messenger.alarms.create(ALARM_MATCHERS, { periodInMinutes: 15 });
      await ensureTags().catch((e) => warn(`A címkék nem hozhatók létre: ${e.message}`));
      const cached = await getState('matchers', null);
      await rebuildMenus(cached?.matchers ?? []).catch(() => {});
      try {
        await refreshMatchers();
      } catch (error) {
        warn(`A szabályok nem tölthetők le (a gyorsítótárazott szabályok maradnak): ${error.message}`);
      }
      await flushOutbox().catch(() => {});
      await backfill().catch((e) => warn(`Visszamenőleges keresés sikertelen: ${e.message}`));
    });
  }

  async function onMenuClicked(clickInfo) {
    const id = String(clickInfo?.menuItemId ?? '');
    if (!id.startsWith(MENU_RULE_PREFIX) || id === MENU_RULE_PREFIX) return [];
    const ruleId = id.slice(MENU_RULE_PREFIX.length);
    return exclusive(async () => {
      const results = [];
      for await (const header of iterateList(clickInfo.selectedMessages)) {
        try {
          results.push(await submitMessage(header, header.folder, { source: 'manual', ruleId }));
        } catch (error) {
          await notSubmitted(header.id, canonicalMessageId(header.headerMessageId), header.subject, `a Thunderbird nem tudja beolvasni (${error.message})`);
          results.push('rejected');
        }
      }
      return results;
    });
  }

  /** Requests from the options page. */
  async function onRuntimeMessage(message) {
    switch (message?.type) {
      case 'refreshMatchers':
        return exclusive(async () => {
          const result = await refreshMatchers({ force: true });
          await catchUp();
          return result;
        });
      case 'backfill':
        return exclusive(() => backfill());
      case 'status':
        return {
          outbox: (await getState('outbox', [])).length,
          openJobs: Object.keys(await getState('openJobs', {})).length,
          matchers: await getState('matchers', null),
        };
      default:
        return undefined;
    }
  }

  /** A folder's id is its path: after a rename or a move the add-on has to follow it. */
  async function onFolderChanged(before, after) {
    return exclusive(async () => {
      const { options = {} } = await messenger.storage.local.get('options');
      const ids = options.watchedFolderIds ?? [];
      if (!ids.some((id) => id === before.id || id.startsWith(`${before.id}/`))) return;
      const watchedFolderIds = ids.map((id) => (id === before.id || id.startsWith(`${before.id}/`) ? after.id + id.slice(before.id.length) : id));
      await messenger.storage.local.set({ options: { ...options, watchedFolderIds } });
      info(`A figyelt mappa új neve: ${after.path}`);
    });
  }

  /** Alarms do not come back by themselves when the add-on was switched off and on. */
  async function ensureAlarms() {
    const names = (await messenger.alarms.getAll()).map((a) => a.name);
    if (!names.includes(ALARM_POLL)) messenger.alarms.create(ALARM_POLL, { periodInMinutes: 1 });
    if (!names.includes(ALARM_MATCHERS)) messenger.alarms.create(ALARM_MATCHERS, { periodInMinutes: 15 });
  }

  return { ensureAlarms, onFolderChanged, onStartup, onNewMail, onAlarm, onMenuClicked, onRuntimeMessage, backfill, flushOutbox, pollJobs, refreshMatchers, ensureTags };
}
