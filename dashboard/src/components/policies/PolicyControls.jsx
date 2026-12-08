import { useId, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Icons, Tooltip } from '../ui';
import './policies.css';

// Small form primitives shared by the endpoint, origin, settings, and credential policy editors.
// All are controlled; `readOnly` disables every input.

export function FieldHint({ children }) {
  if (!children) return null;
  return <span className="form-hint pol-hint">{children}</span>;
}

FieldHint.propTypes = { children: PropTypes.node };

export function TextField({ label, value, onChange, readOnly = false, placeholder, hint, mono = false, multiline = false, rows = 4, name, tip }) {
  const id = useId();
  const common = {
    id,
    name,
    className: `form-input ${mono ? 'pol-mono' : ''}`.trim(),
    value: value ?? '',
    placeholder,
    title: tip,
    disabled: readOnly,
    onChange: (e) => onChange(e.target.value),
  };
  return (
    <div className="form-group pol-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      {multiline ? <textarea rows={rows} {...common} /> : <input type="text" autoComplete="off" {...common} />}
      <FieldHint>{hint}</FieldHint>
    </div>
  );
}

TextField.propTypes = {
  label: PropTypes.node.isRequired,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  placeholder: PropTypes.string,
  hint: PropTypes.node,
  mono: PropTypes.bool,
  multiline: PropTypes.bool,
  rows: PropTypes.number,
  name: PropTypes.string,
  tip: PropTypes.string,
};

// Number input that keeps an empty string while the user clears the field (coerced on save).
export function NumberField({ label, value, onChange, readOnly = false, range, hint, tip, step = 1 }) {
  const id = useId();
  const { t } = useTranslation();
  const [min, max] = range || [];
  const rangeHint = range ? t('policies.rangeHint', { min, max }) : null;
  return (
    <div className="form-group pol-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      <input
        id={id}
        type="number"
        className="form-input"
        value={value ?? ''}
        min={min}
        max={max}
        step={step}
        title={tip}
        disabled={readOnly}
        onChange={(e) => {
          const v = e.target.value;
          if (v === '') return onChange('');
          const n = Number(v);
          onChange(Number.isFinite(n) ? n : '');
        }}
      />
      <FieldHint>
        {hint}
        {hint && rangeHint ? ' ' : ''}
        {rangeHint}
      </FieldHint>
    </div>
  );
}

NumberField.propTypes = {
  label: PropTypes.node.isRequired,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  range: PropTypes.arrayOf(PropTypes.number),
  hint: PropTypes.node,
  tip: PropTypes.string,
  step: PropTypes.number,
};

export function CheckboxField({ label, checked, onChange, readOnly = false, hint, tip }) {
  return (
    <div className="pol-check-wrap">
      <label className="form-checkbox pol-check" title={tip}>
        <input type="checkbox" checked={!!checked} disabled={readOnly} title={tip} onChange={(e) => onChange(e.target.checked)} />
        <span>{label}</span>
      </label>
      <FieldHint>{hint}</FieldHint>
    </div>
  );
}

CheckboxField.propTypes = {
  label: PropTypes.node.isRequired,
  checked: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  hint: PropTypes.node,
  tip: PropTypes.string,
};

// Options may carry a `tip` shown when hovering that option.
export function SelectField({ label, value, onChange, options, readOnly = false, hint, tip }) {
  const id = useId();
  return (
    <div className="form-group pol-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      <select id={id} className="form-input" value={value ?? ''} disabled={readOnly} title={tip} onChange={(e) => onChange(e.target.value)}>
        {options.map((o) => (
          <option key={o.value} value={o.value} title={o.tip}>
            {o.label}
          </option>
        ))}
      </select>
      <FieldHint>{hint}</FieldHint>
    </div>
  );
}

SelectField.propTypes = {
  label: PropTypes.node.isRequired,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  options: PropTypes.arrayOf(PropTypes.shape({ value: PropTypes.string.isRequired, label: PropTypes.node, tip: PropTypes.string })).isRequired,
  readOnly: PropTypes.bool,
  hint: PropTypes.node,
  tip: PropTypes.string,
};

// Password-style input with a show/hide toggle.
export function SecretField({ label, value, onChange, readOnly = false, hint, placeholder, tip }) {
  const id = useId();
  const { t } = useTranslation();
  const [visible, setVisible] = useState(false);
  return (
    <div className="form-group pol-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      <div className="pol-secret">
        <input
          id={id}
          type={visible ? 'text' : 'password'}
          autoComplete="new-password"
          className="form-input pol-mono"
          value={value ?? ''}
          placeholder={placeholder}
          title={tip}
          disabled={readOnly}
          onChange={(e) => onChange(e.target.value)}
        />
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          title={visible ? t('policies.hideTip') : t('policies.showTip')}
          onClick={() => setVisible((v) => !v)}
        >
          {visible ? t('policies.hide') : t('policies.show')}
        </button>
      </div>
      <FieldHint>{hint}</FieldHint>
    </div>
  );
}

