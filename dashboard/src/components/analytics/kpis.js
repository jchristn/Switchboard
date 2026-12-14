// The KPI tile row of every chart view ("Analytics page contents by protocol"; AN-66, AN-67, and the views'
// KPI cards). Each view lists the requests its tiles need and, per tile, how to read the answers. The requests
// are built from the toolbar's params, so the range, the custom window, and the filters drive every tile; a
// request that cannot apply to the filters (a TCP tile while the protocol filter names only HTTP protocols) is
// null and its tile says so.

import {
  HTTP_PROTOCOLS,
  TCP_PROTOCOLS,
  analyticsQuery,
  counterQuery,
  gaugeQuery,
  latencyQuery,
  lastReading,
  gaugeMean,
  gaugeTotal,
  scopedProtocols,
  windowQuery,
} from '../../utils/analytics';
import { MISSING_VALUE } from '../../hooks/useAnalyticsFormat';
import { categoryTotals } from '../../utils/storage';

const PCT_FIELD = { p50: 'p50', p95: 'p95', p99: 'p99', p999: 'p999', avg: 'avg', max: 'max' };

// ---- Request builders: each returns [ApiClient method, params] or null when not applicable. ----

const series = (params, overrides) => ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', ...overrides })];

function scopedSeries(params, protocols, overrides = {}) {
  const protocol = scopedProtocols(params, protocols);
  return protocol ? series(params, { ...overrides, protocol }) : null;
}

function latency(params, kind, percentiles, protocols = null) {
  const overrides = { percentiles: percentiles.join(',') };
  if (protocols) {
    const protocol = scopedProtocols(params, protocols);
    if (!protocol) return null;
    overrides.protocol = protocol;
  }
  return ['getAnalyticsSeries', latencyQuery(params, kind, overrides)];
}

const breakdown = (params, overrides) => ['getAnalyticsBreakdown', analyticsQuery(params, overrides)];
const counter = (params, name) => ['getAnalyticsSeries', counterQuery(params, name)];
const gauges = (params, names, overrides = {}) => ['getAnalyticsGauges', gaugeQuery(params, { metric: names.join(','), ...overrides })];
const live = () => ['getAnalyticsLive', {}];
const storage = () => ['getAnalyticsStorage', {}];
const catalog = (params) => ['getAnalyticsCatalog', windowQuery(params)];

// ---- Readers ----

const totals = (data) => data?.totals ?? null;
const pctOf = (summary, pct) => (summary ? summary[PCT_FIELD[pct]] ?? null : null);
const counterTotal = (data) => totals(data)?.counterValue ?? null;
const liveListeners = (data, type) => (data?.listeners ?? []).filter((entry) => !type || entry.type === type);
const sum = (values) => values.reduce((total, value) => total + (value ?? 0), 0);
const rowValue = (data, value) => (data?.rows ?? []).find((row) => row.value === value) ?? null;

/** Seconds the window covers up to now (a preset window ends inside the open bucket). */
function windowSeconds(data) {
  if (!data?.fromUtc || !data?.toUtc) return null;
  const from = new Date(data.fromUtc).getTime();
  const to = Math.min(Date.now(), new Date(data.toUtc).getTime());
  return Math.max(1, (to - from) / 1000);
}

/** Origins with a reading of 1 in their newest bucket of a 0 or 1 gauge. */
function originsInState(data, gauge) {
  return (data?.series ?? []).filter((entry) => entry.gauge === gauge && lastReading(entry) >= 0.5).length;
}

/**
 * Analytics storage: the catalog's measured size of the analytics tables, else the Analytics groups of
 * `GET /analytics/storage` (AN-70), which SQLite builds without `dbstat` still answer (with an estimated split).
 */
