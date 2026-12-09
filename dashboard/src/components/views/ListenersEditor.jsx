import { useState, useId } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, ConfirmModal, Icons } from '../ui';
import {
  SECRET_MASK,
  listenerLists,
  listenerPath,
  keepAliveOn,
  newHttpListener,
  newTcpListener,
  issueMessage,
  renameCounts,
  renameConflicts,
  renameKey,
  ACCEPT_PROXY_PROTOCOLS,
  PROXY_HEADER_TIMEOUT,
  acceptProxyProtocolOf,
  parseTrustedProxies,
} from '../../utils/listeners';

// Example IDs shown as placeholders (identifiers, not prose, so they are not translated).
const EXAMPLE_HTTP_ID = 'default';
const EXAMPLE_TCP_ID = 'resp';

// Purpose-built form for the gateway listeners (Listeners.Http and Listeners.Tcp) on the Settings page. It edits the
// socket fields operators change (ID, address, port, TLS, keep-alive, connection limit, and on a TCP listener the
// inbound PROXY protocol: AcceptProxyProtocol, TrustedProxies, ProxyHeaderTimeoutMs); every other listener option
// in the settings tree (protocols, timeouts, headers) is kept as it is. Listeners are read at startup, so a saved
// change needs a restart (D13); the section carries the restart-required badge.
//
// originalIds (listenerIds) holds each listener's ID as loaded, by kind and position, so a changed ID is a rename
// (the endpoints that name it follow on save) and not a new listener. onChange(value, originalIds) passes it back
// whenever a listener is added or removed. renamePreviews holds the server's preview of each rename (references, by
// renameKey(from, to)), so a renamed listener's hint says what a save updates or why it would refuse the rename.
export default function ListenersEditor({ value, original, originalIds, renamePreviews, readOnly, errors = {}, onChange }) {
  const { t } = useTranslation();
  const { http, tcp } = listenerLists(value);
  const ids = {
    http: http.map((_, i) => originalIds?.http?.[i] ?? ''),
    tcp: tcp.map((_, i) => originalIds?.tcp?.[i] ?? ''),
  };
  const [removing, setRemoving] = useState(null); // { kind, index, id }

  const update = (kind, index, patch) => {
    const lists = { http: [...http], tcp: [...tcp] };
    lists[kind][index] = { ...lists[kind][index], ...patch };
    onChange({ ...(value || {}), http: lists.http, tcp: lists.tcp }, ids);
  };

  const updateIo = (index, patch) => {
    const current = http[index]?.io || {};
    update('http', index, { io: { ...current, ...patch } });
  };

  // The loaded ID when this listener's ID was changed, else null.
  const renamedFrom = (kind, index, id) => {
    const from = ids[kind][index];
    const to = String(id ?? '').trim();
    return from && to && from !== to ? from : null;
  };

  // The hint under a renamed listener's ID: what the save updates, or why the save would refuse the rename.
  const renameHint = (kind, index, id) => {
    const from = renamedFrom(kind, index, id);
    if (!from) return null;
    const refs = renamePreviews?.[renameKey(from, String(id ?? '').trim())];
    if (!refs) return t('settings.listenerEditor.renameHint', { from });
    const reasons = renameConflicts(refs);
    if (reasons.length > 0) return t('settings.listenerEditor.renameHintBlocked', { from, reason: reasons.join(' ') });
    return t('settings.listenerEditor.renameHintCounts', { from, ...renameCounts(refs) });
  };

  const updateSsl = (index, patch) => {
    const current = http[index]?.ssl || {};
    update('http', index, { ssl: { ...current, ...patch } });
  };

  const add = (kind) => {
    const lists = { http: [...http], tcp: [...tcp] };
    lists[kind].push(kind === 'http' ? newHttpListener() : newTcpListener());
    const next = { http: [...ids.http], tcp: [...ids.tcp] };
    next[kind].push('');
    onChange({ ...(value || {}), http: lists.http, tcp: lists.tcp }, next);
  };

  const remove = () => {
    if (!removing) return;
    const lists = { http: [...http], tcp: [...tcp] };
    lists[removing.kind].splice(removing.index, 1);
    const next = { http: [...ids.http], tcp: [...ids.tcp] };
    next[removing.kind].splice(removing.index, 1);
    onChange({ ...(value || {}), http: lists.http, tcp: lists.tcp }, next);
    setRemoving(null);
  };

  // A listener whose ID had a stored certificate password keeps it while the field is left empty.
  const storedPasswordIds = new Set(
    listenerLists(original)
      .http.filter((l) => l?.ssl?.pfxCertificatePassword === SECRET_MASK && l?.id)
      .map((l) => String(l.id).trim().toLowerCase())
  );

  const fieldErrors = (path) => (errors[path] || []).map((issue) => issueMessage(issue, t));

  // Issues for a list field: the list itself and each of its entries (path[0], path[1], ...).
  const listErrors = (path) =>
    Object.keys(errors)
      .filter((key) => key === path || (key.startsWith(`${path}[`) && /^\[\d+\]$/.test(key.slice(path.length))))
      .flatMap((key) => fieldErrors(key));

  return (
    <div className="settings-listener-editor">
      <p className="settings-note" title={t('settings.listenerEditor.introTip')}>
        {t('settings.listenerEditor.intro')}
      </p>

      <ListenerGroup
        title={t('settings.listenerEditor.httpTitle')}
        tip={t('settings.listenerEditor.httpTitleTip')}
        emptyText={t('settings.listenerEditor.httpNone')}
        count={http.length}
        addLabel={t('settings.listenerEditor.addHttp')}
        addTip={t('settings.listenerEditor.addHttpTip')}
        onAdd={() => add('http')}
        readOnly={readOnly}
      >
        {http.map((l, i) => {
          const path = listenerPath('http', i);
          const ssl = l?.ssl || {};
          const hadStored =
            storedPasswordIds.has(
              String(l?.id ?? '')
                .trim()
                .toLowerCase()
            ) || storedPasswordIds.has(ids.http[i].toLowerCase());
          const password = ssl.pfxCertificatePassword;
          return (
            <ListenerCard
              key={`http-${i}`}
              kind="http"
              index={i}
              id={l?.id}
              tls={!!ssl.enable}
              readOnly={readOnly}
              onRemove={() => setRemoving({ kind: 'http', index: i, id: l?.id || '' })}
            >
              <TextField
                label={t('settings.listenerEditor.fieldId')}
                tip={t('settings.listenerEditor.fieldIdTip')}
                value={l?.id ?? ''}
                placeholder={EXAMPLE_HTTP_ID}
                mono
                readOnly={readOnly}
                errors={fieldErrors(`${path}.Id`)}
                hint={renameHint('http', i, l?.id)}
                onChange={(v) => update('http', i, { id: v })}
              />
              <TextField
                label={t('settings.listenerEditor.fieldHostname')}
                tip={t('settings.listenerEditor.fieldHostnameTip')}
                value={l?.hostname ?? ''}
                placeholder="*"
                mono
                readOnly={readOnly}
                errors={fieldErrors(`${path}.Hostname`)}
                onChange={(v) => update('http', i, { hostname: v })}
              />
              <PortField
                label={t('settings.listenerEditor.fieldPort')}
                tip={t('settings.listenerEditor.fieldPortTip')}
                value={l?.port}
                readOnly={readOnly}
                errors={fieldErrors(`${path}.Port`)}
                onChange={(v) => update('http', i, { port: v })}
              />
              <ToggleField
                label={t('settings.listenerEditor.fieldKeepAlive')}
                tip={t('settings.listenerEditor.fieldKeepAliveTip')}
                checked={keepAliveOn(l)}
                readOnly={readOnly}
                onChange={(v) => updateIo(i, { enableKeepAlive: v })}
              />
              <ToggleField
                label={t('settings.listenerEditor.fieldTls')}
                tip={t('settings.listenerEditor.fieldTlsTip')}
                checked={!!ssl.enable}
                readOnly={readOnly}
                onChange={(v) => updateSsl(i, { enable: v })}
              />
              {ssl.enable && (
                <>
                  <TextField
                    label={t('settings.listenerEditor.fieldPfxFile')}
                    tip={t('settings.listenerEditor.fieldPfxFileTip')}
                    value={ssl.pfxCertificateFile ?? ''}
                    placeholder="/certs/gateway.pfx"
                    mono
                    readOnly={readOnly}
                    errors={fieldErrors(`${path}.Ssl.PfxCertificateFile`)}
                    onChange={(v) => updateSsl(i, { pfxCertificateFile: v === '' ? null : v })}
                  />
                  <PasswordField
                    label={t('settings.listenerEditor.fieldPfxPassword')}
                    tip={t('settings.listenerEditor.fieldPfxPasswordTip')}
                    value={password === SECRET_MASK ? '' : (password ?? '')}
                    placeholder={
                      password === SECRET_MASK
                        ? t('settings.listenerEditor.passwordStored')
                        : t('settings.listenerEditor.passwordNone')
                    }
                    readOnly={readOnly}
                    errors={fieldErrors(`${path}.Ssl.PfxCertificatePassword`)}
                    onChange={(v) =>
                      updateSsl(i, {
                        pfxCertificatePassword: v === '' ? (hadStored ? SECRET_MASK : null) : v,
                      })
                    }
                  />
                  <ToggleField
                    label={t('settings.listenerEditor.fieldMutualTls')}
                    tip={t('settings.listenerEditor.fieldMutualTlsTip')}
                    checked={!!ssl.mutuallyAuthenticate}
                    readOnly={readOnly}
                    onChange={(v) => updateSsl(i, { mutuallyAuthenticate: v })}
                  />
                </>
              )}
            </ListenerCard>
          );
        })}
      </ListenerGroup>

      <ListenerGroup
        title={t('settings.listenerEditor.tcpTitle')}
        tip={t('settings.listenerEditor.tcpTitleTip')}
        emptyText={t('settings.listenerEditor.tcpNone')}
        count={tcp.length}
        addLabel={t('settings.listenerEditor.addTcp')}
        addTip={t('settings.listenerEditor.addTcpTip')}
        onAdd={() => add('tcp')}
        readOnly={readOnly}
      >
        {tcp.map((l, i) => {
          const path = listenerPath('tcp', i);
          const proxyMode = acceptProxyProtocolOf(l);
          const proxyErrors = listErrors(`${path}.TrustedProxies`);
          // Shown while a header is accepted, and while the list has a problem the save would report.
          const showProxy = proxyMode !== 'None' || proxyErrors.length > 0;
          return (
            <ListenerCard
              key={`tcp-${i}`}
              kind="tcp"
              index={i}
              id={l?.id}
              readOnly={readOnly}
              onRemove={() => setRemoving({ kind: 'tcp', index: i, id: l?.id || '' })}
            >
              <TextField
                label={t('settings.listenerEditor.fieldId')}
                tip={t('settings.listenerEditor.fieldIdTip')}
                value={l?.id ?? ''}
                placeholder={EXAMPLE_TCP_ID}
                mono
                readOnly={readOnly}
                errors={fieldErrors(`${path}.Id`)}
                hint={renameHint('tcp', i, l?.id)}
                onChange={(v) => update('tcp', i, { id: v })}
              />
              <TextField
                label={t('settings.listenerEditor.fieldIpAddress')}
                tip={t('settings.listenerEditor.fieldIpAddressTip')}
                value={l?.ipAddress ?? ''}
                placeholder="0.0.0.0"
                mono
                readOnly={readOnly}
                errors={fieldErrors(`${path}.IpAddress`)}
                onChange={(v) => update('tcp', i, { ipAddress: v })}
              />
              <PortField
                label={t('settings.listenerEditor.fieldPort')}
                tip={t('settings.listenerEditor.fieldPortTip')}
                value={l?.port}
                readOnly={readOnly}
                errors={fieldErrors(`${path}.Port`)}
                onChange={(v) => update('tcp', i, { port: v })}
              />
              <NumberField
                label={t('settings.listenerEditor.fieldMaxConnections')}
                tip={t('settings.listenerEditor.fieldMaxConnectionsTip')}
                value={l?.maxConnections ?? 0}
                min={0}
                max={1000000}
                readOnly={readOnly}
                onChange={(v) => update('tcp', i, { maxConnections: v })}
              />
              <SelectField
                label={t('settings.listenerEditor.fieldAcceptProxy')}
                tip={t('settings.listenerEditor.fieldAcceptProxyTip')}
                value={proxyMode}
                options={ACCEPT_PROXY_PROTOCOLS.map((mode) => ({
                  value: mode,
                  label: t(`settings.listenerEditor.acceptProxyOptions.${mode}`),
                }))}
                readOnly={readOnly}
                errors={fieldErrors(`${path}.AcceptProxyProtocol`)}
                onChange={(v) => update('tcp', i, { acceptProxyProtocol: v })}
              />
              {showProxy && (
                <>
                  <ListField
                    label={t('settings.listenerEditor.fieldTrustedProxies')}
                    tip={t('settings.listenerEditor.fieldTrustedProxiesTip')}
                    values={Array.isArray(l?.trustedProxies) ? l.trustedProxies : []}
                    placeholder="10.0.0.0/8, 192.0.2.10"
                    readOnly={readOnly}
                    errors={proxyErrors}
                    onChange={(v) => update('tcp', i, { trustedProxies: v })}
                  />
                  <NumberField
                    label={t('settings.listenerEditor.fieldProxyHeaderTimeout')}
                    tip={t('settings.listenerEditor.fieldProxyHeaderTimeoutTip')}
                    value={l?.proxyHeaderTimeoutMs ?? PROXY_HEADER_TIMEOUT.default}
                    min={PROXY_HEADER_TIMEOUT.min}
                    max={PROXY_HEADER_TIMEOUT.max}
                    readOnly={readOnly}
                    onChange={(v) => update('tcp', i, { proxyHeaderTimeoutMs: v })}
                  />
                </>
              )}
            </ListenerCard>
          );
        })}
      </ListenerGroup>

      <p className="form-hint" title={t('settings.listenerEditor.otherOptionsTip')}>
        {t('settings.listenerEditor.otherOptions')}
      </p>

      <ConfirmModal
        open={!!removing}
        onCancel={() => setRemoving(null)}
        onConfirm={remove}
        title={
          removing?.id
            ? t('settings.listenerEditor.removeConfirmTitle', { id: removing.id })
            : t('settings.listenerEditor.removeConfirmTitleUnnamed')
        }
        message={t('settings.listenerEditor.removeConfirmBody', { id: removing?.id || '' })}
        variant="danger"
        confirmLabel={t('settings.listenerEditor.remove')}
        confirmTip={t('settings.listenerEditor.removeConfirmTip')}
      />
    </div>
  );
}

