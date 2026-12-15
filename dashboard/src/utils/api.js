// Single hand-rolled API client for the Switchboard management API. Every view goes through this;
// no component calls fetch directly. The server speaks PascalCase JSON, so request bodies are
// converted to PascalCase and responses back to camelCase at the boundary.

import { buildEnumerationParams, normalizeEnumerationResult } from './enumeration';
import { parseServerJson, stringifyExact } from './exactJson';

// Dictionaries whose keys are user data (claim names, header names), not property names. Their keys
// are passed through untouched in both directions. Each entry is [parentProperty, property]; a null
// parent matches the property anywhere.
const OPAQUE_DICTIONARIES = [
  [null, 'RequiredClaims'],
  [null, 'ForwardClaims'],
  ['HealthCheckRules', 'Headers'],
  [null, 'Labels'],
  // Endpoint Hooks policy: HTTP method -> route patterns (method names are not property names).
  ['Hooks', 'DecisionBodyRoutes'],
  ['Hooks', 'RequestBodyFilterRoutes'],
  // Request history tags set by the embedding application's decision hook (record field and enumeration filter).
  [null, 'Tags'],
  // Settings tree: OpenAPI security schemes keyed by scheme name (security requirements refer to the name, so
  // bearerAuth must not come back as BearerAuth), and a listener's default response headers keyed by header name.
  ['OpenApi', 'SecuritySchemes'],
  // OpenAPI documentation of an endpoint and the reusable schemas (7.4.1): route patterns, response codes, media types,
  // and JSON schemas.
  [null, 'OpenApiDocumentation'],
  ['OpenApi', 'Schemas'],
  ['Headers', 'DefaultHeaders'],
  // Static responses (endpoint Respond and a response rule's Respond, 7.4.0): header name -> value template.
  ['Respond', 'Headers'],
];

function isOpaque(parentKey, key) {
  const p = parentKey ? toPascalCase(parentKey) : null;
  const k = toPascalCase(key);
  return OPAQUE_DICTIONARIES.some(([parent, name]) => name === k && (parent === null || parent === p));
}

function toCamelCase(str) {
  if (str === str.toUpperCase() && str.length > 1) return str.toLowerCase();
  let result = str.charAt(0).toLowerCase() + str.slice(1);
  result = result.replace(/GUID$/, 'Guid');
  result = result.replace(/ID$/, 'Id');
  result = result.replace(/URL$/, 'Url');
  return result;
}

// The server spells GUID members in capitals (GUID, EndpointGUID, OriginGUID, UserGUID) but every Url
// member with a lowercase suffix (HealthCheckUrl, JwksUrl, Url), so only the GUID/ID rewrites apply.
// Deserialization on the server is case-sensitive: a wrong spelling silently drops the value.
// IO (a listener's Watson IOSettings, which holds EnableKeepAlive) comes back as io; it is the only all-capitals
// member other than GUID and ID. The settings tree spells its identifiers Id (Listeners.Http[].Id,
// Analytics.InstanceId), so a settings body is converted with keepId.
function toPascalCase(str, keepId = false) {
  if (str === 'io') return 'IO';
  let result = str.charAt(0).toUpperCase() + str.slice(1);
  result = result.replace(/Guid$/, 'GUID');
  if (!keepId) result = result.replace(/Id$/, 'ID');
  return result;
}

function copyOpaque(value) {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) return value;
  return { ...value };
}

export function keysToCamelCase(obj, parentKey = null) {
  if (Array.isArray(obj)) return obj.map((item) => keysToCamelCase(item, parentKey));
  if (obj !== null && typeof obj === 'object') {
    return Object.keys(obj).reduce((result, key) => {
      result[toCamelCase(key)] = isOpaque(parentKey, key) ? copyOpaque(obj[key]) : keysToCamelCase(obj[key], key);
      return result;
    }, {});
  }
  return obj;
}

export function keysToPascalCase(obj, parentKey = null, keepId = false) {
  if (Array.isArray(obj)) return obj.map((item) => keysToPascalCase(item, parentKey, keepId));
  if (obj !== null && typeof obj === 'object') {
    return Object.keys(obj).reduce((result, key) => {
      result[toPascalCase(key, keepId)] = isOpaque(parentKey, key)
        ? copyOpaque(obj[key])
        : keysToPascalCase(obj[key], key, keepId);
      return result;
    }, {});
  }
  return obj;
}

/** A settings tree in the server's spelling: as keysToPascalCase, but identifiers stay Id (Listeners.Http[].Id). */
export function settingsKeysToPascalCase(obj) {
  return keysToPascalCase(obj, null, true);
}

/**
 * Error thrown for non-2xx responses. Carries the HTTP status and the parsed error body.
 */
