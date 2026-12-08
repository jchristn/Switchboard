// The Origins and Hotspots panels, the entity Analytics tabs, and the Overview listener strip on the populated
// mock: the requests they send (filters, percentile, ordering), click-through to the history tab, and filter
// buttons that write the URL.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route, useLocation } from 'react-router-dom';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import EntityAnalytics from './EntityAnalytics';
import ListenerKpiStrip from './ListenerKpiStrip';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../../utils/api';
import { page } from '../../../test/enumeration';

const t = (key, opts) => i18n.t(key, opts);

const HEALTH = [
  { identifier: 'web-1', type: 'Http', isHealthy: true, draining: false, latencyEwmaMs: 12.5 },
  { identifier: 'web-2', type: 'Http', isHealthy: false, draining: false },
  { identifier: 'web-3', type: 'Http', isHealthy: true, draining: false, ejectedUntilUtc: new Date(Date.now() + 60000).toISOString() },
  { identifier: 'redis-a', type: 'Tcp', isHealthy: true, draining: false, tcpConnections: 7 },
];

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

const location = () => screen.getByTestId('location').textContent;
const query = () => Object.fromEntries(new URLSearchParams(location().split('?')[1] || ''));

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  c.enumerateOriginsHealth = vi.fn().mockResolvedValue(page(HEALTH, { maxResults: 100, totalRecords: HEALTH.length }));
  vi.spyOn(c, 'getAnalyticsSeries');
  vi.spyOn(c, 'getAnalyticsBreakdown');
  vi.spyOn(c, 'getAnalyticsGauges');
  return c;
}

function renderAt(url, element = <AnalyticsView />) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/dashboard/analytics/:view" element={element} />
        <Route path="*" element={element} />
      </Routes>
      <LocationProbe />
    </MemoryRouter>
  );
}

const frame = (titleKey) => screen.findByRole('figure', { name: t(titleKey) });
const calls = (spy) => spy.mock.calls.map(([params]) => params);

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.apiClient = client();
});

afterEach(() => {
  localStorage.clear();
  vi.restoreAllMocks();
});

describe('Origins view (AN-11, AN-18, AN-19)', () => {
  it('renders the timeline, both load tables, and latency by origin with the EWMA', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    const timeline = await frame('analyticsSurfaces.timeline.title');
    await waitFor(() => expect(within(timeline).getByRole('group', { name: t('analyticsSurfaces.timeline.title') })).toBeTruthy());

    const http = await frame('analyticsSurfaces.load.titleHttp');
    await waitFor(() => expect(within(http).getAllByText('web-1').length).toBeGreaterThan(0));
    // Live state: web-2 fails its checks, web-3 is ejected until a time in the future.
    await waitFor(() => expect(within(http).getAllByText(t('analyticsSurfaces.states.Unhealthy')).length).toBeGreaterThan(0));
    expect(within(http).getAllByText(t('analyticsSurfaces.states.Ejected')).length).toBeGreaterThan(0);

    const tcp = await frame('analyticsSurfaces.load.titleTcp');
    await waitFor(() => expect(within(tcp).getAllByText('redis-a').length).toBeGreaterThan(0));

    const latency = await frame('analyticsSurfaces.latency.title');
    await waitFor(() => expect(within(latency).getByRole('group')).toBeTruthy());
    await waitFor(() => expect(within(latency).getByText(t('analyticsSurfaces.columns.ewma'))).toBeTruthy());
    await waitFor(() => expect(latency.textContent).toMatch(/12\.5\s?ms/));
    const breakdowns = calls(mocks.auth.apiClient.getAnalyticsBreakdown);
    expect(breakdowns).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'origin', latency: 'origin', orderBy: 'p99' })]));
    expect(calls(mocks.auth.apiClient.getAnalyticsGauges)).toEqual(
      expect.arrayContaining([expect.objectContaining({ groupBy: 'origin', metric: expect.stringContaining('OriginEjected') })])
    );
  });

  it('follows the toolbar percentile in the latency chart and table', async () => {
    renderAt('/dashboard/analytics/origins?range=day&pct=p50');
    await frame('analyticsSurfaces.latency.title');
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsSeries)).toEqual(
        expect.arrayContaining([expect.objectContaining({ metric: 'latency', latency: 'origin', groupBy: 'origin', percentiles: 'p50' })])
      )
    );
    expect(calls(mocks.auth.apiClient.getAnalyticsBreakdown)).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'origin', orderBy: 'p50' })]));
  });

  it('switches the latency chart to TCP dial time', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    const latency = await frame('analyticsSurfaces.latency.title');
    fireEvent.click(within(latency).getByRole('radio', { name: t('analyticsSurfaces.latency.kindTcp') }));
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsSeries)).toEqual(
        expect.arrayContaining([expect.objectContaining({ metric: 'latency', latency: 'tcpOriginConnect', groupBy: 'origin' })])
      )
    );
  });

  it('narrows the view to an origin from the load table', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    const http = await frame('analyticsSurfaces.load.titleHttp');
    const button = await within(http).findByRole('button', { name: 'web-1' });
    fireEvent.click(button);
    await waitFor(() => expect(query()).toMatchObject({ origin: 'web-1' }));
  });

  it('opens a timeline bucket in the requests tab', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    const timeline = await frame('analyticsSurfaces.timeline.title');
    const chart = await within(timeline).findByRole('group', { name: t('analyticsSurfaces.timeline.title') });
    const buckets = chart.querySelectorAll('[tabindex]');
    expect(buckets.length).toBeGreaterThan(10);
    fireEvent.keyDown(buckets[3], { key: 'Enter' });
    await waitFor(() => expect(location()).toMatch(/^\/dashboard\/analytics\/requests\?/));
    expect(query().from).toBeTruthy();
    expect(query().to).toBeTruthy();
  });

  it('asks the gauges only for origins that served the traffic when an endpoint filter is set', async () => {
    renderAt('/dashboard/analytics/origins?range=day&endpoint=storefront-api');
    await frame('analyticsSurfaces.timeline.title');
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsGauges)).toEqual(
        expect.arrayContaining([expect.objectContaining({ metric: expect.stringContaining('OriginHealthy'), origin: expect.stringMatching(/web-/) })])
      )
    );
  });
});

