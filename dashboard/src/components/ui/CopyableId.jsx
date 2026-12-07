import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import CopyButton from './CopyButton';
import './CopyButton.css';

// A monospace, truncated identifier with a copy affordance.
// `tooltip` explains what the identifier is; the full value is always appended.
export default function CopyableId({ value, label, tooltip, className = '', ...props }) {
  const { t } = useTranslation();
  if (value == null || value === '') return null;
  const text = String(value);
  return (
    <span className={`sb-copyable-id ${className}`.trim()} {...props}>
      <span
        className="sb-copyable-id__value"
        title={tooltip ? `${tooltip}\n${t('copy.fullValue', { value: text })}` : t('copy.fullValue', { value: text })}
      >
        {label != null ? label : text}
      </span>
      <CopyButton value={text} title={t('copy.copyValueTip', { value: text })} />
    </span>
  );
}

CopyableId.propTypes = {
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  label: PropTypes.node,
  tooltip: PropTypes.string,
  className: PropTypes.string,
};
