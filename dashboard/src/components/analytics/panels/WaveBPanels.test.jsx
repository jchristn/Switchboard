// The wave B panels (AN-16, AN-20, AN-21, AN-22, AN-23, AN-28, AN-30, AN-31, AN-33, AN-34) and their click-through
// to Request History (AN-14), rendered inside the Analytics page from the analytics mock.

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
import { counterRequests, groupRows, sharedDimensions, sumGroups } from './counterPanelKit';
import { servedShare } from './PoliciesPanels';
import { REJECTION_SOURCES, REJECTION_STATUS } from './RejectionPanels';
import { overheadRequests } from './OverheadPanel';
import { slowRecordSelection, slowRequestFilters } from './SlowRequestsPanel';

const t = (key, opts) => i18n.t(key, opts);

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  vi.spyOn(c, 'getAnalyticsSeries');
  vi.spyOn(c, 'getAnalyticsBreakdown');
  vi.spyOn(c, 'getAnalyticsGauges');
  vi.spyOn(c, 'enumerateSlowRequests');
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

describe('wave B panels', () => {
  it('registers the Resilience and Policies views and adds to Errors and Latency', () => {
    expect(Object.keys(VIEW_PANELS)).toEqual(expect.arrayContaining(['resilience', 'policies', 'errors', 'latency']));
  });

  it('AN-20 draws every retry counter, splits by origin, and leaves out the counters without it', async () => {
    renderAt('/dashboard/analytics/resilience?range=day&listener=web&protocol=Http11');
    const title = t('analytics.resilience.retries.title');
    let figure = await chart(title);
    for (const name of ['Retries', 'Failovers', 'RetryAfterHonored', 'RetryBudgetExhausted']) {
      expect(seriesCalls()).toContainEqual(counterCall(name, { range: 'day', listener: 'web' }));
      expect(within(figure).getAllByText(t(`analytics.counterNames.${name}`)).length).toBeGreaterThan(0);
    }
    // protocol is not a counter dimension: it is dropped from the query and the chart says so.
    expect(seriesCalls().filter((call) => call.metric === 'counter').every((call) => call.protocol === undefined)).toBe(true);
    expect(within(figure).getByText(/Not narrowed by Protocol/)).toBeInTheDocument();

    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'origin' } });
    await waitFor(() => expect(seriesCalls()).toContainEqual(counterCall('Retries', { groupBy: 'origin', top: 8 })));
    expect(seriesCalls()).not.toContainEqual(counterCall('RetryBudgetExhausted', { groupBy: 'origin' }));
    figure = await chart(title);
    expect(within(figure).getByText(/Retry budget exhausted cannot be split by Origin/)).toBeInTheDocument();
  });

  it('AN-31 opens server errors of a bucket in Request History', async () => {
    renderAt('/dashboard/analytics/resilience?range=week');
    const figure = await chart(t('analytics.resilience.ejections.title'));
    clickBucket(figure);
    expect(location()).toMatch(/^\/dashboard\/analytics\/requests\?/);
    expect(query()).toMatchObject({ status: '5xx' });
    expect(new Date(query().to) - new Date(query().from)).toBeGreaterThan(0);
  });

  it('AN-31 bars link each origin to its history', async () => {
    renderAt('/dashboard/analytics/resilience?range=week');
    const figure = await screen.findByRole('figure', { name: t('analytics.resilience.ejections.barsTitle') });
    const links = await within(figure).findAllByTestId('analytics-bar-link');
    expect(seriesCalls()).toContainEqual(counterCall('Ejections', { groupBy: 'origin', top: 20 }));
    const params = new URLSearchParams(links[0].getAttribute('href').split('?')[1]);
    expect(params.get('status')).toBe('5xx');
    expect(params.get('origin')).toBeTruthy();
  });

  it('AN-34 shows the hit rate and learned sessions per origin', async () => {
    renderAt('/dashboard/analytics/resilience?range=hour');
    const figure = await chart(t('analytics.resilience.affinity.title'));
    expect(within(figure).getByText(/hit rate \d/)).toBeInTheDocument();
    await chart(t('analytics.resilience.affinity.sessionsTitle'));
    expect(mocks.auth.apiClient.getAnalyticsGauges).toHaveBeenCalledWith(expect.objectContaining({ metric: 'AffinitySessions', groupBy: 'origin' }));
  });

  it('AN-21 sets allowed against limited, shows the limited share, and opens 429s in history', async () => {
    renderAt('/dashboard/analytics/policies?range=hour&endpoint=orders-api');
    const figure = await chart(t('analytics.policies.rateLimit.title'));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', endpoint: 'orders-api' }));
    expect(seriesCalls()).toContainEqual(counterCall('RateLimited', { endpoint: 'orders-api' }));
    expect(within(figure).getByText(/allowed, .* limited/)).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.http.errorRate.rate') }));
    const share = await chart(t('analytics.policies.rateLimit.title'));
    fireEvent.mouseEnter(within(share).getAllByTestId('analytics-bucket')[30]);
    expect(within(share).getByRole('tooltip').textContent).toMatch(/%|no data/);
    clickBucket(share);
    expect(query()).toMatchObject({ status: '429', endpoint: 'orders-api' });
  });

  it('AN-21 bars group by endpoint or listener', async () => {
    renderAt('/dashboard/analytics/policies?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analytics.policies.rateLimit.barsTitle') });
    await within(figure).findAllByTestId('analytics-bar-link');
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.filters.listener') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(counterCall('RateLimited', { groupBy: 'listener', top: 20 })));
    const links = await within(frame(t('analytics.policies.rateLimit.barsTitle'))).findAllByTestId('analytics-bar-link');
    expect(new URLSearchParams(links[0].getAttribute('href').split('?')[1]).get('listener')).toBeTruthy();
  });

  it('AN-22 switches between lookups and the share served from the cache', async () => {
    renderAt('/dashboard/analytics/policies?range=hour');
    const title = t('analytics.policies.cache.title');
    const figure = await chart(title);
    expect(within(figure).getByText(/served from cache/)).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.policies.cache.ratioShort') }));
    const ratio = await chart(title);
    fireEvent.mouseEnter(within(ratio).getAllByTestId('analytics-bucket')[30]);
    expect(within(ratio).getByRole('tooltip').textContent).toMatch(/%|no data/);
    await chart(t('analytics.policies.cache.storesTitle'));
    expect(seriesCalls()).toContainEqual(counterCall('CacheKeysPurged'));
  });

  it('AN-30 shows failures by scheme with a 401 click-through, and management logins', async () => {
    renderAt('/dashboard/analytics/policies?range=hour');
    const figure = await chart(t('analytics.policies.auth.title'));
    for (const name of ['AuthFailuresApiKey', 'AuthFailuresJwt', 'AuthFailuresBasic', 'AuthFailuresForwardAuth', 'AuthFailuresCallback']) expect(seriesCalls()).toContainEqual(counterCall(name));
    clickBucket(figure);
    expect(query()).toMatchObject({ status: '401' });
  });

  it('AN-30 management logins, on the Security view, ignore every toolbar filter', async () => {
    renderAt('/dashboard/analytics/security?range=month&listener=web');
    const figure = await chart(t('analytics.policies.auth.loginsTitle'));
    expect(seriesCalls()).toContainEqual(counterCall('ManagementLogins'));
    expect(seriesCalls().find((call) => call.counter === 'ManagementLogins').listener).toBeUndefined();
    expect(within(figure).queryByRole('combobox', { name: t('analytics.http.splitBy') })).toBeNull();
  });

  it('AN-23 shows rejections by reason, links each reason at its status, and splits by listener', async () => {
    renderAt('/dashboard/analytics/errors?range=day');
    const title = t('analytics.errors.rejections.title');
    const figure = await chart(title);
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', groupBy: 'source', source: REJECTION_SOURCES.join(',') }));
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'source', source: REJECTION_SOURCES.join(',') }));
    const reasons = frame(t('analytics.errors.rejections.reasonsTitle'));
    const links = await within(reasons).findAllByTestId('analytics-bar-link');
    const limited = links.find((link) => link.textContent.startsWith(t('analytics.http.sources.RateLimited')));
    expect(limited.getAttribute('href')).toBe('/dashboard/analytics/requests?range=day&status=429');
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.filters.listener') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'requests', groupBy: 'listener', source: REJECTION_SOURCES.join(',') })));
    expect(within(await chart(title)).getByText(/web \(HTTP\)/)).toBeInTheDocument();
  });

  it('AN-23 is not applicable when the protocol filter names only TCP', async () => {
    renderAt('/dashboard/analytics/errors?protocol=Tcp');
    const figure = await screen.findByRole('figure', { name: t('analytics.errors.rejections.title') });
    expect(within(figure).getByText(t('analytics.http.httpOnly'))).toBeInTheDocument();
  });

  it('AN-28 draws timeouts by kind, opens 504s in history, and groups by origin', async () => {
    renderAt('/dashboard/analytics/errors?range=week&origin=orders-1');
    const figure = await chart(t('analytics.errors.timeouts.title'));
    for (const name of ['TimeoutsConnect', 'TimeoutsFirstByte', 'TimeoutsIdle', 'TimeoutsTotal']) expect(seriesCalls()).toContainEqual(counterCall(name, { origin: 'orders-1' }));
    clickBucket(figure);
    expect(query()).toMatchObject({ status: '504', origin: 'orders-1' });
  });

  it('AN-16 follows the toolbar percentile and shows every percentile on demand', async () => {
    renderAt('/dashboard/analytics/latency?range=hour&pct=p95');
    const title = t('analytics.latency.overhead.title', { pct: t('analytics.percentiles.p95') });
    const figure = await chart(title);
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'latency', latency: 'overhead', percentiles: 'p95' }));
    expect(seriesCalls()).toContainEqual(expect.objectContaining({ metric: 'latency', latency: 'origin', percentiles: 'p95' }));
    expect(breakdownCalls()).toContainEqual(expect.objectContaining({ groupBy: 'endpoint', latency: 'overhead', orderBy: 'p95' }));
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.latency.overhead.percentiles') }));
    await waitFor(() => expect(seriesCalls()).toContainEqual(expect.objectContaining({ latency: 'overhead', percentiles: 'p50,p95,p99,p999,avg' })));
    const all = await chart(t('analytics.latency.overhead.percentilesTitle'));
    for (const pct of ['p50', 'p95', 'p99', 'p999', 'avg']) expect(within(all).getAllByText(t(`analytics.percentiles.${pct}`)).length).toBeGreaterThan(0);
  });

  it('AN-16 links each endpoint to its history', async () => {
    renderAt('/dashboard/analytics/latency?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analytics.latency.overhead.endpointsTitle', { pct: t('analytics.percentiles.p99') }) });
    const links = await within(figure).findAllByTestId('analytics-bar-link');
    expect(links[0].getAttribute('href')).toMatch(/^\/dashboard\/analytics\/requests\?range=hour&endpoint=/);
  });

  it('AN-33 pages slow requests with the toolbar filters and opens one with its history link', async () => {
    renderAt('/dashboard/analytics/latency?range=hour&listener=web');
    const slow = await waitFor(() => {
      const element = document.getElementById('an-33');
      expect(element).not.toBeNull();
      return element;
    });
    const call = await waitFor(() => {
      expect(mocks.auth.apiClient.enumerateSlowRequests).toHaveBeenCalled();
      return mocks.auth.apiClient.enumerateSlowRequests.mock.calls.at(-1)[0];
    });
    expect(call.filters).toMatchObject({ listener: 'web' });
    expect(new Date(call.filters.createdBeforeUtc) - new Date(call.filters.createdAfterUtc)).toBe(3600000);
    const rows = await within(slow).findAllByRole('row');
    fireEvent.click(rows[1]);
    const detail = await screen.findByTestId('slow-request-detail');
    expect(detail).toBeInTheDocument();
    const link = screen.getByRole('link', { name: /Open in (Request History|TCP Sessions)/ });
    expect(link.getAttribute('href')).toMatch(/^\/dashboard\/analytics\/(requests|tcp-sessions|connections)\?/);
  });

  it('AN-33 says when request history did not keep the request', async () => {
    vi.spyOn(mocks.auth.apiClient, 'getHistoryDetail').mockRejectedValue(new Error('not found'));
    renderAt('/dashboard/analytics/latency?range=hour&protocol=Http11');
    const slow = await waitFor(() => {
      const element = document.getElementById('an-33');
      expect(element).not.toBeNull();
      return element;
    });
    const rows = await within(slow).findAllByRole('row');
    fireEvent.click(rows[1]);
    fireEvent.click(await screen.findByRole('button', { name: t('analytics.latency.slow.openStored') }));
    expect(await screen.findByText(t('analytics.latency.slow.notStored'))).toBeInTheDocument();
    expect(mocks.auth.apiClient.getHistoryDetail).toHaveBeenCalled();
  });
});

