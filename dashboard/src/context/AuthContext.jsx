import { createContext, useContext, useState, useCallback, useEffect } from 'react';
import PropTypes from 'prop-types';
import {
  ApiClient,
  classifyConnectionError,
  classifyLoginError,
  checkServerUrl,
  ConnectionError,
  CONNECTION_ERROR_CODES,
} from '../utils/api';
import { SERVER_KEY, migrateStoredServerUrl, readServerUrlNotice, clearServerUrlNotice } from '../utils/serverUrl';

const AuthContext = createContext(null);

const TOKEN_KEY = 'switchboard_token';
// 'token' (a bearer token pasted on the login page) or 'session' (a password sign-in). A session token is
// stored under TOKEN_KEY exactly like a pasted token; the method decides whether sign-out also revokes it.
const METHOD_KEY = 'switchboard_auth_method';

export const AUTH_METHODS = Object.freeze({ TOKEN: 'token', SESSION: 'session' });

// Administrator rights of the signed-in identity. A read-only credential of an administrator cannot write (7.5.0).
function canAdminister(me) {
  return me?.isAdmin === true && me?.isReadOnly !== true;
}

function readStorage(key) {
  try {
    return localStorage.getItem(key) || '';
  } catch {
    return '';
  }
}

export function AuthProvider({ children }) {
  // The one-time pre-v7 migration runs before the saved URL is read (see migrateStoredServerUrl).
  const [serverUrl, setServerUrl] = useState(() => {
    migrateStoredServerUrl();
    return readStorage(SERVER_KEY);
  });
  // { from, to } after the migration moved the saved URL to the management port, until dismissed or signed in.
  const [serverUrlNotice, setServerUrlNotice] = useState(() => readServerUrlNotice());
  const [token, setToken] = useState(() => readStorage(TOKEN_KEY));
  const [authMethod, setAuthMethod] = useState(() => readStorage(METHOD_KEY) || AUTH_METHODS.TOKEN);
  const [isAuthenticated, setIsAuthenticated] = useState(false);
  const [isLoading, setIsLoading] = useState(false);
  // True while we restore a stored session on first load, so routes don't flash the login screen.
  const [isRestoring, setIsRestoring] = useState(true);
  const [error, setError] = useState(null);
  const [apiClient, setApiClient] = useState(null);
  const [currentUser, setCurrentUser] = useState(null);
  const [isAdmin, setIsAdmin] = useState(false);
  // While true the user may only change their password (or sign out); every other call returns
  // 403 PasswordChangeRequired. The protected routes show the change-password screen instead.
  const [mustChangePassword, setMustChangePassword] = useState(false);
  // True after signing in with the default administrator password: the dashboard suggests a change, which the
  // user may skip. Nothing is blocked on the server.
  const [usingDefaultPassword, setUsingDefaultPassword] = useState(false);

  const applySession = useCallback(async (client, { method, fallbackUser = null, mustChange = false } = {}) => {
    let user = null;
    try {
      user = await client.getMe();
    } catch {
      user = null;
    }
    const me = user || fallbackUser;
    setCurrentUser(me);
    setIsAdmin(canAdminister(me));
    setMustChangePassword(mustChange || me?.mustChangePassword === true);
    if (method) setAuthMethod(method);
    else if (me?.authMethod === 'Session') setAuthMethod(AUTH_METHODS.SESSION);
    setApiClient(client);
    setIsAuthenticated(true);
  }, []);

  const clearError = useCallback(() => setError(null), []);

  const dismissServerUrlNotice = useCallback(() => {
    clearServerUrlNotice();
    setServerUrlNotice(null);
  }, []);

  const disconnect = useCallback(() => {
    try {
      localStorage.removeItem(TOKEN_KEY);
      localStorage.removeItem(METHOD_KEY);
    } catch {
      /* storage unavailable */
    }
    setToken('');
    setAuthMethod(AUTH_METHODS.TOKEN);
    setIsAuthenticated(false);
    setApiClient(null);
    setCurrentUser(null);
    setIsAdmin(false);
    setMustChangePassword(false);
    setUsingDefaultPassword(false);
  }, []);

  const remember = useCallback((url, authToken, method) => {
    try {
      localStorage.setItem(SERVER_KEY, url);
      localStorage.setItem(TOKEN_KEY, authToken);
      localStorage.setItem(METHOD_KEY, method);
    } catch {
      /* storage unavailable: the session lasts for this tab only */
    }
    setServerUrl(url);
    setToken(authToken);
    clearServerUrlNotice();
    setServerUrlNotice(null);
  }, []);

  // Token sign-in: probe the management API with the pasted bearer token.
  const connect = useCallback(
    async (url, authToken) => {
      setIsLoading(true);
      setError(null);
      try {
        const client = new ApiClient(url, authToken);
        await client.validateConnection();
        remember(url, authToken, AUTH_METHODS.TOKEN);
        await applySession(client, { method: AUTH_METHODS.TOKEN });
        return true;
      } catch (err) {
        // A ConnectionError: { code, status, detail }. Login maps code to login.errors.<code>.
        const classified = classifyConnectionError(err, { serverUrl: url });
        setError({ code: classified.code, status: classified.status, detail: classified.detail });
        return false;
      } finally {
        setIsLoading(false);
      }
    },
    [applySession, remember]
  );

  // Password sign-in: POST /login with a username or email, then use the returned session token as the
  // bearer token. Resolves to { ok, mustChangePassword }.
  const signIn = useCallback(
    async (url, username, password) => {
      setIsLoading(true);
      setError(null);
      try {
        const urlProblem = checkServerUrl(url);
        if (urlProblem) throw new ConnectionError(urlProblem);
        const result = await new ApiClient(url, null).login(username, password);
        if (!result || typeof result !== 'object' || !result.token) {
          throw new ConnectionError(CONNECTION_ERROR_CODES.NOT_SWITCHBOARD, { status: 200 });
        }
        const client = new ApiClient(url, result.token);
        remember(url, result.token, AUTH_METHODS.SESSION);
        const mustChange = result.mustChangePassword === true;
        await applySession(client, { method: AUTH_METHODS.SESSION, fallbackUser: result.user || null, mustChange });
        setUsingDefaultPassword(result.usingDefaultPassword === true);
        return { ok: true, mustChangePassword: mustChange };
      } catch (err) {
        const classified = classifyLoginError(err, { serverUrl: url });
        setError({
          code: classified.code,
          status: classified.status,
          detail: classified.detail,
          retryAfter: classified.retryAfter || null,
        });
        return { ok: false, mustChangePassword: false };
      } finally {
        setIsLoading(false);
      }
    },
    [applySession, remember]
  );

  // Sign out. A password session is also revoked on the server (POST /logout); a pasted token is only
  // forgotten locally, since it belongs to a credential that other clients may still use.
  const signOut = useCallback(async () => {
    if (authMethod === AUTH_METHODS.SESSION && apiClient) {
      try {
        await apiClient.logout();
      } catch {
        /* the session may already be gone; sign out locally regardless */
      }
    }
    disconnect();
  }, [authMethod, apiClient, disconnect]);

  // Change the signed-in session user's own password (PUT /me/password), then refresh /me.
  const changePassword = useCallback(
    async (currentPassword, newPassword) => {
      if (!apiClient) throw new Error('Not signed in');
      await apiClient.changeMyPassword(currentPassword, newPassword);
      setMustChangePassword(false);
      setUsingDefaultPassword(false);
      try {
        const me = await apiClient.getMe();
        if (me) {
          setCurrentUser(me);
          setIsAdmin(canAdminister(me));
          setMustChangePassword(me.mustChangePassword === true);
        }
      } catch {
        /* keep the current identity */
      }
    },
    [apiClient]
  );

  // Restore a stored session on first mount. A pasted token is validated against /health; a password
  // session is checked with /me, the one read a session that must change its password may still make.
  useEffect(() => {
    let cancelled = false;
    (async () => {
      if (serverUrl && token) {
        try {
          const client = new ApiClient(serverUrl, token);
          if (authMethod === AUTH_METHODS.SESSION) {
            const me = await client.getMe();
            if (!cancelled && me) {
              setCurrentUser(me);
              setIsAdmin(canAdminister(me));
              setMustChangePassword(me.mustChangePassword === true);
              setApiClient(client);
              setIsAuthenticated(true);
            }
          } else if (await client.validateToken()) {
            if (!cancelled) await applySession(client, { method: AUTH_METHODS.TOKEN });
          }
        } catch {
          /* fall through to unauthenticated */
        }
      }
      if (!cancelled) setIsRestoring(false);
    })();
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // A 401 anywhere means the session is dead, so drop it.
  useEffect(() => {
    const handler = () => disconnect();
    window.addEventListener('auth:unauthorized', handler);
    return () => window.removeEventListener('auth:unauthorized', handler);
  }, [disconnect]);

  // A 403 PasswordChangeRequired anywhere sends the user to the change-password screen.
  useEffect(() => {
    const handler = () => setMustChangePassword(true);
    window.addEventListener('auth:passwordChangeRequired', handler);
    return () => window.removeEventListener('auth:passwordChangeRequired', handler);
  }, []);

  const value = {
    serverUrl,
    serverUrlNotice,
    dismissServerUrlNotice,
    token,
    authMethod,
    isSession: authMethod === AUTH_METHODS.SESSION,
    isAuthenticated,
    isLoading,
    isRestoring,
    error,
    apiClient,
    currentUser,
    isAdmin,
    mustChangePassword,
    usingDefaultPassword,
    skipPasswordChange: () => setUsingDefaultPassword(false),
    connect,
    signIn,
    signOut,
    changePassword,
    disconnect,
    clearError,
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

AuthProvider.propTypes = {
  children: PropTypes.node.isRequired,
};

export function useAuth() {
  const context = useContext(AuthContext);
  if (!context) {
    throw new Error('useAuth must be used within an AuthProvider');
  }
  return context;
}

export default AuthContext;
