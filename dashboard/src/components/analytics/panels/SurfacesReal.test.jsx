// The Origins and Hotspots views and the Overview listener strip against recorded responses of a real server,
// with the mock off. Recorded from a Switchboard instance with an HTTP listener "web" (endpoint "api",
// latency-based over origins stub-1 and stub-2) and a TCP listener "echo" (TCP endpoint "echo-tcp", round robin
// over echo-1 and echo-2) under steady traffic, with the gauge sampler every 10 seconds. Two minutes in, stub-2 and
// echo-2 were stopped for about three minutes (both unhealthy, echo-2 also ejected by failed dials), then
// restarted, and stub-2 was drained for the last minutes. Every origin samples unhealthy in the first bucket,
// before its first health check.
// The origin connection pressure panel (AN-29) on the Origins view is answered from its own recording
// (fixtures/analytics/pressure, see OriginPressure.real.test.jsx).

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';
import { isWaveCHttpRequest } from '../../../test/waveCHttpRequests';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import ListenerKpiStrip from './ListenerKpiStrip';
import { ApiClient, analyticsMockScenario } from '../../../utils/api';
import { MISSING_VALUE } from '../../../hooks/useAnalyticsFormat';

const t = (key, opts) => i18n.t(key, opts);
const DIR = resolve(process.cwd(), 'src/test/fixtures/analytics/surfaces');
const INDEX = JSON.parse(readFileSync(resolve(DIR, 'index.json'), 'utf8'));

const keyOf = (path, params) =>
  `${path}?${[...params.entries()]
    .map(([k, v]) => `${k}=${v}`)
    .sort()
    .join('&')}`;

// The wave C operations panels (AN-48, AN-53, AN-58) ask for answers recorded after this file; WaveCOpsPanels.real.test.jsx
// covers them, so their requests are not counted as unanswered here.
const WAVE_C_OPS = /counter=(History|Dns|ProxyV2)|metric=HistoryQueueDepth|protocol=TcpProxyV2/;

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const file = INDEX[keyOf(path, parsed.searchParams)];
    if (!file) {
      if (isWaveCHttpRequest(path, parsed.searchParams)) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
      if (!WAVE_C_OPS.test(url)) unanswered.push(url);
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(readFileSync(resolve(DIR, file), 'utf8'), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  return unanswered;
}

function renderView(path) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
      </Routes>
    </MemoryRouter>
  );
}

const frame = (titleKey) => screen.findByRole('figure', { name: t(titleKey) });

let unanswered;
const realFetch = global.fetch;

