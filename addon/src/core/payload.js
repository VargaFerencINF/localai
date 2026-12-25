// Builds the POST /api/jobs body (CLAUDE.md section 7) from Thunderbird message data. Pure functions only.

/** Canonical Message-ID: wrapped in angle brackets (Thunderbird's headerMessageId has none). */
export function canonicalMessageId(headerMessageId) {
  const id = String(headerMessageId ?? '').trim().replace(/^<|>$/g, '').trim();
  return id ? `<${id}>` : '';
}

/** Longest text that is sent; the exe marks anything it had to cut for review, so nothing gets lost silently. */
export const MAX_TEXT = 400_000;

/**
 * Text and HTML bodies from messages.listInlineTextParts() output. A letter can consist of several text parts (for example
 * with a picture in between); all of them are kept, in order.
 */
export function pickBodies(inlineTextParts) {
  const parts = inlineTextParts ?? [];
  const lower = (p) => String(p.contentType ?? '').toLowerCase();
  const all = (type) => parts.filter((p) => lower(p).startsWith(type)).map((p) => p.content ?? '').filter((c) => c.trim());
  const texts = all('text/plain');
  const htmls = all('text/html');
  return { text: texts.length ? texts.join('\n\n') : null, html: htmls.length ? htmls.join('\n') : null, htmls };
}

const QUANTITIES = new Set(['egy', 'két', 'kettő', 'három', 'négy', 'öt', 'tíz', 'fél', 'db', 'darab', 'csomag', 'doboz', 'tekercs', 'karton', 'kg', 'pár', 'zsák']);

/** Words and numbers that one version has and the other does not; links and picture marks differ by nature. */
function missing(text, other) {
  const tokens = (value) => value.toLowerCase().replace(/<?(?:https?|mailto|tel):[^\s>]+>?|\[(?:cid|image)[^\]]*\]/gu, ' ').match(/\d+(?:[.,]\d+)*|[\p{L}]+/gu) ?? [];
  const left = new Map();
  for (const token of tokens(text)) left.set(token, (left.get(token) ?? 0) + 1);
  return tokens(other).filter((token) => {
    const count = left.get(token) ?? 0;
    left.set(token, count - 1);
    return count <= 0;
  });
}

/** True when everything that can belong to an order (numbers, quantities) in the other version is in the text as well. */
export function covers(text, other) {
  return !missing(text, other).some((token) => /\d/.test(token) || QUANTITIES.has(token));
}

/** The exe marks a letter with this line for review (Processing/JobProcessor.cs): some items may stand in it twice. */
export const BOTH_VERSIONS = '[EfMailAgent: a levél egyszerű és formázott szövege eltér, alább a másik változat. Ami mindkettőben szerepel, az egyszer számít.]';

/** One of two versions of the same letter, or both when each has something that the other lacks. */
export function mergeVersions(plain, rich) {
  if (!plain.trim() || covers(plain, rich)) return plain.trim() ? plain : rich;
  if (covers(rich, plain)) return rich;
  return `${plain}\n\n${BOTH_VERSIONS}\n\n${rich}`;
}

/** At most MAX_TEXT characters, never cutting an emoji in half (the exe refuses half of one). */
export function cutText(value) {
  if (value.length <= MAX_TEXT) return value;
  const last = value.charCodeAt(MAX_TEXT - 1);
  return value.slice(0, last >= 0xd800 && last <= 0xdbff ? MAX_TEXT - 1 : MAX_TEXT);
}

const typeOf = (part) => String(part?.contentType ?? '').toLowerCase().split(';')[0].trim();
const isText = (type) => type === 'text/plain' || type === 'text/html';

function isInlineText(part) {
  return Boolean(part) && !part.name && isText(typeOf(part)) && typeof part.body === 'string';
}

/**
 * Text that Thunderbird 140 takes for an attachment without a name, because the part has a Content-ID (Microsoft 365 writes
 * one). Its content is not listed and has to be read as a file.
 */
export function isHiddenText(part) {
  return Boolean(part) && !part.name && isText(typeOf(part)) && typeof part.body !== 'string'
    && !/^\s*attachment/i.test([part.headers?.['content-disposition'] ?? ''].flat()[0] ?? '');
}

