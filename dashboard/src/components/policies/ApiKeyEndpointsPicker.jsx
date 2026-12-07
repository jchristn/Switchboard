import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { FieldHint } from './PolicyControls';
import EntityLookup from '../ui/EntityLookup';
import { useResolved } from '../../hooks/useResolved';
import './policies.css';

// Credential.ApiKeyEndpoints editor: "All endpoints (*)" or a list of endpoint identifiers. The list holds
// only the selected identifiers (Credential.ApiKeyEndpoints has a documented maximum), each resolved to its
// endpoint by an exact lookup; new endpoints are added through a bounded search-as-you-type lookup, so the
// picker never loads every endpoint. Identifiers that no longer match an endpoint are kept and flagged so a
// save never drops them silently.
//
// `lookup` is endpointLookup(apiClient) from utils/lookups.js.
export default function ApiKeyEndpointsPicker({ value, onChange, lookup, readOnly = false }) {
  const { t } = useTranslation();
  const selected = Array.isArray(value) ? value : [];
  const all = selected.includes('*');
  const ids = selected.filter((id) => id !== '*');
  const resolved = useResolved(ids, lookup.resolve);

  const toggle = (id, on) => {
    if (on) onChange(selected.includes(id) ? selected : [...selected, id]);
    else onChange(selected.filter((x) => x !== id));
  };

  return (
    <fieldset className="pol-fieldset pol-picker" disabled={readOnly}>
      <legend className="form-label" title={t('policies.credential.apiKeyEndpointsTip')}>
        {t('policies.credential.apiKeyEndpoints')}
      </legend>
      <FieldHint>{t('policies.credential.apiKeyEndpointsHint')}</FieldHint>
      <label className="form-checkbox pol-check" title={t('policies.credential.allEndpointsTip')}>
        <input type="checkbox" checked={all} title={t('policies.credential.allEndpointsTip')} onChange={(e) => toggle('*', e.target.checked)} />
        <span>{t('policies.credential.allEndpoints')}</span>
      </label>
      <div className="pol-picker__list">
        {ids.map((id) => {
          const ep = resolved[id];
          const isUnknown = ep === null;
          const label = isUnknown ? t('policies.credential.unknownEndpoint', { id }) : ep?.name ? `${id} (${ep.name})` : id;
          const tip = isUnknown
            ? t('policies.credential.unknownEndpointTip', { id })
            : all
              ? t('policies.credential.coveredByAllTip', { id })
              : t('policies.credential.endpointTip', { id });
          return (
            <label key={id} className="form-checkbox pol-check" title={tip}>
              <input type="checkbox" checked={all || selected.includes(id)} disabled={all} title={tip} onChange={(e) => toggle(id, e.target.checked)} />
              <span className="pol-mono">{label}</span>
            </label>
          );
        })}
        {ids.length === 0 && !all && (
          <span className="pol-muted" title={t('credentials.apiKeyNoneSelectedTip')}>
            {t('credentials.apiKeyNoneSelected')}
          </span>
        )}
      </div>
      {!readOnly && !all && (
        <div className="form-group pol-picker__add">
          <EntityLookup
            value=""
            onChange={(id) => {
              if (id) toggle(id, true);
            }}
            fetchPage={lookup.fetchPage}
            getValue={lookup.getValue}
            getLabel={lookup.getLabel}
            isOptionDisabled={(ep) => selected.includes(ep.identifier)}
            getOptionTip={(ep) =>
              selected.includes(ep.identifier)
                ? t('credentials.apiKeyAlreadyAddedTip', { id: ep.identifier })
                : t('credentials.apiKeyAddOptionTip', { id: ep.identifier })
            }
            placeholder={t('credentials.apiKeyAdd')}
            ariaLabel={t('credentials.apiKeyAdd')}
            title={t('credentials.apiKeyAddTip')}
            clearable={false}
          />
        </div>
      )}
    </fieldset>
  );
}

ApiKeyEndpointsPicker.propTypes = {
  value: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
  lookup: PropTypes.shape({
    fetchPage: PropTypes.func.isRequired,
    resolve: PropTypes.func.isRequired,
    getValue: PropTypes.func.isRequired,
    getLabel: PropTypes.func.isRequired,
  }).isRequired,
  readOnly: PropTypes.bool,
};
