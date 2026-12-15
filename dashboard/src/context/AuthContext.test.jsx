import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { AuthProvider, useAuth } from './AuthContext';
import { ForcedPasswordChange, DefaultPasswordPrompt, ChangePasswordForm } from '../components/ChangePassword';
import { tipOf } from '../test/tooltip';

// Routes fetch calls by "METHOD /path" (path after /_sb/v1.0) to canned responses.
function routeFetch(routes) {
  global.fetch = vi.fn(async (url, opts = {}) => {
    const path = new URL(url).pathname.replace('/_sb/v1.0', '');
    const key = `${opts.method || 'GET'} ${path}`;
    const r = routes[key];
    if (!r) return { ok: false, status: 404, text: async () => '' };
    const { status = 200, body = null } = typeof r === 'function' ? r(opts) : r;
    return { ok: status < 400, status, headers: new Headers(), text: async () => (body == null ? '' : JSON.stringify(body)) };
  });
  return global.fetch;
}
const calls = (key) =>
  global.fetch.mock.calls.filter(([url, opts = {}]) => `${opts.method || 'GET'} ${new URL(url).pathname.replace('/_sb/v1.0', '')}` === key);

let auth;
function Probe() {
  auth = useAuth();
  return null;
}
const renderAuth = (extra = null) =>
  render(
    <AuthProvider>
      <Probe />
      {extra}
    </AuthProvider>
  );

const ME = { GUID: 'u1', Username: 'ada', Email: 'ada@example.com', IsAdmin: false, AuthMethod: 'Session', MustChangePassword: false };

beforeEach(() => {
  localStorage.clear();
  auth = null;
});

describe('password sign-in', () => {
  it('stores the session token like a bearer token and uses it for later calls', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-1', ExpiresUtc: '2026-12-05T00:00:00Z', MustChangePassword: false, User: ME } },
      'GET /me': { body: ME },
    });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    let result;
    await act(async () => {
      result = await auth.signIn('http://gw:8000', 'ada', 'correct horse');
    });
    expect(result).toEqual({ ok: true, mustChangePassword: false });
    expect(localStorage.getItem('switchboard_token')).toBe('sess-1');
    expect(localStorage.getItem('switchboard_auth_method')).toBe('session');
    expect(auth.isSession).toBe(true);
    expect(auth.currentUser.username).toBe('ada');
    const [, meOpts] = calls('GET /me')[0];
    expect(meOpts.headers.Authorization).toBe('Bearer sess-1');
  });

  it('shows a read-only credential of an administrator as read-only', async () => {
    const admin = { ...ME, IsAdmin: true };
    routeFetch({ 'POST /login': { body: { Token: 'sess-1', User: admin } }, 'GET /me': { body: { ...admin, IsReadOnly: true } } });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'ada', 'correct horse');
    });
    expect(auth.isAdmin).toBe(false);
  });

  it('reports a wrong password as invalidCredentials and stays signed out', async () => {
    routeFetch({ 'POST /login': { status: 401, body: { Error: 'AuthenticationFailed', Description: 'The username or password is incorrect.' } } });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'ada', 'nope');
    });
    expect(auth.isAuthenticated).toBe(false);
    expect(auth.error).toMatchObject({ code: 'invalidCredentials', status: 401 });
    expect(localStorage.getItem('switchboard_token')).toBeNull();
  });

  it('signs a session out on the server with POST /logout', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-1', MustChangePassword: false, User: ME } },
      'GET /me': { body: ME },
      'POST /logout': { status: 204 },
    });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'ada', 'pw-123456');
    });
    await act(async () => {
      await auth.signOut();
    });
    expect(calls('POST /logout')).toHaveLength(1);
    expect(auth.isAuthenticated).toBe(false);
    expect(localStorage.getItem('switchboard_token')).toBeNull();
  });

  it('does not call /logout for a pasted bearer token', async () => {
    routeFetch({ 'GET /health': { body: { Status: 'Healthy' } }, 'GET /me': { body: { ...ME, AuthMethod: 'Admin', IsAdmin: true } } });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.connect('http://gw:8000', 'admin-token');
    });
    await act(async () => {
      await auth.signOut();
    });
    expect(calls('POST /logout')).toHaveLength(0);
    expect(auth.isAuthenticated).toBe(false);
  });
});

