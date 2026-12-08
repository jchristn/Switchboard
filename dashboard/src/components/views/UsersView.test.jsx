import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import UsersView from './UsersView';
import { page } from '../../test/enumeration';
import { ApiError } from '../../utils/api';
import { tipOf } from '../../test/tooltip';

const users = [
  { guid: 'u1', username: 'admin', email: 'admin@example.com', firstName: 'Ada', lastName: 'Admin', isAdmin: true, active: true },
  { guid: 'u2', username: 'viewer', isAdmin: false, active: false },
];
const withPasswords = [
  { ...users[0], hasPassword: true, mustChangePassword: false },
  { ...users[1], hasPassword: true, mustChangePassword: true },
  { guid: 'u3', username: 'robot', isAdmin: false, active: true, hasPassword: false },
];

function client(records = withPasswords) {
  return {
    enumerateUsers: vi.fn().mockResolvedValue(page(records)),
    setUserPassword: vi.fn().mockResolvedValue(null),
    resetUserPassword: vi.fn().mockResolvedValue({ userGuid: 'u2', temporaryPassword: 'Tmp-Abc123456789', mustChangePassword: true }),
  };
}

const openMenuItem = async (username, item) => {
  const row = (await screen.findByText(username)).closest('tr');
  fireEvent.click(within(row).getByRole('button', { name: 'Actions' }));
  fireEvent.click(screen.getByRole('menuitem', { name: item }));
};

describe('UsersView tooltips', () => {
  it('titles every column header with an explanation', async () => {
    mocks.auth.apiClient = { enumerateUsers: vi.fn().mockResolvedValue(page(users)) };
    render(<UsersView />);
    await screen.findByText('viewer');
    for (const name of ['Username', 'Email', 'Name', 'Role', 'Status']) {
      const header = screen.getByRole('columnheader', { name: new RegExp(`^${name}`) });
      expect(header.getAttribute('title'), name).toBeTruthy();
      expect(header.getAttribute('title')).not.toBe(name);
    }
  });

  it('titles role and status badges and empty cells', async () => {
    mocks.auth.apiClient = { enumerateUsers: vi.fn().mockResolvedValue(page(users)) };
    render(<UsersView />);
    await screen.findByText('viewer');
    expect(screen.getByText('Admin').getAttribute('title')).toMatch(/full control/i);
    expect(screen.getByText('Inactive').getAttribute('title')).toMatch(/cannot sign in/);
    expect(screen.getByText('Active').getAttribute('title')).toMatch(/can sign in/);
    expect(screen.getAllByText('—')[0].getAttribute('title')).toBeTruthy();
  });

  it('titles the add button, form fields, and form buttons', async () => {
    mocks.auth.apiClient = { enumerateUsers: vi.fn().mockResolvedValue(page(users)) };
    render(<UsersView />);
    await screen.findByText('viewer');
    fireEvent.click(screen.getByRole('button', { name: /Add User/ }));
    expect(screen.getByLabelText('Username').getAttribute('title')).toMatch(/cannot be changed/);
    expect(screen.getByRole('button', { name: 'Create' }).getAttribute('title')).toMatch(/Create the user/);
    expect(screen.getByRole('button', { name: 'Cancel' }).getAttribute('title')).toMatch(/discarded/);
  });

  it('explains what delete loses in the action menu', async () => {
    mocks.auth.apiClient = { enumerateUsers: vi.fn().mockResolvedValue(page(users)) };
    render(<UsersView />);
    await screen.findByText('viewer');
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
    const del = screen.getByRole('menuitem', { name: 'Delete' });
    expect(del.querySelector('[title]').getAttribute('title')).toMatch(/every credential/);
  });
});

describe('UsersView server paging', () => {
  it('asks for one page and searches on the server', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<UsersView />);
    await screen.findByText('viewer');
    expect(c.enumerateUsers.mock.calls[0][0]).toMatchObject({ page: 1, pageSize: 25 });
    fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'ada' } });
    await waitFor(() => expect(c.enumerateUsers.mock.calls.at(-1)[0]).toMatchObject({ search: 'ada', page: 1 }));
  });
});

