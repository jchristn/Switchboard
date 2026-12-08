// The wave C operations panels (AN-48, AN-52, AN-53, AN-58) against recorded answers of a real Switchboard, with the
// mock off. The recording (test/fixtures/analytics/ops/wave-c-ops-hour.json) is every answer the Instances, TCP,
// and Origins views and the Management API usage panel asked for over the last hour, from an instance with an HTTP
// listener `web` whose endpoint `api` samples request history at 0.5, a TCP listener `tcp1` whose endpoint `pp`
// sends PROXY v2 to a PROXY-aware echo (`pp-echo`) and samples TCP session history at 0.5, an origin `expand-web`
// on `localhost` expanded to 127.0.0.1 and ::1, an origin `dyn-web` whose host name was changed from `localhost`
// to 127.0.0.1 (one address removed), an origin `ghost` that does not resolve, and management API calls by two
// credentials (`deploy-bot`, `audit-bot`), the admin token, anonymous callers, and two sign-ins.
//
// To record again: run a server like that on 127.0.0.1:24900, then
//   SB_RECORD_LIVE=http://127.0.0.1:24900 npx vitest run src/components/analytics/panels/WaveCOpsPanels.real.test.jsx
// All-zero buckets are dropped from the file and rebuilt here from `PointCount` and `ZeroPoint`.

import { describe, it, expect, vi, beforeEach, afterEach, afterAll } from 'vitest';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { render, screen, waitFor, within, fireEvent } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import ManagementUsagePanel from './ManagementUsagePanel';
import { ApiClient, analyticsMockScenario } from '../../../utils/api';
import { isOriginPressureRequest } from '../../../test/originPressureRequests';
import { isStorageRequest } from '../../../test/storageRequests';
import { isInstanceComparisonRequest } from '../../../test/instanceComparisonRequests';

const t = (key, opts) => i18n.t(key, opts);
const FIXTURE = resolve(process.cwd(), 'src/test/fixtures/analytics/ops/wave-c-ops-hour.json');
const LIVE = process.env.SB_RECORD_LIVE || null;
const WINDOW_PARAMS = ['fromUtc', 'toUtc', 'start', 'end'];
const RECORDED = LIVE || !existsSync(FIXTURE) ? {} : JSON.parse(readFileSync(FIXTURE, 'utf8'));

/** The lookup key of a request: path and sorted query, with window times left out (they move with the clock). */
function keyOf(path, params) {
  const entries = [...params.entries()]
    .map(([name, value]) => [name, WINDOW_PARAMS.includes(name) ? '*' : value])
    .sort(([a], [b]) => a.localeCompare(b));
  return `${path}?${new URLSearchParams(entries).toString()}`;
}

const isZero = (point) => !point.Count && !point.CounterValue && !point.SampleCount && !point.Open;

/** Drop the all-zero buckets of a series answer (kept: the count and one zero point to rebuild them). */
function compact(body) {
  if (!body || !Array.isArray(body.Series)) return body;
  return {
    ...body,
    Series: body.Series.map((series) => {
      const zero = series.Points.find(isZero);
      if (!zero) return series;
      const { BucketStartUtc, Open, ...ZeroPoint } = zero;
      void BucketStartUtc;
      void Open;
      return { ...series, PointCount: series.Points.length, ZeroPoint, Points: series.Points.filter((point) => !isZero(point)) };
    }),
  };
}

/** Put back the all-zero buckets the recording left out. */
function expand(body) {
  if (!body || !Array.isArray(body.Series)) return body;
  const step = body.BucketSeconds * 1000;
  const from = new Date(body.FromUtc).getTime();
  return {
    ...body,
    Series: body.Series.map(({ PointCount, ZeroPoint, ...series }) => {
      if (!PointCount) return series;
      const kept = new Map(series.Points.map((point) => [new Date(point.BucketStartUtc).getTime(), point]));
      const points = Array.from({ length: PointCount }, (_, index) => {
        const time = from + index * step;
        return kept.get(time) ?? { BucketStartUtc: new Date(time).toISOString().replace('.000Z', 'Z'), Open: false, ...ZeroPoint };
      });
      return { ...series, Points: points };
    }),
  };
}

const ANSWERS = new Map(
  Object.entries(RECORDED).map(([key, answer]) => {
    const [path, search] = key.split('?');
    return [keyOf(path, new URLSearchParams(search)), answer];
  })
);
const recording = {};
const realFetch = global.fetch;

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url, init) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const key = keyOf(path, parsed.searchParams);
    if (LIVE) {
      const response = await realFetch(`${LIVE}${parsed.pathname}${parsed.search}`, { method: init?.method ?? 'GET', headers: { Authorization: 'Bearer sbadmin' } });
      const text = await response.text();
      const body = text ? JSON.parse(text) : null;
      recording[key] = { status: response.status, body: compact(body) };
      return new Response(text, { status: response.status, headers: { 'Content-Type': 'application/json' } });
    }
    const answer = ANSWERS.get(key);
    if (!answer && (isOriginPressureRequest(path, parsed.searchParams) || isStorageRequest(path, parsed.searchParams) || isInstanceComparisonRequest(path, parsed.searchParams))) {
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    if (!answer) {
      unanswered.push(key);
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(JSON.stringify(expand(answer.body)), { status: answer.status, headers: { 'Content-Type': 'application/json' } });
  });
  return unanswered;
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

async function chart(title) {
  const figure = await screen.findByRole('figure', { name: title });
  await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0), { timeout: 5000 });
  return figure;
}

/** A recorded answer by path and query (window left out). */
const answer = (path, query) => ANSWERS.get(keyOf(path, new URLSearchParams(query)))?.body;
const counterTotal = (name, extra = {}) => answer('/analytics/series', { counter: name, metric: 'counter', range: 'hour', ...extra })?.Totals?.CounterValue;

