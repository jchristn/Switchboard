import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Close, ChevronDown } from './Icons';
import { formatNumber } from '../../i18n/formatters';
import { LOOKUP_MAX_RESULTS } from '../../utils/enumeration';
import './EntityLookup.css';
import Tooltip from './Tooltip';

const DEBOUNCE_MS = 250;

// Search-as-you-type picker for a remote collection. It never loads the whole collection: each keystroke
// (debounced) asks the server for at most `maxResults` (<= 50) matches, and when the server reports more
// matches than are shown, a hint asks the user to refine the search. The label of an already-selected value
// is resolved with `resolve(value)` (usually a fetch by ID), so a selection made on another page still reads
// well.
//
//   <EntityLookup
//     value={endpointIdentifier}
//     onChange={(value, item) => ...}            // value is '' when cleared
//     fetchPage={(q) => apiClient.enumerateEndpoints(q)}
//     getValue={(e) => e.identifier}
//     getLabel={(e) => e.name ? `${e.name} (${e.identifier})` : e.identifier}
//     resolve={(identifier) => ...}             // Promise<item | null>
//     title={t('...Tip')} ariaLabel={t('...')}
//   />
export default function EntityLookup({
  id,
  value,
  onChange,
  fetchPage,
  getValue,
  getLabel,
  getDetail,
  getOptionTip,
  isOptionDisabled,
  resolve,
  placeholder,
  title,
  ariaLabel,
  disabled = false,
  required = false,
  clearable = true,
  maxResults = LOOKUP_MAX_RESULTS,
  className = '',
  inputClassName = 'form-input',
}) {
  const { t, i18n } = useTranslation();
  const listId = useId();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [editing, setEditing] = useState(false);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState(null);
  const [active, setActive] = useState(-1);
  const [selectedItem, setSelectedItem] = useState(null);
  const [unresolved, setUnresolved] = useState(false);
  const [coords, setCoords] = useState(null);

  const wrapRef = useRef(null);
  const inputRef = useRef(null);
  const listRef = useRef(null);
  const requestRef = useRef(0);
  const fetchRef = useRef(fetchPage);
  fetchRef.current = fetchPage;
  const resolveRef = useRef(resolve);
  resolveRef.current = resolve;
  const getValueRef = useRef(getValue);
  getValueRef.current = getValue;

  const size = Math.max(1, Math.min(LOOKUP_MAX_RESULTS, maxResults));

  // Resolve the label of the current value (an ID chosen earlier, or loaded with the record).
  useEffect(() => {
    if (!value) {
      setSelectedItem(null);
      setUnresolved(false);
      return undefined;
    }
    if (selectedItem && getValueRef.current(selectedItem) === value) return undefined;
    if (!resolveRef.current) return undefined;
    let cancelled = false;
    Promise.resolve(resolveRef.current(value))
      .then((item) => {
        if (cancelled) return;
        setSelectedItem(item || null);
        setUnresolved(!item);
      })
      .catch(() => {
        if (!cancelled) setUnresolved(true);
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value]);

  // Fetch one bounded page of matches for the typed text.
  useEffect(() => {
    if (!open) return undefined;
    const requestId = ++requestRef.current;
    const handle = setTimeout(async () => {
      setLoading(true);
      setLoadError(null);
      try {
        const result = await fetchRef.current({ maxResults: size, skip: 0, search: query.trim() || undefined, ordering: 'NameAscending' });
        if (requestId !== requestRef.current) return;
        setPage(result);
        setActive(-1);
      } catch (err) {
        if (requestId !== requestRef.current) return;
        setPage(null);
        setLoadError(err?.message || String(err));
      } finally {
        if (requestId === requestRef.current) setLoading(false);
      }
    }, DEBOUNCE_MS);
    return () => clearTimeout(handle);
  }, [open, query, size]);

  const position = useCallback(() => {
    const el = wrapRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const below = window.innerHeight - rect.bottom;
    const height = Math.min(320, Math.max(160, below - 12));
    const flipUp = below < 200 && rect.top > below;
    setCoords({
      left: rect.left,
      width: rect.width,
      top: flipUp ? undefined : rect.bottom + 4,
      bottom: flipUp ? window.innerHeight - rect.top + 4 : undefined,
      maxHeight: flipUp ? Math.min(320, rect.top - 12) : height,
    });
  }, []);

  useLayoutEffect(() => {
    if (open) position();
  }, [open, position, page]);

  useEffect(() => {
    if (!open) return undefined;
    const onPointer = (e) => {
      if (wrapRef.current?.contains(e.target) || listRef.current?.contains(e.target)) return;
      close();
    };
    const onScroll = (e) => {
      if (listRef.current?.contains(e.target)) return;
      position();
    };
    document.addEventListener('mousedown', onPointer);
    document.addEventListener('scroll', onScroll, true);
    window.addEventListener('resize', position);
    return () => {
      document.removeEventListener('mousedown', onPointer);
      document.removeEventListener('scroll', onScroll, true);
      window.removeEventListener('resize', position);
    };
  }, [open, position]);

  const close = () => {
    setOpen(false);
    setEditing(false);
    setQuery('');
    setActive(-1);
  };

  const choose = (item) => {
    if (!item || isOptionDisabled?.(item)) return;
    setSelectedItem(item);
    setUnresolved(false);
    onChange(getValue(item), item);
    close();
  };

  const clear = () => {
    setSelectedItem(null);
    setUnresolved(false);
    onChange('', null);
    close();
    inputRef.current?.focus();
  };

  const options = page?.objects || [];
  const total = page?.totalRecords ?? options.length;
  const more = total > options.length;

  const onKeyDown = (e) => {
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (!open) setOpen(true);
      setActive((i) => Math.min(options.length - 1, i + 1));
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      setActive((i) => Math.max(0, i - 1));
    } else if (e.key === 'Enter') {
      if (open && active >= 0 && options[active]) {
        e.preventDefault();
        choose(options[active]);
      }
    } else if (e.key === 'Escape') {
      if (open) {
        e.preventDefault();
        e.stopPropagation();
        close();
      }
    }
  };

  const selectedLabel = selectedItem ? getLabel(selectedItem) : value ? (unresolved ? t('lookup.unresolved', { value }) : value) : '';
  const displayValue = editing ? query : selectedLabel;
  const lang = i18n.language;

  return (
    <div ref={wrapRef} className={`sb-lookup ${className}`.trim()}>
      <input
        ref={inputRef}
        id={id}
        type="text"
        role="combobox"
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-label={ariaLabel}
        aria-activedescendant={open && active >= 0 ? `${listId}-${active}` : undefined}
        autoComplete="off"
        className={`${inputClassName} sb-lookup__input`.trim()}
        value={displayValue}
        placeholder={placeholder || t('lookup.placeholder')}
        title={unresolved ? `${title || ''}\n\n${t('lookup.unresolvedTip', { value })}`.trim() : title || t('lookup.placeholderTip')}
        disabled={disabled}
        required={required && !value}
        data-row-click-ignore=""
        onFocus={() => {
          setEditing(true);
          setOpen(true);
        }}
        onClick={() => {
          if (!open) {
            setEditing(true);
            setOpen(true);
          }
        }}
        onChange={(e) => {
          setEditing(true);
          setQuery(e.target.value);
          if (!open) setOpen(true);
        }}
        onKeyDown={onKeyDown}
      />
      {clearable && value && !disabled ? (
        <Tooltip tip={t('lookup.clearTip')}>
          <button
            type="button"
            className="sb-lookup__btn"
            onClick={clear}
            aria-label={t('lookup.clear')}
          >
            <Close size={14} />
          </button>
        </Tooltip>
      ) : (
        <span className="sb-lookup__chevron" aria-hidden="true">
          <ChevronDown size={14} />
        </span>
      )}

      {open &&
        coords &&
        createPortal(
          <div
            ref={listRef}
            className="sb-lookup__panel"
            dir={document.documentElement.dir || undefined}
            style={{ left: coords.left, width: coords.width, top: coords.top, bottom: coords.bottom, maxHeight: coords.maxHeight }}
            data-row-click-ignore=""
          >
            <ul id={listId} role="listbox" aria-label={ariaLabel} className="sb-lookup__list">
              {options.map((item, i) => {
                const optionDisabled = Boolean(isOptionDisabled?.(item));
                const detail = getDetail?.(item);
                const isSelected = value && getValue(item) === value;
                return (
                  <li
                    key={getValue(item)}
                    id={`${listId}-${i}`}
                    role="option"
                    aria-selected={Boolean(isSelected)}
                    aria-disabled={optionDisabled || undefined}
                    className={`sb-lookup__option${i === active ? ' is-active' : ''}${isSelected ? ' is-selected' : ''}${optionDisabled ? ' is-disabled' : ''}`}
                    title={getOptionTip ? getOptionTip(item) : getLabel(item)}
                    onMouseDown={(e) => e.preventDefault()}
                    onMouseEnter={() => setActive(i)}
                    onClick={() => choose(item)}
                  >
                    <span className="sb-lookup__label">{getLabel(item)}</span>
                    {detail ? <span className="sb-lookup__detail">{detail}</span> : null}
                  </li>
                );
              })}
            </ul>
            {loading && (
              <div className="sb-lookup__status" role="status" title={t('lookup.searchingTip')}>
                {t('lookup.searching')}
              </div>
            )}
            {!loading && loadError && (
              <div className="sb-lookup__status sb-lookup__status--error" role="alert" title={t('lookup.errorTip')}>
                {t('lookup.error', { message: loadError })}
              </div>
            )}
            {!loading && !loadError && page && options.length === 0 && (
              <div className="sb-lookup__status" title={t('lookup.noMatchesTip')}>
                {t('lookup.noMatches')}
              </div>
            )}
            {!loadError && more && (
              <div className="sb-lookup__hint" role="note" title={t('lookup.refineTip')}>
                {t('lookup.refine', { shown: formatNumber(options.length, lang), total: formatNumber(total, lang) })}
              </div>
            )}
          </div>,
          document.body
        )}
    </div>
  );
}

EntityLookup.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  fetchPage: PropTypes.func.isRequired,
  getValue: PropTypes.func.isRequired,
  getLabel: PropTypes.func.isRequired,
  getDetail: PropTypes.func,
  getOptionTip: PropTypes.func,
  isOptionDisabled: PropTypes.func,
  resolve: PropTypes.func,
  placeholder: PropTypes.string,
  title: PropTypes.string,
  ariaLabel: PropTypes.string,
  disabled: PropTypes.bool,
  required: PropTypes.bool,
  clearable: PropTypes.bool,
  maxResults: PropTypes.number,
  className: PropTypes.string,
  inputClassName: PropTypes.string,
};
