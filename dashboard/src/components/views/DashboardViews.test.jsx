import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from '../../i18n';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { ApiError, keysToCamelCase } from '../../utils/api';
import { formatBytes } from '../../i18n/formatters';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import OverviewView from './OverviewView';
import HistoryView from './HistoryView';
import RequestDetailsModal from './RequestDetailsModal';
import ObservabilityView from './ObservabilityView';
import ApiExplorerView, { describeSpecError } from './ApiExplorerView';
import { historyQueryFilters, historyStateFromSearch, parseTagsFilter, recordTags } from './HistoryView';
import { page, pagedFrom } from '../../test/enumeration';

const t = (key, opts) => i18n.t(key, opts);

const inRouter = (node) => render(<MemoryRouter>{node}</MemoryRouter>);

const historyRecord = {
  requestId: 'req-1',
  timestampUtc: '2026-12-01T10:15:30Z',
  httpMethod: 'GET',
  requestPath: '/api/things',
  queryString: '?page=2',
  statusCode: 503,
  durationMs: 1234,
  clientIp: '10.0.0.5',
  requestBodySize: 0,
  responseBodySize: 20,
  responseBody: '{"error":"unavailable"}',
  requestHeaders: { Accept: 'application/json' },
  responseHeaders: { 'Content-Type': 'application/json' },
  wasAuthenticated: true,
  endpointIdentifier: 'ep-1',
  originIdentifier: null,
  listenerId: 'web',
};

beforeEach(() => {
  localStorage.clear();
});

