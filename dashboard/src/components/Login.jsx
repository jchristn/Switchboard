import { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import PropTypes from 'prop-types';
import { useAuth } from '../context/AuthContext';
import { CONNECTION_ERROR_CODES } from '../utils/api';
import { defaultServerUrl } from '../utils/serverUrl';
import LanguageSelector from './common/LanguageSelector';
import { PasswordInput, Segmented } from './ui';
import './Login.css';

const MODE_KEY = 'switchboard_login_mode';
export const LOGIN_MODES = Object.freeze({ TOKEN: 'token', PASSWORD: 'password' });

function readMode() {
  try {
    // Email and password is the default; the token form is shown only if it was the last one used.
    return localStorage.getItem(MODE_KEY) === LOGIN_MODES.TOKEN ? LOGIN_MODES.TOKEN : LOGIN_MODES.PASSWORD;
  } catch {
    return LOGIN_MODES.PASSWORD;
  }
}

// Known codes from classifyConnectionError; anything else falls back to the generic message.
const KNOWN_CODES = new Set(Object.values(CONNECTION_ERROR_CODES));

function LoginError({ error }) {
  const { t } = useTranslation();
  const code = KNOWN_CODES.has(error?.code) ? error.code : CONNECTION_ERROR_CODES.UNEXPECTED;
  const status = error?.status || 0;
  return (
    <div className="login-error" role="alert" data-error-code={code} title={t(`login.errors.${code}Tip`)}>
      <div className="login-error-title">{t(`login.errors.${code}Title`)}</div>
      <div className="login-error-message">{t(`login.errors.${code}`, { status, retryAfter: error?.retryAfter || '' })}</div>
      {/* A browser network error is most often a CORS block from a gateway listener, the v6 server URL. */}
      {code === CONNECTION_ERROR_CODES.NETWORK && (
        <div className="login-error-hint" title={t('login.errors.managementPortHintTip')}>
          {t('login.errors.managementPortHint')}
        </div>
      )}
      {(status > 0 || error?.detail) && (
        <div className="login-error-detail" title={t('login.errors.detailTip')}>
          {status > 0 && <span>{t('login.errors.httpStatus', { status })}</span>}
          {status > 0 && error?.detail && <span> · </span>}
          {error?.detail && <span>{error.detail}</span>}
        </div>
      )}
    </div>
  );
}

LoginError.propTypes = {
  error: PropTypes.shape({
    code: PropTypes.string,
    status: PropTypes.number,
    detail: PropTypes.string,
    retryAfter: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  }).isRequired,
};

function Login() {
  const navigate = useNavigate();
  const { t } = useTranslation();
  const {
    connect,
    signIn,
    isLoading,
    error,
    isAuthenticated,
    serverUrl: savedUrl,
    serverUrlNotice,
    dismissServerUrlNotice,
    clearError,
  } = useAuth();

  const [serverUrl, setServerUrl] = useState(() => savedUrl || defaultServerUrl());
  const [mode, setModeState] = useState(readMode);
  const [token, setToken] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');

  useEffect(() => {
    if (isAuthenticated) navigate('/dashboard');
  }, [isAuthenticated, navigate]);

  const setMode = (next) => {
    setModeState(next);
    if (error) clearError();
    try {
      localStorage.setItem(MODE_KEY, next);
    } catch {
      /* storage unavailable */
    }
  };

  const handleSubmit = async (e) => {
    e.preventDefault();
    if (mode === LOGIN_MODES.PASSWORD) {
      // A session that must change its password lands on the change-password screen (ProtectedRoute).
      const result = await signIn(serverUrl.trim(), username.trim(), password);
      if (result?.ok) navigate('/dashboard');
      return;
    }
    const success = await connect(serverUrl.trim(), token.trim());
    if (success) navigate('/dashboard');
  };

  const editing = (setter) => (value) => {
    setter(value);
    if (error) clearError();
  };

  return (
    <div className="login-container">
      <div className="login-card">
        <div className="login-header login-header--inline">
          <img src="/logo.png" alt={t('app.name')} title={t('login.logoTip')} className="login-logo" />
          <h1 className="login-title" title={t('login.title')}>{t('app.name')}</h1>
        </div>

        {serverUrlNotice && (
          <div className="login-notice" role="status" title={t('login.serverUrlMovedTip')}>
            <span className="login-notice-text">
              {t('login.serverUrlMoved', { from: serverUrlNotice.from, to: serverUrlNotice.to })}
            </span>
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              onClick={dismissServerUrlNotice}
              title={t('login.dismissNoticeTip')}
            >
              {t('login.dismissNotice')}
            </button>
          </div>
        )}

        <form className="login-form" onSubmit={handleSubmit}>
          <div className="form-group">
            <label className="form-label" htmlFor="serverUrl" title={t('login.serverUrlTip')}>
              {t('login.serverUrl')}
            </label>
            <input
              id="serverUrl"
              type="url"
              className="form-input"
              placeholder={defaultServerUrl()}
              value={serverUrl}
              onChange={(e) => {
                setServerUrl(e.target.value);
                if (error) clearError();
              }}
              title={t('login.serverUrlTip')}
              required
            />
          </div>

          <Segmented
            className="login-mode"
            ariaLabel={t('login.mode')}
            title={t('login.modeTip')}
            value={mode}
            onChange={setMode}
            options={[
              { value: LOGIN_MODES.PASSWORD, label: t('login.modePassword'), title: t('login.modePasswordTip') },
              { value: LOGIN_MODES.TOKEN, label: t('login.modeToken'), title: t('login.modeTokenTip') },
            ]}
          />

          {mode === LOGIN_MODES.TOKEN ? (
            <div className="form-group">
              <label className="form-label" htmlFor="token" title={t('login.tokenTip')}>
                {t('login.token')}
              </label>
              <PasswordInput
                id="token"
                value={token}
                onChange={editing(setToken)}
                title={t('login.tokenTip')}
                autoComplete="off"
                required
                showLabel={t('login.showToken')}
                hideLabel={t('login.hideToken')}
                showTip={t('login.showTokenTip')}
                hideTip={t('login.hideTokenTip')}
              />
            </div>
          ) : (
            <>
              <div className="form-group">
                <label className="form-label" htmlFor="username" title={t('login.usernameTip')}>
                  {t('login.username')}
                </label>
                <input
                  id="username"
                  type="text"
                  inputMode="email"
                  className="form-input"
                  value={username}
                  onChange={(e) => editing(setUsername)(e.target.value)}
                  title={t('login.usernameTip')}
                  autoComplete="username"
                  autoCapitalize="none"
                  spellCheck={false}
                  required
                />
              </div>
              <div className="form-group">
                <label className="form-label" htmlFor="password" title={t('login.passwordTip')}>
                  {t('login.password')}
                </label>
                <PasswordInput
                  id="password"
                  value={password}
                  onChange={editing(setPassword)}
                  title={t('login.passwordTip')}
                  autoComplete="current-password"
                  required
                />
              </div>
            </>
          )}

          {error && <LoginError error={error} />}

          <button
            type="submit"
            className="btn btn-primary login-button"
            disabled={isLoading}
            title={
              isLoading
                ? t('login.connectingTip')
                : mode === LOGIN_MODES.PASSWORD
                  ? t('login.signInTip')
                  : t('login.connectTip')
            }
          >
            {isLoading ? t('login.connecting') : mode === LOGIN_MODES.PASSWORD ? t('login.signIn') : t('login.connect')}
          </button>
        </form>

        <div className="login-footer">
          <p title={t('login.subtitleTip')}>{t('login.subtitle')}</p>
        </div>

        <div className="login-language">
          <LanguageSelector compact />
        </div>
      </div>
    </div>
  );
}

export default Login;