describe('Hotspots view (AN-10)', () => {
  it('lists HTTP and TCP endpoints, sorts on the server, filters, and links to records', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day');
    const http = await frame('analyticsSurfaces.top.titleHttp');
    const name = await within(http).findByRole('button', { name: 'storefront-api' });
    const tcp = await frame('analyticsSurfaces.top.titleTcp');
    await waitFor(() => expect(within(tcp).getAllByText('redis-primary').length).toBeGreaterThan(0));

    const records = within(http).getAllByRole('link', { name: t('analyticsSurfaces.openRecords') });
    const href = records.map((link) => link.getAttribute('href')).find((h) => h.includes('endpoint=storefront-api'));
    expect(href).toMatch(/^\/dashboard\/analytics\/requests\?/);

    fireEvent.click(within(http).getByRole('button', { name: new RegExp(`^${t('analyticsSurfaces.columns.errors')}`) }));
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsBreakdown)).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'endpoint', orderBy: 'errors' })]))
    );

    fireEvent.click(name);
    await waitFor(() => expect(query()).toMatchObject({ endpoint: 'storefront-api' }));
  });

  it('orders the latency column by the toolbar percentile', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day&pct=p95');
    const tcp = await frame('analyticsSurfaces.top.titleTcp');
    const header = await within(tcp).findByRole('button', { name: new RegExp(t('analyticsSurfaces.top.duration', { pct: t('analytics.percentiles.p95') })) });
    fireEvent.click(header);
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsBreakdown)).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'tcpEndpoint', orderBy: 'p95' })]))
    );
  });

  it('keeps the sorted column in the URL and opens a link with it sorted (AN-38)', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day');
    const http = await frame('analyticsSurfaces.top.titleHttp');
    fireEvent.click(await within(http).findByRole('button', { name: new RegExp(t('analyticsSurfaces.columns.errors')) }));
    await waitFor(() => expect(query()['top-http.sort']).toBe('errors'));
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsBreakdown)).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'endpoint', orderBy: 'errors' })]))
    );
  });

  it('opens a link sorted by the latency column at the toolbar percentile', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day&pct=p50&top-tcp.sort=latency');
    await frame('analyticsSurfaces.top.titleTcp');
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsBreakdown)).toEqual(expect.arrayContaining([expect.objectContaining({ groupBy: 'tcpEndpoint', orderBy: 'p50' })]))
    );
  });
});