ListenersEditor.propTypes = {
  value: PropTypes.object,
  original: PropTypes.object,
  originalIds: PropTypes.shape({
    http: PropTypes.arrayOf(PropTypes.string),
    tcp: PropTypes.arrayOf(PropTypes.string),
  }),
  renamePreviews: PropTypes.object,
  readOnly: PropTypes.bool,
  errors: PropTypes.object,
  onChange: PropTypes.func.isRequired,
};

// ---------------------------------------------------------------------------
function ListenerGroup({
  title,
  tip,
  emptyText,
  count,
  addLabel,
  addTip,
  onAdd,
  readOnly,
  children,
}) {
  return (
    <div className="settings-listener-group">
      <div className="settings-listener-group__header">
        <h3 className="settings-listener-group__title" title={tip}>
          {title}
        </h3>
        {!readOnly && (
          <button type="button" className="btn btn-secondary btn-sm" onClick={onAdd} title={addTip}>
            <Icons.Plus size={15} />
            {addLabel}
          </button>
        )}
      </div>
      {count === 0 ? (
        <p className="form-hint">{emptyText}</p>
      ) : (
        <div className="settings-listener-list">{children}</div>
      )}
    </div>
  );
}

ListenerGroup.propTypes = {
  title: PropTypes.string.isRequired,
  tip: PropTypes.string,
  emptyText: PropTypes.string.isRequired,
  count: PropTypes.number.isRequired,
  addLabel: PropTypes.string.isRequired,
  addTip: PropTypes.string,
  onAdd: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  children: PropTypes.node,
};

