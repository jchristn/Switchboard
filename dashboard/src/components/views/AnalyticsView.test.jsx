import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, fireEvent, waitFor, within, act } from '@testing-library/react';
import { MemoryRouter, Routes, Route, useLocation } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView, { ROUTED_VIEWS, availableViews } from './AnalyticsView';
import { HistoryRedirect, ManagementHistoryRedirect, TcpSessionsRedirect } from '../../App';
import MultiLineChart from '../analytics/MultiLineChart';
import { VIEW_KPIS, viewTiles } from '../analytics/kpis';
import { VIEW_PANELS } from '../analytics/panels';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../utils/api';
import { CHART_VIEWS, PERCENTILES } from '../../utils/analytics';
import { page } from '../../test/enumeration';
import { MISSING_VALUE } from '../../hooks/useAnalyticsFormat';

const t = (key, opts) => i18n.t(key, opts);

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function client() {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  return Object.assign(c, {
    getHistoryStats: vi.fn().mockResolvedValue({ totalRequests: 0, failedRequests: 0, successRate: 100 }),
    getHistoryTimeseries: vi.fn().mockResolvedValue({ buckets: [] }),
    enumerateHistory: vi.fn().mockResolvedValue(page([], { maxResults: 50, totalRecords: 0 })),
    enumerateListeners: vi.fn().mockResolvedValue(page([], { maxResults: 1000, totalRecords: 0 })),
    enumerateEndpoints: vi.fn().mockResolvedValue(page([])),
    enumerateOrigins: vi.fn().mockResolvedValue(page([])),
    getManagementHistoryStats: vi.fn().mockResolvedValue({ totalRequests: 0, failedRequests: 0, successRate: 100 }),
    getManagementHistoryTimeseries: vi.fn().mockResolvedValue({ buckets: [] }),
    enumerateManagementHistory: vi.fn().mockResolvedValue(page([], { maxResults: 50, totalRecords: 0 })),
    getTcpSessionStats: vi.fn().mockResolvedValue({ totalSessions: 0, failedSessions: 0, successRate: 100, activeSessions: 0 }),
    getTcpSessionTimeseries: vi.fn().mockResolvedValue({ buckets: [] }),
    enumerateTcpSessions: vi.fn().mockResolvedValue(page([], { maxResults: 50, totalRecords: 0 })),
    enumerateActiveTcpSessions: vi.fn().mockResolvedValue(page([], { maxResults: 25, totalRecords: 0 })),
    enumerateTcpEndpoints: vi.fn().mockResolvedValue(page([])),
  });
}

function renderAt(url) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/dashboard/analytics" element={<AnalyticsView />} />
        <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
        <Route path="/dashboard/history" element={<HistoryRedirect />} />
        <Route path="/dashboard/management-history" element={<ManagementHistoryRedirect />} />
        <Route path="/dashboard/tcp-sessions" element={<TcpSessionsRedirect />} />
      </Routes>
      <LocationProbe />
    </MemoryRouter>
  );
}

const location = () => screen.getByTestId('location').textContent;
const query = () => Object.fromEntries(new URLSearchParams(location().split('?')[1] || ''));

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
  mocks.auth.isAdmin = true;
  mocks.auth.apiClient = client();
});

afterEach(() => localStorage.clear());

