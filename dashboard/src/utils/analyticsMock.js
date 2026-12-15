// Mock data layer for `/_sb/v1.0/analytics/*` (../../../archive/V7_ANALYTICS_PLAN.md F6), shaped exactly like ANALYTICS.md:
// PascalCase bodies, the window fields, `(other)` and `(none)` groups, gaps as `SampleCount: 0`, and the 400s
// the contract lists. Modeled on PepperX `utils/analyticsMock.js`.
//
// Three users: the Vitest suites, the dev-only mock mode of ApiClient (`?analyticsMock=1`, see
// `analyticsMockScenario` in api.js), and `npm run qa:visual`, which answers the page's requests with it in
// Node. It imports nothing but analytics.js, so Node can load it directly; the production bundle never does.
//
// Values are deterministic per bucket (a hash of the series and the bucket time), so an auto refresh redraws
// the same history and only the open bucket moves.
//
// Scenarios: `populated` (default), `empty` (recording on, no traffic), `disabled` (Analytics.Enable false),
// `partial` (the first quarter of the window is past retention), `unavailable` (404, a server without the
// routes), and `error` (500).

import {
  COUNTER_DIMENSIONS,
  PROTOCOLS,
  RESPONSE_SOURCES,
  STATUS_CLASSES,
  TCP_CLOSE_REASONS,
  TCP_OUTCOMES,
  LATENCY_KINDS,
  PERCENTILES,
  BUCKET_MINUTES,
  RANGES,
  OTHER_GROUP,
  NONE_GROUP,
  windowFor,
  resolutionFor,
} from './analytics.js';

export const MOCK_SCENARIOS = ['populated', 'empty', 'disabled', 'partial', 'unavailable', 'error'];

// ---------------------------------------------------------------------------------------------------------
// The mocked gateway: two instances, three HTTP listeners, two TCP listeners.

export const MOCK_INSTANCES = ['sb-a:9000', 'sb-b:9000'];
const INSTANCE_SHARE = { 'sb-a:9000': 0.52, 'sb-b:9000': 0.48 };

export const MOCK_LISTENERS = [
  {
    id: 'web',
    type: 'Http',
    rate: 900,
    protocols: { Http11: 0.55, Http2: 0.35, Http3: 0.1 },
    endpoints: { 'storefront-api': 0.6, 'orders-api': 0.25, 'static-assets': 0.15 },
  },
  {
    id: 'web-tls',
    type: 'Http',
    rate: 420,
    protocols: { Http2: 0.62, Http11: 0.18, Http3: 0.1, WebSocket: 0.05, Sse: 0.05 },
    endpoints: { 'orders-api': 0.7, 'events-stream': 0.15, 'chat-ws': 0.15 },
  },
  { id: 'grpc', type: 'Http', rate: 260, protocols: { Grpc: 1 }, endpoints: { 'inventory-grpc': 1 } },
  { id: 'redis', type: 'Tcp', rate: 140, protocols: { Tcp: 1 }, tcpEndpoints: { 'redis-primary': 1 }, maxConnections: 1000 },
  { id: 'pg', type: 'Tcp', rate: 35, protocols: { TcpProxyV2: 1 }, tcpEndpoints: { postgres: 1 }, maxConnections: 500 },
];

const ENDPOINT_ORIGINS = {
  'storefront-api': { 'web-1': 0.34, 'web-2': 0.33, 'web-3': 0.33 },
  'orders-api': { 'orders-1': 0.55, 'orders-2': 0.45 },
  'static-assets': { 'cdn-cache': 1 },
  'events-stream': { 'events-1': 1 },
  'chat-ws': { 'chat-1': 1 },
  'inventory-grpc': { 'inventory-1': 0.5, 'inventory-2': 0.5 },
  'redis-primary': { 'redis-a': 0.7, 'redis-b': 0.3 },
  postgres: { 'pg-primary': 1 },
};

export const MOCK_ORIGINS = [...new Set(Object.values(ENDPOINT_ORIGINS).flatMap((map) => Object.keys(map)))];
export const MOCK_CERTIFICATES = { 'shop.example.com': 61, 'api.example.com': 12, 'grpc.internal.example.com': 83 };

const DRAINING_ORIGIN = 'orders-2';
const UNHEALTHY_ORIGIN = 'web-3';

/** Median total time, time to first byte (ms), and body bytes per request or connection, per protocol. */
const PROTOCOL_PROFILE = {
  Http11: { total: 18, ttfb: 12, bytesIn: 1200, bytesOut: 18000, clientHttpVersion: 'Http11' },
  Http2: { total: 14, ttfb: 9, bytesIn: 800, bytesOut: 9000, clientHttpVersion: 'Http2' },
  Http3: { total: 12, ttfb: 8, bytesIn: 600, bytesOut: 7000, clientHttpVersion: 'Http3' },
  WebSocket: { total: 95000, ttfb: 22, bytesIn: 40000, bytesOut: 220000, clientHttpVersion: 'Http11' },
  Sse: { total: 240000, ttfb: 30, bytesIn: 200, bytesOut: 800000, clientHttpVersion: 'Http2' },
  Grpc: { total: 6, ttfb: 4, bytesIn: 500, bytesOut: 2000, clientHttpVersion: 'Http2' },
  Tcp: { total: 38000, ttfb: 2.1, bytesIn: 6000, bytesOut: 48000, clientHttpVersion: null },
  TcpProxyV2: { total: 420000, ttfb: 2.6, bytesIn: 30000, bytesOut: 900000, clientHttpVersion: null },
};

const SETUP_MEDIAN = {
  clientTls: 4.2,
  clientFirstRequest: 6.5,
  originPoolWait: 0.3,
  originDns: 0.8,
  originConnect: 1.6,
  originTls: 5.1,
  tcpOriginConnect: 2.3,
};

/** Dimensions each setup kind carries (ANALYTICS.md "Connection setup"). */
const SETUP_DIMENSIONS = {
  clientTls: ['instance', 'listener', 'tlsVersion', 'cipherSuite'],
  clientFirstRequest: ['instance', 'listener', 'clientHttpVersion'],
  originPoolWait: ['instance', 'origin'],
  originDns: ['instance', 'origin'],
  originConnect: ['instance', 'origin'],
  originTls: ['instance', 'origin', 'originProtocol'],
  tcpOriginConnect: ['instance', 'listener', 'protocol', 'tcpEndpoint', 'origin'],
};

const PERCENTILE_FACTOR = { p50: 1, p95: 2.8, p99: 5.2, p999: 11, avg: 1.35, max: 24 };

const HTTP_CLASS_SHARE = { Success: 0.971, ClientError: 0.025, ServerError: 0.004 };
const HTTP_CODES = {
  Success: { 200: 0.85, 201: 0.05, 204: 0.04, 304: 0.06 },
  ClientError: { 404: 0.45, 400: 0.15, 401: 0.12, 403: 0.05, 409: 0.11, 413: 0.02, 429: 0.1 },
  ServerError: { 502: 0.35, 503: 0.3, 504: 0.2, 500: 0.15 },
};
const HTTP_SOURCES = {
  Success: { Origin: 0.92, Cache: 0.07, Static: 0.01 },
  ClientError: { Origin: 0.53, Intercepted: 0.02, NoRoute: 0.15, AuthFailed: 0.12, RateLimited: 0.1, IpFilter: 0.03, Cors: 0.02, TooLarge: 0.02, Blocked: 0.01 },
  ServerError: { Origin: 0.6, NoOrigin: 0.2, Timeout: 0.15, Maintenance: 0.05 },
};

const TCP_REASON_SHARE = {
  ClientFin: 0.598,
  OriginFin: 0.329,
  ClientRst: 0.02,
  OriginRst: 0.01,
  IdleTimeout: 0.012,
  LifetimeExceeded: 0.003,
  ConnectRefused: 0.004,
  ConnectTimeout: 0.003,
  DnsError: 0.001,
  NoHealthyOrigin: 0.002,
  RejectedLimit: 0.006,
  RejectedFilter: 0.003,
  NoEndpoint: 0.001,
  Drained: 0.004,
  ShutDown: 0.001,
  ProxyProtocolRejected: 0.001,
  HandlerClosed: 0.0015,
  HandlerError: 0.0005,
};

/** `TcpCloseReasons.ToOutcome` and `ToStatusClass` (ANALYTICS.md "TCP close reasons and outcomes"). */
export function tcpOutcome(reason) {
  if (reason === 'ClientFin' || reason === 'OriginFin' || reason === 'HandlerClosed') return 'Clean';
  if (['ConnectRefused', 'ConnectTimeout', 'DnsError', 'NoHealthyOrigin'].includes(reason)) return 'DialFailure';
  if (['ClientRst', 'OriginRst', 'IdleTimeout', 'LifetimeExceeded', 'HandlerError'].includes(reason)) return 'ResetOrTimeout';
  if (['RejectedLimit', 'RejectedFilter', 'NoEndpoint', 'ProxyProtocolRejected'].includes(reason)) return 'Rejected';
  return 'Drained';
}

export function tcpStatusClass(reason) {
  if (['ClientFin', 'OriginFin', 'Drained', 'ShutDown', 'HandlerClosed'].includes(reason)) return 'Success';
  if (['OriginRst', 'ConnectRefused', 'ConnectTimeout', 'DnsError', 'NoHealthyOrigin', 'HandlerError'].includes(reason)) return 'ServerError';
  return 'ClientError';
}

/** The split of a record type over status class, code, source, close reason, and outcome. */
const HTTP_VARIANTS = STATUS_CLASSES.flatMap((statusClass) =>
  Object.entries(HTTP_CODES[statusClass]).flatMap(([code, codeShare]) =>
    Object.entries(HTTP_SOURCES[statusClass]).map(([source, sourceShare]) => ({
      statusClass,
      statusCode: String(code),
      source,
      closeReason: NONE_GROUP,
      outcome: NONE_GROUP,
      share: HTTP_CLASS_SHARE[statusClass] * codeShare * sourceShare,
    }))
  )
);
const TCP_VARIANTS = Object.entries(TCP_REASON_SHARE).map(([closeReason, share]) => ({
  statusClass: tcpStatusClass(closeReason),
  statusCode: NONE_GROUP,
  source: NONE_GROUP,
  closeReason,
  outcome: tcpOutcome(closeReason),
  share,
}));

/** Every (instance, listener, protocol, endpoint, origin) the mocked gateway serves, with its share. */
const CELLS = MOCK_INSTANCES.flatMap((instance) =>
  MOCK_LISTENERS.flatMap((listener) =>
    Object.entries(listener.protocols).flatMap(([protocol, protocolShare]) =>
      Object.entries(listener.endpoints ?? listener.tcpEndpoints).flatMap(([endpoint, endpointShare]) =>
        Object.entries(ENDPOINT_ORIGINS[endpoint]).map(([origin, originShare]) => ({
          instance,
          listener: listener.id,
          type: listener.type,
          protocol,
          clientHttpVersion: PROTOCOL_PROFILE[protocol].clientHttpVersion ?? NONE_GROUP,
          endpoint: listener.type === 'Http' ? endpoint : NONE_GROUP,
          tcpEndpoint: listener.type === 'Tcp' ? endpoint : NONE_GROUP,
          origin,
          originProtocol: listener.type === 'Tcp' ? NONE_GROUP : protocol === 'Grpc' ? 'Http2' : 'Http11',
          rate: listener.rate * INSTANCE_SHARE[instance] * protocolShare * endpointShare * originShare,
        }))
      )
    )
  )
);

