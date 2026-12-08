import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import ManagementHistoryView, { managementHistoryQueryFilters, ManagementHistoryDetailModal } from './ManagementHistoryView';
import { NAV_GROUPS } from '../common/navConfig';
import { page } from '../../test/enumeration';

const t = (key, opts) => i18n.t(key, opts);

const inRouter = (node) => render(<MemoryRouter>{node}</MemoryRouter>);

// Built from the ANALYTICS.md example record (camelCased by the API client).
const record = {
  id: 5121,
  guid: '7d4b1c2e-0f1a-4c3b-8e2d-1a2b3c4d5e6f',
  timestampUtc: '2026-12-07T10:30:45.1230000Z',
  instanceId: 'sb-a:9000',
  httpMethod: 'PUT',
  routeTemplate: '/_sb/v1.0/origins/{guid}',
  requestPath: '/_sb/v1.0/origins/backend-api-1',
  statusCode: 200,
  success: true,
  durationMs: 12.4,
  principal: 'deploy-bot',
  authMethod: 'Credential',
  clientIp: '192.0.2.100',
  requestBodySize: 512,
  requestBody: '{"Name":"api","Password":"********"}',
};

function client(records = [record]) {
  return {
    getManagementHistoryStats: vi.fn().mockResolvedValue({ totalRequests: 5121, failedRequests: 12, successRate: 99.77 }),
    getManagementHistoryTimeseries: vi.fn().mockResolvedValue({
      startUtc: '2026-12-06T11:00:00.0000000Z',
      endUtc: '2026-12-07T11:00:00.0000000Z',
      intervalMinutes: 60,
      distinctPrincipals: 3,
      buckets: [{ bucketStartUtc: new Date().toISOString(), total: 14, success: 13, failure: 1, avgDurationMs: 9.8 }],
    }),
    enumerateManagementHistory: vi.fn().mockResolvedValue(page(records, { maxResults: 50, totalRecords: 1 })),
    getManagementHistoryDetail: vi.fn().mockResolvedValue(record),
    getManagementHistoryBreakdown: vi.fn().mockImplementation(async ({ groupBy }) => ({
      groupBy,
      totalRequests: 6,
      failedRequests: 1,
      rows:
        groupBy === 'principal'
          ? [{ key: 'deploy-bot', total: 6, success: 5, failure: 1, avgDurationMs: 2, lastUtc: '2026-12-07T10:00:00Z' }]
          : [{ key: 'origins', total: 6, success: 5, failure: 1, avgDurationMs: 2, lastUtc: '2026-12-07T10:00:00Z' }],
    })),
    getAnalyticsSeries: vi.fn().mockResolvedValue({ totals: { counterValue: 2 } }),
  };
}

beforeEach(() => {
  localStorage.clear();
  mocks.auth.isAdmin = true;
});

describe('managementHistoryQueryFilters', () => {
  it('maps the filter bar to the contract query names and drops empty or invalid values', () => {
    expect(
      managementHistoryQueryFilters({ user: ' alice ', route: '/_sb/v1.0/origins', method: 'PUT', status: '4xx', path: 'origins', from: '', to: '', failedOnly: true })
    ).toEqual({
      user: 'alice',
      route: '/_sb/v1.0/origins',
      method: 'PUT',
      status: '4xx',
      success: false,
      search: 'origins',
      createdAfterUtc: undefined,
      createdBeforeUtc: undefined,
    });
    expect(managementHistoryQueryFilters({ user: '', route: ' ', method: '', status: 'abc', path: '', failedOnly: false })).toEqual({
      user: undefined,
      route: undefined,
      method: undefined,
      status: undefined,
      success: undefined,
      search: undefined,
      createdAfterUtc: undefined,
      createdBeforeUtc: undefined,
    });
  });
});

