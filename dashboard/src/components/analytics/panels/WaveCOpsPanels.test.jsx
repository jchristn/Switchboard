// The wave C operations panels (AN-48 history capture, AN-53 PROXY v2 usage, AN-58 DNS instance changes) inside the
// Analytics page from the analytics mock, their click-through (AN-14), and the AN-52 Management API usage panel in
// the Management API tab against stubbed management routes.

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
import ManagementUsagePanel, { usageLabel } from './ManagementUsagePanel';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../../utils/api';
import { VIEW_PANELS } from './index';
import { writtenShare } from './HistoryCapturePanel';
import { dnsRows, totalsByOrigin } from './DnsChangesPanel';

const t = (key, opts) => i18n.t(key, opts);

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  vi.spyOn(c, 'getAnalyticsSeries');
  vi.spyOn(c, 'getAnalyticsGauges');
  vi.spyOn(c, 'enumerateOriginsHealth').mockResolvedValue({
    objects: [
      {
        identifier: 'api',
        hostname: 'api.internal',
        instanceCount: 3,
        instances: [{ isHealthy: true }, { isHealthy: true }, { isHealthy: false }],
      },
      { identifier: 'plain', hostname: '10.0.0.9', instanceCount: 0, instances: null },
    ],
    totalRecords: 2,
  });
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
const seriesCalls = () => mocks.auth.apiClient.getAnalyticsSeries.mock.calls.map((call) => call[0]);
const counterCall = (counter, extra = {}) => expect.objectContaining({ metric: 'counter', counter, ...extra });

async function chart(title) {
  const figure = await screen.findByRole('figure', { name: title });
  await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
  return figure;
}

function clickBucket(figure, index = 10) {
  const buckets = within(figure).getAllByTestId('analytics-bucket');
  fireEvent.mouseDown(buckets[index]);
  fireEvent.mouseUp(buckets[index]);
}

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.apiClient = client();
});

afterEach(() => localStorage.clear());