// ---------------------------------------------------------------------------------------------------------
// Deterministic shape.

/** A stable pseudo-random number in [0, 1) for a string seed. */
export function noise(seed) {
  let hash = 2166136261;
  for (let index = 0; index < seed.length; index += 1) {
    hash ^= seed.charCodeAt(index);
    hash = Math.imul(hash, 16777619);
  }
  hash ^= hash >>> 13;
  hash = Math.imul(hash, 0x5bd1e995);
  hash ^= hash >>> 15;
  return (hash >>> 0) / 4294967296;
}

/** Daily traffic shape: busy in the UTC afternoon, quiet at night, with a short spike every day. */
function diurnal(ms) {
  const hour = (ms / 3600000) % 24;
  const wave = 0.65 + 0.45 * Math.sin(((hour - 8) / 24) * 2 * Math.PI);
  const spike = hour >= 14 && hour < 14.5 ? 1.8 : 1;
  return Math.max(0.15, wave) * spike;
}

/** An error burst in some buckets, per listener, so error charts have something to show. */
function errorBurst(listener, bucketMs) {
  return noise(`${listener}|${bucketMs}|burst`) > 0.96 ? 7 : 1;
}

// ---------------------------------------------------------------------------------------------------------
// Requests.

function list(value) {
  return String(value || '')
    .split(',')
    .map((entry) => entry.trim())
    .filter(Boolean);
}

class BadRequest extends Error {
  constructor(description) {
    super(description);
    this.description = description;
  }
}

function invalid(name, value, allowed) {
  return new BadRequest(`Invalid '${name}': '${value}' is not one of ${allowed.join(', ')}.`);
}

function matchEnum(name, value, allowed) {
  const found = allowed.find((entry) => entry.toLowerCase() === String(value).toLowerCase());
  if (!found) throw invalid(name, value, allowed);
  return found;
}

function enumList(query, name, allowed) {
  return list(query.get(name)).map((value) => matchEnum(name, value, allowed));
}

const GROUP_BY = {
  series: ['none', 'instance', 'listener', 'protocol', 'clientHttpVersion', 'endpoint', 'tcpEndpoint', 'origin', 'originProtocol', 'statusClass', 'statusCode', 'source', 'closeReason', 'outcome', 'tlsVersion'],
  breakdown: ['instance', 'listener', 'protocol', 'clientHttpVersion', 'endpoint', 'tcpEndpoint', 'origin', 'originProtocol', 'statusClass', 'statusCode', 'source', 'closeReason', 'outcome', 'tlsVersion', 'cipherSuite', 'grpcStatus', 'host', 'clientIp', 'userAgent', 'credential'],
  gauges: ['none', 'instance', 'listener', 'protocol', 'endpoint', 'origin', 'certificate'],
};

const ESTIMATED = ['host', 'clientIp', 'userAgent', 'credential'];
const COUNT_ONLY = ['grpcStatus', ...ESTIMATED];

/** The common parameters, validated as the server does (ANALYTICS.md "Errors"). */
function parseCommon(query, now) {
  const range = query.get('range');
  const fromUtc = query.get('fromUtc');
  const toUtc = query.get('toUtc');
  if (range && (fromUtc || toUtc)) throw new BadRequest("Invalid 'range': not allowed with 'fromUtc' or 'toUtc'.");
  if (Boolean(fromUtc) !== Boolean(toUtc)) throw new BadRequest("Invalid 'fromUtc': 'fromUtc' and 'toUtc' go together.");
  const params = { range: 'day', from: null, to: null };
  if (range) params.range = matchEnum('range', range, Object.keys(RANGES));
  if (fromUtc) {
    const fromMs = new Date(fromUtc).getTime();
    const toMs = new Date(toUtc).getTime();
    if (Number.isNaN(fromMs)) throw new BadRequest(`Invalid 'fromUtc': '${fromUtc}' is not a date.`);
    if (Number.isNaN(toMs)) throw new BadRequest(`Invalid 'toUtc': '${toUtc}' is not a date.`);
    if (fromMs >= toMs) throw new BadRequest("Invalid 'fromUtc': must be before 'toUtc'.");
    params.from = new Date(fromMs).toISOString();
    params.to = new Date(toMs).toISOString();
  }
  let window = windowFor(params, now);
  const bucketValue = query.get('bucketMinutes');
  if (bucketValue) {
    const bucket = Number(bucketValue);
    if (!BUCKET_MINUTES.includes(bucket)) throw invalid('bucketMinutes', bucketValue, BUCKET_MINUTES.map(String));
    const step = bucket * 60000;
    const fromMs = Math.floor(window.fromMs / step) * step;
    const toMs = Math.ceil(window.toMs / step) * step;
    const times = [];
    for (let time = fromMs; time < toMs; time += step) times.push(time);
    window = { ...window, bucketMinutes: bucket, stepMs: step, fromMs, toMs, times, openIndex: times.findIndex((time) => time <= now && now < time + step) };
  }
  if (window.times.length > 1000) throw new BadRequest("Invalid 'bucketMinutes': the window would return more than 1000 points.");
  const excludeStatus = list(query.get('excludeStatus')).map((value) => {
    const code = Number(value);
    if (!Number.isInteger(code) || code < 400 || code > 599) throw new BadRequest(`Invalid 'excludeStatus': '${value}' is not a status code from 400 to 599.`);
    return String(code);
  });
  for (const value of list(query.get('origin'))) {
    if (value.includes('@')) throw new BadRequest(`Invalid 'origin': '${value}' names a DNS instance; use the origin.`);
  }
  return {
    window,
    filters: {
      instance: list(query.get('instance')),
      listener: list(query.get('listener')).map((value) => value.toLowerCase()),
      protocol: enumList(query, 'protocol', PROTOCOLS),
      clientHttpVersion: enumList(query, 'clientHttpVersion', ['Http11', 'Http2', 'Http3']),
      endpoint: list(query.get('endpoint')),
      tcpEndpoint: list(query.get('tcpEndpoint')),
      origin: list(query.get('origin')),
      originProtocol: enumList(query, 'originProtocol', ['Http11', 'Http2', 'Http3']),
      statusClass: enumList(query, 'statusClass', STATUS_CLASSES),
      source: enumList(query, 'source', RESPONSE_SOURCES),
      closeReason: enumList(query, 'closeReason', TCP_CLOSE_REASONS),
      outcome: enumList(query, 'outcome', TCP_OUTCOMES),
      excludeStatus,
    },
  };
}

function parseTop(query, fallback) {
  const value = query.get('top');
  if (value === null || value === '') return fallback;
  const top = Number(value);
  if (!Number.isInteger(top) || top < 1 || top > 50) throw new BadRequest(`Invalid 'top': '${value}' is not an integer from 1 to 50.`);
  return top;
}

function parseGroupBy(query, route, fallback) {
  const value = query.get('groupBy') || fallback;
  return matchEnum('groupBy', value, GROUP_BY[route]);
}

function cellMatches(cell, filters) {
  if (filters.instance.length && !filters.instance.includes(cell.instance)) return false;
  if (filters.listener.length && !filters.listener.includes(cell.listener)) return false;
  if (filters.protocol.length && !filters.protocol.includes(cell.protocol)) return false;
  if (filters.clientHttpVersion.length && !filters.clientHttpVersion.includes(cell.clientHttpVersion)) return false;
  if (filters.endpoint.length && !filters.endpoint.includes(cell.endpoint)) return false;
  if (filters.tcpEndpoint.length && !filters.tcpEndpoint.includes(cell.tcpEndpoint)) return false;
  if (filters.origin.length && !filters.origin.includes(cell.origin)) return false;
  if (filters.originProtocol.length && !filters.originProtocol.includes(cell.originProtocol)) return false;
  return true;
}

function variantMatches(variant, filters, type) {
  if (filters.statusClass.length && !filters.statusClass.includes(variant.statusClass)) return false;
  // `source` matches HTTP records only; `closeReason` and `outcome` TCP records only.
  if (filters.source.length && (type !== 'Http' || !filters.source.includes(variant.source))) return false;
  if (filters.closeReason.length && (type !== 'Tcp' || !filters.closeReason.includes(variant.closeReason))) return false;
  if (filters.outcome.length && (type !== 'Tcp' || !filters.outcome.includes(variant.outcome))) return false;
  if (filters.excludeStatus.includes(variant.statusCode)) return false;
  return true;
}

/** The value of a group dimension for a record (`(none)` when the dimension does not apply). */
function groupValue(dimension, cell, variant) {
  if (dimension === 'none') return null;
  if (dimension in variant) return variant[dimension];
  return cell[dimension] ?? NONE_GROUP;
}

/** Records for one cell and bucket: count per variant, with the open bucket counted only so far. */
function cellCount(cell, bucketMs, window, now, scenario) {
  if (scenario === 'empty' || scenario === 'disabled') return 0;
  if (scenario === 'partial' && bucketMs < window.fromMs + (window.toMs - window.fromMs) / 4) return 0;
  const elapsed = bucketMs + window.stepMs > now ? Math.max(0, (now - bucketMs) / window.stepMs) : 1;
  const jitter = 0.85 + 0.3 * noise(`${cell.listener}|${cell.instance}|${bucketMs}`);
  return cell.rate * window.bucketMinutes * diurnal(bucketMs) * jitter * elapsed;
}

function variantsOf(cell, bucketMs) {
  const burst = errorBurst(cell.listener, bucketMs);
  const base = cell.type === 'Tcp' ? TCP_VARIANTS : HTTP_VARIANTS;
  return base.map((variant) => ({ ...variant, share: variant.statusClass === 'Success' ? variant.share : variant.share * burst }));
}

/** A latency summary for a protocol median, scaled by kind and a per-bucket jitter. */
function latencySummary(median, count, seed, percentiles = PERCENTILES) {
  if (!count) return null;
  const jitter = 0.85 + 0.3 * noise(seed);
  const summary = { Count: Math.round(count), P50: null, P95: null, P99: null, P999: null, Avg: null, Max: null };
  for (const pct of percentiles) {
    const key = pct === 'avg' ? 'Avg' : pct === 'max' ? 'Max' : pct.toUpperCase();
    summary[key] = Number((median * PERCENTILE_FACTOR[pct] * jitter).toPrecision(4));
  }
  return summary;
}

function kindMedian(kind, protocol) {
  const profile = PROTOCOL_PROFILE[protocol];
  if (kind === 'total') return profile.total;
  if (kind === 'ttfb') return profile.ttfb;
  if (kind === 'origin') return profile.ttfb * (profile.clientHttpVersion ? 0.82 : 0.9);
  if (kind === 'overhead') return profile.ttfb * 0.06;
  return SETUP_MEDIAN[kind];
}

/** Whether a setup kind applies to a cell (client kinds on HTTP listeners, origin kinds to HTTP origins). */
function setupApplies(kind, cell) {
  if (kind === 'tcpOriginConnect') return cell.type === 'Tcp';
  if (cell.type !== 'Http') return false;
  if (kind === 'originDns' || kind === 'originConnect' || kind === 'originTls') return cell.originProtocol !== 'Http3';
  return true;
}

