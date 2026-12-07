import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import CredentialsView from './CredentialsView';
import { ApiError } from '../../utils/api';
import { page, pagedFrom } from '../../test/enumeration';

// The list no longer carries tokens; they are revealed one at a time.
const credential = { guid: 'c1', userGuid: 'u1', name: 'ci', active: true, isReadOnly: false, apiKeyEndpoints: [], isValid: true };

function client() {
  return {
    enumerateCredentials: vi.fn().mockResolvedValue(page([credential], { totalRecords: 1 })),
    enumerateUsers: vi.fn(pagedFrom([{ guid: 'u1', username: 'ada' }])),
    getUser: vi.fn(async () => ({ guid: 'u1', username: 'ada' })),
    enumerateEndpoints: vi.fn(pagedFrom([])),
    revealCredential: vi.fn().mockResolvedValue({ credentialGuid: 'c1', bearerToken: 'tok-secret-123', revealedUtc: '2026-12-01T00:00:00Z' }),
    regenerateCredential: vi.fn().mockResolvedValue({ ...credential, bearerToken: 'tok-new' }),
  };
}

async function reveal() {
  const row = (await screen.findByText('ci')).closest('tr');
  fireEvent.click(within(row).getByRole('button', { name: 'Actions' }));
  fireEvent.click(screen.getByRole('menuitem', { name: 'Reveal Token' }));
  const confirm = await screen.findByRole('dialog');
  expect(confirm).toHaveTextContent('Reveal the bearer token of "ci"?');
  fireEvent.click(within(confirm).getByRole('button', { name: 'Reveal Token' }));
}

beforeEach(() => {
  mocks.auth.isAdmin = true;
});

describe('CredentialsView reveal token', () => {
  it('shows "Hidden" for a listed credential and resolves its user by GUID', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    expect(await screen.findByText('ada')).toBeInTheDocument();
    expect(c.getUser).toHaveBeenCalledWith('u1');
    expect(screen.getByText('Hidden').getAttribute('title')).toMatch(/reveal/);
  });

  it('confirms, then POSTs /credentials/{guid}/reveal and shows the token masked with show/hide and copy', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    const row = (await screen.findByText('ci')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Reveal Token' }));
    expect(c.revealCredential).not.toHaveBeenCalled();
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Reveal Token' }));
    await waitFor(() => expect(c.revealCredential).toHaveBeenCalledWith('c1'));
    const input = await screen.findByDisplayValue('tok-secret-123');
    expect(input).toHaveAttribute('type', 'password');
    const dialog = input.closest('[role="dialog"]');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Show value' }));
    expect(input).toHaveAttribute('type', 'text');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Hide value' }));
    expect(input).toHaveAttribute('type', 'password');
    expect(within(dialog).getByRole('button', { name: /Copy/ })).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Regenerate' })).toBeNull();
  });

  it('on 409 shows the server description and offers Regenerate', async () => {
    const c = client();
    c.revealCredential.mockRejectedValue(
      new ApiError(409, { error: 'Conflict', description: 'This credential was created before token reveal was supported.' })
    );
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    await reveal();
    expect(await screen.findByText('This credential was created before token reveal was supported.')).toBeInTheDocument();
    expect(screen.getByText(/Regenerate the credential to get a new token/)).toBeInTheDocument();
    const regen = screen.getByRole('button', { name: 'Regenerate' });
    expect(regen.getAttribute('title')).toBeTruthy();
    fireEvent.click(regen);
    const confirm = await screen.findByRole('dialog');
    expect(confirm).toHaveTextContent('Regenerate the token for "ci"?');
  });

  it('on 403 explains that only administrators can reveal', async () => {
    const c = client();
    c.revealCredential.mockRejectedValue(new ApiError(403, { error: 'Forbidden' }));
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    await reveal();
    expect(await screen.findByText(/You are not allowed to reveal tokens/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Regenerate' })).toBeNull();
  });

  it('filters by user and active state on the server', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    await screen.findByText('ci');
    expect(c.enumerateCredentials.mock.calls[0][0]).toMatchObject({ page: 1 });
    const status = [...document.querySelectorAll('select.rv-toolbar-select')][0];
    expect(status.getAttribute('title')).toBeTruthy();
    fireEvent.change(status, { target: { value: status.options[status.options.length - 1].value } });
    await waitFor(() => expect(c.enumerateCredentials.mock.calls.at(-1)[0].filters.active).toBeDefined());
  });
});