export class ApiError extends Error {
  constructor(status, body, message) {
    super(message || (body && (body.description || body.message || body.error)) || `HTTP ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.body = body;
    this.isNetworkError = status === 0;
  }
}

/** How long the login probe waits for the server before giving up. */
export const CONNECT_TIMEOUT_MS = 15000;

/**
 * Why a connection attempt failed. Each code maps to a `login.errors.<code>` translation key.
 */
export const CONNECTION_ERROR_CODES = Object.freeze({
  INVALID_URL: 'invalidUrl',
  MIXED_CONTENT: 'mixedContent',
  NETWORK: 'network',
  TIMEOUT: 'timeout',
  UNAUTHORIZED: 'unauthorized',
  FORBIDDEN: 'forbidden',
  NOT_FOUND: 'notFound',
  NOT_SWITCHBOARD: 'notSwitchboard',
  RATE_LIMITED: 'rateLimited',
  SERVER_ERROR: 'serverError',
  UNEXPECTED: 'unexpected',
  INVALID_CREDENTIALS: 'invalidCredentials',
  ACCOUNT_INACTIVE: 'accountInactive',
});

/**
 * Error thrown by ApiClient.validateConnection. `code` is one of CONNECTION_ERROR_CODES; `status` is the
 * HTTP status when the server answered (0 otherwise); `detail` is the server's or browser's own message.
 */
export class ConnectionError extends Error {
  constructor(code, { status = 0, detail = '' } = {}) {
    super(detail || code);
    this.name = 'ConnectionError';
    this.code = code;
    this.status = status;
    this.detail = detail;
  }
}

/**
 * Check a server URL before trying it. Returns a CONNECTION_ERROR_CODES value describing the problem,
 * or null when the URL is usable.
 */
export function checkServerUrl(serverUrl, pageProtocol = typeof window !== 'undefined' ? window.location?.protocol : '') {
  let parsed;
  try {
    parsed = new URL(String(serverUrl || '').trim());
  } catch {
    return CONNECTION_ERROR_CODES.INVALID_URL;
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return CONNECTION_ERROR_CODES.INVALID_URL;
  if (!parsed.hostname) return CONNECTION_ERROR_CODES.INVALID_URL;
  if (pageProtocol === 'https:' && parsed.protocol === 'http:' && !isLoopback(parsed.hostname)) {
    return CONNECTION_ERROR_CODES.MIXED_CONTENT;
  }
  return null;
}

function isLoopback(hostname) {
  return hostname === 'localhost' || hostname === '127.0.0.1' || hostname === '[::1]';
}

function serverDescription(body) {
  if (!body) return '';
  if (typeof body === 'string') return '';
  return body.description || body.message || '';
}

function isSwitchboardErrorBody(body) {
  return !!body && typeof body === 'object' && typeof body.error === 'string';
}

/**
 * Turn whatever a connection attempt threw into a ConnectionError with a specific code.
 *  - fetch TypeError (DNS failure, refused connection, CORS block, TLS error) -> network
 *  - AbortError caused by our timer -> timeout
 *  - 401 AuthenticationFailed / Inactive -> unauthorized (wrong token, inactive user, or a gateway-scoped
 *    API key, which the management API rejects with the same 401)
 *  - 401 AuthorizationFailed or 403 -> forbidden
 *  - 404, or 400 BadRequest from the gateway (management API disabled or on another base path) -> notFound
 *  - a redirect, or an error response that is not Switchboard's JSON error shape -> notSwitchboard
 *  - 429 -> rateLimited; 5xx -> serverError; anything else -> unexpected
 */
export function classifyConnectionError(err, { timedOut = false, serverUrl } = {}) {
  if (err instanceof ConnectionError) return err;
  if (timedOut || err?.name === 'AbortError' || err?.name === 'TimeoutError') {
    return new ConnectionError(CONNECTION_ERROR_CODES.TIMEOUT, { detail: err?.message || '' });
  }
  if (err instanceof ApiError || (err && typeof err.status === 'number')) {
    const status = err.status;
    const body = err.body;
    const detail = serverDescription(body);
    if (status === 0) {
      return new ConnectionError(CONNECTION_ERROR_CODES.NETWORK, { detail: err.message || '' });
    }
    if (status === 401) {
      const code = isSwitchboardErrorBody(body) ? body.error : null;
      if (code === 'AuthorizationFailed') {
        return new ConnectionError(CONNECTION_ERROR_CODES.FORBIDDEN, { status, detail });
      }
      return new ConnectionError(CONNECTION_ERROR_CODES.UNAUTHORIZED, { status, detail });
    }
    if (status === 403) return new ConnectionError(CONNECTION_ERROR_CODES.FORBIDDEN, { status, detail });
    if (status === 404) return new ConnectionError(CONNECTION_ERROR_CODES.NOT_FOUND, { status, detail });
    // With the management API disabled (or moved to another base path), the request falls through to the
    // gateway, which answers 400 BadRequest because no API endpoint matches /_sb/v1.0/health.
    if (status === 400 && isSwitchboardErrorBody(body) && body.error === 'BadRequest') {
      return new ConnectionError(CONNECTION_ERROR_CODES.NOT_FOUND, { status, detail });
    }
    if (status === 429) return new ConnectionError(CONNECTION_ERROR_CODES.RATE_LIMITED, { status, detail });
    if (status >= 500) return new ConnectionError(CONNECTION_ERROR_CODES.SERVER_ERROR, { status, detail });
    if (status >= 300 && status < 400) {
      return new ConnectionError(CONNECTION_ERROR_CODES.NOT_SWITCHBOARD, { status, detail });
    }
    if (!isSwitchboardErrorBody(body)) {
      return new ConnectionError(CONNECTION_ERROR_CODES.NOT_SWITCHBOARD, { status, detail });
    }
    return new ConnectionError(CONNECTION_ERROR_CODES.UNEXPECTED, { status, detail });
  }
  if (err instanceof TypeError || err?.name === 'TypeError') {
    const urlProblem = serverUrl ? checkServerUrl(serverUrl) : null;
    if (urlProblem) return new ConnectionError(urlProblem, { detail: err.message || '' });
    return new ConnectionError(CONNECTION_ERROR_CODES.NETWORK, { detail: err.message || '' });
  }
  return new ConnectionError(CONNECTION_ERROR_CODES.UNEXPECTED, { detail: err?.message || '' });
}

/**
 * Turn what a password sign-in (POST /login) threw into a ConnectionError. Network, timeout, URL, 404 and
 * 5xx problems classify exactly as for token sign-in; the sign-in specific answers are:
 *  - 401 -> invalidCredentials (the server deliberately says the same for an unknown user, a wrong password,
 *    and a user with no password set)
 *  - 403 -> accountInactive (the user exists but is inactive)
 *  - 429 -> rateLimited, with the Retry-After seconds as the detail when the server sent them
 */
export function classifyLoginError(err, { serverUrl } = {}) {
  if (err instanceof ApiError && err.status === 401) {
    return new ConnectionError(CONNECTION_ERROR_CODES.INVALID_CREDENTIALS, { status: 401, detail: serverDescription(err.body) });
  }
  if (err instanceof ApiError && err.status === 403) {
    return new ConnectionError(CONNECTION_ERROR_CODES.ACCOUNT_INACTIVE, { status: 403, detail: serverDescription(err.body) });
  }
  if (err instanceof ApiError && err.status === 429) {
    const detail = serverDescription(err.body) || (err.retryAfter ? `Retry-After: ${err.retryAfter}` : '');
    const classified = new ConnectionError(CONNECTION_ERROR_CODES.RATE_LIMITED, { status: 429, detail });
    classified.retryAfter = err.retryAfter || null;
    return classified;
  }
  return classifyConnectionError(err, { serverUrl });
}

function buildQuery(params) {
  if (!params) return '';
  const usp = new URLSearchParams();
  Object.entries(params).forEach(([key, value]) => {
    if (value !== undefined && value !== null && value !== '') usp.append(key, value);
  });
  const qs = usp.toString();
  return qs ? `?${qs}` : '';
}

/** Analytics query parameters: arrays joined with commas, undefined, null, and empty values left out. */
export function analyticsParams(params) {
  const out = {};
  Object.entries(params || {}).forEach(([key, value]) => {
    const text = Array.isArray(value) ? value.filter((entry) => entry !== undefined && entry !== null && entry !== '').join(',') : value;
    if (text !== undefined && text !== null && text !== '') out[key] = text;
  });
  return out;
}

/** localStorage key that turns the analytics mock on (a scenario name, or `1` for `populated`). */
export const ANALYTICS_MOCK_KEY = 'switchboard_analytics_mock';

/**
 * The analytics mock scenario in effect, or null for the real server. The mock answers the `/analytics/*`
 * routes from utils/analyticsMock.js so the Analytics page can be built and exercised before the server has
 * them. Development and test builds only: `?analyticsMock=<scenario>` in the address (remembered in
 * localStorage, `?analyticsMock=0` turns it off) or `VITE_SB_ANALYTICS_MOCK`. A production build mocks only
 * when it was built with `VITE_SB_ANALYTICS_MOCK` set.
 */
export function analyticsMockScenario() {
  const env = (typeof import.meta !== 'undefined' && import.meta.env) || {};
  if (!env.DEV && !env.VITE_SB_ANALYTICS_MOCK) return null;
  const normalize = (value) => {
    if (!value || value === '0' || value === 'false') return null;
    return value === '1' || value === 'true' ? 'populated' : String(value);
  };
  try {
    const fromUrl = typeof window !== 'undefined' ? new URLSearchParams(window.location.search).get('analyticsMock') : null;
    if (fromUrl !== null) {
      if (normalize(fromUrl)) localStorage.setItem(ANALYTICS_MOCK_KEY, fromUrl);
      else localStorage.removeItem(ANALYTICS_MOCK_KEY);
    }
    return normalize(localStorage.getItem(ANALYTICS_MOCK_KEY)) ?? normalize(env.VITE_SB_ANALYTICS_MOCK);
  } catch {
    return normalize(env.VITE_SB_ANALYTICS_MOCK);
  }
}

// Array filters become comma-separated lists; an empty array is left out.
function withCommaLists(query) {
  if (!query || !query.filters) return query;
  const filters = {};
  Object.entries(query.filters).forEach(([key, value]) => {
    filters[key] = Array.isArray(value) ? value.filter((v) => v !== undefined && v !== null && v !== '').join(',') : value;
  });
  return { ...query, filters };
}

// A shared GET answer as each caller's own copy (JSON payloads: objects, arrays, strings, numbers, null).
function copyPayload(payload) {
  return payload !== null && typeof payload === 'object' ? structuredClone(payload) : payload;
}

export class ApiClient {
  constructor(baseUrl, token, basePath = '/_sb/v1.0') {
    this.baseUrl = (baseUrl || '').replace(/\/$/, '');
    this.token = token;
    this.basePath = basePath.replace(/\/$/, '');
    // GETs in flight by URL. A view mounts many panels and KPI tiles at once, and several of them often ask for
    // the same thing (the same series for a tile and a chart, the same catalog for every panel): an identical GET
    // already on its way is joined instead of taking another of the browser's few connections to the server.
    this._inflight = new Map();
  }

  _headers(extra) {
    return {
      ...(this.token ? { Authorization: `Bearer ${this.token}` } : {}),
      'Content-Type': 'application/json',
      ...(extra || {}),
    };
  }

  // `keepSession` requests (sign-in, sign-out, password change) never end the stored session on a 401:
  // there the 401 means "wrong password" or "already signed out", not "this token is dead".
  // An identical GET already in flight is shared: every caller gets its own copy of the answer (or the same error),
  // so one caller changing its data never changes another's. Only requests in flight are shared, never answers that
  // already arrived, so a refresh always asks the server again.
  _request(method, path, { query, body, keepSession = false, toServer = keysToPascalCase } = {}) {
    const url = `${this.baseUrl}${this.basePath}${path}${buildQuery(query)}`;
    if (method !== 'GET' || body !== undefined) return this._send(method, url, { body, keepSession, toServer });
    const pending = this._inflight.get(url);
    if (pending) {
      pending.joined += 1;
      return pending.promise.then(copyPayload);
    }
    const entry = { joined: 0, promise: null };
    entry.promise = this._send(method, url, { body, keepSession }).finally(() => {
      if (this._inflight.get(url) === entry) this._inflight.delete(url);
    });
    this._inflight.set(url, entry);
    // The first caller keeps the original only when nobody joined.
    return entry.promise.then((payload) => (entry.joined > 0 ? copyPayload(payload) : payload));
  }

  async _send(method, url, { body, keepSession, toServer = keysToPascalCase }) {
    let response;
    try {
      response = await fetch(url, {
        method,
        headers: this._headers(),
        body: body !== undefined ? stringifyExact(toServer(body)) : undefined,
      });
    } catch (err) {
      throw new ApiError(0, null, err.message || 'No response from server');
    }

    if (response.status === 204) return null;

    let payload = null;
    const text = await response.text();
    if (text) {
      try {
        payload = keysToCamelCase(parseServerJson(text));
      } catch {
        payload = text;
      }
    }

    if (response.status === 401 && !keepSession) {
      // A genuine authentication failure ends the session. An authorization (permission) failure is
      // surfaced to the caller instead, so a read-only user isn't logged out for attempting a write.
      const code = payload && typeof payload === 'object' ? payload.error : null;
      if (code !== 'AuthorizationFailed') {
        window.dispatchEvent(new CustomEvent('auth:unauthorized'));
      }
    }

    // A session whose password must change may only reach /me, /me/password and /logout; anything else is
    // refused with PasswordChangeRequired. Send the user to the change-password screen.
    if (response.status === 403 && payload && typeof payload === 'object' && payload.error === 'PasswordChangeRequired') {
      window.dispatchEvent(new CustomEvent('auth:passwordChangeRequired'));
    }

    if (!response.ok) {
      const err = new ApiError(response.status, payload);
      const retryAfter = response.headers?.get?.('Retry-After');
      if (retryAfter) err.retryAfter = retryAfter;
      throw err;
    }
    return payload;
  }

  // One bounded page of a collection. `query` is the shared enumeration query (see utils/enumeration.js);
  // the result is the server's EnumerationResult, camelCased.
  async _enumerate(path, query) {
    const payload = await this.get(path, buildEnumerationParams(query));
    return normalizeEnumerationResult(payload);
  }

  get(path, query) {
    return this._request('GET', path, { query });
  }
  post(path, body, query) {
    return this._request('POST', path, { body, query });
  }
  put(path, body) {
    return this._request('PUT', path, { body });
  }
  del(path) {
    return this._request('DELETE', path);
  }

  // ---- Session ----
  async validateToken() {
    try {
      await this.validateConnection();
      return true;
    } catch {
      return false;
    }
  }

  /**
   * Probe the management API health route with the token and resolve when the server is a Switchboard
   * instance that accepts the token. Rejects with a ConnectionError whose `code` says what went wrong
   * (see CONNECTION_ERROR_CODES). Unlike _request, a 401 here does not fire auth:unauthorized.
   */
  async validateConnection({ timeoutMs = CONNECT_TIMEOUT_MS } = {}) {
    const urlProblem = checkServerUrl(this.baseUrl);
    if (urlProblem) throw new ConnectionError(urlProblem);

    const url = `${this.baseUrl}${this.basePath}/health`;
    const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
    let timedOut = false;
    const timer = controller
      ? setTimeout(() => {
          timedOut = true;
          controller.abort();
        }, timeoutMs)
      : null;

    let response;
    let text = '';
    try {
      response = await fetch(url, { method: 'GET', headers: this._headers(), signal: controller?.signal });
      text = await response.text();
    } catch (err) {
      throw classifyConnectionError(err, { timedOut, serverUrl: this.baseUrl });
    } finally {
      if (timer) clearTimeout(timer);
    }

    let body = null;
    if (text) {
      try {
        body = keysToCamelCase(parseServerJson(text));
      } catch {
        body = text;
      }
    }

    if (!response.ok) {
      throw classifyConnectionError(new ApiError(response.status, body), { serverUrl: this.baseUrl });
    }
    if (!body || typeof body !== 'object' || typeof body.status !== 'string') {
      throw new ConnectionError(CONNECTION_ERROR_CODES.NOT_SWITCHBOARD, { status: response.status });
    }
    return body;
  }
  getMe() {
    return this.get('/me');
  }

  /**
   * Password sign-in. Resolves to { token, expiresUtc, mustChangePassword, user }. Unauthenticated: a 401
   * here means the username or password is wrong and does not end any stored session.
   */
  login(username, password) {
    return this._request('POST', '/login', { body: { username, password }, keepSession: true });
  }
  /** Revoke the session token this client carries. */
  logout() {
    return this._request('POST', '/logout', { keepSession: true });
  }
  /** Change the signed-in session user's own password. Clears MustChangePassword. */
  changeMyPassword(currentPassword, newPassword) {
    return this._request('PUT', '/me/password', { body: { currentPassword, newPassword }, keepSession: true });
  }
  getHealth() {
    return this.get('/health');
  }

  // ---- Origins ----
  // filters: { type } ('Http' or 'Tcp'); search matches identifier, name, and hostname.
  enumerateOrigins(query = {}) {
    return this._enumerate('/origins', query);
  }
  getOrigin(guid) {
    return this.get(`/origins/${guid}`);
  }
  // Live health (rolling history, uptime, timestamps, last error), one page of origins at a time.
  enumerateOriginsHealth(query = {}) {
    return this._enumerate('/origins/health', query);
  }
  getOriginHealth(guid) {
    return this.get(`/origins/${guid}/health`);
  }
  createOrigin(data) {
    return this.post('/origins', data);
  }
  updateOrigin(guid, data) {
    return this.put(`/origins/${guid}`, data);
  }
  deleteOrigin(guid) {
    return this.del(`/origins/${guid}`);
  }
  // Drain state and work in flight. Drain and undrain are admin-only.
  getOriginDrain(guid) {
    return this.get(`/origins/${guid}/drain`);
  }
  // options (7.2.0): { deadlineMs, closeWebSockets, webSocketCloseCode }, sent as the request body. Without options
  // no body is sent: the 7.1.0 request, where each endpoint's own drain timeouts apply.
  drainOrigin(guid, options) {
    return options ? this.post(`/origins/${guid}/drain`, options) : this.post(`/origins/${guid}/drain`);
  }
  undrainOrigin(guid) {
    return this.post(`/origins/${guid}/undrain`);
  }

  // ---- Endpoints ----
  enumerateEndpoints(query = {}) {
    return this._enumerate('/endpoints', query);
  }
  getEndpoint(guid) {
    return this.get(`/endpoints/${guid}`);
  }
  createEndpoint(data) {
    return this.post('/endpoints', data);
  }
  updateEndpoint(guid, data) {
    return this.put(`/endpoints/${guid}`, data);
  }
  deleteEndpoint(guid) {
    return this.del(`/endpoints/${guid}`);
  }

  // ---- TCP endpoints (admin-only, reads included) ----
  // Ordering by name or creation; search matches the identifier and name. {id} is the GUID or the identifier.
  enumerateTcpEndpoints(query = {}) {
    return this._enumerate('/tcp-endpoints', query);
  }
  getTcpEndpoint(id) {
    return this.get(`/tcp-endpoints/${encodeURIComponent(id)}`);
  }
  createTcpEndpoint(data) {
    return this.post('/tcp-endpoints', data);
  }
  updateTcpEndpoint(id, data) {
    return this.put(`/tcp-endpoints/${encodeURIComponent(id)}`, data);
  }
  deleteTcpEndpoint(id) {
    return this.del(`/tcp-endpoints/${encodeURIComponent(id)}`);
  }
  // Live state per TCP endpoint (listener bound, active and draining connections), paged like the list.
  enumerateTcpEndpointStatus(query = {}) {
    return this._enumerate('/tcp-endpoints/status', query);
  }

  // ---- Routes ----
  // filters: { endpoint, method }; search matches the URL pattern.
  enumerateRoutes(query = {}) {
    return this._enumerate('/routes', query);
  }
  getRoute(id) {
    return this.get(`/routes/${id}`);
  }
  createRoute(data) {
    return this.post('/routes', data);
  }
  updateRoute(id, data) {
    return this.put(`/routes/${id}`, data);
  }
  deleteRoute(id) {
    return this.del(`/routes/${id}`);
  }

  // ---- Mappings ----
  // filters: { endpoint, origin }.
  enumerateMappings(query = {}) {
    return this._enumerate('/mappings', query);
  }
  createMapping(data) {
    return this.post('/mappings', data);
  }
  deleteMapping(id) {
    return this.del(`/mappings/${id}`);
  }

  // ---- URL Rewrites ----
  // filters: { endpoint, method }; search matches the source and target patterns.
  enumerateRewrites(query = {}) {
    return this._enumerate('/rewrites', query);
  }
  getRewrite(id) {
    return this.get(`/rewrites/${id}`);
  }
  createRewrite(data) {
    return this.post('/rewrites', data);
  }
  updateRewrite(id, data) {
    return this.put(`/rewrites/${id}`, data);
  }
  deleteRewrite(id) {
    return this.del(`/rewrites/${id}`);
  }

  // ---- Blocked Headers ----
  enumerateBlockedHeaders(query = {}) {
    return this._enumerate('/headers', query);
  }
  createBlockedHeader(data) {
    return this.post('/headers', data);
  }
  deleteBlockedHeader(id) {
    return this.del(`/headers/${id}`);
  }

  // ---- Users ----
  // filters: { active }; search matches username, email, first and last name.
  enumerateUsers(query = {}) {
    return this._enumerate('/users', query);
  }
  getUser(guid) {
    return this.get(`/users/${guid}`);
  }
  createUser(data) {
    return this.post('/users', data);
  }
  updateUser(guid, data) {
    return this.put(`/users/${guid}`, data);
  }
  deleteUser(guid) {
    return this.del(`/users/${guid}`);
  }
  /** Set a user's password (admin). Ends the user's existing sessions. */
  setUserPassword(guid, { password, mustChangePassword = false }) {
    return this.put(`/users/${guid}/password`, { password, mustChangePassword });
  }
  /** Generate a temporary password (admin). Resolves to { userGuid, temporaryPassword, mustChangePassword }. */
  resetUserPassword(guid) {
    return this.post(`/users/${guid}/password/reset`);
  }

  // ---- Credentials ----
  // filters: { user, active }; search matches name and description.
  enumerateCredentials(query = {}) {
    return this._enumerate('/credentials', query);
  }
  getCredential(guid) {
    return this.get(`/credentials/${guid}`);
  }
  createCredential(data) {
    return this.post('/credentials', data);
  }
  updateCredential(guid, data) {
    return this.put(`/credentials/${guid}`, data);
  }
  deleteCredential(guid) {
    return this.del(`/credentials/${guid}`);
  }
  regenerateCredential(guid) {
    return this.post(`/credentials/${guid}/regenerate`);
  }
  /** Recover a credential's bearer token (admin). Resolves to { credentialGuid, bearerToken, revealedUtc }. */
  revealCredential(guid) {
    return this.post(`/credentials/${guid}/reveal`);
  }

  // ---- HTTP Basic authentication (7.4.0) ----
  /** Hash a password for an endpoint's Basic users. Resolves to { passwordHash, algorithm, iterations }; nothing is stored. */
  hashBasicPassword(password) {
    return this.post('/auth/basic/hash', { password });
  }

  // ---- Listeners (read-only, from the settings file) ----
  // Ordering by name or creation both sort by listener Id; search matches Id, Address, or Type.
  enumerateListeners(query = {}) {
    return this._enumerate('/listeners', query);
  }
  getListener(id) {
    return this.get(`/listeners/${encodeURIComponent(id)}`);
  }
  /**
   * The endpoints and TCP endpoints that name a listener: what renaming it updates, and in renameConflicts what would
   * refuse the rename. With `to` (the new ID), the conflicts that depend on it are checked too.
   */
  getListenerReferences(id, to) {
    const query = to ? `?to=${encodeURIComponent(to)}` : '';
    return this.get(`/listeners/${encodeURIComponent(id)}/references${query}`);
  }

  // ---- Request History ----
  // filters: { endpoint, origin, listener, endpointGuid, originGuid, method, status, success }; search matches
  // the request path; createdAfterUtc/createdBeforeUtc bound the request timestamp. `listener` is the HTTP
  // listener ID (ListenerId on the record), matched exactly.
  enumerateHistory(query = {}) {
    return this._enumerate('/history', query);
  }
  getHistoryDetail(id) {
    return this.get(`/history/${id}`);
  }
  deleteHistory(id) {
    return this.del(`/history/${id}`);
  }
  runHistoryCleanup(days = 0) {
    return this.post('/history/cleanup', undefined, { days });
  }
  getHistoryStats() {
    return this.get('/history/stats');
  }
  // B1: bucketed activity for the chart. start/end are ISO8601 UTC; intervalMinutes is the bucket size.
  getHistoryTimeseries({ start, end, intervalMinutes } = {}) {
    return this.get('/history/timeseries', { start, end, intervalMinutes });
  }

  // ---- Analytics (ANALYTICS.md; ../../../archive/V7_ANALYTICS_PLAN.md F4, F5, F8) ----
  // Each method takes one object whose keys are the query parameter names of the contract (`range`, `fromUtc`,
  // `toUtc`, `bucketMinutes`, `metric`, `groupBy`, the filters, ...). Arrays are joined with commas; undefined
  // and empty values are left out. Responses are camelCased like every other response. In mock mode
  // (`analyticsMockScenario()`) the answers come from utils/analyticsMock.js instead of the server.
  async _analytics(method, path, params) {
    const query = analyticsParams(params);
    const scenario = analyticsMockScenario();
    if (scenario) {
      const { analyticsMockResponse } = await import('./analyticsMock.js');
      const { status, body } = analyticsMockResponse({ method, path, query: new URLSearchParams(buildQuery(query).slice(1)), scenario });
      const payload = keysToCamelCase(body);
      if (status >= 400) throw new ApiError(status, payload);
      return payload;
    }
    return this._request(method, path, { query });
  }
  getAnalyticsSeries(params = {}) {
    return this._analytics('GET', '/analytics/series', params);
  }
  getAnalyticsBreakdown(params = {}) {
    return this._analytics('GET', '/analytics/breakdown', params);
  }
  getAnalyticsHistogram(params = {}) {
    return this._analytics('GET', '/analytics/histogram', params);
  }
  getAnalyticsGauges(params = {}) {
    return this._analytics('GET', '/analytics/gauges', params);
  }
  getAnalyticsCatalog(params = {}) {
    return this._analytics('GET', '/analytics/catalog', params);
  }
  getAnalyticsLive() {
    return this._analytics('GET', '/analytics/live', {});
  }
  // Database size by table group, free disk, warnings, and tips (AN-70). Not windowed.
  getAnalyticsStorage() {
    return this._analytics('GET', '/analytics/storage', {});
  }
  resetAnalytics() {
    return this._analytics('DELETE', '/analytics', { confirm: true });
  }
  // Slow requests are an enumeration (EnumerationQuery and EnumerationResult<SlowRequest>), paged like every list.
  async enumerateSlowRequests(query = {}) {
    if (analyticsMockScenario()) {
      return normalizeEnumerationResult(await this._analytics('GET', '/analytics/slow-requests', buildEnumerationParams(query)));
    }
    return this._enumerate('/analytics/slow-requests', query);
  }

  // ---- Management API history (administrators only) ----
  // filters: { user, route, method, status, success }; `user` is a user name, credential name, or AdminToken;
  // search matches the request path; createdAfterUtc/createdBeforeUtc bound the request timestamp.
  enumerateManagementHistory(query = {}) {
    return this._enumerate('/management-history', query);
  }
  // id: the record GUID or its numeric Id.
  getManagementHistoryDetail(id) {
    return this.get(`/management-history/${encodeURIComponent(id)}`);
  }
  getManagementHistoryStats() {
    return this.get('/management-history/stats');
  }
  // Same shape as getHistoryTimeseries, plus distinctPrincipals for the window.
  getManagementHistoryTimeseries({ start, end, intervalMinutes } = {}) {
    return this.get('/management-history/timeseries', { start, end, intervalMinutes });
  }
  // Management API usage (AN-52): calls in the window grouped by routeGroup, route, or principal, top rows plus
  // (other). camelCase: { groupBy, totalRequests, failedRequests, distinctPrincipals, rows: [{ key, total, ... }] }.
  getManagementHistoryBreakdown({ groupBy, top, start, end } = {}) {
    return this.get('/management-history/breakdown', { groupBy, top, start, end });
  }
  runManagementHistoryCleanup(days = 0) {
    return this.post('/management-history/cleanup', undefined, { days });
  }

  // ---- TCP session history (F11) ----
  // filters: { listener, tcpEndpoint, origin, clientIp, closeReason, outcome, minDurationMs, minBytes };
  // closeReason and outcome take an array (joined with commas) or a comma list. search matches the client
  // address and SNI host name; createdAfterUtc/createdBeforeUtc bound ClosedUtc.
  enumerateTcpSessions(query = {}) {
    return this._enumerate('/tcp-sessions', withCommaLists(query));
  }
  // {id} is the ConnectionGUID or the numeric Id.
  getTcpSessionDetail(id) {
    return this.get(`/tcp-sessions/${encodeURIComponent(id)}`);
  }
  // Resolves to { deletedRecords }.
  runTcpSessionCleanup(days = 0) {
    return this.post('/tcp-sessions/cleanup', undefined, { days });
  }
  // Resolves to { totalSessions, failedSessions, successRate, activeSessions }.
  getTcpSessionStats() {
    return this.get('/tcp-sessions/stats');
  }
  // Bucketed activity for the chart, with a count per outcome in every bucket.
  getTcpSessionTimeseries({ start, end, intervalMinutes } = {}) {
    return this.get('/tcp-sessions/timeseries', { start, end, intervalMinutes });
  }
  // Connections open on this instance now. filters: { listener, tcpEndpoint, origin, clientIp }.
  enumerateActiveTcpSessions(query = {}) {
    return this._enumerate('/tcp-sessions/active', withCommaLists(query));
  }

  // ---- Settings (B2/B3) ----
  getSettings() {
    return this.get('/settings');
  }
  // The settings tree spells identifiers Id, not ID (settingsKeysToPascalCase).
  updateSettings(data) {
    return this._request('PUT', '/settings', { body: data, toServer: settingsKeysToPascalCase });
  }

  // ---- Response cache ----
  getCacheStats() {
    return this.get('/cache');
  }
  // { endpointIdentifier, path, prefix }, every member optional; empty purges everything.
  purgeCache(scope = {}) {
    return this.post('/cache/purge', scope);
  }

  // ---- Scripts (7.5.0) ----
  // { available, languages: [{ language, version, workerCount, error }], scripts: [{ name, language, file, onRequest,
  // onResponse, onFailure, state, invocations, failures, lastError, lastErrorUtc }] }. Read-only: scripts are configured in
  // the server's settings file.
  getScripts() {
    return this.get('/scripts');
  }

  // ---- Automatic TLS (ACME) ----
  getAcmeStatus() {
    return this.get('/acme');
  }
  // Obtains a new certificate now; resolves with the new status, rejects with the service's reason.
  renewAcmeCertificate() {
    return this.post('/acme/renew');
  }

  // ---- Certificates (7.4.0): per-name certificates, on-demand TLS, internal CA ----
  // { active, listeners, certificates, configuredHostNames, pendingHostNames, exactSelections, wildcardSelections,
  // onDemandSelections, defaultSelections, onDemand: { enabled, hasGate, issued, refused, ... }, internalCa: { enabled,
  // rootSubject, rootSha256, rootNotAfterUtc, ... }, lastCheckUtc, lastError }. Any authenticated caller.
  getTlsStatus() {
    return this.get('/tls');
  }
  // The stored certificates, one page at a time (paged in SQL). filters: { issuer: 'Acme' | 'Internal', source:
  // 'Configured' | 'OnDemand' }; search matches the name and the host names; ordering by name or creation.
  enumerateTlsCertificates(query = {}) {
    return this._enumerate('/tls/certificates', query);
  }
  // The same page through POST /tls/certificates/enumerate, the query in the body ({ MaxResults, Skip, ..., Issuer, Source }).
  async enumerateTlsCertificatesByPost(query = {}) {
    return normalizeEnumerationResult(await this.post('/tls/certificates/enumerate', buildEnumerationParams(query)));
  }
  // {name} is the certificate name; a wildcard (*.example.com) is URL-encoded.
  getTlsCertificate(name) {
    return this.get(`/tls/certificates/${encodeURIComponent(name)}`);
  }
  // Administrators only: resolves with the new record; 409 when certificates are not active, 502 with the issuer's
  // reason when issuing failed, 404 for an unknown name.
  renewTlsCertificate(name) {
    return this.post(`/tls/certificates/${encodeURIComponent(name)}/renew`);
  }
  // Administrators only (204).
  deleteTlsCertificate(name) {
    return this.del(`/tls/certificates/${encodeURIComponent(name)}`);
  }
  /**
   * The internal CA root certificate (PEM). Resolves to { blob, fileName }; rejects with an ApiError (409 when the
   * internal CA is not enabled). The caller saves the Blob as a file.
   */
  async downloadTlsRootCa() {
    let response;
    try {
      response = await fetch(`${this.baseUrl}${this.basePath}/tls/root-ca`, {
        method: 'GET',
        headers: this.token ? { Authorization: `Bearer ${this.token}` } : {},
      });
    } catch (err) {
      throw new ApiError(0, null, err.message || 'No response from server');
    }
    if (!response.ok) {
      const text = await response.text();
      let payload = null;
      if (text) {
        try {
          payload = keysToCamelCase(parseServerJson(text));
        } catch {
          payload = text;
        }
      }
      throw new ApiError(response.status, payload);
    }
    const disposition = response.headers?.get?.('Content-Disposition') || '';
    const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
    const fileName = match ? decodeURIComponent(match[1].trim()) : 'switchboard-root-ca.pem';
    const blob = typeof response.blob === 'function'
      ? await response.blob()
      : new Blob([await response.text()], { type: 'application/x-pem-file' });
    return { blob, fileName };
  }

  // ---- System (B4/B5) ----
  restartServer() {
    return this.post('/system/restart');
  }
  validateConfig(config) {
    return this.post('/config/validate', config);
  }

  // ---- Instance readiness (G1) ----
  // Resolves to { state: 'Starting' | 'Ready' | 'Drained' | 'ShuttingDown', ready, drained, changedUtc }.
  getInstanceStatus() {
    return this.get('/instance');
  }
  // Drain and undrain need write access and answer 409 once shutdown has started.
  drainInstance() {
    return this.post('/instance/drain');
  }
  undrainInstance() {
    return this.post('/instance/undrain');
  }

  // ---- API Explorer ----
  // The management OpenAPI document is served under basePath (v6.0.0 and later), where it never clashes
  // with a gateway OpenAPI document at the root. Older servers only serve it at /openapi.json, so a 404
  // there falls back to the root path.
  async getOpenApiSpec() {
    const headers = { Authorization: `Bearer ${this.token}` };
    let res = await fetch(`${this.baseUrl}${this.basePath}/openapi.json`, { headers });
    if (res.status === 404) {
      res = await fetch(`${this.baseUrl}/openapi.json`, { headers });
    }
    if (!res.ok) throw new ApiError(res.status, null);
    return res.json();
  }

  // Execute an arbitrary request against the server for the API Explorer, returning raw response
  // metadata (status, headers, body text, timing, size). Path is relative to the server root.
  async execute(method, path, { headers, body } = {}) {
    const url = `${this.baseUrl}${path.startsWith('/') ? path : `/${path}`}`;
    const started = performance.now();
    let res;
    try {
      res = await fetch(url, {
        method,
        headers: { Authorization: `Bearer ${this.token}`, ...(headers || {}) },
        body,
        // Do not follow redirects. A proxied API endpoint frequently redirects to an external
        // origin that does not return CORS headers for the dashboard; following it would surface
        // as an opaque "Failed to fetch" instead of the redirect the endpoint actually returned.
        redirect: 'manual',
      });
    } catch (err) {
      throw new ApiError(
        0,
        null,
        (err && err.message) ||
          'Failed to fetch. The endpoint may be unreachable or blocked the request (CORS).'
      );
    }
    const durationMs = Math.round(performance.now() - started);

    // A cross-origin redirect that was not followed comes back as an opaque response with no
    // readable status or body. Report it as a redirect rather than letting it look like a failure.
    if (res.type === 'opaqueredirect') {
      return {
        status: 0,
        statusText: 'Redirect (not followed)',
        headers: {},
        body:
          'The endpoint returned an HTTP redirect. The API Explorer does not follow redirects, ' +
          'which commonly point to an external origin the browser cannot read (CORS).',
        durationMs,
        bytes: 0,
        redirected: true,
      };
    }

    const text = await res.text();
    const respHeaders = {};
    res.headers.forEach((v, k) => {
      respHeaders[k] = v;
    });
    return {
      status: res.status,
      statusText: res.statusText,
      headers: respHeaders,
      body: text,
      durationMs,
      bytes: new Blob([text]).size,
    };
  }
}

export default ApiClient;