describe('wave C operations panels', () => {
  it('adds the panels to the Instances, TCP, and Origins views', () => {
    expect(Object.keys(VIEW_PANELS)).toEqual(expect.arrayContaining(['instances', 'tcp', 'origins']));
  });

  it('AN-48 draws the four history outcomes, splits by TCP endpoint, and reads the queue gauge', async () => {
    renderAt('/dashboard/analytics/instances?range=day&listener=web');
    const figure = await chart(t('analyticsOps.history.title'));
    for (const name of ['HistoryWritten', 'HistorySampledOut', 'HistoryDropped', 'HistoryDisabled']) {
      expect(seriesCalls()).toContainEqual(counterCall(name, { range: 'day', listener: 'web' }));
      expect(within(figure).getAllByText(t(`analyticsOps.history.counters.${name}`)).length).toBeGreaterThan(0);
    }
    expect(within(figure).getByText(/of the offered rows written/)).toBeInTheDocument();
    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'tcpEndpoint' } });
    await waitFor(() => expect(seriesCalls()).toContainEqual(counterCall('HistoryWritten', { groupBy: 'tcpEndpoint', top: 8 })));

    await chart(t('analyticsOps.history.queue.title'));
    expect(mocks.auth.apiClient.getAnalyticsGauges).toHaveBeenCalledWith(expect.objectContaining({ metric: 'HistoryQueueDepth' }));
    const queue = screen.getByRole('figure', { name: t('analyticsOps.history.queue.title') });
    // The gauge has no listener dimension, so the chart says the filter does not narrow it.
    expect(within(queue).getByText(/Not narrowed by Listener/)).toBeInTheDocument();
  });

  it('AN-48 bars group by listener and open the matching history', async () => {
    renderAt('/dashboard/analytics/instances?range=day');
    const figure = await screen.findByRole('figure', { name: t('analyticsOps.history.barsTitle') });
    const links = await within(figure).findAllByTestId('analytics-bar-link');
    expect(seriesCalls()).toContainEqual(counterCall('HistorySampledOut', { groupBy: 'listener', top: 20 }));
    expect(links[0].getAttribute('href')).toMatch(/^\/dashboard\/analytics\/requests\?/);
  });

  it('AN-53 counts PROXY v2 connections per TCP endpoint and opens them in TCP Sessions', async () => {
    renderAt('/dashboard/analytics/tcp?range=day');
    const figure = await chart(t('analyticsOps.proxy.title'));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', protocol: 'TcpProxyV2', groupBy: 'tcpEndpoint' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', protocol: 'Tcp,TcpProxyV2' }));
    expect(within(figure).getByText(/of TCP connections/)).toBeInTheDocument();
    clickBucket(figure);
    expect(location()).toMatch(/^\/dashboard\/analytics\/tcp-sessions\?/);
    expect(new Date(query().to) - new Date(query().from)).toBeGreaterThan(0);
  });

  it('AN-53 header bytes are bytes, split by origin, with the average per connection', async () => {
    renderAt('/dashboard/analytics/tcp?range=day');
    const figure = await chart(t('analyticsOps.proxy.bytesTitle'));
    expect(seriesCalls()).toContainEqual(counterCall('ProxyV2HeaderBytes', { range: 'day' }));
    expect(within(figure).getByText(/per connection on average/)).toBeInTheDocument();
    expect(within(figure).getByText(/Header bytes \d[\d.,]* ?(B|KB|MB|bytes)/)).toBeInTheDocument();
    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'origin' } });
    await waitFor(() => expect(seriesCalls()).toContainEqual(counterCall('ProxyV2HeaderBytes', { groupBy: 'origin', top: 8 })));
  });

  it('AN-53 is not applicable when the protocol filter is HTTP only', async () => {
    renderAt('/dashboard/analytics/tcp?range=day&protocol=Http11');
    const figure = await screen.findByRole('figure', { name: t('analyticsOps.proxy.title') });
    expect(within(figure).getByText(t('analyticsOps.proxy.notApplicable'))).toBeInTheDocument();
  });

  it('AN-58 draws DNS changes per origin and lists expanded origins with their live instances', async () => {
    renderAt('/dashboard/analytics/origins?range=day');
    await chart(t('analyticsOps.dns.title'));
    for (const name of ['DnsAddressesAdded', 'DnsAddressesRemoved', 'DnsResolutionFailures']) {
      expect(seriesCalls()).toContainEqual(counterCall(name, { range: 'day' }));
      expect(seriesCalls()).toContainEqual(counterCall(name, { groupBy: 'origin', top: 50 }));
    }
    const table = await screen.findByRole('figure', { name: t('analyticsOps.dns.tableTitle') });
    await waitFor(() => expect(within(table).getByText('api.internal')).toBeInTheDocument());
    const row = within(table).getByText('api.internal').closest('tr');
    expect(within(row).getByText('3')).toBeInTheDocument();
    expect(within(row).getByText('2')).toBeInTheDocument();
    expect(within(table).queryByText('10.0.0.9')).toBeNull();
  });

  it('helpers: written share, totals by origin, and DNS rows', () => {
    expect(writtenShare({ HistoryWritten: 3, HistorySampledOut: 1, HistoryDropped: 0, HistoryDisabled: 50 })).toBe(0.75);
    expect(writtenShare({})).toBeNull();
    const totals = totalsByOrigin({ series: [{ value: 'a', points: [{ counterValue: 2 }, { counterValue: 1 }] }, { other: true, points: [{ counterValue: 4 }] }] });
    expect(totals).toEqual({ a: 3, '(other)': 4 });
    const rows = dnsRows({ byIdentifier: { a: { identifier: 'a', hostname: 'a.test', instanceCount: 2, instances: [{ isHealthy: true }, { isHealthy: true }] } } }, {
      DnsAddressesAdded: { a: 2, gone: 1 },
      DnsResolutionFailures: {},
    });
    expect(rows.map((row) => row.origin)).toEqual(['a', 'gone']);
    expect(rows[0]).toMatchObject({ instances: 2, healthy: 2, DnsAddressesAdded: 2 });
    expect(rows[1]).toMatchObject({ instances: null, DnsAddressesAdded: 1 });
  });
});

