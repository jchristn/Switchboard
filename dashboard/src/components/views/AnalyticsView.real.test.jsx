// The Analytics page against recorded responses of a real server (../../../../archive/V7_ANALYTICS_PLAN.md F4), with the mock off:
// the ApiClient builds the real query strings, fetch answers with the bodies a Switchboard instance sent for
// them (test/fixtures/analytics, recorded with 146 requests in the day: 112 proxied, 34 more with 9 misses
// through the gateway, no TCP traffic), and the KPI row reads the camelCased answers.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from './AnalyticsView';
import { ApiClient, ApiError, analyticsMockScenario } from '../../utils/api';
import { HTTP_PROTOCOLS, TCP_PROTOCOLS } from '../../utils/analytics';
import { isTrafficCardRequest } from '../../test/trafficCardRequests';

const t = (key, opts) => i18n.t(key, opts);
const fixture = (name) => readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics', name), 'utf8');

// Recorded answers by route and query (parameter order does not matter).
const RECORDED = [
  ['/analytics/series', { range: 'day', metric: 'requests', protocol: HTTP_PROTOCOLS.join(',') }, 'series-http.json'],
  ['/analytics/series', { range: 'day', metric: 'requests', protocol: TCP_PROTOCOLS.join(',') }, 'series-tcp.json'],
  ['/analytics/series', { range: 'day', metric: 'requests' }, 'series-all.json'],
  ['/analytics/live', {}, 'live.json'],
  ['/analytics/catalog', { range: 'day' }, 'catalog.json'],
];

const keyOf = (path, query) =>
  `${path}?${Object.entries(query)
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([k, v]) => `${k}=${v}`)
    .join('&')}`;

const ANSWERS = new Map(RECORDED.map(([path, query, file]) => [keyOf(path, query), fixture(file)]));

function installFetch() {
  const unanswered = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const query = Object.fromEntries(parsed.searchParams);
    // The all-time note asks for the coarsest tier's whole retention (AN-67); the recorded day stands in for it.
    if (query.fromUtc && query.toUtc) {
      delete query.fromUtc;
      delete query.toUtc;
      query.range = 'day';
    }
    // The Traffic view's chart (AN-01) is covered by panels/HttpPanels.real.test.jsx; here it gets the ungrouped day.
    if (query.groupBy === 'listener') {
      delete query.groupBy;
      delete query.top;
    }
    const body = ANSWERS.get(keyOf(path, query));
    if (path === '/analytics/series' && parsed.searchParams.get('range') === 'year') {
      return new Response(fixture('bad-range.json'), { status: 400, headers: { 'Content-Type': 'application/json' } });
    }
    if (!body) {
      // The Traffic view's overview cards are covered by panels/TrafficCards.real.test.jsx.
      if (!isTrafficCardRequest(path, parsed.searchParams)) unanswered.push(url);
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(body, { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  return unanswered;
}

const tileText = (row, key) => row.querySelector(`[data-kpi="${key}"]`).textContent;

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

describe('Analytics against recorded server responses', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('sends percent-encoded lists the server accepts and camelCases the answers', async () => {
    const client = mocks.auth.apiClient;
    const series = await client.getAnalyticsSeries({ range: 'day', metric: 'requests', protocol: HTTP_PROTOCOLS });
    expect(global.fetch.mock.calls[0][0]).toContain('protocol=Http11%2CHttp2%2CHttp3%2CWebSocket%2CSse%2CGrpc');
    expect(series.totals.count).toBe(146);
    expect(series.resolution).toBe('QuarterHour');
    expect(series.bucketMinutes).toBe(15);
    expect(series.series).toHaveLength(1);
    expect(series.series[0].name).toBe('All');
    expect(series.series[0].points).toHaveLength(96);
    expect(series.series[0].points.at(-1)).toMatchObject({ open: true });
    expect(series.instances[0]).toMatchObject({ instanceId: 'sb-demo:9000', isAlive: true });

    const live = await client.getAnalyticsLive();
    expect(live.state).toBe('Ready');
    expect(live.listeners[0]).toMatchObject({ listenerId: 'default', type: 'Http', bound: true, maxConnections: null });

    const catalog = await client.getAnalyticsCatalog({ range: 'day' });
    expect(catalog.protocols).toEqual([...HTTP_PROTOCOLS, ...TCP_PROTOCOLS]);
    expect(catalog.tiers.map((tier) => tier.bucketMinutes)).toEqual([1, 15, 60, 360]);
    expect(catalog.settings.flushIntervalSeconds).toBe(5);
    expect(unanswered).toEqual([]);
  });

  it('surfaces a 400 with the server description', async () => {
    const error = await mocks.auth.apiClient.getAnalyticsSeries({ range: 'year' }).catch((e) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(400);
    expect(error.message).toBe("Invalid 'range': 'year' is not one of hour, day, week, month.");
  });

  it('renders the Traffic KPI row from real data', async () => {
    render(
      <MemoryRouter initialEntries={['/dashboard/analytics/traffic']}>
        <Routes>
          <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
        </Routes>
      </MemoryRouter>
    );
    const row = await screen.findByTestId('analytics-kpis');
    await waitFor(() => expect(tileText(row, 'requestsHttp')).toContain('146'));
    expect(tileText(row, 'connectionsTcp')).toContain('0');
    expect(tileText(row, 'activeConnections')).toContain('0');
    expect(within(row).queryByText(t('analytics.kpiNotes.failed'))).toBeNull();
    expect(screen.queryByText(t('analytics.mock', { scenario: 'populated' }))).toBeNull();
    expect(unanswered).toEqual([]);
  });
});
