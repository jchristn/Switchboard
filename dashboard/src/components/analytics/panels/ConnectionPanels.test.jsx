// The TCP and Connections views' panels (AN-04, AN-05, AN-15, AN-17, AN-65, AN-66, AN-68): against responses a
// real Switchboard sent (test/fixtures/analytics/tcp-connections.json, recorded with a TCP listener `resp`, a TCP
// endpoint `echo`, and two TCP echo origins, one stopped mid-run, driving clean closes, client and origin resets,
// origin closes, idle timeouts, dial failures, and held connections), and against the mock. Covers rendering, the
// close-reason toggle, the click-through to TCP Sessions with its filters, and the percentile switch.

import { describe, it, expect, vi, beforeEach, afterEach, afterAll } from 'vitest';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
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
import { liveListenerRows } from './ConnectionsPanels';

const t = (key, opts) => i18n.t(key, opts);
const FIXTURE = resolve(process.cwd(), 'src/test/fixtures/analytics/tcp-connections.json');
// Recording: SB_RECORD=http://127.0.0.1:<management port> (admin token in SB_RECORD_TOKEN) answers every request
// from that server and rewrites the fixture afterwards. Values asserted below then need checking again.
const RECORD = process.env.SB_RECORD || '';
const RECORDED = existsSync(FIXTURE) ? JSON.parse(readFileSync(FIXTURE, 'utf8')) : {};

/**
 * The fixture key of a request: path without the base, then the query sorted by name. A custom window (the
 * all-time note's 90 days ending at the next hour) moves with the clock, so its bounds are keyed as `*`.
 */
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
// covers them, so their requests are not counted as unanswered here.
const WAVE_C_OPS = /counter=(History|Dns|ProxyV2)|metric=HistoryQueueDepth|protocol=TcpProxyV2/;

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
const location = () => new URL(screen.getByTestId('location').textContent, 'http://x');