describe('AN-52 management API usage', () => {
  const breakdown = (groupBy) => ({
    groupBy,
    totalRequests: 7,
    failedRequests: 2,
    distinctPrincipals: 2,
    rows:
      groupBy === 'principal'
        ? [
            { key: 'deploy-bot', total: 4, success: 4, failure: 0, avgDurationMs: 3.2, lastUtc: '2026-12-07T10:00:00Z' },
            { key: 'audit-bot', total: 2, success: 1, failure: 1, avgDurationMs: 5, lastUtc: '2026-12-07T10:01:00Z' },
            { key: '(none)', total: 1, success: 0, failure: 1, avgDurationMs: 1, lastUtc: '2026-12-07T10:02:00Z' },
          ]
        : [
            { key: 'origins', total: 5, success: 4, failure: 1, avgDurationMs: 3, lastUtc: '2026-12-07T10:00:00Z' },
            { key: '(unmatched)', total: 2, success: 1, failure: 1, avgDurationMs: 1, lastUtc: '2026-12-07T10:02:00Z' },
          ],
  });

  function stub() {
    const c = new ApiClient('http://gw.test:9000', 'tok');
    vi.spyOn(c, 'getManagementHistoryBreakdown').mockImplementation(async ({ groupBy }) => breakdown(groupBy));
    vi.spyOn(c, 'getAnalyticsSeries').mockImplementation(async ({ counter }) => ({ totals: { counterValue: counter === 'ManagementLogins' ? 3 : 1 } }));
    return c;
  }

  function renderPanel(onPick) {
    return render(
      <MemoryRouter>
        <ManagementUsagePanel start="2026-12-06T10:00:00.000Z" end="2026-12-07T10:00:00.000Z" onPick={onPick} />
      </MemoryRouter>
    );
  }

  it('groups by route group, shows the logins, and filters the table by route group', async () => {
    localStorage.removeItem(ANALYTICS_MOCK_KEY);
    mocks.auth.apiClient = stub();
    const onPick = vi.fn();
    renderPanel(onPick);
    const figure = await screen.findByRole('figure', { name: t('analyticsOps.mgmt.title') });
    await waitFor(() => expect(within(figure).getByText('origins')).toBeInTheDocument());
    expect(mocks.auth.apiClient.getManagementHistoryBreakdown).toHaveBeenCalledWith(
      expect.objectContaining({ groupBy: 'routeGroup', top: 10, start: '2026-12-06T10:00:00.000Z', end: '2026-12-07T10:00:00.000Z' })
    );
    expect(mocks.auth.apiClient.getAnalyticsSeries).toHaveBeenCalledWith(expect.objectContaining({ metric: 'counter', counter: 'ManagementLoginFailures', fromUtc: '2026-12-06T10:00:00.000Z' }));
    expect(within(figure).getByText(t('analyticsOps.mgmt.logins', { logins: '3', failed: '1' }))).toBeInTheDocument();
    expect(within(figure).getByText(t('analyticsOps.mgmt.unmatched'))).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('button', { name: 'origins' }));
    expect(onPick).toHaveBeenCalledWith({ routeGroup: 'origins' });
    // An unmatched path has nothing to filter by, so it is not a button.
    expect(within(figure).queryByRole('button', { name: t('analyticsOps.mgmt.unmatched') })).toBeNull();
  });

  it('groups by user or credential and filters the table by user', async () => {
    mocks.auth.apiClient = stub();
    const onPick = vi.fn();
    renderPanel(onPick);
    const figure = await screen.findByRole('figure', { name: t('analyticsOps.mgmt.title') });
    await waitFor(() => expect(within(figure).getByText('origins')).toBeInTheDocument());
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsOps.mgmt.groupBy.principal') }));
    await waitFor(() => expect(within(figure).getByText('deploy-bot')).toBeInTheDocument());
    expect(within(figure).getByText(t('analyticsOps.mgmt.anonymous'))).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('button', { name: 'audit-bot' }));
    expect(onPick).toHaveBeenCalledWith({ user: 'audit-bot' });
    fireEvent.click(within(figure).getByRole('button', { name: t('analytics.chart.showTable') }));
    expect(within(figure).getByRole('columnheader', { name: t('analyticsOps.mgmt.groupBy.principal') })).toBeInTheDocument();
  });

  it('shows the empty state, and the error state with a retry', async () => {
    const c = stub();
    c.getManagementHistoryBreakdown.mockResolvedValueOnce({ totalRequests: 0, failedRequests: 0, rows: [] });
    mocks.auth.apiClient = c;
    renderPanel(null);
    expect(await screen.findByText(t('analyticsOps.mgmt.none'))).toBeInTheDocument();

    const failing = stub();
    failing.getManagementHistoryBreakdown.mockRejectedValue(new Error('boom'));
    mocks.auth.apiClient = failing;
    renderPanel(null);
    expect(await screen.findByText('boom')).toBeInTheDocument();
  });

  it('labels the special keys', () => {
    expect(usageLabel(t, 'principal', '(none)')).toBe(t('analyticsOps.mgmt.anonymous'));
    expect(usageLabel(t, 'routeGroup', '(none)')).toBe(t('analyticsOps.mgmt.basePath'));
    expect(usageLabel(t, 'routeGroup', '(other)')).toBe(t('analytics.panel.other'));
    expect(usageLabel(t, 'routeGroup', 'users')).toBe('users');
  });
});