export function storedBytesTile(r, x) {
  if (r.catalog?.storedBytes != null) return { value: x.f.bytes(r.catalog.storedBytes) };
  if (!r.storage?.groups?.length) return { value: MISSING_VALUE };
  return { value: x.f.bytes(categoryTotals(r.storage).Analytics), note: r.storage.estimated ? x.t('analytics.kpiNotes.estimated') : null };
}

// ---- Tile sets ----

/** Tiles shared by several views. `r` is the map of answers by request id, `x` the formatting context. */
const TILES = {
  requestsHttp: {
    request: 'http',
    optional: ['allTime'],
    read: (r, x) => ({
      value: x.f.count(totals(r.http)?.count),
      note: r.allTime?.totals ? x.t('analytics.kpiNotes.allTime', { value: x.f.count(r.allTime.totals.count) }) : x.peak(r.http),
    }),
  },
  connectionsTcp: { request: 'tcp', read: (r, x) => ({ value: x.f.count(totals(r.tcp)?.count), note: x.peak(r.tcp) }) },
  activeConnections: {
    request: 'live',
    read: (r, x) => ({ value: x.f.exact(r.live?.openConnections), note: x.t('analytics.kpiNotes.live') }),
  },
  errorRate: {
    request: 'all',
    read: (r, x) => {
      const rate = totals(r.all)?.errorRate;
      return { value: x.f.share(rate), tone: rate > 0.05 ? 'danger' : rate > 0.01 ? 'warning' : 'neutral', note: x.errors(totals(r.all)) };
    },
  },
  successRate: {
    request: 'http',
    read: (r, x) => {
      const rate = totals(r.http)?.errorRate;
      return {
        value: rate === null || rate === undefined ? MISSING_VALUE : x.f.share(1 - rate),
        tone: rate > 0.05 ? 'danger' : rate > 0.01 ? 'warning' : 'success',
        note: x.errors(totals(r.http)),
      };
    },
  },
  activeHttpConnections: {
    request: 'live',
    read: (r, x) => ({ value: x.f.exact(sum(liveListeners(r.live, 'Http').map((entry) => entry.openConnections))), note: x.t('analytics.kpiNotes.live') }),
  },
  httpBandwidthIn: { request: 'http', read: (r, x) => x.bandwidth(r.http, 'bytesIn') },
  httpBandwidthOut: { request: 'http', read: (r, x) => x.bandwidth(r.http, 'bytesOut') },
  bandwidthIn: { request: 'all', read: (r, x) => x.bandwidth(r.all, 'bytesIn') },
  bandwidthOut: { request: 'all', read: (r, x) => x.bandwidth(r.all, 'bytesOut') },
  ttfbPct: { request: 'ttfb', percentile: true, read: (r, x) => ({ value: x.f.latency(pctOf(totals(r.ttfb)?.latency, x.pct)) }) },
  totalPct: { request: 'total', percentile: true, read: (r, x) => ({ value: x.f.latency(pctOf(totals(r.total)?.latency, x.pct)) }) },
  originPct: { request: 'origin', percentile: true, read: (r, x) => ({ value: x.f.latency(pctOf(totals(r.origin)?.latency, x.pct)) }) },
  overheadPct: { request: 'overhead', percentile: true, read: (r, x) => ({ value: x.f.latency(pctOf(totals(r.overhead)?.latency, x.pct)) }) },
  originSetup: {
    requests: ['setupDns', 'setupConnect', 'setupTls'],
    read: (r, x) => {
      const value = originSetupAverage(r.setupDns, r.setupConnect, r.setupTls);
      const unmeasured = [r.setupDns, r.setupConnect, r.setupTls].some((data) => (data?.series ?? []).some((entry) => entry.setupMeasured === false));
      return { value: x.f.latency(value), note: x.t(unmeasured ? 'analytics.kpiNotes.http3NotMeasured' : 'analytics.kpiNotes.perNewConnection') };
    },
  },
};

/** Hours of the all-time note's window: the coarsest tier's retention (ANALYTICS.md "Tiers"), less one. */
const ALL_TIME_HOURS = 2159;

