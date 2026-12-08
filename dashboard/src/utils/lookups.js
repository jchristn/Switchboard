// Bounded lookups for pickers and label resolution. Nothing here loads a whole collection: searches ask
// for at most LOOKUP_MAX_RESULTS matches, and a selected value's label is resolved by fetching that one
// record (by GUID where the API has a GET-by-GUID route, otherwise by an exact-match search on the
// identifier). Resolved records are cached per API client so a table page resolves each value once.

import { LOOKUP_MAX_RESULTS } from './enumeration';

const caches = new WeakMap();

function cacheFor(apiClient, kind) {
  let byKind = caches.get(apiClient);
  if (!byKind) {
    byKind = new Map();
    caches.set(apiClient, byKind);
  }
  if (!byKind.has(kind)) byKind.set(kind, new Map());
  return byKind.get(kind);
}

/** Forget cached lookups (after a create, rename, or delete) so labels re-resolve. */
export function clearLookupCache(apiClient, kind) {
  const byKind = caches.get(apiClient);
  if (!byKind) return;
  if (kind) byKind.delete(kind);
  else byKind.clear();
}

function memo(apiClient, kind, key, load) {
  const cache = cacheFor(apiClient, kind);
  if (!cache.has(key)) {
    const pending = Promise.resolve()
      .then(load)
      .catch((err) => {
        cache.delete(key);
        throw err;
      });
    cache.set(key, pending);
  }
  return cache.get(key);
}

// Search returns partial matches on identifier and name; keep the exact identifier match.
async function findByIdentifier(enumerate, identifier) {
  const result = await enumerate({ search: identifier, maxResults: LOOKUP_MAX_RESULTS });
  return (result?.objects || []).find((o) => o.identifier === identifier) || null;
}

const labelWithName = (o) => (o?.name ? `${o.name} (${o.identifier})` : o?.identifier || '');

/** Endpoint picker plumbing; the value is the endpoint identifier. */
export function endpointLookup(apiClient) {
  return {
    fetchPage: (query) => apiClient.enumerateEndpoints(query),
    resolve: (identifier) =>
      memo(apiClient, 'endpoint', identifier, () => findByIdentifier((q) => apiClient.enumerateEndpoints(q), identifier)),
    getValue: (o) => o.identifier,
    getLabel: labelWithName,
  };
}

/** Origin picker plumbing; the value is the origin identifier. */
export function originLookup(apiClient) {
  return {
    fetchPage: (query) => apiClient.enumerateOrigins(query),
    resolve: (identifier) =>
      memo(apiClient, 'origin', identifier, () => findByIdentifier((q) => apiClient.enumerateOrigins(q), identifier)),
    resolveByGuid: (guid) => memo(apiClient, 'originGuid', guid, () => apiClient.getOrigin(guid)),
    getValue: (o) => o.identifier,
    getLabel: labelWithName,
    getDetail: (o) => (o?.hostname ? `${o.ssl ? 'https' : 'http'}://${o.hostname}:${o.port}` : ''),
  };
}

/**
 * TCP origin picker plumbing: TCP endpoints relay only to origins whose Type is Tcp. The server filters them
 * (`GET /origins?type=Tcp`), so search, TotalRecords, and paging cover Tcp origins only.
 */
export function tcpOriginLookup(apiClient) {
  return {
    ...originLookup(apiClient),
    fetchPage: (query = {}) => apiClient.enumerateOrigins({ ...query, filters: { ...(query.filters || {}), type: 'Tcp' } }),
    getDetail: (o) => (o?.hostname ? `${o.hostname}:${o.port}` : ''),
  };
}

/** TCP endpoint picker plumbing; the value is the TCP endpoint identifier. The TCP endpoint routes are admin-only. */
export function tcpEndpointLookup(apiClient) {
  return {
    fetchPage: (query) => apiClient.enumerateTcpEndpoints(query),
    resolve: (identifier) =>
      memo(apiClient, 'tcpEndpoint', identifier, () => findByIdentifier((q) => apiClient.enumerateTcpEndpoints(q), identifier)),
    getValue: (o) => o.identifier,
    getLabel: labelWithName,
  };
}

/** User picker plumbing; the value is the user GUID. */
export function userLookup(apiClient) {
  return {
    fetchPage: (query) => apiClient.enumerateUsers(query),
    resolve: (guid) => memo(apiClient, 'user', guid, () => apiClient.getUser(guid).catch(() => null)),
    getValue: (u) => u.guid,
    getLabel: (u) => u?.username || u?.guid || '',
    getDetail: (u) => u?.email || '',
  };
}
