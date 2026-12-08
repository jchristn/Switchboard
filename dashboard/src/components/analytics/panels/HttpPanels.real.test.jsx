// The HTTP chart panels against recorded answers of a real Switchboard, with the mock off. The recording
// (test/fixtures/analytics/http/views-hour.json) is every /analytics/* answer the Traffic, Protocols, Errors,
// Latency, and Throughput views asked for over the last hour, from an instance with two HTTP listeners (`web`,
// plain HTTP to a plain origin; `secure`, TLS to a TLS origin), one TCP echo listener, and mixed traffic: 200, 404,
// and 500 from the origin, 400 for unmatched paths, request bodies, large responses, and TCP relays. All-zero
// buckets were dropped from the file and are rebuilt here from `PointCount` and `ZeroPoint`.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';
import { isWaveCHttpRequest } from '../../../test/waveCHttpRequests';
import { isTrafficCardRequest } from '../../../test/trafficCardRequests';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ApiClient, analyticsMockScenario } from '../../../utils/api';

const t = (key, opts) => i18n.t(key, opts);
const RECORDED = JSON.parse(readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics/http/views-hour.json'), 'utf8'));

/** The lookup key of a request: path and sorted query, with a custom window's times left out (the all-time note). */
function keyOf(path, params) {
  const entries = [...params.entries()]
    .map(([name, value]) => [name, name === 'fromUtc' || name === 'toUtc' ? '*' : value])
    .sort(([a], [b]) => a.localeCompare(b));
  return `${path}?${new URLSearchParams(entries).toString()}`;
}

const ANSWERS = new Map(
  Object.entries(RECORDED).map(([key, answer]) => {
    const [path, search] = key.split('?');
    return [keyOf(path, new URLSearchParams(search)), answer];
  })
);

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

/**
 * Requests of the wave B panels on the Errors and Latency views (AN-16, AN-23, AN-28, AN-33), which this recording
 * predates; WaveBPanels.real.test.jsx replays them from their own recording.
 */
const WAVE_B = (path, params) =>
  path === '/analytics/slow-requests' ||
  params.get('metric') === 'counter' && /^Timeouts|^CorsPreflights$/.test(params.get('counter') ?? '') ||
  (path === '/analytics/breakdown' && ['overhead', 'origin'].includes(params.get('latency'))) ||
  (params.get('latency') === 'overhead' && params.get('percentiles') === 'p50,p95,p99,p999,avg') ||
  (params.get('source') ?? '').startsWith('NoRoute,Blocked');

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const answer = ANSWERS.get(keyOf(path, parsed.searchParams));
    if (!answer) {
      if (WAVE_B(path, parsed.searchParams) || isWaveCHttpRequest(path, parsed.searchParams) || isTrafficCardRequest(path, parsed.searchParams)) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
      unanswered.push(`${path}?${parsed.searchParams.toString()}`);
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
  await waitFor(() => expect(within(figure).getAllByTestId('analytics-bucket')).toHaveLength(60));
  return figure;
}

const recordedTotals = (prefix) => RECORDED[Object.keys(RECORDED).find((key) => key.startsWith(prefix))].body.Totals;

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

describe('HTTP panels against recorded server answers', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('AN-01 and AN-67 on Traffic: every listener with its type, the total, and the all-time note', async () => {
    renderAt('/dashboard/analytics/traffic?range=hour');
    const figure = await chart(t('analytics.http.byListener.title'));
    for (const name of ['web (HTTP)', 'secure (HTTP)', 'echo (TCP)']) expect(within(figure).getByText(name)).toBeInTheDocument();
    const total = recordedTotals('/analytics/series?groupBy=listener&metric=requests').Count;
    expect(within(figure).getByText(new RegExp(`${total} in total`))).toBeInTheDocument();
    const row = screen.getByTestId('analytics-kpis');
    await waitFor(() => expect(row.querySelector('[data-kpi="requestsHttp"]').textContent).toMatch(/all time/));
    expect(within(row).queryByText(t('analytics.kpiNotes.failed'))).toBeNull();
    expect(unanswered).toEqual([]);
  });

  it('AN-02 on Protocols: HTTP/1.1 and TCP from real traffic', async () => {
    renderAt('/dashboard/analytics/protocols?range=hour');
    const figure = await chart(t('analytics.http.byProtocol.title'));
    expect(within(figure).getByText(t('analytics.protocols.Http11'))).toBeInTheDocument();
    expect(within(figure).getByText(t('analytics.protocols.Tcp'))).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('AN-07 and AN-06 on Errors: client and server errors, and 400 generated by Switchboard for no route', async () => {
    renderAt('/dashboard/analytics/errors?range=hour');
    const errors = await chart(t('analytics.http.errorRate.title'));
    const totals = recordedTotals('/analytics/series?groupBy=none&metric=errors');
    expect(within(errors).getByText(new RegExp(`${totals.clientErrorCount ?? totals.ClientErrorCount} client errors`))).toBeInTheDocument();
    const status = screen.getByRole('figure', { name: t('analytics.http.status.title') });
    const links = await within(status).findAllByTestId('analytics-bar-link');
    expect(links.slice(0, 4).map((link) => link.textContent.slice(0, 3))).toEqual(['200', '400', '404', '500']);
    const noRoute = within(status).getByText(t('analytics.http.sources.NoRoute'));
    expect(noRoute.getAttribute('href')).toBe('/dashboard/analytics/requests?range=hour&status=4xx');
    expect(unanswered).toEqual([]);
  });

  it('AN-08, AN-64, and AN-65 on Latency: percentiles, the origin split, origin setup, and connection reuse', async () => {
    renderAt('/dashboard/analytics/latency?range=hour');
    await chart(t('analytics.http.latency.totalTitle'));
    await chart(t('analytics.http.latency.ttfbTitle'));
    await chart(t('analytics.http.latency.splitTitle', { pct: t('analytics.percentiles.p99') }));
    await chart(t('analytics.http.setup.originTitle'));
    const reuse = await chart(t('analytics.http.setup.reuseTitle'));
    expect(within(reuse).getByText(/new and .* reused/)).toBeInTheDocument();
    // Client TLS and accept-to-first-request are not measured in this version (AD19): the chart says so plainly.
    const client = screen.getByRole('figure', { name: t('analytics.http.setup.clientTitle') });
    expect(within(client).getByText(t('analytics.http.setup.clientNotMeasured'))).toBeInTheDocument();
    expect(within(client).queryByText(t('analytics.http.setup.none'))).toBeNull();
    expect(unanswered).toEqual([]);
  });

  it('AN-09 on Throughput: bytes in and out per second by listener', async () => {
    renderAt('/dashboard/analytics/throughput?range=hour');
    const bytesOut = await chart(t('analytics.http.throughput.bytesOutTitle'));
    await chart(t('analytics.http.throughput.bytesInTitle'));
    expect(within(bytesOut).getByText('echo (TCP)')).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });
});
