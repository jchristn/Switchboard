import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import en from '../../i18n/locales/en/translation.json';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));
// The tab's charts are covered in SurfacesPanels.test.jsx; here only which entity the tab shows.
vi.mock('../analytics/panels/EntityAnalytics', () => ({
  default: ({ kind, identifier }) => <div data-testid="entity-analytics" data-kind={kind} data-identifier={identifier} />,
}));

import ListenersView, { listenerTypeLabel, acceptProxyLabel } from './ListenersView';
import { pagedFrom } from '../../test/enumeration';

function listener(overrides = {}) {
  return {
    id: 'web',
    type: 'Http',
    address: 'api.example.com',
    port: 8000,
    tls: true,
    bound: true,
    endpointCount: 2,
    endpoints: ['ep-one', 'ep-two'],
    inFlight: 3,
    history: { enabled: true, sampleRate: 0.5, alwaysRecordErrors: true },
    source: 'SettingsFile',
    ...overrides,
  };
}

const LISTENERS = [
  listener(),
  listener({ id: 'resp', type: 'Tcp', address: '0.0.0.0', port: 6379, tls: false, bound: false, endpointCount: 0, endpoints: [], inFlight: 1, history: null }),
  ...Array.from({ length: 28 }, (_, i) => listener({ id: `extra-${String(i).padStart(2, '0')}`, endpointCount: 0, endpoints: [] })),
];

function client(records = LISTENERS) {
  return { enumerateListeners: vi.fn(pagedFrom(records)) };
}

beforeEach(() => {
  localStorage.clear();
});

