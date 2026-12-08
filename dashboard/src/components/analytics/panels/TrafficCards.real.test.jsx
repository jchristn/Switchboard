// The Traffic view's top endpoints and traffic by origin cards against recorded responses of a real server, with the
// mock off. They send the Hotspots and Origins views' own requests, so they replay the Origins and Hotspots
// recording (fixtures/analytics/surfaces, see SurfacesReal.test.jsx): HTTP endpoint "api" over stub-1 and stub-2
// (stub-2 draining at the end), TCP endpoint "echo-tcp" over echo-1 and echo-2.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';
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
const DIR = resolve(process.cwd(), 'src/test/fixtures/analytics/surfaces');
const INDEX = JSON.parse(readFileSync(resolve(DIR, 'index.json'), 'utf8'));

const keyOf = (path, params) =>
  `${path}?${[...params.entries()]
    .map(([k, v]) => `${k}=${v}`)
    .sort()
    .join('&')}`;

/** Fetch answering from the recording; returns the card requests that had no recorded answer, and every URL asked. */
function installFetch() {
  const missing = [];
  const asked = [];
  global.fetch = vi.fn(async (url) => {
    asked.push(url);
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const file = INDEX[keyOf(path, parsed.searchParams)];
    if (!file) {
      // The rest of the Traffic view (KPI row, AN-01, status, latency) is covered by the other recorded tests.
      if (isTrafficCardRequest(path, parsed.searchParams) && path !== '/analytics/series') missing.push(url);
      return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(readFileSync(resolve(DIR, file), 'utf8'), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  return { missing, asked };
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

let calls;
const realFetch = global.fetch;

beforeEach(() => {
  localStorage.clear();
  calls = installFetch();
  mocks.auth.apiClient = new ApiClient('http://gw.test:8000', 'tok');
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

describe('Traffic overview cards against recorded server responses', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('ranks HTTP and TCP endpoints together with their protocol and opens their records', async () => {
    renderView('/dashboard/analytics/traffic?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analytics.traffic.top.title') });
    const list = await within(figure).findByRole('list', { name: t('analytics.traffic.top.title') });
    const rows = within(list).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(rows[0].textContent).toMatch(/^HTTPapi/);
    expect(rows[1].textContent).toMatch(/^TCPecho-tcp/);
    expect(within(rows[0]).getByRole('link').getAttribute('href')).toBe('/dashboard/analytics/requests?range=hour&endpoint=api');
    expect(within(rows[1]).getByRole('link').getAttribute('href')).toBe('/dashboard/analytics/tcp-sessions?range=hour&tcpEndpoint=echo-tcp');
    expect(figure.querySelector('figcaption').textContent).toMatch(/2 endpoints, the busiest api with 36,078 requests/);
    expect(calls.missing).toEqual([]);
  });

  it('shows each origin with its protocol and its state now, leaving out requests no origin served', async () => {
    renderView('/dashboard/analytics/traffic?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analytics.traffic.origins.title') });
    const list = await within(figure).findByRole('list', { name: t('analytics.traffic.origins.title') });
    await waitFor(() => expect(within(list).getByText(t('analyticsSurfaces.states.Draining'))).toBeInTheDocument());
    const names = within(list).getAllByRole('listitem').map((row) => within(row).getByRole('link').textContent);
    expect(names).toEqual(['HTTPstub-1', 'TCPecho-1', 'TCPecho-2', 'HTTPstub-2']);
    expect(within(list).queryByText('(none)')).toBeNull();
    expect(calls.missing).toEqual([]);
    // One live health GET for the page, however many panels read it.
    expect(calls.asked.filter((url) => url.includes('/origins/health'))).toHaveLength(1);
  });
});
