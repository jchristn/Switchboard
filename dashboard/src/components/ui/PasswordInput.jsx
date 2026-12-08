import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Eye, EyeOff } from './Icons';
import './PasswordInput.css';
import Tooltip from './Tooltip';

// Password field with a show/hide toggle. The toggle explains what it does in its tooltip; the value is
// masked again whenever the field is re-mounted.
export default function PasswordInput({
  id,
  value,
  onChange,
  title,
  autoComplete = 'new-password',
  required = false,
  disabled = false,
  invalid = false,
  autoFocus = false,
  maxLength,
  showLabel,
  hideLabel,
  showTip,
  hideTip,
  inputRef,
}) {
  const { t } = useTranslation();
  const [shown, setShown] = useState(false);
  return (
    <div className="sb-password">
      <input
        ref={inputRef}
        id={id}
        type={shown ? 'text' : 'password'}
        className="form-input sb-password__input"
        value={value}
        onChange={(e) => onChange(e.target.value)}
        title={title}
        autoComplete={autoComplete}
        required={required}
        disabled={disabled}
        aria-invalid={invalid || undefined}
        autoFocus={autoFocus}
        maxLength={maxLength}
        spellCheck={false}
      />
      <Tooltip tip={shown ? hideTip || t('password.hideTip') : showTip || t('password.showTip')}>
        <button
          type="button"
          className="sb-password__toggle"
          onClick={() => setShown((v) => !v)}
          disabled={disabled}
          aria-label={shown ? hideLabel || t('password.hide') : showLabel || t('password.show')}
          aria-pressed={shown}
          aria-controls={id}
        >
          {shown ? <EyeOff size={18} /> : <Eye size={18} />}
        </button>
      </Tooltip>
    </div>
  );
}

PasswordInput.propTypes = {
  id: PropTypes.string.isRequired,
  value: PropTypes.string.isRequired,
  onChange: PropTypes.func.isRequired,
  title: PropTypes.string,
  autoComplete: PropTypes.string,
  required: PropTypes.bool,
  disabled: PropTypes.bool,
  invalid: PropTypes.bool,
  autoFocus: PropTypes.bool,
  maxLength: PropTypes.number,
  showLabel: PropTypes.string,
  hideLabel: PropTypes.string,
  showTip: PropTypes.string,
  hideTip: PropTypes.string,
  inputRef: PropTypes.oneOfType([PropTypes.func, PropTypes.object]),
};