/**
 * The all-time note's request: HTTP requests (or TCP connections with `protocols` TCP_PROTOCOLS) over everything
 * the coarsest tier keeps (90 days), ending at the next whole hour so the request stays the same between refreshes
 * within an hour.
 */
function allTimeSeries(params, nowMs = Date.now(), protocols = HTTP_PROTOCOLS) {
  const protocol = scopedProtocols(params, protocols);
  if (!protocol) return null;
  const toMs = Math.ceil(nowMs / 3600000) * 3600000;
  const window = { ...params, from: new Date(toMs - ALL_TIME_HOURS * 3600000).toISOString(), to: new Date(toMs).toISOString() };
  return ['getAnalyticsSeries', analyticsQuery(window, { metric: 'requests', protocol })];
}

/**
 * The average time to open a new origin connection: DNS plus TCP connect, plus the TLS handshake weighted by the
 * share of new connections that had one (plain HTTP origins have none). Null with no new connections measured.
 */
export function originSetupAverage(dns, connect, tls) {
  const summary = (data) => totals(data)?.latency ?? null;
  const connects = summary(connect);
  if (!connects?.count) return null;
  const dnsAvg = summary(dns)?.avg ?? 0;
  const tlsSummary = summary(tls);
  const tlsShare = tlsSummary?.count ? Math.min(1, tlsSummary.count / connects.count) : 0;
  return dnsAvg + (connects.avg ?? 0) + (tlsSummary?.avg ?? 0) * tlsShare;
}

/** Requests every HTTP view's KPI row (AN-67) needs. */
function httpRequests(params) {
  const pct = [params.pct];
  return {
    http: scopedSeries(params, HTTP_PROTOCOLS),
    allTime: allTimeSeries(params),
    live: live(),
    ttfb: latency(params, 'ttfb', pct, HTTP_PROTOCOLS),
    total: latency(params, 'total', pct, HTTP_PROTOCOLS),
    setupDns: latency(params, 'originDns', ['avg']),
    setupConnect: latency(params, 'originConnect', ['avg']),
    setupTls: latency(params, 'originTls', ['avg']),
  };
}

/**
 * AN-67: the HTTP headline tiles. Each HTTP view shows at most six tiles in one row: its own question's tiles
 * first (latency percentiles on Latency, error counts on Errors, bytes on Throughput), then the request count for
 * scale, rather than this whole set ahead of them on every view.
 */
export const HTTP_TILES = [
  'requestsHttp',
  'successRate',
  'activeHttpConnections',
  'ttfbPct',
  'totalPct',
  'httpBandwidthIn',
  'httpBandwidthOut',
  'originSetup',
];

/**
 * Per view: `requests(params)` gives the requests by id, `tiles` the tiles in order. A tile is a key of TILES or
 * an inline { key, request(s), optional, read }; `optional` names requests whose answers `read` gets when they
 * arrived but that never blank the tile.
 */
