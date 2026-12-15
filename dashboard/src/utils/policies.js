// Policy model helpers for Switchboard v6 endpoint/origin policies and the related global settings.
//
// The management API speaks PascalCase; the API client converts to camelCase at the boundary, so every
// shape here is camelCase. Defaults, enum values, and ranges mirror the C# models in
// src/Switchboard.Core/Policies. Normalizers always spread the incoming object so fields this dashboard
// does not know about survive a load/edit/save round trip.

// ---- Enums -----------------------------------------------------------------------------------------

export const KEY_SOURCES = ['ClientIp', 'Header', 'Cookie', 'Query', 'RouteParameter', 'AuthIdentity', 'Global', 'Path'];
// Hash load balancing (7.4.0) reads every key source except Global, which would put every request on one origin.
export const LB_KEY_SOURCES = KEY_SOURCES.filter((s) => s !== 'Global');
// Modes a request without the hash key can fall back to (LoadBalancingKey.Fallback; never Hash).
export const LB_FALLBACK_MODES = ['RoundRobin', 'Random', 'LeastConnections', 'PowerOfTwoChoices', 'Weighted', 'LatencyBased', 'FirstAvailable'];
export const KEY_SOURCES_NEEDING_NAME = ['Header', 'Cookie', 'Query', 'RouteParameter'];
// Match condition sources. Method, Path, Host, and ClientIp (7.4.0) take no name; the server ignores it.
export const MATCH_SOURCES = ['Header', 'Query', 'Cookie', 'Method', 'Path', 'Host', 'ClientIp'];
export const MATCH_SOURCES_NEEDING_NAME = ['Header', 'Query', 'Cookie'];
export const MATCH_OPERATORS = ['Equals', 'NotEquals', 'Present', 'Absent', 'Prefix', 'Suffix', 'Contains', 'Regex', 'In', 'Cidr'];
// Group kinds of a composable match expression (endpoint `match`, server MatchExpression), and its limits
// (PolicyValidator.MaxMatchExpressionDepth / MaxMatchExpressionNodes; the root is level 1).
export const MATCH_GROUP_KINDS = ['all', 'any', 'not'];
export const MAX_MATCH_EXPRESSION_DEPTH = 8;
export const MAX_MATCH_EXPRESSION_NODES = 128;
export const VALUELESS_OPERATORS = ['Present', 'Absent'];
export const HEADER_PHASES = ['Request', 'Response'];
export const HEADER_ACTIONS = ['Add', 'Set', 'Remove'];
export const IP_FILTER_MODES = ['Allow', 'Deny'];
export const PINNING_FALLBACKS = ['Pool', 'Reject'];
// Response compression (CompressionPolicy). Encodings in the server's default preference order.
export const COMPRESSION_ENCODINGS = ['Brotli', 'Gzip', 'Deflate'];
export const COMPRESSION_LEVELS = ['Fastest', 'Optimal', 'SmallestSize'];
export const COMPRESSION_TOKENS = { Brotli: 'br', Gzip: 'gzip', Deflate: 'deflate' };
export const DEFAULT_COMPRESSION_CONTENT_TYPES = [
  'text/*',
  'application/json',
  'application/*+json',
  'application/x-ndjson',
  'application/xml',
  'application/*+xml',
  'application/javascript',
  'application/graphql-response+json',
  'image/svg+xml',
];
export const MAX_COMPRESSION_CONTENT_TYPES = 64;

// Response caching (CachePolicy) and the global store (ResponseCacheSettings).
export const MAX_CACHE_VARY_HEADERS = 16;
// Hooks.ResponseModeRules (GatewayResponseModeRule, 7.2.0): modes a rule may name, and the most rules in one list.
export const RESPONSE_MODES = ['HeadersOnly', 'Buffered', 'EventStream', 'Stream'];
export const MAX_RESPONSE_MODE_RULES = 32;
export const CACHE_STORES = ['Memory', 'PepperX', 'Redis'];
// Shared rate limits (RateLimitPolicy.Scope, OnStoreFailure) and the shared state store (SharedStateSettings).
export const RATE_LIMIT_SCOPES = ['Instance', 'Shared'];
export const RATE_LIMIT_STORE_FAILURE = ['LocalFallback', 'FailOpen'];
// Learned affinity (7.2.0): AffinityPolicy.LearnedOnStoreFailure and LearnedOnOriginUnavailable.
export const LEARNED_STORE_FAILURE = ['Balance', 'LocalFallback', 'Reject503'];
export const LEARNED_ORIGIN_UNAVAILABLE = ['Forget', 'Keep'];
export const SHARED_STATE_STORES = ['Memory', 'PepperX', 'Redis'];
export const SAME_SITE_VALUES = ['Lax', 'Strict', 'None'];
export const HTTP_METHODS = ['GET', 'HEAD', 'POST', 'PUT', 'PATCH', 'DELETE', 'OPTIONS'];

// Literal the server uses to mask stored secrets; sending it back keeps the stored value.
export const SECRET_MASK = '********';

// Variables accepted by header-rule values and the maintenance body (HeaderTemplate).
export const TEMPLATE_VARIABLES = [
  'client_ip',
  'peer_ip',
  'request_id',
  'host',
  'scheme',
  'method',
  'path',
  'endpoint',
  'origin',
  'identity',
  'timestamp',
];
export const TEMPLATE_PREFIXES = ['header', 'query', 'cookie', 'route'];

// Variables accepted by global error response templates (ErrorResponseRenderer.TemplateVariables).
export const ERROR_TEMPLATE_VARIABLES = ['status', 'error', 'message', 'description'];

// Hop-by-hop and framing headers header rules and forwarded claims may not target.
export const PROTECTED_HEADERS = [
  'connection',
  'content-length',
  'keep-alive',
  'proxy-connection',
  'te',
  'trailer',
  'transfer-encoding',
  'upgrade',
];

// ---- Defaults --------------------------------------------------------------------------------------

export const defaultRateLimit = () => ({
  enabled: false,
  permitLimit: 100,
  windowSeconds: 60,
  burst: 0,
  keySource: 'ClientIp',
  keyName: null,
  includeHeaders: true,
  scope: 'Instance',
  onStoreFailure: 'LocalFallback',
});

export const defaultCors = () => ({
  enabled: false,
  allowedOrigins: [],
  allowedMethods: ['GET', 'HEAD', 'POST', 'PUT', 'PATCH', 'DELETE', 'OPTIONS'],
  allowedHeaders: ['*'],
  exposedHeaders: [],
  allowCredentials: false,
  maxAgeSeconds: 600,
});

export const defaultAffinityCookie = () => ({
  enabled: false,
  name: 'sb-affinity',
  ttlSeconds: 0,
  path: '/',
  secure: false,
  httpOnly: true,
  sameSite: 'Lax',
});

export const defaultAffinity = () => ({
  keySource: null,
  keyName: null,
  cookie: defaultAffinityCookie(),
  learnFromResponseHeader: null,
  learnedTtlSeconds: 300,
  drainTimeoutMs: 30000,
  learnedOnStoreFailure: 'Balance',
  learnedOnOriginUnavailable: 'Forget',
  learnedRefreshIntervalSeconds: 0,
});

export const defaultStaticKey = () => ({ name: 'api-key', key: null, keySha256: null, active: true });

export const defaultApiKey = () => ({
  enabled: false,
  headerName: 'x-api-key',
  queryParameter: null,
  keys: [],
  useCredentialStore: true,
  stripFromRequest: true,
});

export const defaultJwt = () => ({
  enabled: false,
  jwksUrl: null,
  signingKey: null,
  validIssuers: [],
  validAudiences: [],
  requiredClaims: {},
  clockSkewSeconds: 60,
  identityClaim: 'sub',
  forwardClaims: {},
  jwksRefreshSeconds: 3600,
  allowedAlgorithms: [],
});

export const defaultBasicUser = () => ({ username: '', passwordHash: '', active: true });

export const defaultBasic = () => ({
  enabled: false,
  realm: 'Switchboard',
  users: [],
  stripFromRequest: true,
});

export const defaultForwardAuthTls = () => ({
  validateCertificate: true,
  trustedCaCertificateFile: null,
  serverName: null,
  clientCertificateFile: null,
  clientKeyFile: null,
});

export const FORWARD_AUTH_METHODS = ['GET', 'HEAD', 'POST'];

export const defaultForwardAuth = () => ({
  enabled: false,
  url: null,
  method: 'GET',
  requestHeaders: ['Authorization', 'Cookie'],
  responseHeaders: [],
  identityHeader: null,
  timeoutMs: 5000,
  cacheTtlSeconds: 0,
  cacheKeyHeader: null,
  cacheKeyCookie: null,
  cacheMaxEntries: 10000,
  tls: defaultForwardAuthTls(),
});

export const defaultAuthentication = () => ({
  apiKey: defaultApiKey(),
  jwt: defaultJwt(),
  basic: defaultBasic(),
  forwardAuth: defaultForwardAuth(),
  invokeCallback: false,
});

export const defaultIpFilter = () => ({ enabled: false, mode: 'Allow', cidrs: [] });

export const defaultMaintenance = () => ({
  enabled: false,
  statusCode: 503,
  contentType: 'application/json',
  body: null,
  retryAfterSeconds: 0,
});

// Request history volume controls (HistoryPolicy). An endpoint whose history is null inherits the default.
export const defaultHistory = () => ({
  enabled: true,
  sampleRate: 1,
  alwaysRecordErrors: true,
});

// Request history redaction (7.4.0): rules applied when a history record is built, also used by the slow request
// list, the client breakdown, gateway log lines, and spans. History.Redaction on an endpoint adds to (or, with
// replaceGlobalRules, replaces) RequestHistory.Redaction.Rules in the settings.
export const REDACTION_TARGETS = ['RequestHeader', 'ResponseHeader', 'QueryParameter', 'ClientIp', 'Path', 'RequestBody', 'ResponseBody'];
export const REDACTION_NAMED_TARGETS = ['RequestHeader', 'ResponseHeader', 'QueryParameter'];
export const REDACTION_ACTIONS = ['Delete', 'Hash', 'Mask', 'Replace'];
// RedactionRule limits (HistoryRedactor.MaxRules, MaxPatternLength, MinHashKeyLength).
export const MAX_REDACTION_RULES = 32;
export const MAX_REDACTION_PATTERN_LENGTH = 1024;
export const MIN_REDACTION_HASH_KEY_LENGTH = 16;

export const defaultRedactionRule = () => ({
  target: 'RequestHeader',
  name: '',
  namePattern: null,
  action: 'Delete',
  pattern: null,
  replacement: null,
  iPv4PrefixLength: 24,
  iPv6PrefixLength: 64,
});

export const defaultHistoryRedaction = () => ({ rules: [], replaceGlobalRules: false });

// The actions a target accepts: Delete never applies to the path, Mask only to addresses (headers, query, client).
export function redactionActionsFor(target) {
  return REDACTION_ACTIONS.filter((a) => {
    if (a === 'Delete' && target === 'Path') return false;
    if (a === 'Mask' && (target === 'Path' || target === 'RequestBody' || target === 'ResponseBody')) return false;
    return true;
  });
}

// A rule with the members its target and action do not use cleared, ready to send.
export function cleanRedactionRule(rule) {
  const r = withDefaults(defaultRedactionRule(), rule);
  const named = REDACTION_NAMED_TARGETS.includes(r.target);
  return {
    ...r,
    name: named ? blankToNull(r.name) : null,
    namePattern: named ? blankToNull(r.namePattern, false) : null,
    pattern: r.action === 'Replace' ? blankToNull(r.pattern, false) : null,
    replacement: r.action === 'Replace' ? r.replacement ?? null : null,
    iPv4PrefixLength: coerceNumber(r.iPv4PrefixLength, 24),
    iPv6PrefixLength: coerceNumber(r.iPv6PrefixLength, 64),
  };
}

function regexError(pattern, flags) {
  try {
    // JavaScript syntax is close to .NET's for the patterns rules use; the server is the final check.
    new RegExp(pattern, flags);
    return null;
  } catch (e) {
    return e.message;
  }
}

// Problems with a list of redaction rules, numbered from 1, matching HistoryRedactor.Validate on the server.
export function validateRedactionRules(rules, t) {
  const list = arr(rules);
  const errors = [];
  if (list.length > MAX_REDACTION_RULES) errors.push(t('policies.redaction.v.tooMany', { rules: list.length, max: MAX_REDACTION_RULES }));
  list.forEach((raw, i) => {
    const n = i + 1;
    const r = cleanRedactionRule(raw);
    const named = REDACTION_NAMED_TARGETS.includes(r.target);
    if (!REDACTION_TARGETS.includes(r.target)) errors.push(t('policies.redaction.v.target', { n }));
    if (!REDACTION_ACTIONS.includes(r.action) || !redactionActionsFor(r.target).includes(r.action))
      errors.push(t('policies.redaction.v.action', { n, action: r.action, target: r.target }));
    if (named && r.name == null && r.namePattern == null) errors.push(t('policies.redaction.v.name', { n }));
    if (r.name != null && r.target !== 'QueryParameter' && !isToken(r.name)) errors.push(t('policies.redaction.v.headerName', { n, value: r.name }));
    [r.name, r.namePattern, r.pattern, r.replacement].forEach((v) => {
      if (v != null && String(v).length > MAX_REDACTION_PATTERN_LENGTH)
        errors.push(t('policies.redaction.v.length', { n, max: MAX_REDACTION_PATTERN_LENGTH }));
    });
    if (r.namePattern != null) {
      const err = regexError(r.namePattern, 'i');
      if (err) errors.push(t('policies.redaction.v.regex', { n, error: err }));
    }
    if (r.pattern != null) {
      const err = regexError(r.pattern, '');
      if (err) errors.push(t('policies.redaction.v.regex', { n, error: err }));
    }
    const v4 = Number(r.iPv4PrefixLength);
    const v6 = Number(r.iPv6PrefixLength);
    if (r.action === 'Mask' && (!Number.isInteger(v4) || v4 < 0 || v4 > 32))
      errors.push(t('policies.v.range', { field: t('policies.redaction.ipv4Prefix'), min: 0, max: 32 }));
    if (r.action === 'Mask' && (!Number.isInteger(v6) || v6 < 0 || v6 > 128))
      errors.push(t('policies.v.range', { field: t('policies.redaction.ipv6Prefix'), min: 0, max: 128 }));
  });
  return errors;
}

// Problems with the global RequestHistory.Redaction settings (rules and hash key).
export function validateHistoryRedactionSettings(redaction, t) {
  if (!isPlainObject(redaction)) return [];
  const errors = validateRedactionRules(redaction.rules, t);
  const key = redaction.hashKey;
  if (key != null && key !== '' && key !== SECRET_MASK && String(key).length < MIN_REDACTION_HASH_KEY_LENGTH)
    errors.push(t('policies.redaction.v.hashKey', { min: MIN_REDACTION_HASH_KEY_LENGTH }));
  return errors;
}

// The redaction marks of a history record, or [] (records stored before 7.4.0 and records no rule changed).
export function historyRedactionMarks(record) {
  return arr(record?.redactions).filter((m) => isPlainObject(m));
}

export const defaultRetryPolicy = () => ({
  retryOnStatusCodes: [],
  backoffBaseMs: 0,
  backoffMaxMs: 2000,
  jitter: true,
  budgetPercent: 0,
  budgetMinRetries: 3,
  budgetWindowSeconds: 10,
  respectRetryAfter: true,
  maxRetryAfterMs: 2000,
  waitForOriginMs: 0,
  waitForOriginPollMs: 250,
});

// Hash load balancing key (ApiEndpointConfig.LoadBalancingKey, 7.4.0); used when the mode is Hash.
export const defaultLoadBalancingKey = () => ({ keySource: 'ClientIp', keyName: null, fallback: 'RoundRobin' });

// DNS SRV discovery for an origin (Connection.Srv, 7.4.0); the connection holds null when it is off.
export const defaultOriginSrv = () => ({ name: '', resolvers: [], minRefreshSeconds: 5, maxRefreshSeconds: 300, timeoutMs: 2000 });
export const MAX_SRV_RESOLVERS = 8;

export const defaultTimeouts = () => ({ connectTimeoutMs: 0, responseHeadersTimeoutMs: 0, idleTimeoutMs: 0 });

export const defaultCompression = () => ({
  enabled: false,
  encodings: ['Brotli', 'Gzip'],
  level: 'Fastest',
  minSizeBytes: 1024,
  contentTypes: [...DEFAULT_COMPRESSION_CONTENT_TYPES],
  compressStreaming: true,
  decompressRequests: false,
  maxDecompressedRequestBytes: 104857600,
});

export const defaultCache = () => ({
  enabled: false,
  maxEntryBytes: 1048576,
  defaultTtlSeconds: 0,
  varyHeaders: [],
  cacheAuthenticated: false,
  staleRetentionSeconds: 3600,
  coalesceMisses: true,
  staleWhileRevalidateSeconds: 0,
  staleIfErrorSeconds: 0,
});

export const defaultMatchCondition = () => ({ source: 'Header', name: '', operator: 'Equals', value: '', ignoreCase: false });

export const defaultHeaderRule = () => ({ phase: 'Request', action: 'Set', name: '', value: '' });

export const defaultPinningRule = () => ({
  enabled: true,
  name: null,
  keySource: 'Header',
  keyName: '',
  values: [],
  origin: '',
  fallback: 'Pool',
});

export const defaultHealthCheckRules = () => ({
  expectedStatusCodes: null,
  bodyContains: null,
  headers: {},
  hostHeader: null,
  port: 0,
  timeoutMs: 1000,
});