describe('Analytics routes', () => {
  it('redirects the old Request History address, keeping its query string (AD6)', async () => {
    renderAt('/dashboard/history?failed=1&listener=web');
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/requests?failed=1&listener=web'));
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(t('analytics.views.requests.title'));
    expect(screen.queryByRole('heading', { level: 1, name: t('history.title') })).toBeNull();
    await waitFor(() => expect(mocks.auth.apiClient.enumerateHistory).toHaveBeenCalled());
    expect(mocks.auth.apiClient.enumerateHistory.mock.calls.at(-1)[0].filters).toMatchObject({ listener: 'web' });
  });

  it('redirects the old Management API address to its administrator tab', async () => {
    renderAt('/dashboard/management-history?x=1');
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/management?x=1'));
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(t('analytics.views.management.title'));
    await waitFor(() => expect(mocks.auth.apiClient.enumerateManagementHistory).toHaveBeenCalled());
  });

  it('redirects the old TCP Sessions address to its tab, keeping the query string as filters', async () => {
    renderAt('/dashboard/tcp-sessions?listener=resp&tcpEndpoint=redis');
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/tcp-sessions?listener=resp&tcpEndpoint=redis'));
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(t('analytics.views.tcp-sessions.title'));
    expect(screen.queryByRole('heading', { level: 1, name: t('tcpSessions.title') })).toBeNull();
    await waitFor(() => expect(mocks.auth.apiClient.enumerateTcpSessions).toHaveBeenCalled());
    expect(mocks.auth.apiClient.enumerateTcpSessions.mock.calls.at(-1)[0].filters).toMatchObject({ listener: 'resp', tcpEndpoint: 'redis' });
    expect(screen.getByRole('button', { name: t('tcpSessions.cleanup') })).toBeInTheDocument();
  });

  it('sends an unknown view, or none, to Traffic with the query string', async () => {
    renderAt('/dashboard/analytics/nope?range=week');
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/traffic?range=week'));
  });

  it('offers the Management API tab to administrators only', () => {
    expect(availableViews(true)).toContain('management');
    expect(availableViews(false)).not.toContain('management');
    expect(availableViews(false)).toContain('requests');
    expect(ROUTED_VIEWS).toContain('tcp-sessions');
    expect(availableViews(false)).toContain('tcp-sessions');
  });
});

describe('Analytics views', () => {
  it.each(CHART_VIEWS)('%s renders its KPI row from the mock with no failed tile', async (view) => {
    renderAt(`/dashboard/analytics/${view}`);
    const row = await screen.findByTestId('analytics-kpis');
    const tiles = viewTiles(view);
    expect(row.querySelectorAll('[data-kpi]')).toHaveLength(tiles.length);
    await waitFor(() => expect(within(row).getAllByText((text) => text !== MISSING_VALUE && /\d/.test(text)).length).toBeGreaterThan(0));
    expect(within(row).queryByText(t('analytics.kpiNotes.failed'))).toBeNull();
    // A view whose panels have landed shows them instead of the placeholder.
    if (VIEW_PANELS[view]) expect(screen.queryByText(t('analytics.placeholder.title'))).toBeNull();
    else expect(screen.getByText(t('analytics.placeholder.title'))).toBeInTheDocument();
  });

  it('has a label and a tip for every KPI tile', () => {
    for (const view of Object.keys(VIEW_KPIS)) {
      for (const tile of viewTiles(view)) {
        expect(i18n.exists(`analytics.kpi.${tile.key}.label`), tile.key).toBe(true);
        expect(i18n.exists(`analytics.kpi.${tile.key}.tip`), tile.key).toBe(true);
      }
    }
  });

  it('shows the not-recording banner and the unavailable state', async () => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'disabled');
    const { unmount } = renderAt('/dashboard/analytics/traffic');
    expect(await screen.findByText(t('analytics.empty.disabledBanner'))).toBeInTheDocument();
    unmount();
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'unavailable');
    renderAt('/dashboard/analytics/traffic');
    expect(await screen.findByText(t('analytics.empty.unavailableTitle'))).toBeInTheDocument();
  });

  it('marks a TCP tile not applicable when the protocol filter names only HTTP protocols', async () => {
    renderAt('/dashboard/analytics/traffic?protocol=Http2');
    const tile = (await screen.findByTestId('analytics-kpis')).querySelector('[data-kpi="connectionsTcp"]');
    await waitFor(() => expect(within(tile).getByText(t('analytics.kpiNotes.notApplicable'))).toBeInTheDocument());
  });
});

