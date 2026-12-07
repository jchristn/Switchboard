// Removes secrets from data the dashboard keeps in browser storage (the API Explorer's request history), so a
// password, bearer token, or key typed into a request is not left behind in localStorage.

export const REDACTED = '[redacted]';

const SENSITIVE_HEADERS = new Set(['authorization', 'proxy-authorization', 'cookie', 'set-cookie', 'x-api-key']);

// JSON property names whose values are secrets, compared case-insensitively.
const SENSITIVE_FIELDS = /^(password|newpassword|currentpassword|temporarypassword|bearertoken|token|admintoken|secretencryptionkey|affinitycookiesecret|key|secret|clientsecret|apikey)$/i;

export function isSensitiveHeader(name) {
  return SENSITIVE_HEADERS.has(String(name || '').trim().toLowerCase());
}

export function redactHeaderRows(rows) {
  if (!Array.isArray(rows)) return rows;
  return rows.map((r) => (r && isSensitiveHeader(r.key) ? { ...r, value: REDACTED } : r));
}

function redactValue(value) {
  if (Array.isArray(value)) return value.map(redactValue);
  if (value && typeof value === 'object') {
    const out = {};
    for (const [k, v] of Object.entries(value)) {
      out[k] = SENSITIVE_FIELDS.test(k) && v !== null && v !== '' && typeof v !== 'object' ? REDACTED : redactValue(v);
    }
    return out;
  }
  return value;
}

// Redact secret fields in a JSON request body. A body that is not JSON is returned unchanged.
export function redactJsonBody(text) {
  if (typeof text !== 'string' || !text.trim()) return text;
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch {
    return text;
  }
  if (!parsed || typeof parsed !== 'object') return text;
  const redacted = redactValue(parsed);
  return JSON.stringify(redacted) === JSON.stringify(parsed) ? text : JSON.stringify(redacted, null, 2);
}
