// The Traffic view's overview cards (status over time, latency over time, top endpoints, traffic by origin) on the
// analytics mock: their "More on" links keep the range and filters, they send the detail views' own requests (so
// identical GETs in flight are shared), they have no controls of their own, and the protocol filter leaves out the
// traffic it rules out with a note.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../../utils/api';
import { parseAnalyticsParams, viewLink } from '../../../utils/analytics';
import { VIEW_KPIS } from '../kpis';
import { PERCENTILE_LINES, percentileRequest } from './LatencyPanels';
import { rankRows, statusRequest } from './TrafficPanels';

const t = (key, opts) => i18n.t(key, opts);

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
    </MemoryRouter>
  );
}

const CARDS = [
  { title: 'analytics.traffic.status.title', view: 'errors' },
  { title: 'analytics.traffic.latency.title', view: 'latency' },
  { title: 'analytics.traffic.top.title', view: 'hotspots' },
  { title: 'analytics.traffic.origins.title', view: 'origins' },
];

const seriesCalls = () => mocks.auth.apiClient.getAnalyticsSeries.mock.calls.map((call) => call[0]);
const breakdownCalls = () => mocks.auth.apiClient.getAnalyticsBreakdown.mock.calls.map((call) => call[0]);

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.apiClient = client();
});

afterEach(() => localStorage.clear());

describe('Traffic overview cards', () => {
  it('follow AN-01 in order, each with a link to its detail view that keeps the range and filters', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour&listener=web&pct=p95&errorRate.mode=rate');
    const titles = [t('analytics.http.byListener.title'), ...CARDS.map((card) => t(card.title))];
    await screen.findByRole('figure', { name: titles[4] });
    expect(screen.getAllByRole('figure').map((figure) => figure.getAttribute('aria-labelledby') && within(figure).getByRole('heading').textContent)).toEqual(titles);
    for (const card of CARDS) {
      const figure = screen.getByRole('figure', { name: t(card.title) });
      const view = t(`analytics.views.${card.view}.title`);
      const link = await within(figure).findByRole('link', { name: t('analytics.traffic.more', { view }) });
      // The view's own panel settings (errorRate.mode) stay behind; the range, filters, and percentile go along.
      expect(link.getAttribute('href')).toBe(`/dashboard/analytics/${card.view}?range=hour&listener=web&pct=p95`);
      expect(link).toHaveAttribute('title', t('analytics.traffic.moreTip', { view }));
    }
  });

  it('have no controls of their own', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour');
    for (const card of CARDS) {
      const figure = await screen.findByRole('figure', { name: t(card.title) });
      for (const role of ['combobox', 'radio', 'checkbox']) expect(within(figure).queryAllByRole(role)).toEqual([]);
    }
  });

  it('send the KPI row and the detail views their own requests, so identical GETs are shared', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour&endpoint=orders-api');
    const params = parseAnalyticsParams('range=hour&endpoint=orders-api');
    await screen.findByRole('figure', { name: t('analytics.traffic.origins.title') });
    expect(statusRequest(params)).toEqual(VIEW_KPIS.traffic.requests(params).http);
    await waitFor(() => expect(seriesCalls()).toContainEqual(percentileRequest(params, 'total')[1]));
    expect(seriesCalls()).toContainEqual(statusRequest(params)[1]);
    const breakdowns = breakdownCalls();
    expect(breakdowns).toContainEqual(expect.objectContaining({ groupBy: 'endpoint', orderBy: 'count', latency: 'total', top: 20, endpoint: 'orders-api' }));
    expect(breakdowns).toContainEqual(expect.objectContaining({ groupBy: 'tcpEndpoint', orderBy: 'count', latency: 'total', top: 20 }));
    expect(breakdowns.filter((query) => query.groupBy === 'origin' && query.top === 20)).toHaveLength(2);
  });

  it('draw the status classes as stacked counts and p50, p95, p99, p99.9, and average as lines', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour');
    const status = await screen.findByRole('figure', { name: t('analytics.traffic.status.title') });
    await waitFor(() => expect(within(status).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
    for (const key of ['Success', 'ClientError', 'ServerError']) expect(within(status).getByText(t(`analytics.statusClasses.${key}`))).toBeInTheDocument();
    const latency = screen.getByRole('figure', { name: t('analytics.traffic.latency.title') });
    await waitFor(() => expect(within(latency).getByText(t('analytics.percentiles.p99'))).toBeInTheDocument());
    for (const pct of PERCENTILE_LINES) expect(within(latency).getByText(t(`analytics.percentiles.${pct}`))).toBeInTheDocument();
  });

  it('leave out the traffic the protocol filter rules out, with a note', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour&protocol=Tcp');
    const status = await screen.findByRole('figure', { name: t('analytics.traffic.status.title') });
    expect(within(status).getByText(t('analytics.http.httpOnly'))).toBeInTheDocument();
    expect(within(screen.getByRole('figure', { name: t('analytics.traffic.latency.title') })).getByText(t('analytics.http.httpOnly'))).toBeInTheDocument();
    const top = screen.getByRole('figure', { name: t('analytics.traffic.top.title') });
    await waitFor(() => expect(within(top).getByText(t('analytics.traffic.httpHidden'))).toBeInTheDocument());
    expect(breakdownCalls().some((query) => query.groupBy === 'endpoint')).toBe(false);
  });
});

describe('Traffic overview helpers', () => {
  it('ranks named HTTP and TCP rows together, busiest first, at most eight', () => {
    const row = (key, count, named = true) => ({ key, count, named });
    const http = [row('a', 50), row('(none)', 900, false), row('b', 0), ...Array.from({ length: 6 }, (_, i) => row(`h${i}`, 10 + i))];
    const tcp = [row('t', 70), row('u', 5)];
    const ranked = rankRows(http, tcp);
    expect(ranked).toHaveLength(8);
    expect(ranked.slice(0, 2).map((entry) => [entry.key, entry.tcp])).toEqual([['t', true], ['a', false]]);
    expect(ranked.map((entry) => entry.key)).not.toContain('(none)');
    expect(ranked.map((entry) => entry.key)).not.toContain('b');
  });

  it('builds a view link from the toolbar params without defaults', () => {
    expect(viewLink('errors', parseAnalyticsParams('range=week&origin=web-a'))).toBe('/dashboard/analytics/errors?range=week&origin=web-a');
    const custom = parseAnalyticsParams('from=2026-12-01T00:00:00Z&to=2026-12-01T06:00:00Z');
    expect(viewLink('latency', custom)).toBe('/dashboard/analytics/latency?range=day&from=2026-12-01T00%3A00%3A00.000Z&to=2026-12-01T06%3A00%3A00.000Z');
  });
});
