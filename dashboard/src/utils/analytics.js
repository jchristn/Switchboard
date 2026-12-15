// Analytics constants and pure helpers (../../../archive/V7_ANALYTICS_PLAN.md F6, contract in ANALYTICS.md).
//
// The Analytics page reads pre-aggregated rollups from `/_sb/v1.0/analytics/*`. Everything here is pure so the
// views, the toolbar, the mock data layer (analyticsMock.js), the visual QA fixtures, and the tests agree on
// the same view keys, enum values, colors, and window arithmetic. Modeled on PepperX `utils/analytics.js`.

/** Route of the Analytics page; a view is `${ANALYTICS_BASE}/<view>`. */
export const ANALYTICS_BASE = '/dashboard/analytics';

/**
 * History tabs: per-record histories shown inside Analytics. `requests` is Request History (AD6), the first
 * tab, then TCP Sessions (`tcp-sessions`, F11.6, AN-69) and the Management API (`management`, F10.4). A tab joins
 * the view selector through the panel AnalyticsView registers for it.
 */
export const HISTORY_TABS = ['requests', 'tcp-sessions', 'management'];

/** Chart views, in the view selector's order (ANALYTICS_VIEW_GROUPS). */
export const CHART_VIEWS = [
  'traffic',
  'live',
  'connections',
  'throughput',
  'latency',
  'errors',
  'protocols',
  'hotspots',
  'policies',
  'tcp',
  'origins',
  'resilience',
  'instances',
  'security',
];

/** Every view key the route accepts (a pending history tab only once it has a panel). */
export const ANALYTICS_VIEWS = [...HISTORY_TABS, ...CHART_VIEWS];

/**
 * The view selector's groups (a grouped native select, as PepperX `AnalyticsViewSelect`): the history tabs, then
 * the views about every listener, the HTTP views, the TCP view, the origin views, and the gateway's own health,
 * each group with its most used view first.
 */
export const ANALYTICS_VIEW_GROUPS = [
  { key: 'history', views: ['requests', 'tcp-sessions', 'management'] },
  { key: 'traffic', views: ['traffic', 'live', 'connections', 'throughput'] },
  { key: 'http', views: ['latency', 'errors', 'protocols', 'hotspots', 'policies'] },
  { key: 'tcp', views: ['tcp'] },
  { key: 'origins', views: ['origins', 'resilience'] },
  { key: 'operations', views: ['instances', 'security'] },
];

/** Where `/analytics` and an unknown view land. */
export const DEFAULT_VIEW = 'traffic';

/**
 * The surfaces each view will hold (../../../archive/V7_ANALYTICS_PLAN.md, "Surfaces ranked by total score"). The page shell
 * lists them in each view's placeholder until the surface waves fill the views in.
 */
export const VIEW_SURFACES = {
  traffic: ['AN-01', 'AN-35'],
  protocols: ['AN-02', 'AN-24', 'AN-40', 'AN-51'],
  latency: ['AN-64', 'AN-08', 'AN-65', 'AN-16', 'AN-33'],
  errors: ['AN-07', 'AN-06', 'AN-23', 'AN-28', 'AN-50'],
  throughput: ['AN-09', 'AN-46', 'AN-59'],
  connections: ['AN-04', 'AN-68', 'AN-17', 'AN-36'],
  tcp: ['AN-05', 'AN-15', 'AN-45', 'AN-53'],
  origins: ['AN-11', 'AN-18', 'AN-19', 'AN-29', 'AN-58'],
  resilience: ['AN-20', 'AN-31', 'AN-34'],
  policies: ['AN-21', 'AN-22', 'AN-30', 'AN-47'],
  hotspots: ['AN-10', 'AN-43', 'AN-49'],
  instances: ['AN-32', 'AN-42', 'AN-41', 'AN-48'],
  security: ['AN-39', 'AN-54', 'AN-52'],
  live: ['AN-37', 'AN-25'],
};

/** `AnalyticsProtocolEnum`, in the order the catalog returns them. */
export const PROTOCOLS = ['Http11', 'Http2', 'Http3', 'WebSocket', 'Sse', 'Grpc', 'Tcp', 'TcpProxyV2'];
export const HTTP_PROTOCOLS = ['Http11', 'Http2', 'Http3', 'WebSocket', 'Sse', 'Grpc'];
export const TCP_PROTOCOLS = ['Tcp', 'TcpProxyV2'];