export const defaultOriginTls = () => ({
  validateCertificate: true,
  trustedCaCertificateFile: null,
  serverName: null,
  clientCertificateFile: null,
  clientKeyFile: null,
});

export const defaultConnection = () => ({
  dnsRefreshSeconds: 300,
  idleConnectionSeconds: 90,
  maxConnections: 0,
  protocol: 'Http11',
  protocolFallback: true,
  tls: defaultOriginTls(),
});

// HTTP versions Switchboard can use to reach an origin (OriginProtocolEnum).
export const ORIGIN_PROTOCOLS = ['Http11', 'Http2', 'Http3', 'MatchClient'];

export const defaultForwarding = () => ({
  trustedProxies: [],
  trustXForwardedHeaders: true,
  trustForwardedHeader: true,
  sendXForwardedFor: true,
  sendXForwardedProto: true,
  sendXForwardedHost: true,
  sendXForwardedPort: true,
});

export const defaultErrorTemplate = () => ({ statusCode: 500, contentType: 'application/json', body: '' });

// Endpoint hooks (EndpointHooksPolicy). Set by the application that embeds Switchboard (in code, its settings
// file, or the management API) and only shown in the dashboard: the editor never changes the keys and limits, and a
// save sends them back unchanged. The response mode rules (7.2.0) are the one member the dashboard edits.
export const DEFAULT_WEBSOCKET_MAX_MESSAGE_BYTES = 1048576;

// Largest Hooks.DecisionBodyLimitBytes and Hooks.WebSocketMaxMessageBytes (EndpointHooksPolicy, 256 MiB since 7.2.0).
export const MAX_HOOK_BUFFER_BYTES = 268435456;

// Largest HookBuffers.MaxTotalBytes (HookBufferSettings, 64 GiB; 0 means no limit).
export const MAX_HOOK_BUFFER_TOTAL_BYTES = 68719476736;

export const defaultHooks = () => ({
  decisionHandler: null,
  decisionTimeoutMs: null,
  decisionBodyLimitBytes: 0,
  decisionBodyRoutes: {},
  decisionBodyBufferUnknownLength: false,
  requestBodyFilter: false,
  requestBodyFilterRoutes: {},
  webSocketInterceptor: null,
  webSocketMaxMessageBytes: DEFAULT_WEBSOCKET_MAX_MESSAGE_BYTES,
  responseModeRules: [],
});

export const defaultResponseModeRule = () => ({ contentType: '*/*', mode: 'Buffered' });

// ---- Endpoint actions and response rules (7.4.0) ---------------------------------------------------

// Endpoint Action (EndpointActionEnum): Proxy forwards to an origin; Respond and Redirect answer from Switchboard.
export const ENDPOINT_ACTIONS = ['Proxy', 'Respond', 'Redirect'];
export const REDIRECT_STATUS_CODES = [301, 302, 303, 307, 308];
// ResponseRuleActionEnum, and the operators a response rule may use on an origin response header.
export const RESPONSE_RULE_ACTIONS = ['Respond', 'Redirect', 'Template', 'Forward'];
export const RESPONSE_RULE_OPERATORS = ['Present', 'Absent', 'Equals', 'NotEquals', 'Prefix', 'Suffix', 'Contains', 'Regex'];
// PolicyValidator limits.
export const MAX_RESPONSE_RULES = 32;
export const MAX_STATIC_HEADERS = 32;
export const MAX_STATIC_BODY_LENGTH = 262144;
export const MAX_RESPONSE_RULE_NAME_LENGTH = 64;
export const DEFAULT_STATIC_CONTENT_TYPE = 'text/plain; charset=utf-8';

export const defaultStaticResponse = () => ({ statusCode: 200, contentType: DEFAULT_STATIC_CONTENT_TYPE, body: '', headers: {} });
export const defaultRedirectResponse = () => ({ statusCode: 302, location: '/', preserveQuery: false });
export const defaultResponseRuleMatch = () => ({ statusCodes: '404', header: null, operator: 'Present', value: null, ignoreCase: true });
export const defaultResponseRuleTemplate = () => ({ statusCode: 0 });
export const defaultResponseRuleForward = () => ({ origin: '', path: null });
export const defaultResponseRule = () => ({
  name: null,
  match: defaultResponseRuleMatch(),
  action: 'Respond',
  respond: { ...defaultStaticResponse(), statusCode: 404 },
  redirect: null,
  template: null,
  forward: null,
});

/** The endpoint's Action, Proxy when absent or unknown to this dashboard. */
export function endpointAction(endpoint) {
  const a = isPlainObject(endpoint) ? endpoint.action : null;
  return ENDPOINT_ACTIONS.includes(a) ? a : 'Proxy';
}

/** True for an endpoint that answers without an origin (Action Respond or Redirect): it needs no origin servers. */
export function isStaticEndpoint(endpoint) {
  return endpointAction(endpoint) !== 'Proxy';
}

function normalizeStaticResponse(value) {
  const r = withDefaults(defaultStaticResponse(), value);
  r.headers = { ...obj(r.headers) };
  if (r.body == null) r.body = '';
  return r;
}

function normalizeResponseRule(value) {
  const r = withDefaults(defaultResponseRule(), value);
  // Only the members the record carries are filled in; withDefaults gave the default Respond to a rule without one.
  r.respond = isPlainObject(value?.respond) ? normalizeStaticResponse(value.respond) : value && 'respond' in value ? null : r.respond;
  r.redirect = isPlainObject(r.redirect) ? withDefaults(defaultRedirectResponse(), r.redirect) : null;
  r.template = isPlainObject(r.template) ? withDefaults(defaultResponseRuleTemplate(), r.template) : null;
  r.forward = isPlainObject(r.forward) ? withDefaults(defaultResponseRuleForward(), r.forward) : null;
  if (!RESPONSE_RULE_ACTIONS.includes(r.action)) r.action = 'Respond';
  return r;
}

/** A response rule switched to another action, with that action's settings filled in. */
export function withResponseRuleAction(rule, action) {
  const r = { ...rule, action };
  if (action === 'Respond' && !isPlainObject(r.respond)) r.respond = { ...defaultStaticResponse(), statusCode: 404 };
  if (action === 'Redirect' && !isPlainObject(r.redirect)) r.redirect = defaultRedirectResponse();
  if (action === 'Template' && !isPlainObject(r.template)) r.template = defaultResponseRuleTemplate();
  if (action === 'Forward' && !isPlainObject(r.forward)) r.forward = defaultResponseRuleForward();
  return r;
}

/** An endpoint form switched to another Action, with the Respond or Redirect settings filled in. */
export function withEndpointAction(form, action) {
  const f = { ...form, action };
  if (action === 'Respond' && !isPlainObject(f.respond)) f.respond = defaultStaticResponse();
  if (action === 'Redirect' && !isPlainObject(f.redirect)) f.redirect = defaultRedirectResponse();
  return f;
}

