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

/** True when the text already says (nearly) all that the other version of it says. */
export function covers(text, other) {
  const words = (value) => value.toLowerCase().match(/[\p{L}\d]+/gu) ?? [];
  const known = new Set(words(text));
  const wanted = words(other);
  return wanted.length === 0 || wanted.filter((w) => known.has(w)).length / wanted.length >= 0.9;
}

/** At most MAX_TEXT characters, never cutting an emoji in half (the exe refuses half of one). */
export function cutText(value) {
  if (value.length <= MAX_TEXT) return value;
  const last = value.charCodeAt(MAX_TEXT - 1);
  return value.slice(0, last >= 0xd800 && last <= 0xdbff ? MAX_TEXT - 1 : MAX_TEXT);
}

/**
 * The text parts to read, chosen by the structure of the letter: of "alternative" versions one is taken, parts that stand
 * one after the other are all taken. `contents` are the parts of listInlineTextParts() (properly decoded); null when the two
 * do not describe the same parts.
 */
export function chooseParts(root, contents) {
  const leaves = [];
  const walk = (part) => {
    const type = String(part?.contentType ?? '').toLowerCase();
    if (isInlineText(part, type)) {
      leaves.push(type.split(';')[0].trim());
      const content = contents[leaves.length - 1]?.content ?? '';
      return content.trim() ? [{ html: type.startsWith('text/html'), content }] : [];
    }
    const versions = (part?.parts ?? []).map(walk).filter((v) => v.length);
    if (!type.startsWith('multipart/alternative')) return versions.flat();
    const plain = versions.find((v) => v.every((p) => !p.html));
    const rich = versions.findLast((v) => v !== plain) ?? plain ?? [];
    // "This letter can only be read as HTML" is not the letter.
    return plain && size(plain) * 3 >= size(rich) ? plain : rich;
  };
  const chosen = walk(root);
  const listed = contents.map((c) => String(c.contentType ?? '').toLowerCase().split(';')[0].trim());
  return leaves.length === listed.length && leaves.every((type, i) => type === listed[i]) ? chosen : null;
}

const size = (parts) => parts.reduce((sum, p) => sum + p.content.replace(/<(style|script|head)\b[\s\S]*?<\/\1\s*>|<[^>]+>|\s+/gi, '').length, 0);

function isInlineText(part, type) {
  return Boolean(part) && !part.name && (type.startsWith('text/plain') || type.startsWith('text/html')) && typeof part.body === 'string';
}

/** Walks a messages.getFull() MessagePart tree (fallback when listInlineTextParts is unavailable). */
export function collectInlineTextParts(part, result = []) {
  if (!part) return result;
  const type = String(part.contentType ?? '').toLowerCase();
  if (isInlineText(part, type)) {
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