export const STATUS_CLASSES = ['Success', 'ClientError', 'ServerError'];
export const RESPONSE_SOURCES = [
  'Origin',
  'Cache',
  'NoRoute',
  'IpFilter',
  'Maintenance',
  'Blocked',
  'Cors',
  'AuthFailed',
  'RateLimited',
  'TooLarge',
  'Timeout',
  'NoOrigin',
  // Answered by the embedding application's decision hook (GatewayDecision.Respond); no origin was contacted.
  'Hook',
  // 7.4.0: answered by an endpoint whose Action is Respond or Redirect; no origin was contacted.
  'Static',
  // 7.4.0: the origin's response was replaced by a response rule (Respond, Redirect, Template).
  'Intercepted',
];
export const TCP_CLOSE_REASONS = [
  'ClientFin',
  'OriginFin',
  'ClientRst',
  'OriginRst',
  'IdleTimeout',
  'LifetimeExceeded',
  'ConnectRefused',
  'ConnectTimeout',
  'DnsError',
  'NoHealthyOrigin',
  'RejectedLimit',
  'RejectedFilter',
  'NoEndpoint',
  'Drained',
  'ShutDown',
  'ProxyProtocolRejected',
  'HandlerClosed',
  'HandlerError',
];
export const TCP_OUTCOMES = ['Clean', 'DialFailure', 'ResetOrTimeout', 'Rejected', 'Drained'];

/** `PercentileEnum` as query values, and the response field each fills (camelCased by the client). */
export const PERCENTILES = ['p50', 'p95', 'p99', 'p999', 'avg', 'max'];
export const DEFAULT_PERCENTILE = 'p99';

/** Latency kinds (query values). The first four are request kinds; the rest are connection setup kinds. */
export const LATENCY_KINDS = [
  'total',
  'ttfb',
  'origin',
  'overhead',
  'clientTls',
  'clientFirstRequest',
  'originPoolWait',
  'originDns',
  'originConnect',
  'originTls',
  'tcpOriginConnect',
];

/** Counter dimensions (ANALYTICS.md "Counters"); `instance` always applies. */
export const COUNTER_DIMENSIONS = {
  Retries: ['listener', 'endpoint', 'origin'],
  Failovers: ['listener', 'endpoint', 'origin'],
  RetryAfterHonored: ['listener', 'endpoint', 'origin'],
  RetryBudgetExhausted: ['listener', 'endpoint'],
  RateLimited: ['listener', 'endpoint'],
  RateLimitStoreFallbacks: ['listener', 'endpoint'],
  CacheHits: ['listener', 'endpoint'],
  CacheMisses: ['listener', 'endpoint'],
  CacheStaleHits: ['listener', 'endpoint'],
  CacheRevalidations: ['listener', 'endpoint'],
  CacheStores: ['listener', 'endpoint'],
  CacheNotStored: ['listener', 'endpoint'],
  CacheBytesServed: ['listener', 'endpoint'],
  CacheKeysPurged: ['listener', 'endpoint'],
  CorsPreflights: ['listener', 'endpoint'],
  TimeoutsConnect: ['listener', 'endpoint', 'origin'],
  TimeoutsFirstByte: ['listener', 'endpoint', 'origin'],
  TimeoutsIdle: ['listener', 'endpoint', 'origin'],
  TimeoutsTotal: ['listener', 'endpoint', 'origin'],
  AuthFailuresApiKey: ['listener', 'endpoint'],
  AuthFailuresJwt: ['listener', 'endpoint'],
  AuthFailuresCallback: ['listener', 'endpoint'],
  AuthFailuresBasic: ['listener', 'endpoint'],
  AuthFailuresForwardAuth: ['listener', 'endpoint'],
  ForwardAuthSubrequests: ['listener', 'endpoint'],
  ManagementLogins: [],
  ManagementLoginFailures: [],
  Ejections: ['origin'],
  EarlyReturns: ['origin'],
  BackoffDoublings: ['origin'],
  HealthChecks: ['origin'],
  HealthCheckFailures: ['origin'],
  AffinityHits: ['listener', 'endpoint', 'origin'],
  AffinityMisses: ['listener', 'endpoint', 'origin'],
  AffinityCookiePins: ['listener', 'endpoint', 'origin'],
  AffinityPinsMovedByDrain: ['listener', 'endpoint', 'origin'],
  OriginConnectionsNew: ['origin'],
  OriginConnectionsReused: ['origin'],
  Http3Downgrades: ['origin'],
  ProtocolFallbacks: ['origin'],
  SharedStoreOperations: [],
  SharedStoreFailures: [],
  SharedStoreMicroseconds: [],
  ResponsesCompressed: ['listener', 'endpoint'],
  CompressionBytesSaved: ['listener', 'endpoint'],
  RequestsDecompressed: ['listener', 'endpoint'],
  HistoryWritten: ['listener', 'endpoint', 'tcpEndpoint'],
  HistorySampledOut: ['listener', 'endpoint', 'tcpEndpoint'],
  HistoryDisabled: ['listener', 'endpoint', 'tcpEndpoint'],
  HistoryDropped: ['listener', 'endpoint', 'tcpEndpoint'],
  ProxyV2HeaderBytes: ['listener', 'tcpEndpoint', 'origin'],
  TcpFailovers: ['listener', 'tcpEndpoint', 'origin'],
  TlsHandshakes: ['listener'],
  TlsHandshakeFailures: ['listener'],
  MutualTlsFailures: ['listener'],
  DnsAddressesAdded: ['origin'],
  DnsAddressesRemoved: ['origin'],
  DnsResolutionFailures: ['origin'],
  LargeRequestBodies: ['listener', 'endpoint'],
  LargeResponseBodies: ['listener', 'endpoint'],
  SseEventsRelayed: ['listener', 'endpoint'],
  AcmeRenewals: [],
  AcmeRenewalFailures: [],
  OriginWaits: ['listener', 'endpoint'],
  OriginWaitTimeouts: ['listener', 'endpoint'],
  StaticResponses: ['listener', 'endpoint'],
  ResponseRuleMatches: ['listener', 'endpoint', 'origin'],
};

