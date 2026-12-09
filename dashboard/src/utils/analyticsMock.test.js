import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { analyticsMockResponse, isAnalyticsPath, MOCK_SCENARIOS, tcpOutcome, tcpStatusClass } from './analyticsMock';
import { ANALYTICS_MOCK_KEY, ApiClient, ApiError, analyticsMockScenario, analyticsParams } from './api';

const NOW = Date.UTC(2026, 11, 7, 12, 0, 0);
const get = (path, query = '', scenario = 'populated') =>
  analyticsMockResponse({ method: 'GET', path, query: new URLSearchParams(query), now: NOW, scenario });

describe('analytics mock (ANALYTICS.md shapes)', () => {
  it('answers a series with aligned buckets and totals', () => {
    const { status, body } = get('/analytics/series', 'range=hour&metric=requests');
    expect(status).toBe(200);
    expect(body).toMatchObject({ BucketMinutes: 1, Resolution: 'Minute', Metric: 'Requests', GroupBy: 'None' });
    expect(body.Series[0].Points).toHaveLength(60);
    expect(body.Totals.Count).toBeGreaterThan(0);
    expect(new Date(body.ToUtc).getTime() - new Date(body.FromUtc).getTime()).toBe(60 * 60000);
  });

  it('answers the contract 400s with a Description', () => {
    const both = get('/analytics/series', 'range=hour&fromUtc=2026-12-07T10:00:00Z&toUtc=2026-12-07T11:00:00Z');
    expect(both.status).toBe(400);
    expect(both.body.Description).toMatch(/range/);
    const gauge = get('/analytics/gauges', 'range=hour&metric=NoSuchGauge');
    expect(gauge.status).toBe(400);
    expect(gauge.body.Description).toMatch(/metric/);
  });

  it('maps the TCP session handler close reasons like TcpCloseReasons', () => {
    expect(tcpOutcome('HandlerClosed')).toBe('Clean');
    expect(tcpStatusClass('HandlerClosed')).toBe('Success');
    expect(tcpOutcome('HandlerError')).toBe('ResetOrTimeout');
    expect(tcpStatusClass('HandlerError')).toBe('ServerError');
  });

  it('marks gauge gaps with SampleCount 0 instead of zeros', () => {
    const { body } = get('/analytics/gauges', 'range=day&metric=ConnectionsOpen');
    const points = body.Series.flatMap((series) => series.Points);
    expect(points.length).toBeGreaterThan(0);
    for (const point of points.filter((entry) => entry.SampleCount === 0)) expect(point.Last ?? null).toBeNull();
  });

  it('describes its catalog, live state, and scenarios', () => {
    expect(get('/analytics/catalog', 'range=day').body).toMatchObject({ Enable: true });
    expect(get('/analytics/catalog', 'range=day', 'disabled').body.Enable).toBe(false);
    expect(get('/analytics/catalog', 'range=day', 'unavailable').status).toBe(404);
    expect(get('/analytics/series', 'range=day', 'empty').body.Totals.Count).toBe(0);
    expect(get('/analytics/live').body).toHaveProperty('OpenConnections');
    expect(MOCK_SCENARIOS).toContain('populated');
    expect(isAnalyticsPath('/analytics/series')).toBe(true);
    expect(isAnalyticsPath('/history')).toBe(false);
  });
});

describe('ApiClient analytics methods', () => {
  beforeEach(() => {
    localStorage.clear();
    global.fetch = vi.fn().mockResolvedValue({ ok: true, status: 200, text: async () => '{"FromUtc":"x","Totals":{"Count":3}}' });
  });
  afterEach(() => localStorage.clear());

  it('joins arrays and drops empty parameters', () => {
    expect(analyticsParams({ range: 'day', groupBy: 'listener', protocol: ['Http2', '', 'Tcp'], origin: '', top: 0, x: undefined })).toEqual({
      range: 'day',
      groupBy: 'listener',
      protocol: 'Http2,Tcp',
      top: 0,
    });
  });

  it.each([
    ['getAnalyticsSeries', '/analytics/series'],
    ['getAnalyticsBreakdown', '/analytics/breakdown'],
    ['getAnalyticsHistogram', '/analytics/histogram'],
    ['getAnalyticsGauges', '/analytics/gauges'],
    ['getAnalyticsCatalog', '/analytics/catalog'],
  ])('%s calls GET %s with the query and camelCases the answer', async (method, path) => {
    const client = new ApiClient('http://x:8000', 'tok');
    const result = await client[method]({ range: 'week', listener: 'web' });
    const url = new URL(global.fetch.mock.calls[0][0]);
    expect(url.pathname).toBe(`/_sb/v1.0${path}`);
    expect(Object.fromEntries(url.searchParams)).toEqual({ range: 'week', listener: 'web' });
    expect(result).toEqual({ fromUtc: 'x', totals: { count: 3 } });
  });

  it('reads live state and resets with confirm=true', async () => {
    const client = new ApiClient('http://x:8000', 'tok');
    await client.getAnalyticsLive();
    expect(new URL(global.fetch.mock.calls[0][0]).pathname).toBe('/_sb/v1.0/analytics/live');
    await client.resetAnalytics();
    const [url, init] = global.fetch.mock.calls[1];
    expect(new URL(url).pathname).toBe('/_sb/v1.0/analytics');
    expect(new URL(url).searchParams.get('confirm')).toBe('true');
    expect(init.method).toBe('DELETE');
  });

  it('answers from the mock without the network in mock mode, and throws ApiError for 4xx', async () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
    expect(analyticsMockScenario()).toBe('populated');
    const client = new ApiClient('http://x:8000', 'tok');
    const series = await client.getAnalyticsSeries({ range: 'hour', metric: 'requests' });
    expect(series.series[0].points).toHaveLength(60);
    expect(series.totals.count).toBeGreaterThan(0);
    await expect(client.getAnalyticsSeries({ range: 'hour', fromUtc: '2026-12-07T10:00:00Z', toUtc: '2026-12-07T11:00:00Z' })).rejects.toBeInstanceOf(ApiError);
    const slow = await client.enumerateSlowRequests({ page: 1, pageSize: 10 });
    expect(Array.isArray(slow.objects)).toBe(true);
    expect(global.fetch).not.toHaveBeenCalled();
  });

  it('turns mock mode off with 0', () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, '0');
    expect(analyticsMockScenario()).toBeNull();
  });
});
