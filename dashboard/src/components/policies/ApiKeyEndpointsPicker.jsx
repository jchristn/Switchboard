import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { FieldHint } from './PolicyControls';
import './policies.css';

// Multi-select of endpoint identifiers (plus "*" for all) for Credential.ApiKeyEndpoints. Identifiers in
// the value that no longer match a known endpoint are kept and shown so a save never drops them silently.
export default function ApiKeyEndpointsPicker({ value, onChange, endpoints, readOnly = false }) {
  const { t } = useTranslation();
  const selected = Array.isArray(value) ? value : [];
  const all = selected.includes('*');
  const known = (Array.isArray(endpoints) ? endpoints : []).map((e) => e.identifier).filter(Boolean);
  const unknown = selected.filter((id) => id !== '*' && !known.includes(id));
  const ids = [...known, ...unknown];

  const toggle = (id, on) => {
    if (on) onChange(selected.includes(id) ? selected : [...selected, id]);
    else onChange(selected.filter((x) => x !== id));
  };

  return (
    <fieldset className="pol-fieldset pol-picker" disabled={readOnly}>
      <legend className="form-label">{t('policies.credential.apiKeyEndpoints')}</legend>
      <FieldHint>{t('policies.credential.apiKeyEndpointsHint')}</FieldHint>
      <label className="form-checkbox pol-check">
        <input type="checkbox" checked={all} onChange={(e) => toggle('*', e.target.checked)} />
        <span>{t('policies.credential.allEndpoints')}</span>
      </label>
      {ids.length === 0 && <span className="pol-muted">{t('policies.credential.noEndpoints')}</span>}
      <div className="pol-picker__list">
        {ids.map((id) => {
          const ep = (endpoints || []).find((e) => e.identifier === id);
          const label = unknown.includes(id) ? t('policies.credential.unknownEndpoint', { id }) : ep?.name ? `${id} (${ep.name})` : id;
          return (
            <label key={id} className="form-checkbox pol-check">
              <input type="checkbox" checked={all || selected.includes(id)} disabled={all} onChange={(e) => toggle(id, e.target.checked)} />
              <span className="pol-mono">{label}</span>
            </label>
          );
        })}
      </div>
    </fieldset>
  );
}

ApiKeyEndpointsPicker.propTypes = {
  value: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
  endpoints: PropTypes.arrayOf(PropTypes.object),
  readOnly: PropTypes.bool,
};