function ListenerCard({ kind, index, id, tls, readOnly, onRemove, children }) {
  const { t } = useTranslation();
  const name = String(id ?? '').trim();
  const typeLabel = kind === 'tcp' ? 'TCP' : tls ? 'HTTPS' : 'HTTP';
  const unnamed = t(
    kind === 'tcp' ? 'settings.listenerEditor.unnamedTcp' : 'settings.listenerEditor.unnamedHttp',
    { n: index + 1 }
  );
  const headingId = useId();
  return (
    <div className="settings-listener" role="group" aria-labelledby={headingId}>
      <div className="settings-listener__header">
        <div id={headingId} className="settings-listener__heading">
          <span className={name ? 'settings-listener__name mono' : 'settings-listener__name'}>
            {name || unnamed}
          </span>
          <Badge
            tone={kind === 'tcp' ? 'neutral' : 'info'}
            title={t('settings.listenerEditor.typeTip')}
          >
            {typeLabel}
          </Badge>
        </div>
        {!readOnly && (
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            onClick={onRemove}
            title={t('settings.listenerEditor.removeTip', { id: name || unnamed })}
            aria-label={t('settings.listenerEditor.removeLabel', { id: name || unnamed })}
          >
            <Icons.Trash size={15} />
            {t('settings.listenerEditor.remove')}
          </button>
        )}
      </div>
      <div className="settings-fields">{children}</div>
    </div>
  );
}