/** Filters the gauges route accepts (anything else is 400 there). */
export const GAUGE_FILTERS = ['instance', 'listener', 'protocol', 'endpoint', 'origin', 'certificate'];

/** Toolbar filters, in toolbar order; each is a query parameter of the same name. */
export const FILTER_KEYS = ['instance', 'listener', 'protocol', 'endpoint', 'tcpEndpoint', 'origin', 'statusClass'];

/**
 * Toolbar controls a view leaves out because none of its charts reads them: the TCP endpoint on the HTTP-only views,
 * the HTTP endpoint on the TCP view, and on Live (this instance's memory, read every few seconds) the range and
 * every filter but the listener. A filter set elsewhere stays in the URL and shows as a removable chip.
 */
export const VIEW_HIDDEN_CONTROLS = {
  latency: ['tcpEndpoint'],
  errors: ['tcpEndpoint'],
  policies: ['tcpEndpoint'],
  tcp: ['endpoint'],
  live: ['range', 'instance', 'protocol', 'endpoint', 'tcpEndpoint', 'origin', 'statusClass'],
};

/** Auto refresh choices in seconds; 0 is off. */
export const REFRESH_INTERVALS = [0, 10, 30, 60, 300];

/**
 * Preset ranges and the bucket the server uses for each (ANALYTICS.md "Tiers"): hour at 1 minute (60
 * points), day at 15 minutes (96), week at 60 minutes (168), month at 360 minutes (120).
 */
export const RANGES = {
  hour: { hours: 1, bucketMinutes: 1 },
  day: { hours: 24, bucketMinutes: 15 },
  week: { hours: 168, bucketMinutes: 60 },
  month: { hours: 720, bucketMinutes: 360 },
};
export const RANGE_KEYS = Object.keys(RANGES);
export const DEFAULT_RANGE = 'day';

/** Bucket widths the server offers, in minutes, finest first, with the retention of each tier in hours. */
export const BUCKET_MINUTES = [1, 15, 60, 360];
export const TIER_RETENTION_HOURS = { 1: 26, 15: 192, 60: 840, 360: 2160 };

/** The most points a chart asks for in a custom window (the server allows 1000; fewer keeps bars readable). */
export const MAX_CUSTOM_POINTS = 360;

/** The merged group the server returns past `top`. */
export const OTHER_GROUP = '(other)';
export const NONE_GROUP = '(none)';

