import { describe, it, expect } from 'vitest';
import {
  CHART_VIEWS,
  RESPONSE_SOURCES,
  VIEW_SURFACES,
  analyticsQuery,
  bucketForWindow,
  counterQuery,
  gaugeQuery,
  hasFilters,
  historyLink,
  historyWindow,
  latencyParts,
  latencyQuery,
  parseAnalyticsParams,
  scopedProtocols,
  statusFilterFor,
  styleForSeries,
  windowFor,
  writeAnalyticsParams,
} from './analytics';
import { resources } from '../i18n/resources';
import { SWITCHBOARD_SOURCES } from '../components/analytics/panels/ErrorsPanels';
import { REJECTION_SOURCES } from '../components/analytics/panels/RejectionPanels';

const NOW = Date.UTC(2026, 11, 7, 12, 7, 30);
const MIN = 60000;

describe('parseAnalyticsParams', () => {
  it('falls back to defaults for missing and unknown values', () => {
    expect(parseAnalyticsParams('range=year&refresh=7&pct=p42&protocol=Gopher&statusClass=Weird')).toEqual({
      range: 'day',
      from: null,
      to: null,
      instance: '',
      listener: '',
      protocol: '',
      endpoint: '',
      tcpEndpoint: '',
      origin: '',
      statusClass: '',
      refresh: 0,
      pct: 'p99',
    });
  });

  it('reads the range, window, filters, refresh, and percentile, normalizing enum case', () => {
    const params = parseAnalyticsParams(
      'range=WEEK&from=2026-12-07T10:00:00Z&to=2026-12-07T11:00:00Z&listener=web, web-tls&protocol=http2,tcp&statusClass=servererror&refresh=30&pct=P999'
    );
    expect(params).toMatchObject({
      range: 'week',
      from: '2026-12-07T10:00:00.000Z',
      to: '2026-12-07T11:00:00.000Z',
      listener: 'web,web-tls',
      protocol: 'Http2,Tcp',
      statusClass: 'ServerError',
      refresh: 30,
      pct: 'p999',
    });
  });

  it('drops a window that is invalid or runs backwards', () => {
    expect(parseAnalyticsParams('from=2026-12-07T11:00:00Z&to=2026-12-07T10:00:00Z')).toMatchObject({ from: null, to: null });
    expect(parseAnalyticsParams('from=nonsense&to=2026-12-07T10:00:00Z')).toMatchObject({ from: null, to: null });
    expect(parseAnalyticsParams('from=2026-12-07T10:00:00Z')).toMatchObject({ from: null, to: null });
  });
});

describe('writeAnalyticsParams', () => {
  it('sets, removes, and leaves defaults and foreign keys out of the link', () => {
    const next = writeAnalyticsParams('range=day&lang=de&listener=web', { listener: '', origin: 'api-1', refresh: 0, pct: 'p99', range: 'week', bogus: 'x' });
    expect(Object.fromEntries(next)).toEqual({ range: 'week', lang: 'de', origin: 'api-1' });
    expect(writeAnalyticsParams('', { refresh: 60, pct: 'p50' }).toString()).toBe('refresh=60&pct=p50');
  });

  it('round-trips through parse', () => {
    const search = writeAnalyticsParams('', { range: 'month', instance: 'sb-a:9000', statusClass: 'ClientError' }).toString();
    expect(parseAnalyticsParams(search)).toMatchObject({ range: 'month', instance: 'sb-a:9000', statusClass: 'ClientError' });
    expect(hasFilters(parseAnalyticsParams(search))).toBe(true);
    expect(hasFilters(parseAnalyticsParams('range=day'))).toBe(false);
  });
});