// First variable of an action template (static body, header value, Location, Forward path) that the server would
// refuse (StaticResponseRenderer.ValidateTemplate): built-ins, prefixed names, {status}, and bare route parameter
// names are accepted. Null when every variable is accepted.
export function unknownActionTemplateVariable(template) {
  if (template == null) return null;
  const s = String(template);
  let i = 0;
  while (i < s.length) {
    const open = s.indexOf('{', i);
    if (open < 0) break;
    const close = s.indexOf('}', open + 1);
    if (close < 0) break;
    const name = s.substring(open + 1, close);
    if (/[{"'\s]/.test(name)) {
      i = open + 1;
      continue;
    }
    const known =
      name.length === 0 ||
      name.toLowerCase() === 'status' ||
      name.toLowerCase() === 'listener' ||
      /^[A-Za-z_][A-Za-z0-9_]*$/.test(name) ||
      isKnownTemplateVariable(name, null);
    if (!known) return name;
    i = close + 1;
  }
  return null;
}

// Whitespace or a control character anywhere in the text (StaticResponseRenderer.HasWhitespaceOrControl).
function hasWhitespaceOrControl(s) {
  for (let i = 0; i < s.length; i++) {
    const c = s.charCodeAt(i);
    if (c <= 0x20 || c === 0x7f || /\s/.test(s[i])) return true;
  }
  return false;
}

// Location of a redirect (StaticResponseRenderer.ValidateLocationTemplate): an http, https, or {scheme} URL with a
// host, or a path starting with one '/'. Returns a message key under policies.v, or null.
export function redirectLocationProblem(location) {
  const s = location == null ? '' : String(location);
  if (s.trim() === '') return 'locationRequired';
  if (hasWhitespaceOrControl(s)) return 'locationWhitespace';
  const m = /^(https?:\/\/|\{scheme\}:\/\/)(.*)$/i.exec(s);
  if (m) {
    const rest = m[2];
    const end = rest.search(/[/?#]/);
    const authority = end < 0 ? rest : rest.substring(0, end);
    if (authority.length === 0 || authority.includes('@') || authority.includes('\\')) return 'locationHost';
    return null;
  }
  if (s.includes('://') && !s.startsWith('/')) return 'locationScheme';
  return forwardPathProblem(s);
}

// Path of a Forward rule or a relative Location (StaticResponseRenderer.ValidatePathTemplate). A message key or null.
export function forwardPathProblem(path) {
  const s = path == null ? '' : String(path);
  if (s.trim() === '') return 'locationRequired';
  if (hasWhitespaceOrControl(s)) return 'locationWhitespace';
  if (!s.startsWith('/')) return 'locationRelative';
  if (s.startsWith('//') || s.startsWith('/\\')) return 'locationProtocolRelative';
  return null;
}

// A response mode rule's content type: type/subtype, type/*, or */*, without parameters (GatewayResponseModeRule).
export function isResponseModeContentType(value) {
  const v = String(value ?? '').trim();
  if (v === '*/*') return true;
  const slash = v.indexOf('/');
  if (slash <= 0 || slash === v.length - 1 || v.indexOf('/', slash + 1) >= 0) return false;
  const type = v.slice(0, slash);
  const sub = v.slice(slash + 1);
  if (!isToken(type) || type.includes('*')) return false;
  if (sub === '*') return true;
  return isToken(sub) && !sub.includes('*');
}

// The hooks of an endpoint for display: the loaded values over the defaults (a missing or null policy is all defaults).
export function endpointHooks(endpoint) {
  const h = isPlainObject(endpoint) && isPlainObject(endpoint.hooks) ? endpoint.hooks : {};
  const d = defaultHooks();
  return {
    decisionHandler: h.decisionHandler || null,
    decisionTimeoutMs: h.decisionTimeoutMs ?? d.decisionTimeoutMs,
    decisionBodyLimitBytes: Number(h.decisionBodyLimitBytes) || 0,
    decisionBodyRoutes: isPlainObject(h.decisionBodyRoutes) ? h.decisionBodyRoutes : {},
    decisionBodyBufferUnknownLength: h.decisionBodyBufferUnknownLength === true,
    requestBodyFilter: h.requestBodyFilter === true,
    requestBodyFilterRoutes: isPlainObject(h.requestBodyFilterRoutes) ? h.requestBodyFilterRoutes : {},
    webSocketInterceptor: h.webSocketInterceptor || null,
    webSocketMaxMessageBytes: h.webSocketMaxMessageBytes ?? d.webSocketMaxMessageBytes,
    responseModeRules: Array.isArray(h.responseModeRules) ? h.responseModeRules : [],
  };
}

// True when a decision handler or a WebSocket interceptor is named, so hooks run on the endpoint's traffic.
export function hooksActive(endpoint) {
  const h = endpointHooks(endpoint);
  return Boolean(h.decisionHandler || h.webSocketInterceptor);
}

// True when every hooks field is at its default (the compact "No hooks" state).
export function hooksAtDefaults(endpoint) {
  const h = endpointHooks(endpoint);
  return (
    !h.decisionHandler &&
    h.decisionTimeoutMs == null &&
    h.decisionBodyLimitBytes === 0 &&
    Object.keys(h.decisionBodyRoutes).length === 0 &&
    !h.decisionBodyBufferUnknownLength &&
    !h.requestBodyFilter &&
    Object.keys(h.requestBodyFilterRoutes).length === 0 &&
    !h.webSocketInterceptor &&
    Number(h.webSocketMaxMessageBytes) === DEFAULT_WEBSOCKET_MAX_MESSAGE_BYTES &&
    h.responseModeRules.length === 0
  );
}

// Numeric ranges (inclusive) by dotted path, mirroring the C# clamps. Used for validation and the
// min/max attributes of number inputs.
export const RANGES = {
  'hooks.decisionBodyLimitBytes': [0, 268435456],
  'rateLimit.permitLimit': [1, 1000000],
  'rateLimit.windowSeconds': [1, 86400],
  'rateLimit.burst': [0, 1000000],
  'cors.maxAgeSeconds': [0, 86400],
  'affinity.cookie.ttlSeconds': [0, 31536000],
  'affinity.learnedTtlSeconds': [1, 604800],
  'affinity.drainTimeoutMs': [0, 3600000],
  'affinity.learnedRefreshIntervalSeconds': [0, 302400],
  'authentication.jwt.clockSkewSeconds': [0, 3600],
  'authentication.jwt.jwksRefreshSeconds': [30, 86400],
  'authentication.forwardAuth.timeoutMs': [100, 60000],
  'authentication.forwardAuth.cacheTtlSeconds': [0, 3600],
  'authentication.forwardAuth.cacheMaxEntries': [1, 1000000],
  'maintenance.statusCode': [200, 599],
  'maintenance.retryAfterSeconds': [0, 86400],
  'retryPolicy.backoffBaseMs': [0, 60000],
  'retryPolicy.backoffMaxMs': [0, 60000],
  'retryPolicy.budgetPercent': [0, 100],
  'retryPolicy.budgetMinRetries': [0, 10000],
  'retryPolicy.budgetWindowSeconds': [1, 3600],
  'retryPolicy.maxRetryAfterMs': [0, 60000],
  'retryPolicy.waitForOriginMs': [0, 300000],
  'retryPolicy.waitForOriginPollMs': [10, 10000],
  'timeouts.connectTimeoutMs': [0, 600000],
  'timeouts.responseHeadersTimeoutMs': [0, 3600000],
  'timeouts.idleTimeoutMs': [0, 3600000],
  'compression.minSizeBytes': [0, 10485760],
  'compression.maxDecompressedRequestBytes': [0, 2147483647],
  'cache.maxEntryBytes': [1, 67108864],
  'cache.defaultTtlSeconds': [0, 31536000],
  'cache.staleRetentionSeconds': [0, 604800],
  'cache.staleWhileRevalidateSeconds': [0, 604800],
  'cache.staleIfErrorSeconds': [0, 604800],
  'healthCheckRules.port': [0, 65535],
  'healthCheckRules.timeoutMs': [100, 60000],
  'connection.dnsRefreshSeconds': [0, 86400],
  'connection.idleConnectionSeconds': [1, 3600],
  'connection.maxConnections': [0, 100000],
  'connection.srv.minRefreshSeconds': [1, 3600],
  'connection.srv.maxRefreshSeconds': [1, 86400],
  'connection.srv.timeoutMs': [100, 30000],
  'errorTemplate.statusCode': [400, 599],
};

// Defaults by the same dotted path; used to coerce blank number inputs on save.
const NUMBER_DEFAULTS = {
  'rateLimit.permitLimit': 100,
  'rateLimit.windowSeconds': 60,
  'rateLimit.burst': 0,
  'cors.maxAgeSeconds': 600,
  'affinity.cookie.ttlSeconds': 0,
  'affinity.learnedTtlSeconds': 300,
  'affinity.drainTimeoutMs': 30000,
  'affinity.learnedRefreshIntervalSeconds': 0,
  'authentication.jwt.clockSkewSeconds': 60,
  'authentication.jwt.jwksRefreshSeconds': 3600,
  'authentication.forwardAuth.timeoutMs': 5000,
  'authentication.forwardAuth.cacheTtlSeconds': 0,
  'authentication.forwardAuth.cacheMaxEntries': 10000,
  'maintenance.statusCode': 503,
  'maintenance.retryAfterSeconds': 0,
  'retryPolicy.backoffBaseMs': 0,
  'retryPolicy.backoffMaxMs': 2000,
  'retryPolicy.budgetPercent': 0,
  'retryPolicy.budgetMinRetries': 3,
  'retryPolicy.budgetWindowSeconds': 10,
  'retryPolicy.maxRetryAfterMs': 2000,
  'retryPolicy.waitForOriginMs': 0,
  'retryPolicy.waitForOriginPollMs': 250,
  'timeouts.connectTimeoutMs': 0,
  'timeouts.responseHeadersTimeoutMs': 0,
  'timeouts.idleTimeoutMs': 0,
  'compression.minSizeBytes': 1024,
  'compression.maxDecompressedRequestBytes': 104857600,
  'cache.maxEntryBytes': 1048576,
  'cache.defaultTtlSeconds': 0,
  'cache.staleRetentionSeconds': 3600,
  'cache.staleWhileRevalidateSeconds': 0,
  'cache.staleIfErrorSeconds': 0,
  'healthCheckRules.port': 0,
  'healthCheckRules.timeoutMs': 1000,
  'connection.dnsRefreshSeconds': 300,
  'connection.idleConnectionSeconds': 90,
  'connection.maxConnections': 0,
};

// ---- Generic helpers -------------------------------------------------------------------------------

export function isPlainObject(v) {
  return v !== null && typeof v === 'object' && !Array.isArray(v);
}

export function clone(v) {
  return v === undefined ? undefined : JSON.parse(JSON.stringify(v));
}

// Overlay `value` on `defaults`, recursing into nested plain objects of the defaults. Every key of
// `value` survives (unknown fields are preserved); null/undefined values fall back to the default
// only for keys whose default is a non-null object or array (never-null members on the server).
export function withDefaults(defaults, value) {
  if (!isPlainObject(value)) return clone(defaults);
  const out = { ...clone(value) };
  for (const [k, d] of Object.entries(defaults)) {
    const v = value[k];
    if (v === undefined) out[k] = clone(d);
    else if (isPlainObject(d) && Object.keys(d).length > 0) out[k] = withDefaults(d, v);
    else if ((Array.isArray(d) || isPlainObject(d)) && v === null) out[k] = clone(d);
  }
  return out;
}

export function getIn(obj, path) {
  const keys = Array.isArray(path) ? path : String(path).split('.');
  return keys.reduce((o, k) => (o == null ? undefined : o[k]), obj);
}

// Immutable set; creates intermediate objects as needed.
export function setIn(obj, path, value) {
  const keys = Array.isArray(path) ? path : String(path).split('.');
  if (keys.length === 0) return value;
  const [head, ...rest] = keys;
  const base = Array.isArray(obj) ? [...obj] : { ...(obj || {}) };
  base[head] = rest.length === 0 ? value : setIn(base[head], rest, value);
  return base;
}

export function deepEqual(a, b) {
  if (a === b) return true;
  if (a == null || b == null) return a == null && b == null;
  if (typeof a !== typeof b) return false;
  if (Array.isArray(a)) {
    if (!Array.isArray(b) || a.length !== b.length) return false;
    return a.every((v, i) => deepEqual(v, b[i]));
  }
  if (typeof a === 'object') {
    if (Array.isArray(b)) return false;
    const ka = Object.keys(a).filter((k) => a[k] !== undefined);
    const kb = Object.keys(b).filter((k) => b[k] !== undefined);
    if (ka.length !== kb.length) return false;
    return ka.every((k) => Object.prototype.hasOwnProperty.call(b, k) && deepEqual(a[k], b[k]));
  }
  return false;
}

const arr = (v) => (Array.isArray(v) ? v : []);
const obj = (v) => (isPlainObject(v) ? v : {});

// Blank string -> null, otherwise the trimmed-or-raw string (raw preserves intentional spacing in bodies).
function blankToNull(v, trim = true) {
  if (v == null) return null;
  const s = String(v);
  if (s.trim() === '') return null;
  return trim ? s.trim() : s;
}

function coerceNumber(v, fallback) {
  if (v === '' || v == null) return fallback;
  const n = Number(v);
  return Number.isFinite(n) ? Math.trunc(n) : fallback;
}

// ---- Match expressions -----------------------------------------------------------------------------
//
// An endpoint's `match` (server MatchExpression) is null or a node with exactly one member set: `all` or
// `any` (arrays of nodes), `not` (one node), or `condition` (a leaf shaped like a flat match condition).
// Nodes are addressed by a path of child indices from the root; the single child of a `not` is index 0.

// A new leaf node holding an empty condition.
export const defaultMatchLeaf = () => ({ condition: defaultMatchCondition() });

// A new group of the given kind ('all', 'any', or 'not') holding one empty condition.
export function defaultMatchGroup(kind = 'all') {
  if (kind === 'not') return { not: defaultMatchLeaf() };
  return { [kind === 'any' ? 'any' : 'all']: [defaultMatchLeaf()] };
}

// Kind of a node: 'all', 'any', 'not', 'condition', or null when no member is set. Null members (the
// server may serialize unset members as null) are ignored; the first set member wins.
export function matchNodeKind(node) {
  if (!isPlainObject(node)) return null;
  if (Array.isArray(node.all)) return 'all';
  if (Array.isArray(node.any)) return 'any';
  if (node.not !== undefined && node.not !== null) return 'not';
  if (isPlainObject(node.condition)) return 'condition';
  // A Not group whose child was removed in the editor: kept as { not: null } until a child is added.
  if (Object.prototype.hasOwnProperty.call(node, 'not') && node.not === null && !hasOtherMember(node, 'not')) return 'not';
  return null;
}

function hasOtherMember(node, except) {
  return ['all', 'any', 'not', 'condition'].some((k) => k !== except && Object.prototype.hasOwnProperty.call(node, k));
}

export function isMatchGroupKind(kind) {
  return kind === 'all' || kind === 'any' || kind === 'not';
}

// Children of a group node (the one child of a Not, when set); [] for leaves.
export function matchNodeChildren(node) {
  const kind = matchNodeKind(node);
  if (kind === 'all' || kind === 'any') return node[kind];
  if (kind === 'not') return node.not == null ? [] : [node.not];
  return [];
}

// Normalize a match expression, preserving unknown fields. Null (or anything that is not an object) is null.
export function normalizeMatchExpression(node) {
  if (!isPlainObject(node)) return null;
  const out = clone(node);
  const kind = matchNodeKind(node);
  // Drop members the server serialized as null beside the one that is set, so edits see a single member.
  if (kind != null && node[kind] != null)
    ['all', 'any', 'not', 'condition'].forEach((k) => {
      if (k !== kind && out[k] === null) delete out[k];
    });
  if (kind === 'all' || kind === 'any') out[kind] = node[kind].map((c) => normalizeMatchExpression(c)).filter((c) => c != null);
  else if (kind === 'not') out.not = normalizeMatchExpression(node.not);
  else if (kind === 'condition') out.condition = withDefaults(defaultMatchCondition(), node.condition);
  return out;
}

// The node at `path`, or undefined.
export function getMatchNode(root, path) {
  let node = root;
  for (const i of path) {
    node = matchNodeChildren(node)[i];
    if (node === undefined) return undefined;
  }
  return node;
}

// Replace the children of a group node, keeping its kind (a Not keeps the first child, or null).
function withMatchChildren(node, children) {
  const kind = matchNodeKind(node);
  if (kind === 'not') return { ...node, not: children.length > 0 ? children[0] : null };
  return { ...node, [kind]: children };
}

// Immutable update: replaces the node at `path` with fn(node).
export function updateMatchNode(root, path, fn) {
  if (path.length === 0) return fn(root);
  const [head, ...rest] = path;
  const children = matchNodeChildren(root).slice();
  children[head] = updateMatchNode(children[head], rest, fn);
  return withMatchChildren(root, children);
}

// Immutable removal of the node at `path` (a non-empty path). Removing the child of a Not leaves the Not
// empty ({ not: null }) so another child can be added in its place.
export function removeMatchNode(root, path) {
  const parentPath = path.slice(0, -1);
  const index = path[path.length - 1];
  return updateMatchNode(root, parentPath, (parent) =>
    withMatchChildren(
      parent,
      matchNodeChildren(parent).filter((_, i) => i !== index)
    )
  );
}

// Immutable append of a child to the group at `path` (a Not takes it only while it is empty).
export function addMatchChild(root, path, child) {
  return updateMatchNode(root, path, (group) => {
    const kind = matchNodeKind(group);
    if (kind === 'not') return group.not == null ? { ...group, not: child } : group;
    if (kind !== 'all' && kind !== 'any') return group;
    return { ...group, [kind]: [...group[kind], child] };
  });
}

// A group switched to another kind without losing entries: All <-> Any keeps the list; a group with several
// entries becomes Not of a group of the previous kind (Not(Any(a, b)) holds when none hold); one entry becomes
// the Not's child; a Not becomes a list holding its child.
export function setMatchGroupKind(node, kind) {
  const from = matchNodeKind(node);
  if (!isMatchGroupKind(from) || !isMatchGroupKind(kind) || from === kind) return node;
  const children = matchNodeChildren(node);
  const rest = { ...node };
  delete rest.all;
  delete rest.any;
  delete rest.not;
  delete rest.condition;
  if (kind === 'not') {
    if (children.length === 0) return { ...rest, not: null };
    if (children.length === 1) return { ...rest, not: children[0] };
    return { ...rest, not: { [from]: children } };
  }
  return { ...rest, [kind]: children };
}

// Total node count (groups and leaves) and depth (root is level 1) of an expression.
export function matchExpressionStats(node) {
  if (!isPlainObject(node)) return { nodes: 0, depth: 0, leaves: 0 };
  let nodes = 1;
  let depth = 1;
  let leaves = matchNodeKind(node) === 'condition' ? 1 : 0;
  for (const c of matchNodeChildren(node)) {
    const s = matchExpressionStats(c);
    nodes += s.nodes;
    leaves += s.leaves;
    depth = Math.max(depth, s.depth + 1);
  }
  return { nodes, depth, leaves };
}

export function matchSourceNeedsName(source) {
  return MATCH_SOURCES_NEEDING_NAME.includes(source);
}

// One condition as sent to the server: trimmed name, no name for nameless sources (the server's setter
// rejects a blank one), and a null value for Present/Absent when blank.
export function buildMatchConditionPayload(c) {
  const out = { ...c };
  const name = String(c.name ?? '').trim();
  if (matchSourceNeedsName(c.source)) out.name = name;
  else if (name === '') delete out.name;
  else out.name = name;
  out.value = VALUELESS_OPERATORS.includes(c.operator) ? (c.value === '' ? null : c.value ?? null) : c.value ?? '';
  return out;
}

// One node as sent to the server: exactly one member per node; null for a node with no member.
export function buildMatchExpressionPayload(node) {
  const kind = matchNodeKind(node);
  if (kind === 'all' || kind === 'any') return { [kind]: node[kind].map(buildMatchExpressionPayload).filter((c) => c != null) };
  if (kind === 'not') return { not: node.not == null ? null : buildMatchExpressionPayload(node.not) };
  if (kind === 'condition') return { condition: buildMatchConditionPayload(withDefaults(defaultMatchCondition(), node.condition)) };
  return null;
}

// A light check for regex constructs the .NET non-backtracking engine rejects (backreferences, lookarounds,
// atomic groups, conditionals). The server is authoritative; this only catches the common cases early.
export function regexNeedsBacktracking(pattern) {
  const s = String(pattern ?? '');
  let inClass = false;
  for (let i = 0; i < s.length; i++) {
    const ch = s[i];
    if (ch === '\\') {
      const next = s[i + 1];
      if (!inClass && next != null && /[1-9]/.test(next)) return true;
      if (!inClass && next === 'k' && (s[i + 2] === '<' || s[i + 2] === "'")) return true;
      i++;
      continue;
    }
    if (inClass) {
      if (ch === ']') inClass = false;
      continue;
    }
    if (ch === '[') {
      inClass = true;
      if (s[i + 1] === ']') i++;
      continue;
    }
    if (ch === '(' && s[i + 1] === '?') {
      const rest = s.substring(i + 2, i + 5);
      if (/^(=|!|<=|<!|>|\()/.test(rest)) return true;
    }
  }
  return false;
}

// Comma-separated CIDR list entries that are not an address or range ([] when all are valid).
export function invalidCidrEntries(value) {
  return String(value ?? '')
    .split(',')
    .map((x) => x.trim())
    .filter((x) => x !== '' && !isValidCidr(x));
}

function cidrListIsBlank(value) {
  return String(value ?? '')
    .split(',')
    .every((x) => x.trim() === '');
}

const SUMMARY_LIST_OPERATORS = ['In', 'Cidr'];

// One condition as readable text, e.g. `header x-beta = "1"` or `client IP in 10.0.0.0/8`.
export function matchConditionSummary(condition, t) {
  const c = withDefaults(defaultMatchCondition(), condition);
  const source = MATCH_SOURCES.includes(c.source) ? t(`policies.match.summary.sources.${c.source}`) : String(c.source);
  const name = String(c.name ?? '').trim();
  const subject = matchSourceNeedsName(c.source) && name !== '' ? `${source} ${name}` : source;
  const op = MATCH_OPERATORS.includes(c.operator) ? t(`policies.match.summary.operators.${c.operator}`) : String(c.operator);
  let text;
  if (VALUELESS_OPERATORS.includes(c.operator)) text = t('policies.match.summary.leafNoValue', { subject, op });
  else {
    const raw = String(c.value ?? '');
    const value = SUMMARY_LIST_OPERATORS.includes(c.operator) ? raw.split(',').map((x) => x.trim()).filter(Boolean).join(', ') : `"${raw}"`;
    text = t('policies.match.summary.leaf', { subject, op, value });
  }
  return c.ignoreCase && c.operator !== 'Cidr' && !VALUELESS_OPERATORS.includes(c.operator)
    ? t('policies.match.summary.ignoreCase', { text })
    : text;
}

// A whole expression as one line, e.g. `ANY(header x-beta = "1", ALL(client IP in 10.0.0.0/8, NOT(cookie legacy present)))`.
export function matchExpressionSummary(node, t) {
  const kind = matchNodeKind(node);
  if (kind === 'condition') return matchConditionSummary(node.condition, t);
  if (isMatchGroupKind(kind)) {
    const inner = matchNodeChildren(node).map((c) => matchExpressionSummary(c, t)).join(', ');
    return `${t(`policies.match.summary.kinds.${kind}`)}(${inner})`;
  }
  return '?';
}

// Everything an endpoint's request must satisfy beyond path and method: the flat conditions and the
// expression, joined with AND. Empty string when neither is set. Long text is cut at `max` characters.
export function endpointMatchSummary(endpoint, t, max = 600) {
  const e = isPlainObject(endpoint) ? endpoint : {};
  const parts = arr(e.matchConditions).map((c) => matchConditionSummary(c, t));
  if (isPlainObject(e.match)) parts.push(matchExpressionSummary(e.match, t));
  const text = parts.join(` ${t('policies.match.summary.and')} `);
  return text.length > max ? `${text.substring(0, max - 1)}…` : text;
}

// Location of the node at `path` for messages, e.g. "Any › 2 › Not": each group's kind, the 1-based position of
// each entry in an All or Any, and "Condition" for a leaf.
export function matchNodeLocation(root, path, t) {
  const label = (node) => {
    const kind = matchNodeKind(node);
    return kind ? t(`policies.match.expr.kinds.${kind}`) : '?';
  };
  const parts = [label(root)];
  let node = root;
  for (const i of path) {
    const kind = matchNodeKind(node);
    if (kind === 'all' || kind === 'any') parts.push(String(i + 1));
    node = matchNodeChildren(node)[i];
    parts.push(label(node));
  }
  return parts.join(' › ');
}

function validateMatchConditionAt(errors, t, c, where) {
  const name = String(c.name ?? '').trim();
  if (matchSourceNeedsName(c.source)) {
    if (name === '') errors.push(t('policies.v.matchExprName', { where, source: c.source }));
    else if (c.source === 'Header' && !isToken(name)) errors.push(t('policies.v.matchExprHeaderName', { where, value: name }));
  }
  if (!VALUELESS_OPERATORS.includes(c.operator) && (c.value == null || c.value === ''))
    errors.push(t('policies.v.matchExprValue', { where, op: c.operator }));
  else if (c.operator === 'Cidr') {
    const bad = invalidCidrEntries(c.value);
    if (bad.length > 0) errors.push(t('policies.v.matchExprCidr', { where, value: bad[0] }));
    else if (cidrListIsBlank(c.value)) errors.push(t('policies.v.matchExprValue', { where, op: c.operator }));
  } else if (c.operator === 'Regex' && regexNeedsBacktracking(c.value))
    errors.push(t('policies.v.matchExprRegex', { where }));
}

// Client-side mirror of the server's InvalidMatchExpression checks. Returns translated messages.
export function validateMatchExpression(root, t) {
  const errors = [];
  if (root == null) return errors;
  if (!isPlainObject(root)) return [t('policies.v.matchExprNode', { where: '?' })];
  const stats = matchExpressionStats(root);
  if (stats.nodes > MAX_MATCH_EXPRESSION_NODES)
    errors.push(t('policies.v.matchExprNodes', { total: stats.nodes, max: MAX_MATCH_EXPRESSION_NODES }));
  let depthReported = false;
  const visit = (node, path) => {
    const where = matchNodeLocation(root, path, t);
    if (path.length + 1 > MAX_MATCH_EXPRESSION_DEPTH) {
      if (!depthReported) errors.push(t('policies.v.matchExprDepth', { where, max: MAX_MATCH_EXPRESSION_DEPTH }));
      depthReported = true;
      return;
    }
    const kind = matchNodeKind(node);
    if (kind == null) errors.push(t('policies.v.matchExprNode', { where }));
    else if (kind === 'condition') validateMatchConditionAt(errors, t, withDefaults(defaultMatchCondition(), node.condition), where);
    else {
      const children = matchNodeChildren(node);
      if (children.length === 0) errors.push(t('policies.v.matchExprEmpty', { where }));
      children.forEach((c, i) => visit(c, [...path, i]));
    }
  };
  visit(root, []);
  return errors;
}

// ---- Endpoint normalization ------------------------------------------------------------------------

// Normalize the policy members of an endpoint record, preserving every other field.
export function normalizeEndpointPolicies(endpoint) {
  const e = isPlainObject(endpoint) ? endpoint : {};
  const auth = withDefaults(defaultAuthentication(), e.authentication);
  auth.apiKey.keys = arr(auth.apiKey.keys).map((k) => withDefaults(defaultStaticKey(), k));
  auth.jwt.requiredClaims = { ...obj(auth.jwt.requiredClaims) };
  auth.jwt.forwardClaims = { ...obj(auth.jwt.forwardClaims) };
  auth.basic.users = arr(auth.basic.users).map((u) => withDefaults(defaultBasicUser(), u));
  auth.forwardAuth.requestHeaders = arr(auth.forwardAuth.requestHeaders).slice();
  auth.forwardAuth.responseHeaders = arr(auth.forwardAuth.responseHeaders).slice();
  return {
    ...clone(e),
    hosts: arr(e.hosts).slice(),
    matchConditions: arr(e.matchConditions).map((c) => withDefaults(defaultMatchCondition(), c)),
    match: normalizeMatchExpression(e.match),
    headerRules: arr(e.headerRules).map((r) => withDefaults(defaultHeaderRule(), r)),
    rateLimit: withDefaults(defaultRateLimit(), e.rateLimit),
    cors: isPlainObject(e.cors) ? withDefaults(defaultCors(), e.cors) : null,
    affinity: withDefaults(defaultAffinity(), e.affinity),
    authentication: auth,
    ipFilter: withDefaults(defaultIpFilter(), e.ipFilter),
    maintenance: withDefaults(defaultMaintenance(), e.maintenance),
    retryPolicy: withDefaults(defaultRetryPolicy(), e.retryPolicy),
    loadBalancingKey: withDefaults(defaultLoadBalancingKey(), e.loadBalancingKey),
    timeouts: withDefaults(defaultTimeouts(), e.timeouts),
    compression: normalizeCompression(e.compression),
    cache: normalizeCache(e.cache),
    pinningRules: arr(e.pinningRules).map((r) => withDefaults(defaultPinningRule(), r)),
    history: isPlainObject(e.history) ? normalizeHistory(e.history) : null,
    action: endpointAction(e),
    respond: isPlainObject(e.respond) ? normalizeStaticResponse(e.respond) : null,
    redirect: isPlainObject(e.redirect) ? withDefaults(defaultRedirectResponse(), e.redirect) : null,
    responseRules: arr(e.responseRules).map(normalizeResponseRule),
  };
}

// A history policy with defaults. Redaction (7.4.0) is filled in only when the record carries it, so a policy without
// endpoint rules is sent back exactly as before.
function normalizeHistory(value) {
  const h = withDefaults(defaultHistory(), value);
  if (isPlainObject(value.redaction)) {
    h.redaction = withDefaults(defaultHistoryRedaction(), value.redaction);
    h.redaction.rules = arr(h.redaction.rules).map((r) => withDefaults(defaultRedactionRule(), r));
  }
  return h;
}

// A history sample rate from the form: a number from 0 to 1, or null when it is not one.
export function parseSampleRate(value) {
  if (value === '' || value == null) return null;
  const n = Number(value);
  return Number.isFinite(n) && n >= 0 && n <= 1 ? n : null;
}

function normalizeCache(value) {
  const c = withDefaults(defaultCache(), value);
  c.varyHeaders = arr(c.varyHeaders).slice();
  return c;
}

function normalizeCompression(value) {
  const c = withDefaults(defaultCompression(), value);
  c.encodings = arr(c.encodings).filter((e, i, all) => COMPRESSION_ENCODINGS.includes(e) && all.indexOf(e) === i);
  c.contentTypes = arr(c.contentTypes).slice();
  return c;
}

// Which of the offered encodings a client sending this Accept-Encoding header would get, mirroring the
// server's negotiation (ResponseCompressor.Negotiate): highest q wins, ties go to the offered order, * covers
// unnamed encodings, q=0 refuses. Returns the encoding name or null.
export function negotiateEncoding(acceptEncoding, offered) {
  const list = arr(offered);
  if (!acceptEncoding || !String(acceptEncoding).trim() || list.length === 0) return null;
  const q = {};
  String(acceptEncoding)
    .split(',')
    .forEach((part) => {
      const [rawCoding, ...params] = part.split(';');
      let coding = rawCoding.trim().toLowerCase();
      if (!coding) return;
      if (coding === 'x-gzip') coding = 'gzip';
      let quality = 1;
      params.forEach((p) => {
        const m = /^\s*q=([0-9.]+)\s*$/i.exec(p);
        if (m) quality = Math.min(1, Math.max(0, Number(m[1]) || 0));
      });
      if (!(coding in q) || quality > q[coding]) q[coding] = quality;
    });
  let best = null;
  let bestQ = 0;
  list.forEach((e) => {
    const token = COMPRESSION_TOKENS[e];
    const quality = token in q ? q[token] : '*' in q ? q['*'] : 0;
    if (quality > bestQ) {
      best = e;
      bestQ = quality;
    }
  });
  return best;
}

// A compressible content type pattern: type/subtype, type/*, type/*+suffix, or */* (PolicyValidator).
export function isContentTypePattern(value) {
  const v = String(value ?? '').trim();
  const slash = v.indexOf('/');
  if (slash <= 0 || slash === v.length - 1 || v.indexOf('/', slash + 1) >= 0) return false;
  const type = v.slice(0, slash);
  const sub = v.slice(slash + 1);
  if (type === '*') return sub === '*';
  if (!isToken(type) || type.includes('*')) return false;
  if (sub === '*') return true;
  if (sub.startsWith('*+')) return sub.length > 2 && isToken(sub.slice(2)) && !sub.slice(2).includes('*');
  return isToken(sub) && !sub.includes('*');
}

// Client-only or server-computed members that must not be sent back.
const ENDPOINT_CLIENT_ONLY = ['routes'];

// Build the PUT/POST body for an endpoint from the edited form: the whole object (unknown fields
// included), with numbers coerced, optional strings blanked to null, and computed members dropped.
export function buildEndpointPayload(form) {
  const p = normalizeEndpointPolicies(form);
  ENDPOINT_CLIENT_ONLY.forEach((k) => delete p[k]);

  p.hosts = p.hosts.map((h) => String(h).trim()).filter(Boolean);
  p.matchConditions = p.matchConditions.map(buildMatchConditionPayload);
  p.match = p.match == null ? null : buildMatchExpressionPayload(p.match);
  p.headerRules = p.headerRules.map((r) => ({
    ...r,
    name: String(r.name ?? '').trim(),
    value: r.action === 'Remove' ? (r.value === '' ? null : r.value) : r.value ?? '',
  }));

  delete p.rateLimit.effectiveBurst;
  p.rateLimit.keyName = blankToNull(p.rateLimit.keyName);
  p.affinity.keySource = p.affinity.keySource || null;
  p.affinity.keyName = blankToNull(p.affinity.keyName);
  p.affinity.learnFromResponseHeader = blankToNull(p.affinity.learnFromResponseHeader);

  delete p.authentication.anyBuiltInEnabled;
  const ak = p.authentication.apiKey;
  ak.queryParameter = blankToNull(ak.queryParameter);
  ak.keys = ak.keys.map((k) => ({
    ...k,
    name: String(k.name ?? '').trim() || 'api-key',
    key: blankToNull(k.key, false),
    keySha256: blankToNull(k.keySha256),
  }));
  const jwt = p.authentication.jwt;
  jwt.jwksUrl = blankToNull(jwt.jwksUrl);
  jwt.signingKey = blankToNull(jwt.signingKey, false);
  jwt.identityClaim = String(jwt.identityClaim ?? '').trim() || 'sub';
  const basic = p.authentication.basic;
  basic.realm = String(basic.realm ?? '').trim() || 'Switchboard';
  basic.users = basic.users.map((u) => ({
    ...u,
    username: String(u.username ?? '').trim(),
    passwordHash: String(u.passwordHash ?? '').trim(),
    active: u.active !== false,
  }));
  const fa = p.authentication.forwardAuth;
  fa.url = blankToNull(fa.url);
  fa.method = String(fa.method ?? '').trim().toUpperCase() || 'GET';
  fa.requestHeaders = fa.requestHeaders.map((h) => String(h).trim()).filter(Boolean);
  fa.responseHeaders = fa.responseHeaders.map((h) => String(h).trim()).filter(Boolean);
  fa.identityHeader = blankToNull(fa.identityHeader);
  fa.cacheKeyHeader = blankToNull(fa.cacheKeyHeader);
  fa.cacheKeyCookie = blankToNull(fa.cacheKeyCookie);
  fa.tls.validateCertificate = fa.tls.validateCertificate !== false;
  fa.tls.trustedCaCertificateFile = blankToNull(fa.tls.trustedCaCertificateFile);
  fa.tls.serverName = blankToNull(fa.tls.serverName);
  fa.tls.clientCertificateFile = blankToNull(fa.tls.clientCertificateFile);
  fa.tls.clientKeyFile = blankToNull(fa.tls.clientKeyFile);

  p.maintenance.body = blankToNull(p.maintenance.body, false);
  p.compression.contentTypes = p.compression.contentTypes.map((c) => String(c).trim().toLowerCase()).filter(Boolean);
  if (p.compression.encodings.length === 0) p.compression.encodings = defaultCompression().encodings;
  p.cache.varyHeaders = p.cache.varyHeaders.map((h) => String(h).trim()).filter(Boolean);
  p.retryPolicy.retryOnStatusCodes = p.retryPolicy.retryOnStatusCodes.map((c) => Number(c)).filter((c) => Number.isFinite(c));
  if (!LB_KEY_SOURCES.includes(p.loadBalancingKey.keySource)) p.loadBalancingKey.keySource = 'ClientIp';
  p.loadBalancingKey.keyName = KEY_SOURCES_NEEDING_NAME.includes(p.loadBalancingKey.keySource) ? blankToNull(p.loadBalancingKey.keyName) : null;
  if (!LB_FALLBACK_MODES.includes(p.loadBalancingKey.fallback)) p.loadBalancingKey.fallback = 'RoundRobin';

  p.pinningRules = p.pinningRules.map((r) => ({
    ...r,
    name: blankToNull(r.name),
    keyName: blankToNull(r.keyName),
    values: arr(r.values).map((v) => String(v)),
  }));

  if (p.history) {
    const rate = parseSampleRate(p.history.sampleRate);
    p.history.sampleRate = rate == null ? 1 : rate;
    if (p.history.redaction) p.history.redaction.rules = p.history.redaction.rules.map(cleanRedactionRule);
  }

  if (p.respond) p.respond = buildStaticResponsePayload(p.respond, 200);
  if (p.redirect) p.redirect = buildRedirectPayload(p.redirect);
  p.responseRules = p.responseRules.map(buildResponseRulePayload);

  let out = p;
  for (const [path, fallback] of Object.entries(NUMBER_DEFAULTS)) {
    const head = path.split('.')[0];
    if (head === 'healthCheckRules' || head === 'connection') continue;
    if (head === 'cors' && out.cors == null) continue;
    out = setIn(out, path, coerceNumber(getIn(out, path), fallback));
  }
  return out;
}

function buildStaticResponsePayload(r, fallbackStatus) {
  const status = Number(r.statusCode);
  const headers = {};
  Object.entries(obj(r.headers)).forEach(([k, v]) => {
    const name = String(k).trim();
    if (name) headers[name] = v == null ? '' : String(v);
  });
  return {
    ...r,
    statusCode: Number.isInteger(status) ? status : fallbackStatus,
    contentType: String(r.contentType ?? '').trim() || DEFAULT_STATIC_CONTENT_TYPE,
    body: r.body == null || r.body === '' ? null : String(r.body),
    headers,
  };
}

function buildRedirectPayload(r) {
  const status = Number(r.statusCode);
  return {
    ...r,
    statusCode: Number.isInteger(status) ? status : 302,
    location: String(r.location ?? '').trim(),
    preserveQuery: r.preserveQuery === true,
  };
}

// One response rule for the server: the settings of the rule's own action only (the others are null), a match
// without a header carries no operator value, and blank names and paths are null.
function buildResponseRulePayload(rule) {
  const r = normalizeResponseRule(rule);
  const header = blankToNull(r.match.header);
  const valueless = VALUELESS_OPERATORS.includes(r.match.operator);
  const template = Number(r.template?.statusCode);
  return {
    ...r,
    name: blankToNull(r.name),
    match: {
      ...r.match,
      statusCodes: String(r.match.statusCodes ?? '').trim(),
      header,
      operator: header ? r.match.operator : 'Present',
      value: header && !valueless ? (r.match.value == null ? '' : String(r.match.value)) : null,
      ignoreCase: r.match.ignoreCase !== false,
    },
    respond: r.action === 'Respond' ? buildStaticResponsePayload(r.respond ?? defaultStaticResponse(), 404) : null,
    redirect: r.action === 'Redirect' ? buildRedirectPayload(r.redirect ?? defaultRedirectResponse()) : null,
    template: r.action === 'Template' ? { ...(r.template ?? {}), statusCode: Number.isInteger(template) ? template : 0 } : null,
    forward:
      r.action === 'Forward'
        ? { ...(r.forward ?? {}), origin: String(r.forward?.origin ?? '').trim(), path: blankToNull(r.forward?.path) }
        : null,
  };
}

// ---- Origin normalization --------------------------------------------------------------------------

export function normalizeOriginPolicies(origin) {
  const o = isPlainObject(origin) ? origin : {};
  const rules = withDefaults(defaultHealthCheckRules(), o.healthCheckRules);
  rules.headers = { ...obj(rules.headers) };
  return {
    ...clone(o),
    healthCheckRules: rules,
    connection: normalizeConnection(o.connection),
  };
}

function normalizeConnection(value) {
  const c = withDefaults(defaultConnection(), value);
  // Absent (or null) means SRV discovery is off; the key is left out so a 7.3 origin round-trips unchanged.
  if (isPlainObject(c.srv)) {
    c.srv = withDefaults(defaultOriginSrv(), c.srv);
    c.srv.resolvers = arr(c.srv.resolvers).slice();
  } else {
    delete c.srv;
  }
  return c;
}

export function buildOriginPayload(form) {
  const p = normalizeOriginPolicies(form);
  const h = p.healthCheckRules;
  h.expectedStatusCodes = blankToNull(h.expectedStatusCodes);
  h.bodyContains = blankToNull(h.bodyContains, false);
  h.hostHeader = blankToNull(h.hostHeader);
  h.port = coerceNumber(h.port, NUMBER_DEFAULTS['healthCheckRules.port']);
  h.timeoutMs = coerceNumber(h.timeoutMs, NUMBER_DEFAULTS['healthCheckRules.timeoutMs']);
  const c = p.connection;
  c.dnsRefreshSeconds = coerceNumber(c.dnsRefreshSeconds, NUMBER_DEFAULTS['connection.dnsRefreshSeconds']);
  c.idleConnectionSeconds = coerceNumber(c.idleConnectionSeconds, NUMBER_DEFAULTS['connection.idleConnectionSeconds']);
  c.maxConnections = coerceNumber(c.maxConnections, NUMBER_DEFAULTS['connection.maxConnections']);
  if (!ORIGIN_PROTOCOLS.includes(c.protocol)) c.protocol = 'Http11';
  c.protocolFallback = c.protocolFallback !== false;
  if (c.srv) {
    c.srv.name = String(c.srv.name ?? '').trim().replace(/\.$/, '');
    c.srv.resolvers = c.srv.resolvers.map((r) => String(r).trim()).filter(Boolean);
    c.srv.minRefreshSeconds = coerceNumber(c.srv.minRefreshSeconds, 5);
    c.srv.maxRefreshSeconds = coerceNumber(c.srv.maxRefreshSeconds, 300);
    c.srv.timeoutMs = coerceNumber(c.srv.timeoutMs, 2000);
  }
  const tls = c.tls;
  tls.validateCertificate = tls.validateCertificate !== false;
  tls.trustedCaCertificateFile = blankToNull(tls.trustedCaCertificateFile);
  tls.serverName = blankToNull(tls.serverName);
  tls.clientCertificateFile = blankToNull(tls.clientCertificateFile);
  tls.clientKeyFile = blankToNull(tls.clientKeyFile);
  return p;
}

// ---- Global settings normalization -----------------------------------------------------------------

export function normalizeGlobalPolicies(settings) {
  const s = isPlainObject(settings) ? settings : {};
  return {
    ...s,
    forwarding: withDefaults(defaultForwarding(), s.forwarding),
    cors: withDefaults(defaultCors(), s.cors),
    errorResponses: arr(s.errorResponses).map((t) => withDefaults(defaultErrorTemplate(), t)),
  };
}

export function buildSettingsPayload(draft, metaKeys = []) {
  const p = clone(draft) || {};
  metaKeys.forEach((k) => delete p[k]);
  if (isPlainObject(p.cors)) p.cors.maxAgeSeconds = coerceNumber(p.cors.maxAgeSeconds, 600);
  if (Array.isArray(p.errorResponses)) {
    p.errorResponses = p.errorResponses.map((t) => ({
      ...t,
      statusCode: coerceNumber(t.statusCode, 500),
      body: t.body ?? '',
    }));
  }
  // Certificates (7.4.0): only when the server sent the section; PUT replaces it only when the body carries it.
  if (isPlainObject(p.certificates)) p.certificates = buildCertificateSettingsPayload(p.certificates);
  const redaction = p.requestHistory?.redaction;
  if (isPlainObject(redaction)) {
    redaction.rules = arr(redaction.rules).map(cleanRedactionRule);
    redaction.hashKey = redaction.hashKey === '' ? null : redaction.hashKey ?? null;
  }
  return p;
}

// Secret field semantics: the server masks a stored secret as SECRET_MASK and keeps the stored value
// when the mask comes back. These helpers keep that contract explicit.
export function secretState(value) {
  if (value === SECRET_MASK) return 'stored';
  if (value === '') return 'cleared';
  if (value == null) return 'unset';
  return 'changed';
}

export function generateSecret(bytes = 32) {
  const buf = new Uint8Array(bytes);
  (globalThis.crypto || window.crypto).getRandomValues(buf);
  let bin = '';
  buf.forEach((b) => {
    bin += String.fromCharCode(b);
  });
  return btoa(bin);
}

// ---- Validation primitives -------------------------------------------------------------------------

const TOKEN_SEPARATORS = '()<>@,;:\\"/[]?={}';

// RFC 7230 token (header / cookie name), matching PolicyValidator.IsToken.
export function isToken(value) {
  if (value == null || value === '') return false;
  for (const ch of String(value)) {
    const c = ch.charCodeAt(0);
    if (c <= 32 || c >= 127) return false;
    if (TOKEN_SEPARATORS.includes(ch)) return false;
  }
  return true;
}

export function isProtectedHeader(name) {
  if (name == null || String(name).trim() === '') return true;
  return PROTECTED_HEADERS.includes(String(name).trim().toLowerCase());
}

// First unknown {variable} in a template, or null when all are known. `extras`, when given, is the
// complete set of accepted names (error response templates).
export function unknownTemplateVariable(template, extras = null) {
  if (template == null) return null;
  const s = String(template);
  let i = 0;
  while (i < s.length) {
    const open = s.indexOf('{', i);
    if (open < 0) break;
    const close = s.indexOf('}', open + 1);
    if (close < 0) break;
    const name = s.substring(open + 1, close);
    // A span containing quotes, whitespace, or another brace is literal JSON structure (for example a
    // maintenance body {"error":"{request_id}"}), not a variable; rescan from the next character.
    if (/[{"'\s]/.test(name)) {
      i = open + 1;
      continue;
    }
    if (name.length > 0 && !isKnownTemplateVariable(name, extras)) return name;
    i = close + 1;
  }
  return null;
}

function isKnownTemplateVariable(name, extras) {
  if (extras) return extras.some((x) => x.toLowerCase() === name.toLowerCase());
  if (TEMPLATE_VARIABLES.includes(name.toLowerCase())) return true;
  let sep = name.indexOf(':');
  if (sep < 0 && name.toLowerCase().startsWith('route.')) sep = 5;
  if (sep <= 0 || sep === name.length - 1) return false;
  return TEMPLATE_PREFIXES.includes(name.substring(0, sep).toLowerCase());
}

// Host pattern: exact name, '*', or '*.example.com' (HostMatcher.IsValidPattern).
export function isValidHostPattern(pattern) {
  if (pattern == null) return false;
  let p = String(pattern).trim();
  if (p === '') return false;
  if (p === '*') return true;
  if (p.startsWith('*.')) p = p.substring(2);
  if (p.length === 0 || p.includes('*') || p.includes('/') || p.includes(' ')) return false;
  // Strip an optional port, keeping bracketed IPv6 literals intact.
  if (p.startsWith('[')) {
    const end = p.indexOf(']');
    if (end < 0) return false;
    return isIpv6(p.substring(1, end));
  }
  const colon = p.lastIndexOf(':');
  if (colon > 0 && p.indexOf(':') === colon) p = p.substring(0, colon);
  if (isIpv4(p) || isIpv6(p)) return true;
  return /^(?=.{1,253}$)([A-Za-z0-9_]([A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)(\.[A-Za-z0-9_]([A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)*\.?$/.test(p);
}

export function isIpv4(s) {
  const parts = String(s).split('.');
  if (parts.length !== 4) return false;
  return parts.every((x) => /^\d{1,3}$/.test(x) && Number(x) <= 255);
}

export function isIpv6(s) {
  const v = String(s);
  if (!v.includes(':') || !/^[0-9A-Fa-f:.]+$/.test(v)) return false;
  if ((v.match(/::/g) || []).length > 1) return false;
  let groups = v.split(':');
  // An embedded IPv4 tail counts as two groups.
  const last = groups[groups.length - 1];
  if (last.includes('.')) {
    if (!isIpv4(last)) return false;
    groups = [...groups.slice(0, -1), '0', '0'];
  }
  const compressed = v.includes('::');
  const nonEmpty = groups.filter((g) => g !== '');
  if (!nonEmpty.every((g) => /^[0-9A-Fa-f]{1,4}$/.test(g))) return false;
  return compressed ? nonEmpty.length < 8 : groups.length === 8;
}

// Single address or CIDR range, IPv4 or IPv6 (IpAddressMatcher.TryParseEntry).
export function isValidCidr(entry) {
  if (entry == null) return false;
  const s = String(entry).trim();
  if (s === '') return false;
  const slash = s.indexOf('/');
  const addr = slash < 0 ? s : s.substring(0, slash);
  const v4 = isIpv4(addr);
  const v6 = !v4 && isIpv6(addr);
  if (!v4 && !v6) return false;
  if (slash < 0) return true;
  const prefix = s.substring(slash + 1);
  if (!/^\d{1,3}$/.test(prefix)) return false;
  return Number(prefix) <= (v4 ? 32 : 128);
}

// "200-299,301" (StatusCodeSet.TryParse).
export function isValidStatusCodeSet(text) {
  if (text == null || String(text).trim() === '') return false;
  let count = 0;
  for (const raw of String(text).split(',')) {
    const part = raw.trim();
    if (part.length === 0) continue;
    const dash = part.indexOf('-');
    const code = (x) => (/^\d+$/.test(x) && Number(x) >= 100 && Number(x) <= 599 ? Number(x) : null);
    if (dash < 0) {
      if (code(part) == null) return false;
    } else {
      const lo = code(part.substring(0, dash).trim());
      const hi = code(part.substring(dash + 1).trim());
      if (lo == null || hi == null || hi < lo) return false;
    }
    count++;
  }
  return count > 0;
}

export function isSha256Hex(value) {
  return value != null && /^[0-9A-Fa-f]{64}$/.test(String(value).trim());
}

// Byte length of a JWT signing key: UTF-8 bytes, or decoded bytes when prefixed with "base64:".
// Returns null for invalid Base64.
export function signingKeyBytes(secret) {
  if (secret == null || secret === '') return null;
  const s = String(secret);
  if (s.toLowerCase().startsWith('base64:')) {
    const b64 = s.substring(7);
    if (!/^[A-Za-z0-9+/]*={0,2}$/.test(b64) || b64.length % 4 !== 0) return null;
    try {
      return atob(b64).length;
    } catch {
      return null;
    }
  }
  return new TextEncoder().encode(s).length;
}

export function isHttpUrl(value) {
  try {
    const u = new URL(String(value));
    return u.protocol === 'http:' || u.protocol === 'https:';
  } catch {
    return false;
  }
}

function checkRange(errors, t, label, value, path) {
  const range = RANGES[path];
  if (!range) return;
  const [min, max] = range;
  if (value === '' || value == null) return; // blank coerces to the default on save
  const n = Number(value);
  if (!Number.isFinite(n) || !Number.isInteger(n) || n < min || n > max) {
    errors.push(t('policies.v.range', { field: label, min, max }));
  }
}

function checkKeySource(errors, t, label, source, name) {
  if (!KEY_SOURCES_NEEDING_NAME.includes(source)) return;
  const n = name == null ? '' : String(name).trim();
  if (n === '') errors.push(t('policies.v.keyNameRequired', { label, source }));
  else if ((source === 'Header' || source === 'Cookie') && !isToken(n))
    errors.push(t('policies.v.keyNameInvalid', { label, value: n, source: source.toLowerCase() }));
}

export function validateCors(cors, t) {
  const errors = [];
  if (!isPlainObject(cors)) return errors;
  const origins = arr(cors.allowedOrigins);
  if (cors.allowCredentials && origins.some((o) => o != null && String(o).trim() === '*'))
    errors.push(t('policies.v.corsCredentialsStar'));
  for (const o of origins) {
    const s = o == null ? '' : String(o);
    if (s.trim() === '') continue;
    if (s.trim() !== '*' && !s.includes('://')) errors.push(t('policies.v.corsOriginScheme', { value: s }));
    else if ((s.match(/\*/g) || []).length > 1 || (s.includes('*') && s.trim() !== '*' && !s.includes('*.')))
      errors.push(t('policies.v.corsOriginWildcard', { value: s }));
  }
  checkRange(errors, t, t('policies.cors.maxAgeSeconds'), cors.maxAgeSeconds, 'cors.maxAgeSeconds');
  return errors;
}

// ---- Endpoint validation ---------------------------------------------------------------------------

// Client-side mirror of PolicyValidator.ValidateEndpoint (plus range checks). `boundOrigins` is the list
// of origin identifiers bound to the endpoint, or null when unknown (create). Returns translated messages.
export function validateEndpointPolicies(form, t, boundOrigins = null) {
  const p = normalizeEndpointPolicies(form);
  const errors = [];

  p.hosts.forEach((h) => {
    if (!isValidHostPattern(h)) errors.push(t('policies.v.invalidHost', { value: h }));
  });

  p.matchConditions.forEach((c, i) => {
    const n = i + 1;
    const name = String(c.name ?? '').trim();
    if (matchSourceNeedsName(c.source)) {
      if (name === '') errors.push(t('policies.v.matchName', { n }));
      else if (c.source === 'Header' && !isToken(name)) errors.push(t('policies.v.matchHeaderName', { n }));
    }
    if (!VALUELESS_OPERATORS.includes(c.operator) && (c.value == null || c.value === ''))
      errors.push(t('policies.v.matchValue', { n, op: c.operator }));
    else if (c.operator === 'Cidr') {
      const bad = invalidCidrEntries(c.value);
      if (bad.length > 0) errors.push(t('policies.v.matchCidr', { n, value: bad[0] }));
      else if (cidrListIsBlank(c.value)) errors.push(t('policies.v.matchValue', { n, op: c.operator }));
    }
  });
  errors.push(...validateMatchExpression(p.match, t));

  p.headerRules.forEach((r, i) => {
    const n = i + 1;
    const name = String(r.name ?? '').trim();
    if (!isToken(name)) errors.push(t('policies.v.headerName', { n }));
    else if (isProtectedHeader(name)) errors.push(t('policies.v.headerProtected', { n }));
    if (r.action !== 'Remove') {
      const unknown = unknownTemplateVariable(r.value);
      if (unknown != null) errors.push(t('policies.v.headerTemplate', { n, variable: unknown }));
    }
    if (r.value != null && /[\r\n]/.test(String(r.value))) errors.push(t('policies.v.headerLineBreak', { n }));
  });

  const rl = p.rateLimit;
  checkKeySource(errors, t, t('policies.sections.rateLimit'), rl.keySource, rl.keyName);
  if (p.loadBalancingMode === 'Hash') checkKeySource(errors, t, t('endpoints.lbKeySource'), p.loadBalancingKey.keySource, p.loadBalancingKey.keyName);
  checkRange(errors, t, t('policies.retry.waitForOriginMs'), p.retryPolicy.waitForOriginMs, 'retryPolicy.waitForOriginMs');
  checkRange(errors, t, t('policies.retry.waitForOriginPollMs'), p.retryPolicy.waitForOriginPollMs, 'retryPolicy.waitForOriginPollMs');
  checkRange(errors, t, t('policies.rateLimit.permitLimit'), rl.permitLimit, 'rateLimit.permitLimit');
  checkRange(errors, t, t('policies.rateLimit.windowSeconds'), rl.windowSeconds, 'rateLimit.windowSeconds');
  checkRange(errors, t, t('policies.rateLimit.burst'), rl.burst, 'rateLimit.burst');

  errors.push(...validateCors(p.cors, t));

  const af = p.affinity;
  if (af.keySource) checkKeySource(errors, t, t('policies.sections.affinity'), af.keySource, af.keyName);
  if (af.cookie.enabled && !isToken(af.cookie.name)) errors.push(t('policies.v.cookieName', { value: af.cookie.name ?? '' }));
  checkRange(errors, t, t('policies.affinity.ttlSeconds'), af.cookie.ttlSeconds, 'affinity.cookie.ttlSeconds');
  if (af.learnFromResponseHeader && !isToken(af.learnFromResponseHeader)) errors.push(t('policies.v.learnHeader', { value: af.learnFromResponseHeader }));
  checkRange(errors, t, t('policies.affinity.learnedTtlSeconds'), af.learnedTtlSeconds, 'affinity.learnedTtlSeconds');
  checkRange(errors, t, t('policies.affinity.drainTimeoutMs'), af.drainTimeoutMs, 'affinity.drainTimeoutMs');
  checkRange(errors, t, t('policies.affinity.learnedRefreshIntervalSeconds'), af.learnedRefreshIntervalSeconds, 'affinity.learnedRefreshIntervalSeconds');
  // InvalidLearnedRefreshInterval: a positive interval must be under half the learned entry lifetime.
  const refresh = Number(af.learnedRefreshIntervalSeconds);
  const ttl = Number(af.learnedTtlSeconds);
  if (Number.isFinite(refresh) && Number.isFinite(ttl) && refresh > 0 && refresh * 2 >= ttl) {
    errors.push(t('policies.v.learnedRefreshInterval', { value: refresh, ttl }));
  }

  const ak = p.authentication.apiKey;
  if (ak.enabled) {
    if (!isToken(ak.headerName)) errors.push(t('policies.v.apiKeyHeader', { value: ak.headerName ?? '' }));
    ak.keys.forEach((k, i) => {
      const n = i + 1;
      const hasKey = k.key != null && k.key !== '';
      const hasHash = k.keySha256 != null && k.keySha256 !== '';
      if (!hasKey && !hasHash) errors.push(t('policies.v.apiKeyMissing', { n }));
      if (hasHash && !isSha256Hex(k.keySha256)) errors.push(t('policies.v.apiKeyHash', { n }));
      if (hasKey && String(k.key).length < 16) errors.push(t('policies.v.apiKeyShort', { n }));
    });
    if (ak.keys.length === 0 && !ak.useCredentialStore) errors.push(t('policies.v.apiKeyNoSource'));
  }

  const jwt = p.authentication.jwt;
  if (jwt.enabled) {
    const hasJwks = jwt.jwksUrl != null && String(jwt.jwksUrl).trim() !== '';
    const hasSecret = jwt.signingKey != null && jwt.signingKey !== '';
    if (!hasJwks && !hasSecret) errors.push(t('policies.v.jwtKeyMissing'));
    if (hasJwks && !isHttpUrl(String(jwt.jwksUrl).trim())) errors.push(t('policies.v.jwtJwksUrl'));
    if (hasSecret) {
      const bytes = signingKeyBytes(jwt.signingKey);
      if (bytes == null) errors.push(t('policies.v.jwtSigningKeyBase64'));
      else if (bytes < 32) errors.push(t('policies.v.jwtSigningKeyShort'));
    }
    if (arr(jwt.allowedAlgorithms).some((a) => String(a).toLowerCase() === 'none')) errors.push(t('policies.v.jwtAlgNone'));
    Object.entries(obj(jwt.forwardClaims)).forEach(([claim, header]) => {
      if (!isToken(header) || isProtectedHeader(header)) errors.push(t('policies.v.jwtForwardHeader', { claim }));
    });
    checkRange(errors, t, t('policies.auth.clockSkewSeconds'), jwt.clockSkewSeconds, 'authentication.jwt.clockSkewSeconds');
    checkRange(errors, t, t('policies.auth.jwksRefreshSeconds'), jwt.jwksRefreshSeconds, 'authentication.jwt.jwksRefreshSeconds');
  }

  const basic = p.authentication.basic;
  if (basic.enabled) {
    const realm = String(basic.realm ?? '');
    if (realm.length > BASIC_MAX_REALM) errors.push(t('policies.v.basicRealmLong', { max: BASIC_MAX_REALM }));
    // eslint-disable-next-line no-control-regex
    if (/["\\\u0000-\u001f\u007f]/.test(realm)) errors.push(t('policies.v.basicRealmChars'));
    if (basic.users.length === 0) errors.push(t('policies.v.basicNoUsers'));
    if (basic.users.length > BASIC_MAX_USERS) errors.push(t('policies.v.basicTooMany', { max: BASIC_MAX_USERS }));
    const seen = new Set();
    basic.users.forEach((u, i) => {
      const n = i + 1;
      const name = String(u.username ?? '').trim();
      if (name === '') errors.push(t('policies.v.basicUsername', { n }));
      // eslint-disable-next-line no-control-regex
      else if (name.length > 256 || /[:\u0000-\u001f\u007f]/.test(name)) errors.push(t('policies.v.basicUsernameChars', { n }));
      else if (seen.has(name)) errors.push(t('policies.v.basicUsernameDuplicate', { n, name }));
      else seen.add(name);
      const hash = String(u.passwordHash ?? '').trim();
      if (hash === '') errors.push(t('policies.v.basicHashMissing', { n }));
      else if (!isBasicPasswordHash(hash)) errors.push(t('policies.v.basicHashFormat', { n }));
    });
  }

  const fa = p.authentication.forwardAuth;
  if (fa.enabled) {
    const url = fa.url == null ? '' : String(fa.url).trim();
    if (url === '') errors.push(t('policies.v.forwardAuthUrlMissing'));
    else if (!isHttpUrl(url) || hasUserInfo(url)) errors.push(t('policies.v.forwardAuthUrl'));
    if (!FORWARD_AUTH_METHODS.includes(String(fa.method ?? '').trim().toUpperCase())) errors.push(t('policies.v.forwardAuthMethod'));
    arr(fa.requestHeaders).forEach((h) => {
      if (!isToken(String(h).trim())) errors.push(t('policies.v.forwardAuthRequestHeader', { value: h }));
    });
    arr(fa.responseHeaders).forEach((h) => {
      const name = String(h).trim();
      if (!isToken(name)) errors.push(t('policies.v.forwardAuthResponseHeader', { value: h }));
      else if (isProtectedHeader(name) || name.toLowerCase() === 'host') errors.push(t('policies.v.forwardAuthResponseProtected', { value: h }));
    });
    if (arr(fa.requestHeaders).length > FORWARD_AUTH_MAX_HEADERS || arr(fa.responseHeaders).length > FORWARD_AUTH_MAX_HEADERS)
      errors.push(t('policies.v.forwardAuthTooManyHeaders', { max: FORWARD_AUTH_MAX_HEADERS }));
    const optionalToken = (value, key) => {
      if (value != null && String(value).trim() !== '' && !isToken(String(value).trim())) errors.push(t(key, { value }));
    };
    optionalToken(fa.identityHeader, 'policies.v.forwardAuthIdentityHeader');
    optionalToken(fa.cacheKeyHeader, 'policies.v.forwardAuthCacheKeyHeader');
    optionalToken(fa.cacheKeyCookie, 'policies.v.forwardAuthCacheKeyCookie');
    const ttl = Number(fa.cacheTtlSeconds);
    const blank = (v) => v == null || String(v).trim() === '';
    if (Number.isFinite(ttl) && ttl > 0 && blank(fa.cacheKeyHeader) && blank(fa.cacheKeyCookie)) errors.push(t('policies.v.forwardAuthCacheKey'));
    checkRange(errors, t, t('policies.auth.forwardAuthTimeoutMs'), fa.timeoutMs, 'authentication.forwardAuth.timeoutMs');
    checkRange(errors, t, t('policies.auth.forwardAuthCacheTtlSeconds'), fa.cacheTtlSeconds, 'authentication.forwardAuth.cacheTtlSeconds');
    checkRange(errors, t, t('policies.auth.forwardAuthCacheMaxEntries'), fa.cacheMaxEntries, 'authentication.forwardAuth.cacheMaxEntries');
    const tls = fa.tls || {};
    const serverName = tls.serverName == null ? '' : String(tls.serverName).trim();
    if (serverName !== '' && /[ /:]/.test(serverName)) errors.push(t('policies.v.forwardAuthTlsServerName'));
    if (!blank(tls.clientKeyFile) && blank(tls.clientCertificateFile)) errors.push(t('policies.v.forwardAuthTlsClientKey'));
  }

  p.ipFilter.cidrs.forEach((c) => {
    if (!isValidCidr(c)) errors.push(t('policies.v.cidr', { value: c }));
  });

  const m = p.maintenance;
  if (m.body != null && m.body !== '') {
    const unknown = unknownTemplateVariable(m.body);
    if (unknown != null) errors.push(t('policies.v.maintenanceTemplate', { variable: unknown }));
  }
  checkRange(errors, t, t('policies.maintenance.statusCode'), m.statusCode, 'maintenance.statusCode');
  checkRange(errors, t, t('policies.maintenance.retryAfterSeconds'), m.retryAfterSeconds, 'maintenance.retryAfterSeconds');

  const rp = p.retryPolicy;
  rp.retryOnStatusCodes.forEach((c) => {
    const n = Number(c);
    if (!Number.isInteger(n) || n < 100 || n > 599) errors.push(t('policies.v.retryCode', { value: c }));
  });
  const base = Number(rp.backoffBaseMs) || 0;
  const max = Number(rp.backoffMaxMs) || 0;
  if (max > 0 && max < base) errors.push(t('policies.v.retryBackoff'));
  [
    ['backoffBaseMs', 'retry.backoffBaseMs'],
    ['backoffMaxMs', 'retry.backoffMaxMs'],
    ['budgetPercent', 'retry.budgetPercent'],
    ['budgetMinRetries', 'retry.budgetMinRetries'],
    ['budgetWindowSeconds', 'retry.budgetWindowSeconds'],
    ['maxRetryAfterMs', 'retry.maxRetryAfterMs'],
  ].forEach(([k, labelKey]) => checkRange(errors, t, t(`policies.${labelKey}`), rp[k], `retryPolicy.${k}`));

  ['connectTimeoutMs', 'responseHeadersTimeoutMs', 'idleTimeoutMs'].forEach((k) =>
    checkRange(errors, t, t(`policies.timeouts.${k}`), p.timeouts[k], `timeouts.${k}`)
  );

  const cmp = p.compression;
  cmp.contentTypes.forEach((c) => {
    if (!isContentTypePattern(c)) errors.push(t('policies.v.compressionType', { value: c }));
  });
  if (cmp.enabled && cmp.contentTypes.length === 0) errors.push(t('policies.v.compressionTypesEmpty'));
  if (cmp.contentTypes.length > MAX_COMPRESSION_CONTENT_TYPES)
    errors.push(t('policies.v.compressionTypesTooMany', { max: MAX_COMPRESSION_CONTENT_TYPES }));
  if (cmp.enabled && cmp.encodings.length === 0) errors.push(t('policies.v.compressionEncodings'));
  checkRange(errors, t, t('policies.compression.minSizeBytes'), cmp.minSizeBytes, 'compression.minSizeBytes');
  checkRange(
    errors,
    t,
    t('policies.compression.maxDecompressedRequestBytes'),
    cmp.maxDecompressedRequestBytes,
    'compression.maxDecompressedRequestBytes'
  );

  const cache = p.cache;
  const vary = cache.varyHeaders.map((h) => String(h).trim()).filter(Boolean);
  vary.forEach((h) => {
    if (!isToken(h)) errors.push(t('policies.v.cacheVaryHeader', { value: h }));
  });
  if (vary.length > MAX_CACHE_VARY_HEADERS) errors.push(t('policies.v.cacheVaryTooMany', { max: MAX_CACHE_VARY_HEADERS }));
  checkRange(errors, t, t('policies.cache.maxEntryBytes'), cache.maxEntryBytes, 'cache.maxEntryBytes');
  checkRange(errors, t, t('policies.cache.defaultTtlSeconds'), cache.defaultTtlSeconds, 'cache.defaultTtlSeconds');
  checkRange(errors, t, t('policies.cache.staleRetentionSeconds'), cache.staleRetentionSeconds, 'cache.staleRetentionSeconds');
  checkRange(errors, t, t('policies.cache.staleWhileRevalidateSeconds'), cache.staleWhileRevalidateSeconds, 'cache.staleWhileRevalidateSeconds');
  checkRange(errors, t, t('policies.cache.staleIfErrorSeconds'), cache.staleIfErrorSeconds, 'cache.staleIfErrorSeconds');

  const bound = Array.isArray(boundOrigins) ? new Set(boundOrigins) : null;
  p.pinningRules.forEach((r, i) => {
    const n = i + 1;
    const label = t('policies.pinning.rule', { n });
    if (r.keySource === 'Global') errors.push(t('policies.v.keyNameInvalid', { label, value: 'Global', source: 'key source' }));
    else checkKeySource(errors, t, label, r.keySource, r.keyName);
    const values = arr(r.values);
    if (values.length === 0 || values.some((v) => v == null || v === '')) errors.push(t('policies.v.pinningValues', { n }));
    const origin = String(r.origin ?? '').trim();
    if (origin === '') errors.push(t('policies.v.pinningOrigin', { n }));
    else if (bound && !bound.has(origin)) errors.push(t('policies.v.pinningNotBound', { n, origin }));
  });

  if (p.history && p.history.sampleRate !== '' && parseSampleRate(p.history.sampleRate) == null)
    errors.push(t('policies.v.sampleRate', { field: t('policies.history.sampleRate') }));
  if (p.history?.redaction) errors.push(...validateRedactionRules(p.history.redaction.rules, t));

  // Hooks.ResponseModeRules, as GatewayResponseModeRule.Validate checks them (InvalidResponseModeRule).
  const modeRules = endpointHooks(form).responseModeRules;
  if (modeRules.length > MAX_RESPONSE_MODE_RULES) errors.push(t('policies.v.responseModeRulesTooMany', { max: MAX_RESPONSE_MODE_RULES }));
  modeRules.forEach((r, i) => {
    const n = i + 1;
    const rule = isPlainObject(r) ? r : {};
    if (!isResponseModeContentType(rule.contentType)) errors.push(t('policies.v.responseModeRuleType', { n, value: String(rule.contentType ?? '') }));
    if (!RESPONSE_MODES.includes(rule.mode)) errors.push(t('policies.v.responseModeRuleMode', { n }));
  });

  errors.push(...validateEndpointAction(p, t));
  errors.push(...validateResponseRules(p.responseRules, t));
  return errors;
}

// Static response settings (PolicyValidator.ValidateStaticResponse). `where` names the setting in messages.
export function validateStaticResponse(respond, t, where) {
  const errors = [];
  const r = isPlainObject(respond) ? respond : defaultStaticResponse();
  const status = Number(r.statusCode);
  if (!Number.isInteger(status) || status < 200 || status > 599) errors.push(t('policies.v.staticStatus', { where }));
  const contentType = String(r.contentType ?? '').trim();
  if (contentType !== '' && (/[\r\n]/.test(contentType) || !/^[^\s/;]+\/[^\s/;]+/.test(contentType)))
    errors.push(t('policies.v.staticContentType', { where, value: contentType }));
  const body = r.body == null ? '' : String(r.body);
  if (body.length > MAX_STATIC_BODY_LENGTH) errors.push(t('policies.v.staticBodyTooLong', { where, max: MAX_STATIC_BODY_LENGTH }));
  const bodyUnknown = unknownActionTemplateVariable(body);
  if (bodyUnknown) errors.push(t('policies.v.staticTemplateVariable', { where, name: bodyUnknown }));
  const headers = Object.entries(obj(r.headers));
  if (headers.length > MAX_STATIC_HEADERS) errors.push(t('policies.v.staticHeadersTooMany', { where, max: MAX_STATIC_HEADERS }));
  headers.forEach(([rawName, value]) => {
    const name = String(rawName).trim();
    if (!isToken(name)) errors.push(t('policies.v.staticHeaderName', { where, name }));
    else if (isProtectedHeader(name)) errors.push(t('policies.v.staticHeaderProtected', { where, name }));
    else if (name.toLowerCase() === 'content-type') errors.push(t('policies.v.staticHeaderContentType', { where }));
    if (/[\r\n]/.test(String(value ?? ''))) errors.push(t('policies.v.staticHeaderLineBreak', { where, name }));
    const unknown = unknownActionTemplateVariable(value);
    if (unknown) errors.push(t('policies.v.staticTemplateVariable', { where, name: unknown }));
  });
  return errors;
}

// Redirect settings (PolicyValidator.ValidateRedirect).
export function validateRedirect(redirect, t, where) {
  const errors = [];
  const r = isPlainObject(redirect) ? redirect : defaultRedirectResponse();
  if (!REDIRECT_STATUS_CODES.includes(Number(r.statusCode))) errors.push(t('policies.v.redirectStatus', { where }));
  const problem = redirectLocationProblem(r.location);
  if (problem) errors.push(t(`policies.v.${problem}`, { where, field: t('policies.action.location') }));
  else {
    const unknown = unknownActionTemplateVariable(r.location);
    if (unknown) errors.push(t('policies.v.staticTemplateVariable', { where, name: unknown }));
  }
  return errors;
}

// The endpoint's Action and its Respond or Redirect settings (PolicyValidator.ValidateEndpointAction).
function validateEndpointAction(p, t) {
  const errors = [];
  if (p.action === 'Respond') errors.push(...validateStaticResponse(p.respond, t, t('policies.action.respondTitle')));
  if (p.action === 'Redirect') errors.push(...validateRedirect(p.redirect, t, t('policies.action.redirectTitle')));
  return errors;
}

/** The label of a response rule in messages: its name, else its position. */
export function responseRuleLabel(rule, index, t) {
  const name = String(rule?.name ?? '').trim();
  return name ? t('policies.responseRules.ruleNamed', { n: index + 1, name }) : t('policies.responseRules.rule', { n: index + 1 });
}

// Response rules (PolicyValidator.ValidateResponseRules).
export function validateResponseRules(rules, t) {
  const errors = [];
  const list = arr(rules);
  if (list.length > MAX_RESPONSE_RULES) errors.push(t('policies.v.responseRulesTooMany', { max: MAX_RESPONSE_RULES }));
  const names = new Set();
  list.forEach((raw, i) => {
    const rule = normalizeResponseRule(raw);
    const where = responseRuleLabel(rule, i, t);
    const name = String(rule.name ?? '').trim();
    if (name) {
      if (name.length > MAX_RESPONSE_RULE_NAME_LENGTH || !/^[A-Za-z0-9_.-]+$/.test(name))
        errors.push(t('policies.v.responseRuleName', { where, max: MAX_RESPONSE_RULE_NAME_LENGTH }));
      else if (names.has(name)) errors.push(t('policies.v.responseRuleNameDuplicate', { where }));
      names.add(name);
    }
    const m = rule.match;
    const statusesValid = isValidStatusCodeSet(m.statusCodes);
    if (!statusesValid) errors.push(t('policies.v.responseRuleStatusCodes', { where }));
    const header = String(m.header ?? '').trim();
    if (header) {
      if (!isToken(header)) errors.push(t('policies.v.responseRuleHeader', { where, value: header }));
      if (!RESPONSE_RULE_OPERATORS.includes(m.operator)) errors.push(t('policies.v.responseRuleOperator', { where, op: String(m.operator) }));
      else if (!VALUELESS_OPERATORS.includes(m.operator) && (m.value == null || m.value === ''))
        errors.push(t('policies.v.responseRuleValue', { where, op: m.operator }));
      else if (m.operator === 'Regex' && regexError(m.value, m.ignoreCase ? 'i' : ''))
        errors.push(t('policies.v.responseRuleRegex', { where }));
    }
    if (rule.action === 'Respond') errors.push(...validateStaticResponse(rule.respond, t, where));
    else if (rule.action === 'Redirect') errors.push(...validateRedirect(rule.redirect, t, where));
    else if (rule.action === 'Template') {
      const status = Number(rule.template?.statusCode ?? 0);
      if (!Number.isInteger(status) || (status !== 0 && (status < 400 || status > 599)))
        errors.push(t('policies.v.responseRuleTemplateStatus', { where }));
      else if (status === 0 && statusesValid && !statusCodeSetWithin(m.statusCodes, 400, 599))
        errors.push(t('policies.v.responseRuleTemplateKeep', { where }));
    } else if (rule.action === 'Forward') {
      if (!String(rule.forward?.origin ?? '').trim()) errors.push(t('policies.v.responseRuleForwardOrigin', { where }));
      const path = rule.forward?.path;
      if (path != null && String(path).trim() !== '') {
        const problem = forwardPathProblem(path);
        if (problem) errors.push(t(`policies.v.${problem}`, { where, field: t('policies.responseRules.forwardPath') }));
        else {
          const unknown = unknownActionTemplateVariable(path);
          if (unknown) errors.push(t('policies.v.staticTemplateVariable', { where, name: unknown }));
        }
      }
    }
  });
  return errors;
}

// True when every status of a valid status code set lies in [lo, hi] (StatusCodeSet.IsWithin).
export function statusCodeSetWithin(text, lo, hi) {
  if (!isValidStatusCodeSet(text)) return false;
  return String(text)
    .split(',')
    .map((part) => part.trim())
    .filter(Boolean)
    .every((part) => {
      const [a, b = a] = part.split('-').map((x) => Number(x.trim()));
      return a >= lo && b <= hi;
    });
}

// ---- Origin validation -----------------------------------------------------------------------------

export function validateOriginPolicies(form, t) {
  const p = normalizeOriginPolicies(form);
  const errors = [];
  const h = p.healthCheckRules;
  if (h.expectedStatusCodes != null && String(h.expectedStatusCodes).trim() !== '' && !isValidStatusCodeSet(h.expectedStatusCodes))
    errors.push(t('policies.v.statusCodes', { value: h.expectedStatusCodes }));
  Object.keys(h.headers).forEach((name) => {
    if (!isToken(name)) errors.push(t('policies.v.probeHeader', { value: name }));
  });
  if (h.hostHeader != null && h.hostHeader !== '' && (String(h.hostHeader).trim() === '' || String(h.hostHeader).includes(' ')))
    errors.push(t('policies.v.hostHeader'));
  checkRange(errors, t, t('policies.origin.probePort'), h.port, 'healthCheckRules.port');
  checkRange(errors, t, t('policies.origin.probeTimeoutMs'), h.timeoutMs, 'healthCheckRules.timeoutMs');
  const c = p.connection;
  checkRange(errors, t, t('policies.origin.dnsRefreshSeconds'), c.dnsRefreshSeconds, 'connection.dnsRefreshSeconds');
  checkRange(errors, t, t('policies.origin.idleConnectionSeconds'), c.idleConnectionSeconds, 'connection.idleConnectionSeconds');
  checkRange(errors, t, t('policies.origin.maxConnections'), c.maxConnections, 'connection.maxConnections');
  if (c.protocol === 'Http3' && !p.ssl) errors.push(t('policies.v.http3NeedsSsl'));
  if (c.srv) errors.push(...validateOriginSrv(c, t));
  const tls = c.tls;
  const serverName = blankToNull(tls.serverName);
  if (serverName != null && /[\s/:]/.test(serverName)) errors.push(t('policies.v.tlsServerName'));
  if (blankToNull(tls.clientKeyFile) != null && blankToNull(tls.clientCertificateFile) == null)
    errors.push(t('policies.v.tlsKeyWithoutCert'));
  return errors;
}

// A DNS name of 1-63 character labels (letters, digits, hyphen, underscore), at most 253 characters; as the server's
// PolicyValidator checks Connection.Srv.Name.
export function isDnsName(value) {
  const name = String(value ?? '').trim().replace(/\.$/, '');
  if (name === '' || name.length > 253) return false;
  return name.split('.').every((label) => /^[A-Za-z0-9_-]{1,63}$/.test(label));
}

// A DNS resolver entry: an IP address, address:port, or [IPv6]:port (port 1-65535).
export function isResolverEntry(value) {
  const s = String(value ?? '').trim();
  const port = (p) => /^\d+$/.test(p) && Number(p) >= 1 && Number(p) <= 65535;
  const v4 = (a) => /^(\d{1,3})(\.\d{1,3}){3}$/.test(a) && a.split('.').every((o) => Number(o) <= 255);
  const v6 = (a) => a.split(':').length >= 3 && /^[0-9A-Fa-f:.]+$/.test(a);
  const bracket = /^\[([^\]]+)\](?::(\d+))?$/.exec(s);
  if (bracket) return v6(bracket[1]) && (bracket[2] === undefined || port(bracket[2]));
  if (v4(s) || v6(s)) return true;
  const i = s.lastIndexOf(':');
  return i > 0 && v4(s.slice(0, i)) && port(s.slice(i + 1));
}

function validateOriginSrv(c, t) {
  const errors = [];
  const srv = c.srv;
  const name = String(srv.name ?? '').trim();
  if (name === '') errors.push(t('policies.v.srvName'));
  else if (!isDnsName(name)) errors.push(t('policies.v.srvNameInvalid', { value: name }));
  if (c.expandAddresses === true) errors.push(t('policies.v.srvWithExpand'));
  if (c.protocol === 'Http3') errors.push(t('policies.v.srvWithHttp3'));
  checkRange(errors, t, t('policies.origin.srvMinRefreshSeconds'), srv.minRefreshSeconds, 'connection.srv.minRefreshSeconds');
  checkRange(errors, t, t('policies.origin.srvMaxRefreshSeconds'), srv.maxRefreshSeconds, 'connection.srv.maxRefreshSeconds');
  checkRange(errors, t, t('policies.origin.srvTimeoutMs'), srv.timeoutMs, 'connection.srv.timeoutMs');
  if (Number(srv.maxRefreshSeconds) < Number(srv.minRefreshSeconds)) errors.push(t('policies.v.srvRefreshOrder'));
  const resolvers = srv.resolvers.map((r) => String(r).trim()).filter(Boolean);
  if (resolvers.length > MAX_SRV_RESOLVERS) errors.push(t('policies.v.srvResolverCount', { max: MAX_SRV_RESOLVERS }));
  resolvers.forEach((r) => {
    if (!isResolverEntry(r)) errors.push(t('policies.v.srvResolver', { value: r }));
  });
  return errors;
}

// ---- Global settings validation --------------------------------------------------------------------

export function validateGlobalPolicies(settings, t) {
  const s = normalizeGlobalPolicies(settings);
  const errors = [];
  s.forwarding.trustedProxies.forEach((c) => {
    if (!isValidCidr(c)) errors.push(t('policies.v.cidr', { value: c }));
  });
  errors.push(...validateCors(s.cors, t));
  const seen = new Set();
  s.errorResponses.forEach((tpl) => {
    const status = Number(tpl.statusCode);
    if (!Number.isInteger(status) || status < 400 || status > 599) {
      errors.push(t('policies.v.range', { field: t('policies.settings.statusCode'), min: 400, max: 599 }));
      return;
    }
    if (seen.has(status)) errors.push(t('policies.v.templateDuplicate', { status }));
    seen.add(status);
    const unknown = unknownTemplateVariable(tpl.body, ERROR_TEMPLATE_VARIABLES);
    if (unknown != null) errors.push(t('policies.v.templateVariable', { status, variable: unknown }));
  });
  errors.push(...validateResponseCacheSettings(s.responseCache, t));
  errors.push(...validateAcmeSettings(s.acme, t));
  errors.push(...validateCertificateSettings(s.certificates, t));
  errors.push(...validateAnalyticsSettings(s, t));
  errors.push(...validateHistoryRedactionSettings(s.requestHistory?.redaction, t));
  return errors;
}

export const ACME_KEY_TYPES = ['EcdsaP256', 'Rsa2048'];
// The most names one ACME order (one certificate) takes (AcmeSettings.MaxHostNames); PUT /settings answers 400 above it.
export const ACME_MAX_HOST_NAMES = 100;
export const LETS_ENCRYPT_PRODUCTION = 'https://acme-v02.api.letsencrypt.org/directory';
export const LETS_ENCRYPT_STAGING = 'https://acme-staging-v02.api.letsencrypt.org/directory';

export const ACME_CHALLENGE_TYPES = ['Http01', 'Dns01'];
export const ACME_DNS_PROVIDERS = ['None', 'Cloudflare', 'Route53', 'Rfc2136', 'Webhook'];
export const ACME_TSIG_ALGORITHMS = ['hmac-sha256', 'hmac-sha512'];
// The most propagation-check resolvers (AcmeDnsSettings.MaxResolvers).
export const ACME_MAX_RESOLVERS = 10;

// A DNS name HTTP-01 can validate: no wildcard, no IP address, at least two dot-separated labels of letters, digits, and hyphens.
// With `allowWildcard` (DNS-01, 7.4.0) a leading "*." in front of such a name is accepted too.
export function isCertifiableHostName(value, allowWildcard = false) {
  let name = String(value ?? '').trim().replace(/\.$/, '').toLowerCase();
  if (allowWildcard && name.startsWith('*.')) name = name.slice(2);
  if (name === '' || name.length > 253 || name.includes('*')) return false;
  if (/^\d{1,3}(\.\d{1,3}){3}$/.test(name) || name.includes(':')) return false;
  // No ACME service issues for a single label (localhost, intranet).
  if (!name.includes('.')) return false;
  return name.split('.').every((label) => /^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$/.test(label));
}

// Automatic TLS (AcmeSettings). Checked only when enabled, except the ranges the server would clamp.
export function validateAcmeSettings(value, t) {
  const errors = [];
  if (!isPlainObject(value)) return errors;
  if (value.enable) {
    let https = false;
    try {
      https = new URL(String(value.directoryUrl ?? '').trim()).protocol === 'https:';
    } catch {
      https = false;
    }
    if (!https) errors.push(t('policies.v.acmeDirectoryUrl'));
    if (!value.acceptTermsOfService) errors.push(t('policies.v.acmeTerms'));
  }
  const hostNames = arr(value.hostNames);
  if (hostNames.length > ACME_MAX_HOST_NAMES) {
    errors.push(
      t('policies.v.acmeHostNamesMax', { count: hostNames.length, max: ACME_MAX_HOST_NAMES, over: hostNames.length - ACME_MAX_HOST_NAMES })
    );
  }
  const dns01 = value.challengeType === 'Dns01';
  hostNames.forEach((h) => {
    if (!isCertifiableHostName(h, dns01)) errors.push(t('policies.v.acmeHostName', { value: h }));
  });
  if (value.challengeType != null && !ACME_CHALLENGE_TYPES.includes(value.challengeType)) {
    errors.push(t('policies.v.acmeChallengeType', { value: value.challengeType }));
  }
  errors.push(...validateAcmeDnsSettings(value.dns, value.enable && dns01, t));
  const hasKeyId = String(value.externalAccountKeyId ?? '').trim() !== '';
  const hasHmac = String(value.externalAccountHmacKey ?? '').trim() !== '';
  if (hasKeyId !== hasHmac) errors.push(t('policies.v.acmeEab'));
  if (value.keyType != null && !ACME_KEY_TYPES.includes(value.keyType)) errors.push(t('policies.v.acmeKeyType', { value: value.keyType }));
  const ranges = [
    ['renewBeforeDays', 'policies.settings.acmeRenewBeforeDays', 1, 89],
    ['httpChallengePort', 'policies.settings.acmeHttpChallengePort', 1, 65535],
    ['httpsRedirectPort', 'policies.settings.acmeHttpsRedirectPort', 0, 65535],
  ];
  ranges.forEach(([key, label, min, max]) => {
    const raw = value[key];
    if (raw == null || raw === '') return;
    const n = Number(raw);
    if (!Number.isInteger(n) || n < min || n > max) errors.push(t('policies.v.range', { field: t(label), min, max }));
  });
  return errors;
}

// DNS-01 settings (AcmeDnsSettings, 7.4.0), mirroring PolicyValidator.ValidateAcmeDns: formats always, and the selected
// provider's required fields when `required` (ACME on with DNS-01). A masked secret counts as set.
export function validateAcmeDnsSettings(dns, required, t) {
  const errors = [];
  if (!isPlainObject(dns)) {
    if (required) errors.push(t('policies.v.acmeDnsProvider'));
    return errors;
  }
  const filled = (v) => String(v ?? '').trim() !== '';
  const resolvers = arr(dns.resolvers);
  if (resolvers.length > ACME_MAX_RESOLVERS) errors.push(t('policies.v.acmeDnsResolversMax', { max: ACME_MAX_RESOLVERS }));
  resolvers.forEach((r) => {
    if (!/^(\[[0-9a-fA-F:.]+\](:\d{1,5})?|[0-9a-fA-F:]*:[0-9a-fA-F:]+|[A-Za-z0-9.-]+(:\d{1,5})?)$/.test(String(r ?? '').trim())) {
      errors.push(t('policies.v.acmeDnsResolver', { value: r }));
    }
  });
  const webhook = isPlainObject(dns.webhook) ? dns.webhook : {};
  if (filled(webhook.url)) {
    let ok = false;
    try {
      ok = ['http:', 'https:'].includes(new URL(String(webhook.url).trim()).protocol);
    } catch {
      ok = false;
    }
    if (!ok) errors.push(t('policies.v.acmeDnsWebhookUrl'));
  }
  const rfc = isPlainObject(dns.rfc2136) ? dns.rfc2136 : {};
  if (rfc.tsigAlgorithm != null && rfc.tsigAlgorithm !== '' && !ACME_TSIG_ALGORITHMS.includes(String(rfc.tsigAlgorithm).toLowerCase())) {
    errors.push(t('policies.v.acmeDnsTsigAlgorithm', { value: rfc.tsigAlgorithm }));
  }
  if (filled(rfc.tsigKeyName) !== filled(rfc.tsigSecret)) errors.push(t('policies.v.acmeDnsTsigPair'));
  if (dns.provider != null && !ACME_DNS_PROVIDERS.includes(dns.provider)) errors.push(t('policies.v.acmeDnsProvider'));
  const ranges = [
    ['propagationTimeoutSeconds', 'policies.settings.acmeDnsPropagationTimeout', 0, 3600],
    ['propagationPollSeconds', 'policies.settings.acmeDnsPropagationPoll', 1, 300],
    ['recordTtlSeconds', 'policies.settings.acmeDnsRecordTtl', 1, 86400],
  ];
  ranges.forEach(([key, label, min, max]) => {
    const raw = dns[key];
    if (raw == null || raw === '') return;
    const n = Number(raw);
    if (!Number.isInteger(n) || n < min || n > max) errors.push(t('policies.v.range', { field: t(label), min, max }));
  });
  if (!required) return errors;
  const need = (ok, label) => {
    if (!ok) errors.push(t('policies.v.acmeDnsRequired', { field: t(label) }));
  };
  switch (dns.provider) {
    case 'Cloudflare':
      need(filled(dns.cloudflare?.apiToken), 'policies.settings.acmeCloudflareApiToken');
      break;
    case 'Route53':
      // Empty credentials fall back to the server's AWS_* environment variables, which the dashboard cannot see.
      if (filled(dns.route53?.accessKeyId)) need(filled(dns.route53?.secretAccessKey), 'policies.settings.acmeRoute53SecretAccessKey');
      break;
    case 'Rfc2136':
      need(filled(rfc.server), 'policies.settings.acmeRfc2136Server');
      break;
    case 'Webhook':
      need(filled(webhook.url), 'policies.settings.acmeWebhookUrl');
      break;
    default:
      errors.push(t('policies.v.acmeDnsProvider'));
  }
  return errors;
}

// ---- Certificates (7.4.0) --------------------------------------------------------------------------
//
// Settings.Certificates: per-name certificates (HostNames), the default issuer and issuer rules, on-demand TLS, and the
// internal CA. Read at startup, so every change needs a restart. PUT /settings replaces the section only when the body
// carries it, so a server without the section (before 7.4) never gets one from the dashboard.

export const CERTIFICATE_ISSUERS = ['Acme', 'Internal'];
export const CERTIFICATE_SOURCES = ['Configured', 'OnDemand'];
// CertificatesSettingsValidator.MaxPatterns: most issuer rules, on-demand allowed names, and permitted names.
export const CERTIFICATE_MAX_PATTERNS = 1000;
// CertificatesSettings.MaxConfiguredHostNames default; the server sends the value in effect.
export const CERTIFICATE_MAX_HOST_NAMES = 1000;
// CertificatesSettingsValidator.MaxCaNameLength.
export const INTERNAL_CA_MAX_NAME_LENGTH = 60;
// The pattern that matches any IP address literal (CertificateNames.IpPattern).
export const CERTIFICATE_IP_PATTERN = 'IP';

// Numeric ranges of CertificatesSettings: [path, label key, min, max].
export const CERTIFICATE_RANGES = [
  ['maxCertificates', 'policies.settings.certMaxCertificates', 0, 1000000],
  ['checkIntervalSeconds', 'policies.settings.certCheckInterval', 10, 86400],
  ['onDemand.askTimeoutMs', 'policies.settings.certAskTimeout', 100, 60000],
  ['onDemand.handshakeTimeoutMs', 'policies.settings.certHandshakeTimeout', 500, 25000],
  ['onDemand.maxIssuancesPerMinute', 'policies.settings.certMaxIssuancesPerMinute', 1, 1000],
  ['onDemand.maxConcurrentIssuances', 'policies.settings.certMaxConcurrentIssuances', 1, 64],
  ['onDemand.refusedCacheSeconds', 'policies.settings.certRefusedCache', 0, 86400],
  ['onDemand.failureCacheSeconds', 'policies.settings.certFailureCache', 0, 86400],
  ['internalCa.rootValidityDays', 'policies.settings.certRootValidity', 365, 36500],
  ['internalCa.intermediateValidityDays', 'policies.settings.certIntermediateValidity', 7, 3650],
  ['internalCa.leafValidityDays', 'policies.settings.certLeafValidity', 1, 397],
];

export function defaultCertificateSettings() {
  return {
    hostNames: [],
    maxConfiguredHostNames: CERTIFICATE_MAX_HOST_NAMES,
    issuer: 'Acme',
    issuerRules: [],
    maxCertificates: 0,
    checkIntervalSeconds: 300,
    onDemand: {
      enable: false,
      askUrl: null,
      askTimeoutMs: 5000,
      allowedNames: [],
      handshakeTimeoutMs: 10000,
      maxIssuancesPerMinute: 10,
      maxConcurrentIssuances: 2,
      refusedCacheSeconds: 300,
      failureCacheSeconds: 600,
    },
    internalCa: {
      enable: false,
      name: 'Switchboard Internal CA',
      rootValidityDays: 3650,
      intermediateValidityDays: 365,
      leafValidityDays: 30,
      permittedNames: [],
    },
  };
}

export function defaultIssuerRule() {
  return { pattern: '', issuer: 'Internal' };
}

// The section with every member present (unknown members kept), lists as fresh arrays, and each rule complete.
export function normalizeCertificateSettings(value) {
  const c = withDefaults(defaultCertificateSettings(), value);
  c.hostNames = arr(c.hostNames).map((h) => String(h));
  c.issuerRules = arr(c.issuerRules)
    .filter((r) => isPlainObject(r))
    .map((r) => withDefaults(defaultIssuerRule(), r));
  c.onDemand.allowedNames = arr(c.onDemand.allowedNames).map((h) => String(h));
  c.internalCa.permittedNames = arr(c.internalCa.permittedNames).map((h) => String(h));
  return c;
}

const trimList = (list) => arr(list).map((x) => String(x ?? '').trim()).filter(Boolean);

// The section as the server takes it: lists trimmed without blanks, rules without a pattern dropped, a blank ask URL
// null, and the numbers whole (a blank number falls back to its default).
export function buildCertificateSettingsPayload(value) {
  const c = normalizeCertificateSettings(value);
  const d = defaultCertificateSettings();
  c.hostNames = trimList(c.hostNames);
  c.issuerRules = c.issuerRules
    .map((r) => ({ ...r, pattern: String(r.pattern ?? '').trim() }))
    .filter((r) => r.pattern !== '');
  c.onDemand.allowedNames = trimList(c.onDemand.allowedNames);
  c.onDemand.askUrl = blankToNull(c.onDemand.askUrl);
  c.internalCa.permittedNames = trimList(c.internalCa.permittedNames);
  c.internalCa.name = String(c.internalCa.name ?? '').trim() || d.internalCa.name;
  let out = c;
  for (const [path] of CERTIFICATE_RANGES) out = setIn(out, path, coerceNumber(getIn(out, path), getIn(d, path)));
  return out;
}

// A host name as CertificateNames.IsValidHostName sees it: labels of letters, digits, and hyphens (not at either end),
// 253 characters at most. Single labels (localhost) count.
function isCertificateHostName(name) {
  if (name === '' || name.length > 253) return false;
  return name.split('.').every((label) => /^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$/.test(label));
}

function certificateNameKey(value) {
  let s = String(value ?? '').trim();
  if (s.startsWith('[') && s.endsWith(']')) s = s.slice(1, -1);
  if (isIpv4(s) || isIpv6(s)) return s.toLowerCase();
  return s.replace(/\.$/, '').toLowerCase();
}

// A name Certificates.HostNames takes (CertificateNames.IsValidCertificateName): a host name, *.wildcard, or an IP address.
export function isCertificateName(value) {
  const name = certificateNameKey(value);
  if (isIpv4(name) || isIpv6(name)) return true;
  if (name.startsWith('*.')) return isCertificateHostName(name.slice(2));
  return isCertificateHostName(name);
}

// A pattern of an issuer rule or an on-demand allowed name (CertificateNames.TryValidatePattern): an exact name,
// *.suffix, IP (any IP address), an IP address, or a CIDR block.
export function isCertificatePattern(value) {
  const p = String(value ?? '').trim();
  if (p === '') return false;
  if (p.toUpperCase() === CERTIFICATE_IP_PATTERN) return true;
  if (p.includes('/')) return isValidCidr(p);
  return isCertificateName(p);
}

// An internal CA permitted name (InternalCertificateAuthority.TryNormalizePermittedName): a DNS suffix (optionally
// written .suffix or *.suffix) or an IP address or CIDR block.
export function isPermittedName(value) {
  const e = String(value ?? '').trim();
  if (e === '') return false;
  const key = certificateNameKey(e);
  if (e.includes('/') || isIpv4(key) || isIpv6(key)) return isValidCidr(e.replace(/^\[|\]$/g, ''));
  let host = key;
  if (host.startsWith('*.')) host = host.slice(2);
  else if (host.startsWith('.')) host = host.slice(1);
  return isCertificateHostName(host);
}

// Whether a pattern matches a name (CertificateNames.Matches), for the issuer a configured name goes to. CIDR patterns
// are not evaluated here (an IP address goes to the rule's issuer only when the server says so).
function certificatePatternMatches(name, pattern) {
  const p = String(pattern ?? '').trim();
  if (!name || p === '') return false;
  const ip = isIpv4(name) || isIpv6(name);
  if (p.toUpperCase() === CERTIFICATE_IP_PATTERN) return ip;
  if (p.includes('/')) return false;
  const pn = certificateNameKey(p);
  if (pn.startsWith('*.') && !ip) {
    const suffix = pn.slice(1);
    return name.endsWith(suffix) && name.length > suffix.length;
  }
  return pn === name;
}

// The issuer a configured name goes to: the first matching rule, else the default issuer.
export function certificateIssuerFor(name, settings) {
  const c = normalizeCertificateSettings(settings);
  const key = certificateNameKey(name);
  const rule = c.issuerRules.find((r) => certificatePatternMatches(key, r.pattern));
  return rule ? rule.issuer : c.issuer;
}

// The note under On-demand TLS: 'ungated' when it is on without allowed names or an ask URL, so only names an issuer
// rule sends to the internal CA are issued on demand ('ungatedNothing' when no rule does). Null otherwise.
export function onDemandGateState(settings) {
  if (!isPlainObject(settings)) return null;
  const c = normalizeCertificateSettings(settings);
  if (!c.onDemand.enable) return null;
  const gated = trimList(c.onDemand.allowedNames).length > 0 || blankToNull(c.onDemand.askUrl) != null;
  if (gated) return null;
  return c.issuerRules.some((r) => r.issuer === 'Internal') ? 'ungated' : 'ungatedNothing';
}

// Certificate settings (CertificatesSettingsValidator): the checks that refuse a PUT /settings with 400, and the ranges
// the server applies.
export function validateCertificateSettings(value, t) {
  const errors = [];
  if (!isPlainObject(value)) return errors;
  const c = normalizeCertificateSettings(value);
  const hostNames = trimList(c.hostNames);
  const maxHostNames = Number(c.maxConfiguredHostNames) > 0 ? Number(c.maxConfiguredHostNames) : CERTIFICATE_MAX_HOST_NAMES;
  if (hostNames.length > maxHostNames) errors.push(t('policies.v.certHostNamesMax', { total: hostNames.length, max: maxHostNames }));
  hostNames.forEach((h) => {
    if (!isCertificateName(h)) errors.push(t('policies.v.certHostName', { value: h }));
  });
  if (!CERTIFICATE_ISSUERS.includes(c.issuer)) errors.push(t('policies.v.certIssuer', { value: c.issuer }));
  if (c.issuerRules.length > CERTIFICATE_MAX_PATTERNS) {
    errors.push(t('policies.v.certPatternsMax', { field: t('policies.settings.certIssuerRules'), max: CERTIFICATE_MAX_PATTERNS }));
  }
  c.issuerRules.forEach((r, i) => {
    const pattern = String(r.pattern ?? '').trim();
    if (pattern === '') return;
    if (!isCertificatePattern(pattern)) errors.push(t('policies.v.certRulePattern', { index: i + 1, value: pattern }));
    if (!CERTIFICATE_ISSUERS.includes(r.issuer)) errors.push(t('policies.v.certIssuer', { value: r.issuer }));
  });
  const allowed = trimList(c.onDemand.allowedNames);
  if (allowed.length > CERTIFICATE_MAX_PATTERNS) {
    errors.push(t('policies.v.certPatternsMax', { field: t('policies.settings.certAllowedNames'), max: CERTIFICATE_MAX_PATTERNS }));
  }
  allowed.forEach((p) => {
    if (!isCertificatePattern(p)) errors.push(t('policies.v.certAllowedName', { value: p }));
  });
  const askUrl = blankToNull(c.onDemand.askUrl);
  if (askUrl != null) {
    let ok = false;
    try {
      const u = new URL(askUrl);
      ok = (u.protocol === 'http:' || u.protocol === 'https:') && u.hash === '' && !askUrl.includes('#');
    } catch {
      ok = false;
    }
    if (!ok) errors.push(t('policies.v.certAskUrl'));
  }
  if (String(c.internalCa.name ?? '').trim().length > INTERNAL_CA_MAX_NAME_LENGTH) {
    errors.push(t('policies.v.certCaName', { max: INTERNAL_CA_MAX_NAME_LENGTH }));
  }
  const permitted = trimList(c.internalCa.permittedNames);
  if (permitted.length > CERTIFICATE_MAX_PATTERNS) {
    errors.push(t('policies.v.certPatternsMax', { field: t('policies.settings.certPermittedNames'), max: CERTIFICATE_MAX_PATTERNS }));
  }
  permitted.forEach((p) => {
    if (!isPermittedName(p)) errors.push(t('policies.v.certPermittedName', { value: p }));
  });
  if (!c.internalCa.enable) {
    hostNames.forEach((h) => {
      if (isCertificateName(h) && certificateIssuerFor(h, c) === 'Internal') errors.push(t('policies.v.certInternalCaDisabled', { value: h }));
    });
  }
  CERTIFICATE_RANGES.forEach(([path, label, min, max]) => {
    const raw = getIn(c, path);
    if (raw == null || raw === '') return;
    const n = Number(raw);
    if (!Number.isInteger(n) || n < min || n > max) errors.push(t('policies.v.range', { field: t(label), min, max }));
  });
  return errors;
}

// The global response cache store (ResponseCacheSettings). The server clamps the numbers; this catches
// values it would silently change, and a PepperX URL or Redis endpoint it could never reach.
export function validateResponseCacheSettings(value, t) {
  const errors = [];
  if (!isPlainObject(value)) return errors;
  const store = value.store ?? 'Memory';
  if (!CACHE_STORES.includes(store)) errors.push(t('policies.v.cacheStore', { value: store }));
  const mem = Number(value.memoryMaxBytes);
  if (value.memoryMaxBytes != null && value.memoryMaxBytes !== '' && (!Number.isInteger(mem) || mem < 1048576 || mem > 17179869184))
    errors.push(t('policies.v.range', { field: t('policies.settings.cacheMemoryMaxBytes'), min: 1048576, max: 17179869184 }));
  const px = isPlainObject(value.pepperX) ? value.pepperX : {};
  if (store === 'PepperX') {
    if (!isHttpUrl(String(px.url ?? '').trim())) errors.push(t('policies.v.cachePepperXUrl'));
    if (String(px.container ?? '').trim() === '') errors.push(t('policies.v.cachePepperXContainer'));
  }
  const timeout = Number(px.timeoutMs);
  if (px.timeoutMs != null && px.timeoutMs !== '' && (!Number.isInteger(timeout) || timeout < 100 || timeout > 60000))
    errors.push(t('policies.v.range', { field: t('policies.settings.cachePepperXTimeoutMs'), min: 100, max: 60000 }));
  const rd = isPlainObject(value.redis) ? value.redis : {};
  if (store === 'Redis' && String(rd.endpoint ?? '').trim() === '') errors.push(t('policies.v.cacheRedisEndpoint'));
  const db = Number(rd.database);
  if (rd.database != null && rd.database !== '' && (!Number.isInteger(db) || db < 0 || db > 255))
    errors.push(t('policies.v.range', { field: t('policies.settings.cacheRedisDatabase'), min: 0, max: 255 }));
  const rdTimeout = Number(rd.timeoutMs);
  if (rd.timeoutMs != null && rd.timeoutMs !== '' && (!Number.isInteger(rdTimeout) || rdTimeout < 100 || rdTimeout > 60000))
    errors.push(t('policies.v.range', { field: t('policies.settings.cacheRedisTimeoutMs'), min: 100, max: 60000 }));
  return errors;
}

// The most ExcludePaths globs analytics keeps (AnalyticsSettings.ExcludePaths); the server drops the rest.
export const ANALYTICS_MAX_EXCLUDE_PATHS = 64;

// An analytics instance id: 1 to 64 letters, digits, '.', '-', '_', or ':' (AnalyticsSettings.IsValidInstanceId).
export function isValidAnalyticsInstanceId(value) {
  return /^[A-Za-z0-9._:-]{1,64}$/.test(String(value ?? ''));
}

// Analytics and TCP session history settings (ANALYTICS.md, Settings). The server clamps the numbers and drops an
// invalid instance id (falling back to the machine name and management port); this catches what it would change.
export function validateAnalyticsSettings(settings, t) {
  const errors = [];
  const s = isPlainObject(settings) ? settings : {};
  const a = isPlainObject(s.analytics) ? s.analytics : null;
  const checkRanges = (value, ranges) =>
    ranges.forEach(([key, label, min, max]) => {
      const raw = value[key];
      if (raw == null || raw === '') return;
      const n = Number(raw);
      if (!Number.isInteger(n) || n < min || n > max) errors.push(t('policies.v.range', { field: t(label), min, max }));
    });
  if (a) {
    const id = a.instanceId == null ? '' : String(a.instanceId).trim();
    if (id !== '' && !isValidAnalyticsInstanceId(id)) errors.push(t('policies.v.analyticsInstanceId', { value: id }));
    checkRanges(a, [
      ['flushIntervalSeconds', 'settings.fieldAnalyticsFlushInterval', 5, 60],
      ['sampleIntervalSeconds', 'settings.fieldAnalyticsSampleInterval', 10, 3600],
      ['minuteRetentionHours', 'settings.fieldAnalyticsMinuteRetention', 1, 168],
      ['quarterHourRetentionDays', 'settings.fieldAnalyticsQuarterHourRetention', 1, 90],
      ['hourRetentionDays', 'settings.fieldAnalyticsHourRetention', 1, 400],
      ['sixHourRetentionDays', 'settings.fieldAnalyticsSixHourRetention', 1, 3650],
      ['maxSeries', 'settings.fieldAnalyticsMaxSeries', 100, 100000],
      ['recorderStripes', 'settings.fieldAnalyticsRecorderStripes', 0, 64],
      ['slowRequestThresholdMs', 'settings.fieldAnalyticsSlowThreshold', 1, 600000],
      ['slowRequestMaxPerMinute', 'settings.fieldAnalyticsSlowMaxPerMinute', 0, 10000],
      ['slowRequestRetentionDays', 'settings.fieldAnalyticsSlowRetention', 1, 90],
      ['largeBodyThresholdBytes', 'settings.fieldAnalyticsLargeBody', 1048576, 1099511627776],
    ]);
    const paths = arr(a.excludePaths);
    if (paths.length > ANALYTICS_MAX_EXCLUDE_PATHS)
      errors.push(t('policies.v.analyticsExcludePathsMax', { count: paths.length, max: ANALYTICS_MAX_EXCLUDE_PATHS }));
  }
  if (isPlainObject(s.tcpSessionHistory))
    checkRanges(s.tcpSessionHistory, [['retentionDays', 'settings.fieldTcpSessionHistRetentionDays', 0, 3650]]);
  return errors;
}

// ---- Authentication helpers (7.4.0) ----------------------------------------------------------------

export const BASIC_MAX_USERS = 256;
export const BASIC_MAX_REALM = 128;
export const FORWARD_AUTH_MAX_HEADERS = 64;

// A PBKDF2 password hash as Switchboard writes it: pbkdf2-sha256$<iterations>$<salt base64>$<hash base64>.
export function isBasicPasswordHash(value) {
  const parts = String(value ?? '').trim().split('$');
  if (parts.length !== 4 || parts[0] !== 'pbkdf2-sha256') return false;
  if (!/^[0-9]+$/.test(parts[1])) return false;
  const iterations = Number(parts[1]);
  if (iterations < 1 || iterations > 10000000) return false;
  const b64 = /^[A-Za-z0-9+/]+={0,2}$/;
  return parts[2].length > 0 && parts[3].length > 0 && parts[2].length % 4 === 0 && parts[3].length % 4 === 0 && b64.test(parts[2]) && b64.test(parts[3]);
}

// Short form of a password hash for display: algorithm, iterations, and the first characters of the hash.
export function shortPasswordHash(value) {
  const parts = String(value ?? '').split('$');
  if (parts.length !== 4) return '';
  return parts[0] + '$' + parts[1] + '$…' + parts[3].slice(0, 8);
}

function hasUserInfo(url) {
  try {
    const u = new URL(url);
    return u.username !== '' || u.password !== '';
  } catch {
    return false;
  }
}

// ---- Summary badges --------------------------------------------------------------------------------

// Active policies of an endpoint as [{ key, tone }] for list/detail badges. Label key: policies.badges.<key>.
export function activePolicyBadges(endpoint) {
  if (!isPlainObject(endpoint)) return [];
  const p = normalizeEndpointPolicies(endpoint);
  const out = [];
  // The endpoint's Action first: a static or redirect endpoint answers without an origin.
  if (p.action === 'Respond') out.push({ key: 'respond', tone: 'accent' });
  else if (p.action === 'Redirect') out.push({ key: 'redirect', tone: 'accent' });
  const ak = p.authentication.apiKey.enabled;
  const jwt = p.authentication.jwt.enabled;
  if (ak && jwt) out.push({ key: 'auth', tone: 'success' });
  else if (ak) out.push({ key: 'apiKey', tone: 'success' });
  else if (jwt) out.push({ key: 'jwt', tone: 'success' });
  if (p.authentication.basic.enabled) out.push({ key: 'basicAuth', tone: 'success' });
  if (p.authentication.forwardAuth.enabled) out.push({ key: 'forwardAuth', tone: 'success' });
  if (p.rateLimit.enabled) out.push({ key: 'rateLimit', tone: 'info' });
  if (p.compression.enabled || p.compression.decompressRequests) out.push({ key: 'compression', tone: 'info' });
  if (p.cache.enabled) out.push({ key: 'cache', tone: 'info' });
  if (p.maintenance.enabled) out.push({ key: 'maintenance', tone: 'warning' });
  if (p.cors && p.cors.enabled) out.push({ key: 'cors', tone: 'accent' });
  if (p.pinningRules.some((r) => r.enabled !== false)) out.push({ key: 'pinning', tone: 'accent' });
  if (p.ipFilter.enabled) out.push({ key: 'ipFilter', tone: 'info' });
  if (p.affinity.cookie.enabled || p.affinity.learnFromResponseHeader) out.push({ key: 'affinity', tone: 'neutral' });
  if (p.hosts.length > 0) out.push({ key: 'hosts', tone: 'neutral' });
  if (p.matchConditions.length > 0 || p.match != null) out.push({ key: 'match', tone: 'neutral' });
  if (p.headerRules.length > 0) out.push({ key: 'headerRules', tone: 'neutral' });
  if (p.history && (!p.history.enabled || Number(p.history.sampleRate) < 1)) out.push({ key: 'history', tone: 'neutral' });
  if (hooksActive(endpoint)) out.push({ key: 'hooks', tone: 'accent' });
  if (p.action === 'Proxy' && p.responseRules.length > 0) out.push({ key: 'responseRules', tone: 'info' });
  return out;
}

// Number of configured items per editor section; drives the counts in the section navigator.
export function sectionSummary(form) {
  const p = normalizeEndpointPolicies(form);
  return {
    hosts: p.hosts.length,
    match: p.matchConditions.length + matchExpressionStats(p.match).leaves,
    headers: p.headerRules.length,
    rateLimit: p.rateLimit.enabled,
    cors: p.cors == null ? null : p.cors.enabled,
    affinity: !!p.affinity.keySource || p.affinity.cookie.enabled || !!p.affinity.learnFromResponseHeader,
    auth:
      p.authentication.apiKey.enabled ||
      p.authentication.jwt.enabled ||
      p.authentication.basic.enabled ||
      p.authentication.forwardAuth.enabled,
    ipFilter: p.ipFilter.enabled,
    maintenance: p.maintenance.enabled,
    retry: !deepEqual(p.retryPolicy, { ...p.retryPolicy, ...defaultRetryPolicy() }),
    timeouts: !deepEqual(p.timeouts, { ...p.timeouts, ...defaultTimeouts() }),
    compression: p.compression.enabled || p.compression.decompressRequests,
    cache: p.cache.enabled,
    pinning: p.pinningRules.length,
    history: p.history == null ? null : !p.history.enabled || Number(p.history.sampleRate) < 1,
    hooks: hooksActive(form),
    responseRules: p.responseRules.length,
  };
}
