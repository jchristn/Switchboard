import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import en from '../../i18n/locales/en/translation.json';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
  downloadBlob: () => {},
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));
vi.mock('../../utils/chartShare', async (importOriginal) => ({
  ...(await importOriginal()),
  downloadBlob: (...args) => mocks.downloadBlob(...args),
}));

import CertificatesView, { expiryState, EXPIRING_SOON_DAYS } from './CertificatesView';
import { ApiError } from '../../utils/api';
import { page } from '../../test/enumeration';

const DAY = 24 * 60 * 60 * 1000;
const inDays = (days) => new Date(Date.now() + days * DAY).toISOString();

function record(name, overrides = {}) {
  return {
    name,
    hostNames: [name],
    issuer: 'Acme',
    source: 'Configured',
    thumbprint: 'ABCDEF0123456789ABCDEF0123456789ABCDEF01',
    serialNumber: '01',
    notBeforeUtc: inDays(-10),
    notAfterUtc: inDays(80),
    createdUtc: inDays(-10),
    updatedUtc: inDays(-10),
    lastUsedUtc: inDays(-1),
    renewalDueUtc: inDays(50),
    lastError: null,
    ...overrides,
  };
}

function status(overrides = {}) {
  return {
    active: true,
    listeners: 2,
    certificates: 3,
    configuredHostNames: 2,
    pendingHostNames: ['pending.example.com'],
    exactSelections: 10,
    wildcardSelections: 4,
    onDemandSelections: 1,
    defaultSelections: 0,
    onDemand: { enabled: true, hasGate: true, issued: 1, refused: 2, negativeCacheHits: 0, rateLimited: 0, failed: 0, timedOut: 0, limitReached: 0, negativeCacheEntries: 0, inFlight: 0 },
    internalCa: {
      enabled: true,
      rootSubject: 'CN=Switchboard Internal CA Root',
      rootSha256: 'AB'.repeat(32),
      rootNotAfterUtc: inDays(3600),
      intermediateSubject: 'CN=Switchboard Internal CA',
      intermediateNotBeforeUtc: inDays(-1),
      intermediateNotAfterUtc: inDays(360),
      permittedNames: ['internal'],
    },
    lastCheckUtc: inDays(0),
    lastError: null,
    ...overrides,
  };
}

const rows = [
  record('shop.example.com'),
  record('*.internal', { issuer: 'Internal', notAfterUtc: inDays(5) }),
  record('old.example.com', { source: 'OnDemand', notAfterUtc: inDays(-2), lastError: 'rate limited by the CA', lastUsedUtc: null }),
];

function client(overrides = {}) {
  return {
    getTlsStatus: vi.fn().mockResolvedValue(status()),
    enumerateTlsCertificates: vi.fn().mockResolvedValue(page(rows, { totalRecords: 3 })),
    renewTlsCertificate: vi.fn().mockResolvedValue(record('shop.example.com', { notAfterUtc: '2027-03-01T00:00:00Z' })),
    deleteTlsCertificate: vi.fn().mockResolvedValue(null),
    downloadTlsRootCa: vi.fn().mockResolvedValue({ blob: new Blob(['pem']), fileName: 'switchboard-root-ca.pem' }),
    ...overrides,
  };
}

function renderView() {
  return render(
    <MemoryRouter>
      <CertificatesView />
    </MemoryRouter>
  );
}

const lastQuery = (c) => c.enumerateTlsCertificates.mock.calls.at(-1)[0];

beforeEach(() => {
  localStorage.clear();
  mocks.auth.isAdmin = true;
  mocks.app.showSuccess = vi.fn();
  mocks.app.showError = vi.fn();
  mocks.downloadBlob = vi.fn();
});

describe('expiryState', () => {
  it('marks expired and soon-expiring certificates', () => {
    const now = Date.parse('2026-12-14T00:00:00Z');
    expect(expiryState(null, now)).toBeNull();
    expect(expiryState('2026-12-13T00:00:00Z', now)).toBe('expired');
    expect(expiryState(new Date(now + (EXPIRING_SOON_DAYS - 1) * DAY).toISOString(), now)).toBe('soon');
    expect(expiryState(new Date(now + (EXPIRING_SOON_DAYS + 1) * DAY).toISOString(), now)).toBe('ok');
  });
});

