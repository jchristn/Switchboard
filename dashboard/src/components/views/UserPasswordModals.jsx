import { useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Modal, ConfirmModal, PasswordInput, SecretField } from '../ui';
import { validateNewPassword, serverMessage, PASSWORD_MAX_LENGTH } from '../../utils/password';
import './ResourceViews.css';

// Admin: set a user's password. New password + confirm (both revealable), validated 8-256 characters and
// matching, with an optional "must change at next sign-in". PUT {base}/users/{guid}/password.
export function SetPasswordModal({ user, apiClient, onClose, onDone }) {
  const { t } = useTranslation();
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [mustChange, setMustChange] = useState(true);
  const [problems, setProblems] = useState([]);
  const [serverError, setServerError] = useState(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    setPassword('');
    setConfirm('');
    setMustChange(true);
    setProblems([]);
    setServerError(null);
  }, [user]);

  const submit = async (e) => {
    e.preventDefault();
    const found = validateNewPassword(password, confirm);
    setProblems(found);
    setServerError(null);
    if (found.length > 0) return;
    setSaving(true);
    try {
      await apiClient.setUserPassword(user.guid, { password, mustChangePassword: mustChange });
      onDone?.();
    } catch (err) {
      setServerError(serverMessage(err) || t('users.setPasswordError'));
    } finally {
      setSaving(false);
    }
  };

  return (
    <Modal
      open={!!user}
      onClose={onClose}
      size="medium"
      title={t('users.setPasswordTitle')}
      footer={
        <>
          <button type="button" className="btn btn-secondary" onClick={onClose} title={t('users.setPasswordCancelTip')}>
            {t('common.cancel')}
          </button>
          <button type="submit" form="set-password-form" className="btn btn-primary" disabled={saving} title={t('users.setPasswordSubmitTip')}>
            {saving ? t('common.saving') : t('users.setPasswordSubmit')}
          </button>
        </>
      }
    >
      {user && (
        <form id="set-password-form" onSubmit={submit} noValidate>
          <p className="rv-modal-intro">{t('users.setPasswordIntro', { name: user.username })}</p>
          <div className="form-group">
            <label className="form-label" htmlFor="sp-new" title={t('password.newTip')}>
              {t('password.new')}
            </label>
            <PasswordInput
              id="sp-new"
              value={password}
              onChange={setPassword}
              title={t('password.newTip')}
              maxLength={PASSWORD_MAX_LENGTH}
              invalid={problems.some((p) => p.key !== 'password.v.mismatch')}
              autoFocus
            />
            <span className="form-hint">{t('password.policy')}</span>
          </div>
          <div className="form-group">
            <label className="form-label" htmlFor="sp-confirm" title={t('password.confirmTip')}>
              {t('password.confirm')}
            </label>
            <PasswordInput
              id="sp-confirm"
              value={confirm}
              onChange={setConfirm}
              title={t('password.confirmTip')}
              maxLength={PASSWORD_MAX_LENGTH}
              invalid={problems.some((p) => p.key === 'password.v.mismatch')}
            />
          </div>
          <div className="form-group">
            <label className="rv-check" title={t('users.mustChangeNextTip')}>
              <input
                type="checkbox"
                title={t('users.mustChangeNextTip')}
                checked={mustChange}
                onChange={(e) => setMustChange(e.target.checked)}
              />
              <span>{t('users.mustChangeNext')}</span>
            </label>
          </div>
          {(problems.length > 0 || serverError) && (
            <ul className="rv-form-errors" role="alert">
              {problems.map((p) => (
                <li key={p.key}>{t(p.key, p.params)}</li>
              ))}
              {serverError && <li>{serverError}</li>}
            </ul>
          )}
        </form>
      )}
    </Modal>
  );
}

SetPasswordModal.propTypes = {
  user: PropTypes.object,
  apiClient: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onDone: PropTypes.func,
};

// Admin: reset a user's password. Confirms first (a temporary password is generated, sessions end, and the
// user must change it at next sign-in), then shows the temporary password once with a copy button.
// POST {base}/users/{guid}/password/reset.
export function ResetPasswordFlow({ user, apiClient, onClose, onDone, onError }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [temporary, setTemporary] = useState(null);

  const confirm = async () => {
    setBusy(true);
    try {
      const result = await apiClient.resetUserPassword(user.guid);
      setTemporary({ username: user.username, password: result?.temporaryPassword || '' });
      onDone?.();
    } catch (err) {
      onError?.(serverMessage(err) || t('users.resetPasswordError'));
      onClose();
    } finally {
      setBusy(false);
    }
  };

  const closeTemporary = () => {
    setTemporary(null);
    onClose();
  };

  return (
    <>
      <ConfirmModal
        open={!!user && !temporary}
        onCancel={onClose}
        onConfirm={confirm}
        variant="warning"
        title={t('users.resetPasswordTitle')}
        message={t('users.resetPasswordMessage', { name: user?.username || '' })}
        confirmLabel={t('users.resetPasswordConfirm')}
        confirmTip={t('users.resetPasswordConfirmTip')}
        busy={busy}
      />
      <Modal
        open={!!temporary}
        onClose={closeTemporary}
        size="medium"
        title={t('users.tempPasswordTitle')}
        footer={
          <button type="button" className="btn btn-primary" onClick={closeTemporary} title={t('users.tempPasswordCloseTip')}>
            {t('common.close')}
          </button>
        }
      >
        {temporary && (
          <>
            <p className="rv-modal-intro">{t('users.tempPasswordIntro', { name: temporary.username })}</p>
            <SecretField
              id="temp-password"
              value={temporary.password}
              initiallyShown
              title={t('users.tempPasswordTip')}
              ariaLabel={t('users.tempPasswordTitle')}
              copyTip={t('users.tempPasswordCopyTip')}
            />
            <p className="rv-token-note rv-token-note--after" role="note">
              {t('users.tempPasswordOnce')}
            </p>
          </>
        )}
      </Modal>
    </>
  );
}

ResetPasswordFlow.propTypes = {
  user: PropTypes.object,
  apiClient: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onDone: PropTypes.func,
  onError: PropTypes.func,
};
