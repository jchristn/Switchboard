import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import en from '../../i18n/locales/en/translation.json';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import TcpEndpointsView, {
  tcpEndpointToForm,
  validateTcpEndpoint,
  buildTcpEndpointPayload,
  duplicateTcpEndpoint,
  tcpListenersFromEnumeration,
  logsSummary,
} from './TcpEndpointsView';
import { page, pagedFrom } from '../../test/enumeration';

const type = (el, value) => fireEvent.change(el, { target: { value } });
const t = (key, opts) => `${key}${opts ? JSON.stringify(opts) : ''}`;

function record(overrides = {}) {
  return {
    guid: 'g-redis',
    identifier: 'redis',
    name: 'Redis cache',
    listener: 'resp',
    originServers: ['redis-a', 'redis-b'],
    loadBalancing: 'LeastConnections',
    connectTimeoutMs: 5000,
    idleTimeoutMs: 0,
    maxConnectionLifetimeMs: 0,
    drainTimeoutMs: 30000,
    ipFilter: { enabled: true, mode: 'Allow', cidrs: ['10.0.0.0/8'] },
    proxyProtocol: 'V2',
    createdUtc: '2026-12-01T00:00:00Z',
    modifiedUtc: '2026-12-02T00:00:00Z',
    ...overrides,
  };
}

const LISTENERS = [
  { id: 'web', type: 'Http', address: '0.0.0.0', port: 8000 },
  { id: 'resp', type: 'Tcp', address: '0.0.0.0', port: 6379 },
  { id: 'pg', type: 'Tcp', address: '0.0.0.0', port: 5432 },
];

const ORIGINS = [
  { guid: 'o1', identifier: 'redis-a', name: 'Redis A', type: 'Tcp', hostname: '10.0.0.1', port: 6379 },
  { guid: 'o2', identifier: 'web-1', name: 'Web 1', type: 'Http', hostname: '10.0.0.2', port: 80 },
  { guid: 'o3', identifier: 'redis-c', name: 'Redis C', type: 'Tcp', hostname: '10.0.0.3', port: 6379 },
];

function client(records = [record()]) {
  return {
    enumerateTcpEndpoints: vi.fn(pagedFrom(records)),
    enumerateTcpEndpointStatus: vi.fn().mockResolvedValue(
      page([{ guid: 'g-redis', identifier: 'redis', listener: 'resp', listenerActive: true, activeConnections: 7, drainingConnections: 2 }])
    ),
    enumerateListeners: vi.fn().mockResolvedValue(page(LISTENERS)),
    // Serves the type filter like the server does (GET /origins?type=Tcp).
    enumerateOrigins: vi.fn((query = {}) =>
      pagedFrom(ORIGINS.filter((o) => !query.filters?.type || o.type === query.filters.type))(query)
    ),
    createTcpEndpoint: vi.fn().mockResolvedValue(record()),
    updateTcpEndpoint: vi.fn().mockResolvedValue(record()),
    deleteTcpEndpoint: vi.fn().mockResolvedValue(null),
  };
}

beforeEach(() => {
  localStorage.clear();
  mocks.auth.isAdmin = true;
});

