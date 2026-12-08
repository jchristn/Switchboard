// The instance comparison (AN-35) on the Instances view since it splits HTTP from TCP (UT-03), against answers a
// real Switchboard sent (test/fixtures/analytics/instances/comparison.json): one instance with an HTTP listener `web`
// that served 120 requests, and a TCP listener `tcp1` that relayed 8 echo connections, two of them held for 20
// seconds. Before UT-03 the table counted 128 requests with a P99 of 20 s; now requests and latency are HTTP only and
// the TCP connections and their duration have their own columns. Also the pure helpers.
//
// To record again: run a server like that with its management API on 127.0.0.1:18600 (admin token sbadmin), then
//   SB_RECORD=http://127.0.0.1:18600 npx vitest run src/components/analytics/panels/InstanceComparison.real.test.jsx

import { describe, it, expect, vi, beforeEach, afterEach, afterAll } from 'vitest';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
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
import { ApiClient } from '../../../utils/api';
import { comparisonRows, compareRequest } from './InstancesPanels';
import { isInstanceComparisonRequest } from '../../../test/instanceComparisonRequests';

const t = (key, opts) => i18n.t(key, opts);
const FIXTURE = resolve(process.cwd(), 'src/test/fixtures/analytics/instances/comparison.json');
const RECORD = process.env.SB_RECORD || '';
const RECORDED = existsSync(FIXTURE) ? JSON.parse(readFileSync(FIXTURE, 'utf8')) : {};
const INSTANCE = 'joels-mbp:18600';

/** The fixture key of a request: path without the base, then the query sorted by name, window times as `*`. */
const keyOf = (url) => {
  const parsed = new URL(url);
  const path = parsed.pathname.replace('/_sb/v1.0', '');
  for (const name of ['fromUtc', 'toUtc']) if (parsed.searchParams.has(name)) parsed.searchParams.set(name, '*');
  const query = [...parsed.searchParams.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([k, v]) => `${k}=${v}`).join('&');
  return query ? `${path}?${query}` : path;
};

const realFetch = global.fetch;
const notFound = () => new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });

