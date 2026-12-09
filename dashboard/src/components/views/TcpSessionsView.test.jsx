import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import TcpSessionsView, { tcpSessionQueryFilters, activeSessionQueryFilters, tcpSessionStateFromSearch } from './TcpSessionsView';
import TcpSessionDetailsModal, { CLOSE_REASONS, CLOSE_REASON_OUTCOME } from './TcpSessionDetailsModal';
import { TCP_CLOSE_REASONS } from '../../utils/analytics';
import { resources } from '../../i18n/resources';
import { page, pagedFrom } from '../../test/enumeration';

const t = (key, opts) => i18n.t(key, opts);

const inRouter = (node) => render(<MemoryRouter>{node}</MemoryRouter>);

// Built from the ANALYTICS.md examples, camelCased as the API client returns them.
const sessionRecord = {
  id: 1042,
  connectionGuid: 'c0a8f1e2-1b2c-4d3e-9f40-5a6b7c8d9e0f',
  instanceId: 'sb-a:9000',
  listenerId: 'resp',
  tcpEndpointIdentifier: 'resp-ep',
  originIdentifier: 'redis-1',
  clientAddress: '192.0.2.10',
  clientPort: 51234,
  originAddress: '10.0.0.5',
  originPort: 6379,
  connectedUtc: '2026-12-07T10:00:00.0000000Z',
  originConnectedUtc: '2026-12-07T10:00:00.0018000Z',
  closedUtc: '2026-12-07T10:20:34.5000000Z',
  connectLatencyMs: 1.8,
  dnsMs: 0.4,
  tcpConnectMs: 1.2,
  proxyHeaderMs: null,
  connectAttempts: 2,
  durationMs: 1234500.0,
  bytesFromClient: 1048576,
  bytesToClient: 8388608,
  closeReason: 'ClientRst',
  outcome: 'ResetOrTimeout',
  proxyProtocol: false,
  sniHostname: 'cache.example.com',
};

const activeRecord = {
  connectionGuid: 'a1b2c3d4-0000-4000-8000-000000000001',
  instanceId: 'sb-a:9000',
  listenerId: 'resp',
  tcpEndpointIdentifier: 'resp-ep',
  originIdentifier: null,
  clientAddress: '198.51.100.7',
  clientPort: 40000,
  originAddress: null,
  originPort: null,
  connectedUtc: '2026-12-07T10:00:00.0000000Z',
  originConnectedUtc: null,
  ageMs: 75012.3,
  bytesFromClient: 0,
  bytesToClient: 0,
  proxyProtocol: false,
  sniHostname: null,
  draining: true,
};

beforeEach(() => {
  localStorage.clear();
  mocks.app.showSuccess.mockReset();
  mocks.app.showError.mockReset();
});

function sessionsClient(records = [sessionRecord], live = [activeRecord]) {
  return {
    getTcpSessionStats: vi.fn().mockResolvedValue({ totalSessions: 10000, failedSessions: 50, successRate: 99.5, activeSessions: 412 }),
    getTcpSessionTimeseries: vi.fn().mockResolvedValue({
      buckets: [{ bucketStartUtc: new Date().toISOString(), total: 4, success: 2, failure: 2, clean: 2, dialFailure: 1, resetOrTimeout: 1, rejected: 0, drained: 0 }],
    }),
    enumerateTcpSessions: vi.fn().mockResolvedValue(page(records, { maxResults: 50, totalRecords: 120 })),
    enumerateActiveTcpSessions: vi.fn().mockResolvedValue(page(live, { maxResults: 25, totalRecords: live.length })),
    getTcpSessionDetail: vi.fn().mockResolvedValue(sessionRecord),
    runTcpSessionCleanup: vi.fn().mockResolvedValue({ deletedRecords: 150 }),
    enumerateTcpEndpoints: vi.fn(pagedFrom([{ identifier: 'resp-ep', name: 'Redis' }])),
    enumerateOrigins: vi.fn(pagedFrom([])),
    enumerateListeners: vi.fn().mockResolvedValue(
      page([
        { id: 'web', type: 'Http' },
        { id: 'resp', type: 'Tcp' },
      ])
    ),
  };
}

const lastQuery = (fn) => fn.mock.calls.at(-1)[0];