// ---------------------------------------------------------------------------------------------------------
// Colors. Categorical series take `--color-chart-1` to `--color-chart-8` (index.css) in fixed order; the eight
// steps were checked for each theme (lightness band, chroma, color-vision-deficiency separation, and at least
// 3:1 against the chart surface). Lines also differ by dash pattern, so color never carries meaning alone.

export const SERIES_COLORS = [1, 2, 3, 4, 5, 6, 7, 8].map((n) => `var(--color-chart-${n})`);
export const SERIES_DASHES = ['', '6,3', '2,3', '8,3,2,3', '12,4', '3,6', '1,4', '10,2'];

/** Protocols keep their color on every chart, whatever the filter (color follows the entity). */
export const PROTOCOL_STYLE = Object.fromEntries(
  PROTOCOLS.map((protocol, index) => [protocol, { color: SERIES_COLORS[index], dash: SERIES_DASHES[index] }])
);

/** Status classes use the status tokens, never a categorical slot. */
export const STATUS_STYLE = {
  Success: { color: 'var(--color-success)', dash: '' },
  ClientError: { color: 'var(--color-warning)', dash: '6,3' },
  ServerError: { color: 'var(--color-danger)', dash: '2,3' },
};

/** Style of a series: fixed for protocols and status classes, otherwise by its position (never cycled past 8). */
export function styleForSeries(name, index) {
  if (PROTOCOL_STYLE[name]) return PROTOCOL_STYLE[name];
  if (STATUS_STYLE[name]) return STATUS_STYLE[name];
  if (name === OTHER_GROUP) return { color: 'var(--color-text-subtle)', dash: '1,3' };
  const slot = Math.min(index, SERIES_COLORS.length - 1);
  return { color: SERIES_COLORS[slot], dash: SERIES_DASHES[slot] };
}

// ---------------------------------------------------------------------------------------------------------
// Windows.

/**
 * The bucket the server picks for a custom window: the finest tier that still holds the window's start
 * (retention) and gives at most MAX_CUSTOM_POINTS points.
 */
export function bucketForWindow(fromMs, toMs, nowMs = Date.now()) {
  const minutes = Math.max(1, (toMs - fromMs) / 60000);
  const ageHours = Math.max(0, (nowMs - fromMs) / 3600000);
  return (
    BUCKET_MINUTES.find((bucket) => minutes / bucket <= MAX_CUSTOM_POINTS && ageHours <= TIER_RETENTION_HOURS[bucket]) ??
    360
  );
}

/** Resolution name for a bucket width, as the server reports it. */
export function resolutionFor(bucketMinutes) {
  return { 1: 'Minute', 15: 'QuarterHour', 60: 'Hour', 360: 'SixHour' }[bucketMinutes] ?? 'Minute';
}

/**
 * The aligned window a set of params describes, exactly as the server answers it: a preset range ends with the
 * open bucket and has a fixed point count; a custom window is widened to whole buckets.
 * Returns { custom, fromMs, toMs, bucketMinutes, stepMs, times[], openIndex }.
 */
export function windowFor(params, nowMs = Date.now()) {
  let fromMs;
  let toMs;
  let bucketMinutes;
  let custom = false;
  if (params.from && params.to) {
    custom = true;
    const rawFrom = new Date(params.from).getTime();
    const rawTo = Math.min(new Date(params.to).getTime(), nowMs + 60000);
    bucketMinutes = bucketForWindow(rawFrom, rawTo, nowMs);
    const step = bucketMinutes * 60000;
    fromMs = Math.floor(rawFrom / step) * step;
    toMs = Math.max(fromMs + step, Math.ceil(rawTo / step) * step);
  } else {
    const range = RANGES[params.range] || RANGES[DEFAULT_RANGE];
    bucketMinutes = range.bucketMinutes;
    const step = bucketMinutes * 60000;
    const count = Math.round((range.hours * 60) / bucketMinutes);
    const open = Math.floor(nowMs / step) * step;
    fromMs = open - (count - 1) * step;
    toMs = open + step;
  }
  const stepMs = bucketMinutes * 60000;
  const times = [];
  for (let time = fromMs; time < toMs; time += stepMs) times.push(time);
  const openIndex = times.findIndex((time) => time <= nowMs && nowMs < time + stepMs);
  return { custom, fromMs, toMs, bucketMinutes, stepMs, times, openIndex };
}