describe('OverviewView', () => {
  function overviewClient({ unhealthy = false, failures = 0 } = {}) {
    return {
      enumerateOrigins: vi.fn().mockResolvedValue(page([{ identifier: 'o1', name: 'Origin 1' }], { maxResults: 1, totalRecords: 1 })),
      enumerateEndpoints: vi.fn().mockResolvedValue(page([{ identifier: 'ep-1' }], { maxResults: 1, totalRecords: 1 })),
      getHistoryStats: vi.fn().mockResolvedValue({ totalRequests: 10, failedRequests: failures, successRate: 100 }),
      enumerateCredentials: vi.fn().mockResolvedValue(page([], { maxResults: 1 })),
      enumerateBlockedHeaders: vi.fn().mockResolvedValue(page([], { maxResults: 1 })),
      getHistoryTimeseries: vi.fn().mockResolvedValue({
        buckets: [{ bucketStartUtc: new Date().toISOString(), total: 10, success: 10 - failures, failure: failures, avgDurationMs: 5 }],
      }),
      enumerateOriginsHealth: vi.fn().mockResolvedValue(page([{ identifier: 'o1', name: 'Origin 1', isHealthy: !unhealthy }])),
    };
  }

  it('counts with one maxResults=1 request per collection and reads totalRecords', async () => {
    const c = overviewClient();
    c.enumerateOrigins.mockResolvedValue(page([{ identifier: 'o1' }], { maxResults: 1, totalRecords: 4321 }));
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    expect(await screen.findByText('4,321')).toBeInTheDocument();
    for (const fn of ['enumerateOrigins', 'enumerateEndpoints', 'enumerateCredentials', 'enumerateBlockedHeaders']) {
      expect(c[fn]).toHaveBeenCalledTimes(1);
      expect(c[fn].mock.calls[0][0]).toEqual({ maxResults: 1 });
    }
  });

  it('centers the healthy attention state in the full card and gives every KPI a tooltip', async () => {
    mocks.auth.apiClient = overviewClient();
    const { container } = inRouter(<OverviewView />);
    const message = await screen.findByText(t('overview.attentionNone'));

    const card = message.closest('section');
    expect(card).toHaveClass('ov-panel--attention-empty');
    const wrapper = message.closest('.ov-attention-empty');
    expect(wrapper).toHaveAttribute('title', t('overview.attentionNoneTip'));
    expect(wrapper.parentElement).toBe(card);

    const kpiTips = [...container.querySelectorAll('.ov-kpi')].map((el) => el.getAttribute('title'));
    expect(kpiTips).toHaveLength(7);
    expect(kpiTips).toContain(t('overview.kpiSuccessRateTip'));
    kpiTips.forEach((tip) => expect(tip.length).toBeGreaterThan(40));

    container.querySelectorAll('.ov-action').forEach((btn) => expect(btn.title).not.toBe(''));
  });

  it('gives attention items an explanatory tooltip', async () => {
    mocks.auth.apiClient = overviewClient({ unhealthy: true, failures: 2 });
    inRouter(<OverviewView />);
    const item = await screen.findByText(t('overview.attnUnhealthyOrigin', { name: 'Origin 1' }));
    expect(item.closest('button')).toHaveAttribute('title', t('overview.attnUnhealthyOriginTip'));
    const failures = screen.getByText(t('overview.attnFailures', { count: 2 }));
    expect(failures.closest('button')).toHaveAttribute('title', t('overview.attnFailuresTip'));
    expect(failures.closest('section')).not.toHaveClass('ov-panel--attention-empty');
  });

  it('shows the Database tile and a storage attention item from GET /analytics/storage (AN-70), without the forecast (UT-15)', async () => {
    const storage = keysToCamelCase(JSON.parse(readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics/storage/storage-full-disk.json'), 'utf8')));
    const c = overviewClient();
    c.getAnalyticsStorage = vi.fn().mockResolvedValue(storage);
    mocks.auth.apiClient = c;
    const { container } = inRouter(<OverviewView />);
    const free = formatBytes(storage.freeDiskBytes, 'en');
    const item = await screen.findByText(t('storage.attention.LowFreeDisk', { free }));
    expect(item.closest('button')).toHaveAttribute('title', t('storage.attention.tip'));
    // ProjectedExceedsFreeDisk is in the response but depends on the forecast, so it is not an attention item.
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    const tile = [...container.querySelectorAll('.ov-kpi')].find((el) => el.getAttribute('title') === t('storage.kpi.tip'));
    expect(tile).toBeTruthy();
    expect(tile).toHaveTextContent(formatBytes(storage.databaseBytes, 'en'));
    expect(tile).toHaveTextContent(t('storage.kpi.note', { free }));
    expect(tile).not.toHaveTextContent(/a day|steady state/);
  });

  it('lists a drained instance, draining origins and addresses, and configuration check issues (UT-04)', async () => {
    const c = overviewClient();
    c.enumerateOriginsHealth.mockResolvedValue(
      page([
        { identifier: 'o1', name: 'Origin 1', isHealthy: true, draining: true },
        {
          identifier: 'api',
          name: 'API',
          isHealthy: true,
          draining: false,
          instances: [
            { identifier: 'api@10.0.0.7', address: '10.0.0.7', isHealthy: true, draining: true },
            { identifier: 'api@10.0.0.8', address: '10.0.0.8', isHealthy: true, draining: false },
          ],
        },
        {
          identifier: 'web',
          name: 'Web',
          isHealthy: true,
          draining: true,
          instances: [{ identifier: 'web@10.0.0.9', address: '10.0.0.9', isHealthy: true, draining: true }],
        },
      ])
    );
    c.getInstanceStatus = vi.fn().mockResolvedValue({ state: 'Drained', ready: false, drained: true });
    c.validateConfig = vi.fn().mockResolvedValue({
      valid: true,
      errorCount: 0,
      warningCount: 3,
      errors: [],
      warnings: [
        { code: 'EndpointListenersNotFound', message: 'Endpoint pool ...', listener: 'internal', endpoint: 'pool' },
        { code: 'ListenerWithoutEndpoints', message: 'HTTP listener internal ...', listener: 'internal', endpoint: null },
        { code: 'SharedStateNotShared', message: 'Endpoint api uses a shared rate limit on the Memory store.' },
      ],
    });
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    const drained = await screen.findByText(t('overview.attnInstanceDrained'));
    expect(drained.closest('button')).toHaveAttribute('title', t('overview.attnInstanceDrainedTip'));
    expect(c.validateConfig).toHaveBeenCalledWith();
    const origin = screen.getByText(t('overview.attnOriginDraining', { name: 'Origin 1' }));
    expect(origin.closest('button')).toHaveAttribute('title', t('overview.attnOriginDrainingTip'));
    expect(screen.getByText(t('overview.attnInstanceDraining', { name: '10.0.0.7', origin: 'API' }))).toBeInTheDocument();
    // A draining origin covers its addresses: Web is listed once, not once per address.
    expect(screen.getByText(t('overview.attnOriginDraining', { name: 'Web' }))).toBeInTheDocument();
    expect(screen.queryByText(t('overview.attnInstanceDraining', { name: '10.0.0.9', origin: 'Web' }))).toBeNull();
    expect(screen.queryByText(t('overview.attnInstanceDraining', { name: '10.0.0.8', origin: 'API' }))).toBeNull();
    const inactive = screen.getByText(t('overview.attnConfig.EndpointListenersNotFound', { endpoint: 'pool' }));
    expect(inactive.closest('button')).toHaveAttribute('title', t('overview.attnConfigTip'));
    expect(screen.getByText(t('overview.attnConfig.ListenerWithoutEndpoints', { listener: 'internal' }))).toBeInTheDocument();
    expect(screen.getByText(t('overview.attnConfigWarning', { message: 'Endpoint api uses a shared rate limit on the Memory store.' }))).toBeInTheDocument();
  });

  it('words the HookHandlerNotRegistered warning and links it to Endpoints (E3)', async () => {
    const c = overviewClient();
    c.validateConfig = vi.fn().mockResolvedValue({
      valid: true,
      errorCount: 0,
      warningCount: 1,
      errors: [],
      warnings: [
        {
          code: 'HookHandlerNotRegistered',
          message: 'Endpoint api names decision handler tenant-auth, which is not registered.',
          endpoint: 'api',
          handler: 'tenant-auth',
          hook: 'Decision',
        },
      ],
    });
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    const text = t('overview.attnConfig.HookHandlerNotRegistered', { endpoint: 'api', handler: 'tenant-auth' });
    expect(text).toContain('tenant-auth');
    expect(text).toContain('503');
    const item = await screen.findByText(text);
    expect(item.closest('button')).toHaveAttribute('title', t('overview.attnConfigTip'));
    expect(screen.queryByText(/is not registered\./)).toBeNull();
  });

  it('words a TCP endpoint HookHandlerNotRegistered warning as closed connections (E8)', async () => {
    const c = overviewClient();
    c.validateConfig = vi.fn().mockResolvedValue({
      valid: true,
      errorCount: 0,
      warningCount: 1,
      errors: [],
      warnings: [
        {
          code: 'HookHandlerNotRegistered',
          message: 'TCP endpoint redis names TCP session handler resp-auth, which is not registered.',
          endpoint: 'redis',
          field: 'Handler',
          handler: 'resp-auth',
          hook: 'TcpSession',
        },
      ],
    });
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    const text = t('overview.attnConfig.HookHandlerNotRegisteredTcp', { endpoint: 'redis', handler: 'resp-auth' });
    expect(text).toContain('resp-auth');
    expect(text).not.toContain('503');
    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(screen.queryByText(t('overview.attnConfig.HookHandlerNotRegistered', { endpoint: 'redis', handler: 'resp-auth' }))).toBeNull();
  });

  it('words a WebSocket interceptor HookHandlerNotRegistered warning as refused upgrades (E7)', async () => {
    const c = overviewClient();
    c.validateConfig = vi.fn().mockResolvedValue({
      valid: true,
      errorCount: 0,
      warningCount: 1,
      errors: [],
      warnings: [
        {
          code: 'HookHandlerNotRegistered',
          message: 'Endpoint chat names WebSocket interceptor chat-filter, which is not registered.',
          endpoint: 'chat',
          handler: 'chat-filter',
          hook: 'WebSocket',
        },
      ],
    });
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    const text = t('overview.attnConfig.HookHandlerNotRegisteredWebSocket', { endpoint: 'chat', handler: 'chat-filter' });
    expect(text).toContain('chat-filter');
    expect(text).toContain('WebSocket');
    expect(text).toContain('503');
    const item = await screen.findByText(text);
    expect(item.closest('button')).toHaveAttribute('title', t('overview.attnConfigTip'));
    expect(screen.queryByText(t('overview.attnConfig.HookHandlerNotRegistered', { endpoint: 'chat', handler: 'chat-filter' }))).toBeNull();
    expect(screen.queryByText(/is not registered\./)).toBeNull();
  });

  it('lists at most five configuration issues and counts the rest', async () => {
    const c = overviewClient();
    const warnings = Array.from({ length: 6 }, (_, i) => ({ code: 'ListenerWithoutEndpoints', message: 'x', listener: `l${i}` }));
    c.validateConfig = vi.fn().mockResolvedValue({ valid: false, errorCount: 2, warningCount: 9, errors: [{ code: 'NoRoutes', message: 'Endpoint e has no routes defined.', endpoint: 'e' }, { code: 'NoRoutes', message: 'Endpoint f has no routes defined.', endpoint: 'f' }], warnings });
    mocks.auth.apiClient = c;
    inRouter(<OverviewView />);
    expect(await screen.findByText(t('overview.attnConfigError', { message: 'Endpoint e has no routes defined.' }))).toBeInTheDocument();
    expect(screen.getByText(t('overview.attnConfigMore', { number: 6 }))).toBeInTheDocument();
    expect(screen.queryByText(t('overview.attnConfig.ListenerWithoutEndpoints', { listener: 'l3' }))).toBeNull();
  });

  it('shows one empty state for the success rate with no traffic (UT-14)', async () => {
    const c = overviewClient();
    c.getHistoryStats.mockResolvedValue({ totalRequests: 0, failedRequests: 0, successRate: 0 });
    c.getHistoryTimeseries.mockResolvedValue({ buckets: [] });
    mocks.auth.apiClient = c;
    const { container } = inRouter(<OverviewView />);
    await screen.findByText(t('overview.attentionNone'));
    const tile = [...container.querySelectorAll('.ov-kpi')].find((el) => el.getAttribute('title') === t('overview.kpiSuccessRateTip'));
    expect(tile).toHaveTextContent(t('overview.kpiSuccessRateNone'));
    expect(tile.querySelector('.sb-metric__note')).toBeNull();
    expect(tile).not.toHaveTextContent('0%');
  });

  it('leaves the Database tile out when the storage route is unavailable', async () => {
    const c = overviewClient();
    c.getAnalyticsStorage = vi.fn().mockRejectedValue(new ApiError(404, { description: 'Not found' }));
    mocks.auth.apiClient = c;
    const { container } = inRouter(<OverviewView />);
    await screen.findByText(t('overview.attentionNone'));
    expect(container.querySelectorAll('.ov-kpi')).toHaveLength(7);
  });
});

describe('HistoryView', () => {
  function historyClient(records = [historyRecord]) {
    return {
      getHistoryStats: vi.fn().mockResolvedValue({ totalRequests: 1, failedRequests: 1, successRate: 0 }),
      getHistoryTimeseries: vi.fn().mockResolvedValue({ buckets: [] }),
      enumerateHistory: vi.fn().mockResolvedValue(page(records, { maxResults: 50, totalRecords: 120 })),
      enumerateEndpoints: vi.fn(pagedFrom([{ identifier: 'ep-1', name: 'One' }])),
      enumerateOrigins: vi.fn(pagedFrom([])),
    };
  }
  const lastQuery = (c) => c.enumerateHistory.mock.calls.at(-1)[0];

  it('puts tooltips on column headers, cells, filters, and KPIs', async () => {
    mocks.auth.apiClient = historyClient();
    const { container } = inRouter(<HistoryView />);
    await screen.findByText('/api/things');

    const headers = [...container.querySelectorAll('thead th[scope="col"]')];
    expect(headers.length).toBe(9);
    expect(headers.map((th) => th.title)).toContain(t('history.colListenerTip'));
    expect(screen.getByText('web')).toHaveAttribute('title', t('history.listenerCellTip', { listener: 'web' }));
    headers.forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
    expect(headers.map((th) => th.title)).toContain(t('history.colStatusTip'));

    expect(screen.getByText('503')).toHaveAttribute('title', t('history.status5xxTip', { code: 503 }));
    expect(screen.getByText('10.0.0.5').getAttribute('title')).toContain('10.0.0.5');
    const when = container.querySelector('tbody td span[title*="UTC"]');
    expect(when.title).toContain('2026-12-01 10:15:30');

    const titles = new Set([...container.querySelectorAll('[title]')].map((el) => el.getAttribute('title')));
    ['filterMethodTip', 'filterStatusTip', 'filterPathTip', 'filterFromTip', 'filterToTip', 'filterEndpointTip', 'filterOriginTip', 'filterListenerTip'].forEach((key) => {
      expect(titles.has(t(`history.${key}`))).toBe(true);
    });
    expect(container.querySelectorAll('.history-kpi[title]').length).toBe(4);
  });

  it('pages on the server and shows the server total', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    const { container } = inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    expect(lastQuery(c)).toMatchObject({ page: 1, pageSize: 50 });
    expect(container.querySelector('.sb-pagination, [class*="pagination"]').textContent).toContain('120');
    fireEvent.click(screen.getByRole('button', { name: t('table.nextPage') }));
    await waitFor(() => expect(lastQuery(c).page).toBe(2));
  });

  it('sends every filter to the server and never calls the removed recent/failed routes', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    const { container } = inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    const byTip = (sel, key) => [...container.querySelectorAll(sel)].find((el) => el.getAttribute('title') === t(key));
    fireEvent.change(byTip('select', 'history.filterMethodTip'), { target: { value: 'POST' } });
    fireEvent.change(byTip('input', 'history.filterStatusTip'), { target: { value: '5xx' } });
    fireEvent.change(byTip('input', 'history.filterPathTip'), { target: { value: '/api' } });
    fireEvent.click(screen.getByLabelText(t('history.failedOnly')));
    await waitFor(() =>
      expect(lastQuery(c).filters).toMatchObject({ method: 'POST', status: '5xx', search: '/api', success: false })
    );
    expect(lastQuery(c).page).toBe(1);
    const box = screen.getByRole('combobox', { name: t('history.filterEndpoint') });
    fireEvent.focus(box);
    fireEvent.change(box, { target: { value: 'ep' } });
    fireEvent.click(await screen.findByRole('option', { name: /ep-1/ }));
    await waitFor(() => expect(lastQuery(c).filters.endpoint).toBe('ep-1'));
    expect(c.getRecentHistory).toBeUndefined();
    expect(c.getFailedHistory).toBeUndefined();
  });

  it('filters by listener with a select of the HTTP listeners', async () => {
    const c = {
      ...historyClient(),
      enumerateListeners: vi.fn().mockResolvedValue(
        page([
          { id: 'web', type: 'Http' },
          { id: 'admin', type: 'Http' },
          { id: 'resp', type: 'Tcp' },
        ])
      ),
    };
    mocks.auth.apiClient = c;
    inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    const select = await screen.findByRole('combobox', { name: t('history.filterListener') });
    await waitFor(() => expect(select.querySelectorAll('option')).toHaveLength(3));
    expect([...select.querySelectorAll('option')].map((o) => o.value)).toEqual(['', 'web', 'admin']);
    fireEvent.change(select, { target: { value: 'admin' } });
    await waitFor(() => expect(lastQuery(c).filters.listener).toBe('admin'));
    expect(lastQuery(c).page).toBe(1);
  });

  it('falls back to a text box for the listener filter when listeners cannot be read', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    const box = screen.getByRole('textbox', { name: t('history.filterListener') });
    fireEvent.change(box, { target: { value: ' web ' } });
    await waitFor(() => expect(lastQuery(c).filters.listener).toBe('web'));
  });

  it('the Failures KPI asks the server for success=false', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    fireEvent.click(screen.getByText(t('history.kpiFailures')).closest('button') || screen.getByText(t('history.kpiFailures')));
    await waitFor(() => expect(lastQuery(c).filters).toMatchObject({ success: false }));
  });

  it('shows tags as key=value chips in the optional Tags column (E3)', async () => {
    localStorage.setItem('switchboard_columns_history', JSON.stringify({ tags: true }));
    mocks.auth.apiClient = historyClient([{ ...historyRecord, tags: { tenant: 'acme', plan: 'pro' } }]);
    const { container } = inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    const headers = [...container.querySelectorAll('thead th[scope="col"]')].map((th) => th.title);
    expect(headers).toContain(t('history.colTagsTip'));
    // Sorted by key.
    expect([...container.querySelectorAll('.history-tag')].map((el) => el.textContent)).toEqual(['plan=pro', 'tenant=acme']);
    expect(screen.getByText('tenant=acme')).toHaveAttribute('title', t('history.tagCellTip', { key: 'tenant', value: 'acme' }));
  });

  it('hides the Tags column by default', async () => {
    mocks.auth.apiClient = historyClient([{ ...historyRecord, tags: { tenant: 'acme' } }]);
    const { container } = inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    expect(container.querySelector('.history-tag')).toBeNull();
  });

  it('sends the tags filter to the server and flags an invalid term (E3)', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    inRouter(<HistoryView />);
    await screen.findByText('/api/things');
    const box = screen.getByRole('textbox', { name: t('history.filterTags') });
    expect(box).toHaveAttribute('title', t('history.filterTagsTip'));
    fireEvent.change(box, { target: { value: ' tenant:acme , plan ' } });
    await waitFor(() => expect(lastQuery(c).filters.tags).toBe('tenant:acme,plan'));
    expect(lastQuery(c).page).toBe(1);
    fireEvent.change(box, { target: { value: 'bad key:x' } });
    expect(await screen.findByRole('alert')).toHaveTextContent(t('history.tagsInvalid', { term: 'bad key:x' }));
    await waitFor(() => expect(lastQuery(c).filters.tags).toBeUndefined());
  });

  it('opens with the tags filter from the address', async () => {
    const c = historyClient();
    mocks.auth.apiClient = c;
    render(
      <MemoryRouter initialEntries={['/dashboard/history?tags=tenant:acme']}>
        <HistoryView />
      </MemoryRouter>
    );
    await screen.findByText('/api/things');
    expect(screen.getByRole('textbox', { name: t('history.filterTags') })).toHaveValue('tenant:acme');
    expect(lastQuery(c).filters.tags).toBe('tenant:acme');
    expect(historyStateFromSearch(new URLSearchParams('tags=plan')).filters.tags).toBe('plan');
  });

  it('parses the tags filter grammar', () => {
    expect(parseTagsFilter('')).toEqual({ valid: true, value: '', invalidTerm: null });
    expect(parseTagsFilter('tenant:acme,plan:pro')).toMatchObject({ valid: true, value: 'tenant:acme,plan:pro' });
    expect(parseTagsFilter('tenant, ,region:eu-west:1')).toMatchObject({ valid: true, value: 'tenant,region:eu-west:1' });
    expect(parseTagsFilter('tenant:')).toMatchObject({ valid: true, value: 'tenant:' });
    expect(parseTagsFilter(`${'k'.repeat(33)}:v`)).toMatchObject({ valid: false });
    expect(parseTagsFilter(`k:${'v'.repeat(129)}`)).toMatchObject({ valid: false });
    expect(parseTagsFilter(':acme')).toMatchObject({ valid: false, invalidTerm: ':acme' });
    expect(recordTags({ tags: { b: '2', a: '1' } })).toEqual([['a', '1'], ['b', '2']]);
    expect(recordTags({})).toEqual([]);
    expect(recordTags({ tags: null })).toEqual([]);
  });

  it('builds the server query from the filter bar', () => {
    expect(historyQueryFilters({ method: '', status: 'abc', path: ' ', from: '', to: '', failedOnly: false, endpoint: '', origin: '' })).toEqual({
      method: undefined,
      status: undefined,
      success: undefined,
      endpoint: undefined,
      origin: undefined,
      listener: undefined,
      search: undefined,
      createdAfterUtc: undefined,
      createdBeforeUtc: undefined,
    });
    const q = historyQueryFilters({ method: 'GET', status: '4xx,!404', path: ' /x ', from: '2026-01-01T00:00', to: '', failedOnly: true, endpoint: 'ep', origin: 'o', listener: 'web' });
    expect(q).toMatchObject({ method: 'GET', status: '4xx,!404', success: false, endpoint: 'ep', origin: 'o', listener: 'web', search: '/x' });
    expect(q.createdAfterUtc).toBe(new Date('2026-01-01T00:00').toISOString());
    expect(historyQueryFilters({ ...q, tags: 'tenant:acme' }).tags).toBe('tenant:acme');
    expect(historyQueryFilters({ tags: 'bad key' }).tags).toBeUndefined();
  });
});