describe('Analytics toolbar and URL', () => {
  it('writes the range, filters, refresh, and percentile to the query string', async () => {
    renderAt('/dashboard/analytics/latency');
    await screen.findByTestId('analytics-kpis');
    // The hour is the cheapest window for the mock API to generate.
    fireEvent.click(screen.getByRole('radio', { name: t('chart.rangeHour') }));
    expect(query()).toMatchObject({ range: 'hour' });

    const listener = await screen.findByRole('combobox', { name: t('analytics.filters.listener') });
    await waitFor(() => expect(within(listener).getAllByRole('option').length).toBeGreaterThan(1));
    fireEvent.change(listener, { target: { value: 'web' } });
    expect(query()).toMatchObject({ range: 'hour', listener: 'web' });

    fireEvent.change(screen.getByRole('combobox', { name: t('analytics.toolbar.percentile') }), { target: { value: 'p50' } });
    fireEvent.change(screen.getByRole('combobox', { name: t('analytics.toolbar.autoRefresh') }), { target: { value: '30' } });
    expect(query()).toMatchObject({ pct: 'p50', refresh: '30' });

    const chip = t('analytics.toolbar.removeFilter', { name: t('analytics.filters.listener'), value: 'web' });
    fireEvent.click(screen.getByRole('button', { name: chip }));
    expect(query().listener).toBeUndefined();
  });

  it('shows a custom window as a removable chip', async () => {
    renderAt('/dashboard/analytics/traffic?range=day&from=2026-12-07T10:00:00Z&to=2026-12-07T11:00:00Z');
    await screen.findByTestId('analytics-kpis');
    expect(screen.getByRole('radio', { name: t('chart.rangeDay') })).not.toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: t('analytics.toolbar.clearWindow') }));
    expect(query()).toEqual({ range: 'day' });
  });

  it('shows the percentile selector only on views that use it', async () => {
    renderAt('/dashboard/analytics/policies');
    await screen.findByTestId('analytics-kpis');
    expect(screen.queryByRole('combobox', { name: t('analytics.toolbar.percentile') })).toBeNull();
    expect(PERCENTILES).toContain('p999');
  });

  it('switches views from the selector and keeps the query string', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour&listener=web');
    fireEvent.change(screen.getByRole('combobox', { name: t('analytics.viewSelect.label') }), { target: { value: 'errors' } });
    await waitFor(() => expect(location()).toBe('/dashboard/analytics/errors?range=hour&listener=web'));
  });

  it('copies a share link pinned to the exact window (AN-38)', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    Object.defineProperty(window, 'isSecureContext', { value: true, configurable: true });
    renderAt('/dashboard/analytics/traffic?range=hour&listener=web');
    fireEvent.click(screen.getByRole('button', { name: t('analytics.share.pageLabel') }));
    fireEvent.click(screen.getByRole('menuitem', { name: t('analytics.share.copyPinned') }));
    await waitFor(() => expect(writeText).toHaveBeenCalled());
    const url = new URL(writeText.mock.calls[0][0]);
    expect(url.pathname).toBe('/dashboard/analytics/traffic');
    expect(url.searchParams.get('listener')).toBe('web');
    expect(url.searchParams.get('from')).toBeTruthy();
    expect(url.searchParams.get('to')).toBeTruthy();
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(t('analytics.share.copied'));
  });

  it('keeps chart splits and toggles in the URL, so a link opens the charts as shown (AN-38)', async () => {
    renderAt('/dashboard/analytics/errors?range=hour&errorRate.mode=rate&errorRate.split=endpoint&errorRate.404=0');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.errorRate.title') });
    expect(within(figure).getByRole('radio', { name: t('analytics.http.errorRate.rate') }).getAttribute('aria-checked')).toBe('true');
    expect(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }).value).toBe('endpoint');
    expect(within(figure).getByRole('checkbox', { name: t('analytics.http.errorRate.include404') }).checked).toBe(false);

    // Back to the defaults: each default is dropped from the URL, keeping links short.
    fireEvent.click(within(figure).getByRole('radio', { name: t('analytics.http.errorRate.counts') }));
    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'none' } });
    fireEvent.click(within(figure).getByRole('checkbox', { name: t('analytics.http.errorRate.include404') }));
    await waitFor(() => expect(query()).toEqual({ range: 'hour' }));

    // A change is written, and the view switch keeps it.
    fireEvent.change(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }), { target: { value: 'listener' } });
    await waitFor(() => expect(query()).toEqual({ range: 'hour', 'errorRate.split': 'listener' }));
  });

  it('ignores a chart setting the chart does not offer', async () => {
    renderAt('/dashboard/analytics/errors?range=hour&errorRate.split=bogus&errorRate.mode=nope');
    const figure = await screen.findByRole('figure', { name: t('analytics.http.errorRate.title') });
    expect(within(figure).getByRole('combobox', { name: t('analytics.http.splitBy') }).value).toBe('none');
    expect(within(figure).getByRole('radio', { name: t('analytics.http.errorRate.counts') }).getAttribute('aria-checked')).toBe('true');
  });

  it('puts chart settings in the copied share link', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    Object.defineProperty(window, 'isSecureContext', { value: true, configurable: true });
    renderAt('/dashboard/analytics/latency?range=day&an-08.split=listener&an-08.max=1');
    await screen.findByRole('figure', { name: t('analytics.http.latency.totalTitle') });
    fireEvent.click(screen.getByRole('button', { name: t('analytics.share.pageLabel') }));
    fireEvent.click(screen.getByRole('menuitem', { name: t('analytics.share.copyLink') }));
    await waitFor(() => expect(writeText).toHaveBeenCalled());
    const url = new URL(writeText.mock.calls[0][0]);
    expect(url.searchParams.get('an-08.split')).toBe('listener');
    expect(url.searchParams.get('an-08.max')).toBe('1');
  });

  it('links the placeholder to Request History with the toolbar filters (AN-14)', async () => {
    // Every chart view has panels now, so take one view's away to show its placeholder.
    const panels = VIEW_PANELS.security;
    delete VIEW_PANELS.security;
    try {
      renderAt('/dashboard/analytics/security?range=week&endpoint=api&statusClass=ServerError');
      const link = await screen.findByRole('link', { name: t('analytics.placeholder.openHistory') });
      expect(link.getAttribute('href')).toBe('/dashboard/analytics/requests?range=week&endpoint=api&status=5xx');
    } finally {
      VIEW_PANELS.security = panels;
    }
  });
});

