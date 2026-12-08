// The wave B panels (AN-16, AN-20, AN-21, AN-22, AN-23, AN-28, AN-30, AN-31, AN-33, AN-34) against recorded answers of
// a real Switchboard, with the mock off. The recording (test/fixtures/analytics/http/wave-b-hour.json) is every
// /analytics/* answer the Errors, Latency, Resilience, and Policies views asked for over the last hour, from an
// instance with two HTTP listeners (`web`, `edge`) and endpoints for each policy: retries against an origin that
// answers 503 (`retry-api`), an origin that was stopped and came back (`eject-api`), a response cache with purges
// (`cache-api`), an API key (`auth-api`), a rate limit (`rl-api`), an IP filter, maintenance, a body limit, CORS,
// timeouts (`slow-api` with TimeoutMs, `slow-ttfb-api` with ResponseHeadersTimeoutMs), an affinity cookie with a
// drain (`sticky-api`), and learned MCP sessions (`mcp-api`). All-zero buckets were dropped from the file and are
// rebuilt here from `PointCount` and `ZeroPoint`.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { appendFileSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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
import { ApiClient, analyticsMockScenario } from '../../../utils/api';

const t = (key, opts) => i18n.t(key, opts);
const RECORDED = JSON.parse(readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics/http/wave-b-hour.json'), 'utf8'));
/** Set to a file path to list the requests the recording does not answer (how the recording was made). */
const RECORD_TO = process.env.SB_RECORD_UNANSWERED;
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

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const answer = ANSWERS.get(keyOf(path, parsed.searchParams));
    if (!answer) {
      if (isWaveCHttpRequest(path, parsed.searchParams)) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
      const missing = `${path}?${parsed.searchParams.toString()}`;
      unanswered.push(missing);
      if (RECORD_TO) appendFileSync(RECORD_TO, `${missing}\n`);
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

/** The Request History query a link opens. */
const linkQuery = (link) => Object.fromEntries(new URLSearchParams(link.getAttribute('href').split('?')[1]));

/** A recorded counter total over the hour. */
const counterTotal = (name) => ANSWERS.get(keyOf('/analytics/series', new URLSearchParams({ counter: name, metric: 'counter', range: 'hour' }))).body.Totals.CounterValue;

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

describe('wave B panels against recorded server answers', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('AN-20, AN-31, and AN-34 on Resilience: retries refused by the budget, an ejection and an early return, pins, and learned sessions', async () => {
    renderAt('/dashboard/analytics/resilience?range=hour');
    const retries = await chart(t('analytics.resilience.retries.title'));
    expect(counterTotal('Retries')).toBeGreaterThan(0);
    expect(counterTotal('RetryBudgetExhausted')).toBeGreaterThan(0);
    expect(within(retries).getByText(new RegExp(`${t('analytics.counterNames.RetryBudgetExhausted')} ${counterTotal('RetryBudgetExhausted')}`))).toBeInTheDocument();
    expect(within(retries).getByText(/refused by the budget/)).toBeInTheDocument();

    const ejections = await chart(t('analytics.resilience.ejections.title'));
    expect(within(ejections).getByText(new RegExp(`${t('analytics.counterNames.Ejections')} ${counterTotal('Ejections')}`))).toBeInTheDocument();
    expect(within(ejections).getByText(new RegExp(`${t('analytics.counterNames.EarlyReturns')} ${counterTotal('EarlyReturns')}`))).toBeInTheDocument();
    const byOrigin = screen.getByRole('figure', { name: t('analytics.resilience.ejections.barsTitle') });
    // good-b was ejected after five response headers timeouts in a row (slow-api), then returned early.
    const ejected = await within(byOrigin).findByRole('link', { name: /good-b/ });
    expect(linkQuery(ejected)).toEqual({ range: 'hour', status: '5xx', origin: 'good-b' });

    const affinity = await chart(t('analytics.resilience.affinity.title'));
    expect(within(affinity).getByText(/hit rate/)).toBeInTheDocument();
    expect(counterTotal('AffinityPinsMovedByDrain')).toBeGreaterThan(0);
    const sessions = await chart(t('analytics.resilience.affinity.sessionsTitle'));
    expect(within(sessions).getByText('good-a')).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('AN-21, AN-22, and AN-30 on Policies: limited requests, cache results and purges, and API key failures', async () => {
    renderAt('/dashboard/analytics/policies?range=hour');
    const limited = await chart(t('analytics.policies.rateLimit.title'));
    expect(within(limited).getByText(new RegExp(`${counterTotal('RateLimited')} limited`))).toBeInTheDocument();
    const byEndpoint = screen.getByRole('figure', { name: t('analytics.policies.rateLimit.barsTitle') });
    expect(linkQuery(await within(byEndpoint).findByRole('link', { name: /rl-api/ }))).toEqual({ range: 'hour', status: '429', endpoint: 'rl-api' });

    const cache = await chart(t('analytics.policies.cache.title'));
    expect(within(cache).getByText(/served from cache/)).toBeInTheDocument();
    fireEvent.click(within(cache).getByRole('radio', { name: t('analytics.policies.cache.ratioShort') }));
    await waitFor(() => expect(within(cache).getAllByTestId('analytics-bucket')).toHaveLength(60));
    const stores = await chart(t('analytics.policies.cache.storesTitle'));
    expect(counterTotal('CacheKeysPurged')).toBeGreaterThan(0);
    expect(within(stores).getByText(new RegExp(`${t('analytics.counterNames.CacheKeysPurged')} ${counterTotal('CacheKeysPurged')}`))).toBeInTheDocument();

    const auth = await chart(t('analytics.policies.auth.title'));
    expect(within(auth).getByText(new RegExp(`${t('analytics.counterNames.AuthFailuresApiKey')} ${counterTotal('AuthFailuresApiKey')}`))).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('AN-23 and AN-28 on Errors: rejections by reason with their status, and timeouts by kind', async () => {
    renderAt('/dashboard/analytics/errors?range=hour');
    await chart(t('analytics.errors.rejections.title'));
    const reasons = screen.getByRole('figure', { name: t('analytics.errors.rejections.reasonsTitle') });
    const links = await within(reasons).findAllByTestId('analytics-bar-link');
    const hrefOf = (reason) => links.find((link) => link.textContent.startsWith(t(`analytics.http.sources.${reason}`))).getAttribute('href');
    expect(hrefOf('AuthFailed')).toBe('/dashboard/analytics/requests?range=hour&status=401');
    expect(hrefOf('RateLimited')).toBe('/dashboard/analytics/requests?range=hour&status=429');
    expect(hrefOf('IpFilter')).toBe('/dashboard/analytics/requests?range=hour&status=403');
    expect(hrefOf('TooLarge')).toBe('/dashboard/analytics/requests?range=hour&status=413');
    expect(hrefOf('Maintenance')).toBeTruthy();
    expect(hrefOf('NoRoute')).toBe('/dashboard/analytics/requests?range=hour&status=400');

    const timeouts = await chart(t('analytics.errors.timeouts.title'));
    expect(counterTotal('TimeoutsTotal')).toBeGreaterThan(0);
    expect(counterTotal('TimeoutsFirstByte')).toBeGreaterThan(0);
    expect(within(timeouts).getByText(new RegExp(`${t('analytics.counterNames.TimeoutsTotal')} ${counterTotal('TimeoutsTotal')}`))).toBeInTheDocument();
    const byEndpoint = screen.getByRole('figure', { name: t('analytics.errors.timeouts.barsTitle') });
    expect(await within(byEndpoint).findByRole('link', { name: /slow-api/ })).toBeInTheDocument();
    expect(unanswered).toEqual([]);
  });

  it('AN-16 and AN-33 on Latency: overhead against origin time, and the slow requests table', async () => {
    renderAt('/dashboard/analytics/latency?range=hour');
    await chart(t('analytics.latency.overhead.title', { pct: t('analytics.percentiles.p99') }));
    const endpoints = screen.getByRole('figure', { name: t('analytics.latency.overhead.endpointsTitle', { pct: t('analytics.percentiles.p99') }) });
    expect(await within(endpoints).findByRole('link', { name: /plain-api/ })).toBeInTheDocument();

    const slow = document.getElementById('an-33');
    await within(slow).findAllByText('slow-api');
    const recorded = Object.entries(RECORDED).find(([key]) => key.startsWith('/analytics/slow-requests'))[1].body;
    expect(within(slow).getByText(new RegExp(`of ${recorded.TotalRecords}`))).toBeInTheDocument();
    fireEvent.click(within(slow).getAllByText('slow-api')[0]);
    const detail = await screen.findByTestId('slow-request-detail');
    expect(detail).toHaveTextContent('slow-api');
    const link = screen.getByRole('link', { name: t('analytics.latency.slow.openHistory') });
    const params = new URLSearchParams(link.getAttribute('href').split('?')[1]);
    expect(params.get('endpoint')).toBe('slow-api');
    expect(params.get('status')).toBe('504');
    expect(new Date(params.get('to')) - new Date(params.get('from'))).toBeGreaterThanOrEqual(120000);
    expect(unanswered).toEqual([]);
  });
});