export const VIEW_KPIS = {
  traffic: {
    requests: (params) => ({
      http: scopedSeries(params, HTTP_PROTOCOLS),
      allTime: allTimeSeries(params),
      tcp: scopedSeries(params, TCP_PROTOCOLS),
      all: series(params),
      live: live(),
    }),
    tiles: ['requestsHttp', 'connectionsTcp', 'activeConnections', 'errorRate', 'bandwidthIn', 'bandwidthOut'],
  },
  protocols: {
    requests: (params) => ({ ...httpRequests(params), protocols: breakdown(params, { groupBy: 'protocol', top: 8 }) }),
    tiles: [
      'requestsHttp',
      {
        key: 'busiestProtocol',
        request: 'protocols',
        read: (r, x) => {
          const top = (r.protocols?.rows ?? []).find((row) => !row.other);
          return top
            ? { value: x.t(`analytics.protocols.${top.value}`, { defaultValue: top.value }), note: x.t('analytics.kpiNotes.share', { value: x.f.share(top.sharePercent / 100) }) }
            : { value: MISSING_VALUE };
        },
      },
      {
        key: 'protocolsSeen',
        request: 'protocols',
        read: (r, x) => ({ value: x.f.exact((r.protocols?.rows ?? []).filter((row) => !row.other && row.count > 0).length) }),
      },
      { key: 'wsOpen', request: 'live', read: (r, x) => ({ value: x.f.exact(r.live?.webSocketTunnelsOpen), note: x.t('analytics.kpiNotes.live') }) },
      { key: 'sseOpen', request: 'live', read: (r, x) => ({ value: x.f.exact(r.live?.sseStreamsOpen), note: x.t('analytics.kpiNotes.live') }) },
      { key: 'grpcRequests', request: 'protocols', read: (r, x) => ({ value: x.f.count(rowValue(r.protocols, 'Grpc')?.count ?? 0) }) },
    ],
  },
  latency: {
    requests: (params) => ({
      ...httpRequests(params),
      origin: latency(params, 'origin', [params.pct], HTTP_PROTOCOLS),
      overhead: latency(params, 'overhead', [params.pct], HTTP_PROTOCOLS),
    }),
    tiles: ['ttfbPct', 'totalPct', 'originPct', 'overheadPct', 'originSetup', 'requestsHttp'],
  },
  errors: {
    requests: (params) => ({ ...httpRequests(params), sources: breakdown(params, { groupBy: 'source', top: 20 }) }),
    tiles: [
      'successRate',
      { key: 'clientErrors', request: 'http', read: (r, x) => ({ value: x.f.count(totals(r.http)?.clientErrorCount), tone: 'warning' }) },
      { key: 'serverErrors', request: 'http', read: (r, x) => ({ value: x.f.count(totals(r.http)?.serverErrorCount), tone: totals(r.http)?.serverErrorCount ? 'danger' : 'neutral' }) },
      {
        key: 'rejections',
        request: 'sources',
        read: (r, x) => ({
          value: x.f.count(sum((r.sources?.rows ?? []).filter((row) => !row.other && !['Origin', 'Cache', '(none)'].includes(row.value)).map((row) => row.count))),
        }),
      },
      { key: 'timeouts', request: 'sources', read: (r, x) => ({ value: x.f.count(rowValue(r.sources, 'Timeout')?.count ?? 0) }) },
      'requestsHttp',
    ],
  },
  throughput: {
    requests: (params) => ({ ...httpRequests(params), tcp: scopedSeries(params, TCP_PROTOCOLS) }),
    tiles: [
      'httpBandwidthIn',
      'httpBandwidthOut',
      { key: 'tcpBytes', request: 'tcp', read: (r, x) => ({ value: x.f.bytes(sum([totals(r.tcp)?.bytesIn, totals(r.tcp)?.bytesOut])) }) },
      {
        key: 'avgResponseSize',
        request: 'http',
        read: (r, x) => {
          const data = totals(r.http);
          return { value: data?.count ? x.f.bytes(data.bytesOut / data.count) : MISSING_VALUE };
        },
      },
      'requestsHttp',
    ],
  },
  connections: {
    requests: (params) => ({
      live: live(),
      concurrency: series(params, { metric: 'concurrency' }),
      churn: gauges(params, ['ConnectionsOpened', 'ConnectionsClosed']),
    }),
    tiles: [
      'activeConnections',
      {
        key: 'peakLastHour',
        request: 'live',
        read: (r, x) => ({ value: x.f.exact(sum(liveListeners(r.live).map((entry) => entry.peakConnectionsLastHour))), note: x.t('analytics.kpiNotes.live') }),
      },
      { key: 'peakConcurrent', request: 'concurrency', read: (r, x) => ({ value: x.f.exact(totals(r.concurrency)?.peakConcurrent) }) },
      {
        key: 'avgConcurrent',
        request: 'concurrency',
        read: (r, x) => ({ value: x.f.decimal(totals(r.concurrency)?.averageConcurrent) }),
      },
      { key: 'opened', request: 'churn', read: (r, x) => ({ value: x.f.count(gaugeTotal((r.churn?.series ?? []).find((s) => s.gauge === 'ConnectionsOpened'))) }) },
      { key: 'closed', request: 'churn', read: (r, x) => ({ value: x.f.count(gaugeTotal((r.churn?.series ?? []).find((s) => s.gauge === 'ConnectionsClosed'))) }) },
    ],
  },
  tcp: {
    requests: (params) => {
      const protocol = scopedProtocols(params, TCP_PROTOCOLS);
      return {
        tcp: scopedSeries(params, TCP_PROTOCOLS),
        outcomes: protocol ? breakdown(params, { groupBy: 'outcome', protocol, top: 10 }) : null,
        live: live(),
        dial: protocol ? latency(params, 'tcpOriginConnect', ['avg'], TCP_PROTOCOLS) : null,
        duration: latency(params, 'total', ['avg'], TCP_PROTOCOLS),
        allTime: allTimeSeries(params, Date.now(), TCP_PROTOCOLS),
      };
    },
    tiles: [
      {
        key: 'tcpActive',
        request: 'live',
        read: (r, x) => ({ value: x.f.exact(sum(liveListeners(r.live, 'Tcp').map((entry) => entry.openConnections))), note: x.t('analytics.kpiNotes.live') }),
      },
      {
        key: 'tcpAccepted',
        request: 'tcp',
        optional: ['allTime'],
        // The all-time note, as on the HTTP requests tile (AN-67): connections over everything analytics keeps.
        read: (r, x) => ({
          value: x.f.count(totals(r.tcp)?.count),
          note: r.allTime?.totals ? x.t('analytics.kpiNotes.allTime', { value: x.f.count(r.allTime.totals.count) }) : x.peak(r.tcp),
        }),
      },
      {
        key: 'tcpConnectSuccess',
        request: 'outcomes',
        read: (r, x) => {
          const total = r.outcomes?.totalCount ?? 0;
          if (!total) return { value: MISSING_VALUE };
          const failed = (rowValue(r.outcomes, 'DialFailure')?.count ?? 0) + (rowValue(r.outcomes, 'Rejected')?.count ?? 0);
          const rate = 1 - failed / total;
          return { value: x.f.share(rate), tone: rate < 0.95 ? 'danger' : rate < 0.99 ? 'warning' : 'success' };
        },
      },
      {
        key: 'tcpFailureReset',
        request: 'outcomes',
        read: (r, x) => {
          const total = r.outcomes?.totalCount ?? 0;
          if (!total) return { value: MISSING_VALUE };
          const bad = (rowValue(r.outcomes, 'DialFailure')?.count ?? 0) + (rowValue(r.outcomes, 'ResetOrTimeout')?.count ?? 0);
          return { value: x.f.share(bad / total), tone: bad / total > 0.05 ? 'danger' : bad / total > 0.01 ? 'warning' : 'neutral' };
        },
      },
      { key: 'tcpBandwidthIn', request: 'tcp', read: (r, x) => x.bandwidth(r.tcp, 'bytesIn') },
      { key: 'tcpBandwidthOut', request: 'tcp', read: (r, x) => x.bandwidth(r.tcp, 'bytesOut') },
      { key: 'tcpDialLatency', request: 'dial', read: (r, x) => ({ value: x.f.latency(totals(r.dial)?.latency?.avg), note: x.t('analytics.kpiNotes.average') }) },
      { key: 'tcpSessionDuration', request: 'duration', read: (r, x) => ({ value: x.f.latency(totals(r.duration)?.latency?.avg), note: x.t('analytics.kpiNotes.average') }) },
    ],
  },
  origins: {
    requests: (params) => ({
      catalog: catalog(params),
      origin: latency(params, 'origin', [params.pct]),
      reached: breakdown(params, { groupBy: 'origin', top: 50 }),
      health: gauges(params, ['OriginUnhealthy', 'OriginEjected'], { groupBy: 'origin', top: 50 }),
      live: live(),
    }),
    tiles: [
      { key: 'originsSeen', request: 'catalog', read: (r, x) => ({ value: x.f.exact(r.catalog?.originCount) }) },
      {
        key: 'originRequests',
        request: 'reached',
        read: (r, x) => ({ value: x.f.count(sum((r.reached?.rows ?? []).filter((row) => row.value !== '(none)').map((row) => row.count))) }),
      },
      'originPct',
      {
        key: 'unhealthyOrigins',
        request: 'health',
        read: (r, x) => {
          const value = originsInState(r.health, 'OriginUnhealthy') + originsInState(r.health, 'OriginEjected');
          return { value: x.f.exact(value), tone: value ? 'danger' : 'success' };
        },
      },
      {
        key: 'drainingOrigins',
        request: 'live',
        read: (r, x) => ({ value: x.f.exact(r.live?.drainingOriginCount), tone: r.live?.drainingOriginCount ? 'warning' : 'neutral', note: x.t('analytics.kpiNotes.live') }),
      },
    ],
  },
  resilience: {
    requests: (params) => ({
      retries: counter(params, 'Retries'),
      failovers: counter(params, 'Failovers'),
      budget: counter(params, 'RetryBudgetExhausted'),
      ejections: counter(params, 'Ejections'),
      hits: counter(params, 'AffinityHits'),
      misses: counter(params, 'AffinityMisses'),
    }),
    tiles: [
      { key: 'retries', request: 'retries', read: (r, x) => ({ value: x.f.count(counterTotal(r.retries)) }) },
      { key: 'failovers', request: 'failovers', read: (r, x) => ({ value: x.f.count(counterTotal(r.failovers)) }) },
      { key: 'retryBudget', request: 'budget', read: (r, x) => ({ value: x.f.count(counterTotal(r.budget)), tone: counterTotal(r.budget) ? 'warning' : 'neutral' }) },
      { key: 'ejections', request: 'ejections', read: (r, x) => ({ value: x.f.count(counterTotal(r.ejections)), tone: counterTotal(r.ejections) ? 'warning' : 'neutral' }) },
      {
        key: 'affinityHitRate',
        requests: ['hits', 'misses'],
        read: (r, x) => {
          const hits = counterTotal(r.hits) ?? 0;
          const misses = counterTotal(r.misses) ?? 0;
          return { value: hits + misses ? x.f.share(hits / (hits + misses)) : MISSING_VALUE };
        },
      },
    ],
  },
  policies: {
    requests: (params) => ({
      rateLimited: counter(params, 'RateLimited'),
      cacheHits: counter(params, 'CacheHits'),
      cacheMisses: counter(params, 'CacheMisses'),
      apiKey: counter(params, 'AuthFailuresApiKey'),
      jwt: counter(params, 'AuthFailuresJwt'),
      callback: counter(params, 'AuthFailuresCallback'),
      basic: counter(params, 'AuthFailuresBasic'),
      forwardAuth: counter(params, 'AuthFailuresForwardAuth'),
      compressed: counter(params, 'ResponsesCompressed'),
    }),
    tiles: [
      { key: 'rateLimited', request: 'rateLimited', read: (r, x) => ({ value: x.f.count(counterTotal(r.rateLimited)) }) },
      {
        key: 'cacheHitRatio',
        requests: ['cacheHits', 'cacheMisses'],
        read: (r, x) => {
          const hits = counterTotal(r.cacheHits) ?? 0;
          const misses = counterTotal(r.cacheMisses) ?? 0;
          return { value: hits + misses ? x.f.share(hits / (hits + misses)) : MISSING_VALUE, note: x.t('analytics.kpiNotes.hits', { value: x.f.count(hits), count: hits }) };
        },
      },
      {
        key: 'authFailures',
        requests: ['apiKey', 'jwt', 'callback', 'basic', 'forwardAuth'],
        read: (r, x) => ({
          value: x.f.count(
            sum([counterTotal(r.apiKey), counterTotal(r.jwt), counterTotal(r.callback), counterTotal(r.basic), counterTotal(r.forwardAuth)]),
          ),
        }),
      },
      { key: 'compressed', request: 'compressed', read: (r, x) => ({ value: x.f.count(counterTotal(r.compressed)) }) },
    ],
  },
  hotspots: {
    requests: (params) => ({
      catalog: catalog(params),
      busiest: breakdown(params, { groupBy: 'endpoint', orderBy: 'count', top: 1 }),
      slowest: breakdown(params, { groupBy: 'endpoint', orderBy: params.pct, top: 1 }),
      failing: breakdown(params, { groupBy: 'endpoint', orderBy: 'errorRate', top: 1 }),
    }),
    tiles: [
      { key: 'endpointsSeen', request: 'catalog', read: (r, x) => ({ value: x.f.exact(r.catalog?.endpointCount) }) },
      {
        key: 'busiestEndpoint',
        request: 'busiest',
        read: (r, x) => {
          const row = (r.busiest?.rows ?? []).find((entry) => !entry.other);
          return row ? { value: row.value, mono: true, note: x.t('analytics.kpiNotes.share', { value: x.f.share(row.sharePercent / 100) }) } : { value: MISSING_VALUE };
        },
      },
      {
        key: 'slowestEndpoint',
        request: 'slowest',
        percentile: true,
        read: (r, x) => {
          const row = (r.slowest?.rows ?? []).find((entry) => !entry.other);
          return row ? { value: row.value, mono: true, note: x.f.latency(pctOf(row.latency, x.pct)) } : { value: MISSING_VALUE };
        },
      },
      {
        key: 'errorEndpoint',
        request: 'failing',
        read: (r, x) => {
          const row = (r.failing?.rows ?? []).find((entry) => !entry.other);
          return row ? { value: row.value, mono: true, note: x.t('analytics.kpiNotes.errorRate', { value: x.f.share(row.errorRate) }) } : { value: MISSING_VALUE };
        },
      },
      {
        key: 'seriesCount',
        request: 'catalog',
        read: (r, x) => ({
          value: x.f.exact(r.catalog?.seriesCount),
          note: r.catalog?.overflowedSeries ? x.t('analytics.kpiNotes.overflow', { value: x.f.exact(r.catalog.overflowedSeries) }) : null,
          tone: r.catalog?.overflowedSeries ? 'warning' : 'neutral',
        }),
      },
    ],
  },
  instances: {
    requests: (params) => ({
      catalog: catalog(params),
      process: gauges(params, ['ProcessCpuPercent', 'ProcessWorkingSetBytes']),
      storage: storage(),
    }),
    tiles: [
      { key: 'instances', request: 'catalog', read: (r, x) => ({ value: x.f.exact(r.catalog?.instances?.length) }) },
      {
        key: 'instancesAlive',
        request: 'catalog',
        read: (r, x) => {
          const list = r.catalog?.instances ?? [];
          const alive = list.filter((entry) => entry.isAlive).length;
          return { value: x.f.exact(alive), tone: alive < list.length ? 'warning' : 'success' };
        },
      },
      {
        key: 'cpu',
        request: 'process',
        read: (r, x) => ({ value: x.f.percentValue(gaugeMean((r.process?.series ?? []).find((s) => s.gauge === 'ProcessCpuPercent'))), note: x.t('analytics.kpiNotes.average') }),
      },
      {
        key: 'workingSet',
        request: 'process',
        read: (r, x) => ({ value: x.f.bytes(lastReading((r.process?.series ?? []).find((s) => s.gauge === 'ProcessWorkingSetBytes'))), note: x.t('analytics.kpiNotes.latest') }),
      },
      {
        key: 'storedBytes',
        request: 'catalog',
        optional: ['storage'],
        read: (r, x) => storedBytesTile(r, x),
      },
    ],
  },
  security: {
    requests: (params) => ({
      certificates: gauges(params, ['CertificateDaysToExpiry'], { groupBy: 'certificate', top: 50 }),
      logins: counter(params, 'ManagementLoginFailures'),
    }),
    tiles: [
      { key: 'certificates', request: 'certificates', read: (r, x) => ({ value: x.f.exact(r.certificates?.groupCount) }) },
      {
        key: 'soonestExpiry',
        request: 'certificates',
        read: (r, x) => {
          const days = (r.certificates?.series ?? []).map((entry) => lastReading(entry)).filter((value) => value !== null);
          if (!days.length) return { value: MISSING_VALUE };
          const soonest = Math.min(...days);
          const which = (r.certificates.series ?? []).find((entry) => lastReading(entry) === soonest);
          return { value: x.f.days(soonest), tone: soonest < 14 ? 'danger' : soonest < 30 ? 'warning' : 'success', note: which?.value ?? null };
        },
      },
      // Watson 8.0.1 gives no handshake hook (AD19): TlsHandshakes and TlsHandshakeFailures are never counted, so the
      // tiles say so instead of showing a zero (AN-54).
      { key: 'tlsHandshakes', request: 'certificates', read: (r, x) => ({ value: MISSING_VALUE, note: x.t('analyticsBreakdowns.tls.kpiNotMeasured') }) },
      { key: 'tlsFailures', request: 'certificates', read: (r, x) => ({ value: MISSING_VALUE, note: x.t('analyticsBreakdowns.tls.kpiNotMeasured') }) },
      { key: 'loginFailures', request: 'logins', read: (r, x) => ({ value: x.f.count(counterTotal(r.logins)), tone: counterTotal(r.logins) ? 'warning' : 'neutral' }) },
    ],
  },
  live: {
    requests: () => ({ live: live() }),
    tiles: [
      { key: 'liveRps', request: 'live', read: (r, x) => ({ value: x.f.rate(r.live?.requestsPerSecond), note: x.t('analytics.kpiNotes.lastTenSeconds') }) },
      { key: 'liveActive', request: 'live', read: (r, x) => ({ value: x.f.exact(r.live?.activeRequests) }) },
      'activeConnections',
      { key: 'wsOpen', request: 'live', read: (r, x) => ({ value: x.f.exact(r.live?.webSocketTunnelsOpen) }) },
      { key: 'sseOpen', request: 'live', read: (r, x) => ({ value: x.f.exact(r.live?.sseStreamsOpen) }) },
      {
        key: 'drainingOrigins',
        request: 'live',
        read: (r, x) => ({ value: x.f.exact(r.live?.drainingOriginCount), tone: r.live?.drainingOriginCount ? 'warning' : 'neutral' }),
      },
    ],
  },
};

/** The resolved tiles of a view: { key, requests: [ids], optional: [ids], percentile, read }. */
export function viewTiles(view) {
  const spec = VIEW_KPIS[view];
  if (!spec) return [];
  return spec.tiles.map((tile) => {
    const resolved = typeof tile === 'string' ? { key: tile, ...TILES[tile] } : tile;
    return { ...resolved, requests: resolved.requests ?? [resolved.request] };
  });
}

/** The requests a view's tiles need, by id: [method, params] or null. */
export function viewRequests(view, params) {
  const spec = VIEW_KPIS[view];
  return spec ? spec.requests(params) : {};
}

/** Whether a view's KPI row shows percentiles, so the toolbar shows the percentile selector. */
export function viewUsesPercentile(view) {
  return viewTiles(view).some((tile) => tile.percentile);
}

export { windowSeconds };