describe('Entity Analytics tabs (AN-12, AN-13, AN-26)', () => {
  const cases = [
    ['endpoint', 'storefront-api', 'traffic'],
    ['origin', 'web-1', 'origins'],
    ['tcpEndpoint', 'redis-primary', 'tcp'],
  ];

  it.each(cases)('scopes every request to the %s and links to its Analytics view', async (kind, id, view) => {
    renderAt('/dashboard/x', <EntityAnalytics kind={kind} identifier={id} />);
    await screen.findByTestId(`entity-analytics-${kind}`);
    await waitFor(() => expect(mocks.auth.apiClient.getAnalyticsSeries).toHaveBeenCalled());
    await waitFor(() => expect(mocks.auth.apiClient.getAnalyticsBreakdown).toHaveBeenCalled());
    for (const params of [...calls(mocks.auth.apiClient.getAnalyticsSeries), ...calls(mocks.auth.apiClient.getAnalyticsBreakdown)]) {
      expect(params[kind]).toBe(id);
    }
    const link = screen.getByRole('link', { name: t('analyticsSurfaces.entity.openPage') });
    expect(link.getAttribute('href')).toBe(`/dashboard/analytics/${view}?${kind}=${id}&range=day`);
  });

  it.each([
    ['listener', 'web', 'traffic'],
    ['tcpListener', 'redis', 'tcp'],
  ])('scopes every request of the %s tab (AN-27) to the listener and links to its Analytics view', async (kind, id, view) => {
    renderAt('/dashboard/x', <EntityAnalytics kind={kind} identifier={id} />);
    await screen.findByTestId(`entity-analytics-${kind}`);
    await waitFor(() => expect(mocks.auth.apiClient.getAnalyticsSeries).toHaveBeenCalled());
    await waitFor(() => expect(mocks.auth.apiClient.getAnalyticsBreakdown).toHaveBeenCalled());
    await waitFor(() => expect(mocks.auth.apiClient.getAnalyticsGauges).toHaveBeenCalled());
    const all = [
      ...calls(mocks.auth.apiClient.getAnalyticsSeries),
      ...calls(mocks.auth.apiClient.getAnalyticsBreakdown),
      ...calls(mocks.auth.apiClient.getAnalyticsGauges),
    ];
    for (const params of all) expect(params.listener).toBe(id);
    const link = screen.getByRole('link', { name: t('analyticsSurfaces.entity.openPage') });
    expect(link.getAttribute('href')).toBe(`/dashboard/analytics/${view}?listener=${id}&range=day`);
    // The concurrency and churn charts are on both tabs.
    expect(await screen.findAllByRole('figure')).not.toHaveLength(0);
  });

  it('follows its own percentile selector', async () => {
    renderAt('/dashboard/x', <EntityAnalytics kind="endpoint" identifier="storefront-api" />);
    const select = await screen.findByRole('combobox');
    fireEvent.change(select, { target: { value: 'p999' } });
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsSeries)).toEqual(expect.arrayContaining([expect.objectContaining({ metric: 'latency', percentiles: 'p999' })]))
    );
    expect(screen.getByRole('link', { name: t('analyticsSurfaces.entity.openPage') }).getAttribute('href')).toContain('pct=p999');
  });
});

describe('Origin connection pressure (AN-29)', () => {
  it('charts active requests per HTTP origin with a table of peaks against the limits, and switches measure', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    const figure = await frame('analyticsSurfaces.pressure.title');
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsGauges)).toEqual(
        expect.arrayContaining([expect.objectContaining({ metric: 'OriginActiveRequests,OriginPendingRequests', groupBy: 'origin' })])
      )
    );
    await waitFor(() => expect(within(figure).getAllByRole('columnheader', { name: new RegExp(t('analyticsSurfaces.pressure.thresholdColumn')) }).length).toBe(1));
    const pending = within(figure).getByRole('radio', { name: t('analyticsSurfaces.pressure.pending') });
    fireEvent.click(pending);
    await waitFor(() => expect(pending.getAttribute('aria-checked')).toBe('true'));
  });

  it('asks for the origins that served a listener under a listener filter', async () => {
    renderAt('/dashboard/analytics/origins?range=day&listener=web');
    await frame('analyticsSurfaces.pressure.title');
    await waitFor(() =>
      expect(calls(mocks.auth.apiClient.getAnalyticsGauges)).toEqual(
        expect.arrayContaining([expect.objectContaining({ metric: 'OriginActiveRequests,OriginPendingRequests', origin: expect.any(String) })])
      )
    );
  });
});

describe('Overview listener strip (AN-03)', () => {
  it('shows one tile per listener and opens Analytics filtered to it', async () => {
    renderAt('/dashboard', <ListenerKpiStrip />);
    await waitFor(() => expect(screen.getAllByTestId('listener-tile').length).toBe(5));
    const redis = screen.getAllByTestId('listener-tile').find((tile) => tile.dataset.listener === 'redis');
    expect(redis.textContent).toContain('conn/s');
    fireEvent.click(within(redis).getByRole('button'));
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/tcp?range=hour&listener=redis'));

    const web = screen.getAllByTestId('listener-tile').find((tile) => tile.dataset.listener === 'web');
    fireEvent.click(within(web).getByRole('button'));
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/traffic?range=hour&listener=web'));
  });
});