describe('windows and buckets', () => {
  it.each([
    ['hour', 1, 60],
    ['day', 15, 96],
    ['week', 60, 168],
    ['month', 360, 120],
  ])('a %s range has %i-minute buckets and %i points ending with the open bucket', (range, minutes, points) => {
    const win = windowFor({ range }, NOW);
    expect(win.custom).toBe(false);
    expect(win.bucketMinutes).toBe(minutes);
    expect(win.times).toHaveLength(points);
    expect(win.openIndex).toBe(points - 1);
    expect(win.toMs - win.fromMs).toBe(points * minutes * MIN);
    expect(win.fromMs % (minutes * MIN)).toBe(0);
  });

  it('a custom window gets the finest tier within retention and at most 360 points, widened to whole buckets', () => {
    expect(bucketForWindow(NOW - 60 * MIN, NOW, NOW)).toBe(1);
    expect(bucketForWindow(NOW - 7 * 60 * MIN, NOW, NOW)).toBe(15);
    expect(bucketForWindow(NOW - 30 * 3600000, NOW - 29 * 3600000, NOW)).toBe(15);
    expect(bucketForWindow(NOW - 10 * 86400000, NOW - 9 * 86400000, NOW)).toBe(60);
    expect(bucketForWindow(NOW - 60 * 86400000, NOW, NOW)).toBe(360);

    const win = windowFor({ from: new Date(NOW - 50 * MIN - 20000).toISOString(), to: new Date(NOW - 10 * MIN + 5000).toISOString() }, NOW);
    expect(win.custom).toBe(true);
    expect(win.bucketMinutes).toBe(1);
    expect(win.fromMs % MIN).toBe(0);
    expect(win.toMs % MIN).toBe(0);
    expect(win.times.length).toBeLessThanOrEqual(360);
    expect(win.openIndex).toBe(-1);
  });
});

describe('queries', () => {
  const params = parseAnalyticsParams('range=week&listener=web&endpoint=api&protocol=Http2&statusClass=ServerError&origin=api-1');

  it('sends a range or a window, never both, and the filters that are set', () => {
    expect(analyticsQuery(params, { metric: 'requests' })).toEqual({
      range: 'week',
      listener: 'web',
      endpoint: 'api',
      protocol: 'Http2',
      statusClass: 'ServerError',
      origin: 'api-1',
      metric: 'requests',
    });
    const custom = analyticsQuery({ ...params, from: '2026-12-07T10:00:00.000Z', to: '2026-12-07T11:00:00.000Z' });
    expect(custom).toMatchObject({ fromUtc: '2026-12-07T10:00:00.000Z', toUtc: '2026-12-07T11:00:00.000Z' });
    expect(custom.range).toBeUndefined();
    expect(analyticsQuery(params, { protocol: undefined }).protocol).toBeUndefined();
  });

  it('keeps only the filters each route accepts', () => {
    expect(gaugeQuery(params, { metric: 'ConnectionsOpen' })).toEqual({
      range: 'week',
      listener: 'web',
      endpoint: 'api',
      protocol: 'Http2',
      origin: 'api-1',
      metric: 'ConnectionsOpen',
    });
    expect(counterQuery(params, 'Retries')).toEqual({ range: 'week', listener: 'web', endpoint: 'api', origin: 'api-1', metric: 'counter', counter: 'Retries' });
    expect(counterQuery(params, 'Ejections')).toEqual({ range: 'week', origin: 'api-1', metric: 'counter', counter: 'Ejections' });
    expect(latencyQuery(params, 'originConnect')).toEqual({ range: 'week', origin: 'api-1', metric: 'latency', latency: 'originConnect' });
    expect(latencyQuery(params, 'ttfb')).toMatchObject({ listener: 'web', endpoint: 'api', statusClass: 'ServerError' });
  });

  it('scopes the protocol filter to a family, or reports that it does not apply', () => {
    expect(scopedProtocols({ protocol: '' }, ['Tcp', 'TcpProxyV2'])).toBe('Tcp,TcpProxyV2');
    expect(scopedProtocols({ protocol: 'Http2,Tcp' }, ['Tcp', 'TcpProxyV2'])).toBe('Tcp');
    expect(scopedProtocols({ protocol: 'Http2' }, ['Tcp', 'TcpProxyV2'])).toBeNull();
  });
});