/** Accumulate every matching record into groups: per group, one accumulator per bucket. */
function accumulate({ window, filters }, dimension, now, scenario, { setupKind = null } = {}) {
  const groups = new Map();
  const cells = CELLS.filter((cell) => cellMatches(cell, filters) && (!setupKind || setupApplies(setupKind, cell)));
  window.times.forEach((bucketMs, index) => {
    for (const cell of cells) {
      const base = cellCount(cell, bucketMs, window, now, scenario);
      if (!base) continue;
      const variants = setupKind ? [{ ...HTTP_VARIANTS[0], share: 1, statusClass: 'Success' }] : variantsOf(cell, bucketMs);
      for (const variant of variants) {
        if (!setupKind && !variantMatches(variant, filters, cell.type)) continue;
        const count = base * variant.share * (setupKind ? (setupKind === 'tcpOriginConnect' ? 1 : 0.08) : 1);
        if (!count) continue;
        const key = setupKind && dimension === 'tlsVersion' ? (noise(cell.listener) > 0.3 ? 'Tls13' : 'Tls12') : groupValue(dimension, cell, variant);
        let group = groups.get(key);
        if (!group) {
          group = window.times.map(() => ({ count: 0, success: 0, client: 0, server: 0, bytesIn: 0, bytesOut: 0, seconds: 0 }));
          groups.set(key, group);
        }
        const bucket = group[index];
        const profile = PROTOCOL_PROFILE[cell.protocol];
        bucket.count += count;
        if (variant.statusClass === 'Success') bucket.success += count;
        else if (variant.statusClass === 'ClientError') bucket.client += count;
        else bucket.server += count;
        if (!setupKind) {
          bucket.bytesIn += count * profile.bytesIn;
          bucket.bytesOut += count * profile.bytesOut;
          bucket.seconds += (count * profile.total) / 1000;
        }
        bucket.medians = bucket.medians || {};
        bucket.medians[cell.protocol] = (bucket.medians[cell.protocol] || 0) + count;
      }
    }
  });
  return groups;
}

/** A count-weighted median for a latency kind across the protocols in a bucket. */
function weightedMedian(bucket, kind) {
  if (!bucket.medians) return 0;
  let total = 0;
  let weighted = 0;
  for (const [protocol, count] of Object.entries(bucket.medians)) {
    total += count;
    weighted += count * kindMedian(kind, protocol);
  }
  return total ? weighted / total : 0;
}

function roundBucket(bucket) {
  const count = Math.round(bucket.count);
  const client = Math.min(count, Math.round(bucket.client));
  const server = Math.min(count - client, Math.round(bucket.server));
  return { count, success: count - client - server, client, server, bytesIn: Math.round(bucket.bytesIn), bytesOut: Math.round(bucket.bytesOut) };
}

function emptyBucket() {
  return { count: 0, success: 0, client: 0, server: 0, bytesIn: 0, bytesOut: 0, seconds: 0 };
}

function mergeBuckets(target, source) {
  for (const key of ['count', 'success', 'client', 'server', 'bytesIn', 'bytesOut', 'seconds']) target[key] += source[key];
  if (source.medians) {
    target.medians = target.medians || {};
    for (const [protocol, count] of Object.entries(source.medians)) target.medians[protocol] = (target.medians[protocol] || 0) + count;
  }
  return target;
}

function envelope(window, scenario, now) {
  return {
    FromUtc: new Date(window.fromMs).toISOString(),
    ToUtc: new Date(window.toMs).toISOString(),
    BucketSeconds: window.bucketMinutes * 60,
    BucketMinutes: window.bucketMinutes,
    Resolution: resolutionFor(window.bucketMinutes),
    Partial: scenario === 'partial',
    Instances:
      scenario === 'empty' || scenario === 'disabled'
        ? []
        : MOCK_INSTANCES.map((instanceId, index) => ({
            InstanceId: instanceId,
            LastFlushUtc: new Date(Math.floor(now / 15000) * 15000 - index * 15000).toISOString(),
            IsAlive: true,
            Version: '7.2.0',
          })),
  };
}

const PCT_FIELD = { p50: 'P50', p95: 'P95', p99: 'P99', p999: 'P999', avg: 'Avg', max: 'Max' };

/** Rank groups and fold everything past `top` into `(other)` (always last). */
function rankGroups(groups, top, rank) {
  const entries = [...groups.entries()].map(([key, buckets]) => ({ key, buckets, score: rank(buckets) }));
  entries.sort((a, b) => b.score - a.score || String(a.key).localeCompare(String(b.key)));
  if (entries.length <= top) return { kept: entries, other: null, groupCount: entries.length };
  const kept = entries.slice(0, top);
  const other = entries.slice(top).reduce(
    (merged, entry) => merged.map((bucket, index) => mergeBuckets(bucket, entry.buckets[index])),
    entries[0].buckets.map(() => emptyBucket())
  );
  return { kept, other, groupCount: entries.length };
}

// ---------------------------------------------------------------------------------------------------------
// Counters and gauges.

const COUNTER_RATE = {
  Retries: 6, Failovers: 0.8, RetryAfterHonored: 0.3, RetryBudgetExhausted: 0.1, RateLimited: 9, RateLimitStoreFallbacks: 0.05,
  CacheHits: 70, CacheMisses: 22, CacheStaleHits: 3, CacheRevalidations: 4, CacheStores: 18, CacheNotStored: 5, CacheBytesServed: 2100000, CacheKeysPurged: 0.6,
  CorsPreflights: 12, TimeoutsConnect: 0.4, TimeoutsFirstByte: 1.1, TimeoutsIdle: 0.3, TimeoutsTotal: 0.5,
  AuthFailuresApiKey: 2.4, AuthFailuresJwt: 1.2, AuthFailuresCallback: 0.2, AuthFailuresBasic: 0.3, AuthFailuresForwardAuth: 0.4, ForwardAuthSubrequests: 6.5, ManagementLogins: 0.05, ManagementLoginFailures: 0.01,
  Ejections: 0.05, EarlyReturns: 0.02, BackoffDoublings: 0.01, HealthChecks: 24, HealthCheckFailures: 0.3,
  AffinityHits: 40, AffinityMisses: 5, AffinityCookiePins: 3, AffinityPinsMovedByDrain: 0.1,
  OriginConnectionsNew: 30, OriginConnectionsReused: 1400, Http3Downgrades: 0.2, ProtocolFallbacks: 0.1,
  SharedStoreOperations: 220, SharedStoreFailures: 0.02, SharedStoreMicroseconds: 92000, ResponsesCompressed: 300, CompressionBytesSaved: 4200000, RequestsDecompressed: 4,
  HistoryWritten: 160, HistorySampledOut: 1300, HistoryDisabled: 250, HistoryDropped: 0.1, ProxyV2HeaderBytes: 980, TcpFailovers: 0.2,
  TlsHandshakes: 45, TlsHandshakeFailures: 0.6, MutualTlsFailures: 0.05, DnsAddressesAdded: 0.02, DnsAddressesRemoved: 0.02,
  DnsResolutionFailures: 0.01, LargeRequestBodies: 0.3, LargeResponseBodies: 0.8, SseEventsRelayed: 600, AcmeRenewals: 0.0007, AcmeRenewalFailures: 0.0001,
  OriginWaits: 0.05, OriginWaitTimeouts: 0.005, StaticResponses: 1.5, ResponseRuleMatches: 0.4,
};

/** Counter atoms: the distinct combinations of a counter's dimensions, with a share of its rate. */
function counterAtoms(counter) {
  const dims = COUNTER_DIMENSIONS[counter];
  const tcp = dims.includes('tcpEndpoint') && !dims.includes('endpoint');
  const source = CELLS.filter((cell) => (counter === 'ProxyV2HeaderBytes' ? cell.protocol === 'TcpProxyV2' : tcp ? cell.type === 'Tcp' : dims.length === 0 || dims.includes('tcpEndpoint') || cell.type === 'Http'));
  const total = source.reduce((sum, cell) => sum + cell.rate, 0) || 1;
  const atoms = new Map();
  for (const cell of source) {
    const atom = { instance: cell.instance };
    for (const dim of dims) atom[dim] = cell[dim];
    const key = JSON.stringify(atom);
    const entry = atoms.get(key) || { ...atom, share: 0 };
    entry.share += cell.rate / total;
    atoms.set(key, entry);
  }
  return [...atoms.values()];
}

const GAUGE_DEFINITIONS = [
  ['ConnectionsOpen', ['Listener', 'Protocol'], 'Instance', 'Level', 'Count'],
  ['ConnectionsPeak', ['Listener', 'Protocol'], 'Instance', 'Level', 'Count'],
  ['ConnectionsOpened', ['Listener', 'Protocol'], 'Instance', 'Delta', 'Count'],
  ['ConnectionsClosed', ['Listener', 'Protocol'], 'Instance', 'Delta', 'Count'],
  ['WebSocketTunnelsOpen', ['Listener', 'Endpoint'], 'Instance', 'Level', 'Count'],
  ['WebSocketTunnelsOpened', ['Listener', 'Endpoint'], 'Instance', 'Delta', 'Count'],
  ['SseStreamsOpen', ['Listener', 'Endpoint'], 'Instance', 'Level', 'Count'],
  ['OriginHealthy', ['Origin'], 'Shared', 'Level', 'Boolean'],
  ['OriginUnhealthy', ['Origin'], 'Shared', 'Level', 'Boolean'],
  ['OriginEjected', ['Origin'], 'Shared', 'Level', 'Boolean'],
  ['OriginDraining', ['Origin'], 'Shared', 'Level', 'Boolean'],
  ['OriginActiveRequests', ['Origin'], 'Instance', 'Level', 'Count'],
  ['OriginPendingRequests', ['Origin'], 'Instance', 'Level', 'Count'],
  ['OriginTcpConnections', ['Origin'], 'Instance', 'Level', 'Count'],
  ['AffinitySessions', ['Origin'], 'Instance', 'Level', 'Count'],
  ['InstanceReady', [], 'Instance', 'Level', 'Boolean'],
  ['InstanceDrained', [], 'Instance', 'Level', 'Boolean'],
  ['InstanceShuttingDown', [], 'Instance', 'Level', 'Boolean'],
  ['InstanceUptimeSeconds', [], 'Instance', 'Level', 'Seconds'],
  ['CertificateDaysToExpiry', ['Certificate'], 'Shared', 'Level', 'Days'],
  ['SharedStoreUp', [], 'Instance', 'Level', 'Boolean'],
  ['ProcessCpuPercent', [], 'Instance', 'Level', 'Percent'],
  ['ProcessWorkingSetBytes', [], 'Instance', 'Level', 'Bytes'],
  ['GcHeapBytes', [], 'Instance', 'Level', 'Bytes'],
  ['GcPauseMs', [], 'Instance', 'Delta', 'Ms'],
  ['ThreadPoolQueueLength', [], 'Instance', 'Level', 'Count'],
  ['ThreadPoolThreads', [], 'Instance', 'Level', 'Count'],
  ['GcCollections', [], 'Instance', 'Delta', 'Count'],
  ['ProcessHandles', [], 'Instance', 'Level', 'Count'],
  ['HistoryQueueDepth', [], 'Instance', 'Level', 'Count'],
  ['DatabaseBytes', [], 'Shared', 'Level', 'Bytes'],
].map(([Name, Dimensions, Scope, Kind, Unit]) => ({ Name, Dimensions, Scope, Kind, Unit }));

const GAUGE_BY_NAME = Object.fromEntries(GAUGE_DEFINITIONS.map((definition) => [definition.Name.toLowerCase(), definition]));

