// AN-29 and AN-44 against recorded answers of a real Switchboard, with the mock off. Recorded from an instance with
// an HTTP listener "web": endpoint "api" over stub-1 (MaxParallelRequests 4, RateLimitRequestsThreshold 12, every
// response 1.5 s late) under ten concurrent clients, and endpoint "other" over stub-2 (10, 30) and stub-hang (an
// origin that accepts and never answers, so its first health check never completes), plus a TCP echo origin echo-1.
// The gauge sampler ran every 10 seconds, and `Telemetry.GrafanaUrl` was `http://grafana.local:3001/`.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ApiClient, analyticsMockScenario, keysToCamelCase } from '../../../utils/api';
import { pressureRows } from './OriginPressurePanel';

const t = (key, opts) => i18n.t(key, opts);
const DIR = resolve(process.cwd(), 'src/test/fixtures/analytics/pressure');
const read = (name) => readFileSync(resolve(DIR, name), 'utf8');
const ANSWERS = {
  '/analytics/catalog': 'catalog-hour.json',
  '/analytics/gauges?groupBy=origin&metric=OriginActiveRequests,OriginPendingRequests&range=hour&top=50': 'gauges-pressure.json',
  '/origins?maxResults=100&skip=0': 'origins.json',
  '/analytics/gauges?groupBy=origin&metric=OriginActiveRequests,OriginPendingRequests&origin=stub-1&range=hour&top=50': 'gauges-pressure-stub-1.json',
};

const keyOf = (path, params) => {
  const query = [...params.entries()].map(([k, v]) => `${k}=${v}`).sort().join('&');
  return path === '/analytics/catalog' ? path : `${path}?${query}`;
};

function installFetch() {
  const asked = [];
  global.fetch = vi.fn(async (url) => {
    const parsed = new URL(url);
    const path = parsed.pathname.replace('/_sb/v1.0', '');
    const key = keyOf(path, parsed.searchParams);
    asked.push(key);
    const file = ANSWERS[key];
    // The other Origins panels are covered by SurfacesReal.test.jsx; here they get an empty answer.
    if (!file) return new Response('{"Error":"NotFound","StatusCode":404}', { status: 404, headers: { 'Content-Type': 'application/json' } });
    return new Response(read(file), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  return asked;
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

let asked;
const realFetch = global.fetch;

beforeEach(() => {
  localStorage.clear();
  asked = installFetch();
  mocks.auth.apiClient = new ApiClient('http://gw.test:8000', 'tok');
});

afterEach(() => {
  global.fetch = realFetch;
  localStorage.clear();
});

describe('Origin connection pressure against recorded server answers (AN-29)', () => {
  it('runs with the mock off', () => {
    expect(analyticsMockScenario()).toBeNull();
  });

  it('finds stub-1 at its MaxParallelRequests with requests waiting, against its limits', () => {
    const response = keysToCamelCase(JSON.parse(read('gauges-pressure.json')));
    const origins = JSON.parse(read('origins.json')).Objects;
    const limits = Object.fromEntries(
      origins.map((o) => [o.Identifier, { type: o.Type, maxParallelRequests: o.MaxParallelRequests, rateLimitRequestsThreshold: o.RateLimitRequestsThreshold }])
    );
    const rows = pressureRows(response, limits, new Set(['echo-1']));
    expect(rows.map((row) => row.origin)).not.toContain('echo-1');
    const stub1 = rows.find((row) => row.origin === 'stub-1');
    expect(stub1.peakActive).toBe(4);
    expect(stub1.peakPending).toBeGreaterThan(0);
    expect(stub1.maxParallel).toBe(4);
    expect(stub1.threshold).toBe(12);
    expect(rows[0].origin).toBe('stub-1');
    // stub-2 is fast: requests never wait for a slot.
    expect(rows.find((row) => row.origin === 'stub-2').peakPending).toBe(0);
  });

  it('charts the busiest origins, switches to pending and to the total, and links the matching Grafana panel', async () => {
    renderView('/dashboard/analytics/origins?range=hour');
    const figure = await screen.findByRole('figure', { name: t('analyticsSurfaces.pressure.title') });
    await waitFor(() => expect(within(figure).getAllByText('stub-1').length).toBeGreaterThan(0));
    expect(within(figure).queryByText('echo-1')).toBeNull();
    expect(figure.textContent).toContain(t('analyticsSurfaces.pressure.summary', { origin: 'stub-1', active: '4', pending: '@', share: '@' }).split('@')[0]);

    const grafana = () => within(figure).getByRole('link', { name: t('analytics.chart.openGrafana') });
    expect(grafana().getAttribute('href')).toMatch(/^http:\/\/grafana\.local:3001\/d\/sb-origins\?.*viewPanel=18/);
    expect(grafana().getAttribute('target')).toBe('_blank');

    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsSurfaces.pressure.pending') }));
    await waitFor(() => expect(grafana().getAttribute('href')).toContain('viewPanel=17'));

    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsSurfaces.pressure.total') }));
    await waitFor(() => expect(grafana().getAttribute('href')).not.toContain('viewPanel'));
    expect(asked).toContain('/origins?maxResults=100&skip=0');
  });

  it('draws the origin limits as lines when one origin is on the chart', async () => {
    renderView('/dashboard/analytics/origins?range=hour&origin=stub-1');
    const figure = await screen.findByRole('figure', { name: t('analyticsSurfaces.pressure.title') });
    await waitFor(() => expect(figure.textContent).toContain(t('analyticsSurfaces.pressure.maxParallel', { value: '4' })));
    fireEvent.click(within(figure).getByRole('radio', { name: t('analyticsSurfaces.pressure.total') }));
    await waitFor(() => expect(figure.textContent).toContain(t('analyticsSurfaces.pressure.threshold', { value: '12' })));
  });
});
