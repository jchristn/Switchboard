import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Search, Close } from './Icons';
import './TableSearch.css';
import Tooltip from './Tooltip';

// Search box for a server-paged table toolbar. The value is sent to the server as `search` (debounced by
// useServerTable), so it searches the whole collection, not just the rows on screen.
export default function TableSearch({ value, onChange, placeholder, title, ariaLabel, id }) {
  const { t } = useTranslation();
  const label = ariaLabel || t('table.search');
  return (
    <div className="sb-table-search">
      <Search size={16} className="sb-table-search__icon" aria-hidden="true" />
      <input
        id={id}
        type="search"
        className="form-input sb-table-search__input"
        value={value}
        onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder || t('table.search')}
        aria-label={label}
        title={title || t('table.searchTip')}
      />
      {value ? (
        <Tooltip tip={t('table.clearSearchTip')}>
          <button
            type="button"
            className="sb-table-search__clear"
            onClick={() => onChange('')}
            aria-label={t('table.clearSearch')}
          >
            <Close size={14} />
          </button>
        </Tooltip>
      ) : null}
    </div>
  );
}

TableSearch.propTypes = {
  value: PropTypes.string.isRequired,
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  title: PropTypes.string,
  ariaLabel: PropTypes.string,
  id: PropTypes.string,
};
