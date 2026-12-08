import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge } from '../ui';
import './ResourceViews.css';

// Small form controls shared by the endpoint and origin editors. Every control puts the same
// tooltip on its label and on the input itself, so hovering either explains the field.

// Number inputs keep '' while the user clears a field so validation can flag it, instead of
// silently turning it into 0.
export const numberInput = (value) => (value === '' ? '' : Number(value));

// Adds a tooltip to each ActionMenu item by key (items keep working if the menu ignores it).
export function withItemTips(items, tips) {
  return items.map((item) => (item && tips[item.key] ? { ...item, title: tips[item.key] } : item));
}

// A resource from the server's configuration file (Source "SettingsFile"): an origin, TCP endpoint, blocked
// header, or a route, mapping, or rewrite of a configuration-file endpoint. The file stays the source of truth, so
// the management API refuses to change or delete it (409) and the dashboard shows it read-only (L3.7).
export function isSettingsFileResource(row) {
  return row?.source === 'SettingsFile';
}

// The "Config" pill shown next to such a resource, in every list and detail view. The tooltip names the kind of
// resource ("This origin server is defined in the node's configuration file") and comes from the view's namespace.
// The pill takes keyboard focus and carries the tooltip in its accessible name, so it is not hover-only.
export function ConfigFilePill({ tip }) {
  const { t } = useTranslation();
  const label = t('common.configPill');
  return (
    <Badge tone="neutral" title={tip} role="note" tabIndex={0} aria-label={`${label}: ${tip}`}>
      {label}
    </Badge>
  );
}

ConfigFilePill.propTypes = {
  tip: PropTypes.string.isRequired,
};

// Range check for a whole-number form field. Pushes a translated message onto `errors`.
export function checkIntField(errors, t, value, label, min, max) {
  if (value === '' || value == null) {
    errors.push(t('policies.v.required', { field: label }));
    return;
  }
  const n = Number(value);
  if (!Number.isInteger(n) || n < min || n > max) errors.push(t('policies.v.range', { field: label, min, max }));
}

// A labelled input whose label and control carry the same tooltip.
export function TextField({ id, label, tip, value, onChange, disabled, placeholder, hint, required = false, mono = false }) {
  return (
    <div className="form-group">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      <input
        id={id}
        type="text"
        className={`form-input${mono ? ' ep-mono-input' : ''}`}
        value={value ?? ''}
        onChange={(e) => onChange(e.target.value)}
        disabled={disabled}
        required={required}
        placeholder={placeholder}
        title={tip}
      />
      {hint && <span className="form-hint">{hint}</span>}
    </div>
  );
}

TextField.propTypes = {
  id: PropTypes.string.isRequired,
  label: PropTypes.string.isRequired,
  tip: PropTypes.string.isRequired,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  placeholder: PropTypes.string,
  hint: PropTypes.string,
  required: PropTypes.bool,
  mono: PropTypes.bool,
};

export function NumberField({ id, label, tip, value, onChange, disabled, min, max, hint }) {
  return (
    <div className="form-group">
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
        step={1}
        onChange={(e) => onChange(numberInput(e.target.value))}
        disabled={disabled}
        title={tip}
      />
      {hint && <span className="form-hint">{hint}</span>}
    </div>
  );
}

NumberField.propTypes = {
  id: PropTypes.string.isRequired,
  label: PropTypes.string.isRequired,
  tip: PropTypes.string.isRequired,
  value: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  min: PropTypes.number,
  max: PropTypes.number,
  hint: PropTypes.string,
};

export function CheckField({ label, tip, checked, onChange, disabled, className = 'form-checkbox' }) {
  return (
    <label className={className} title={tip}>
      <input type="checkbox" checked={!!checked} onChange={(e) => onChange(e.target.checked)} disabled={disabled} title={tip} />
      <span>{label}</span>
    </label>
  );
}

CheckField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string.isRequired,
  checked: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  className: PropTypes.string,
};