describe('RequestDetailsModal', () => {
  it('explains each field and value', () => {
    render(<RequestDetailsModal open record={historyRecord} onClose={() => {}} onViewJson={() => {}} />);
    expect(screen.getByText(t('history.requestId'))).toHaveAttribute('title', t('history.requestIdTip'));
    expect(screen.getByText(t('history.requestHeaders'))).toHaveAttribute('title', t('history.requestHeadersTip'));
    expect(screen.getByText(t('history.responseBody'))).toHaveAttribute('title', t('history.responseBodyTip'));
    expect(screen.getByRole('button', { name: t('common.viewJson') })).toHaveAttribute('title', t('history.viewJsonTip'));
    expect(screen.getByText(t('common.none'))).toHaveAttribute('title', t('history.noneValueTip'));
    expect(screen.getByText(t('common.yes'))).toHaveAttribute('title', t('history.authenticatedValueTip'));
    expect(screen.getByRole('button', { name: t('history.copyUrlTip') })).toBeInTheDocument();
    expect(screen.getByText(t('history.listener'))).toHaveAttribute('title', t('history.listenerTip'));
    expect(screen.getByText('web')).toBeInTheDocument();
    expect(screen.queryByTestId('rd-tags')).toBeNull();
  });

  it('shows the tags the decision hook set (E3)', () => {
    render(<RequestDetailsModal open record={{ ...historyRecord, tags: { tenant: 'acme', note: '' } }} onClose={() => {}} onViewJson={() => {}} />);
    const section = screen.getByTestId('rd-tags');
    expect(screen.getByText(t('history.tags'))).toHaveAttribute('title', t('history.tagsTip'));
    expect(section).toHaveTextContent('tenant');
    expect(section).toHaveTextContent('acme');
    expect(screen.getByText('note')).toHaveAttribute('title', t('history.tagKeyTip', { key: 'note' }));
    expect(screen.getByText(t('history.tagEmpty'))).toHaveAttribute('title', t('history.tagEmptyTip'));
  });

  it('marks redacted values and lists the redaction rules that changed the record (7.4.0)', () => {
    const record = {
      ...historyRecord,
      clientIp: '203.0.113.0/24',
      requestHeaders: { Accept: 'application/json', 'X-Session': 'hmac:0123456789abcdef' },
      redactions: [
        { target: 'RequestHeader', name: 'X-Session', action: 'Hash' },
        { target: 'ClientIp', name: null, action: 'Mask' },
      ],
    };
    render(<RequestDetailsModal open record={record} onClose={() => {}} onViewJson={() => {}} />);
    const section = screen.getByTestId('rd-redactions');
    expect(screen.getByText(t('history.redactions'))).toHaveAttribute('title', t('history.redactionsTip'));
    expect(section).toHaveTextContent('X-Session');
    expect(section).toHaveTextContent(t('policies.redaction.actions.Hash'));
    expect(section).toHaveTextContent(t('policies.redaction.targets.ClientIp'));
    // Request headers and the client address carry the badge; the response blocks do not.
    const badges = screen.getAllByText(t('history.redacted'));
    expect(badges).toHaveLength(2);
    badges.forEach((b) => expect(b).toHaveAttribute('title', t('history.redactedTip')));
  });

  it('shows the badge for the built-in secret redaction, which has no marks, and nothing for a plain record', () => {
    const { unmount } = render(<RequestDetailsModal open record={historyRecord} onClose={() => {}} onViewJson={() => {}} />);
    expect(screen.queryByText(t('history.redacted'))).toBeNull();
    expect(screen.queryByTestId('rd-redactions')).toBeNull();
    unmount();
    render(
      <RequestDetailsModal
        open
        record={{ ...historyRecord, requestHeaders: { Authorization: '[redacted]' } }}
        onClose={() => {}}
        onViewJson={() => {}}
      />
    );
    expect(screen.getAllByText(t('history.redacted'))).toHaveLength(1);
    expect(screen.queryByTestId('rd-redactions')).toBeNull();
  });
});