// Only the comparison's own requests and the catalog are recorded; the rest of the Instances view is answered 404
// (OpsPanels.test.jsx and WaveCOpsPanels.real.test.jsx cover it).
function installFetch() {
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    if (path !== '/analytics/catalog' && !isInstanceComparisonRequest(path, parsed.searchParams)) return notFound();
    const key = keyOf(url);
    if (RECORD && !(key in RECORDED)) {
      const answer = await realFetch(`${RECORD}${parsed.pathname}${parsed.search}`, { headers: { Authorization: 'Bearer sbadmin' } });
      if (answer.ok) RECORDED[key] = await answer.json();
    }
    if (!(key in RECORDED)) return notFound();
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
const cellOf = (table, row, column) => {
  const headers = within(table).getAllByRole('columnheader').map((cell) => cell.textContent);
  const index = headers.indexOf(column);
  return within(row).getAllByRole('cell')[index];
};

beforeEach(() => {
  localStorage.clear();
  installFetch();
  mocks.auth.apiClient = Object.assign(new ApiClient('http://gw.test:8000', 'tok'), {
    enumerateListeners: vi.fn().mockResolvedValue({ objects: [], totalRecords: 0 }),
  });
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

afterAll(() => {
  if (RECORD) {
    mkdirSync(dirname(FIXTURE), { recursive: true });
    writeFileSync(FIXTURE, `${JSON.stringify(RECORDED, null, 2)}\n`);
  }
});

describe('Instance comparison against recorded server responses (UT-03)', () => {
  it('counts HTTP requests and their latency apart from TCP connections and their duration', async () => {
    renderAt('/dashboard/analytics/instances?range=hour');
    const compare = await waitFor(() => frameOf(t('analytics.instance.compare.title')));
    const table = await waitFor(() => within(compare).getByRole('table'));
    const row = within(table).getByRole('button', { name: INSTANCE }).closest('tr');
    expect(cellOf(table, row, t('analytics.instance.compare.colRequests')).textContent).toBe('120');
    expect(cellOf(table, row, t('analytics.instance.compare.colTcpConnections')).textContent).toBe('8');
    // HTTP latency is milliseconds; the held TCP connections (20 s) show only in the TCP session column.
    expect(cellOf(table, row, t('analytics.instance.compare.colLatency', { pct: 'P99' })).textContent).toMatch(/ms$/);
    expect(cellOf(table, row, t('analytics.instance.compare.colTcpDuration', { pct: 'P99' })).textContent).toMatch(/^20(\.\d+)? s$/);
    const header = within(table).getByRole('columnheader', { name: t('analytics.instance.compare.colTcpConnections') });
    expect(header).toHaveAttribute('title', t('analytics.instance.compare.colTcpConnectionsTip'));

    // The chart's requests are HTTP only too.
    const calls = global.fetch.mock.calls.map(([url]) => new URL(url));
    const series = calls.find((url) => url.pathname.endsWith('/analytics/series') && url.searchParams.get('groupBy') === 'instance');
    expect(series.searchParams.get('protocol')).toBe('Http11,Http2,Http3,WebSocket,Sse,Grpc');

    // An instance in the table filters every chart to it.
    fireEvent.click(within(table).getByRole('button', { name: INSTANCE }));
    await waitFor(() => expect(screen.getByTestId('location').textContent).toContain('instance=joels-mbp%3A18600'));
  });

  it('switches the comparison to HTTP latency at the toolbar percentile', async () => {
    renderAt('/dashboard/analytics/instances?range=hour&pct=p95');
    const compare = await waitFor(() => frameOf(t('analytics.instance.compare.title')));
    fireEvent.change(within(compare).getByRole('combobox'), { target: { value: 'latency' } });
    await waitFor(() => expect(within(compare).getByText(t('analytics.instance.compare.summary', { metric: 'Latency P95', instances: '1' }))).toBeInTheDocument());
    expect(within(compare).getByRole('columnheader', { name: t('analytics.instance.compare.colLatency', { pct: 'P95' }) })).toBeInTheDocument();
    expect(within(compare).getByRole('columnheader', { name: t('analytics.instance.compare.colTcpDuration', { pct: 'P95' }) })).toBeInTheDocument();
  });
});

describe('instance comparison helpers', () => {
  it('scopes requests, error rate, and latency to the HTTP protocols, and nothing else', () => {
    const [, requests] = compareRequest({ range: 'hour', pct: 'p99' }, 'requests');
    expect(requests.protocol).toBe('Http11,Http2,Http3,WebSocket,Sse,Grpc');
    expect(compareRequest({ range: 'hour', pct: 'p99' }, 'latency')[1].protocol).toBe('Http11,Http2,Http3,WebSocket,Sse,Grpc');
    expect(compareRequest({ range: 'hour', pct: 'p99', protocol: 'Http2,Tcp' }, 'errorRate')[1].protocol).toBe('Http2');
    expect(compareRequest({ range: 'hour', pct: 'p99' }, 'throughput')[1].protocol).toBeUndefined();
    // A protocol filter of TCP only leaves the HTTP measures nothing to draw.
    expect(compareRequest({ range: 'hour', pct: 'p99', protocol: 'Tcp' }, 'requests')).toBeNull();
  });

  it('joins the HTTP and TCP breakdowns per instance and adds up the bytes', () => {
    const rows = comparisonRows(
      [{ value: 'a', count: 120, bytesIn: 10, bytesOut: 20 }, { value: '(other)', other: true, count: 1 }],
      [{ value: 'a', count: 8, bytesIn: 1, bytesOut: 2 }, { value: 'b', count: 3, bytesIn: 4, bytesOut: 5 }]
    );
    expect(rows.map((row) => row.value)).toEqual(['a', 'b']);
    expect(rows[0]).toMatchObject({ bytesIn: 11, bytesOut: 22 });
    expect(rows[0].http.count).toBe(120);
    expect(rows[0].tcp.count).toBe(8);
    expect(rows[1].http).toBeNull();
    expect(comparisonRows(undefined, undefined)).toEqual([]);
  });
});