describe('CertificatesView', () => {
  it('shows the status summary, internal CA details, pending names, and the stored certificates', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    renderView();
    expect(await screen.findByText('shop.example.com')).toBeInTheDocument();
    expect(screen.getByText('Stored certificates (3)')).toBeInTheDocument();
    expect(screen.getByText('CN=Switchboard Internal CA Root')).toBeInTheDocument();
    expect(screen.getByText('AB'.repeat(32))).toBeInTheDocument();
    expect(screen.getByText('Pending: pending.example.com')).toBeInTheDocument();
    expect(c.enumerateTlsCertificates).toHaveBeenCalledWith(expect.objectContaining({ page: 1, ordering: 'NameAscending', filters: { issuer: '', source: '' } }));

    const expiredRow = screen.getByText('old.example.com').closest('tr');
    expect(within(expiredRow).getByText(/^Expired/)).toBeInTheDocument();
    expect(within(expiredRow).getByText('rate limited by the CA')).toBeInTheDocument();
    expect(within(expiredRow).getByText(en.certificates.never)).toBeInTheDocument();
    const soonRow = screen.getByText('*.internal').closest('tr');
    expect(within(soonRow).getByText('Internal CA').closest('.sb-badge')).toBeTruthy();
    expect(within(soonRow).getByTitle(/within 14 days/)).toBeInTheDocument();
  });

  it('searches and filters on the server, starting again at page one', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    renderView();
    await screen.findByText('shop.example.com');
    fireEvent.change(screen.getByPlaceholderText(en.certificates.searchPlaceholder), { target: { value: 'shop' } });
    await waitFor(() => expect(lastQuery(c).search).toBe('shop'), { timeout: 2000 });
    expect(lastQuery(c).page).toBe(1);

    fireEvent.change(screen.getByLabelText(en.certificates.filterIssuer), { target: { value: 'Internal' } });
    await waitFor(() => expect(lastQuery(c).filters).toEqual({ issuer: 'Internal', source: '' }));
    fireEvent.change(screen.getByLabelText(en.certificates.filterSource), { target: { value: 'OnDemand' } });
    await waitFor(() => expect(lastQuery(c).filters).toEqual({ issuer: 'Internal', source: 'OnDemand' }));
  });

  it('pages with the envelope: next page asks for page two at the chosen size', async () => {
    const many = Array.from({ length: 25 }, (_, i) => record(`h${String(i).padStart(2, '0')}.example.com`));
    const c = client({
      enumerateTlsCertificates: vi.fn().mockImplementation(async (q) => page(many, { skip: ((q.page || 1) - 1) * q.pageSize, maxResults: q.pageSize, totalRecords: 4000 })),
    });
    mocks.auth.apiClient = c;
    renderView();
    await screen.findByText('Stored certificates (4,000)');
    fireEvent.click(screen.getByRole('button', { name: en.table.nextPage }));
    await waitFor(() => expect(lastQuery(c).page).toBe(2));
    expect(lastQuery(c).pageSize).toBe(25);
    fireEvent.change(screen.getByLabelText(en.table.pageSize), { target: { value: '50' } });
    await waitFor(() => expect(lastQuery(c)).toMatchObject({ page: 1, pageSize: 50 }));
  });

  it('renews a certificate after confirming and reloads the list and status', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    renderView();
    const row = (await screen.findByText('shop.example.com')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for shop.example.com' }));
    fireEvent.click(screen.getByRole('menuitem', { name: en.certificates.renew }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Obtain a new certificate for shop.example.com now?');
    const calls = c.enumerateTlsCertificates.mock.calls.length;
    fireEvent.click(within(dialog).getByRole('button', { name: en.certificates.renew }));
    await waitFor(() => expect(c.renewTlsCertificate).toHaveBeenCalledWith('shop.example.com'));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringContaining('Renewed shop.example.com')));
    await waitFor(() => expect(c.enumerateTlsCertificates.mock.calls.length).toBeGreaterThan(calls));
    expect(c.getTlsStatus).toHaveBeenCalledTimes(2);
  });

  it('shows the issuer failure when renewing fails', async () => {
    const c = client({
      renewTlsCertificate: vi.fn().mockRejectedValue(new ApiError(502, { error: 'BadGateway', description: 'The ACME order failed' })),
    });
    mocks.auth.apiClient = c;
    renderView();
    const row = (await screen.findByText('shop.example.com')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for shop.example.com' }));
    fireEvent.click(screen.getByRole('menuitem', { name: en.certificates.renew }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: en.certificates.renew }));
    await waitFor(() => expect(mocks.app.showError).toHaveBeenCalledWith('Could not renew shop.example.com: The ACME order failed'));
  });

  it('deletes a wildcard certificate by name after confirming', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    renderView();
    const row = (await screen.findByText('*.internal')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for *.internal' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Delete the stored certificate for *.internal?');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(c.deleteTlsCertificate).toHaveBeenCalledWith('*.internal'));
    expect(mocks.app.showSuccess).toHaveBeenCalledWith('Deleted the certificate for *.internal');
  });

  it('offers no renew or delete to read-only users', async () => {
    mocks.auth.isAdmin = false;
    mocks.auth.apiClient = client();
    renderView();
    const row = (await screen.findByText('shop.example.com')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for shop.example.com' }));
    expect(screen.getByRole('menuitem', { name: 'View JSON' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: en.certificates.renew })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'Delete' })).toBeNull();
  });

  it('downloads the root CA only when the internal CA is enabled', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    const { unmount } = renderView();
    fireEvent.click(await screen.findByRole('button', { name: en.certificates.downloadRootCa }));
    await waitFor(() => expect(c.downloadTlsRootCa).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(mocks.downloadBlob).toHaveBeenCalledWith(expect.any(Blob), 'switchboard-root-ca.pem'));
    unmount();

    mocks.auth.apiClient = client({ getTlsStatus: vi.fn().mockResolvedValue(status({ internalCa: { enabled: false, permittedNames: [] } })) });
    renderView();
    expect(await screen.findByText(en.certificates.internalCaOff)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: en.certificates.downloadRootCa })).toBeNull();
  });

  it('shows the empty state, a load error, and the not-available note', async () => {
    mocks.auth.apiClient = client({ enumerateTlsCertificates: vi.fn().mockResolvedValue(page([], { totalRecords: 0 })) });
    const first = renderView();
    expect(await screen.findByText(en.certificates.empty)).toBeInTheDocument();
    first.unmount();

    mocks.auth.apiClient = client({
      getTlsStatus: vi.fn().mockRejectedValue(new ApiError(500, { description: 'store offline' })),
      enumerateTlsCertificates: vi.fn().mockRejectedValue(new ApiError(500, { description: 'store offline' })),
    });
    const second = renderView();
    expect((await screen.findAllByText('store offline')).length).toBeGreaterThan(0);
    second.unmount();

    mocks.auth.apiClient = client({ getTlsStatus: vi.fn().mockRejectedValue(new ApiError(404, null)) });
    renderView();
    expect(await screen.findByText(en.certificates.unavailable)).toBeInTheDocument();
  });
});
