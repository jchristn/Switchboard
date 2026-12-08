import { useEffect, useId, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Columns } from './Icons';
import './ColumnSelector.css';
import Tooltip from './Tooltip';

// "Columns" toolbar control: a popover of checkboxes that shows and hides a table's optional columns.
// Pinned columns are listed checked and disabled, so the user can see they always show. `options` comes from
// useColumnVisibility; `onChange(key, visible)` and `onReset()` update it.
export default function ColumnSelector({ options = [], onChange, onReset }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const rootRef = useRef(null);
  const buttonRef = useRef(null);
  const panelId = useId();

  useEffect(() => {
    if (!open) return undefined;
    const onPointer = (e) => {
      if (!rootRef.current?.contains(e.target)) setOpen(false);
    };
    const onKey = (e) => {
      if (e.key === 'Escape') {
        setOpen(false);
        buttonRef.current?.focus();
      }
    };
    document.addEventListener('mousedown', onPointer);
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onPointer);
      document.removeEventListener('keydown', onKey);
    };
  }, [open]);

  if (options.length === 0) return null;
  const hiddenCount = options.filter((o) => !o.visible).length;

  return (
    <div className="sb-colsel" ref={rootRef} data-row-click-ignore="">
      <Tooltip tip={hiddenCount ? t('table.columnsHiddenTip', { count: hiddenCount }) : t('table.columnsTip')}>
        <button
          ref={buttonRef}
          type="button"
          className={`sb-colsel__button${open ? ' is-open' : ''}`}
          aria-haspopup="dialog"
          aria-expanded={open}
          aria-controls={open ? panelId : undefined}
          aria-label={t('table.columns')}
          onClick={() => setOpen((v) => !v)}
        >
          <Columns size={16} />
          <span className="sb-colsel__button-label">{t('table.columns')}</span>
          {hiddenCount > 0 && <span className="sb-colsel__count">{hiddenCount}</span>}
        </button>
      </Tooltip>
      {open && (
        <div id={panelId} className="sb-colsel__panel" role="dialog" aria-label={t('table.columns')}>
          <div className="sb-colsel__title" title={t('table.columnsTip')}>
            {t('table.columnsTitle')}
          </div>
          <ul className="sb-colsel__list">
            {options.map((o) => {
              const name = typeof o.label === 'string' ? o.label : o.key;
              const tip = o.pinned
                ? t('table.columnPinnedTip', { column: name })
                : o.locked
                  ? t('table.columnLastTip', { column: name })
                  : o.visible
                    ? t('table.columnHideTip', { column: name })
                    : t('table.columnShowTip', { column: name });
              return (
                <li key={o.key}>
                  <label className={`sb-colsel__item${o.pinned || o.locked ? ' is-disabled' : ''}`} title={tip}>
                    <input
                      type="checkbox"
                      checked={o.visible}
                      disabled={o.pinned || o.locked}
                      onChange={(e) => onChange?.(o.key, e.target.checked)}
                      aria-label={name}
                      title={tip}
                    />
                    <span className="sb-colsel__label">{o.label}</span>
                    {o.pinned && <span className="sb-colsel__pinned">{t('table.columnPinned')}</span>}
                  </label>
                </li>
              );
            })}
          </ul>
          <div className="sb-colsel__footer">
            <button type="button" className="sb-colsel__reset" onClick={() => onReset?.()} title={t('table.columnsResetTip')}>
              {t('table.columnsReset')}
            </button>
          </div>
        </div>
      )}
    </div>
  );
}

ColumnSelector.propTypes = {
  options: PropTypes.arrayOf(
    PropTypes.shape({
      key: PropTypes.string.isRequired,
      label: PropTypes.node,
      pinned: PropTypes.bool,
      locked: PropTypes.bool,
      visible: PropTypes.bool,
    })
  ),
  onChange: PropTypes.func,
  onReset: PropTypes.func,
};