/** All text parts of a messages.getFull() tree in order. */
export function textParts(part, result = []) {
  if (isInlineText(part) || isHiddenText(part)) result.push(part);
  for (const child of part?.parts ?? []) textParts(child, result);
  return result;
}

/**
 * Matches the parts of the tree with listInlineTextParts(), which has the properly decoded text but also lists other kinds
 * (text/x-amp-html, text/calendar). Null when the two do not describe the same parts.
 */
export function matchContents(root, listed) {
  const leaves = textParts(root).filter(isInlineText);
  const texts = listed.filter((p) => isText(typeOf(p)));
  return leaves.length === texts.length && leaves.every((leaf, i) => typeOf(leaf) === typeOf(texts[i]))
    ? new Map(leaves.map((leaf, i) => [leaf, texts[i].content ?? '']))
    : null;
}

/** The text to read by the structure of the letter: versions ("alternative") are merged, parts that follow each other are joined. */
export async function readTree(part, contents, toText) {
  if (contents.has(part)) {
    const content = contents.get(part);
    return typeOf(part) === 'text/html' && content.trim() ? toText(content) : content;
  }
  const texts = [];
  for (const child of part?.parts ?? []) {
    const text = await readTree(child, contents, toText);
    if (text.trim()) texts.push({ text, plain: typeOf(child) === 'text/plain' });
  }
  if (typeOf(part) !== 'multipart/alternative') return texts.map((t) => t.text).join('\n\n');
  const plain = texts.find((t) => t.plain);
  const rich = texts.findLast((t) => t !== plain);
  return plain && rich ? mergeVersions(plain.text, rich.text) : (plain ?? rich)?.text ?? '';
}

/** Bytes of a part as text, in the character set that its header names. */
export async function decodePart(part, file) {
  const charset = /charset\s*=\s*"?([^";\s]+)/i.exec([part.headers?.['content-type'] ?? part.contentType].flat()[0] ?? '')?.[1] ?? 'utf-8';
  const bytes = await file.arrayBuffer();
  try {
    return new TextDecoder(charset).decode(bytes);
  } catch {
    return new TextDecoder().decode(bytes);
  }
}

/** Walks a messages.getFull() MessagePart tree (fallback when listInlineTextParts is unavailable). */
export function collectInlineTextParts(part, result = []) {
  if (!part) return result;
  if (isInlineText(part)) {
    result.push({ contentType: part.contentType, content: part.body });
  }
  for (const child of part.parts ?? []) collectInlineTextParts(child, result);
  return result;
}

/**
 * @param {object} args
 * @param {object} args.header       MessageHeader (headerMessageId, date, author, recipients, subject)
 * @param {object} args.folder       MailFolder (accountId, path)
 * @param {string|null} args.bodyText  plain text body, or the converted HTML body when there is no plain part
 * @param {string|null} args.bodyHtml  HTML body; sent only when there is no plain text part
 * @param {string[]} args.attachmentNames
 * @param {'auto'|'manual'} args.source
 * @param {string} [args.ruleId]     explicit rule (manual submission)
 */
export function buildPayload({ header, folder, bodyText, bodyHtml, attachmentNames, source, ruleId }) {
  const date = header.date instanceof Date ? header.date : header.date ? new Date(header.date) : null;
  const payload = {
    messageId: canonicalMessageId(header.headerMessageId),
    account: folder?.accountId ?? header.folder?.accountId ?? '',
    folder: folder?.path ?? header.folder?.path ?? '',
    receivedAt: date && !Number.isNaN(date.getTime()) ? date.toISOString() : null,
    from: header.author ?? '',
    to: Array.isArray(header.recipients) ? [...header.recipients] : [],
    subject: header.subject ?? '',
    bodyText: bodyText ?? '',
  };
  if (bodyHtml) payload.bodyHtml = bodyHtml;
  payload.attachmentNames = [...(attachmentNames ?? [])];
  payload.source = source;
  if (ruleId) payload.ruleId = ruleId;
  return payload;
}
