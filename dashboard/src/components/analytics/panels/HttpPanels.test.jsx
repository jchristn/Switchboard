// The HTTP chart panels (AN-01, AN-02, AN-06, AN-07, AN-08, AN-09, AN-64, AN-65) and their click-through to
// Request History (AN-14), rendered inside the Analytics page from the analytics mock.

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
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../../utils/api';
import { VIEW_PANELS } from './index';
import { errorStatusFilter, statusRows } from './ErrorsPanels';
import { percentileRequest } from './LatencyPanels';
import { originSetupAverage } from '../kpis';

const t = (key, opts) => i18n.t(key, opts);

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  vi.spyOn(c, 'getAnalyticsSeries');
  vi.spyOn(c, 'getAnalyticsBreakdown');
  return c;
}

function renderAt(url) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
      </Routes>
      <LocationProbe />
    </MemoryRouter>
  );
}

const location = () => screen.getByTestId('location').textContent;
const query = () => Object.fromEntries(new URLSearchParams(location().split('?')[1] || ''));
const frame = (title) => screen.getByRole('figure', { name: title });
const seriesCalls = () => mocks.auth.apiClient.getAnalyticsSeries.mock.calls.map((call) => call[0]);
const breakdownCalls = () => mocks.auth.apiClient.getAnalyticsBreakdown.mock.calls.map((call) => call[0]);

async function chart(title) {
  const figure = await screen.findByRole('figure', { name: title });
  await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
  return figure;
}

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.apiClient = client();
});

afterEach(() => localStorage.clear());