// ---------------------------------------------------------------------------------------------------------
// URL parameters (AN-38). One query string pins the view's range, custom window, filters, auto refresh, and
// percentile, so a link reproduces what the sender saw.

function validIso(value) {
  if (!value) return null;
  const time = new Date(value).getTime();
  return Number.isNaN(time) ? null : new Date(time).toISOString();
}

function list(value) {
  return String(value || '')
    .split(',')
    .map((entry) => entry.trim())
    .filter(Boolean);
}

function enumList(value, allowed) {
  const lower = allowed.map((entry) => entry.toLowerCase());
  return list(value)
    .map((entry) => allowed[lower.indexOf(entry.toLowerCase())])
    .filter(Boolean)
    .join(',');
}

/** Keys the Analytics hook owns; anything else in the query string (history filters, `lang`) is left alone. */
export const PARAM_KEYS = ['range', 'from', 'to', ...FILTER_KEYS, 'refresh', 'pct'];

/**
 * Parse the Analytics query string. Unknown values fall back to defaults rather than erroring, so a
 * hand-edited or stale link still opens a working page.
 */
export function parseAnalyticsParams(search) {
  const query = search instanceof URLSearchParams ? search : new URLSearchParams(search || '');
  const rangeValue = (query.get('range') || '').toLowerCase();
  const range = RANGE_KEYS.includes(rangeValue) ? rangeValue : DEFAULT_RANGE;
  let from = validIso(query.get('from'));
  let to = validIso(query.get('to'));
  if (!from || !to || new Date(from).getTime() >= new Date(to).getTime()) {
    from = null;
    to = null;
  }
  const refreshValue = Number(query.get('refresh'));
  const pctValue = (query.get('pct') || '').toLowerCase();
  return {
    range,
    from,
    to,
    instance: list(query.get('instance')).join(','),
    listener: list(query.get('listener')).join(','),
    protocol: enumList(query.get('protocol'), PROTOCOLS),
    endpoint: list(query.get('endpoint')).join(','),
    tcpEndpoint: list(query.get('tcpEndpoint')).join(','),
    origin: list(query.get('origin')).join(','),
    statusClass: enumList(query.get('statusClass'), STATUS_CLASSES),
    refresh: REFRESH_INTERVALS.includes(refreshValue) ? refreshValue : 0,
    pct: PERCENTILES.includes(pctValue) ? pctValue : DEFAULT_PERCENTILE,
  };
}

/**
 * Write a patch onto a query string. Empty values remove the key, and defaults (`refresh=0`, `pct=p99`) are
 * not written, so links stay short.
 */
export function writeAnalyticsParams(search, patch) {
  const next = new URLSearchParams(search instanceof URLSearchParams ? search.toString() : search || '');
  for (const [key, value] of Object.entries(patch)) {
    if (!PARAM_KEYS.includes(key)) continue;
    const isDefault = (key === 'refresh' && Number(value) === 0) || (key === 'pct' && value === DEFAULT_PERCENTILE);
    if (value === undefined || value === null || value === '' || isDefault) next.delete(key);
    else next.set(key, String(value));
  }
  return next;
}

/**
 * The address of another Analytics view with the same range or custom window, filters, auto refresh, and
 * percentile (the "More on" links of the Traffic view's cards). A view's own panel settings stay behind.
 */
export function viewLink(view, params) {
  const query = writeAnalyticsParams('', params).toString();
  return `${ANALYTICS_BASE}/${view}${query ? `?${query}` : ''}`;
}

/** Whether any toolbar filter is set. */
export function hasFilters(params) {
  return FILTER_KEYS.some((key) => Boolean(params[key]));
}

/**
 * The common query parameters (ANALYTICS.md "Common parameters") for a set of params: `range`, or `fromUtc`
 * and `toUtc` (never both, which the server answers with 400), plus the filters that are set. `overrides`
 * adds route-specific parameters; an override of `undefined` removes a filter.
 */
export function analyticsQuery(params, overrides = {}) {
  const query = {};
  if (params.from && params.to) {
    query.fromUtc = params.from;
    query.toUtc = params.to;
  } else {
    query.range = params.range || DEFAULT_RANGE;
  }
  for (const key of FILTER_KEYS) if (params[key]) query[key] = params[key];
  const merged = { ...query, ...overrides };
  return Object.fromEntries(Object.entries(merged).filter(([, value]) => value !== undefined && value !== null && value !== ''));
}