ListenerCard.propTypes = {
  kind: PropTypes.oneOf(['http', 'tcp']).isRequired,
  index: PropTypes.number.isRequired,
  id: PropTypes.string,
  tls: PropTypes.bool,
  readOnly: PropTypes.bool,
  onRemove: PropTypes.func.isRequired,
  children: PropTypes.node,
};

// ---------------------------------------------------------------------------
// Small labeled controls with their inline errors.
function FieldErrors({ id, errors }) {
  if (!errors || errors.length === 0) return null;
  return (
    <ul id={id} className="settings-field__errors" role="alert">
      {errors.map((e) => (
        <li key={e}>{e}</li>
      ))}
    </ul>
  );
}

FieldErrors.propTypes = {
  id: PropTypes.string.isRequired,
  errors: PropTypes.arrayOf(PropTypes.string),
};

function FieldShell({ id, label, tip, errors, hint, children }) {
  return (
    <div className="settings-field">
      <label className="form-label" htmlFor={id} title={tip}>
        {label}
      </label>
      {children}
      {hint && <p className="form-hint">{hint}</p>}
      <FieldErrors id={`${id}-errors`} errors={errors} />
    </div>
  );
}

FieldShell.propTypes = {
  id: PropTypes.string.isRequired,
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  errors: PropTypes.arrayOf(PropTypes.string),
  hint: PropTypes.string,
  children: PropTypes.node,
};