/** Gauge atoms: one reading source per combination of the gauge's dimensions and instance. */
function gaugeAtoms(definition) {
  const instances = definition.Scope === 'Shared' ? [MOCK_INSTANCES[0]] : MOCK_INSTANCES;
  const dims = definition.Dimensions.map((dim) => dim.charAt(0).toLowerCase() + dim.slice(1));
  if (dims.includes('certificate')) return Object.keys(MOCK_CERTIFICATES).map((certificate) => ({ instance: instances[0], certificate, share: 1 }));
  if (definition.Name.startsWith('WebSocketTunnels') || definition.Name === 'SseStreamsOpen') {
    const protocol = definition.Name.startsWith('WebSocketTunnels') ? 'WebSocket' : 'Sse';
    return instances.map((instance) => ({ instance, listener: 'web-tls', endpoint: protocol === 'WebSocket' ? 'chat-ws' : 'events-stream', share: 1 }));
  }
  const atoms = new Map();
  for (const cell of CELLS.filter((entry) => instances.includes(entry.instance))) {
    const atom = { instance: cell.instance };
    for (const dim of dims) atom[dim] = cell[dim];
    if (dims.includes('origin') && definition.Name === 'OriginTcpConnections' && cell.type !== 'Tcp') continue;
    const key = JSON.stringify(atom);
    const entry = atoms.get(key) || { ...atom, share: 0 };
    entry.share += cell.rate;
    atoms.set(key, entry);
  }
  const total = [...atoms.values()].reduce((sum, atom) => sum + atom.share, 0) || 1;
  return [...atoms.values()].map((atom) => ({ ...atom, share: dims.length ? atom.share / total : 1 }));
}

/** One reading of a gauge atom at a time. */
function gaugeReading(definition, atom, ms, now) {
  const wave = diurnal(ms) * (0.9 + 0.2 * noise(`${definition.Name}|${JSON.stringify(atom)}|${ms}`));
  const drainStart = now - 20 * 60000;
  const unhealthy = atom.origin === UNHEALTHY_ORIGIN && Math.floor(ms / 3600000) % 9 === 4;
  const draining = atom.origin === DRAINING_ORIGIN && ms >= drainStart;
  switch (definition.Name) {
    case 'ConnectionsOpen':
      return Math.round(900 * atom.share * wave);
    case 'ConnectionsPeak':
      return Math.round(1100 * atom.share * wave);
    case 'ConnectionsOpened':
    case 'ConnectionsClosed':
      return Math.round(120 * atom.share * wave);
    case 'WebSocketTunnelsOpen':
      return Math.round(30 * wave);
    case 'WebSocketTunnelsOpened':
      return Math.round(9 * wave);
    case 'SseStreamsOpen':
      return Math.round(12 * wave);
    case 'OriginHealthy':
      return !unhealthy && !draining ? 1 : 0;
    case 'OriginUnhealthy':
      return unhealthy && !draining ? 1 : 0;
    case 'OriginEjected':
      return 0;
    case 'OriginDraining':
      return draining ? 1 : 0;
    case 'OriginActiveRequests':
      return Math.round(60 * atom.share * wave);
    case 'OriginPendingRequests':
      return Math.round(4 * atom.share * wave * noise(`${atom.origin}|${ms}|p`));
    case 'OriginTcpConnections':
      return Math.round(470 * atom.share * wave);
    case 'AffinitySessions':
      return Math.round(240 * atom.share * wave);
    case 'InstanceReady':
      return 1;
    case 'InstanceDrained':
    case 'InstanceShuttingDown':
      return 0;
    case 'InstanceUptimeSeconds':
      return Math.max(0, Math.round((ms - (now - 3 * 86400000)) / 1000));
    case 'CertificateDaysToExpiry':
      return Math.max(0, Math.round(MOCK_CERTIFICATES[atom.certificate] - (now - ms) / 86400000));
    case 'SharedStoreUp':
      return 1;
    case 'ProcessCpuPercent':
      return Number((14 * wave).toFixed(1));
    case 'ProcessWorkingSetBytes':
      return Math.round(310 * 1048576 * (0.95 + 0.1 * noise(`${atom.instance}|${ms}`)));
    case 'GcHeapBytes':
      return Math.round(118 * 1048576 * wave);
    case 'GcPauseMs':
      return Number((3 * wave).toFixed(1));
    case 'ThreadPoolQueueLength':
      return Math.round(2 * wave * noise(`${atom.instance}|${ms}|q`));
    case 'ThreadPoolThreads':
      return Math.round(18 + 6 * wave);
    case 'GcCollections':
      return Math.round(4 * wave);
    case 'ProcessHandles':
      return Math.round(820 + 40 * wave);
    case 'HistoryQueueDepth':
      return Math.round(6 * wave);
    case 'DatabaseBytes':
      // The database grows about 30 MB a day toward its steady state; a sample is the last measured size.
      return Math.round(MOCK_STORAGE_BYTES - ((now - ms) / 86400000) * MOCK_STORAGE_GROWTH);
    default:
      return 0;
  }
}

// ---------------------------------------------------------------------------------------------------------
// Routes.

function series(query, now, scenario) {
  const common = parseCommon(query, now);
  const metric = matchEnum('metric', query.get('metric') || 'requests', ['requests', 'errors', 'bytesIn', 'bytesOut', 'latency', 'concurrency', 'counter']);
  const latency = matchEnum('latency', query.get('latency') || 'total', LATENCY_KINDS);
  const percentiles = list(query.get('percentiles') || 'p50,p95,p99,p999,avg').map((value) => matchEnum('percentiles', value, PERCENTILES));
  const counterName = query.get('counter');
  if (metric === 'counter' && !counterName) throw new BadRequest("Invalid 'counter': required with metric=counter.");
  if (metric !== 'counter' && counterName) throw new BadRequest("Invalid 'counter': only with metric=counter.");
  const groupBy = parseGroupBy(query, 'series', 'none');
  const top = parseTop(query, 8);
  if (groupBy === 'tlsVersion' && !(metric === 'latency' && latency === 'clientTls')) throw new BadRequest("Invalid 'groupBy': 'tlsVersion' needs latency=clientTls.");
  const { window, filters } = common;

  if (metric === 'counter') return counterSeries(common, counterName, groupBy, top, now, scenario);

  const setupKind = metric === 'latency' && SETUP_MEDIAN[latency] ? latency : null;
  if (setupKind) {
    const allowed = SETUP_DIMENSIONS[setupKind];
    for (const [name, values] of Object.entries(filters)) {
      if (values.length && !allowed.includes(name)) throw new BadRequest(`Invalid '${name}': latency=${setupKind} has no ${name} dimension.`);
    }
    if (groupBy !== 'none' && !allowed.includes(groupBy)) throw new BadRequest(`Invalid 'groupBy': latency=${setupKind} has no ${groupBy} dimension.`);
  }
  const groups = accumulate(common, groupBy, now, scenario, { setupKind });
  const rankField = metric === 'errors' ? (b) => b.client + b.server : metric === 'bytesIn' ? (b) => b.bytesIn : metric === 'bytesOut' ? (b) => b.bytesOut : (b) => b.count;
  const { kept, other, groupCount } = rankGroups(groups, top, (buckets) => buckets.reduce((sum, bucket) => sum + rankField(bucket), 0));

  const elapsedSeconds = (bucketMs) => Math.max(1, Math.min(window.stepMs, now - bucketMs) / 1000);
  const latencyOf = (bucket, seed) => (metric === 'latency' ? latencySummary(weightedMedian(bucket, latency), setupKind ? bucket.count : Math.round(bucket.count), seed, percentiles) : null);
  const pointsOf = (buckets, name) =>
    window.times.map((bucketMs, index) => {
      const bucket = buckets ? buckets[index] : emptyBucket();
      const rounded = roundBucket(bucket);
      const seconds = elapsedSeconds(bucketMs);
      const counts = setupKind ? { count: 0, success: 0, client: 0, server: 0 } : rounded;
      return {
        BucketStartUtc: new Date(bucketMs).toISOString(),
        Open: index === window.openIndex,
        Count: counts.count,
        SuccessCount: counts.success,
        ClientErrorCount: counts.client,
        ServerErrorCount: counts.server,
        ErrorRate: counts.count ? Number(((counts.client + counts.server) / counts.count).toFixed(5)) : 0,
        RequestsPerSecond: Number((counts.count / seconds).toFixed(2)),
        BytesIn: setupKind ? 0 : rounded.bytesIn,
        BytesOut: setupKind ? 0 : rounded.bytesOut,
        BytesInPerSecond: setupKind ? 0 : Number((rounded.bytesIn / seconds).toFixed(2)),
        BytesOutPerSecond: setupKind ? 0 : Number((rounded.bytesOut / seconds).toFixed(2)),
        Latency: latencyOf(bucket, `${name}|${bucketMs}|${latency}`),
        PeakConcurrent: metric === 'concurrency' ? Math.round((bucket.seconds / seconds) * 1.6 + (bucket.count ? 1 : 0)) : null,
        AverageConcurrent: metric === 'concurrency' ? Number((bucket.seconds / (window.stepMs / 1000)).toFixed(2)) : null,
        CounterValue: null,
        CounterPerSecond: null,
      };
    });

  const seriesList = kept.map(({ key, buckets }) => ({
    Name: groupBy === 'none' ? 'All' : key,
    Dimension: groupBy === 'none' ? null : groupBy.charAt(0).toUpperCase() + groupBy.slice(1),
    Value: groupBy === 'none' ? null : key,
    Other: false,
    SetupMeasured: !(setupKind && ['originDns', 'originConnect', 'originTls'].includes(setupKind)),
    Points: pointsOf(buckets, key),
  }));
  if (other) {
    seriesList.push({
      Name: OTHER_GROUP,
      Dimension: groupBy.charAt(0).toUpperCase() + groupBy.slice(1),
      Value: null,
      Other: true,
      SetupMeasured: true,
      Points: pointsOf(other, OTHER_GROUP),
    });
  }
  if (!seriesList.length && groupBy === 'none') {
    seriesList.push({ Name: 'All', Dimension: null, Value: null, Other: false, SetupMeasured: true, Points: pointsOf(null, 'All') });
  }

  // Totals over every group.
  const all = window.times.map(() => emptyBucket());
  for (const buckets of groups.values()) buckets.forEach((bucket, index) => mergeBuckets(all[index], bucket));
  const whole = all.reduce((merged, bucket) => mergeBuckets(merged, bucket), emptyBucket());
  const totalRounded = roundBucket(whole);
  const totalCounts = setupKind ? { count: 0, success: 0, client: 0, server: 0 } : totalRounded;
  const rates = all.map((bucket, index) => roundBucket(bucket).count / elapsedSeconds(window.times[index]));
  let peakIndex = -1;
  rates.forEach((rate, index) => {
    if (rate > 0 && (peakIndex < 0 || rate > rates[peakIndex])) peakIndex = index;
  });
  const windowSeconds = (Math.min(now, window.toMs) - window.fromMs) / 1000;
  return {
    ...envelope(window, scenario, now),
    Metric: metric.charAt(0).toUpperCase() + metric.slice(1),
    Latency: metric === 'latency' ? latency.charAt(0).toUpperCase() + latency.slice(1) : null,
    Percentiles: metric === 'latency' ? percentiles.map((value) => PCT_FIELD[value]) : null,
    Counter: null,
    GroupBy: groupBy.charAt(0).toUpperCase() + groupBy.slice(1),
    Top: top,
    GroupCount: groupBy === 'none' ? 1 : groupCount,
    Totals: {
      Count: totalCounts.count,
      SuccessCount: totalCounts.success,
      ClientErrorCount: totalCounts.client,
      ServerErrorCount: totalCounts.server,
      ErrorRate: totalCounts.count ? Number(((totalCounts.client + totalCounts.server) / totalCounts.count).toFixed(5)) : 0,
      PeakRequestsPerSecond: peakIndex >= 0 && !setupKind ? Number(rates[peakIndex].toFixed(2)) : null,
      PeakBucketStartUtc: peakIndex >= 0 && !setupKind ? new Date(window.times[peakIndex]).toISOString() : null,
      BytesIn: setupKind ? 0 : totalRounded.bytesIn,
      BytesOut: setupKind ? 0 : totalRounded.bytesOut,
      Latency: metric === 'latency' ? latencySummary(weightedMedian(whole, latency), Math.round(whole.count), `totals|${latency}`, percentiles) : null,
      PeakConcurrent: metric === 'concurrency' ? Math.max(0, ...all.map((bucket, index) => Math.round((bucket.seconds / elapsedSeconds(window.times[index])) * 1.6))) : null,
      AverageConcurrent: metric === 'concurrency' ? Number((windowSeconds > 0 ? whole.seconds / windowSeconds : 0).toFixed(2)) : null,
      CounterValue: null,
    },
    Series: seriesList,
  };
}