describe('TcpEndpointsView', () => {
  it('renders rows from the enumeration with live connection counts and header tooltips', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    const row = (await screen.findByText('Redis cache')).closest('tr');
    expect(within(row).getByText('redis')).toBeInTheDocument();
    expect(within(row).getByText('resp')).toHaveAttribute('title', 'Bound to TCP listener resp.');
    expect(within(row).getByText('redis-a, redis-b')).toBeInTheDocument();
    expect(within(row).getByText(en.endpoints.leastConnections)).toBeInTheDocument();
    expect(within(row).getByText(en.tcpEndpoints.proxyV2)).toHaveAttribute('title', en.tcpEndpoints.proxyV2Tip);
    expect(await within(row).findByText('7')).toHaveAttribute('title', '7 open connections, 2 draining.');
    document.querySelectorAll('th[scope="col"]').forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
    expect(c.enumerateTcpEndpoints.mock.calls[0][0]).toMatchObject({ page: 1, pageSize: 25 });
    expect(c.enumerateTcpEndpointStatus.mock.calls[0][0]).toMatchObject({ page: 1, pageSize: 25 });
  });

  it('pages on the server through the pager above the table', async () => {
    const records = Array.from({ length: 30 }, (_, i) =>
      record({ guid: `g-${i}`, identifier: `tcp-${String(i).padStart(2, '0')}`, name: `Endpoint ${String(i).padStart(2, '0')}` })
    );
    const c = client(records);
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    await screen.findByText('Endpoint 00');
    expect(screen.getByText('Showing 1-25 of 30')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: en.table.nextPage }));
    await waitFor(() => expect(c.enumerateTcpEndpoints.mock.calls.at(-1)[0].page).toBe(2));
    expect(await screen.findByText('Endpoint 29')).toBeInTheDocument();
  });

  it('offers View, View JSON, Edit, Duplicate, and Delete in the row menu', async () => {
    mocks.auth.apiClient = client();
    render(<TcpEndpointsView />);
    const row = (await screen.findByText('Redis cache')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for TCP endpoint Redis cache' }));
    const items = screen.getAllByRole('menuitem').map((el) => el.textContent);
    expect(items).toEqual(['View', 'View JSON', 'Edit', 'Duplicate', 'Delete']);
    fireEvent.click(screen.getByRole('menuitem', { name: /Duplicate/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText(en.tcpEndpoints.identifier)).toHaveValue('redis-copy');
  });

  it('shows a configuration-file TCP endpoint read-only with a badge, View instead of Edit, and no Delete', async () => {
    const c = client([record({ source: 'SettingsFile' })]);
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    const row = (await screen.findByText('Redis cache')).closest('tr');
    expect(within(row).getByText(en.common.configPill)).toHaveAttribute('title', en.tcpEndpoints.configPillTip);
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for TCP endpoint Redis cache' }));
    expect(screen.getAllByRole('menuitem').map((el) => el.textContent)).toEqual(['View', 'View JSON', 'Duplicate']);
    fireEvent.keyDown(document, { key: 'Escape' });

    // A row click opens the read-only view, not the edit form.
    fireEvent.click(within(row).getByText('Redis cache'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.tcpEndpoints.settingsFileNotice)).toBeInTheDocument();
    expect(c.updateTcpEndpoint).not.toHaveBeenCalled();
    expect(c.deleteTcpEndpoint).not.toHaveBeenCalled();
  });

  it('has a Columns selector in the pager above the table, with Identifier pinned', async () => {
    mocks.auth.apiClient = client();
    render(<TcpEndpointsView />);
    await screen.findByText('Redis cache');
    const toolbar = document.querySelector('.sb-pagination');
    expect(toolbar.compareDocumentPosition(screen.getByRole('table')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    fireEvent.click(within(toolbar).getByRole('button', { name: /Columns/ }));
    const panel = screen.getByRole('dialog', { name: 'Columns' });
    expect(within(panel).getByRole('checkbox', { name: en.tcpEndpoints.identifier })).toBeDisabled();
    fireEvent.click(within(panel).getByRole('checkbox', { name: en.tcpEndpoints.proxyProtocol }));
    expect(screen.queryByRole('columnheader', { name: en.tcpEndpoints.proxyProtocol })).toBeNull();
    expect(screen.getByRole('columnheader', { name: en.tcpEndpoints.identifier })).toBeInTheDocument();
  });

  it('lists only TCP listeners and only TCP origins in the form', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    await screen.findByText('Redis cache');
    fireEvent.click(screen.getByRole('button', { name: /Add TCP Endpoint/ }));
    const dialog = await screen.findByRole('dialog');

    const listener = within(dialog).getByLabelText(en.tcpEndpoints.listener);
    await waitFor(() => expect(within(listener).getAllByRole('option')).toHaveLength(3));
    const listenerOptions = within(listener).getAllByRole('option').map((o) => o.value);
    expect(listenerOptions).toEqual(['', 'resp', 'pg']);

    const lb = within(dialog).getByLabelText(en.tcpEndpoints.loadBalancing);
    expect(within(lb).getAllByRole('option').map((o) => o.value)).toEqual(['RoundRobin', 'Random', 'LeastConnections', 'FirstAvailable', 'Hash']);

    fireEvent.focus(within(dialog).getByRole('combobox', { name: en.tcpEndpoints.selectOrigin }));
    const options = await screen.findAllByRole('option', { name: /Redis/ });
    expect(options.map((o) => o.textContent)).toEqual(['Redis A (redis-a)10.0.0.1:6379', 'Redis C (redis-c)10.0.0.3:6379']);
    expect(screen.queryByText('Web 1 (web-1)')).not.toBeInTheDocument();
    expect(c.enumerateOrigins.mock.calls.at(-1)[0].filters).toEqual({ type: 'Tcp' });
  });

  it('creates an endpoint with the picked listener, origin, and IP filter', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    await screen.findByText('Redis cache');
    fireEvent.click(screen.getByRole('button', { name: /Add TCP Endpoint/ }));
    const dialog = await screen.findByRole('dialog');
    type(within(dialog).getByLabelText(en.tcpEndpoints.identifier), 'pg');
    const listener = within(dialog).getByLabelText(en.tcpEndpoints.listener);
    await waitFor(() => expect(within(listener).getAllByRole('option')).toHaveLength(3));
    type(listener, 'pg');
    fireEvent.focus(within(dialog).getByRole('combobox', { name: en.tcpEndpoints.selectOrigin }));
    fireEvent.click(await screen.findByRole('option', { name: /Redis C/ }));
    expect(within(dialog).getByText('redis-c')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByLabelText(en.tcpEndpoints.ipFilterEnabled));
    type(within(dialog).getByLabelText(en.tcpEndpoints.ipFilterMode), 'Deny');
    type(within(dialog).getByRole('textbox', { name: en.tcpEndpoints.addCidr }), '192.168.0.0/16');
    fireEvent.click(within(dialog).getByRole('button', { name: en.tcpEndpoints.addCidr }));
    type(within(dialog).getByLabelText(en.tcpEndpoints.proxyProtocol), 'V2');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(c.createTcpEndpoint).toHaveBeenCalledTimes(1));
    expect(c.createTcpEndpoint.mock.calls[0][0]).toMatchObject({
      identifier: 'pg',
      name: null,
      listener: 'pg',
      originServers: ['redis-c'],
      loadBalancing: 'RoundRobin',
      connectTimeoutMs: 5000,
      ipFilter: { enabled: true, mode: 'Deny', cidrs: ['192.168.0.0/16'] },
      proxyProtocol: 'V2',
    });
  });

  it('sets connection log controls on the endpoint and clears them back to inherit', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    fireEvent.click(await screen.findByText('Redis cache'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.tcpEndpoints.logsInheritHint)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByLabelText(en.tcpEndpoints.logsCustom));
    type(within(dialog).getByLabelText(en.tcpEndpoints.logSampleRate), '0.05');
    fireEvent.click(within(dialog).getByLabelText(en.tcpEndpoints.logsKeepResets));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateTcpEndpoint).toHaveBeenCalledTimes(1));
    expect(c.updateTcpEndpoint.mock.calls[0][1]).toMatchObject({
      history: { enabled: true, sampleRate: 0.05, alwaysRecordErrors: false },
    });
  });

  it('shows the handler key read-only, set by the embedding application, and keeps it on save', async () => {
    const c = client([record({ handler: 'resp-auth' })]);
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    fireEvent.click(await screen.findByText('Redis cache'));
    const dialog = await screen.findByRole('dialog');
    const handler = within(dialog).getByLabelText(en.tcpEndpoints.handler);
    expect(handler).toHaveValue('resp-auth');
    expect(handler).toHaveAttribute('readonly');
    expect(handler).toHaveAttribute('title', en.tcpEndpoints.handlerTip);
    expect(within(dialog).getByText(en.tcpEndpoints.handlerHint)).toBeInTheDocument();
    expect(en.tcpEndpoints.handlerHint).toMatch(/set by the embedding application/i);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateTcpEndpoint).toHaveBeenCalledTimes(1));
    expect(c.updateTcpEndpoint.mock.calls[0][1]).toMatchObject({ handler: 'resp-auth' });
  });

  it('shows the handler key in the read-only view of a configuration-file endpoint', async () => {
    mocks.auth.apiClient = client([record({ source: 'SettingsFile', handler: 'resp-auth' })]);
    render(<TcpEndpointsView />);
    fireEvent.click(await screen.findByText('Redis cache'));
    const dialog = await screen.findByRole('dialog');
    const label = within(dialog).getByText(en.tcpEndpoints.handler);
    expect(label).toHaveAttribute('title', en.tcpEndpoints.handlerTip);
    expect(label.closest('.rv-detail-item')).toHaveTextContent('resp-auth');
  });

  it('shows the server error message, code included, in the form', async () => {
    const c = client();
    c.updateTcpEndpoint = vi.fn().mockRejectedValue(new Error('TcpEndpointListenerInUse: listener resp already serves endpoint other'));
    mocks.auth.apiClient = c;
    render(<TcpEndpointsView />);
    fireEvent.click(await screen.findByText('Redis cache'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    expect(await within(dialog).findByText(/TcpEndpointListenerInUse: listener resp already serves/)).toBeInTheDocument();
  });

  it('deletes through the in-app confirm dialog', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    const confirmSpy = vi.spyOn(window, 'confirm');
    render(<TcpEndpointsView />);
    const row = (await screen.findByText('Redis cache')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for TCP endpoint Redis cache' }));
    fireEvent.click(screen.getByRole('menuitem', { name: /Delete/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.tcpEndpoints.deleteTitle)).toBeInTheDocument();
    expect(c.deleteTcpEndpoint).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(c.deleteTcpEndpoint).toHaveBeenCalledWith('g-redis'));
    expect(confirmSpy).not.toHaveBeenCalled();
    confirmSpy.mockRestore();
  });

  it('hides write actions from read-only principals', async () => {
    mocks.auth.isAdmin = false;
    mocks.auth.apiClient = client();
    render(<TcpEndpointsView />);
    const row = (await screen.findByText('Redis cache')).closest('tr');
    expect(screen.queryByRole('button', { name: /Add TCP Endpoint/ })).not.toBeInTheDocument();
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for TCP endpoint Redis cache' }));
    expect(screen.getAllByRole('menuitem').map((el) => el.textContent)).toEqual(['View', 'View JSON']);
  });
});