let unanswered;

beforeEach(() => {
  localStorage.clear();
  unanswered = installFetch();
  mocks.auth.apiClient = new ApiClient('http://gw.test:8000', 'tok');
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

afterAll(() => {
  if (!LIVE) return;
  mkdirSync(dirname(FIXTURE), { recursive: true });
  const sorted = Object.fromEntries(Object.keys(recording).sort().map((key) => [key, recording[key]]));
  writeFileSync(FIXTURE, `${JSON.stringify(sorted)}\n`);
});

describe('wave C operations panels against recorded server answers', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('AN-48 on Instances: sampled-out rows on web and tcp1, management history under its own listener, and the queue gauge', async () => {
    renderAt('/dashboard/analytics/instances?range=hour');
    const figure = await chart(t('analyticsOps.history.title'));
    if (!LIVE) {
      const written = counterTotal('HistoryWritten');
      const sampled = counterTotal('HistorySampledOut');
      expect(written).toBeGreaterThan(0);
      expect(sampled).toBeGreaterThan(0);
      expect(within(figure).getByText(new RegExp(`${t('analyticsOps.history.counters.HistorySampledOut')} ${sampled}`))).toBeInTheDocument();
    }
    const bars = screen.getByRole('figure', { name: t('analyticsOps.history.barsTitle') });
    await waitFor(() => expect(within(bars).getAllByText(/web|tcp1|management/).length).toBeGreaterThan(0));
    // web and tcp1 open their history; the management listener has none to open.
    expect(within(bars).getByRole('link', { name: /web/ })).toBeInTheDocument();
    expect(within(bars).getByRole('link', { name: /tcp1/ }).getAttribute('href')).toMatch(/\/tcp-sessions\?/);
    expect(within(bars).queryByRole('link', { name: /management/ })).toBeNull();
    expect(within(bars).getByText('management', { selector: 'span' })).toBeInTheDocument();
    await chart(t('analyticsOps.history.queue.title'));
    if (!LIVE) expect(unanswered).toEqual([]);
  });

  it('AN-53 on TCP: thirty PROXY v2 connections through pp, 35 bytes each', async () => {
    renderAt('/dashboard/analytics/tcp?range=hour');
    const connections = await chart(t('analyticsOps.proxy.title'));
    expect(within(connections).getByText(/30 connections/)).toBeInTheDocument();
    expect(within(connections).getByText('pp')).toBeInTheDocument();
    const bytes = await chart(t('analyticsOps.proxy.bytesTitle'));
    expect(within(bytes).getByText(/35 B per connection on average/)).toBeInTheDocument();
    if (!LIVE) expect(counterTotal('ProxyV2HeaderBytes')).toBe(1050);
    if (!LIVE) expect(unanswered).toEqual([]);
  });

  it('AN-58 on Origins: two addresses for expand-web, one removed from dyn-web, failed lookups for ghost', async () => {
    renderAt('/dashboard/analytics/origins?range=hour');
    await chart(t('analyticsOps.dns.title'));
    const table = screen.getByRole('figure', { name: t('analyticsOps.dns.tableTitle') });
    await waitFor(() => expect(within(table).getByText('expand-web')).toBeInTheDocument());
    const expandRow = within(table).getByText('expand-web').closest('tr');
    expect(within(expandRow).getByText('localhost')).toBeInTheDocument();
    expect(within(expandRow).getAllByText('2').length).toBeGreaterThan(0);
    const dynRow = within(table).getByText('dyn-web').closest('tr');
    expect(within(dynRow).getByText('127.0.0.1')).toBeInTheDocument();
    const ghostRow = within(table).getByText('ghost').closest('tr');
    expect(within(ghostRow).getByText('sb-wave-c-ghost.invalid')).toBeInTheDocument();
    if (!LIVE) {
      expect(counterTotal('DnsAddressesRemoved')).toBeGreaterThan(0);
      expect(counterTotal('DnsResolutionFailures')).toBeGreaterThan(0);
      expect(unanswered).toEqual([]);
    }
  });

  it('AN-52 in the Management API tab: route groups, the two credentials, and the sign-ins', async () => {
    const onPick = vi.fn();
    render(
      <MemoryRouter>
        <ManagementUsagePanel start={new Date(Date.now() - 3600000).toISOString()} end={new Date().toISOString()} onPick={onPick} />
      </MemoryRouter>
    );
    const figure = await screen.findByRole('figure', { name: t('analyticsOps.mgmt.title') });
    await waitFor(() => expect(within(figure).getByRole('button', { name: 'origins' })).toBeInTheDocument());
    expect(within(figure).getByRole('button', { name: 'tcp-endpoints' })).toBeInTheDocument();
    expect(within(figure).getByText(t('analyticsOps.mgmt.unmatched'))).toBeInTheDocument();
    expect(within(figure).getByText(/Sign-ins: [1-9]\d*, failed sign-ins: [1-9]\d*/)).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsOps.mgmt.groupBy.principal') }));
    await waitFor(() => expect(within(figure).getByRole('button', { name: 'deploy-bot' })).toBeInTheDocument());
    expect(within(figure).getByRole('button', { name: 'audit-bot' })).toBeInTheDocument();
    expect(within(figure).getByText(t('analyticsOps.mgmt.anonymous'))).toBeInTheDocument();
    fireEvent.click(within(figure).getByRole('button', { name: 'deploy-bot' }));
    expect(onPick).toHaveBeenCalledWith({ user: 'deploy-bot' });
    if (!LIVE) expect(unanswered).toEqual([]);
  });
});