function counterSeries({ window, filters }, counterName, groupBy, top, now, scenario) {
  const counter = Object.keys(COUNTER_DIMENSIONS).find((name) => name.toLowerCase() === counterName.toLowerCase());
  if (!counter) throw invalid('counter', counterName, Object.keys(COUNTER_DIMENSIONS));
  const dims = ['instance', ...COUNTER_DIMENSIONS[counter]];
  for (const [name, values] of Object.entries(filters)) {
    if (values.length && !dims.includes(name)) throw new BadRequest(`Invalid '${name}': counter ${counter} has no ${name} dimension.`);
  }
  if (groupBy !== 'none' && !dims.includes(groupBy)) throw new BadRequest(`Invalid 'groupBy': counter ${counter} has no ${groupBy} dimension.`);
  const atoms = counterAtoms(counter).filter((atom) => dims.every((dim) => !filters[dim]?.length || filters[dim].includes(atom[dim])));
  const groups = new Map();
  for (const atom of atoms) {
    const key = groupBy === 'none' ? null : atom[groupBy] ?? NONE_GROUP;
    const values = groups.get(key) || window.times.map(() => 0);
    window.times.forEach((bucketMs, index) => {
      if (scenario === 'empty' || scenario === 'disabled') return;
      if (scenario === 'partial' && bucketMs < window.fromMs + (window.toMs - window.fromMs) / 4) return;
      const elapsed = bucketMs + window.stepMs > now ? Math.max(0, (now - bucketMs) / window.stepMs) : 1;
      const expected = COUNTER_RATE[counter] * atom.share * window.bucketMinutes * diurnal(bucketMs) * elapsed;
      values[index] += expected * (0.6 + 0.8 * noise(`${counter}|${JSON.stringify(atom)}|${bucketMs}`));
    });
    groups.set(key, values);
  }
  const entries = [...groups.entries()]
    .map(([key, values]) => ({ key, values: values.map((value) => Math.floor(value + 0.5)) }))
    .sort((a, b) => b.values.reduce((s, v) => s + v, 0) - a.values.reduce((s, v) => s + v, 0));
  const kept = entries.slice(0, top);
  const rest = entries.slice(top);
  if (rest.length) kept.push({ key: OTHER_GROUP, other: true, values: window.times.map((_, index) => rest.reduce((sum, entry) => sum + entry.values[index], 0)) });
  if (!kept.length) kept.push({ key: null, values: window.times.map(() => 0) });
  const dimension = groupBy === 'none' ? null : groupBy.charAt(0).toUpperCase() + groupBy.slice(1);
  const total = kept.reduce((sum, entry) => sum + entry.values.reduce((s, v) => s + v, 0), 0);
  const point = (bucketMs, index, value) => ({
    BucketStartUtc: new Date(bucketMs).toISOString(),
    Open: index === window.openIndex,
    Count: 0,
    SuccessCount: 0,
    ClientErrorCount: 0,
    ServerErrorCount: 0,
    ErrorRate: 0,
    RequestsPerSecond: 0,
    BytesIn: 0,
    BytesOut: 0,
    BytesInPerSecond: 0,
    BytesOutPerSecond: 0,
    Latency: null,
    PeakConcurrent: null,
    AverageConcurrent: null,
    CounterValue: value,
    CounterPerSecond: Number((value / Math.max(1, Math.min(window.stepMs, now - bucketMs) / 1000)).toFixed(3)),
  });
  return {
    ...envelope(window, scenario, now),
    Metric: 'Counter',
    Latency: null,
    Percentiles: null,
    Counter: counter,
    GroupBy: dimension ?? 'None',
    Top: top,
    GroupCount: groupBy === 'none' ? 1 : entries.length,
    Totals: {
      Count: 0, SuccessCount: 0, ClientErrorCount: 0, ServerErrorCount: 0, ErrorRate: 0,
      PeakRequestsPerSecond: null, PeakBucketStartUtc: null, BytesIn: 0, BytesOut: 0, Latency: null,
      PeakConcurrent: null, AverageConcurrent: null, CounterValue: total,
    },
    Series: kept.map((entry) => ({
      Name: groupBy === 'none' ? 'All' : entry.key,
      Dimension: dimension,
      Value: entry.other || groupBy === 'none' ? null : entry.key,
      Other: Boolean(entry.other),
      SetupMeasured: true,
      Points: window.times.map((bucketMs, index) => point(bucketMs, index, entry.values[index])),
    })),
  };
}

const SKETCH_VALUES = {
  grpcStatus: { OK: 0.962, NOT_FOUND: 0.014, INVALID_ARGUMENT: 0.009, UNAVAILABLE: 0.007, DEADLINE_EXCEEDED: 0.005, PERMISSION_DENIED: 0.003 },
  host: { 'shop.example.com': 0.58, 'api.example.com': 0.31, 'grpc.internal.example.com': 0.09, localhost: 0.02 },
  clientIp: { '203.0.113.7': 0.21, '198.51.100.23': 0.14, '192.0.2.10': 0.09, '203.0.113.88': 0.06, '198.51.100.4': 0.04 },
  userAgent: { okhttp: 0.31, 'Mozilla': 0.27, 'grpc-go': 0.16, curl: 0.06, 'python-requests': 0.05 },
  credential: { 'storefront-web': 0.44, 'mobile-app': 0.29, 'partner-acme': 0.11, 'ci-deploy': 0.02 },
  cipherSuite: { TLS_AES_128_GCM_SHA256: 0.61, TLS_AES_256_GCM_SHA384: 0.27, TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256: 0.12 },
};

function breakdown(query, now, scenario) {
  const common = parseCommon(query, now);
  const groupBy = parseGroupBy(query, 'breakdown', 'endpoint');
  const orderBy = matchEnum('orderBy', query.get('orderBy') || 'count', ['count', 'errors', 'errorRate', 'bytes', 'bytesIn', 'bytesOut', 'p50', 'p95', 'p99', 'p999', 'avg', 'max', 'value']);
  const latency = matchEnum('latency', query.get('latency') || 'total', LATENCY_KINDS);
  const top = parseTop(query, 20);
  const setupKind = SETUP_MEDIAN[latency] ? latency : null;
  if ((groupBy === 'tlsVersion' || groupBy === 'cipherSuite') && latency !== 'clientTls') throw new BadRequest(`Invalid 'groupBy': '${groupBy}' needs latency=clientTls.`);
  const applicable = !(['clientIp', 'userAgent', 'credential'].includes(groupBy) && scenario === 'noClients');
  const sketch = COUNT_ONLY.includes(groupBy) || groupBy === 'cipherSuite';

  let rows;
  let totalCount;
  if (sketch) {
    const groups = accumulate(common, 'none', now, scenario, { setupKind: groupBy === 'cipherSuite' ? 'clientTls' : null });
    const whole = [...groups.values()].flat().reduce((merged, bucket) => mergeBuckets(merged, bucket), emptyBucket());
    const base = groupBy === 'grpcStatus' ? whole.count * ((common.filters.protocol.length === 0 || common.filters.protocol.includes('Grpc')) ? 0.16 : 0) : whole.count;
    totalCount = Math.round(whole.count);
    rows = Object.entries(SKETCH_VALUES[groupBy]).map(([value, share]) => {
      const count = Math.round(base * share);
      const errors = value === 'OK' ? 0 : Math.round(count * (groupBy === 'grpcStatus' ? 1 : 0.03));
      return { value, buckets: null, count, success: count - errors, client: Math.round(errors * 0.7), server: errors - Math.round(errors * 0.7), bytesIn: 0, bytesOut: 0, medians: groupBy === 'cipherSuite' ? whole.medians : null };
    });
    if (groupBy !== 'grpcStatus' && groupBy !== 'cipherSuite') {
      const named = rows.reduce((sum, row) => sum + row.count, 0);
      rows.push({ value: OTHER_GROUP, other: true, count: Math.max(0, totalCount - named), success: Math.max(0, totalCount - named), client: 0, server: 0, bytesIn: 0, bytesOut: 0 });
    }
  } else {
    const groups = accumulate(common, groupBy, now, scenario, { setupKind });
    rows = [...groups.entries()].map(([value, buckets]) => {
      const whole = buckets.reduce((merged, bucket) => mergeBuckets(merged, bucket), emptyBucket());
      return { value, ...roundBucket(whole), medians: whole.medians };
    });
    totalCount = rows.reduce((sum, row) => sum + row.count, 0);
  }
  if (!applicable) rows = [];

  const summary = (row, kind) => (row.medians && row.count ? latencySummary(weightedMedian(row, kind), row.count, `${row.value}|${kind}`) : null);
  const shaped = rows
    .filter((row) => row.count > 0 || row.other)
    .map((row) => {
      const latencyValue = sketch && groupBy !== 'cipherSuite' ? null : summary(row, latency);
      const requestKinds = !setupKind && !sketch;
      return {
        Value: row.other ? null : row.value,
        Other: Boolean(row.other),
        Count: row.count,
        SharePercent: totalCount ? Number(((row.count / totalCount) * 100).toFixed(2)) : 0,
        SuccessCount: setupKind ? 0 : row.success,
        ClientErrorCount: setupKind ? 0 : row.client,
        ServerErrorCount: setupKind ? 0 : row.server,
        ErrorRate: !setupKind && row.count ? Number(((row.client + row.server) / row.count).toFixed(5)) : 0,
        BytesIn: row.bytesIn,
        BytesOut: row.bytesOut,
        RequestBytesAvg: row.count ? Number((row.bytesIn / row.count).toFixed(1)) : 0,
        RequestBytesP95: row.count ? 2 ** Math.ceil(Math.log2(Math.max(1, (row.bytesIn / row.count) * 3))) : 0,
        ResponseBytesAvg: row.count ? Number((row.bytesOut / row.count).toFixed(1)) : 0,
        ResponseBytesP95: row.count ? 2 ** Math.ceil(Math.log2(Math.max(1, (row.bytesOut / row.count) * 3))) : 0,
        Total: requestKinds ? summary(row, 'total') : null,
        Ttfb: requestKinds ? summary(row, 'ttfb') : null,
        Origin: requestKinds ? summary(row, 'origin') : null,
        Latency: latencyValue,
        SetupMeasured: !(setupKind && ['originDns', 'originConnect', 'originTls'].includes(setupKind)),
      };
    });
  const order = {
    count: (row) => row.Count,
    errors: (row) => row.ClientErrorCount + row.ServerErrorCount,
    errorRate: (row) => row.ErrorRate,
    bytes: (row) => row.BytesIn + row.BytesOut,
    bytesIn: (row) => row.BytesIn,
    bytesOut: (row) => row.BytesOut,
  }[orderBy] ?? ((row) => row.Latency?.[PCT_FIELD[orderBy]] ?? -1);
  const others = shaped.filter((row) => row.Other);
  let named = shaped.filter((row) => !row.Other);
  if (orderBy === 'value') named.sort((a, b) => String(a.Value).localeCompare(String(b.Value)));
  else named.sort((a, b) => order(b) - order(a) || String(a.Value).localeCompare(String(b.Value)));
  const groupCount = named.length + others.length;
  if (named.length > top) {
    const rest = named.slice(top);
    named = named.slice(0, top);
    const count = rest.reduce((sum, row) => sum + row.Count, 0) + others.reduce((sum, row) => sum + row.Count, 0);
    others.splice(0, others.length, {
      ...rest[0],
      Value: null,
      Other: true,
      Count: count,
      SharePercent: totalCount ? Number(((count / totalCount) * 100).toFixed(2)) : 0,
      SuccessCount: rest.reduce((sum, row) => sum + row.SuccessCount, 0),
      ClientErrorCount: rest.reduce((sum, row) => sum + row.ClientErrorCount, 0),
      ServerErrorCount: rest.reduce((sum, row) => sum + row.ServerErrorCount, 0),
      BytesIn: rest.reduce((sum, row) => sum + row.BytesIn, 0),
      BytesOut: rest.reduce((sum, row) => sum + row.BytesOut, 0),
    });
  }
  return {
    ...envelope(common.window, scenario, now),
    GroupBy: groupBy.charAt(0).toUpperCase() + groupBy.slice(1),
    OrderBy: orderBy.charAt(0).toUpperCase() + orderBy.slice(1),
    Latency: latency.charAt(0).toUpperCase() + latency.slice(1),
    Top: top,
    Applicable: applicable,
    Estimated: ESTIMATED.includes(groupBy),
    TotalCount: totalCount,
    GroupCount: groupCount,
    Rows: [...named, ...others],
  };
}