/** The window part of a query only (catalog and the window-only routes). */
export function windowQuery(params) {
  return params.from && params.to ? { fromUtc: params.from, toUtc: params.to } : { range: params.range || DEFAULT_RANGE };
}

/** A gauges query: the window plus only the filters the gauges route accepts. */
export function gaugeQuery(params, overrides = {}) {
  const query = analyticsQuery(params, overrides);
  for (const key of FILTER_KEYS) if (!GAUGE_FILTERS.includes(key)) delete query[key];
  return query;
}

/** A counter query: the window plus only the filters on the counter's dimensions (others are 400). */
export function counterQuery(params, counter, overrides = {}) {
  const dimensions = ['instance', ...(COUNTER_DIMENSIONS[counter] || [])];
  const query = analyticsQuery(params, { metric: 'counter', counter, ...overrides });
  for (const key of FILTER_KEYS) if (!dimensions.includes(key)) delete query[key];
  return query;
}

/** Toolbar filters each connection setup latency kind carries (ANALYTICS.md "Connection setup"). */
export const SETUP_FILTERS = {
  clientTls: ['instance', 'listener'],
  clientFirstRequest: ['instance', 'listener'],
  originPoolWait: ['instance', 'origin'],
  originDns: ['instance', 'origin'],
  originConnect: ['instance', 'origin'],
  originTls: ['instance', 'origin'],
  tcpOriginConnect: ['instance', 'listener', 'protocol', 'tcpEndpoint', 'origin'],
};

/** A latency series query; a setup kind keeps only the filters on its dimensions (others are 400). */
export function latencyQuery(params, latency, overrides = {}) {
  const query = analyticsQuery(params, { metric: 'latency', latency, ...overrides });
  if (SETUP_FILTERS[latency]) {
    for (const key of FILTER_KEYS) if (!SETUP_FILTERS[latency].includes(key)) delete query[key];
  }
  return query;
}

/**
 * Restrict the protocol filter to a set of protocols: the chosen ones within `allowed`, or all of `allowed`
 * when none is chosen. Null when the chosen protocols are all outside it (the tile is not applicable).
 */
export function scopedProtocols(params, allowed) {
  if (!params.protocol) return allowed.join(',');
  const chosen = params.protocol.split(',').filter((value) => allowed.includes(value));
  return chosen.length ? chosen.join(',') : null;
}

// ---------------------------------------------------------------------------------------------------------
// Click-through to history (AN-14).

/** Status filter text (statusFilter.js grammar) for a status class list. */
export function statusFilterFor(statusClass) {
  const map = { Success: '<400', ClientError: '4xx', ServerError: '5xx' };
  const classes = list(statusClass).filter((value) => map[value]);
  if (!classes.length || classes.length === STATUS_CLASSES.length) return '';
  if (classes.includes('Success')) return classes.length === 1 ? '<400' : '';
  return classes.map((value) => map[value]).join(',');
}

/**
 * Where a click on a bucket or a bar goes: the history tab for the records it counts, with the matching
 * filters and window, or null when that history does not exist (yet). `selection` narrows the toolbar's
 * params: { fromMs, toMs, listener, endpoint, tcpEndpoint, origin, statusClass, protocol, status, outcome,
 * closeReason }. `status` is Request History's status filter text (statusFilter.js grammar: `404`, `4xx,5xx`,
 * `!404`) and wins over the status class. `available` lists the history tabs that have a panel.
 *
 * HTTP records open Request History (`listener`, `endpoint`, `origin`, `status`, `from`, `to`), TCP records
 * open the TCP Sessions tab (`listener`, `tcpEndpoint`, `origin`, `outcome`, `closeReason`, `from`, `to`) once
 * it is registered. A selection with an `outcome` or `closeReason` is TCP.
 */