describe('ListenersView', () => {
  it('renders listeners from the server with translated type, badges, and header tooltips', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<ListenersView />);
    const row = (await screen.findByText('web')).closest('tr');
    expect(within(row).getByText('HTTP')).toBeInTheDocument();
    expect(within(row).getByText('api.example.com')).toBeInTheDocument();
    expect(within(row).getByText('8000')).toBeInTheDocument();
    expect(within(row).getByText(en.listeners.bound)).toHaveAttribute('title', 'Listener web is bound and accepting connections.');
    const tcpRow = screen.getByText('resp').closest('tr');
    expect(within(tcpRow).getByText('TCP')).toBeInTheDocument();
    expect(within(tcpRow).getByText(en.listeners.notBound)).toBeInTheDocument();
    expect(within(tcpRow).getByText('1')).toHaveAttribute('title', 'Open TCP connections: 1');

    document.querySelectorAll('th[scope="col"]').forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
    expect(screen.getByRole('note')).toHaveTextContent(en.listeners.readOnlyNotice);
    expect(c.enumerateListeners.mock.calls[0][0]).toMatchObject({ page: 1, pageSize: 25, ordering: 'NameAscending' });
  });

  it('pages on the server through the pager above the table', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<ListenersView />);
    await screen.findByText('web');
    expect(screen.getByText('Showing 1-25 of 30')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: en.table.nextPage }));
    await waitFor(() => expect(c.enumerateListeners.mock.calls.at(-1)[0].page).toBe(2));
    expect(await screen.findByText('extra-27')).toBeInTheDocument();
    expect(screen.queryByText('web')).not.toBeInTheDocument();
  });

  it('is read-only: no add button and only View and View JSON in the row menu', async () => {
    mocks.auth.apiClient = client();
    render(<ListenersView />);
    const row = (await screen.findByText('web')).closest('tr');
    expect(screen.queryByRole('button', { name: /Add/ })).not.toBeInTheDocument();
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for listener web' }));
    const items = screen.getAllByRole('menuitem').map((el) => el.textContent);
    expect(items).toEqual(['View', 'View JSON']);
  });

  it('row click opens the View modal with the endpoints and history default', async () => {
    mocks.auth.apiClient = client();
    render(<ListenersView />);
    fireEvent.click(await screen.findByText('web'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Endpoints served (2)')).toBeInTheDocument();
    expect(within(dialog).getByText('ep-one')).toBeInTheDocument();
    expect(within(dialog).getByText('ep-two')).toBeInTheDocument();
    expect(within(dialog).getByText('0.5')).toBeInTheDocument();
    expect(within(dialog).getByText(en.common.configPill)).toHaveAttribute('title', en.listeners.configPillTip);
    expect(within(dialog).queryByText(/Showing the first/)).not.toBeInTheDocument();
  });

  it.each([
    ['web', 'listener'],
    ['resp', 'tcpListener'],
  ])('opens the Analytics tab of %s as a %s (AN-27) and starts on Details for the next listener', async (id, kind) => {
    mocks.auth.apiClient = client();
    render(<ListenersView />);
    fireEvent.click(await screen.findByText(id));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).queryByTestId('entity-analytics')).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('radio', { name: en.analyticsSurfaces.entity.tab }));
    const tab = await within(dialog).findByTestId('entity-analytics');
    expect(tab.dataset.kind).toBe(kind);
    expect(tab.dataset.identifier).toBe(id);
    expect(within(dialog).queryByText(en.common.configPill)).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('radio', { name: en.analyticsSurfaces.entity.details }));
    expect(within(dialog).queryByTestId('entity-analytics')).not.toBeInTheDocument();
  });

  it('shows a listener renamed since startup as listening with a restart note, and keep-alive in the details', async () => {
    mocks.auth.apiClient = client([listener({ id: 'private', renamedFrom: 'internal', keepAlive: false })]);
    render(<ListenersView />);
    const row = (await screen.findByText('private')).closest('tr');
    expect(within(row).getByText(en.listeners.bound)).toBeInTheDocument();
    expect(within(row).queryByText(en.listeners.notBound)).not.toBeInTheDocument();
    const note = within(row).getByText('Renamed from internal; restart to apply the new name everywhere.');
    expect(note.getAttribute('title')).toContain('Listener private was renamed from internal');

    fireEvent.click(within(row).getByText('private'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Renamed from internal; restart to apply the new name everywhere.')).toBeInTheDocument();
    const keepAlive = within(dialog).getByText(en.listeners.keepAlive).closest('.rv-detail-item');
    expect(keepAlive).toHaveTextContent(en.common.no);
    expect(within(dialog).getByText(en.listeners.keepAlive)).toHaveAttribute('title', en.listeners.keepAliveTip);
  });

  it('badges a TCP listener that accepts an inbound PROXY header and shows the mode in its details', async () => {
    mocks.auth.apiClient = client([
      listener({ id: 'lb', type: 'Tcp', address: '0.0.0.0', port: 6380, tls: false, acceptProxyProtocol: 'V2' }),
      listener({ id: 'plain', type: 'Tcp', address: '0.0.0.0', port: 6381, tls: false, acceptProxyProtocol: 'None' }),
      listener({ id: 'web', acceptProxyProtocol: null }),
    ]);
    render(<ListenersView />);
    const row = (await screen.findByText('lb')).closest('tr');
    const badge = within(row).getByText(en.listeners.acceptProxyModes.V2);
    expect(badge).toHaveAttribute('title', `Reads an inbound PROXY header from its trusted proxies: ${en.listeners.acceptProxyModes.V2}.`);
    expect(within(screen.getByText('plain').closest('tr')).queryByText(/PROXY/)).not.toBeInTheDocument();
    expect(within(screen.getByText('web').closest('tr')).queryByText(/PROXY/)).not.toBeInTheDocument();

    fireEvent.click(within(row).getByText('lb'));
    const dialog = await screen.findByRole('dialog');
    const item = within(dialog).getByText(en.listeners.acceptProxy).closest('.rv-detail-item');
    expect(item).toHaveTextContent(en.listeners.acceptProxyModes.V2);
    expect(within(dialog).getByText(en.listeners.acceptProxy)).toHaveAttribute('title', en.listeners.acceptProxyTip);
  });

  it('notes when only the first 100 endpoints are listed', async () => {
    const endpoints = Array.from({ length: 100 }, (_, i) => `ep-${i}`);
    mocks.auth.apiClient = client([listener({ endpointCount: 150, endpoints })]);
    render(<ListenersView />);
    fireEvent.click(await screen.findByText('web'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Showing the first 100 of 150 endpoints.')).toBeInTheDocument();
  });

  it('explains how to add a listener when there are none', async () => {
    mocks.auth.apiClient = client([]);
    render(<ListenersView />);
    expect(await screen.findByText(en.listeners.empty)).toBeInTheDocument();
    expect(screen.getByText(en.listeners.emptyHint)).toBeInTheDocument();
  });

  it('labels unknown types as sent', () => {
    const t = (k) => k;
    expect(listenerTypeLabel(t, 'Http')).toBe('listeners.typeHttp');
    expect(listenerTypeLabel(t, 'Udp')).toBe('Udp');
  });

  it('labels a PROXY protocol mode only when a header is read', () => {
    const t = (k) => k;
    expect(acceptProxyLabel(t, 'V2Optional')).toBe('listeners.acceptProxyModes.V2Optional');
    expect(acceptProxyLabel(t, 'None')).toBeNull();
    expect(acceptProxyLabel(t, null)).toBeNull();
    expect(acceptProxyLabel(t, 'V1')).toBeNull();
  });
});
