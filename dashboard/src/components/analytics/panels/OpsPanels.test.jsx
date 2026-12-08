// The wave B panels (AN-24, AN-25, AN-32, AN-35, AN-36, AN-37, AN-39, AN-40, AN-41, AN-42, AN-45): against
// responses two real Switchboard instances sent (test/fixtures/analytics/ops.json), sharing one SQLite database and
// a PepperX shared state store that was stopped for half a minute, with HTTP, SSE, WebSocket (an echo origin), and
// TCP echo traffic, an HTTP/2 origin that only speaks HTTP/1.1 (protocol fallbacks), a TLS listener certificate,
// two origins draining (one TCP with sessions left), and the second instance drained; and against the mock.
// Covers rendering, click-through filters, the percentile switch, and the pure helpers.

import { describe, it, expect, vi, beforeEach, afterEach, afterAll } from 'vitest';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route, useLocation } from 'react-router-dom';
import i18n from '../../../i18n';
import { isWaveCHttpRequest } from '../../../test/waveCHttpRequests';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../../utils/api';
import { LIVE_HISTORY, appendReading, countdownText, liveRows, secondsUntil } from './LivePanels';
import { averageLatencyMs, compareLines, instanceRows, instanceSummary, staleInstances, statusHelp, uptimeCell } from './InstancesPanels';
import { storedBytesTile } from '../kpis';
import { MISSING_VALUE } from '../../../hooks/useAnalyticsFormat';
import { certificateRows, expiryTone } from './SecurityPanels';
import { capacityRows } from './CapacityPanel';
import { downgradeRows, originProtocolLines } from './OriginProtocolPanels';
import { stateFromGauges, uptimeText } from './opsKit';
import { isStorageRequest } from '../../../test/storageRequests';

const t = (key, opts) => i18n.t(key, opts);
const FIXTURE = resolve(process.cwd(), 'src/test/fixtures/analytics/ops.json');

// Recording: SB_RECORD=http://127.0.0.1:<management port> (admin token in SB_RECORD_TOKEN) answers every request
// from that server and rewrites the fixture afterwards. Values asserted below then need checking again.
const RECORD = process.env.SB_RECORD || '';
const RECORDED = existsSync(FIXTURE) ? JSON.parse(readFileSync(FIXTURE, 'utf8')) : {};

/** The fixture key of a request: path without the base, then the query sorted by name. */
const keyOf = (url) => {
  const parsed = new URL(url);
  const path = parsed.pathname.replace('/_sb/v1.0', '');
  for (const name of ['fromUtc', 'toUtc']) if (parsed.searchParams.has(name)) parsed.searchParams.set(name, '*');
  const query = [...parsed.searchParams.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([k, v]) => `${k}=${v}`).join('&');
  return query ? `${path}?${query}` : path;
};

let unanswered;
const realFetch = global.fetch;

// The wave C operations panels (AN-48, AN-53, AN-58) ask for answers recorded after this file; WaveCOpsPanels.real.test.jsx
// covers them, so their requests are not counted as unanswered here. So does the management logins chart (AN-30),
// now on the Security view: WaveBPanels.real.test.jsx has its recorded answer.
const WAVE_C_OPS = /counter=(History|Dns|ProxyV2|ManagementLogins&)|metric=HistoryQueueDepth|protocol=TcpProxyV2/;

