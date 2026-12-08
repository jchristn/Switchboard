import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Eye, EyeOff } from './Icons';
import CopyButton from './CopyButton';
import './PasswordInput.css';
import './SecretField.css';
import Tooltip from './Tooltip';

// Read-only secret (bearer token, temporary password) with show/hide and copy. Masked by default unless
// `initiallyShown`; copying always copies the real value.
export default function SecretField({ id, value, title, copyTip, initiallyShown = false, ariaLabel }) {
  const { t } = useTranslation();
  const [shown, setShown] = useState(initiallyShown);
  return (
    <div className="sb-secret">
      <div className="sb-password sb-secret__field">
        <input
          id={id}
          type={shown ? 'text' : 'password'}
          className="form-input sb-password__input sb-secret__input"
          readOnly
          value={value || ''}
          title={title}
          aria-label={ariaLabel}
          autoComplete="off"
          spellCheck={false}
          onFocus={(e) => e.target.select()}
        />
        <Tooltip tip={shown ? t('secret.hideTip') : t('secret.showTip')}>
          <button
            type="button"
            className="sb-password__toggle"
            onClick={() => setShown((v) => !v)}
            aria-label={shown ? t('secret.hide') : t('secret.show')}
            aria-pressed={shown}
            aria-controls={id}
          >
            {shown ? <EyeOff size={18} /> : <Eye size={18} />}
          </button>
        </Tooltip>
      </div>
      <CopyButton value={value || ''} title={copyTip} />
    </div>
  );
}

SecretField.propTypes = {
  id: PropTypes.string.isRequired,
  value: PropTypes.string,
  title: PropTypes.string,
  copyTip: PropTypes.string,
  initiallyShown: PropTypes.bool,
  ariaLabel: PropTypes.string,
};