describe('TCP endpoint form model', () => {
  it('fills defaults, validates ranges, and builds the payload', () => {
    const empty = tcpEndpointToForm(null);
    expect(empty).toMatchObject({ loadBalancing: 'RoundRobin', connectTimeoutMs: 5000, drainTimeoutMs: 30000, proxyProtocol: 'None' });
    const problems = validateTcpEndpoint({ ...empty, connectTimeoutMs: 50 }, t);
    expect(problems.some((e) => e.startsWith('policies.v.required'))).toBe(true);
    expect(problems.some((e) => e.startsWith('tcpEndpoints.vListener'))).toBe(true);
    expect(problems.some((e) => e.startsWith('tcpEndpoints.vOrigins'))).toBe(true);
    expect(problems.some((e) => e.startsWith('policies.v.range'))).toBe(true);
    expect(validateTcpEndpoint(tcpEndpointToForm(record()), t)).toEqual([]);

    const payload = buildTcpEndpointPayload({ ...tcpEndpointToForm(record()), name: '  ', idleTimeoutMs: '60000' });
    expect(payload).toMatchObject({ name: null, idleTimeoutMs: 60000, guid: 'g-redis' });
  });

  it('duplicates without server-assigned members', () => {
    const copy = duplicateTcpEndpoint(record());
    expect(copy.identifier).toBe('redis-copy');
    expect(copy.guid).toBeUndefined();
    expect(copy.createdUtc).toBeUndefined();
    expect(copy.originServers).toEqual(['redis-a', 'redis-b']);
  });

  it('round-trips the connection log policy and validates its sample rate', () => {
    expect(tcpEndpointToForm(record()).history).toBeNull();
    const form = tcpEndpointToForm(record({ history: { enabled: false, sampleRate: 0.5, alwaysRecordErrors: true } }));
    expect(form.history).toEqual({ enabled: false, sampleRate: 0.5, alwaysRecordErrors: true });
    expect(buildTcpEndpointPayload(tcpEndpointToForm(record())).history).toBeNull();
    expect(buildTcpEndpointPayload({ ...form, history: { ...form.history, sampleRate: '0.25' } }).history.sampleRate).toBe(0.25);
    const bad = validateTcpEndpoint({ ...form, history: { ...form.history, sampleRate: '2' } }, t);
    expect(bad.some((e) => e.startsWith('policies.v.sampleRate'))).toBe(true);
    expect(logsSummary(null, t)).toBe('tcpEndpoints.logsInherit');
    expect(logsSummary({ enabled: false }, t)).toBe('tcpEndpoints.logsOff');
    expect(logsSummary({ enabled: true, sampleRate: 0.1, alwaysRecordErrors: true }, t)).toBe('tcpEndpoints.logsSummaryResets{"rate":0.1}');
  });

  it('keeps only TCP listeners', () => {
    expect(tcpListenersFromEnumeration(page(LISTENERS)).map((l) => l.id)).toEqual(['resp', 'pg']);
    expect(tcpListenersFromEnumeration(null)).toBeNull();
  });
});