beforeEach(() => {
  localStorage.clear();
  installFetch();
  const client = new ApiClient('http://gw.test:8000', 'tok');
  // History tabs reached by a click-through mount with these; they are not under test here.
  mocks.auth.apiClient = Object.assign(client, {
    enumerateListeners: vi.fn().mockResolvedValue({ objects: [], totalRecords: 0 }),
  });
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

afterAll(() => {
  if (RECORD) writeFileSync(FIXTURE, `${JSON.stringify(RECORDED)}\n`);
});

describe('TCP view against recorded server responses', () => {
  it('fills the KPI tiles (AN-66) and every chart from real data', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour');
    const row = await screen.findByTestId('analytics-kpis');
    const tile = (key) => row.querySelector(`[data-kpi="${key}"]`).textContent;
    await waitFor(() => expect(tile('tcpAccepted')).toContain('141'));
    expect(tile('tcpAccepted')).toContain(t('analytics.kpiNotes.allTime', { value: '142' }));
    expect(tile('tcpActive')).toContain('1');
    expect(tile('tcpConnectSuccess')).toContain('56.7%');
    expect(tile('tcpFailureReset')).toContain('50.4%');
    expect(tile('tcpDialLatency')).toMatch(/ms/);
    expect(within(row).queryByText(t('analytics.kpiNotes.failed'))).toBeNull();

    // AN-05: outcome groups in contract order with their counts, and links to the matching sessions.
    await waitFor(() => expect(screen.getByText(/141 connections ended/)).toBeInTheDocument());
    const outcomes = frameOf(t('analytics.conn.outcomes.title'));
    const legend = within(outcomes).getByRole('list', { name: t('analytics.chart.legend') });
    expect(within(legend).getAllByRole('listitem').map((item) => item.textContent)).toEqual(['Clean', 'Dial failure', 'Reset or timeout']);
    const dial = within(outcomes).getByRole('link', { name: 'Dial failure (61)' });
    const href = new URL(dial.getAttribute('href'), 'http://x');
    expect(href.pathname).toBe('/dashboard/analytics/tcp-sessions');
    expect(href.searchParams.get('outcome')).toBe('DialFailure');
    expect(href.searchParams.get('range')).toBe('hour');

    // AN-15, AN-68, AN-65.
    expect(await screen.findByText(t('analytics.conn.throughput.summary', { in: '896.52 KB', out: '1.45 MB' }))).toBeInTheDocument();
    expect(await screen.findByText(/^Peak 18, average/)).toBeInTheDocument();
    expect(await screen.findByText(/^P99 .* over 81 connections\.$/)).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('switches the outcome chart to each close reason as a share, and links a reason to its sessions', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour');
    await waitFor(() => expect(screen.getByText(/141 connections ended/)).toBeInTheDocument());
    const outcomes = frameOf(t('analytics.conn.outcomes.title'));
    fireEvent.click(within(outcomes).getByRole('radio', { name: t('analytics.conn.outcomes.modeReason') }));
    await waitFor(() => expect(within(outcomes).getByRole('link', { name: 'Origin reset (3)' })).toBeInTheDocument());
    const href = new URL(within(outcomes).getByRole('link', { name: 'Origin reset (3)' }).getAttribute('href'), 'http://x');
    expect(href.searchParams.get('closeReason')).toBe('OriginRst');
    expect(within(outcomes).getByText(t('analytics.conn.outcomes.helpReason'))).toBeInTheDocument();
    // Shares are in the data table; a bucket where nothing ended is a gap, not 0%.
    fireEvent.click(within(outcomes).getByRole('button', { name: t('analytics.chart.showTable') }));
    const table = within(outcomes).getByRole('table');
    expect(within(table).getAllByText('100%').length).toBeGreaterThan(0);
    expect(within(table).getAllByText(t('analytics.chart.gap')).length).toBeGreaterThan(0);
    expect(unanswered).toEqual([]);
  });

  it('opens TCP Sessions for a clicked bucket with its window and the toolbar filters', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour');
    await waitFor(() => expect(screen.getByText(/141 connections ended/)).toBeInTheDocument());
    const outcomes = frameOf(t('analytics.conn.outcomes.title'));
    const buckets = within(outcomes).getAllByTestId('analytics-bucket');
    expect(buckets).toHaveLength(60);
    fireEvent.focus(buckets[50]);
    fireEvent.keyDown(buckets[50], { key: 'Enter' });
    await waitFor(() => expect(location().pathname).toBe('/dashboard/analytics/tcp-sessions'));
    const from = new Date(location().searchParams.get('from')).getTime();
    const to = new Date(location().searchParams.get('to')).getTime();
    expect(to - from).toBe(60000);
  });

  it('draws the toolbar percentile heavier and reports it (AD10)', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour&pct=p95');
    expect(await screen.findByText(/^P95 .* over 81 connections\.$/)).toBeInTheDocument();
    const dial = frameOf(t('analytics.conn.dial.title'));
    expect(within(dial).getByRole('radio', { name: t('analytics.conn.dial.modeOrigin', { pct: 'P95' }) })).toBeInTheDocument();
    const widths = [...dial.querySelectorAll('path')].map((path) => path.getAttribute('stroke-width'));
    expect(widths.filter((width) => width === '3.5')).toHaveLength(1);
    expect(unanswered).toEqual([]);
  });
});