describe('TcpSessionsView', () => {
  it('renders the KPIs, both tables, and tooltips on headers, cells, and filters', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    const { container } = inRouter(<TcpSessionsView />);
    await screen.findByText('192.0.2.10:51234');
    await screen.findByText('198.51.100.7:40000');

    expect(container.querySelectorAll('.history-kpi[title]').length).toBe(4);
    expect(screen.getByText('412')).toBeInTheDocument();
    expect(screen.getByText(t('kpi.allTimeCount', { count: '10,000' }))).toBeInTheDocument();

    const headers = [...container.querySelectorAll('thead th[scope="col"]')];
    headers.forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
    expect(headers.map((th) => th.title)).toContain(t('tcpSessions.colCloseReasonTip'));
    expect(headers.map((th) => th.title)).toContain(t('tcpSessions.colStateTip'));

    expect(container.querySelector('tbody .sb-badge')).toHaveTextContent(t('tcpSessions.closeReasons.ClientRst'));
    expect(container.querySelector('tbody .sb-badge')).toHaveAttribute('title', t('tcpSessions.closeReasonTips.ClientRst'));
    expect(screen.getByText(t('tcpSessions.draining'))).toHaveAttribute('title', t('tcpSessions.drainingTip'));
    expect(screen.getAllByText('redis-1')[0]).toHaveAttribute('title', t('tcpSessions.originCellTip', { value: 'redis-1' }));

    const titles = new Set([...container.querySelectorAll('[title]')].map((el) => el.getAttribute('title')));
    [
      'filterListenerTip',
      'filterEndpointTip',
      'filterOriginTip',
      'filterClientIpTip',
      'filterSearchTip',
      'filterMinDurationTip',
      'filterMinBytesTip',
      'filterOutcomeTip',
      'filterCloseReasonTip',
    ].forEach((key) => expect(titles.has(t(`tcpSessions.${key}`))).toBe(true));

    // The chart stacks the five outcome groups.
    const legend = container.querySelector('.sb-chart__legend');
    for (const outcome of ['Clean', 'DialFailure', 'ResetOrTimeout', 'Rejected', 'Drained']) {
      expect(within(legend).getByText(t(`tcpSessions.outcomes.${outcome}`))).toBeInTheDocument();
    }
  });

  it('pages each table on the server', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    inRouter(<TcpSessionsView />);
    await screen.findByText('192.0.2.10:51234');
    expect(lastQuery(c.enumerateTcpSessions)).toMatchObject({ page: 1, pageSize: 50 });
    expect(lastQuery(c.enumerateActiveTcpSessions)).toMatchObject({ page: 1, pageSize: 25 });
    fireEvent.click(screen.getAllByRole('button', { name: t('table.nextPage') })[0]);
    await waitFor(() => expect(lastQuery(c.enumerateTcpSessions).page).toBe(2));
    expect(lastQuery(c.enumerateActiveTcpSessions).page).toBe(1);
  });

  it('sends every filter to the server; the live table gets the identity filters only', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    inRouter(<TcpSessionsView />);
    await screen.findByText('192.0.2.10:51234');

    const listener = await screen.findByRole('combobox', { name: t('tcpSessions.filterListener') });
    await waitFor(() => expect([...listener.querySelectorAll('option')].map((o) => o.value)).toEqual(['', 'resp']));
    fireEvent.change(listener, { target: { value: 'resp' } });
    fireEvent.change(screen.getByRole('textbox', { name: t('tcpSessions.filterClientIp') }), { target: { value: ' 192.0.2.10 ' } });
    fireEvent.change(screen.getByRole('spinbutton', { name: t('tcpSessions.filterMinBytes') }), { target: { value: '1024' } });

    const reasons = screen.getByRole('listbox', { name: t('tcpSessions.filterCloseReason') });
    const option = (value) => [...reasons.querySelectorAll('option')].find((o) => o.value === value);
    option('ClientRst').selected = true;
    option('IdleTimeout').selected = true;
    fireEvent.change(reasons);

    await waitFor(() =>
      expect(lastQuery(c.enumerateTcpSessions).filters).toMatchObject({
        listener: 'resp',
        clientIp: '192.0.2.10',
        minBytes: 1024,
        closeReason: ['ClientRst', 'IdleTimeout'],
      })
    );
    expect(lastQuery(c.enumerateTcpSessions).page).toBe(1);
    await waitFor(() => expect(lastQuery(c.enumerateActiveTcpSessions).filters).toMatchObject({ listener: 'resp', clientIp: '192.0.2.10' }));
    expect(lastQuery(c.enumerateActiveTcpSessions).filters).not.toHaveProperty('closeReason');
    expect(lastQuery(c.enumerateActiveTcpSessions).filters).not.toHaveProperty('minBytes');
  });

  it('the Failed KPI asks for the failed outcomes', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    inRouter(<TcpSessionsView />);
    await screen.findByText('192.0.2.10:51234');
    fireEvent.click(screen.getByText(t('tcpSessions.kpiFailed')).closest('button'));
    await waitFor(() =>
      expect(lastQuery(c.enumerateTcpSessions).filters.outcome).toEqual(['DialFailure', 'ResetOrTimeout', 'Rejected'])
    );
  });

  it('opens a session by its connection GUID', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    inRouter(<TcpSessionsView />);
    fireEvent.click(await screen.findByText('192.0.2.10:51234'));
    await waitFor(() => expect(c.getTcpSessionDetail).toHaveBeenCalledWith(sessionRecord.connectionGuid));
    expect(await screen.findByText(t('tcpSessions.detailTitle'))).toBeInTheDocument();
  });

  it('cleans up sessions older than the days entered', async () => {
    const c = sessionsClient();
    mocks.auth.apiClient = c;
    inRouter(<TcpSessionsView />);
    await screen.findByText('192.0.2.10:51234');
    fireEvent.click(screen.getByRole('button', { name: t('tcpSessions.cleanup') }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByRole('spinbutton', { name: t('tcpSessions.cleanupDays') }), { target: { value: '7' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('common.delete') }));
    await waitFor(() => expect(c.runTcpSessionCleanup).toHaveBeenCalledWith(7));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalledWith(t('tcpSessions.cleanupDone', { count: '150' })));
  });

  it('opens with the outcome and close reason filters a chart click-through passes', async () => {
    const state = tcpSessionStateFromSearch(
      new URLSearchParams('listener=resp&outcome=dialfailure,Nope&closeReason=OriginRst,IdleTimeout,OriginRst&range=hour')
    );
    expect(state.filters).toMatchObject({ listener: 'resp', outcomes: ['DialFailure'], closeReasons: ['OriginRst', 'IdleTimeout'] });
    expect(state.rangeId).toBe('hour');

    const c = sessionsClient();
    mocks.auth.apiClient = c;
    render(
      <MemoryRouter initialEntries={['/dashboard/analytics/tcp-sessions?outcome=ResetOrTimeout&closeReason=ClientRst']}>
        <TcpSessionsView embedded />
      </MemoryRouter>
    );
    await waitFor(() =>
      expect(lastQuery(c.enumerateTcpSessions).filters).toMatchObject({ outcome: ['ResetOrTimeout'], closeReason: ['ClientRst'] })
    );
  });

  it('builds the server queries from the filter bar', () => {
    const empty = tcpSessionQueryFilters({ listener: ' ', closeReasons: [], outcomes: [], minDurationMs: '-1', minBytes: 'x' });
    Object.values(empty).forEach((v) => expect(v).toBeUndefined());
    const q = tcpSessionQueryFilters({
      listener: 'resp',
      tcpEndpoint: 'ep',
      origin: 'o',
      clientIp: ' 10.0.0.1 ',
      closeReasons: ['DnsError'],
      outcomes: ['DialFailure'],
      minDurationMs: '250',
      minBytes: '0',
      search: ' db ',
      from: '2026-01-01T00:00',
    });
    expect(q).toMatchObject({
      listener: 'resp',
      tcpEndpoint: 'ep',
      origin: 'o',
      clientIp: '10.0.0.1',
      closeReason: ['DnsError'],
      outcome: ['DialFailure'],
      minDurationMs: 250,
      minBytes: 0,
      search: 'db',
    });
    expect(q.createdAfterUtc).toBe(new Date('2026-01-01T00:00').toISOString());
    expect(activeSessionQueryFilters({ listener: 'resp', closeReasons: ['DnsError'], minBytes: '5', search: 'x' })).toEqual({
      listener: 'resp',
      tcpEndpoint: undefined,
      origin: undefined,
      clientIp: undefined,
      search: 'x',
    });
  });
});