function histogram(query, now, scenario) {
  if (query.get('groupBy')) throw new BadRequest("Invalid 'groupBy': the histogram route takes no groupBy.");
  const common = parseCommon(query, now);
  const measure = matchEnum('measure', query.get('measure') || 'total', [...LATENCY_KINDS, 'requestBytes', 'responseBytes']);
  const sizes = measure === 'requestBytes' || measure === 'responseBytes';
  const setupKind = SETUP_MEDIAN[measure] ? measure : null;
  const groups = accumulate(common, 'none', now, scenario, { setupKind });
  const whole = [...groups.values()].flat().reduce((merged, bucket) => mergeBuckets(merged, bucket), emptyBucket());
  const count = Math.round(whole.count);
  const median = sizes ? Math.max(1, (measure === 'requestBytes' ? whole.bytesIn : whole.bytesOut) / Math.max(1, whole.count)) / 1.6 : weightedMedian(whole, measure);
  const bins = [];
  if (count) {
    // A log-normal shape around the median, in log-linear steps of 2^(1/4).
    const sigma = 0.9;
    const step = 2 ** 0.25;
    let lower = median / 16;
    const weights = [];
    for (let index = 0; index < 48; index += 1) {
      const upper = lower * step;
      const center = Math.log(Math.sqrt(lower * upper) / median) / sigma;
      weights.push({ lower, upper, weight: Math.exp(-0.5 * center * center) });
      lower = upper;
    }
    const sum = weights.reduce((total, bin) => total + bin.weight, 0);
    for (const bin of weights) {
      const binCount = Math.round((bin.weight / sum) * count);
      if (binCount > 0) bins.push({ LowerBound: Number(bin.lower.toPrecision(4)), UpperBound: Number(bin.upper.toPrecision(4)), Count: binCount });
    }
  }
  return {
    ...envelope(common.window, scenario, now),
    Measure: measure.charAt(0).toUpperCase() + measure.slice(1),
    Unit: sizes ? 'Bytes' : 'Ms',
    Count: bins.reduce((total, bin) => total + bin.Count, 0),
    Summary: !sizes && count ? latencySummary(median, count, `hist|${measure}`) : null,
    SetupMeasured: !(setupKind && ['originDns', 'originConnect', 'originTls'].includes(setupKind)),
    Bins: bins,
  };
}

function gauges(query, now, scenario) {
  for (const name of ['tcpEndpoint', 'statusClass', 'source', 'closeReason', 'outcome', 'excludeStatus', 'clientHttpVersion', 'originProtocol']) {
    if (query.get(name)) throw new BadRequest(`Invalid '${name}': the gauges route does not take this filter.`);
  }
  const common = parseCommon(query, now);
  const names = list(query.get('metric'));
  if (!names.length) throw new BadRequest("Invalid 'metric': at least one gauge name is required.");
  if (names.length > 10) throw new BadRequest("Invalid 'metric': at most 10 gauges.");
  const definitions = names.map((name) => GAUGE_BY_NAME[name.toLowerCase()] || (() => { throw invalid('metric', name, GAUGE_DEFINITIONS.map((d) => d.Name)); })());
  const groupBy = parseGroupBy(query, 'gauges', 'none');
  const top = parseTop(query, 10);
  const dimOf = (definition) => definition.Dimensions.map((dim) => dim.charAt(0).toLowerCase() + dim.slice(1));
  if (groupBy !== 'none' && groupBy !== 'instance' && !definitions.some((definition) => dimOf(definition).includes(groupBy))) {
    throw new BadRequest(`Invalid 'groupBy': none of the gauges has a ${groupBy} dimension.`);
  }
  const filters = { ...common.filters, certificate: list(query.get('certificate')) };
  const { window } = common;
  const seriesList = [];
  let groupCount = 0;
  for (const definition of definitions) {
    const dims = ['instance', ...dimOf(definition)];
    const atoms = gaugeAtoms(definition).filter((atom) => dims.every((dim) => !filters[dim]?.length || filters[dim].includes(atom[dim])));
    const effectiveGroup = groupBy !== 'none' && dims.includes(groupBy) ? groupBy : 'none';
    const groups = new Map();
    for (const atom of atoms) {
      const key = effectiveGroup === 'none' ? null : atom[effectiveGroup];
      groups.set(key, [...(groups.get(key) || []), atom]);
    }
    const averaged = definition.Unit === 'Percent' || definition.Unit === 'Boolean';
    const built = [...groups.entries()].map(([key, groupAtoms]) => {
      const points = window.times.map((bucketMs, index) => {
        const open = index === window.openIndex;
        const gap = scenario === 'empty' || scenario === 'disabled' || (scenario === 'partial' && bucketMs < window.fromMs + (window.toMs - window.fromMs) / 4) || noise(`${definition.Name}|${bucketMs}|gap`) < 0.012;
        const samples = gap ? 0 : open ? Math.max(0, Math.floor((now - bucketMs) / 60000)) : window.bucketMinutes;
        if (!samples) return { BucketStartUtc: new Date(bucketMs).toISOString(), Open: open, Last: null, Min: null, Max: null, Average: null, Sum: null, SampleCount: 0 };
        const readings = [];
        const sampleCount = Math.min(samples, 6);
        for (let sample = 0; sample < sampleCount; sample += 1) {
          const at = bucketMs + ((sample + 0.5) / sampleCount) * Math.min(window.stepMs, Math.max(60000, now - bucketMs));
          const values = groupAtoms.map((atom) => gaugeReading(definition, atom, at, now));
          const combined = values.reduce((sum, value) => sum + value, 0);
          readings.push(averaged && values.length ? combined / values.length : combined);
        }
        const average = readings.reduce((sum, value) => sum + value, 0) / readings.length;
        const scale = samples / readings.length;
        return {
          BucketStartUtc: new Date(bucketMs).toISOString(),
          Open: open,
          Last: readings[readings.length - 1],
          Min: Math.min(...readings),
          Max: Math.max(...readings),
          Average: Number(average.toFixed(3)),
          Sum: Number((readings.reduce((sum, value) => sum + value, 0) * scale).toFixed(3)),
          SampleCount: samples,
        };
      });
      const peak = Math.max(0, ...points.map((point) => point.Average ?? 0));
      return { key, peak, points };
    });
    built.sort((a, b) => b.peak - a.peak);
    groupCount += built.length;
    for (const entry of built.slice(0, top)) {
      seriesList.push({
        Gauge: definition.Name,
        Dimension: effectiveGroup === 'none' ? null : effectiveGroup.charAt(0).toUpperCase() + effectiveGroup.slice(1),
        Value: entry.key,
        Scope: definition.Scope,
        Kind: definition.Kind,
        Unit: definition.Unit,
        Points: entry.points,
      });
    }
  }
  return {
    ...envelope(window, scenario, now),
    GroupBy: groupBy.charAt(0).toUpperCase() + groupBy.slice(1),
    Top: top,
    GroupCount: groupCount,
    Series: seriesList,
  };
}

function catalog(query, now, scenario) {
  for (const [name] of query.entries()) {
    if (!['range', 'fromUtc', 'toUtc', 'bucketMinutes'].includes(name)) throw new BadRequest(`Invalid '${name}': the catalog takes range, fromUtc, toUtc, and bucketMinutes only.`);
  }
  const common = parseCommon(query, now);
  const counts = (dimension) => {
    const groups = accumulate(common, dimension, now, scenario);
    return [...groups.entries()]
      .filter(([key]) => key !== NONE_GROUP)
      .map(([key, buckets]) => ({ Value: key, Count: Math.round(buckets.reduce((sum, bucket) => sum + bucket.count, 0)) }))
      .sort((a, b) => b.Count - a.Count);
  };
  const withConfigured = (seen, configured) => {
    const names = new Set(seen.map((entry) => entry.Value));
    return [...seen, ...configured.filter((value) => !names.has(value)).map((value) => ({ Value: value, Count: 0 }))];
  };
  const listenerCounts = withConfigured(counts('listener'), MOCK_LISTENERS.map((listener) => listener.id)).map((entry) => {
    const listener = MOCK_LISTENERS.find((candidate) => candidate.id === entry.Value);
    return { Value: entry.Value, Type: listener?.type ?? 'Http', Count: entry.Count, MaxConnections: listener?.maxConnections ?? null };
  });
  const endpoints = withConfigured(counts('endpoint'), [...new Set(MOCK_LISTENERS.flatMap((l) => Object.keys(l.endpoints ?? {})))]);
  const tcpEndpoints = withConfigured(counts('tcpEndpoint'), [...new Set(MOCK_LISTENERS.flatMap((l) => Object.keys(l.tcpEndpoints ?? {})))]);
  const origins = withConfigured(counts('origin'), MOCK_ORIGINS);
  const enabled = scenario !== 'disabled';
  const tiers = BUCKET_MINUTES.map((bucket) => ({
    Resolution: resolutionFor(bucket),
    BucketMinutes: bucket,
    BucketSeconds: bucket * 60,
    RetentionHours: { 1: 26, 15: 192, 60: 840, 360: 2160 }[bucket],
    OldestBucketUtc: scenario === 'empty' || scenario === 'disabled' ? null : new Date(now - Math.min(bucket * 60000 * 90, { 1: 26, 15: 192, 60: 840, 360: 2160 }[bucket] * 3600000)).toISOString(),
  }));
  return {
    ...envelope(common.window, scenario, now),
    Enable: enabled,
    CaptureClients: true,
    InstanceId: MOCK_INSTANCES[0],
    GrafanaUrl: 'http://localhost:3001',
    Protocols: PROTOCOLS,
    Listeners: listenerCounts,
    ListenerCount: listenerCounts.length,
    Endpoints: endpoints,
    EndpointCount: endpoints.length,
    TcpEndpoints: tcpEndpoints,
    TcpEndpointCount: tcpEndpoints.length,
    Origins: origins,
    OriginCount: origins.length,
    Tiers: tiers,
    StoredBytes: scenario === 'empty' || scenario === 'disabled' ? 0 : 23592960,
    SeriesCount: scenario === 'empty' || scenario === 'disabled' ? 0 : CELLS.length * 6,
    OverflowedSeries: 0,
    Gauges: GAUGE_DEFINITIONS,
    Counters: Object.entries(COUNTER_DIMENSIONS).map(([Name, dims]) => ({ Name, Dimensions: dims.map((dim) => dim.charAt(0).toUpperCase() + dim.slice(1)) })),
    Settings: { Enable: enabled, InstanceId: null, FlushIntervalSeconds: 15, SampleIntervalSeconds: 60, CaptureClients: true, LargeBodyThresholdBytes: 104857600 },
  };
}