describe('ObservabilityView', () => {
  it('describes each tool and setting', async () => {
    mocks.auth.apiClient = {
      getSettings: vi.fn().mockResolvedValue({
        telemetry: { enable: true, metrics: { enable: true, exportIntervalMs: 5000 }, traces: { enable: true, samplingRatio: 1 }, logs: { enable: false }, otlp: {} },
      }),
    };
    const { container } = inRouter(<ObservabilityView />);
    await screen.findByText('Grafana');
    expect(screen.getByText('Tempo')).toHaveAttribute('title', t('observability.tempoTip'));
    expect(screen.getByText('Prometheus')).toHaveAttribute('title', t('observability.prometheusTip'));
    expect(container.querySelectorAll('.obs-kpi[title]').length).toBe(4);
    expect(screen.getByText(t('observability.traces'))).toHaveAttribute('title', t('observability.tracesSignalTip'));
    expect(screen.getByText(t('observability.dashboardsTitle'))).toHaveAttribute('title', t('observability.dashboardsTip'));
    const tcp = screen.getByText('21 TCP connections');
    expect(tcp).toHaveAttribute('href', expect.stringContaining('/d/sb-tcp-connections?'));
    expect(tcp).toHaveAttribute('title', t('observability.openDashboardTip', { name: '21 TCP connections' }));
    expect(screen.getByText('10 HTTP traffic and endpoints')).toHaveAttribute('href', expect.stringContaining('/d/sb-traffic?'));
    expect(screen.getByText('Switchboard / TCP')).toBeInTheDocument();
    expect(screen.getByTestId('obs-prometheus')).toHaveTextContent(t('observability.off'));
  });

  it('shows the Prometheus scrape endpoint path and whether it needs a token (7.4.0)', async () => {
    mocks.auth.apiClient = {
      getSettings: vi.fn().mockResolvedValue({
        telemetry: { enable: false, metrics: { enable: true, prometheus: { enable: true, path: '/ops/metrics', requireAuthentication: false } }, traces: {}, logs: {}, otlp: {} },
      }),
    };
    inRouter(<ObservabilityView />);
    await screen.findByText('Grafana');
    const row = screen.getByTestId('obs-prometheus');
    expect(within(row).getByText(t('observability.prometheusScrape'))).toHaveAttribute('title', t('observability.prometheusScrapeTip'));
    expect(row).toHaveTextContent('/ops/metrics');
    expect(row).toHaveTextContent(t('observability.prometheusNoToken'));
  });
});