describe('click-through to history (AN-14)', () => {
  it('maps status classes to the history status filter grammar', () => {
    expect(statusFilterFor('ServerError')).toBe('5xx');
    expect(statusFilterFor('ClientError,ServerError')).toBe('4xx,5xx');
    expect(statusFilterFor('Success')).toBe('<400');
    expect(statusFilterFor('Success,ClientError,ServerError')).toBe('');
    expect(statusFilterFor('')).toBe('');
  });

  it('links a bucket to Request History with its window and single-valued filters', () => {
    const params = parseAnalyticsParams('range=day&listener=web&endpoint=api,shop&origin=api-1&statusClass=ServerError');
    const href = historyLink(params, { fromMs: NOW - 15 * MIN, toMs: NOW });
    const url = new URL(href, 'http://x');
    expect(url.pathname).toBe('/dashboard/analytics/requests');
    expect(Object.fromEntries(url.searchParams)).toEqual({
      from: new Date(NOW - 15 * MIN).toISOString(),
      to: new Date(NOW).toISOString(),
      listener: 'web',
      origin: 'api-1',
      status: '5xx',
    });
  });

  it('keeps a preset range when no window is selected', () => {
    expect(historyLink(parseAnalyticsParams('range=week'))).toBe('/dashboard/analytics/requests?range=week');
  });

  it('sends TCP records to the TCP Sessions tab only once it is registered', () => {
    const params = parseAnalyticsParams('protocol=Tcp&tcpEndpoint=redis&listener=redis');
    expect(historyLink(params, {}, ['requests'])).toBeNull();
    expect(historyLink(params, {}, ['requests', 'tcp-sessions'])).toBe('/dashboard/analytics/tcp-sessions?range=day&listener=redis&tcpEndpoint=redis');
  });

  it('carries a TCP outcome or close reason to TCP Sessions, and drops unknown values', () => {
    const tabs = ['requests', 'tcp-sessions'];
    const params = parseAnalyticsParams('range=hour&origin=echo-1');
    const url = new URL(historyLink(params, { outcome: 'DialFailure', fromMs: NOW - MIN, toMs: NOW }, tabs), 'http://x');
    expect(url.pathname).toBe('/dashboard/analytics/tcp-sessions');
    expect(url.searchParams.get('outcome')).toBe('DialFailure');
    expect(url.searchParams.get('origin')).toBe('echo-1');
    expect(url.searchParams.get('from')).toBe(new Date(NOW - MIN).toISOString());
    const reasons = new URL(historyLink(params, { closeReason: 'originrst,Bogus,IdleTimeout' }, tabs), 'http://x');
    expect(reasons.searchParams.get('closeReason')).toBe('OriginRst,IdleTimeout');
    expect(reasons.searchParams.has('status')).toBe(false);
    // An HTTP link never carries TCP-only filters.
    expect(historyLink(parseAnalyticsParams('range=hour'), {}, tabs)).toBe('/dashboard/analytics/requests?range=hour');
  });

  it('reads the window a link opens history with', () => {
    expect(historyWindow('from=2026-12-07T10:00:00Z&to=2026-12-07T11:00:00Z', NOW)).toEqual({
      fromMs: Date.UTC(2026, 11, 7, 10),
      toMs: Date.UTC(2026, 11, 7, 11),
    });
    expect(historyWindow('range=hour', NOW)).toEqual({ fromMs: NOW - 3600000, toMs: NOW });
    expect(historyWindow('', NOW)).toBeNull();
  });
});

describe('presentation helpers', () => {
  it('lists the planned surfaces of every chart view', () => {
    for (const view of CHART_VIEWS) expect(VIEW_SURFACES[view]?.length).toBeGreaterThan(0);
  });

  it('gives protocols and status classes fixed styles and other series the palette in order', () => {
    expect(styleForSeries('Http2', 5)).toEqual(styleForSeries('Http2', 0));
    expect(styleForSeries('endpoint-a', 0).color).toBe('var(--color-chart-1)');
    expect(styleForSeries('endpoint-b', 1).color).toBe('var(--color-chart-2)');
    // Never cycled: past the eighth slot a series keeps the last slot (callers fold the rest into "(other)").
    expect(styleForSeries('endpoint-z', 11).color).toBe('var(--color-chart-8)');
  });

  it('ends the response sources with Hook, Static, and Intercepted, as the server enum does, and labels them in every locale (E3, 7.4.0)', () => {
    expect(RESPONSE_SOURCES.slice(-3)).toEqual(['Hook', 'Static', 'Intercepted']);
    for (const source of ['Hook', 'Static', 'Intercepted']) {
      expect(SWITCHBOARD_SOURCES).toContain(source);
      expect(REJECTION_SOURCES).not.toContain(source);
    }
    expect(resources.en.translation.analytics.http.sources.Hook).toBe('Decision hook');
    expect(resources.en.translation.analytics.http.sources.Static).toBe('Static endpoint');
    expect(resources.en.translation.analytics.http.sources.Intercepted).toBe('Response rule');
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const source of RESPONSE_SOURCES) expect([locale, source, typeof translation.analytics.http.sources[source]]).toEqual([locale, source, 'string']);
    }
  });

  it('picks latency precision by size', () => {
    expect(latencyParts(null)).toBeNull();
    expect(latencyParts(0.42)).toMatchObject({ unit: 'ms' });
    expect(latencyParts(2500)).toMatchObject({ unit: 's' });
  });
});