// ---------------------------------------------------------------------------------------------------------
// GET /analytics/storage (AN-70): one SQLite database five days into its retention, with the figures computed the
// way ANALYTICS.md describes them, so the groups, tiers, projection, and tips agree with each other.

const STORAGE_TIERS = [
  { minutes: 1, resolution: 'Minute', retentionHours: 26 },
  { minutes: 15, resolution: 'QuarterHour', retentionHours: 192 },
  { minutes: 60, resolution: 'Hour', retentionHours: 840 },
  { minutes: 360, resolution: 'SixHour', retentionHours: 2160 },
];
const STORAGE_AGE_HOURS = 5 * 24;

// Bucketed groups: rows per bucket and bytes per row in each tier (finest first).
const STORAGE_BUCKETED = [
  { group: 'AnalyticsRollups', table: 'analytics_rollups', perBucket: [48, 60, 70, 80], bytesPerRow: [550, 1000, 1250, 1500] },
  { group: 'SetupRollups', table: 'analytics_setup_rollups', perBucket: [10, 12, 12, 12], bytesPerRow: [300, 320, 330, 340] },
  { group: 'Counters', table: 'analytics_counters', perBucket: [24, 30, 32, 34], bytesPerRow: [140, 140, 140, 140] },
  { group: 'DimensionCounts', table: 'analytics_dimension_counts', perBucket: [160, 200, 220, 240], bytesPerRow: [150, 150, 150, 150], clientShare: 0.85 },
  { group: 'Samples', table: 'analytics_samples', perBucket: [40, 40, 40, 40], bytesPerRow: [150, 150, 150, 150] },
];

// Day-based groups: rows per day, bytes per row, retention in days, and a row cap.
const STORAGE_DAILY = [
  { group: 'SlowRequests', category: 'Analytics', table: 'analytics_slow_requests', perDay: 900, bytesPerRow: 405, retentionDays: 7, maxRows: null },
  { group: 'RequestHistory', category: 'History', table: 'request_history', perDay: 18000, bytesPerRow: 525, retentionDays: 7, maxRows: 100000, errorShare: 0.08 },
  { group: 'TcpSessionHistory', category: 'History', table: 'tcp_session_history', perDay: 2400, bytesPerRow: 260, retentionDays: 7, maxRows: null },
  { group: 'ManagementHistory', category: 'History', table: 'management_history', perDay: 300, bytesPerRow: 410, retentionDays: 30, maxRows: null },
];

const STORAGE_OTHER_TABLES = [
  'acme_records', 'analytics_instances', 'api_endpoints', 'blocked_headers', 'credentials', 'endpoint_origin_mappings', 'endpoint_routes', 'origin_labels',
  'origin_servers', 'schema_version', 'tcp_endpoint_cidrs', 'tcp_endpoint_origins', 'tcp_endpoints', 'url_rewrites', 'user_master',
];
const STORAGE_OTHER = { rows: 240, bytes: 1228800 };

const STORAGE_DEFAULT_RETENTION = { RequestHistory: 7, TcpSessionHistory: 7, ManagementHistory: 30 };
const STORAGE_TIER_TIPS = ['MinuteRetentionHours', 'QuarterHourRetentionDays', 'HourRetentionDays', 'SixHourRetentionDays'];
const STORAGE_DEFAULT_TIER = [26, 8, 35, 90];

function storageDailyProjection(entry, perDay, days) {
  if (days === 0) return entry.maxRows ? entry.maxRows : null;
  const rows = perDay * days;
  return entry.maxRows ? Math.min(rows, entry.maxRows) : rows;
}

function storageModel() {
  const groups = [];
  const tiers = STORAGE_TIERS.map((tier) => ({ ...tier, rows: 0, bytes: 0, rowsPerBucket: 0, bytesPerBucket: 0, projectedRows: 0, projectedBytes: 0 }));
  for (const entry of STORAGE_BUCKETED) {
    const group = { entry, Group: entry.group, Category: 'Analytics', Tables: [entry.table], Rows: 0, Bytes: 0, RowsPerDay: 0, GrowthBytesPerDay: 0, RetentionDays: null, MaxRows: null, ProjectedRows: 0, ProjectedBytes: 0 };
    STORAGE_TIERS.forEach((tier, index) => {
      const kept = (tier.retentionHours * 60) / tier.minutes;
      const age = Math.min(kept, Math.ceil((STORAGE_AGE_HOURS * 60) / tier.minutes));
      const perBucket = entry.perBucket[index];
      const perRow = entry.bytesPerRow[index];
      group.Rows += perBucket * age;
      group.Bytes += perBucket * age * perRow;
      group.ProjectedRows += perBucket * kept;
      group.ProjectedBytes += perBucket * kept * perRow;
      group.RowsPerDay += perBucket * (1440 / tier.minutes);
      group.GrowthBytesPerDay += perBucket * (1440 / tier.minutes) * perRow;
      const target = tiers[index];
      target.rows += perBucket * age;
      target.bytes += perBucket * age * perRow;
      target.rowsPerBucket += perBucket;
      target.bytesPerBucket += perBucket * perRow;
      target.projectedRows += perBucket * kept;
      target.projectedBytes += perBucket * kept * perRow;
    });
    groups.push(group);
  }
  for (const entry of STORAGE_DAILY) {
    const rows = Math.min(entry.perDay * Math.min(STORAGE_AGE_HOURS / 24, entry.retentionDays), entry.maxRows ?? Infinity);
    const projectedRows = storageDailyProjection(entry, entry.perDay, entry.retentionDays);
    groups.push({
      entry,
      Group: entry.group,
      Category: entry.category,
      Tables: [entry.table],
      Rows: rows,
      Bytes: rows * entry.bytesPerRow,
      RowsPerDay: entry.perDay,
      GrowthBytesPerDay: entry.perDay * entry.bytesPerRow,
      RetentionDays: entry.retentionDays,
      MaxRows: entry.maxRows,
      ProjectedRows: projectedRows,
      ProjectedBytes: projectedRows * entry.bytesPerRow,
    });
  }
  groups.push({ entry: null, Group: 'Other', Category: 'Other', Tables: STORAGE_OTHER_TABLES, Rows: STORAGE_OTHER.rows, Bytes: STORAGE_OTHER.bytes, RowsPerDay: 0, GrowthBytesPerDay: 0, RetentionDays: null, MaxRows: null, ProjectedRows: STORAGE_OTHER.rows, ProjectedBytes: STORAGE_OTHER.bytes });
  return { groups, tiers };
}

const MOCK_STORAGE_MODEL = storageModel();
const MOCK_STORAGE_UNUSED = 1048576;
const MOCK_STORAGE_BYTES = MOCK_STORAGE_MODEL.groups.reduce((sum, group) => sum + group.Bytes, 0) + MOCK_STORAGE_UNUSED;
const MOCK_STORAGE_GROWTH = MOCK_STORAGE_MODEL.groups.reduce((sum, group) => sum + group.GrowthBytesPerDay, 0);

function storageTips(model, projected) {
  const tips = [];
  const add = (Tip, Setting, CurrentValue, SuggestedValue, savings) => {
    const SavingsBytes = Math.round(savings);
    if (SavingsBytes > 0) tips.push({ Tip, Setting, CurrentValue, SuggestedValue, SavingsBytes, SavingsPercent: Number(((SavingsBytes / projected) * 100).toFixed(1)) });
  };
  const dimensions = model.groups.find((group) => group.Group === 'DimensionCounts');
  add('CaptureClients', 'Analytics.CaptureClients', 'true', 'false', dimensions.ProjectedBytes * dimensions.entry.clientShare);
  model.tiers.forEach((tier, index) => {
    const current = index === 0 ? tier.retentionHours : tier.retentionHours / 24;
    const suggested = current > STORAGE_DEFAULT_TIER[index] ? STORAGE_DEFAULT_TIER[index] : Math.max(1, Math.floor(current / 2));
    if (suggested >= current) return;
    const hours = index === 0 ? suggested : suggested * 24;
    add(STORAGE_TIER_TIPS[index], `Analytics.${STORAGE_TIER_TIPS[index]}`, String(current), String(suggested), (tier.bytesPerBucket * (tier.retentionHours - hours) * 60) / tier.minutes);
  });
  const history = model.groups.find((group) => group.Group === 'RequestHistory');
  const sampledPerDay = history.RowsPerDay * (history.entry.errorShare + (1 - history.entry.errorShare) * 0.1);
  add('RequestHistorySampleRate', 'History.SampleRate', null, '0.1', history.ProjectedBytes - storageDailyProjection(history.entry, sampledPerDay, history.RetentionDays) * history.entry.bytesPerRow);
  for (const name of ['RequestHistory', 'TcpSessionHistory', 'ManagementHistory']) {
    const group = model.groups.find((entry) => entry.Group === name);
    const current = group.RetentionDays;
    const fallback = STORAGE_DEFAULT_RETENTION[name];
    const suggested = current === 0 || current > fallback ? fallback : Math.max(1, Math.floor(current / 2));
    if (current !== 0 && suggested >= current) continue;
    add(`${name}RetentionDays`, `${name}.RetentionDays`, String(current), String(suggested), group.ProjectedBytes - storageDailyProjection(group.entry, group.RowsPerDay, suggested) * group.entry.bytesPerRow);
  }
  return tips.sort((a, b) => b.SavingsBytes - a.SavingsBytes).slice(0, 12);
}