describe('forced password change', () => {
  it('sign-in with a temporary password requires a change, then PUT /me/password clears it', async () => {
    let mustChange = true;
    routeFetch({
      'POST /login': { body: { Token: 'sess-2', MustChangePassword: true, User: { ...ME, MustChangePassword: true } } },
      'GET /me': () => ({ body: { ...ME, MustChangePassword: mustChange } }),
      'PUT /me/password': (opts) => {
        const body = JSON.parse(opts.body);
        if (body.CurrentPassword !== 'Temp-123456') return { status: 400, body: { Description: 'The current password is incorrect.' } };
        mustChange = false;
        return { status: 204 };
      },
    });
    renderAuth(<Gate />);
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    let result;
    await act(async () => {
      result = await auth.signIn('http://gw:8000', 'ada', 'Temp-123456');
    });
    expect(result).toEqual({ ok: true, mustChangePassword: true });
    expect(screen.getByText('Choose a new password')).toBeInTheDocument();

    const fill = (current, next, confirm) => {
      fireEvent.change(screen.getByLabelText('Current password'), { target: { value: current } });
      fireEvent.change(screen.getByLabelText('New password'), { target: { value: next } });
      fireEvent.change(screen.getByLabelText('Confirm new password'), { target: { value: confirm } });
      fireEvent.click(screen.getByRole('button', { name: 'Change password' }));
    };

    // Client validation first: nothing is sent.
    fill('Temp-123456', 'short', 'short');
    expect(await screen.findByRole('alert')).toHaveTextContent(/at least 8/);
    expect(calls('PUT /me/password')).toHaveLength(0);

    // The server's description is shown, and a 400 keeps the session.
    fill('wrong-current', 'brand-new-pass', 'brand-new-pass');
    expect(await screen.findByText('The current password is incorrect.')).toBeInTheDocument();
    expect(auth.isAuthenticated).toBe(true);

    fill('Temp-123456', 'brand-new-pass', 'brand-new-pass');
    await waitFor(() => expect(screen.getByText('dashboard')).toBeInTheDocument());
    expect(auth.mustChangePassword).toBe(false);
    expect(JSON.parse(calls('PUT /me/password').at(-1)[1].body)).toEqual({ CurrentPassword: 'Temp-123456', NewPassword: 'brand-new-pass' });
  });

  it('a 403 PasswordChangeRequired from any call routes to the change screen', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-3', MustChangePassword: false, User: ME } },
      'GET /me': { body: ME },
      'GET /origins': { status: 403, body: { Error: 'PasswordChangeRequired', Description: 'Change your password first.' } },
    });
    renderAuth(<Gate />);
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'ada', 'pw-123456');
    });
    expect(screen.getByText('dashboard')).toBeInTheDocument();
    await act(async () => {
      await auth.apiClient.enumerateOrigins().catch(() => {});
    });
    expect(auth.mustChangePassword).toBe(true);
    expect(screen.getByText('Choose a new password')).toBeInTheDocument();
    // Every control on the screen explains itself.
    const untitled = [...document.querySelectorAll('input, button, label')].filter((el) => !tipOf(el));
    expect(untitled.map((el) => el.outerHTML.slice(0, 80))).toEqual([]);
  });

  it('the change form is reusable without the submit button (modal footer submits it)', () => {
    routeFetch({});
    renderAuth(<ChangePasswordForm formId="change-password" />);
    expect(screen.queryByRole('button', { name: 'Change password' })).toBeNull();
    expect(screen.getByLabelText('Current password')).toHaveAttribute('autocomplete', 'current-password');
  });
});

function Gate() {
  const { mustChangePassword, usingDefaultPassword, isAuthenticated } = useAuth();
  if (!isAuthenticated) return null;
  if (mustChangePassword) return <ForcedPasswordChange />;
  return usingDefaultPassword ? <DefaultPasswordPrompt /> : <span>dashboard</span>;
}