export function historyLink(params, selection = {}, available = ['requests']) {
  const merged = { ...params, ...Object.fromEntries(Object.entries(selection).filter(([, value]) => value !== undefined)) };
  const protocols = list(merged.protocol);
  const tcp =
    Boolean(merged.tcpEndpoint || merged.outcome || merged.closeReason) ||
    (protocols.length > 0 && protocols.every((value) => TCP_PROTOCOLS.includes(value)));
  const tab = tcp ? 'tcp-sessions' : 'requests';
  if (!available.includes(tab)) return null;
  const query = new URLSearchParams();
  const fromMs = selection.fromMs ?? (params.from ? new Date(params.from).getTime() : null);
  const toMs = selection.toMs ?? (params.to ? new Date(params.to).getTime() : null);
  if (fromMs !== null && toMs !== null) {
    query.set('from', new Date(fromMs).toISOString());
    query.set('to', new Date(toMs).toISOString());
  } else {
    query.set('range', merged.range || DEFAULT_RANGE);
  }
  for (const key of tcp ? ['listener', 'tcpEndpoint', 'origin'] : ['listener', 'endpoint', 'origin']) {
    const value = list(merged[key]);
    if (value.length === 1) query.set(key, value[0]);
  }
  if (tcp) {
    const outcome = enumList(merged.outcome, TCP_OUTCOMES);
    const closeReason = enumList(merged.closeReason, TCP_CLOSE_REASONS);
    if (outcome) query.set('outcome', outcome);
    if (closeReason) query.set('closeReason', closeReason);
  } else {
    const status = selection.status || statusFilterFor(merged.statusClass);
    if (status) query.set('status', status);
  }
  return `${ANALYTICS_BASE}/${tab}?${query.toString()}`;
}

/**
 * The window a history tab opens with, from the query string a click-through wrote: `from`/`to`, or a
 * preset `range` ending now. Values are epoch milliseconds, or null when neither is present.
 */
export function historyWindow(search, nowMs = Date.now()) {
  const query = search instanceof URLSearchParams ? search : new URLSearchParams(search || '');
  const from = validIso(query.get('from'));
  const to = validIso(query.get('to'));
  if (from && to) return { fromMs: new Date(from).getTime(), toMs: new Date(to).getTime() };
  const range = RANGES[(query.get('range') || '').toLowerCase()];
  if (range) return { fromMs: nowMs - range.hours * 3600000, toMs: nowMs };
  return null;
}

// ---------------------------------------------------------------------------------------------------------
// Response helpers (responses are camelCased by ApiClient).

/** Whether an analytics call failed because the server has no analytics routes (an older build). */
export function isAnalyticsUnavailable(error) {
  return Boolean(error) && (error.status === 404 || error.status === 405);
}

/** A gauge point's reading, or null for a gap (`sampleCount: 0`), which charts draw as a gap. */
export function gaugeValue(point, field = 'last') {
  if (!point || !point.sampleCount) return null;
  const value = point[field];
  return value === undefined ? null : value;
}

/** The newest reading of a gauge series, skipping gaps. */
export function lastReading(series, field = 'last') {
  const points = series?.points ?? [];
  for (let index = points.length - 1; index >= 0; index -= 1) {
    const value = gaugeValue(points[index], field);
    if (value !== null) return value;
  }
  return null;
}

/** The sum of a delta gauge over the window (`sum` per bucket), skipping gaps. */
export function gaugeTotal(series) {
  return (series?.points ?? []).reduce((total, point) => total + (gaugeValue(point, 'sum') ?? 0), 0);
}

/** The mean of a level gauge's bucket averages over the window, or null with no readings. */
export function gaugeMean(series) {
  const values = (series?.points ?? []).map((point) => gaugeValue(point, 'average')).filter((value) => value !== null);
  return values.length ? values.reduce((sum, value) => sum + value, 0) / values.length : null;
}

/** Index of the largest value, or -1. */
export function argMax(values) {
  let best = -1;
  let bestValue = -Infinity;
  values.forEach((value, index) => {
    if (value !== null && value !== undefined && value > bestValue) {
      bestValue = value;
      best = index;
    }
  });
  return best;
}

/** A latency in milliseconds with precision that suits its size (0.16 ms, 3.1 ms, 410 ms, 1.4 s). */
export function latencyParts(ms) {
  if (ms === null || ms === undefined || Number.isNaN(ms)) return null;
  if (ms >= 1000) return { value: ms / 1000, unit: 's', digits: ms >= 10000 ? 1 : 2 };
  if (ms >= 100) return { value: ms, unit: 'ms', digits: 0 };
  if (ms >= 1) return { value: ms, unit: 'ms', digits: 1 };
  return { value: ms, unit: 'ms', digits: 2 };
}