describe('view panels', () => {
  it('registers panels for the five HTTP views', () => {
    expect(Object.keys(VIEW_PANELS)).toEqual(expect.arrayContaining(['traffic', 'protocols', 'latency', 'errors', 'throughput']));
  });

  it('AN-01 stacks requests by listener and opens a bucket in Request History', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour&endpoint=orders-api');
    const figure = await chart(t('analytics.http.byListener.title'));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', groupBy: 'listener', range: 'hour', endpoint: 'orders-api' }));
    expect(within(figure).getByText(/web \(HTTP\)/)).toBeInTheDocument();
    const buckets = within(figure).getAllByTestId('analytics-bucket');
    fireEvent.mouseDown(buckets[10]);
    fireEvent.mouseUp(buckets[10]);
    expect(location()).toMatch(/^\/dashboard\/analytics\/requests\?/);
    expect(query()).toMatchObject({ endpoint: 'orders-api' });
    expect(new Date(query().to) - new Date(query().from)).toBe(60000);
  });

  it('AN-01 zooms the whole view to a window dragged across buckets', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour');
    const figure = await chart(t('analytics.http.byListener.title'));
    const buckets = within(figure).getAllByTestId('analytics-bucket');
    fireEvent.mouseDown(buckets[5]);
    fireEvent.mouseEnter(buckets[9]);
    fireEvent.mouseUp(buckets[9]);
    expect(location()).toMatch(/^\/dashboard\/analytics\/traffic\?/);
    expect(new Date(query().to) - new Date(query().from)).toBe(5 * 60000);
  });

  it('AN-02 shows every protocol with its own label and a link to history', async () => {
    renderAt('/dashboard/analytics/protocols?range=day');
    const figure = await chart(t('analytics.http.byProtocol.title'));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ groupBy: 'protocol', top: 8 }));
    expect(within(figure).getByText(t('analytics.protocols.Grpc'))).toBeInTheDocument();
    expect(within(figure).getByRole('link', { name: t('analytics.chart.openHistory') }).getAttribute('href')).toBe('/dashboard/analytics/requests?range=day');
  });

  it('AN-07 switches to rates, splits by origin, and leaves 404 out of the chart and the click-through', async () => {
    renderAt('/dashboard/analytics/errors?range=hour');
    const title = t('analytics.http.errorRate.title');
    let figure = await chart(title);
    expect(within(figure).getByRole('link', { name: t('analytics.chart.openHistory') }).getAttribute('href')).toContain('status=4xx%2C5xx');

    fireEvent.click(within(figure).getByRole('checkbox', { name: t('analytics.http.errorRate.include404') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'errors', excludeStatus: '404' })));
    figure = frame(title);
    const href = within(figure).getByRole('link', { name: t('analytics.chart.openHistory') }).getAttribute('href');
    expect(new URLSearchParams(href.split('?')[1]).get('status')).toBe('4xx,5xx,!404');

    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.http.errorRate.rate') }));
    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'origin' } });
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'errors', groupBy: 'origin', top: 8 })));
    figure = await chart(title);
    const buckets = within(figure).getAllByTestId('analytics-bucket');
    fireEvent.mouseEnter(buckets[30]);
    expect(within(figure).getByRole('tooltip').textContent).toMatch(/%|no data/);
  });

  it('AN-07 and AN-06 are not applicable when the protocol filter names only TCP', async () => {
    renderAt('/dashboard/analytics/errors?protocol=Tcp');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.errorRate.title') });
    expect(within(figure).getByText(t('analytics.http.httpOnly'))).toBeInTheDocument();
    expect(within(frame(t('analytics.http.status.title'))).getByText(t('analytics.http.httpOnly'))).toBeInTheDocument();
  });

  it('AN-06 splits origin responses from Switchboard responses and links each code to history', async () => {
    renderAt('/dashboard/analytics/errors?range=day&listener=web');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.status.title') });
    const links = await within(figure).findAllByTestId('analytics-bar-link');
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'statusCode', source: 'Origin', listener: 'web' }));
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'source', source: expect.stringContaining('NoRoute') }));
    const notFound = links.find((link) => link.textContent.startsWith('404'));
    expect(notFound.getAttribute('href')).toBe('/dashboard/analytics/requests?range=day&listener=web&status=404');
    expect(within(figure).getByText(t('analytics.http.status.sources'))).toBeInTheDocument();

    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.http.status.byClass') }));
    const classLinks = within(figure).getAllByTestId('analytics-bar-link').map((link) => link.textContent);
    expect(classLinks).toEqual(expect.arrayContaining(['2xx', '4xx', '5xx']));
  });

  it('AN-08 and AN-64 draw every percentile, then follow the toolbar percentile when split', async () => {
    renderAt('/dashboard/analytics/latency?range=hour&pct=p999');
    const title = t('analytics.http.latency.totalTitle');
    let figure = await chart(title);
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'latency', latency: 'total', percentiles: 'p50,p95,p99,p999,avg' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'latency', latency: 'ttfb', percentiles: 'p50,p95,p99,p999,avg' }));
    for (const pct of ['p50', 'p95', 'p99', 'p999', 'avg']) expect(within(figure).getByText(t(`analytics.percentiles.${pct}`))).toBeInTheDocument();

    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'endpoint' } });
    await waitFor(() =>
      expect(seriesCalls()).toContainEqual(expect.objectContaining({ latency: 'total', groupBy: 'endpoint', percentiles: 'p999' }))
    );
    figure = await chart(title);
    expect(within(figure).getByText('orders-api')).toBeInTheDocument();

    expect(seriesCalls()).toContainEqual(expect.objectContaining({ latency: 'origin', percentiles: 'p999' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ latency: 'overhead', percentiles: 'p999' }));
    await chart(t('analytics.http.latency.splitTitle', { pct: t('analytics.percentiles.p999') }));
  });

  it('AN-65 shows origin connection setup, says client setup is not measured (AD19), and new against reused', async () => {
    renderAt('/dashboard/analytics/latency?range=hour&endpoint=orders-api');
    const origin = await chart(t('analytics.http.setup.originTitle'));
    await chart(t('analytics.http.setup.reuseTitle'));
    const client = screen.getByRole('figure', { name: t('analytics.http.setup.clientTitle') });
    expect(within(client).getByTestId('client-setup-not-measured')).toHaveTextContent(t('analytics.http.setup.clientNotMeasured'));
    expect(within(client).queryByText(t('analytics.http.setup.none'))).toBeNull();
    for (const kind of ['originPoolWait', 'originDns', 'originConnect', 'originTls']) {
      const call = seriesCalls().find((entry) => entry.latency === kind);
      expect(call, kind).toBeTruthy();
      expect(call.endpoint, kind).toBeUndefined();
    }
    for (const kind of ['clientTls', 'clientFirstRequest']) expect(seriesCalls().find((entry) => entry.latency === kind), kind).toBeUndefined();
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'counter', counter: 'OriginConnectionsNew' }));
    expect(within(origin).getByText(/HTTP\/3 origin connections are not in/)).toBeInTheDocument();
    expect(within(origin).getByText(/Not narrowed by Endpoint/)).toBeInTheDocument();
  });

  it('AN-09 stacks bytes in and out per second and switches between listener and protocol', async () => {
    renderAt('/dashboard/analytics/throughput?range=hour');
    const bytesIn = await chart(t('analytics.http.throughput.bytesInTitle'));
    await chart(t('analytics.http.throughput.bytesOutTitle'));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'bytesIn', groupBy: 'listener' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'bytesOut', groupBy: 'listener' }));
    fireEvent.click(within(bytesIn).getByRole('radio', { name: t('analytics.filters.protocol') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'bytesIn', groupBy: 'protocol' })));
    await waitFor(() => expect(within(frame(t('analytics.http.throughput.bytesInTitle'))).getByText(t('analytics.protocols.Tcp'))).toBeInTheDocument());
  });

  it('shows the empty state when nothing was recorded', async () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'empty');
    renderAt('/dashboard/analytics/traffic');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.byListener.title') });
    await waitFor(() => expect(within(figure).getByText(t('analytics.empty.noDataTitle'))).toBeInTheDocument());
  });

  it('shows the error state with a retry when a request fails', async () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'error');
    renderAt('/dashboard/analytics/protocols');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.byProtocol.title') });
    await waitFor(() => expect(within(figure).getByRole('alert')).toBeInTheDocument());
  });

  it('offers the data table behind a chart', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour');
    const figure = await chart(t('analytics.http.byListener.title'));
    fireEvent.click(within(figure).getByRole('button', { name: t('analytics.chart.showTable') }));
    expect(within(figure).getByRole('columnheader', { name: t('analytics.panel.bucket') })).toBeInTheDocument();
    expect(within(figure).getAllByRole('row').length).toBe(61);
  });
});