SecretField.propTypes = {
  label: PropTypes.node.isRequired,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  hint: PropTypes.node,
  placeholder: PropTypes.string,
  tip: PropTypes.string,
};

// Editable list of strings (or integers with `numeric`) shown as removable chips.
export function StringListEditor({ label, values, onChange, readOnly = false, placeholder, hint, numeric = false, suggestions, split = true, tip }) {
  const id = useId();
  const listId = useId();
  const { t } = useTranslation();
  const [draft, setDraft] = useState('');
  const [invalid, setInvalid] = useState(false);
  const items = Array.isArray(values) ? values : [];

  const add = () => {
    const raw = draft.trim();
    if (!raw) return;
    // Allow pasting several comma- or whitespace-separated entries at once (unless `split` is off,
    // for values that may legitimately contain those characters).
    const parts = split ? raw.split(/[\s,]+/).filter(Boolean) : [raw];
    const next = [...items];
    for (const part of parts) {
      let v = part;
      if (numeric) {
        if (!/^-?\d+$/.test(part)) {
          setInvalid(true);
          return;
        }
        v = Number(part);
      }
      if (!next.some((x) => String(x) === String(v))) next.push(v);
    }
    setInvalid(false);
    onChange(next);
    setDraft('');
  };

  return (
    <div className="form-group pol-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      {items.length > 0 ? (
        <ul className="pol-chips">
          {items.map((v, i) => (
            <li key={`${v}-${i}`} className="pol-chip" title={tip}>
              <code>{String(v)}</code>
              {!readOnly && (
                <Tooltip tip={t('policies.removeItemTip', { value: String(v) })}>
                  <button
                    type="button"
                    className="pol-chip__remove"
                    aria-label={`${t('policies.remove')} ${v}`}
                    onClick={() => onChange(items.filter((_, j) => j !== i))}
                  >
                    <Icons.Close size={14} />
                  </button>
                </Tooltip>
              )}
            </li>
          ))}
        </ul>
      ) : (
        <span className="pol-muted" title={tip}>
          {t('policies.empty')}
        </span>
      )}
      {!readOnly && (
        <div className="pol-add-row">
          <input
            id={id}
            type="text"
            className={`form-input pol-mono ${invalid ? 'pol-invalid' : ''}`.trim()}
            value={draft}
            placeholder={placeholder}
            title={tip}
            list={suggestions ? listId : undefined}
            onChange={(e) => {
              setDraft(e.target.value);
              setInvalid(false);
            }}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault();
                add();
              }
            }}
          />
          {suggestions && (
            <datalist id={listId}>
              {suggestions.map((s) => (
                <option key={s} value={s} />
              ))}
            </datalist>
          )}
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            title={split ? t('policies.addListTip') : t('policies.addOneTip')}
            onClick={add}
            disabled={!draft.trim()}
          >
            <Icons.Plus size={14} />
            {t('policies.add')}
          </button>
        </div>
      )}
      <FieldHint>{hint}</FieldHint>
    </div>
  );
}

StringListEditor.propTypes = {
  label: PropTypes.node.isRequired,
  values: PropTypes.array,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  placeholder: PropTypes.string,
  hint: PropTypes.node,
  numeric: PropTypes.bool,
  suggestions: PropTypes.arrayOf(PropTypes.string),
  split: PropTypes.bool,
  tip: PropTypes.string,
};

// Editable string->string dictionary. Keys are fixed once added (remove and re-add to rename);
// values stay editable in place.
export function KeyValueEditor({ label, value, onChange, readOnly = false, keyLabel, valueLabel, keyPlaceholder, valuePlaceholder, hint, tip, keyTip, valueTip }) {
  const { t } = useTranslation();
  const [newKey, setNewKey] = useState('');
  const [newValue, setNewValue] = useState('');
  const entries = Object.entries(value && typeof value === 'object' ? value : {});

  const add = () => {
    const k = newKey.trim();
    if (!k) return;
    onChange({ ...(value || {}), [k]: newValue });
    setNewKey('');
    setNewValue('');
  };

  const remove = (k) => {
    const next = { ...(value || {}) };
    delete next[k];
    onChange(next);
  };

  return (
    <fieldset className="pol-fieldset">
      <legend className="form-label" title={tip}>
        {label}
      </legend>
      {entries.length === 0 && (
        <span className="pol-muted" title={tip}>
          {t('policies.empty')}
        </span>
      )}
      {entries.length > 0 && (
        <div className="pol-kv">
          <span className="pol-kv__head" title={keyTip}>
            {keyLabel}
          </span>
          <span className="pol-kv__head" title={valueTip}>
            {valueLabel}
          </span>
          <span />
          {entries.map(([k, v]) => (
            <KeyValueRow
              key={k}
              k={k}
              v={v}
              readOnly={readOnly}
              keyLabel={keyLabel}
              valueLabel={valueLabel}
              keyTip={keyTip}
              valueTip={valueTip}
              onValue={(nv) => onChange({ ...(value || {}), [k]: nv })}
              onRemove={() => remove(k)}
            />
          ))}
        </div>
      )}
      {!readOnly && (
        <div className="pol-add-row">
          <input
            type="text"
            className="form-input pol-mono"
            aria-label={keyLabel}
            title={keyTip}
            placeholder={keyPlaceholder || keyLabel}
            value={newKey}
            onChange={(e) => setNewKey(e.target.value)}
          />
          <input
            type="text"
            className="form-input pol-mono"
            aria-label={valueLabel}
            title={valueTip}
            placeholder={valuePlaceholder || valueLabel}
            value={newValue}
            onChange={(e) => setNewValue(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault();
                add();
              }
            }}
          />
          <button type="button" className="btn btn-secondary btn-sm" title={t('policies.addPairTip')} onClick={add} disabled={!newKey.trim()}>
            <Icons.Plus size={14} />
            {t('policies.add')}
          </button>
        </div>
      )}
      <FieldHint>{hint}</FieldHint>
    </fieldset>
  );
}