beforeEach(() => {
  localStorage.clear();
  unanswered = installFetch();
  mocks.auth.apiClient = new ApiClient('http://gw.test:8000', 'tok');
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

describe('Analytics surfaces against recorded server responses', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('renders the Origins view: load by origin with requests in flight, latency, and the health timeline', async () => {
    renderView('/dashboard/analytics/origins?range=hour');

    const http = await frame('analyticsSurfaces.load.titleHttp');
    await waitFor(() => expect(within(http).getAllByText('stub-1').length).toBeGreaterThan(0));
    expect(within(http).getAllByText('stub-2').length).toBeGreaterThan(0);
    expect(within(http).queryByText('echo-1')).toBeNull();
    expect(within(http).getAllByText(t('analyticsSurfaces.states.Healthy')).length).toBeGreaterThan(0);
    // stub-1 took 36,068 of 36,081 requests: far more than an even share, so the skew note shows.
    const rowOf = (frameEl, name) => within(frameEl).getAllByRole('row').find((row) => within(row).queryByText(name));
    // Requests in flight come from the newest OriginActiveRequests sample (stub-1: 1).
    expect(rowOf(http, 'stub-1').textContent).not.toContain(MISSING_VALUE);
    expect(within(rowOf(http, 'stub-2')).getByText(t('analyticsSurfaces.states.Draining'))).toBeTruthy();
    expect(http.textContent).toContain(t('analyticsSurfaces.load.skewed', { value: '@' }).split('@')[0]);

    const tcp = await frame('analyticsSurfaces.load.titleTcp');
    await waitFor(() => expect(within(tcp).getAllByText('echo-1').length).toBeGreaterThan(0));
    expect(within(tcp).getAllByText('echo-2').length).toBeGreaterThan(0);
    expect(within(tcp).queryByText('stub-1')).toBeNull();

    const latency = await frame('analyticsSurfaces.latency.title');
    // The slowest origin by p99 is stub-2 (33 ms against 29 ms for stub-1).
    await waitFor(() => expect(latency.textContent).toContain('stub-2'));

    const timeline = await frame('analyticsSurfaces.timeline.title');
    const chart = await within(timeline).findByRole('group', { name: t('analyticsSurfaces.timeline.title') });
    for (const origin of ['echo-1', 'echo-2', 'stub-1', 'stub-2']) expect(within(chart).getByText(origin)).toBeTruthy();
    // stub-2 is draining at the latest sample.
    expect(timeline.textContent).toContain(t('analyticsSurfaces.timeline.summary', { count: 4, attention: 'stub-2' }));
    // The data table names every state the scenario produced, and the failed health checks.
    fireEvent.click(within(timeline).getByRole('button', { name: t('analytics.chart.showTable') }));
    const table = within(timeline).getByRole('table');
    for (const state of ['Healthy', 'Unhealthy', 'Ejected', 'Draining']) {
      expect(within(table).getAllByText(new RegExp(`^${t(`analyticsSurfaces.states.${state}`)}`)).length).toBeGreaterThan(0);
    }
    expect(table.textContent).toContain(t('analyticsSurfaces.timeline.failures', { count: 10 }));

    await waitFor(() => expect(unanswered).toEqual([]));
  });

  it('shows the EWMA from /origins/health for HTTP origins', async () => {
    const health = await mocks.auth.apiClient.enumerateOriginsHealth({ maxResults: 100, ordering: 'NameAscending' });
    const byId = Object.fromEntries(health.objects.map((o) => [o.identifier, o]));
    expect(byId['stub-1'].latencyEwmaMs).toBeCloseTo(19.14, 1);
    expect(byId['stub-2'].latencyEwmaMs).toBeCloseTo(35.77, 1);
    expect(byId['stub-2'].draining).toBe(true);
    expect(byId['echo-1'].latencyEwmaMs).toBeUndefined();
    expect(byId['echo-2'].tcpConnections).toBe(2);
  });

  it('renders the Hotspots view: top HTTP and TCP endpoints', async () => {
    renderView('/dashboard/analytics/hotspots?range=hour');
    const http = await frame('analyticsSurfaces.top.titleHttp');
    await waitFor(() => expect(within(http).getAllByText('api').length).toBeGreaterThan(0));
    const tcp = await frame('analyticsSurfaces.top.titleTcp');
    await waitFor(() => expect(within(tcp).getAllByText('echo-tcp').length).toBeGreaterThan(0));
    expect(within(tcp).queryByText('api')).toBeNull();
    await waitFor(() => expect(unanswered).toEqual([]));
  });

  it('renders one listener tile per live listener', async () => {
    render(
      <MemoryRouter>
        <ListenerKpiStrip />
      </MemoryRouter>
    );
    await waitFor(() => expect(screen.getAllByTestId('listener-tile')).toHaveLength(2));
    const web = screen.getAllByTestId('listener-tile').find((tile) => tile.dataset.listener === 'web');
    const echo = screen.getAllByTestId('listener-tile').find((tile) => tile.dataset.listener === 'echo');
    expect(web.textContent).toContain('71.3');
    expect(echo.textContent).toContain('12.9');
    expect(echo.textContent).toContain(t('analyticsSurfaces.listeners.openOfMax', { open: '2', max: '100' }));
    expect(unanswered).toEqual([]);
  });
});
