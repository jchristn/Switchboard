import { unfinishedText } from './exactJson';

// Endpoint OpenAPI documentation (OpenApiDocumentation, 7.4.1). The API client copies it as it is, so its members keep
// the server's PascalCase spelling: response codes, media types, and schema members are data, not property names.

export const PARAMETER_LOCATIONS = ['query', 'path', 'header', 'cookie'];
export const SCHEMA_TYPES = ['string', 'integer', 'number', 'boolean', 'array', 'object'];
export const RESPONSE_CODE = /^([1-5]\d\d|[1-5]XX|default)$/;

export const routeLabel = (method, pattern) => `${String(method || '').toUpperCase()} ${pattern || ''}`;

/**
 * One row per route of the endpoint, then one per documented method and pattern that is no route of it. The method is
 * compared without regard to case and the pattern exactly, as the server does. `routes` null means not known.
 */
export function documentationRows(documentation, routes) {
  const rows = [];
  const byLabel = new Map();
  (routes || []).forEach((r) => {
    const label = routeLabel(r.httpMethod, r.urlPattern);
    if (byLabel.has(label)) return;
    const row = { label, method: String(r.httpMethod || '').toUpperCase(), pattern: r.urlPattern, entry: null, orphan: false };
    byLabel.set(label, row);
    rows.push(row);
  });
  Object.entries(documentation?.Routes || {}).forEach(([method, patterns]) => {
    Object.entries(patterns || {}).forEach(([pattern, entry]) => {
      const label = routeLabel(method, pattern);
      const known = byLabel.get(label);
      if (known) {
        known.entry = entry || {};
        known.method = method;
        return;
      }
      const row = { label, method, pattern, entry: entry || {}, orphan: routes !== null && routes !== undefined };
      byLabel.set(label, row);
      rows.push(row);
    });
  });
  return rows;
}

/** The documentation with one entry replaced, or removed when `entry` is null. Null when nothing is documented. */
export function withRouteEntry(documentation, method, pattern, entry) {
  const routes = { ...(documentation?.Routes || {}) };
  const patterns = { ...(routes[method] || {}) };
  if (entry === null) delete patterns[pattern];
  else patterns[pattern] = entry;
  if (Object.keys(patterns).length > 0) routes[method] = patterns;
  else delete routes[method];
  return Object.keys(routes).length > 0 ? { ...documentation, Routes: routes } : null;
}

// Each schema holder (parameter or media type) of an entry with the label its problems are reported under.
function holders(entry) {
  const media = (content, label) => Object.entries(content || {}).map(([type, value]) => [value, `${label} ${type}`]);
  return [
    ...(entry.Parameters || []).map((p) => [p, p?.Name || '?']),
    ...media(entry.RequestBody?.Content, 'RequestBody'),
    ...Object.entries(entry.Responses || {}).flatMap(([code, r]) => media(r?.Content, code)),
  ];
}

/** Problems to fix before saving: parameters without a name, and schemas or examples that are not valid JSON. */
export function validateDocumentation(documentation, t) {
  const errors = [];
  documentationRows(documentation, null).forEach(({ label, entry }) => {
    if ((entry.Parameters || []).some((p) => !String(p?.Name || '').trim())) errors.push(t('apiDocs.v.parameterName', { route: label }));
    holders(entry).forEach(([holder, name]) => {
      if (unfinishedText(holder?.Schema) !== null) errors.push(t('apiDocs.v.schema', { route: label, name }));
      if (unfinishedText(holder?.Example) !== null) errors.push(t('apiDocs.v.example', { route: label, name }));
    });
  });
  return errors;
}