function storage(now, scenario) {
  const empty = scenario === 'empty' || scenario === 'disabled';
  const model = MOCK_STORAGE_MODEL;
  const groups = model.groups.map(({ entry, ...group }) => {
    void entry;
    const zero = empty && group.Group !== 'Other';
    const rows = zero ? 0 : group.Rows;
    const bytes = zero ? 0 : group.Bytes;
    return {
      ...group,
      Rows: rows,
      Bytes: bytes,
      BytesPerRow: rows ? Math.round(bytes / rows) : 150,
      RowsPerDay: zero ? 0 : group.RowsPerDay,
      GrowthBytesPerDay: zero ? 0 : group.GrowthBytesPerDay,
      ProjectedRows: zero ? 0 : group.ProjectedRows,
      ProjectedBytes: zero ? 0 : group.ProjectedBytes,
      Unbounded: false,
    };
  });
  const projected = groups.reduce((sum, group) => sum + group.ProjectedBytes, 0);
  return {
    MeasuredUtc: new Date(Math.floor(now / 300000) * 300000).toISOString(),
    MeasureMs: 184,
    DatabaseType: 'Sqlite',
    DatabaseBytes: empty ? STORAGE_OTHER.bytes + 409600 : MOCK_STORAGE_BYTES,
    UnusedBytes: empty ? 409600 : MOCK_STORAGE_UNUSED,
    FreeDiskBytes: 120034123776,
    DiskBytes: 494384795648,
    Estimated: true,
    Rows: groups.reduce((sum, group) => sum + group.Rows, 0),
    GrowthBytesPerDay: groups.reduce((sum, group) => sum + group.GrowthBytesPerDay, 0),
    ProjectedBytes: projected,
    Unbounded: false,
    ActiveSeries: empty ? 0 : CELLS.length * 6,
    MaxSeries: 2000,
    CaptureClients: true,
    Warnings: [],
    Tiers: model.tiers.map((tier) => ({
      Resolution: tier.resolution,
      BucketMinutes: tier.minutes,
      RetentionHours: tier.retentionHours,
      Rows: empty ? 0 : tier.rows,
      Bytes: empty ? 0 : tier.bytes,
      RowsPerBucket: empty ? 0 : tier.rowsPerBucket,
      BytesPerBucket: empty ? 0 : tier.bytesPerBucket,
      ProjectedRows: empty ? 0 : tier.projectedRows,
      ProjectedBytes: empty ? 0 : tier.projectedBytes,
    })),
    Groups: groups,
    Tips: empty ? [] : storageTips(model, projected),
  };
}

function live(now, scenario) {
  const quiet = scenario === 'empty' || scenario === 'disabled';
  const wave = diurnal(now) * (0.9 + 0.2 * noise(`live|${Math.floor(now / 5000)}`));
  const share = INSTANCE_SHARE[MOCK_INSTANCES[0]];
  const listeners = MOCK_LISTENERS.map((listener) => {
    const rps = quiet ? 0 : Number(((listener.rate * share * wave) / 60).toFixed(1));
    const open = quiet ? 0 : Math.round((listener.type === 'Tcp' ? listener.rate * 3 : listener.rate / 8) * share * wave);
    return {
      ListenerId: listener.id,
      Type: listener.type,
      Bound: true,
      RequestsPerSecond: rps,
      ActiveRequests: listener.type === 'Tcp' ? open : Math.round(rps * 0.09),
      OpenConnections: open,
      PeakConnectionsLastHour: Math.round(open * 1.25),
      MaxConnections: listener.maxConnections ?? null,
    };
  });
  const connections = quiet
    ? []
    : MOCK_LISTENERS.flatMap((listener) =>
        Object.entries(listener.protocols).map(([protocol, protocolShare]) => {
          const open = Math.round(listeners.find((entry) => entry.ListenerId === listener.id).OpenConnections * protocolShare);
          return { ListenerId: listener.id, Protocol: protocol, Open: open, PeakLastHour: Math.round(open * 1.25) };
        })
      );
  const drainStart = now - 20 * 60000;
  return {
    AsOfUtc: new Date(now).toISOString(),
    InstanceId: MOCK_INSTANCES[0],
    State: 'Ready',
    RequestsPerSecond: Number(listeners.reduce((sum, entry) => sum + entry.RequestsPerSecond, 0).toFixed(1)),
    ActiveRequests: listeners.reduce((sum, entry) => sum + entry.ActiveRequests, 0),
    OpenConnections: listeners.reduce((sum, entry) => sum + entry.OpenConnections, 0),
    WebSocketTunnelsOpen: quiet ? 0 : Math.round(30 * wave * share),
    SseStreamsOpen: quiet ? 0 : Math.round(12 * wave * share),
    Listeners: listeners,
    ListenerCount: listeners.length,
    Connections: connections,
    ConnectionCount: connections.length,
    DrainingOrigins: quiet
      ? []
      : [{ Identifier: DRAINING_ORIGIN, DrainStartedUtc: new Date(drainStart).toISOString(), InFlightRequests: 2, TcpConnections: 0, AffinityPinsUntilUtc: new Date(drainStart + 30000).toISOString(), DeadlineUtc: new Date(drainStart + 60000).toISOString(), WebSocketConnections: 1, Idle: false }],
    DrainingOriginCount: quiet ? 0 : 1,
    InstanceDrain: { State: 'Ready', ChangedUtc: new Date(now - 3 * 86400000).toISOString(), InFlightRequests: listeners.reduce((sum, entry) => sum + entry.ActiveRequests, 0), TcpConnections: listeners.filter((entry) => entry.Type === 'Tcp').reduce((sum, entry) => sum + entry.OpenConnections, 0) },
    OtherInstances: [
      { InstanceId: MOCK_INSTANCES[1], IsAlive: true, LastSampleUtc: new Date(Math.floor(now / 60000) * 60000).toISOString(), State: 'Ready', RequestsPerSecond: quiet ? 0 : Number((listeners.reduce((sum, entry) => sum + entry.RequestsPerSecond, 0) * 0.92).toFixed(1)), OpenConnections: quiet ? 0 : Math.round(listeners.reduce((sum, entry) => sum + entry.OpenConnections, 0) * 0.94) },
    ],
    OtherInstanceCount: 1,
  };
}

function slowRequests(query, now, scenario) {
  const max = Math.min(1000, Math.max(1, Number(query.get('maxResults')) || 100));
  const skip = Math.max(0, Number(query.get('skip')) || 0);
  const cells = scenario === 'empty' || scenario === 'disabled' ? [] : CELLS.filter((cell) => cell.instance === MOCK_INSTANCES[0]);
  const records = Array.from({ length: cells.length ? 60 : 0 }, (_, index) => {
    const cell = cells[Math.floor(noise(`slow|${index}`) * cells.length)];
    const tcp = cell.type === 'Tcp';
    const total = tcp ? 1000 + noise(`slow|${index}|t`) * 4000 : 1000 + noise(`slow|${index}|t`) * 9000;
    const status = tcp ? null : noise(`slow|${index}|s`) > 0.8 ? 504 : 200;
    const reason = tcp ? (noise(`slow|${index}|r`) > 0.7 ? 'ConnectTimeout' : 'ClientFin') : null;
    return {
      Id: `00000000-0000-4000-8000-${String(index + 1).padStart(12, '0')}`,
      InstanceId: cell.instance,
      CreatedUtc: new Date(now - index * 97000).toISOString(),
      ListenerId: cell.listener,
      Protocol: cell.protocol,
      ClientHttpVersion: tcp ? null : cell.clientHttpVersion,
      EndpointIdentifier: tcp ? null : cell.endpoint,
      TcpEndpointIdentifier: tcp ? cell.tcpEndpoint : null,
      OriginIdentifier: cell.origin,
      OriginProtocol: tcp ? null : cell.originProtocol,
      HttpMethod: tcp ? null : ['GET', 'POST', 'PUT'][index % 3],
      Path: tcp ? null : `/api/${cell.endpoint}/${index}`,
      StatusCode: status,
      StatusClass: tcp ? tcpStatusClass(reason) : status >= 500 ? 'ServerError' : 'Success',
      Source: tcp ? null : status === 504 ? 'Timeout' : 'Origin',
      GrpcStatus: cell.protocol === 'Grpc' ? 'OK' : null,
      CloseReason: reason,
      Outcome: reason ? tcpOutcome(reason) : null,
      TtfbMs: tcp ? total : Number((total * 0.7).toFixed(1)),
      OriginMs: Number((total * 0.66).toFixed(1)),
      TotalMs: Number(total.toFixed(1)),
      BytesIn: Math.round(PROTOCOL_PROFILE[cell.protocol].bytesIn),
      BytesOut: Math.round(PROTOCOL_PROFILE[cell.protocol].bytesOut),
      ClientIp: '192.0.2.10',
      RequestId: tcp ? null : `aa0e8400-e29b-41d4-a716-${String(index + 1).padStart(12, '0')}`,
      ConnectionGUID: tcp ? `bb0e8400-e29b-41d4-a716-${String(index + 1).padStart(12, '0')}` : null,
    };
  });
  const listener = list(query.get('listener')).map((value) => value.toLowerCase());
  const filtered = records.filter((record) => !listener.length || listener.includes(record.ListenerId));
  const objects = filtered.slice(skip, skip + max);
  return {
    Success: true,
    MaxResults: max,
    Skip: skip,
    ContinuationToken: null,
    EndOfResults: skip + objects.length >= filtered.length,
    TotalRecords: filtered.length,
    RecordsRemaining: Math.max(0, filtered.length - skip - objects.length),
    TotalMs: 0.84,
    Objects: objects,
  };
}

/**
 * Answer one analytics request as the server would.
 *
 * @param {{ method?: string, path: string, query?: URLSearchParams|string|object, now?: number, scenario?: string }} request
 *   `path` is relative to the API base path (`/analytics/series`).
 * @returns {{ status: number, body: object }} A PascalCase body, as the server sends it.
 */
export function analyticsMockResponse({ method = 'GET', path, query = '', now = Date.now(), scenario = 'populated' }) {
  const search =
    query instanceof URLSearchParams
      ? query
      : typeof query === 'string'
        ? new URLSearchParams(query)
        : new URLSearchParams(Object.entries(query).filter(([, value]) => value !== undefined && value !== null && value !== '').map(([key, value]) => [key, Array.isArray(value) ? value.join(',') : String(value)]));
  if (scenario === 'unavailable') return { status: 404, body: { Error: 'NotFound', Message: 'The requested resource was not found.', StatusCode: 404, Description: null } };
  if (scenario === 'error') return { status: 500, body: { Error: 'InternalError', Message: 'Mocked failure.', StatusCode: 500, Description: null } };
  const route = path.replace(/\/+$/, '');
  try {
    if (route === '/analytics' && method === 'DELETE') {
      if (search.get('confirm') !== 'true') throw new BadRequest("Invalid 'confirm': pass confirm=true to clear analytics.");
      return { status: 200, body: { DeletedRows: 4821 } };
    }
    if (method !== 'GET' && !(method === 'POST' && route === '/analytics/slow-requests/enumerate')) {
      return { status: 405, body: { Error: 'MethodNotAllowed', Message: 'Method not allowed.', StatusCode: 405, Description: null } };
    }
    switch (route) {
      case '/analytics/series':
        return { status: 200, body: series(search, now, scenario) };
      case '/analytics/breakdown':
        return { status: 200, body: breakdown(search, now, scenario) };
      case '/analytics/histogram':
        return { status: 200, body: histogram(search, now, scenario) };
      case '/analytics/gauges':
        return { status: 200, body: gauges(search, now, scenario) };
      case '/analytics/catalog':
        return { status: 200, body: catalog(search, now, scenario) };
      case '/analytics/live':
        return { status: 200, body: live(now, scenario) };
      case '/analytics/storage':
        return { status: 200, body: storage(now, scenario) };
      case '/analytics/slow-requests':
      case '/analytics/slow-requests/enumerate':
        return { status: 200, body: slowRequests(search, now, scenario) };
      default:
        return { status: 404, body: { Error: 'NotFound', Message: 'The requested resource was not found.', StatusCode: 404, Description: null } };
    }
  } catch (err) {
    if (err instanceof BadRequest) {
      return { status: 400, body: { Error: 'BadRequest', Message: 'The request was invalid.', StatusCode: 400, Description: err.description } };
    }
    throw err;
  }
}

/** Whether a path (relative to the API base) is one the mock answers. */
export function isAnalyticsPath(path) {
  return /^\/analytics(\/|$)/.test(path);
}
