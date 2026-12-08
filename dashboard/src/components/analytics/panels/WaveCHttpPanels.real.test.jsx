// The wave C HTTP panels (AN-43, AN-46, AN-47, AN-49, AN-50, AN-51, AN-54, AN-59) against recorded answers of a
// real Switchboard, with the mock off. The recording (test/fixtures/analytics/http/wave-c-hour.json) is every
// /_sb/v1.0 answer the Hotspots, Throughput, Protocols, Errors, Policies, and Security views asked for over the
// last hour, from an instance with a plain listener (`web`, h2c) and a TLS listener (`secure`, HTTP/1.1 and HTTP/2
// through ALPN), and traffic with varied Host headers and User-Agents, an API key (`billing-batch`), gzip
// responses and a gzip request body, 2 to 5 MiB downloads and 3 MiB uploads over a 1 MiB
// `LargeBodyThresholdBytes`, server-sent event streams of five events, and gRPC calls (OK, NOT_FOUND,
// FAILED_PRECONDITION) through the gRPC test origin. All-zero buckets were dropped from the file and are rebuilt
// here from `PointCount` and `ZeroPoint`.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ApiClient, analyticsMockScenario } from '../../../utils/api';

const t = (key, opts) => i18n.t(key, opts);
const RECORDED = JSON.parse(readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics/http/wave-c-hour.json'), 'utf8'));
const WINDOW_PARAMS = ['fromUtc', 'toUtc', 'createdAfterUtc', 'createdBeforeUtc'];

/** The lookup key of a request: path and sorted query, with window times left out (they move with the clock). */
function keyOf(path, params) {
  const entries = [...params.entries()]
    .map(([name, value]) => [name, WINDOW_PARAMS.includes(name) ? '*' : value])
    .sort(([a], [b]) => a.localeCompare(b));
  return `${path}?${new URLSearchParams(entries).toString()}`;
}

const ANSWERS = new Map(
  Object.entries(RECORDED).map(([key, answer]) => {
    const [path, search] = key.split('?');
    return [keyOf(path, new URLSearchParams(search || '')), answer];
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

/** A recorded answer's body, by path and query. */
const answerOf = (path, query) => ANSWERS.get(keyOf(path, new URLSearchParams(query)))?.body;
const HTTP = 'Http11,Http2,Http3,WebSocket,Sse,Grpc';

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const answer = ANSWERS.get(keyOf(path, parsed.searchParams));
    if (!answer) {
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

describe('wave C HTTP panels against recorded server answers', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('AN-43 and AN-49 on Hotspots: hosts without the port, User-Agent products, the credential, no uncounted error columns', async () => {
    renderAt('/dashboard/analytics/hotspots?range=hour');
    const hosts = await screen.findByRole('figure', { name: t('analyticsBreakdowns.hosts.title') });
    await within(hosts).findByText('shop.example.test');
    expect(within(hosts).getByText('api.example.test')).toBeInTheDocument();
    expect(within(hosts).queryByText(/api\.example\.test:/)).toBeNull();
    // The server counts no status per sketch value, so no column of zeros is shown.
    expect(within(hosts).queryByRole('columnheader', { name: t('analyticsSurfaces.columns.errors') })).toBeNull();

    const clients = screen.getByRole('figure', { name: t('analyticsBreakdowns.clients.title') });
    await within(clients).findByText('127.0.0.1');
    fireEvent.click(within(clients).getByRole('radio', { name: t('analyticsBreakdowns.clients.userAgent') }));
    for (const product of ['Mozilla', 'okhttp', 'grpc-go', 'curl']) expect(await within(clients).findByText(product)).toBeInTheDocument();
    fireEvent.click(within(clients).getByRole('radio', { name: t('analyticsBreakdowns.clients.credential') }));
    await within(clients).findByText('billing-batch');
    expect(unanswered).toEqual([]);
  });

  it('AN-46 and AN-59 on Throughput: body sizes up to the large downloads, and large bodies counted', async () => {
    renderAt('/dashboard/analytics/throughput?range=hour');
    const sizes = await screen.findByRole('figure', { name: t('analyticsBreakdowns.sizes.title') });
    const stats = await within(sizes).findByLabelText(t('analyticsBreakdowns.sizes.statsLabel'));
    await waitFor(() => expect(within(stats).getByText(t('analytics.percentiles.p99')).nextSibling.textContent).toMatch(/MB/));
    const response = answerOf('/analytics/histogram', { range: 'hour', measure: 'responseBytes', protocol: 'Http11,Http2,Http3,Sse,Grpc' });
    expect(response.Bins.some((bin) => bin.LowerBound >= 4194304 && bin.Count > 0)).toBe(true);
    await within(screen.getByRole('figure', { name: t('analyticsBreakdowns.sizes.byEndpointTitle') })).findByText('files');

    const large = await screen.findByRole('figure', { name: t('analyticsBreakdowns.large.title') });
    const total = (name) => answerOf('/analytics/series', { range: 'hour', metric: 'counter', counter: name }).Totals.CounterValue;
    expect(total('LargeRequestBodies')).toBeGreaterThan(0);
    expect(total('LargeResponseBodies')).toBeGreaterThan(0);
    await waitFor(() => expect(within(large).getByText(new RegExp(`Large responses ${total('LargeResponseBodies')}`))).toBeInTheDocument());
    expect(within(large).getByText(/threshold 1 MB/)).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('AN-51 on Protocols: SSE streams ended and five events per stream', async () => {
    renderAt('/dashboard/analytics/protocols?range=hour');
    const sse = await screen.findByRole('figure', { name: t('analyticsBreakdowns.sse.title') });
    await waitFor(() => expect(within(sse).getAllByTestId('analytics-bucket')).toHaveLength(60));
    expect(within(sse).getByText(/streams ended: \d+/)).toBeInTheDocument();
    fireEvent.click(within(sse).getByRole('radio', { name: t('analyticsBreakdowns.sse.modeEvents') }));
    await waitFor(() => expect(within(sse).getByText(/events per stream: 5/)).toBeInTheDocument());
    await screen.findByRole('figure', { name: t('analyticsBreakdowns.sse.duration.title') });
    expect(unanswered).toEqual([]);
  });

  it('AN-50 on Errors: gRPC OK, NOT_FOUND, and FAILED_PRECONDITION', async () => {
    renderAt('/dashboard/analytics/errors?range=hour');
    const grpc = await screen.findByRole('figure', { name: t('analyticsBreakdowns.grpc.title') });
    await within(grpc).findByText('NOT_FOUND');
    const names = [...grpc.querySelectorAll('.sb-an-bars__name')].map((node) => node.textContent);
    expect(names).toEqual(['OK', 'NOT_FOUND', 'FAILED_PRECONDITION']);
    expect(unanswered).toEqual([]);
  });

  it('AN-47 on Policies: compressed responses, a decompressed request, and bytes saved', async () => {
    renderAt('/dashboard/analytics/policies?range=hour');
    const counts = await screen.findByRole('figure', { name: t('analyticsBreakdowns.compression.title') });
    const total = (name) => answerOf('/analytics/series', { range: 'hour', metric: 'counter', counter: name }).Totals.CounterValue;
    await waitFor(() => expect(within(counts).getByText(new RegExp(`Responses compressed ${total('ResponsesCompressed')}`))).toBeInTheDocument());
    expect(total('RequestsDecompressed')).toBeGreaterThan(0);
    const saved = screen.getByRole('figure', { name: t('analyticsBreakdowns.compression.savedTitle') });
    await waitFor(() => expect(within(saved).getByText(/MB saved, .*% of response bytes/)).toBeInTheDocument());
    expect(unanswered).toEqual([]);
  });

  it('AN-54 on Security: TLS against plain by listener, HTTP/2 and HTTP/1.1 on the TLS listener, and what is not measured', async () => {
    renderAt('/dashboard/analytics/security?range=hour');
    expect((await screen.findByTestId('client-tls-not-measured')).textContent).toMatch(/Watson 8\.0\.1/);
    const listeners = await screen.findByRole('figure', { name: t('analyticsBreakdowns.tls.title') });
    await within(listeners).findByText(/secure/);
    const rows = [...listeners.querySelectorAll('.sb-an-bars__row')].map((row) => row.textContent);
    expect(rows.find((text) => text.startsWith('secure'))).toMatch(/\(TLS\)/);
    expect(rows.find((text) => text.startsWith('web'))).toMatch(/\(Plain\)/);
    const versions = screen.getByRole('figure', { name: t('analyticsBreakdowns.tls.versionsTitle') });
    await within(versions).findByText(t('analytics.protocols.Http2'));
    expect(within(versions).getByText(t('analytics.protocols.Http11'))).toBeInTheDocument();
    expect(screen.getAllByText(t('analyticsBreakdowns.tls.kpiNotMeasured'))).toHaveLength(2);
    expect(answerOf('/analytics/breakdown', { range: 'hour', groupBy: 'clientHttpVersion', orderBy: 'count', top: '3', listener: 'secure', protocol: HTTP })).toBeTruthy();
    expect(unanswered).toEqual([]);
  });
});
