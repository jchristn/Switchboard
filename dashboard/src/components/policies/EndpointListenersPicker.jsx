import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { FieldHint } from './PolicyControls';
import './policies.css';

// Listener IDs: letters, digits, '-' and '_', 1 to 64 characters (ListenerValidator.IsValidId on the server).
export const LISTENER_ID_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;

// ApiEndpointConfig.Listeners maximum (PolicyValidator.MaxListeners).
export const MAX_ENDPOINT_LISTENERS = 64;

// The HTTP listeners this server runs, from GET /settings (Listeners.Http). Returns null when the settings
// are not readable (the picker then accepts typed IDs only).
export function httpListenersFromSettings(settings) {
  const http = settings?.listeners?.http;
  if (!Array.isArray(http)) return null;
  return http
    .filter((l) => l && l.id)
    .map((l) => ({ id: l.id, hostname: l.hostname, port: l.port, ssl: !!l.ssl?.enable }));
}

// The HTTP listeners this server runs, from GET /listeners (an EnumerationResult of ListenerInfo). TCP
// listeners are left out because HTTP endpoints bind only to HTTP listeners. Returns null when the result is
// not an enumeration page (the picker then accepts typed IDs only).
export function httpListenersFromEnumeration(result) {
  const objects = result?.objects;
  if (!Array.isArray(objects)) return null;
  return objects
    .filter((l) => l && l.id && l.type === 'Http')
    .map((l) => ({ id: l.id, hostname: l.address, port: l.port, ssl: !!l.tls }));
}

// ApiEndpointConfig.Listeners editor. An empty list serves every HTTP listener. IDs this server does not run
// are kept and flagged (another instance sharing the database may run them), so a save never drops them.
export default function EndpointListenersPicker({ value, onChange, available, readOnly = false }) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const selected = Array.isArray(value) ? value : [];
  const known = Array.isArray(available) ? available : [];
  const isSelected = (id) => selected.some((x) => x.toLowerCase() === id.toLowerCase());
  const extra = selected.filter((id) => !known.some((l) => l.id.toLowerCase() === id.toLowerCase()));

  const toggle = (id, on) => {
    if (on) onChange(isSelected(id) ? selected : [...selected, id]);
    else onChange(selected.filter((x) => x.toLowerCase() !== id.toLowerCase()));
  };

  const typedTrim = typed.trim();
  const canAdd = typedTrim && LISTENER_ID_PATTERN.test(typedTrim) && !isSelected(typedTrim) && selected.length < MAX_ENDPOINT_LISTENERS;
  const add = () => {
    if (!canAdd) return;
    toggle(typedTrim, true);
    setTyped('');
  };

  return (
    <fieldset className="pol-fieldset pol-picker" disabled={readOnly}>
      <legend className="form-label" title={t('endpoints.listenersTip')}>
        {t('endpoints.listeners')}
      </legend>
      <FieldHint>{selected.length === 0 ? t('endpoints.listenersAll') : t('endpoints.listenersSome', { count: selected.length })}</FieldHint>
      <div className="pol-picker__list">
        {known.map((l) => {
          const tip = t('endpoints.listenerOptionTip', { id: l.id, address: `${l.ssl ? 'https' : 'http'}://${l.hostname}:${l.port}` });
          return (
            <label key={l.id} className="form-checkbox pol-check" title={tip}>
              <input type="checkbox" checked={isSelected(l.id)} title={tip} onChange={(e) => toggle(l.id, e.target.checked)} />
              <span className="pol-mono">{`${l.id} (${l.hostname}:${l.port})`}</span>
            </label>
          );
        })}
        {extra.map((id) => (
          <label key={id} className="form-checkbox pol-check" title={t('endpoints.listenerUnknownTip', { id })}>
            <input type="checkbox" checked title={t('endpoints.listenerUnknownTip', { id })} onChange={(e) => toggle(id, e.target.checked)} />
            <span className="pol-mono">{t('endpoints.listenerUnknown', { id })}</span>
          </label>
        ))}
        {known.length === 0 && extra.length === 0 && (
          <span className="pol-muted" title={t('endpoints.listenersNoneKnownTip')}>
            {t('endpoints.listenersNoneKnown')}
          </span>
        )}
      </div>
      {!readOnly && (
        <div className="form-row pol-picker__add">
          <input
            className="form-input pol-mono"
            value={typed}
            placeholder={t('endpoints.listenerAddPlaceholder')}
            aria-label={t('endpoints.listenerAdd')}
            title={t('endpoints.listenerAddTip')}
            onChange={(e) => setTyped(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault();
                add();
              }
            }}
          />
          <button type="button" className="btn btn-secondary" onClick={add} disabled={!canAdd} title={t('endpoints.listenerAddTip')}>
            {t('endpoints.listenerAdd')}
          </button>
        </div>
      )}
    </fieldset>
  );
}

EndpointListenersPicker.propTypes = {
  value: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
  available: PropTypes.arrayOf(
    PropTypes.shape({ id: PropTypes.string.isRequired, hostname: PropTypes.string, port: PropTypes.number, ssl: PropTypes.bool })
  ),
  readOnly: PropTypes.bool,
};
