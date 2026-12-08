// The wave C HTTP panels (AN-43, AN-46, AN-47, AN-49, AN-50, AN-51, AN-54, AN-59) rendered inside the Analytics
// page from the analytics mock, with their helpers: sketch rows, size percentiles from power-of-two bins, the gRPC
// status order, and the TLS listener split.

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
import { sketchRows, statusCounted, unattributed } from './TopValuesPanels';
import { averageSize, binPercentile } from './BodySizePanels';
import { grpcRows } from './StreamPanels';
import { listenerTlsRows, tlsListenerFilter, tlsListenerIds, tlsShare } from './ClientTlsPanels';
import { savedShare } from './CompressionPanels';

const t = (key, opts) => i18n.t(key, opts);

const LISTENERS = {
  objects: [
    { id: 'web', type: 'Http', tls: false },
    { id: 'web-tls', type: 'Http', tls: true },
    { id: 'grpc', type: 'Http', tls: true },
    { id: 'redis', type: 'Tcp', tls: false },
  ],
  totalRecords: 4,
};

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  vi.spyOn(c, 'getAnalyticsSeries');
  vi.spyOn(c, 'getAnalyticsBreakdown');
  vi.spyOn(c, 'getAnalyticsHistogram');
  vi.spyOn(c, 'getAnalyticsGauges');
  vi.spyOn(c, 'enumerateListeners').mockResolvedValue(LISTENERS);
  vi.spyOn(c, 'getAcmeStatus').mockResolvedValue({ enabled: false });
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
const breakdownCalls = () => mocks.auth.apiClient.getAnalyticsBreakdown.mock.calls.map((call) => call[0]);
const seriesCalls = () => mocks.auth.apiClient.getAnalyticsSeries.mock.calls.map((call) => call[0]);
const histogramCalls = () => mocks.auth.apiClient.getAnalyticsHistogram.mock.calls.map((call) => call[0]);

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.apiClient = client();
});

afterEach(() => localStorage.clear());

describe('wave C HTTP helpers', () => {
  it('reads size percentiles from power-of-two bins as upper bounds', () => {
    const bins = [
      { lowerBound: 0, upperBound: 1, count: 50 },
      { lowerBound: 1, upperBound: 1024, count: 0 },
      { lowerBound: 1024, upperBound: 2048, count: 45 },
      { lowerBound: 1048576, upperBound: 2097152, count: 5 },
    ];
    expect(binPercentile(bins, 'p50')).toBe(1);
    expect(binPercentile(bins, 'p95')).toBe(2048);
    expect(binPercentile(bins, 'p99')).toBe(2097152);
    expect(binPercentile(bins, 'max')).toBe(2097152);
    expect(binPercentile([], 'p50')).toBeNull();
    expect(averageSize({ rows: [{ count: 2, bytesIn: 10, bytesOut: 300 }, { count: 2, bytesIn: 0, bytesOut: 100 }] }, 'responseBytes')).toBe(100);
    expect(averageSize({ rows: [] }, 'requestBytes')).toBeNull();
  });

  it('builds sketch rows with (other) and the requests no credential took', () => {
    const breakdown = {
      totalCount: 10,
      rows: [
        { value: 'okhttp', count: 6, sharePercent: 60, clientErrorCount: 1, serverErrorCount: 1, errorRate: 0.33 },
        { value: null, other: true, count: 2, sharePercent: 20 },
        { value: 'gone', count: 0 },
      ],
    };
    const rows = sketchRows(breakdown);
    expect(rows.map((row) => row.key)).toEqual(['okhttp', '(other)']);
    expect(rows[0]).toMatchObject({ errors: 2, share: 0.6 });
    expect(unattributed(breakdown)).toBe(2);
    expect(statusCounted(breakdown)).toBe(true);
    expect(statusCounted({ rows: [{ value: 'localhost', count: 9, successCount: 0, clientErrorCount: 0, serverErrorCount: 0 }] })).toBe(false);
  });

  it('orders gRPC statuses by code with (other) last', () => {
    const rows = grpcRows({ rows: [{ value: 'NOT_FOUND', count: 2 }, { other: true, count: 1 }, { value: 'OK', count: 5 }, { value: 'UNAVAILABLE', count: 1 }] });
    expect(rows.map((row) => row.key)).toEqual(['OK', 'NOT_FOUND', 'UNAVAILABLE', '(other)']);
    expect(rows[0].ok).toBe(true);
  });

  it('splits listeners into TLS and plain and narrows the version filter to TLS listeners', () => {
    expect(tlsListenerIds(LISTENERS)).toEqual(['web-tls', 'grpc']);
    expect(tlsListenerFilter(['edge', 'api-tls'], '')).toBe('edge,api-tls');
    expect(tlsListenerFilter(['edge', 'api-tls'], 'EDGE,web')).toBe('edge');
    expect(tlsListenerFilter(['edge'], 'web')).toBeNull();
    const rows = listenerTlsRows({ rows: [{ value: 'web', count: 3 }, { value: 'WEB-TLS', count: 1 }, { value: 'gone', count: 1 }] }, LISTENERS);
    expect(rows.map((row) => row.kind)).toEqual(['plain', 'tls', 'unknown']);
    expect(tlsShare(rows)).toBeCloseTo(0.2);
    expect(savedShare(250, 1000)).toBe(0.25);
    expect(savedShare(5, 0)).toBeNull();
  });
});

