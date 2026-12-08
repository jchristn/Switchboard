// Shared enumeration query builder. Every remote list in the dashboard goes through here, so table page
// numbers, page sizes, ordering, search text, typed filters, and date ranges turn into the same query-string
// parameters for every collection route (see BACKEND_ARCHITECTURE.md, "Retrieval and Enumeration").
//
// The server answers every list route with an EnumerationResult: { success, maxResults, skip,
// continuationToken, endOfResults, totalRecords, recordsRemaining, totalMs, objects } (camelCased by the API
// client). That is the only page shape the dashboard consumes.

/** The server clamps MaxResults to this ceiling; the dashboard never asks for more. */
export const MAX_RESULTS_CEILING = 1000;

/** Page size the server applies when none is given. */
export const DEFAULT_MAX_RESULTS = 100;

/** Upper bound for search-as-you-type lookups (pickers, selects). */
export const LOOKUP_MAX_RESULTS = 50;

/** EnumerationOrderEnum values, serialized as strings. */
export const ORDERING = Object.freeze({
  CREATED_ASC: 'CreatedAscending',
  CREATED_DESC: 'CreatedDescending',
  NAME_ASC: 'NameAscending',
  NAME_DESC: 'NameDescending',
});

/** The server's default ordering. */
export const DEFAULT_ORDERING = ORDERING.CREATED_DESC;

/**
 * Map a sortable column to an ordering. `field` is 'Name' or 'Created' (the two keys every collection can
 * order by); `dir` is 'asc' or 'desc'. Returns undefined for anything else so the server default applies.
 */
export function orderingFor(field, dir) {
  if (field === 'Name') return dir === 'desc' ? ORDERING.NAME_DESC : ORDERING.NAME_ASC;
  if (field === 'Created') return dir === 'asc' ? ORDERING.CREATED_ASC : ORDERING.CREATED_DESC;
  return undefined;
}

/** Clamp a page size into 1..MAX_RESULTS_CEILING. */
export function clampMaxResults(value, fallback = DEFAULT_MAX_RESULTS) {
  const n = Number.parseInt(value, 10);
  if (!Number.isFinite(n) || n < 1) return Math.min(fallback, MAX_RESULTS_CEILING);
  return Math.min(n, MAX_RESULTS_CEILING);
}

function isBlank(value) {
  return value === undefined || value === null || (typeof value === 'string' && value.trim() === '');
}

function toIso(value) {
  if (isBlank(value)) return undefined;
  if (value instanceof Date) return Number.isNaN(value.getTime()) ? undefined : value.toISOString();
  return String(value);
}

/**
 * Build the query-string parameters for a GET list route.
 *
 *   buildEnumerationParams({
 *     page: 2, pageSize: 25,            // -> skip = (page - 1) * maxResults, maxResults <= 1000
 *     ordering: 'NameAscending',        // or sort: { field: 'Name', dir: 'asc' }
 *     search: 'web',                    // trimmed; blank is omitted
 *     filters: { endpoint: 'ep-1', success: false },
 *     createdAfterUtc, createdBeforeUtc, // Date or ISO 8601 string
 *     continuationToken,                 // used instead of skip when given
 *   })
 *
 * `maxResults` and `skip` may be passed directly instead of page/pageSize. Blank values are omitted;
 * booleans and numbers are sent as their string form.
 */
export function buildEnumerationParams(query = {}) {
  const {
    page,
    pageSize,
    maxResults,
    skip,
    ordering,
    sort,
    search,
    filters,
    createdAfterUtc,
    createdBeforeUtc,
    continuationToken,
  } = query || {};

  const size = clampMaxResults(maxResults ?? pageSize);
  const params = { maxResults: size };

  if (!isBlank(continuationToken)) {
    params.continuationToken = continuationToken;
  } else if (Number.isFinite(Number(skip)) && skip !== null && skip !== undefined && skip !== '') {
    params.skip = Math.max(0, Math.trunc(Number(skip)));
  } else {
    const p = Number.parseInt(page, 10);
    params.skip = Number.isFinite(p) && p > 1 ? (p - 1) * size : 0;
  }

  const order = ordering || (sort ? orderingFor(sort.field, sort.dir) : undefined);
  if (order) params.ordering = order;

  if (!isBlank(search)) params.search = String(search).trim();

  const after = toIso(createdAfterUtc);
  const before = toIso(createdBeforeUtc);
  if (after) params.createdAfterUtc = after;
  if (before) params.createdBeforeUtc = before;

  Object.entries(filters || {}).forEach(([key, value]) => {
    if (isBlank(value)) return;
    params[key] = typeof value === 'string' ? value.trim() : String(value);
  });

  return params;
}

/** An empty first page, for initial state and failed loads. */
export function emptyEnumerationResult(maxResults = DEFAULT_MAX_RESULTS) {
  return {
    success: true,
    maxResults,
    skip: 0,
    continuationToken: null,
    endOfResults: true,
    totalRecords: 0,
    recordsRemaining: 0,
    totalMs: 0,
    objects: [],
  };
}

/**
 * Accept a camelCased EnumerationResult and guarantee the fields the UI reads. Anything that is not an
 * enumeration envelope (an older server answering with a bare array, an error string) becomes an empty
 * page rather than being treated as the full collection.
 */
export function normalizeEnumerationResult(payload) {
  if (!payload || typeof payload !== 'object' || Array.isArray(payload) || !Array.isArray(payload.objects)) {
    return emptyEnumerationResult();
  }
  const objects = payload.objects;
  const skip = Number.isFinite(payload.skip) ? payload.skip : 0;
  const totalRecords = Number.isFinite(payload.totalRecords) ? payload.totalRecords : skip + objects.length;
  return {
    success: payload.success !== false,
    maxResults: Number.isFinite(payload.maxResults) ? payload.maxResults : objects.length,
    skip,
    continuationToken: payload.continuationToken ?? null,
    endOfResults: payload.endOfResults ?? skip + objects.length >= totalRecords,
    totalRecords,
    recordsRemaining: Number.isFinite(payload.recordsRemaining)
      ? payload.recordsRemaining
      : Math.max(0, totalRecords - skip - objects.length),
    totalMs: payload.totalMs ?? 0,
    objects,
  };
}

/**
 * The full count of a capped list in a single-object response: the server's count field when it sends one
 * (instanceCount, followerCount, ...), else the list's length. The list holds at most its cap; the count is the total.
 */
export function cappedListTotal(list, count) {
  const listed = Array.isArray(list) ? list.length : 0;
  return Number.isFinite(count) && count >= listed ? count : listed;
}
