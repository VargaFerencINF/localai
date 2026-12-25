// Fallback HTML to plain text conversion, used only when messengerUtilities.convertToPlainText is not available
// (Thunderbird before 140). Mirrors the exe's Email/HtmlToText.cs closely enough for extraction purposes.

const ENTITIES = {
  amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ',
  aacute: 'á', Aacute: 'Á', eacute: 'é', Eacute: 'É', iacute: 'í', Iacute: 'Í', oacute: 'ó', Oacute: 'Ó', uacute: 'ú', Uacute: 'Ú', ouml: 'ö', Ouml: 'Ö', uuml: 'ü', Uuml: 'Ü', auml: 'ä', Auml: 'Ä', acirc: 'â', Acirc: 'Â', ecirc: 'ê', Ecirc: 'Ê',
  icirc: 'î', Icirc: 'Î', ocirc: 'ô', Ocirc: 'Ô', ucirc: 'û', Ucirc: 'Û', agrave: 'à', Agrave: 'À', egrave: 'è', Egrave: 'È', ccedil: 'ç', Ccedil: 'Ç', szlig: 'ß', otilde: 'õ', Otilde: 'Õ', odblac: 'ő', Odblac: 'Ő', udblac: 'ű', Udblac: 'Ű',
  ndash: '–', mdash: '—', hellip: '…', bdquo: '„', ldquo: '“', rdquo: '”', lsquo: '‘', rsquo: '’', laquo: '«', raquo: '»', euro: '€', deg: '°', times: '×', middot: '·', bull: '•', frac12: '½', frac14: '¼', frac34: '¾', sup3: '³', micro: 'µ', permil: '‰', trade: '™', sect: '§', sbquo: '‚', prime: '′', Prime: '″', ensp: ' ', emsp: ' ', thinsp: ' ', rarr: '→', asymp: '≈', le: '≤', ge: '≥', minus: '−', divide: '÷', sup2: '²', Oslash: 'Ø', oslash: 'ø', plusmn: '±', shy: '', zwnj: '', copy: '©', reg: '®',
};

/** Codes 128-159 mean Windows-1252 characters in HTML; impossible codes must not stop the whole letter. */
const WINDOWS = '€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ';
function codePoint(value) {
  if (!(value > 0 && value <= 0x10ffff) || (value >= 0xd800 && value <= 0xdfff)) return ' ';
  return value >= 128 && value <= 159 ? WINDOWS[value - 128] : String.fromCodePoint(value);
}

function decodeEntities(text) {
  return text.replace(/&(#x[0-9a-f]+|#[0-9]+|[a-z]+[0-9]*);/gi, (all, code) => {
    if (code[0] === '#') {
      const value = code[1] === 'x' || code[1] === 'X' ? parseInt(code.slice(2), 16) : parseInt(code.slice(1), 10);
      return codePoint(value);
    }
    return ENTITIES[code] ?? ENTITIES[code.toLowerCase()] ?? all;
  });
}

export function htmlToText(html) {
  if (!html || !html.trim()) return '';
  let text = html.replace(/\r\n?/g, '\n');
  text = text.replace(/<(script|style|head|title)\b[^>]*>[\s\S]*?<\/\1\s*>/gi, '');
  text = text.replace(/<!--[\s\S]*?-->/g, '');
  text = text.replace(/\n/g, ' ');
  text = text.replace(/<br\s*\/?>/gi, '\n');
  text = text.replace(/<li\b[^>]*>/gi, '\u0001- ');
  text = text.replace(/<\/t[dh]\s*>/gi, '\t');
  text = text.replace(/<\/?p\b[^>]*>/gi, '\u0002');
  text = text.replace(/<\/?(div|tr|li|ul|ol|table|h[1-6]|blockquote|pre|section|article|header|footer)\b[^>]*>/gi, '\u0001');
  text = text.replace(/[\u0001\u0002][\u0001\u0002 \t]*/g, (run) => {
    const marker = run.replace(/[ \t]+$/, '');
    return (marker.includes('\u0002') ? '\n\n' : '\n') + run.slice(marker.length);
  });
  text = text.replace(/<[^>]+>/g, '');
  text = decodeEntities(text);
  text = text.split('\n').map((line) => line.replace(/[ \t\u00A0]+/g, ' ').trim()).join('\n');
  return text.replace(/\n{3,}/g, '\n\n').trim();
}