describe('UsersView passwords', () => {
  it('shows whether each user has a password and must change it', async () => {
    mocks.auth.apiClient = client();
    render(<UsersView />);
    await screen.findByText('robot');
    expect(screen.getByRole('columnheader', { name: /^Password/ }).getAttribute('title')).toMatch(/dashboard sign-in/);
    expect(screen.getAllByText('Set')[0].getAttribute('title')).toMatch(/can sign in/);
    expect(screen.getByText('Not set').getAttribute('title')).toMatch(/no password/);
    const must = screen.getByText('Must change password');
    expect(must.getAttribute('title')).toMatch(/next sign-in/);
    expect(must.closest('tr')).toHaveTextContent('viewer');
  });

  it('sets a password with validation and PUT /users/{guid}/password', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    mocks.app.showSuccess = vi.fn();
    render(<UsersView />);
    await openMenuItem('viewer', 'Set Password');
    const dialog = await screen.findByRole('dialog');
    const mustChange = within(dialog).getByLabelText('Require a password change at next sign-in');
    expect(mustChange).toBeChecked();
    fireEvent.change(within(dialog).getByLabelText('New password'), { target: { value: 'short' } });
    fireEvent.change(within(dialog).getByLabelText('Confirm new password'), { target: { value: 'other' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Set Password' }));
    expect(await within(dialog).findByText(/at least 8/)).toBeInTheDocument();
    expect(within(dialog).getByText('The two passwords do not match.')).toBeInTheDocument();
    expect(c.setUserPassword).not.toHaveBeenCalled();

    fireEvent.change(within(dialog).getByLabelText('New password'), { target: { value: 'a-long-password' } });
    fireEvent.change(within(dialog).getByLabelText('Confirm new password'), { target: { value: 'a-long-password' } });
    fireEvent.click(mustChange);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Set Password' }));
    await waitFor(() => expect(c.setUserPassword).toHaveBeenCalledWith('u2', { password: 'a-long-password', mustChangePassword: false }));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalledWith('Password set for viewer'));
    expect(c.enumerateUsers.mock.calls.length).toBeGreaterThan(1);
  });

  it('shows the server reason when a password is rejected', async () => {
    const c = client();
    c.setUserPassword.mockRejectedValue(new ApiError(400, { description: 'Password must be between 8 and 256 characters.' }));
    mocks.auth.apiClient = c;
    render(<UsersView />);
    await openMenuItem('viewer', 'Set Password');
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('New password'), { target: { value: 'a-long-password' } });
    fireEvent.change(within(dialog).getByLabelText('Confirm new password'), { target: { value: 'a-long-password' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Set Password' }));
    expect(await within(dialog).findByText('Password must be between 8 and 256 characters.')).toBeInTheDocument();
  });

  it('resets a password after confirming and shows the temporary password once, with copy', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<UsersView />);
    await openMenuItem('viewer', 'Reset Password');
    expect(c.resetUserPassword).not.toHaveBeenCalled();
    const confirm = await screen.findByRole('dialog');
    expect(confirm).toHaveTextContent('Reset the password for "viewer"?');
    fireEvent.click(within(confirm).getByRole('button', { name: 'Reset Password' }));
    await waitFor(() => expect(c.resetUserPassword).toHaveBeenCalledWith('u2'));
    const shown = await screen.findByDisplayValue('Tmp-Abc123456789');
    const dialog = shown.closest('[role="dialog"]');
    expect(dialog).toHaveTextContent('This password will not be shown again.');
    expect(tipOf(within(dialog).getByRole('button', { name: /Copy/ }))).toMatch(/temporary password/);
    const close = within(dialog).getAllByRole('button', { name: 'Close' }).find((b) => b.classList.contains('btn-primary'));
    expect(close.getAttribute('title')).toMatch(/cannot be shown again/);
    fireEvent.click(close);
    await waitFor(() => expect(screen.queryByDisplayValue('Tmp-Abc123456789')).toBeNull());
  });

  it('only admins get the password actions', async () => {
    mocks.auth.isAdmin = false;
    mocks.auth.apiClient = client();
    render(<UsersView />);
    const row = (await screen.findByText('viewer')).closest('tr');
    const actions = within(row).queryByRole('button', { name: 'Actions' });
    if (actions) {
      fireEvent.click(actions);
      expect(screen.queryByRole('menuitem', { name: 'Set Password' })).toBeNull();
      expect(screen.queryByRole('menuitem', { name: 'Reset Password' })).toBeNull();
    }
    mocks.auth.isAdmin = true;
  });
});