describe('ManagementHistoryView', () => {
  it('shows the caller, route, and KPIs including distinct callers', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    const { container } = inRouter(<ManagementHistoryView />);
    expect(await screen.findByText('/_sb/v1.0/origins/{guid}')).toBeInTheDocument();
    expect(screen.getByText('deploy-bot')).toBeInTheDocument();
    expect(screen.getByText('Credential')).toBeInTheDocument();
    await waitFor(() => expect(container.querySelectorAll('.history-kpi')[2].textContent).toContain('3'));
    expect(container.querySelectorAll('.history-kpi[title]').length).toBe(3);
    container.querySelectorAll('thead th[scope="col"]').forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
  });

  it('filters by caller when a caller is clicked and sends user to the server', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    inRouter(<ManagementHistoryView />);
    fireEvent.click(await screen.findByText('deploy-bot'));
    await waitFor(() => expect(c.enumerateManagementHistory.mock.calls.at(-1)[0]).toMatchObject({ page: 1, filters: { user: 'deploy-bot' } }));
    expect(c.getManagementHistoryDetail).not.toHaveBeenCalled();
  });

  it('opens the detail modal by GUID with the masked body', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    inRouter(<ManagementHistoryView />);
    fireEvent.click(await screen.findByText('/_sb/v1.0/origins/{guid}'));
    await waitFor(() => expect(c.getManagementHistoryDetail).toHaveBeenCalledWith(record.guid));
    expect(await screen.findByText(t('managementHistory.detailTitle'))).toBeInTheDocument();
    expect(screen.getByText(/"Password": "\*\*\*\*\*\*\*\*"/)).toBeInTheDocument();
  });

  it('shows the Management API usage (AN-52) for the chart range, and a bar filters the table', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    inRouter(<ManagementHistoryView />);
    const usage = await screen.findByRole('figure', { name: t('analyticsOps.mgmt.title') });
    await waitFor(() => expect(c.getManagementHistoryBreakdown).toHaveBeenCalledWith(expect.objectContaining({ groupBy: 'routeGroup', top: 10 })));
    const { start, end } = c.getManagementHistoryBreakdown.mock.calls[0][0];
    const { start: chartStart } = c.getManagementHistoryTimeseries.mock.calls[0][0];
    expect(start).toBe(chartStart);
    expect(Date.parse(end)).toBeGreaterThan(Date.parse(start));
    fireEvent.click(await within(usage).findByRole('button', { name: 'origins' }));
    await waitFor(() =>
      expect(c.enumerateManagementHistory).toHaveBeenLastCalledWith(expect.objectContaining({ filters: expect.objectContaining({ search: '/_sb/v1.0/origins' }) }))
    );
    fireEvent.click(within(usage).getByRole('radio', { name: t('analyticsOps.mgmt.groupBy.principal') }));
    fireEvent.click(await within(usage).findByRole('button', { name: 'deploy-bot' }));
    await waitFor(() => expect(c.enumerateManagementHistory).toHaveBeenLastCalledWith(expect.objectContaining({ filters: expect.objectContaining({ user: 'deploy-bot' }) })));
  });

  it('asks a non-administrator to sign in as one and calls nothing', () => {
    const c = client();
    mocks.auth.apiClient = c;
    mocks.auth.isAdmin = false;
    inRouter(<ManagementHistoryView />);
    expect(screen.getByText(t('managementHistory.adminOnly'))).toBeInTheDocument();
    expect(c.getManagementHistoryStats).not.toHaveBeenCalled();
    expect(c.getManagementHistoryTimeseries).not.toHaveBeenCalled();
  });

  it('shows no body when none was stored', () => {
    render(<ManagementHistoryDetailModal open record={{ ...record, requestBody: null }} onClose={() => {}} onViewJson={() => {}} />);
    expect(screen.getByText(t('managementHistory.noBody'))).toBeInTheDocument();
  });

  it('is an Analytics tab, not a navigation entry of its own', () => {
    const items = NAV_GROUPS.flatMap((g) => g.items);
    expect(items.find((x) => x.to === '/dashboard/management-history')).toBeUndefined();
    expect(items.find((x) => x.to === '/dashboard/analytics')).toBeTruthy();
  });

  it('hides its page header when embedded in Analytics', () => {
    const c = client();
    mocks.auth.apiClient = c;
    inRouter(<ManagementHistoryView embedded />);
    expect(screen.queryByRole('heading', { level: 1, name: t('managementHistory.title') })).toBeNull();
  });
});
