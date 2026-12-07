import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../context/AuthContext';
import { Modal, PasswordInput } from './ui';
import LanguageSelector from './common/LanguageSelector';
import { validateNewPassword, serverMessage, PASSWORD_MAX_LENGTH } from '../utils/password';
import './Login.css';

// The password Switchboard gives the administrator it creates on first startup (Constants.DefaultAdminPassword).
const DEFAULT_ADMIN_PASSWORD = 'password';

// Current + new + confirm, validated 8-256 characters and matching, then PUT {base}/me/password.
export function ChangePasswordForm({ formId, onDone, onSavingChange, autoFocus = false, initialCurrent = '', submitInline = false }) {
  const { t } = useTranslation();
  const { changePassword } = useAuth();
  const [current, setCurrent] = useState(initialCurrent);
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [problems, setProblems] = useState([]);
  const [serverError, setServerError] = useState(null);
  const [saving, setSaving] = useState(false);

  const submit = async (e) => {
    e.preventDefault();
    const found = [];
    if (!current) found.push({ key: 'password.v.currentRequired' });
    found.push(...validateNewPassword(next, confirm));
    setProblems(found);
    setServerError(null);
    if (found.length > 0) return;
    setSaving(true);
    onSavingChange?.(true);
    try {
      await changePassword(current, next);
      onDone?.();
    } catch (err) {
      setServerError(serverMessage(err) || t('changePassword.error'));
    } finally {
      setSaving(false);
      onSavingChange?.(false);
    }
  };

  return (
    <form id={formId} className="login-form" onSubmit={submit} noValidate>
      <div className="form-group">
        <label className="form-label" htmlFor={`${formId}-current`} title={t('password.currentTip')}>
          {t('password.current')}
        </label>
        <PasswordInput
          id={`${formId}-current`}
          value={current}
          onChange={setCurrent}
          title={t('password.currentTip')}
          autoComplete="current-password"
          maxLength={PASSWORD_MAX_LENGTH}
          autoFocus={autoFocus}
          invalid={problems.some((p) => p.key === 'password.v.currentRequired')}
        />
      </div>
      <div className="form-group">
        <label className="form-label" htmlFor={`${formId}-new`} title={t('password.newTip')}>
          {t('password.new')}
        </label>
        <PasswordInput
          id={`${formId}-new`}
          value={next}
          onChange={setNext}
          title={t('password.newTip')}
          maxLength={PASSWORD_MAX_LENGTH}
          invalid={problems.some((p) => p.key.startsWith('password.v.too') || p.key === 'password.v.required')}
        />
        <span className="form-hint">{t('password.policy')}</span>
      </div>
      <div className="form-group">
        <label className="form-label" htmlFor={`${formId}-confirm`} title={t('password.confirmTip')}>
          {t('password.confirm')}
        </label>
        <PasswordInput
          id={`${formId}-confirm`}
          value={confirm}
          onChange={setConfirm}
          title={t('password.confirmTip')}
          maxLength={PASSWORD_MAX_LENGTH}
          invalid={problems.some((p) => p.key === 'password.v.mismatch')}
        />
      </div>
      {(problems.length > 0 || serverError) && (
        <div className="login-error" role="alert" title={t('changePassword.errorTip')}>
          {problems.map((p) => (
            <div key={p.key} className="login-error-message">
              {t(p.key, p.params)}
            </div>
          ))}
          {serverError && <div className="login-error-message">{serverError}</div>}
        </div>
      )}
      {submitInline && (
        <button type="submit" className="btn btn-primary login-button" disabled={saving} title={t('changePassword.submitTip')}>
          {saving ? t('common.saving') : t('changePassword.submit')}
        </button>
      )}
    </form>
  );
}

ChangePasswordForm.propTypes = {
  formId: PropTypes.string.isRequired,
  onDone: PropTypes.func,
  onSavingChange: PropTypes.func,
  autoFocus: PropTypes.bool,
  initialCurrent: PropTypes.string,
  submitInline: PropTypes.bool,
};

// Full-page screen shown instead of the dashboard while the session must change its password (sign-in
// with a temporary password, or any 403 PasswordChangeRequired). Nothing else works until it is done.
export function ForcedPasswordChange() {
  const { t } = useTranslation();
  const { currentUser, signOut } = useAuth();
  return (
    <div className="login-container">
      <div className="login-card">
        <div className="login-header">
          <img src="/logo.png" alt={t('app.name')} title={t('login.logoTip')} className="login-logo" />
          <h1 className="login-title login-title--compact">{t('changePassword.forcedTitle')}</h1>
          <p className="login-subtitle">
            {t('changePassword.forcedIntro', { name: currentUser?.username || currentUser?.email || '' })}
          </p>
        </div>
        <ChangePasswordForm formId="forced-password" autoFocus submitInline />
        <div className="login-footer">
          <button type="button" className="btn btn-secondary login-signout" onClick={signOut} title={t('changePassword.signOutTip')}>
            {t('changePassword.signOut')}
          </button>
        </div>
        <div className="login-language">
          <LanguageSelector compact />
        </div>
      </div>
    </div>
  );
}

// Shown after signing in with the default administrator password. Same card as the forced change, but the
// user may skip it and go straight to the dashboard; the current password is filled in.
export function DefaultPasswordPrompt() {
  const { t } = useTranslation();
  const { skipPasswordChange } = useAuth();
  return (
    <div className="login-container">
      <div className="login-card">
        <div className="login-header">
          <img src="/logo.png" alt={t('app.name')} title={t('login.logoTip')} className="login-logo" />
          <h1 className="login-title login-title--compact">{t('changePassword.defaultTitle')}</h1>
          <p className="login-subtitle">{t('changePassword.defaultIntro')}</p>
        </div>
        <ChangePasswordForm formId="default-password" initialCurrent={DEFAULT_ADMIN_PASSWORD} submitInline />
        <div className="login-footer">
          <button type="button" className="btn btn-secondary login-signout" onClick={skipPasswordChange} title={t('changePassword.skipTip')}>
            {t('changePassword.skip')}
          </button>
        </div>
        <div className="login-language">
          <LanguageSelector compact />
        </div>
      </div>
    </div>
  );
}

// Voluntary change from the top bar user menu (password sessions only).
export function ChangePasswordModal({ open, onClose, onDone }) {
  const { t } = useTranslation();
  const [saving, setSaving] = useState(false);
  return (
    <Modal
      open={open}
      onClose={onClose}
      size="medium"
      title={t('changePassword.title')}
      footer={
        <>
          <button type="button" className="btn btn-secondary" onClick={onClose} title={t('changePassword.cancelTip')}>
            {t('common.cancel')}
          </button>
          <button type="submit" form="change-password" className="btn btn-primary" disabled={saving} title={t('changePassword.submitTip')}>
            {saving ? t('common.saving') : t('changePassword.submit')}
          </button>
        </>
      }
    >
      {open && <ChangePasswordForm formId="change-password" onDone={onDone} onSavingChange={setSaving} autoFocus />}
    </Modal>
  );
}

ChangePasswordModal.propTypes = {
  open: PropTypes.bool,
  onClose: PropTypes.func.isRequired,
  onDone: PropTypes.func,
};
