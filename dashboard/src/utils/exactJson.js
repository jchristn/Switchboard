// JSON that keeps what JavaScript numbers lose. OpenAPI schemas and examples are stored by the server exactly as
// given, and they hold values such as the int64 maximum (9223372036854775807) or 1.0 that a JavaScript number would
// change. Such a number is kept as a marked string holding its source text and written back as that text.

const NUMBER_MARK = '\u0000number:';
const TEXT_MARK = '\u0000text';
const MARKED_NUMBER = /"\\u0000number:(-?\d[\d.eE+-]*)"/g;

// Browsers without source text access (JSON.parse reviver context) keep the plain number.
function reviveExact(key, value, context) {
  if (typeof value !== 'number' || typeof context?.source !== 'string') return value;
  return String(value) === context.source ? value : NUMBER_MARK + context.source;
}

/** Parse JSON, keeping the source text of every number a JavaScript number would change. Throws like JSON.parse. */
export function parseExact(text) {
  return JSON.parse(text, reviveExact);
}

/** JSON text of a value, with the numbers kept by parseExact written as they were read. */
export function stringifyExact(value, indent) {
  const text = JSON.stringify(value, null, indent);
  return text === undefined ? text : text.replace(MARKED_NUMBER, '$1');
}

// Response members whose values are schemas or examples: an endpoint's documentation, and the OpenApi settings' schemas.
function isExactMember(parentKey, key) {
  return key === 'OpenApiDocumentation' || (parentKey === 'OpenApi' && key === 'Schemas');
}

function graft(plain, exact, parentKey) {
  if (plain === null || typeof plain !== 'object') return;
  Object.keys(plain).forEach((key) => {
    if (isExactMember(parentKey, key)) plain[key] = exact[key];
    else graft(plain[key], exact[key], Array.isArray(plain) ? parentKey : key);
  });
}

/** Parse a server response: schemas and examples exactly, everything else with plain numbers. */
export function parseServerJson(text) {
  const plain = JSON.parse(text);
  if (text.includes('"OpenApiDocumentation"') || text.includes('"Schemas"')) graft(plain, parseExact(text), null);
  return plain;
}

// ---- JSON text being edited -------------------------------------------------------------------------

/** A form value for text that is not valid yet, so the text survives a tab switch and validation finds it. */
export function unfinishedJson(text) {
  return { [TEXT_MARK]: text };
}

/** The unfinished text of a form value, or null when the value is finished. */
export function unfinishedText(value) {
  return value !== null && typeof value === 'object' && typeof value[TEXT_MARK] === 'string' ? value[TEXT_MARK] : null;
}

/** Read edited text: blank is null; `objectOnly` accepts nothing but a JSON object; anything invalid is unfinished. */
export function readJsonText(text, objectOnly = false) {
  if (text.trim() === '') return null;
  try {
    const value = parseExact(text);
    const isObject = value !== null && typeof value === 'object' && !Array.isArray(value);
    return objectOnly && !isObject ? unfinishedJson(text) : value;
  } catch {
    return unfinishedJson(text);
  }
}

/** Paths of every unfinished value inside a form value. */
export function unfinishedPaths(value, path = '') {
  if (value === null || typeof value !== 'object') return [];
  if (unfinishedText(value) !== null) return [path];
  return Object.keys(value).flatMap((key) => unfinishedPaths(value[key], path ? `${path}.${key}` : key));
}