const invalidProps = (id, errors) =>
  errors && errors.length > 0 ? { 'aria-invalid': true, 'aria-describedby': `${id}-errors` } : {};

function TextField({ label, tip, value, placeholder, mono, readOnly, errors, hint, onChange }) {
  const id = useId();
  return (
    <FieldShell id={id} label={label} tip={tip} errors={errors} hint={hint}>
      <input
        id={id}
        type="text"
        className={mono ? 'form-input mono' : 'form-input'}
        value={value}
        placeholder={placeholder}
        title={tip}
        disabled={readOnly}
        spellCheck={false}
        autoComplete="off"
        onChange={(e) => onChange(e.target.value)}
        {...invalidProps(id, errors)}
      />
    </FieldShell>
  );
}

TextField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  value: PropTypes.string,
  placeholder: PropTypes.string,
  mono: PropTypes.bool,
  readOnly: PropTypes.bool,
  errors: PropTypes.arrayOf(PropTypes.string),
  hint: PropTypes.string,
  onChange: PropTypes.func.isRequired,
};

// Ports stay empty while typed empty (validation reports it), so an unset port is never sent as 0 by accident.
function PortField({ label, tip, value, readOnly, errors, onChange }) {
  const id = useId();
  return (
    <FieldShell id={id} label={label} tip={tip} errors={errors}>
      <input
        id={id}
        type="number"
        className="form-input"
        value={value ?? ''}
        min={1}
        max={65535}
        placeholder="8000"
        title={tip}
        disabled={readOnly}
        onChange={(e) => {
          const v = e.target.value;
          onChange(v === '' ? '' : Number(v));
        }}
        {...invalidProps(id, errors)}
      />
    </FieldShell>
  );
}

PortField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  value: PropTypes.oneOfType([PropTypes.number, PropTypes.string]),
  readOnly: PropTypes.bool,
  errors: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
};

