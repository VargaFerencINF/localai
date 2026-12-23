// Writes samples/generated/ (invented master data, 40 .eml letters, expected results). Deterministic: same input, same files.
// Usage: node scripts/generate-samples.mjs
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { items, partners } from './samples/master.mjs';
import { letters } from './samples/letters.mjs';

const out = join(dirname(fileURLToPath(import.meta.url)), '..', 'samples', 'generated');
rmSync(out, { recursive: true, force: true });
mkdirSync(join(out, 'torzs'), { recursive: true });

const csv = (head, rows) => '\uFEFF' + [head, ...rows].map((r) => r.join(';')).join('\r\n') + '\r\n';
writeFileSync(join(out, 'torzs', 'cikkek.csv'), csv(['cikkszam', 'megnevezes', 'egyseg'], items.map((x) => [x.code, x.name, x.unit])));
writeFileSync(join(out, 'torzs', 'partnerek.csv'), csv(['partnerkod', 'nev', 'varos', 'email'], partners.map((x) => [x.code, x.name, x.city, x.email])));

const partnerOf = (l) => partners.find((p) => p.code === l.partner) ?? null;

/** Step 1: the expected result, from the order data only. */
function expected(l) {
  const p = partnerOf(l);
  return {
    kategoria: l.cat,
    elvart: {
      partner: { nev: l.pname !== undefined ? l.pname : p.name, azonosito_a_levelbol: l.pid ?? null, bizonytalan: l.punc ?? false },
      tetelek: l.items.map((x) => ({
        eredeti_szoveg: x.orig.trim(), cikk_leiras: x.desc, cikkszam_a_levelbol: x.code, mennyiseg: x.qty, egyseg: x.unit,
        egysegar: x.price ?? null, penznem: x.cur ?? null, szallitasi_datum: x.date ?? null, bizonytalan: x.unc ?? false, megjegyzes: x.note ?? null,
      })),
      nem_ertelmezett_sorok: l.unread ?? [],
    },
    parositas: {
      partnerkod: l.partner,
      partner_ellenorzendo: l.partner === null,
      tetelek: l.items.map((x) => ({
        cikkszam: x.item, jeloltek: x.cand ?? [], ellenorzendo: x.item === null || x.qty === null || (x.unc ?? false),
      })),
    },
  };
}

/** Step 2: the letter, built from the expected result. */
function body(l, exp) {
  const fill = (t) => t.replace(/\{(\d+)\}/g, (_, n) => l.items[n].orig).replaceAll('{partner}', exp.elvart.partner.nev ?? '');
  if (!l.html) return { type: 'text/plain', text: fill(l.body) };
  const esc = (t) => t.replaceAll('&', '&amp;').replaceAll('<', '&lt;');
  const row = (cells, tag) => `<tr>${cells.map((c) => `<${tag}>${esc(c.trim())}</${tag}>`).join('')}</tr>`;
  return { type: 'text/html', text: `<html><body><p>${esc(l.before)}</p>\n<table border="1">\n${row(l.head, 'th')}\n`
    + l.items.map((x) => row(x.orig.split(' | '), 'td')).join('\n') + `\n</table>\n<p>${esc(fill(l.after)).replaceAll('\n', '<br>')}</p></body></html>` };
}

const word = (t) => (/^[\x20-\x7e]*$/.test(t) ? t
  : (t.match(/.{1,20}/gsu) ?? []).map((part) => `=?UTF-8?B?${Buffer.from(part).toString('base64')}?=`).join('\r\n '));
const days = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
function rfcDate(local) {
  const d = new Date(`${local}:00Z`);
  const n = (v) => String(v).padStart(2, '0');
  return `${days[d.getUTCDay()]}, ${n(d.getUTCDate())} ${months[d.getUTCMonth()]} ${d.getUTCFullYear()} ${n(d.getUTCHours())}:${n(d.getUTCMinutes())}:00 +0100`;
}

for (const l of letters) {
  const exp = expected(l);
  const p = partnerOf(l);
  const [name, address] = l.from ?? (l.fwd ? ['Kitalált Zoltán', 'kitalalt.zoltan@example.com'] : [p.name, p.email]);
  const b = body(l, exp);
  const eml = [
    `From: ${word(name)} <${address}>`, 'To: <rendeles@example.com>', `Subject: ${word(l.subj)}`, `Date: ${rfcDate(l.date)}`,
    `Message-ID: <minta-${l.id}@example.com>`, 'MIME-Version: 1.0', `Content-Type: ${b.type}; charset=utf-8`, 'Content-Transfer-Encoding: 8bit', '',
    ...b.text.split('\n'), '',
  ].join('\r\n');
  writeFileSync(join(out, `${l.id}.json`), JSON.stringify(exp, null, 2) + '\n');
  writeFileSync(join(out, `${l.id}.eml`), eml);
}
console.log(`${items.length} cikk, ${partners.length} partner, ${letters.length} levél: ${out}`);