describe('wave B helpers', () => {
  it('splits only by the dimensions every counter has', () => {
    expect(sharedDimensions(['Retries', 'RetryBudgetExhausted'])).toEqual(['listener', 'endpoint']);
    const requests = counterRequests({ range: 'hour' }, ['Retries', 'RetryBudgetExhausted'], 'origin');
    expect(requests.RetryBudgetExhausted).toBeNull();
    expect(requests.Retries[1]).toMatchObject({ counter: 'Retries', groupBy: 'origin', top: 8 });
  });

  it('sums grouped counters per value and totals them per row', () => {
    const answer = (value, values) => ({ series: [{ value, other: false, points: values.map((counterValue) => ({ counterValue })) }] });
    const summed = sumGroups([answer('a', [1, 2]), answer('a', [3, 0]), answer('b', [0, 0])]);
    expect(summed.series).toHaveLength(1);
    expect(summed.series[0].points.map((point) => point.counterValue)).toEqual([4, 2]);
    const rows = groupRows({ X: { data: answer('a', [1, 2]) }, Y: { data: answer('a', [5]) } }, ['X', 'Y']);
    expect(rows).toEqual([expect.objectContaining({ key: 'a', total: 8, values: { X: 3, Y: 5 } })]);
  });

  it('computes the share served from the cache', () => {
    expect(servedShare({ CacheHits: 6, CacheStaleHits: 1, CacheRevalidations: 1, CacheMisses: 2 })).toBe(0.8);
    expect(servedShare({})).toBeNull();
  });

  it('maps every rejection reason to a history status', () => {
    for (const reason of REJECTION_SOURCES) expect(REJECTION_STATUS[reason]).toBeTruthy();
  });

  it('asks for overhead at the toolbar percentile, or every percentile', () => {
    expect(overheadRequests({ range: 'hour', pct: 'p999' }, 'compare').overhead[1]).toMatchObject({ latency: 'overhead', percentiles: 'p999' });
    expect(overheadRequests({ range: 'hour', pct: 'p999' }, 'percentiles').origin).toBeNull();
    expect(overheadRequests({ range: 'hour', pct: 'p99', protocol: 'Tcp' }, 'compare').overhead).toBeNull();
  });

  it('builds slow request filters and the history window around a record', () => {
    expect(slowRequestFilters({ listener: 'web', range: 'hour' }, { fromMs: 0, toMs: 60000 })).toEqual({
      listener: 'web',
      createdAfterUtc: '1970-01-01T00:00:00.000Z',
      createdBeforeUtc: '1970-01-01T00:01:00.000Z',
    });
    const http = slowRecordSelection({ createdUtc: '2026-12-08T07:00:00Z', totalMs: 1500, protocol: 'Http11', endpointIdentifier: 'e', statusCode: 504, listenerId: 'web' });
    expect(http).toMatchObject({ endpoint: 'e', status: '504', listener: 'web' });
    expect(http.toMs - http.fromMs).toBe(121500);
    const tcp = slowRecordSelection({ createdUtc: '2026-12-08T07:00:00Z', totalMs: 10, protocol: 'Tcp', tcpEndpointIdentifier: 'db', closeReason: 'ConnectTimeout' });
    expect(tcp).toMatchObject({ tcpEndpoint: 'db', closeReason: 'ConnectTimeout' });
    expect(tcp.endpoint).toBeUndefined();
  });
});