KeyValueEditor.propTypes = {
  label: PropTypes.node.isRequired,
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  keyLabel: PropTypes.string.isRequired,
  valueLabel: PropTypes.string.isRequired,
  keyPlaceholder: PropTypes.string,
  valuePlaceholder: PropTypes.string,
  hint: PropTypes.node,
  tip: PropTypes.string,
  keyTip: PropTypes.string,
  valueTip: PropTypes.string,
};

function KeyValueRow({ k, v, readOnly, keyLabel, valueLabel, keyTip, valueTip, onValue, onRemove }) {
  const { t } = useTranslation();
  return (
    <>
      <code className="pol-kv__key" title={keyTip || keyLabel}>
        {k}
      </code>
      <input
        type="text"
        className="form-input pol-mono"
        aria-label={`${valueLabel} ${k}`}
        title={valueTip}
        value={v ?? ''}
        disabled={readOnly}
        onChange={(e) => onValue(e.target.value)}
      />
      {readOnly ? (
        <span />
      ) : (
        <Tooltip tip={t('policies.removePairTip', { key: k })}>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            aria-label={`${t('policies.remove')} ${k}`}
            onClick={onRemove}
          >
            <Icons.Close size={14} />
          </button>
        </Tooltip>
      )}
    </>
  );
}

KeyValueRow.propTypes = {
  k: PropTypes.string.isRequired,
  v: PropTypes.string,
  readOnly: PropTypes.bool,
  keyLabel: PropTypes.string,
  valueLabel: PropTypes.string,
  keyTip: PropTypes.string,
  valueTip: PropTypes.string,
  onValue: PropTypes.func.isRequired,
  onRemove: PropTypes.func.isRequired,
};

// Move/remove buttons for an ordered row.
// `removeTip` should say what deleting this particular row loses.
export function RowActions({ index, count, onMove, onRemove, readOnly = false, removeTip }) {
  const { t } = useTranslation();
  if (readOnly) return null;
  return (
    <div className="pol-row-actions">
      {onMove && (
        <>
          <Tooltip tip={t('policies.moveUpTip')}>
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              aria-label={t('policies.moveUp')}
              disabled={index === 0}
              onClick={() => onMove(index, index - 1)}
            >
              <Icons.ChevronUp size={14} />
            </button>
          </Tooltip>
          <Tooltip tip={t('policies.moveDownTip')}>
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              aria-label={t('policies.moveDown')}
              disabled={index === count - 1}
              onClick={() => onMove(index, index + 1)}
            >
              <Icons.ChevronDown size={14} />
            </button>
          </Tooltip>
        </>
      )}
      <Tooltip tip={removeTip || t('policies.removeRowTip')}>
        <button type="button" className="btn btn-danger btn-sm" aria-label={t('policies.remove')} onClick={() => onRemove(index)}>
          <Icons.Trash size={14} />
        </button>
      </Tooltip>
    </div>
  );
}

RowActions.propTypes = {
  index: PropTypes.number.isRequired,
  count: PropTypes.number.isRequired,
  onMove: PropTypes.func,
  onRemove: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  removeTip: PropTypes.string,
};

export function moveItem(list, from, to) {
  if (to < 0 || to >= list.length) return list;
  const next = [...list];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}

// Validation summary shown above save buttons.
export function ValidationList({ title, errors, tone = 'danger' }) {
  if (!errors || errors.length === 0) return null;
  return (
    <div className={`pol-errors pol-errors--${tone}`} role="alert">
      {title && <strong>{title}</strong>}
      <ul>
        {errors.map((e, i) => (
          <li key={`${i}-${e}`}>{e}</li>
        ))}
      </ul>
    </div>
  );
}

ValidationList.propTypes = {
  title: PropTypes.node,
  errors: PropTypes.arrayOf(PropTypes.string),
  tone: PropTypes.oneOf(['danger', 'warning']),
};