describe('Connections view against recorded server responses', () => {
  it('shows live connections per listener (AN-04), concurrency (AN-68), and churn (AN-17)', async () => {
    renderAt('/dashboard/analytics/connections?range=hour');
    const live = await waitFor(() => frameOf(t('analytics.conn.live.title')));
    await waitFor(() => expect(within(live).getByRole('link', { name: 'resp' })).toBeInTheDocument());
    const resp = new URL(within(live).getByRole('link', { name: 'resp' }).getAttribute('href'), 'http://x');
    expect(resp.pathname).toBe('/dashboard/analytics/tcp-sessions');
    expect(resp.searchParams.get('listener')).toBe('resp');
    const http = new URL(within(live).getByRole('link', { name: 'default' }).getAttribute('href'), 'http://x');
    expect(http.pathname).toBe('/dashboard/analytics/requests');
    expect(within(live).getByText(/1 open, peak 18/)).toBeInTheDocument();
    expect(await screen.findByText(/^142 opened and 141 closed/)).toBeInTheDocument();
    expect(await screen.findByText(/^Peak 18, average/)).toBeInTheDocument();
    const row = screen.getByTestId('analytics-kpis');
    await waitFor(() => expect(row.querySelector('[data-kpi="avgConcurrent"]').textContent).toMatch(/0\.\d/));
    expect(unanswered).toEqual([]);
  });
});

describe('TCP and Connections views on the mock', () => {
  beforeEach(() => localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated'));

  it('renders every TCP chart with data', async () => {
    renderAt('/dashboard/analytics/tcp');
    await waitFor(() => expect(screen.getByText(/connections ended/)).toBeInTheDocument());
    for (const title of ['outcomes', 'throughput', 'dial']) {
      const frame = frameOf(t(`analytics.conn.${title}.title`));
      await waitFor(() => expect(within(frame).getAllByTestId('analytics-bucket').length).toBe(96));
    }
    expect(frameOf(t('analytics.conn.concurrency.titleTcp'))).toBeInTheDocument();
  });

  it('says the TCP charts do not apply when the protocol filter names HTTP only', async () => {
    renderAt('/dashboard/analytics/tcp?protocol=Http2');
    const outcomes = await waitFor(() => frameOf(t('analytics.conn.outcomes.title')));
    expect(within(outcomes).getByText(t('analytics.conn.notTcp'))).toBeInTheDocument();
    expect(within(frameOf(t('analytics.conn.dial.title'))).getByText(t('analytics.conn.notTcp'))).toBeInTheDocument();
  });

  it('splits concurrency by listener', async () => {
    renderAt('/dashboard/analytics/connections');
    const frame = await waitFor(() => frameOf(t('analytics.conn.concurrency.title')));
    fireEvent.change(within(frame).getByRole('combobox'), { target: { value: 'listener' } });
    await waitFor(() => expect(within(frame).getByRole('radio', { name: t('analytics.conn.concurrency.average') })).toBeInTheDocument());
    await waitFor(() => expect(within(within(frame).getByRole('list', { name: t('analytics.chart.legend') })).getAllByRole('listitem').length).toBeGreaterThan(1));
  });
});

describe('liveListenerRows', () => {
  const live = {
    listeners: [
      { listenerId: 'web', type: 'Http', bound: true, openConnections: 108, peakConnectionsLastHour: 140, maxConnections: null },
      { listenerId: 'resp', type: 'Tcp', bound: true, openConnections: 412, peakConnectionsLastHour: 450, maxConnections: 1000 },
    ],
    connections: [
      { listenerId: 'web', protocol: 'Http2', open: 8, peakLastHour: 12 },
      { listenerId: 'web', protocol: 'Http11', open: 100, peakLastHour: 130 },
      { listenerId: 'resp', protocol: 'Tcp', open: 412, peakLastHour: 450 },
    ],
  };

  it('narrows to the listener and protocol filters', () => {
    expect(liveListenerRows(live, {}).map((row) => [row.id, row.open, row.peak])).toEqual([
      ['web', 108, 140],
      ['resp', 412, 450],
    ]);
    expect(liveListenerRows(live, {}).at(0).protocols.map((row) => row.protocol)).toEqual(['Http11', 'Http2']);
    expect(liveListenerRows(live, { protocol: 'Http2' }).map((row) => [row.id, row.open, row.peak])).toEqual([['web', 8, 12]]);
    expect(liveListenerRows(live, { listener: 'RESP' }).map((row) => row.id)).toEqual(['resp']);
  });
});