describe('wave C HTTP panels', () => {
  it('AN-43 lists top hosts as estimated counts', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day&listener=web');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.hosts.title') });
    await within(figure).findByText('shop.example.com');
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'host', listener: 'web', top: 20 }));
    expect(within(figure).getByText(/Estimated: counted with a bounded sketch/)).toBeInTheDocument();
  });

  it('AN-49 switches between address, User-Agent, and credential', async () => {
    renderAt('/dashboard/analytics/hotspots?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.clients.title') });
    await within(figure).findByText('203.0.113.7');
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsBreakdowns.clients.userAgent') }));
    await within(figure).findByText('okhttp');
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsBreakdowns.clients.credential') }));
    await within(figure).findByText('storefront-web');
    for (const groupBy of ['clientIp', 'userAgent', 'credential']) expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy }));
    expect(within(figure).getByText(/personal data/)).toBeInTheDocument();
  });

  it('AN-49 says client capture is off instead of an empty table', async () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'noClients');
    renderAt('/dashboard/analytics/hotspots?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.clients.title') });
    await within(figure).findByText(t('analyticsBreakdowns.clients.notCaptured'));
    // Hosts are not client identities and stay counted.
    await within(screen.getByRole('figure', { name: t('analyticsBreakdowns.hosts.title') })).findByText('shop.example.com');
  });

  it('AN-46 draws the size distribution, follows the toolbar percentile, and switches direction', async () => {
    renderAt('/dashboard/analytics/throughput?range=hour&pct=p999');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.sizes.title') });
    await waitFor(() => expect(within(figure).getByRole('group', { name: new RegExp(t('analyticsBreakdowns.sizes.responseBytes')) })).toBeInTheDocument());
    expect(histogramCalls()).toContainEqual(expect.objectContaining({ measure: 'responseBytes', protocol: 'Http11,Http2,Http3,Sse,Grpc' }));
    const stats = within(figure).getByLabelText(t('analyticsBreakdowns.sizes.statsLabel'));
    for (const pct of ['p50', 'p95', 'p99', 'p999', 'avg']) expect(within(stats).getByText(t(`analytics.percentiles.${pct}`))).toBeInTheDocument();
    expect(stats.querySelector('[data-active]').textContent).toMatch(t('analytics.percentiles.p999'));
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsBreakdowns.sizes.requestBytes') }));
    await waitFor(() => expect(histogramCalls()).toContainEqual(expect.objectContaining({ measure: 'requestBytes' })));
    await screen.findByRole('figure', { name: t('analyticsBreakdowns.sizes.byEndpointTitle') });
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'endpoint', orderBy: 'bytes' }));
  });

  it('AN-59 counts large bodies and opens a bucket in Request History', async () => {
    renderAt('/dashboard/analytics/throughput?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.large.title') });
    await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'counter', counter: 'LargeRequestBodies' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'counter', counter: 'LargeResponseBodies' }));
    expect(within(figure).getByText(/threshold 100 MB|threshold 100 MiB/)).toBeInTheDocument();
    const buckets = within(figure).getAllByTestId('analytics-bucket');
    fireEvent.mouseDown(buckets[10]);
    fireEvent.mouseUp(buckets[10]);
    expect(location()).toMatch(/^\/dashboard\/analytics\/requests\?/);
  });

  it('AN-51 shows SSE streams and events, and is not applicable without SSE in the protocol filter', async () => {
    const view = renderAt('/dashboard/analytics/protocols?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.sse.title') });
    await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', protocol: 'Sse' }));
    expect(mocks.auth.apiClient.getAnalyticsGauges.mock.calls.map((call) => call[0])).toContainEqual(expect.objectContaining({ metric: 'SseStreamsOpen' }));
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsBreakdowns.sse.modeEvents') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'counter', counter: 'SseEventsRelayed' })));
    await screen.findByRole('figure', { name: t('analyticsBreakdowns.sse.duration.title') });
    view.unmount();

    renderAt('/dashboard/analytics/protocols?range=hour&protocol=Http11');
    const narrowed = await screen.findByRole('figure', { name: t('analyticsBreakdowns.sse.title') });
    expect(within(narrowed).getByText(t('analyticsBreakdowns.sse.notApplicable'))).toBeInTheDocument();
  });

  it('AN-50 lists gRPC status codes with OK first', async () => {
    renderAt('/dashboard/analytics/errors?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.grpc.title') });
    await within(figure).findByText('NOT_FOUND');
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'grpcStatus', protocol: 'Grpc' }));
    const names = [...figure.querySelectorAll('.sb-an-bars__name')].map((node) => node.textContent);
    expect(names[0]).toBe('OK');
    expect(within(figure).getByText(/not OK: /)).toBeInTheDocument();
  });

  it('AN-47 counts compression and bytes saved', async () => {
    renderAt('/dashboard/analytics/policies?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.compression.title') });
    await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
    for (const counter of ['ResponsesCompressed', 'RequestsDecompressed', 'CompressionBytesSaved']) {
      expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'counter', counter }));
    }
    const saved = await screen.findByRole('figure', { name: t('analyticsBreakdowns.compression.savedTitle') });
    await waitFor(() => expect(within(saved).getByText(/saved, .* of response bytes/)).toBeInTheDocument());
  });

  it('AN-54 splits requests by TLS listener, shows the negotiated version, and states what is not measured', async () => {
    renderAt('/dashboard/analytics/security?range=day');
    const note = await screen.findByTestId('client-tls-not-measured');
    expect(note.textContent).toMatch(/TLS handshakes, handshake failures, TLS versions, cipher suites, mutual TLS failures/);
    const figure = await screen.findByRole('figure', { name: t('analyticsBreakdowns.tls.title') });
    await waitFor(() => expect(within(figure).getAllByText(`(${t('analyticsBreakdowns.tls.tls')})`).length).toBeGreaterThan(0));
    expect(within(figure).getAllByText(`(${t('analyticsBreakdowns.tls.plain')})`).length).toBeGreaterThan(0);
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'clientHttpVersion', listener: 'web-tls,grpc' }));
    // No handshake counter is asked for, and the KPI tiles say not measured instead of showing a zero.
    expect(seriesCalls().some((call) => /Tls/.test(call.counter ?? ''))).toBe(false);
    expect(screen.getAllByText(t('analyticsBreakdowns.tls.kpiNotMeasured'))).toHaveLength(2);
    await screen.findByRole('figure', { name: t('analyticsBreakdowns.tls.versionsTitle') });
  });
});
