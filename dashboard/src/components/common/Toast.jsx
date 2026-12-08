import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import Tooltip from '../ui/Tooltip';
import './Toast.css';

function Toast({ message, type = 'info', onClose }) {
  const { t } = useTranslation();
  return (
    <div className={`toast toast-${type}`} role={type === 'error' ? 'alert' : 'status'}>
      <span className="toast-message" title={t(`toast.${type}Tip`)}>
        {message}
      </span>
      <Tooltip tip={t('toast.dismissTip')}>
        <button
          type="button"
          className="toast-close"
          onClick={onClose}
          aria-label={t('toast.dismiss')}
        >
          <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
            <line x1="18" y1="6" x2="6" y2="18"></line>
            <line x1="6" y1="6" x2="18" y2="18"></line>
          </svg>
        </button>
      </Tooltip>
    </div>
  );
}

Toast.propTypes = {
  message: PropTypes.string.isRequired,
  type: PropTypes.oneOf(['info', 'success', 'warning', 'error']),
  onClose: PropTypes.func.isRequired,
};

export default Toast;