function installFetch() {
  unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const key = keyOf(url);
    if (RECORD && !(key in RECORDED)) {
      const parsed = new URL(url);
      const answer = await realFetch(`${RECORD}${parsed.pathname}${parsed.search}`, {
        headers: { Authorization: `Bearer ${process.env.SB_RECORD_TOKEN || 'sbadmin'}` },
      });
      if (answer.ok) RECORDED[key] = await answer.json();
    }
    if (!(key in RECORDED)) {
      const parsed = new URL(url);
      if (isStorageRequest(parsed.pathname.replace('/_sb/v1.0', ''), parsed.searchParams)) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
      if (isWaveCHttpRequest(parsed.pathname.replace('/_sb/v1.0', ''), parsed.searchParams)) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
      if (!WAVE_C_OPS.test(key)) unanswered.push(key);
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(JSON.stringify(RECORDED[key]), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
}

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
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

const frameOf = (title) => screen.getByRole('heading', { level: 3, name: title }).closest('figure');
const hrefOf = (link) => new URL(link.getAttribute('href'), 'http://x');

beforeEach(() => {
  localStorage.clear();
  installFetch();
  const client = new ApiClient('http://gw.test:8000', 'tok');
  mocks.auth.apiClient = Object.assign(client, {
    enumerateListeners: vi.fn().mockResolvedValue({ objects: [], totalRecords: 0 }),
  });
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
  vi.useRealTimers();
});

afterAll(() => {
  if (RECORD) writeFileSync(FIXTURE, `${JSON.stringify(RECORDED)}\n`);
});

describe('Live view against recorded server responses', () => {
  it('shows live totals, listeners with links, the other instance drained, and the drain monitor (AN-37, AN-25)', async () => {
    renderAt('/dashboard/analytics/live?range=hour');
    const live = await waitFor(() => frameOf(t('analytics.liveNow.title')));
    await waitFor(() => expect(within(live).getByRole('link', { name: 'web' })).toBeInTheDocument());
    expect(within(live).getByText(/^24\.3\/s requests\/s, 18 in flight, 18 connections, 2 WebSocket tunnels, and 0 SSE streams at/)).toBeInTheDocument();
    const web = hrefOf(within(live).getByRole('link', { name: 'web' }));
    expect(web.pathname).toBe('/dashboard/analytics/requests');
    expect(web.searchParams.get('listener')).toBe('web');
    const echo = hrefOf(within(live).getByRole('link', { name: 'echo' }));
    expect(echo.pathname).toBe('/dashboard/analytics/tcp-sessions');
    expect(within(live).getByText('Joels-MacBook-Pro:29101')).toBeInTheDocument();
    expect(within(live).getByText(t('analytics.instance.states.Drained'))).toBeInTheDocument();
    // One reading so far: the chart waits for the second.
    expect(within(live).getByText(t('analytics.liveNow.collecting'))).toBeInTheDocument();

    const drain = frameOf(t('analytics.drain.title'));
    expect(within(drain).getByText(/Other instances not ready: Joels-MacBook-Pro:29101 \(Drained\)/)).toBeInTheDocument();
    const origins = within(drain).getByRole('list', { name: t('analytics.drain.originsLabel') });
    expect(within(origins).getAllByRole('listitem')).toHaveLength(2);
    const stub = hrefOf(within(origins).getByRole('link', { name: 'stub-2' }));
    expect(stub.searchParams.get('origin')).toBe('stub-2');
    expect(stub.searchParams.get('from')).toBe('2026-12-08T07:06:37.754Z');
    expect(within(drain).getByText(t('analytics.drain.instanceReady', { inFlight: '5', tcp: '13' }))).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('pauses and resumes its own reloading', async () => {
    renderAt('/dashboard/analytics/live?range=hour');
    const live = await waitFor(() => frameOf(t('analytics.liveNow.title')));
    expect(within(live).getByText(new RegExp(t('analytics.liveNow.polling', { seconds: 5 }).replace(/[.]/g, '\\.')))).toBeInTheDocument();
    fireEvent.click(within(live).getByRole('button', { name: t('analytics.liveNow.pause') }));
    expect(within(live).getByRole('button', { name: t('analytics.liveNow.resume') })).toHaveAttribute('aria-pressed', 'true');
    expect(within(live).getByText(new RegExp(t('analytics.liveNow.pausedNote').replace(/[.]/g, '\\.')))).toBeInTheDocument();
  });
});

describe('Instances view against recorded server responses', () => {
  it('lists both instances with state, compares them, and shows process and shared store figures (AN-32, AN-35, AN-41, AN-42)', async () => {
    renderAt('/dashboard/analytics/instances?range=hour');
    const status = await waitFor(() => frameOf(t('analytics.instance.status.title')));
    await waitFor(() => expect(within(status).getByRole('table')).toBeInTheDocument());
    await waitFor(() => expect(within(within(status).getByRole('table')).getAllByText(/Joels-MacBook-Pro:2910[01]/)).toHaveLength(2));
    expect(within(status).getByText(t('analytics.instance.states.Drained'))).toBeInTheDocument();
    expect(within(status).getByText(t('analytics.instance.states.Ready'))).toBeInTheDocument();
    expect(within(status).getByText(t('analytics.instance.status.summary', { ready: '1', instances: '2' }))).toBeInTheDocument();

    const compare = frameOf(t('analytics.instance.compare.title'));
    await waitFor(() => expect(within(compare).getByRole('button', { name: 'Joels-MacBook-Pro:29100' })).toBeInTheDocument());

    const store = frameOf(t('analytics.instance.store.title'));
    await waitFor(() =>
      expect(
        within(store).getByText(t('analytics.instance.store.summary', { operations: '53,066', failures: '108', latency: '0.36 ms', fallbacks: '868' }))
      ).toBeInTheDocument()
    );
    const process = frameOf(t('analytics.instance.process.title'));
    expect(within(process).getAllByText(/Joels-MacBook-Pro:2910[01]/).length).toBeGreaterThanOrEqual(2);
    expect(unanswered).toEqual([]);
    // An instance in the table filters every chart to it.
    fireEvent.click(within(compare).getByRole('button', { name: 'Joels-MacBook-Pro:29100' }));
    await waitFor(() => expect(screen.getByTestId('location').textContent).toContain('instance=Joels-MacBook-Pro%3A29100'));
  });

  it('switches the comparison to latency at the toolbar percentile', async () => {
    renderAt('/dashboard/analytics/instances?range=hour&pct=p95');
    const compare = await waitFor(() => frameOf(t('analytics.instance.compare.title')));
    const select = within(compare).getByRole('combobox');
    fireEvent.change(select, { target: { value: 'latency' } });
    await waitFor(() => expect(within(compare).getByText(t('analytics.instance.compare.summary', { metric: 'Latency P95', instances: '2' }))).toBeInTheDocument());
    expect(within(compare).getByRole('columnheader', { name: t('analytics.instance.compare.colLatency', { pct: 'P95' }) })).toBeInTheDocument();
    await waitFor(() => expect(within(within(compare).getByRole('list', { name: t('analytics.chart.legend') })).getAllByRole('listitem')).toHaveLength(2));
    expect(unanswered).toEqual([]);
  });
});

describe('Security view against recorded server responses', () => {
  it('shows days to expiry per certificate and ACME off (AN-39)', async () => {
    renderAt('/dashboard/analytics/security?range=hour');
    const certificates = await waitFor(() => frameOf(t('analytics.acme.certificates.title')));
    const bars = await waitFor(() => within(certificates).getByRole('list', { name: t('analytics.acme.certificates.title') }));
    await waitFor(() => expect(within(bars).getByText('wb2.example.test')).toBeInTheDocument());
    expect(within(certificates).getAllByText(t('analytics.units.days', { value: '45', count: 45 })).length).toBeGreaterThan(0);
    const acme = frameOf(t('analytics.acme.title'));
    await waitFor(() => expect(within(acme).getByText(t('analytics.acme.disabled'))).toBeInTheDocument());
    expect(within(acme).getByText(t('analytics.acme.summary', { renewals: '0', failures: '0' }))).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });
});

describe('Protocols, TCP, and Connections additions against recorded server responses', () => {
  it('shows the origin protocol mix, fallbacks by origin, and WebSocket tunnels (AN-40, AN-24)', async () => {
    renderAt('/dashboard/analytics/protocols?range=hour');
    const mix = await waitFor(() => frameOf(t('analytics.originProtocol.title')));
    await waitFor(() => expect(within(within(mix).getByRole('list', { name: t('analytics.chart.legend') })).getByText('HTTP/1.1')).toBeInTheDocument());
    const downgrades = frameOf(t('analytics.originProtocol.downgradeTitle'));
    await waitFor(() => expect(within(downgrades).getByText(t('analytics.originProtocol.downgradeSummary', { downgrades: '0', fallbacks: '2,154' }))).toBeInTheDocument());
    fireEvent.click(within(downgrades).getByRole('radio', { name: t('analytics.originProtocol.modeOrigin') }));
    const origin = hrefOf(await within(downgrades).findByRole('link', { name: 'tls-h1' }));
    expect(origin.searchParams.get('origin')).toBe('tls-h1');

    const tunnels = frameOf(t('analytics.ws.title'));
    await waitFor(() => expect(within(tunnels).getByText(/tunnels opened; at most/)).toBeInTheDocument());
    const duration = frameOf(t('analytics.duration.ws.title'));
    await waitFor(() => expect(within(duration).getByText(/^P99 .* over 328 tunnels/)).toBeInTheDocument());
    expect(unanswered).toEqual([]);
  });

  it('reports TCP session duration at the toolbar percentile with every percentile listed (AN-45)', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour&pct=p95');
    const duration = await waitFor(() => frameOf(t('analytics.duration.tcp.title')));
    await waitFor(() => expect(within(duration).getByText(/^P95 .* over .* sessions \(P50 .*, P95 .*, P99 .*, P99\.9 .*, Average/)).toBeInTheDocument());
    const stats = duration.querySelector(`dl[aria-label="${t('analytics.duration.percentilesLabel')}"]`);
    expect(stats.querySelector('[data-active]').textContent).toContain('P95');
    expect(unanswered).toEqual([]);
  });

  it('shows capacity against the TCP listener and origin limits (AN-36)', async () => {
    renderAt('/dashboard/analytics/connections?range=hour');
    const capacity = await waitFor(() => frameOf(t('analytics.capacity.title')));
    await waitFor(() => expect(within(capacity).getByRole('link', { name: 'echo' })).toBeInTheDocument());
    const echo = hrefOf(within(capacity).getByRole('link', { name: 'echo' }));
    expect(echo.pathname).toBe('/dashboard/analytics/tcp-sessions');
    expect(within(capacity).getByRole('link', { name: 'stub-1' })).toBeInTheDocument();
    expect(within(capacity).getAllByText(/limit 40/).length).toBeGreaterThan(0);
    expect(unanswered).toEqual([]);
  });
});

describe('wave B views on the mock', () => {
  beforeEach(() => localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated'));

  it('renders the Live view with a draining origin and its pins countdown', async () => {
    renderAt('/dashboard/analytics/live');
    const drain = await waitFor(() => frameOf(t('analytics.drain.title')));
    await waitFor(() => expect(within(drain).getByText(/Affinity pins held, released now \(released\)\./)).toBeInTheDocument());
  });

  it('renders the Instances and Security views', async () => {
    const view = renderAt('/dashboard/analytics/instances');
    const store = await waitFor(() => frameOf(t('analytics.instance.store.title')));
    await waitFor(() => expect(within(store).getByText(/calls, .* failures/)).toBeInTheDocument());
    fireEvent.click(within(store).getByRole('radio', { name: t('analytics.instance.store.modes.latency') }));
    const process = frameOf(t('analytics.instance.process.title'));
    fireEvent.change(within(process).getByRole('combobox'), { target: { value: 'GcCollections' } });
    await waitFor(() => expect(within(process).getByText(t('analytics.instance.process.deltaNote'))).toBeInTheDocument());
    view.unmount();
    renderAt('/dashboard/analytics/security');
    const certificates = await waitFor(() => frameOf(t('analytics.acme.certificates.title')));
    await waitFor(() => expect(within(certificates).getByRole('list', { name: t('analytics.acme.certificates.title') }).children.length).toBeGreaterThan(0));
  });

  it('says the WebSocket and TCP duration charts do not apply to an HTTP/2 filter', async () => {
    renderAt('/dashboard/analytics/protocols?protocol=Http2');
    const tunnels = await waitFor(() => frameOf(t('analytics.ws.title')));
    expect(within(tunnels).getByText(t('analytics.ws.notApplicable'))).toBeInTheDocument();
    expect(within(frameOf(t('analytics.duration.ws.title'))).getByText(t('analytics.duration.ws.notApplicable'))).toBeInTheDocument();
  });

  it('opens Request History with the WebSocket protocol for a tunnel bucket', async () => {
    renderAt('/dashboard/analytics/protocols');
    const tunnels = await waitFor(() => frameOf(t('analytics.ws.title')));
    const buckets = await waitFor(() => {
      const found = within(tunnels).getAllByTestId('analytics-bucket');
      expect(found.length).toBeGreaterThan(10);
      return found;
    });
    fireEvent.focus(buckets[5]);
    fireEvent.keyDown(buckets[5], { key: 'Enter' });
    await waitFor(() => expect(screen.getByTestId('location').textContent).toContain('/dashboard/analytics/requests'));
    const target = new URL(screen.getByTestId('location').textContent, 'http://x');
    expect(Date.parse(target.searchParams.get('to')) - Date.parse(target.searchParams.get('from'))).toBeGreaterThan(0);
  });
});

describe('wave B helpers', () => {
  it('keeps one live reading per time, newest last, capped', () => {
    let history = [];
    history = appendReading(history, { asOfUtc: '2026-12-08T07:00:00Z', listeners: [{ listenerId: 'web', requestsPerSecond: 2 }] });
    history = appendReading(history, { asOfUtc: '2026-12-08T07:00:00Z', listeners: [] });
    history = appendReading(history, { asOfUtc: '2026-12-08T07:00:05Z', listeners: [], drainingOrigins: [{ identifier: 'a' }] });
    expect(history.map((reading) => reading.time)).toEqual([Date.parse('2026-12-08T07:00:00Z'), Date.parse('2026-12-08T07:00:05Z')]);
    expect(history[0].listeners.web.requestsPerSecond).toBe(2);
    expect(Object.keys(history[1].draining)).toEqual(['a']);
    let long = [];
    for (let index = 0; index < LIVE_HISTORY + 5; index += 1) long = appendReading(long, { asOfUtc: new Date(index * 5000).toISOString() });
    expect(long).toHaveLength(LIVE_HISTORY);
  });

  it('narrows live rows to the listener filter and orders protocols', () => {
    const live = {
      listeners: [{ listenerId: 'web' }, { listenerId: 'echo' }],
      connections: [
        { listenerId: 'web', protocol: 'Http2', open: 1 },
        { listenerId: 'web', protocol: 'Http11', open: 3 },
      ],
    };
    expect(liveRows(live, {}).map((row) => row.id)).toEqual(['web', 'echo']);
    expect(liveRows(live, {})[0].protocols.map((row) => row.protocol)).toEqual(['Http11', 'Http2']);
    expect(liveRows(live, { listener: 'ECHO' }).map((row) => row.id)).toEqual(['echo']);
  });

  it('counts down affinity pins', () => {
    const now = Date.parse('2026-12-08T07:00:00Z');
    expect(secondsUntil('2026-12-08T07:01:05Z', now)).toBe(65);
    expect(countdownText(t, 65)).toBe(t('analytics.drain.inMinutes', { minutes: 1, seconds: 5 }));
    expect(countdownText(t, 9)).toBe(t('analytics.drain.inSeconds', { seconds: 9 }));
    expect(countdownText(t, -1)).toBe(t('analytics.drain.released'));
    expect(countdownText(t, null)).toBeNull();
  });

  it('reads an instance state and uptime from its gauges', () => {
    const series = (value) => ({ points: [{ sampleCount: 1, last: value }, { sampleCount: 0 }] });
    expect(stateFromGauges(series(1), series(0), series(0))).toBe('Ready');
    expect(stateFromGauges(series(1), series(1), series(0))).toBe('Drained');
    expect(stateFromGauges(series(1), series(1), series(1))).toBe('ShuttingDown');
    expect(stateFromGauges(series(0), series(0), series(0))).toBe('Starting');
    expect(stateFromGauges(null, null, null)).toBeNull();
    expect(uptimeText(t, 90061)).toBe(t('analytics.instance.uptimeDays', { days: 1, hours: 1 }));
    expect(uptimeText(t, 3720)).toBe(t('analytics.instance.uptimeHours', { hours: 1, minutes: 2 }));
    expect(uptimeText(t, null)).toBeNull();
  });

  it('lists catalog instances with the live state for this instance', () => {
    const catalog = { instances: [{ instanceId: 'b', isAlive: true }, { instanceId: 'a', isAlive: true }] };
    const gauges = {
      series: [
        { gauge: 'InstanceReady', value: 'b', points: [{ sampleCount: 1, last: 1 }] },
        { gauge: 'InstanceDrained', value: 'b', points: [{ sampleCount: 1, last: 1 }] },
        { gauge: 'InstanceUptimeSeconds', value: 'c', points: [{ sampleCount: 1, last: 60 }] },
      ],
    };
    const rows = instanceRows(catalog, gauges, { instanceId: 'a', state: 'Ready' });
    expect(rows.map((row) => [row.id, row.state, row.uptime])).toEqual([
      ['a', 'Ready', null],
      ['b', 'Drained', null],
      ['c', null, 60],
    ]);
  });

  it('gives an instance that stopped reporting no state and counts ready only among those reporting', () => {
    // Three container runs: 'live' answers, 'old' and 'older' stopped flushing while their last sample said ready.
    const catalog = {
      instances: [
        { instanceId: 'old', isAlive: true },
        { instanceId: 'live', isAlive: true },
        { instanceId: 'older', isAlive: false },
      ],
    };
    const ready = (id) => ({ gauge: 'InstanceReady', value: id, points: [{ sampleCount: 1, last: 1 }] });
    const gauges = { series: [ready('old'), ready('older'), ready('gone'), { gauge: 'InstanceUptimeSeconds', value: 'gone', points: [{ sampleCount: 1, last: 5 }] }] };
    // The live route is newer than the catalog: 'old' has stopped since.
    const live = { instanceId: 'live', state: 'Ready', otherInstances: [{ instanceId: 'old', isAlive: false, state: null }, { instanceId: 'older', isAlive: false, state: null }] };
    const rows = instanceRows(catalog, gauges, live);
    expect(rows.map((row) => [row.id, row.reporting, row.state])).toEqual([
      ['gone', null, 'Ready'],
      ['live', true, 'Ready'],
      ['old', false, null],
      ['older', false, null],
    ]);
    const f = { exact: (value) => String(value) };
    expect(instanceSummary(t, f, rows)).toBe(t('analytics.instance.status.summaryStale', { ready: '2', reporting: '2', stale: '2' }));
    expect(instanceSummary(t, f, rows.slice(0, 2))).toBe(t('analytics.instance.status.summary', { ready: '2', instances: '2' }));
    expect(instanceSummary(t, f, [])).toBe('');
    expect(uptimeCell(t, { reporting: false, uptime: 120 })).toBe(MISSING_VALUE);
    expect(uptimeCell(t, { reporting: true, uptime: 3720 })).toBe(t('analytics.instance.uptimeHours', { hours: 1, minutes: 2 }));
    expect(uptimeCell(t, { reporting: null, uptime: null })).toBe('-');
    expect([...staleInstances(catalog)]).toEqual(['older']);
  });

  it('states the staleness window from the catalog flush interval when it has one', () => {
    const help = t('analytics.instance.status.help');
    expect(help).toContain('two flush intervals');
    expect(statusHelp(t, { settings: { flushIntervalSeconds: 15 } })).toBe(`${help} ${t('analytics.instance.status.flushWindow', { seconds: 30 })}`);
    expect(statusHelp(t, null)).toBe(help);
  });

  it('reads analytics storage from the storage route when the catalog cannot measure it', () => {
    const x = { t, f: { bytes: (value) => `${value} B` } };
    expect(storedBytesTile({ catalog: { storedBytes: 10 }, storage: null }, x)).toEqual({ value: '10 B' });
    expect(storedBytesTile({ catalog: { storedBytes: null }, storage: null }, x).value).toBe(MISSING_VALUE);
    const storage = {
      estimated: true,
      groups: [
        { group: 'AnalyticsRollups', category: 'Analytics', bytes: 100 },
        { group: 'Samples', category: 'Analytics', bytes: 20 },
        { group: 'RequestHistory', category: 'History', bytes: 5000 },
      ],
    };
    expect(storedBytesTile({ catalog: { storedBytes: null }, storage }, x)).toEqual({ value: '120 B', note: t('analytics.kpiNotes.estimated') });
    expect(storedBytesTile({ catalog: {}, storage: { ...storage, estimated: false } }, x)).toEqual({ value: '120 B', note: null });
  });

  it('averages shared store time per call and merges connection lines per instance', () => {
    expect(averageLatencyMs([4, 0], [2000, 0])).toEqual([0.5, null]);
    const data = {
      series: [
        { gauge: 'ConnectionsOpen', value: 'a', points: [{ sampleCount: 1, average: 2 }, { sampleCount: 0 }] },
        { gauge: 'ConnectionsOpen', value: 'a', points: [{ sampleCount: 1, average: 3 }, { sampleCount: 0 }] },
      ],
    };
    expect(compareLines(data, 'connections', 'p99').map((line) => line.values)).toEqual([[5, null]]);
  });

  it('ranks capacity by peak share and skips unlimited origins', () => {
    const live = { listeners: [{ listenerId: 'echo', type: 'Tcp', openConnections: 10, maxConnections: 40 }, { listenerId: 'web', type: 'Http', openConnections: 3, maxConnections: null }] };
    const originGauges = { series: [{ gauge: 'OriginActiveRequests', value: 'stub', points: [{ sampleCount: 1, last: 4, max: 9 }] }] };
    const rows = capacityRows(live, { series: [] }, originGauges, [
      { identifier: 'stub', maxParallelRequests: 10, connection: { maxConnections: 0 } },
    ]);
    expect(rows.map((row) => [row.id, row.now, row.peak, row.limit, row.share])).toEqual([
      ['requests:stub', 4, 9, 10, 0.9],
      ['listener:echo', 10, 10, 40, 0.25],
    ]);
  });

  it('orders origin protocols and sums downgrades per origin', () => {
    const data = {
      series: [
        { value: null, points: [{ count: 1 }] },
        { value: 'Http2', points: [{ count: 2 }] },
        { value: 'Http11', points: [{ count: 3 }] },
      ],
    };
    expect(originProtocolLines(data, t).map((line) => line.key)).toEqual(['Http11', 'Http2', '(none)']);
    const downgrades = { series: [{ value: 'a', points: [{ counterValue: 2 }, { counterValue: 1 }] }] };
    const fallbacks = { series: [{ value: 'b', points: [{ counterValue: 5 }] }, { other: true, value: '(other)', points: [{ counterValue: 9 }] }] };
    expect(downgradeRows(downgrades, fallbacks)).toEqual([
      { origin: 'b', downgrades: 0, fallbacks: 5 },
      { origin: 'a', downgrades: 3, fallbacks: 0 },
    ]);
  });

  it('ranks certificates by days left and tones them', () => {
    const response = {
      series: [
        { gauge: 'CertificateDaysToExpiry', value: 'b', points: [{ sampleCount: 1, last: 80 }] },
        { gauge: 'CertificateDaysToExpiry', value: 'a', points: [{ sampleCount: 1, last: 10 }] },
      ],
    };
    expect(certificateRows(response).map((row) => row.name)).toEqual(['a', 'b']);
    expect([expiryTone(10), expiryTone(20), expiryTone(80), expiryTone(null)]).toEqual(['danger', 'warning', 'success', 'neutral']);
  });
});
