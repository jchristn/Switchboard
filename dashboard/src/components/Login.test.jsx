import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import Login from './Login';
import { CONNECTION_ERROR_CODES, ApiError, classifyLoginError } from '../utils/api';

const auth = { connect: vi.fn(), signIn: vi.fn(), isLoading: false, error: null, isAuthenticated: false, serverUrl: '', clearError: vi.fn() };
vi.mock('../context/AuthContext', () => ({ useAuth: () => auth }));

const renderLogin = () =>
  render(
    <MemoryRouter>
      <Login />
    </MemoryRouter>
  );

describe('Login', () => {
  beforeEach(() => {
    auth.error = null;
    localStorage.clear();
    auth.connect.mockReset();
    auth.signIn.mockReset();
  });

  it('has tooltips on the fields and buttons', () => {
    localStorage.setItem('switchboard_login_mode', 'token');
    renderLogin();
    expect(screen.getByLabelText('Server URL').title).toBeTruthy();
    expect(screen.getByLabelText('Bearer token').title).toBeTruthy();
    expect(screen.getByLabelText('Show token').title).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Connect' }).title).toBeTruthy();
  });

  it('shows a different, specific message for every failure code', () => {
    const seen = new Set();
    for (const code of Object.values(CONNECTION_ERROR_CODES)) {
      auth.error = { code, status: 0, detail: '' };
      const { container, unmount } = renderLogin();
      const box = container.querySelector('.login-error');
      expect(box.getAttribute('data-error-code')).toBe(code);
      const text = box.querySelector('.login-error-message').textContent;
      expect(text).not.toMatch(/^login\.errors/);
      expect(box.title).toBeTruthy();
      seen.add(text);
      unmount();
    }
    expect(seen.size).toBe(Object.values(CONNECTION_ERROR_CODES).length);
  });

  it('explains a wrong token and shows the HTTP status and server detail', () => {
    auth.error = { code: 'unauthorized', status: 401, detail: 'Your authentication material was not accepted.' };
    renderLogin();
    expect(screen.getByText('Token not accepted')).toBeTruthy();
    expect(screen.getByText('HTTP 401')).toBeTruthy();
    expect(screen.getByText('Your authentication material was not accepted.')).toBeTruthy();
  });

  it('falls back to the generic message for an unknown code', () => {
    auth.error = { code: 'bogus' };
    const { container } = renderLogin();
    expect(container.querySelector('.login-error').getAttribute('data-error-code')).toBe('unexpected');
  });

  it('defaults to email and password sign-in and calls signIn', async () => {
    auth.signIn.mockResolvedValue({ ok: true, mustChangePassword: false });
    renderLogin();
    const mode = screen.getByRole('radio', { name: 'Email & password' });
    expect(mode.getAttribute('aria-checked')).toBe('true');
    expect(mode.closest('[title]')).toBeTruthy();
    expect(screen.queryByLabelText('Bearer token')).toBeNull();
    fireEvent.change(screen.getByLabelText('Server URL'), { target: { value: 'http://gw:8000' } });
    fireEvent.change(screen.getByLabelText('Email or username'), { target: { value: ' ada ' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'pass word' } });
    for (const el of [screen.getByLabelText('Email or username'), screen.getByLabelText('Password')]) expect(el.title).toBeTruthy();
    const submit = screen.getByRole('button', { name: 'Sign in' });
    expect(submit.title).toMatch(/session/);
    fireEvent.click(submit);
    await waitFor(() => expect(auth.signIn).toHaveBeenCalledWith('http://gw:8000', 'ada', 'pass word'));
    expect(auth.connect).not.toHaveBeenCalled();
  });

  it('switches to token sign-in and remembers the choice', () => {
    renderLogin();
    fireEvent.click(screen.getByRole('radio', { name: 'Access token' }));
    expect(localStorage.getItem('switchboard_login_mode')).toBe('token');
    expect(screen.getByLabelText('Bearer token')).toBeTruthy();
    expect(screen.queryByLabelText('Email or username')).toBeNull();
    fireEvent.click(screen.getByRole('radio', { name: 'Email & password' }));
    expect(localStorage.getItem('switchboard_login_mode')).toBe('password');
  });

  it.each([
    ['invalidCredentials', 401, 'Sign-in failed'],
    ['accountInactive', 403, 'Account not allowed to sign in'],
    ['rateLimited', 429, 'Too many attempts'],
  ])('shows the specific %s message for a password sign-in', (code, status, title) => {
    localStorage.setItem('switchboard_login_mode', 'password');
    auth.error = { code, status, detail: code === 'rateLimited' ? 'Retry-After: 30' : '' };
    const { container } = renderLogin();
    expect(container.querySelector('.login-error').getAttribute('data-error-code')).toBe(code);
    expect(screen.getByText(title)).toBeTruthy();
    expect(screen.getByText(`HTTP ${status}`)).toBeTruthy();
  });
});

describe('classifyLoginError', () => {
  it('maps 401, 403 and 429 from POST /login to specific codes', () => {
    expect(classifyLoginError(new ApiError(401, { description: 'nope' }))).toMatchObject({ code: 'invalidCredentials', status: 401, detail: 'nope' });
    expect(classifyLoginError(new ApiError(403, null))).toMatchObject({ code: 'accountInactive', status: 403 });
    const throttled = new ApiError(429, null);
    throttled.retryAfter = '30';
    expect(classifyLoginError(throttled)).toMatchObject({ code: 'rateLimited', status: 429, detail: 'Retry-After: 30', retryAfter: '30' });
  });

  it('falls back to the connection classifier for everything else', () => {
    expect(classifyLoginError(new TypeError('Failed to fetch'), { serverUrl: 'http://gw:8000' }).code).toBe('network');
    expect(classifyLoginError(new ApiError(500, null)).code).toBe('serverError');
  });
});
