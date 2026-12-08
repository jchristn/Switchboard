// Pseudo-locales built from the English catalog, for testing layout and finding untranslated text.
//
//   en-XA  accented and about 40% longer, wrapped in ⟦ ⟧: "Save" becomes "⟦Šåṽé ~~⟧". Text without the
//          brackets on screen did not come from the catalog, and the extra length shows clipped labels.
//   ar-XB  right-to-left: every string is wrapped in RLE/PDF bidi marks and the document `dir` is `rtl`,
//          so mirrored layout and bidi bugs show up without reading Arabic.
//
// Interpolation ({{name}}), nesting ($t(key)), and markup (<0>, </0>) are left untouched so the strings
// still work. Pseudo-locales are registered in development and test builds only (see ./index.js) and
// are not offered in the language selector. Open the dashboard with ?lang=en-XA or ?lang=ar-XB.

export const PSEUDO_LOCALES = [
  { code: 'en-XA', dir: 'ltr', mode: 'expand' },
  { code: 'ar-XB', dir: 'rtl', mode: 'bidi' },
];

export const PSEUDO_OPEN = '⟦';
export const PSEUDO_CLOSE = '⟧';
const RLE = '‫';
const PDF = '‬';

const ACCENTS = {
  a: 'å', b: 'ƀ', c: 'ç', d: 'ð', e: 'é', f: 'ƒ', g: 'ĝ', h: 'ĥ', i: 'î', j: 'ĵ', k: 'ķ', l: 'ļ', m: 'ɱ',
  n: 'ñ', o: 'ö', p: 'þ', q: 'ǫ', r: 'ŕ', s: 'š', t: 'ţ', u: 'û', v: 'ṽ', w: 'ŵ', x: 'ẋ', y: 'ý', z: 'ž',
  A: 'Å', B: 'Ɓ', C: 'Ç', D: 'Ð', E: 'É', F: 'Ƒ', G: 'Ĝ', H: 'Ĥ', I: 'Î', J: 'Ĵ', K: 'Ķ', L: 'Ļ', M: 'Ṁ',
  N: 'Ñ', O: 'Ö', P: 'Þ', Q: 'Ǫ', R: 'Ŕ', S: 'Š', T: 'Ţ', U: 'Û', V: 'Ṽ', W: 'Ŵ', X: 'Ẋ', Y: 'Ý', Z: 'Ž',
};

// Pieces of a message that must survive unchanged: {{value}}, $t(key), and <tag> / </tag>.
const PROTECTED = /(\{\{[^}]*\}\}|\$t\([^)]*\)|<\/?\w+\s*\/?>)/g;

function accent(text) {
  return text.replace(/[A-Za-z]/g, (ch) => ACCENTS[ch] || ch);
}

/**
 * Pseudo-localizes one message.
 * @param {string} value English text.
 * @param {'expand'|'bidi'} mode `expand` accents and lengthens; `bidi` wraps in right-to-left embedding marks.
 * @returns {string} The pseudo-localized text, with placeholders unchanged.
 */
export function pseudoLocalize(value, mode = 'expand') {
  if (typeof value !== 'string' || value.length === 0) return value;
  if (mode === 'bidi') return `${RLE}${value}${PDF}`;
  const parts = value.split(PROTECTED);
  const body = parts.map((part, i) => (i % 2 === 1 ? part : accent(part))).join('');
  const visible = value.replace(PROTECTED, '').length;
  const padding = '~'.repeat(Math.max(1, Math.ceil(visible * 0.4)));
  return `${PSEUDO_OPEN}${body} ${padding}${PSEUDO_CLOSE}`;
}

/**
 * Builds a pseudo catalog with the same shape and keys as the source catalog.
 * @param {object} catalog Source catalog (normally English).
 * @param {'expand'|'bidi'} mode See {@link pseudoLocalize}.
 * @returns {object} A new catalog; the source is not modified.
 */
export function buildPseudoCatalog(catalog, mode = 'expand') {
  const out = {};
  for (const [key, value] of Object.entries(catalog)) {
    out[key] = value && typeof value === 'object' ? buildPseudoCatalog(value, mode) : pseudoLocalize(value, mode);
  }
  return out;
}

/**
 * Pseudo-locale resources for i18next, keyed by locale code.
 * @param {object} base Source catalog (normally English).
 * @returns {object} `{ 'en-XA': { translation }, 'ar-XB': { translation } }`.
 */
export function pseudoResources(base) {
  return Object.fromEntries(PSEUDO_LOCALES.map((p) => [p.code, { translation: buildPseudoCatalog(base, p.mode) }]));
}