describe('ApiExplorerView', () => {
  const spec = {
    openapi: '3.0.1',
    info: { title: 'Switchboard Management API' },
    tags: [{ name: 'Origins' }],
    paths: {
      '/v1.0/origins/{id}': {
        get: {
          tags: ['Origins'],
          summary: 'Read origin',
          operationId: 'GetOrigin',
          parameters: [{ name: 'id', in: 'path', required: true, schema: { type: 'string' } }],
        },
      },
    },
  };

  function explorerClient(specImpl, routes = []) {
    return {
      getOpenApiSpec: vi.fn().mockImplementation(specImpl),
      enumerateRoutes: vi.fn().mockResolvedValue(page(routes)),
      execute: vi.fn(),
    };
  }

  it('classifies spec load failures', () => {
    expect(describeSpecError(new TypeError('Failed to fetch'), t)).toBe(t('apiExplorer.specErrorNetwork'));
    expect(describeSpecError(new ApiError(0, null), t)).toBe(t('apiExplorer.specErrorNetwork'));
    expect(describeSpecError(new ApiError(401, null), t)).toBe(t('apiExplorer.specErrorAuth', { status: 401 }));
    expect(describeSpecError(new ApiError(404, null), t)).toBe(t('apiExplorer.specErrorNotFound'));
    expect(describeSpecError(new ApiError(500, null), t)).toContain('500');
    expect(describeSpecError(new SyntaxError('Unexpected token <'), t)).toContain('Unexpected token <');
    const shape = new Error('x');
    shape.code = 'shape';
    expect(describeSpecError(shape, t)).toBe(t('apiExplorer.specErrorShape'));
  });

  it('shows the specific error and the spec URL when the spec cannot be fetched', async () => {
    mocks.auth.apiClient = explorerClient(() => Promise.reject(new TypeError('Failed to fetch')));
    inRouter(<ApiExplorerView />);
    expect(await screen.findByText(t('apiExplorer.specErrorNetwork'), { exact: false })).toBeInTheDocument();
    expect(screen.getByText(t('apiExplorer.specErrorTitle', { url: 'http://gw.test:8000/_sb/v1.0/openapi.json' }))).toBeInTheDocument();
  });

  it('reports a 401 with its status', async () => {
    mocks.auth.apiClient = explorerClient(() => Promise.reject(new ApiError(401, null)));
    inRouter(<ApiExplorerView />);
    expect(await screen.findByText(/HTTP 401/)).toBeInTheDocument();
  });

  it('rejects JSON that is not an OpenAPI document', async () => {
    mocks.auth.apiClient = explorerClient(() => Promise.resolve({ hello: 'world' }));
    inRouter(<ApiExplorerView />);
    expect(await screen.findByText(t('apiExplorer.specErrorShape'), { exact: false })).toBeInTheDocument();
  });

  it('keeps configured endpoints usable when the spec fails', async () => {
    mocks.auth.apiClient = explorerClient(
      () => Promise.reject(new ApiError(404, null)),
      [{ endpointIdentifier: 'ep-1', httpMethod: 'GET', urlPattern: '/things' }]
    );
    inRouter(<ApiExplorerView />);
    expect(await screen.findByText(t('apiExplorer.specErrorPartial'))).toBeInTheDocument();
    expect(screen.getByRole('combobox')).toBeInTheDocument();
  });

  it('works when the spec loads and puts tooltips on the builder controls', async () => {
    mocks.auth.apiClient = explorerClient(() => Promise.resolve(spec));
    mocks.auth.apiClient.execute.mockResolvedValue({
      status: 200,
      statusText: 'OK',
      headers: { 'content-type': 'application/json' },
      body: '{"ok":true}',
      durationMs: 12,
      bytes: 11,
    });
    const { container } = inRouter(<ApiExplorerView />);
    const select = await screen.findByRole('combobox');
    expect(select).toHaveAttribute('title', t('apiExplorer.operationsTip'));
    fireEvent.change(select, { target: { value: 'GET /v1.0/origins/{id}' } });

    const input = container.querySelector('.api-explorer__mono-input');
    expect(input.title).toContain('"id"');
    fireEvent.change(input, { target: { value: 'abc' } });
    expect(screen.getByText('http://gw.test:8000/v1.0/origins/abc')).toHaveAttribute('title', t('apiExplorer.resolvedUrlTip'));
    expect(screen.getByRole('button', { name: t('apiExplorer.copyUrlTip') })).toBeInTheDocument();
    expect(screen.getByText('cURL')).toHaveAttribute('title', t('apiExplorer.snippetCurlTip'));

    const send = screen.getByRole('button', { name: t('apiExplorer.execute') });
    expect(send).toHaveAttribute('title', t('apiExplorer.executeTip'));
    fireEvent.click(send);
    await waitFor(() => expect(mocks.auth.apiClient.execute).toHaveBeenCalledWith('GET', '/v1.0/origins/abc', expect.any(Object)));
    expect(await screen.findByText(`${t('apiExplorer.duration')}: 12 ms`)).toHaveAttribute('title', t('apiExplorer.durationTip'));
    expect(container.querySelector('.api-explorer__tabs')).toHaveAttribute('title', t('apiExplorer.responseTabsTip'));
  });
});