// Clamped to the server's range, as the server clamps it too.
function NumberField({ label, tip, value, min, max, readOnly, onChange }) {
  const id = useId();
  return (
    <FieldShell id={id} label={label} tip={tip}>
      <input
        id={id}
        type="number"
        className="form-input"
        value={value}
        min={min}
        max={max}
        title={tip}
        disabled={readOnly}
        onChange={(e) => {
          const n = Number(e.target.value);
          onChange(Number.isNaN(n) ? min : Math.min(max, Math.max(min, Math.trunc(n))));
        }}
      />
    </FieldShell>
  );
}

NumberField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  value: PropTypes.number,
  min: PropTypes.number.isRequired,
  max: PropTypes.number.isRequired,
  readOnly: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
};

// Comma- or newline-separated entries stored as an array (trimmed, blanks dropped). The typed text is kept while it
// still reads as the stored entries, so a trailing comma or new line can be typed; a change from elsewhere replaces it.
function ListField({ label, tip, values, placeholder, readOnly, errors, onChange }) {
  const id = useId();
  const joined = values.join(', ');
  const [text, setText] = useState(joined);
  const shown = sameEntries(parseTrustedProxies(text), values) ? text : joined;
  return (
    <FieldShell id={id} label={label} tip={tip} errors={errors}>
      <textarea
        id={id}
        className="form-input mono"
        rows={2}
        value={shown}
        placeholder={placeholder}
        title={tip}
        disabled={readOnly}
        spellCheck={false}
        autoComplete="off"
        onChange={(e) => {
          setText(e.target.value);
          onChange(parseTrustedProxies(e.target.value));
        }}
        {...invalidProps(id, errors)}
      />
    </FieldShell>
  );
}

const sameEntries = (a, b) => a.length === b.length && a.every((v, i) => v === b[i]);

ListField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  values: PropTypes.arrayOf(PropTypes.string).isRequired,
  placeholder: PropTypes.string,
  readOnly: PropTypes.bool,
  errors: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
};

function SelectField({ label, tip, value, options, readOnly, errors, onChange }) {
  const id = useId();
  return (
    <FieldShell id={id} label={label} tip={tip} errors={errors}>
      <select
        id={id}
        className="form-input"
        value={value}
        title={tip}
        disabled={readOnly}
        onChange={(e) => onChange(e.target.value)}
        {...invalidProps(id, errors)}
      >
        {options.map((o) => (
          <option key={o.value} value={o.value}>
            {o.label}
          </option>
        ))}
      </select>
    </FieldShell>
  );
}

SelectField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  value: PropTypes.string.isRequired,
  options: PropTypes.arrayOf(
    PropTypes.shape({ value: PropTypes.string.isRequired, label: PropTypes.string.isRequired })
  ).isRequired,
  readOnly: PropTypes.bool,
  errors: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
};

function PasswordField({ label, tip, value, placeholder, readOnly, errors, onChange }) {
  const id = useId();
  return (
    <FieldShell id={id} label={label} tip={tip} errors={errors}>
      <input
        id={id}
        type="password"
        className="form-input"
        autoComplete="new-password"
        value={value}
        placeholder={placeholder}
        title={tip}
        disabled={readOnly}
        onChange={(e) => onChange(e.target.value)}
        {...invalidProps(id, errors)}
      />
    </FieldShell>
  );
}

PasswordField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  value: PropTypes.string,
  placeholder: PropTypes.string,
  readOnly: PropTypes.bool,
  errors: PropTypes.arrayOf(PropTypes.string),
  onChange: PropTypes.func.isRequired,
};

function ToggleField({ label, tip, checked, readOnly, onChange }) {
  const id = useId();
  return (
    <div className="settings-field settings-field--toggle">
      <label className="settings-toggle" htmlFor={id} title={tip}>
        <input
          id={id}
          type="checkbox"
          checked={checked}
          onChange={(e) => onChange(e.target.checked)}
          disabled={readOnly}
          title={tip}
        />
        <span className="settings-toggle__track" aria-hidden="true">
          <span className="settings-toggle__thumb" />
        </span>
        <span className="settings-toggle__label">{label}</span>
      </label>
    </div>
  );
}

ToggleField.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  checked: PropTypes.bool,
  readOnly: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
};