describe('TcpSessionDetailsModal', () => {
  it('shows every field, the dial phases, and the SNI host name, each explained', () => {
    render(<TcpSessionDetailsModal open record={sessionRecord} onClose={() => {}} onViewJson={() => {}} />);
    expect(screen.getByText(t('tcpSessions.dnsMs'))).toHaveAttribute('title', t('tcpSessions.dnsMsTip'));
    expect(screen.getByText(t('tcpSessions.tcpConnectMs'))).toHaveAttribute('title', t('tcpSessions.tcpConnectMsTip'));
    expect(screen.getByText(t('tcpSessions.connectAttempts'))).toHaveAttribute('title', t('tcpSessions.connectAttemptsTip'));
    expect(screen.getByText('0.4 ms')).toBeInTheDocument();
    expect(screen.getByText('1.8 ms')).toBeInTheDocument();
    expect(screen.getByText('cache.example.com')).toBeInTheDocument();
    expect(screen.getByText(sessionRecord.connectionGuid)).toBeInTheDocument();
    expect(screen.getByText('10.0.0.5:6379')).toBeInTheDocument();
    expect(screen.getByText('sb-a:9000')).toBeInTheDocument();
    expect(screen.getByText(t('tcpSessions.outcomes.ResetOrTimeout'))).toHaveAttribute('title', t('tcpSessions.outcomeTip'));
    expect(screen.getByRole('button', { name: t('common.viewJson') })).toHaveAttribute('title', t('tcpSessions.viewJsonTip'));
  });

  it('tells the PROXY header to the origin apart from the one read from a load balancer, with the peer address', () => {
    render(
      <TcpSessionDetailsModal
        open
        record={{ ...sessionRecord, peerAddress: '10.1.2.3', proxyProtocolReceived: true, proxyProtocol: false }}
        onClose={() => {}}
        onViewJson={() => {}}
      />
    );
    const peer = screen.getByText(t('tcpSessions.peerAddress'));
    expect(peer).toHaveAttribute('title', t('tcpSessions.peerAddressTip'));
    expect(peer.closest('.rd-idgrid__row')).toHaveTextContent('10.1.2.3');
    const received = screen.getByText(t('tcpSessions.proxyProtocolReceived'));
    expect(received).toHaveAttribute('title', t('tcpSessions.proxyProtocolReceivedTip'));
    expect(received.closest('.rd-idgrid__row')).toHaveTextContent(t('common.yes'));
    const sent = screen.getByText(t('tcpSessions.proxyProtocol'));
    expect(sent).toHaveTextContent('PROXY header to origin');
    expect(sent.closest('.rd-idgrid__row')).toHaveTextContent(t('common.no'));
  });

  it('labels a session closed for its PROXY header as Rejected', () => {
    render(
      <TcpSessionDetailsModal
        open
        record={{ ...sessionRecord, closeReason: 'ProxyProtocolRejected', outcome: 'Rejected', peerAddress: null }}
        onClose={() => {}}
        onViewJson={() => {}}
      />
    );
    expect(CLOSE_REASON_OUTCOME.ProxyProtocolRejected).toBe('Rejected');
    expect(screen.getByText('PROXY header rejected')).toHaveAttribute('title', t('tcpSessions.closeReasonTips.ProxyProtocolRejected'));
    const nones = screen.getAllByText(t('common.none'));
    expect(nones.map((el) => el.title)).toContain(t('tcpSessions.peerAddressNoneTip'));
    expect(screen.getByText(t('tcpSessions.proxyProtocolReceived')).closest('.rd-idgrid__row')).toHaveTextContent(t('common.no'));
  });

  it('labels the TCP session handler close reasons', () => {
    expect(CLOSE_REASON_OUTCOME.HandlerClosed).toBe('Clean');
    expect(CLOSE_REASON_OUTCOME.HandlerError).toBe('ResetOrTimeout');
    expect(CLOSE_REASONS.slice(-3)).toEqual(['ProxyProtocolRejected', 'HandlerClosed', 'HandlerError']);
    render(
      <TcpSessionDetailsModal
        open
        record={{ ...sessionRecord, closeReason: 'HandlerError', outcome: 'ResetOrTimeout' }}
        onClose={() => {}}
        onViewJson={() => {}}
      />
    );
    expect(screen.getByText('Handler error')).toHaveAttribute('title', t('tcpSessions.closeReasonTips.HandlerError'));
  });

  it('has a translated label and tip for every close reason, in the order of the analytics list', () => {
    expect(CLOSE_REASONS).toEqual(TCP_CLOSE_REASONS);
    for (const locale of Object.keys(resources)) {
      const block = resources[locale].translation.tcpSessions;
      for (const reason of CLOSE_REASONS) {
        expect([locale, reason, typeof block.closeReasons[reason]]).toEqual([locale, reason, 'string']);
        expect([locale, reason, typeof block.closeReasonTips[reason]]).toEqual([locale, reason, 'string']);
      }
    }
  });

  it('reads None for what was not recorded', () => {
    render(
      <TcpSessionDetailsModal
        open
        record={{ ...sessionRecord, sniHostname: null, originIdentifier: null }}
        onClose={() => {}}
        onViewJson={() => {}}
      />
    );
    const nones = screen.getAllByText(t('common.none'));
    expect(nones.map((el) => el.title)).toContain(t('tcpSessions.sniNoneTip'));
    expect(nones.map((el) => el.title)).toContain(t('tcpSessions.noneValueTip'));
  });
});