describe('panel helpers', () => {
  it('builds the status filter for the error click-through', () => {
    expect(errorStatusFilter('', false)).toBe('4xx,5xx');
    expect(errorStatusFilter('', true)).toBe('4xx,5xx,!404');
    expect(errorStatusFilter('ServerError', true)).toBe('5xx');
    expect(errorStatusFilter('Success', false)).toBe('');
  });

  it('merges origin and Switchboard status codes, by code or by class', () => {
    const origin = { rows: [{ value: '200', count: 10 }, { value: '404', count: 2 }, { value: '(none)', count: 4 }] };
    const switchboard = { rows: [{ value: '404', count: 1 }, { value: '503', count: 3 }, { value: null, other: true, count: 1 }] };
    expect(statusRows(origin, switchboard, false)).toEqual([
      { key: '200', origin: 10, switchboard: 0, total: 10 },
      { key: '404', origin: 2, switchboard: 1, total: 3 },
      { key: '503', origin: 0, switchboard: 3, total: 3 },
      { key: '(other)', origin: 0, switchboard: 1, total: 1 },
    ]);
    expect(statusRows(origin, switchboard, true).map((row) => [row.key, row.total])).toEqual([
      ['2xx', 10],
      ['4xx', 3],
      ['5xx', 3],
      ['(other)', 1],
    ]);
  });

  it('keeps latency charts to HTTP protocols', () => {
    expect(percentileRequest({ range: 'day', protocol: 'Tcp', pct: 'p99' }, 'total')).toBeNull();
    expect(percentileRequest({ range: 'day', protocol: 'Tcp,Http2', pct: 'p99' }, 'total')[1]).toMatchObject({ protocol: 'Http2' });
  });

  it('averages a new origin connection from DNS, connect, and the TLS share (AN-67)', () => {
    const summary = (count, avg) => ({ totals: { latency: { count, avg } } });
    expect(originSetupAverage(summary(10, 0.5), summary(10, 1), summary(5, 4))).toBeCloseTo(3.5);
    expect(originSetupAverage(summary(0, null), summary(0, null), null)).toBeNull();
  });
});