describe('default password prompt', () => {
  const ADMIN = { ...ME, Username: 'admin', Email: 'admin@switchboard', IsAdmin: true };

  it('suggests a change after signing in with the default password, and Skip goes to the dashboard', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-d', MustChangePassword: false, UsingDefaultPassword: true, User: ADMIN } },
      'GET /me': { body: ADMIN },
    });
    renderAuth(<Gate />);
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'admin@switchboard', 'password');
    });
    expect(screen.getByText('Change the default password')).toBeInTheDocument();
    expect(screen.getByLabelText('Current password')).toHaveValue('password');
    expect(auth.mustChangePassword).toBe(false);
    const untitled = [...document.querySelectorAll('input, button, label')].filter((el) => !tipOf(el));
    expect(untitled.map((el) => el.outerHTML.slice(0, 80))).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Skip for now' }));
    expect(screen.getByText('dashboard')).toBeInTheDocument();
    expect(auth.usingDefaultPassword).toBe(false);
    expect(calls('PUT /me/password')).toHaveLength(0);
  });

  it('changing the password from the prompt goes to the dashboard', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-e', MustChangePassword: false, UsingDefaultPassword: true, User: ADMIN } },
      'GET /me': { body: ADMIN },
      'PUT /me/password': { status: 204 },
    });
    renderAuth(<Gate />);
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'admin', 'password');
    });
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'a-better-password' } });
    fireEvent.change(screen.getByLabelText('Confirm new password'), { target: { value: 'a-better-password' } });
    fireEvent.click(screen.getByRole('button', { name: 'Change password' }));
    await waitFor(() => expect(screen.getByText('dashboard')).toBeInTheDocument());
    expect(JSON.parse(calls('PUT /me/password')[0][1].body)).toEqual({ CurrentPassword: 'password', NewPassword: 'a-better-password' });
  });

  it('an ordinary sign-in shows no prompt', async () => {
    routeFetch({
      'POST /login': { body: { Token: 'sess-f', MustChangePassword: false, UsingDefaultPassword: false, User: ME } },
      'GET /me': { body: ME },
    });
    renderAuth(<Gate />);
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    await act(async () => {
      await auth.signIn('http://gw:8000', 'ada', 'correct horse');
    });
    expect(screen.getByText('dashboard')).toBeInTheDocument();
  });
});

describe('pre-v7 server URL migration', () => {
  it('moves a saved port 8000 URL to 9000 before restoring the session, and the notice can be dismissed', async () => {
    localStorage.setItem('switchboard_server_url', 'http://myhost:8000');
    localStorage.setItem('switchboard_token', 'tok');
    routeFetch({ 'GET /health': { body: { Status: 'Healthy' } }, 'GET /me': { body: ME } });
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    expect(auth.serverUrl).toBe('http://myhost:9000');
    expect(auth.serverUrlNotice).toEqual({ from: 'http://myhost:8000', to: 'http://myhost:9000' });
    expect(global.fetch).toHaveBeenCalled();
    expect(global.fetch.mock.calls.every(([url]) => url.startsWith('http://myhost:9000/'))).toBe(true);
    act(() => auth.dismissServerUrlNotice());
    expect(auth.serverUrlNotice).toBeNull();
    expect(localStorage.getItem('switchboard_server_url_notice')).toBeNull();
  });

  it('clears the notice after a successful sign-in and does not migrate again', async () => {
    localStorage.setItem('switchboard_server_url', 'http://localhost:8000');
    routeFetch({
      'POST /login': { body: { Token: 'sess-m', MustChangePassword: false, User: ME } },
      'GET /me': { body: ME },
    });
    const { unmount } = renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    expect(auth.serverUrlNotice).not.toBeNull();
    await act(async () => {
      await auth.signIn('http://localhost:8000', 'ada', 'correct horse');
    });
    expect(auth.serverUrlNotice).toBeNull();
    unmount();
    // The user chose port 8000 deliberately after the migration ran; it is kept.
    renderAuth();
    await waitFor(() => expect(auth.isRestoring).toBe(false));
    expect(auth.serverUrl).toBe('http://localhost:8000');
    expect(auth.serverUrlNotice).toBeNull();
  });
});