describe('chart kit keyboard', () => {
  const times = [0, 1, 2, 3, 4].map((index) => Date.UTC(2026, 11, 7, 10, index));
  const series = [{ key: 'a', label: 'A', color: 'var(--color-chart-1)', values: [1, null, 3, 4, 5] }];

  it('opens a bucket with Enter and sets a window with Space on two buckets', () => {
    const onSelect = vi.fn();
    const onWindow = vi.fn();
    render(<MultiLineChart times={times} series={series} formatValue={String} onSelect={onSelect} onWindow={onWindow} ariaLabel="chart" />);
    const buckets = screen.getAllByTestId('analytics-bucket');
    expect(buckets).toHaveLength(5);
    expect(buckets[4]).toHaveAttribute('tabindex', '0');
    act(() => buckets[1].focus());
    expect(buckets[1].getAttribute('aria-label')).toContain(t('analytics.chart.gap'));

    act(() => buckets[4].focus());
    fireEvent.keyDown(buckets[4], { key: 'Enter' });
    expect(onSelect).toHaveBeenCalledWith(4);

    fireEvent.keyDown(buckets[4], { key: ' ' });
    fireEvent.keyDown(buckets[4], { key: 'ArrowLeft' });
    fireEvent.keyDown(buckets[3], { key: 'ArrowLeft' });
    fireEvent.keyDown(buckets[2], { key: ' ' });
    expect(onWindow).toHaveBeenCalledWith(2, 4);
  });
});

describe('chart palette', () => {
  const css = readFileSync(resolve(process.cwd(), 'src/index.css'), 'utf8');
  const block = (selector) => css.slice(css.indexOf(selector), css.indexOf('}', css.indexOf(selector)));
  const token = (text, name) => text.match(new RegExp(`${name}:\\s*(#[0-9a-fA-F]{6})`))[1];
  const luminance = (hex) => {
    const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const contrast = (a, b) => {
    const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
    return (hi + 0.05) / (lo + 0.05);
  };

  it.each([
    ['light', ':root {'],
    ['dark', "[data-theme='dark'] {"],
  ])('every %s series color reaches 3:1 against the surface', (_, selector) => {
    const text = block(selector);
    const surface = token(text, '--color-bg-primary');
    for (let n = 1; n <= 8; n += 1) expect(contrast(token(text, `--color-chart-${n}`), surface)).toBeGreaterThanOrEqual(3);
  });
});
