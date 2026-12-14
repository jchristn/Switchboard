import { useId } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Icons } from '../ui';
import {
  SECRET_MASK,
  defaultCors,
  defaultErrorTemplate,
  defaultForwarding,
  defaultHistoryRedaction,
  defaultRedactionRule,
  generateSecret,
  secretState,
  withDefaults,
  RANGES,
} from '../../utils/policies';
import { CheckboxField, NumberField, StringListEditor, TextField, RowActions, FieldHint } from './PolicyControls';
import { CorsFields, TemplateHelp } from './EndpointPolicyEditor';
import RedactionRulesEditor from './RedactionRulesEditor';
import './policies.css';

// Global (settings page) editors for the v6 runtime-editable settings. Each takes the current value and
// an onChange(newValue) callback for its settings path.

export function ForwardingSettingsEditor({ value, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const f = withDefaults(defaultForwarding(), value);
  const patch = (k, v) => onChange({ ...f, [k]: v });
  return (
    <div className="pol-settings-block">
      <StringListEditor
        label={t('policies.settings.trustedProxies')}
        values={f.trustedProxies}
        placeholder="10.0.0.0/8"
        hint={t('policies.settings.trustedProxiesHint')}
        tip={t('policies.settings.trustedProxiesTip')}
        readOnly={readOnly}
        onChange={(v) => patch('trustedProxies', v)}
      />
      {[
        'trustXForwardedHeaders',
        'trustForwardedHeader',
        'sendXForwardedFor',
        'sendXForwardedProto',
        'sendXForwardedHost',
        'sendXForwardedPort',
      ].map((k) => (
        <CheckboxField key={k} label={t(`policies.settings.${k}`)} tip={t(`policies.settings.${k}Tip`)} checked={f[k]} readOnly={readOnly} onChange={(v) => patch(k, v)} />
      ))}
    </div>
  );
}

ForwardingSettingsEditor.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

export function GlobalCorsEditor({ value, onChange, readOnly = false }) {
  const { t } = useTranslation();
  return (
    <div className="pol-settings-block">
      <p className="pol-help" title={t('policies.settings.corsTip')}>
        {t('policies.settings.corsHint')}
      </p>
      <CorsFields cors={withDefaults(defaultCors(), value)} readOnly={readOnly} onChange={onChange} />
    </div>
  );
}

GlobalCorsEditor.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

export function ErrorResponsesEditor({ value, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const rows = (Array.isArray(value) ? value : []).map((r) => withDefaults(defaultErrorTemplate(), r));
  const update = (i, patch) => onChange(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const nextStatus = () => {
    const used = new Set(rows.map((r) => Number(r.statusCode)));
    for (const s of [500, 502, 503, 504, 429, 404, 403, 401, 400]) if (!used.has(s)) return s;
    return 500;
  };
  return (
    <div className="pol-settings-block">
      <p className="pol-help" title={t('policies.settings.errorResponsesTip')}>
        {t('policies.settings.errorResponsesHint')}
      </p>
      <TemplateHelp errorTemplates />
      {rows.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rows.map((r, i) => (
        <div className="pol-row pol-row--template" key={i} data-testid={`error-template-${i}`}>
          <NumberField
            label={t('policies.settings.statusCode')}
            value={r.statusCode}
            range={RANGES['errorTemplate.statusCode']}
            tip={t('policies.settings.statusCodeTip')}
            readOnly={readOnly}
            onChange={(v) => update(i, { statusCode: v })}
          />
          <TextField
            label={t('policies.settings.contentType')}
            tip={t('policies.settings.contentTypeTip')}
            value={r.contentType}
            mono
            readOnly={readOnly}
            onChange={(v) => update(i, { contentType: v })}
          />
          <TextField
            label={t('policies.settings.body')}
            tip={t('policies.settings.bodyTip')}
            value={r.body}
            multiline
            rows={3}
            mono
            readOnly={readOnly}
            onChange={(v) => update(i, { body: v })}
          />
          <RowActions
            index={i}
            count={rows.length}
            readOnly={readOnly}
            removeTip={t('policies.settings.removeTemplateTip', { status: r.statusCode })}
            onRemove={(idx) => onChange(rows.filter((_, j) => j !== idx))} />
        </div>
      ))}
      {!readOnly && (
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          title={t('policies.settings.addTemplateTip')}
          onClick={() => onChange([...rows, { ...defaultErrorTemplate(), statusCode: nextStatus() }])}
        >
          <Icons.Plus size={14} />
          {t('policies.settings.addTemplate')}
        </button>
      )}
    </div>
  );
}

ErrorResponsesEditor.propTypes = {
  value: PropTypes.array,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

// Masked secret: the server returns SECRET_MASK when a secret is stored and keeps the stored value when
// the mask comes back. The input shows empty while untouched; typing replaces; clearing the input
// restores the mask (keep); "Clear stored secret" sends an empty string (server then generates a random
// per-process secret).
export function AffinitySecretEditor({ value, originalValue, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const id = useId();
  const state = secretState(value);
  const hadStored = originalValue === SECRET_MASK;
  const status =
    state === 'stored'
      ? t('policies.settings.secretStored')
      : state === 'cleared'
        ? t('policies.settings.secretWillClear')
        : state === 'unset'
          ? t('policies.settings.secretNotSet')
          : null;
  return (
    <div className="pol-settings-block">
      <div className="form-group pol-field">
        <label className="form-label" htmlFor={id} title={t('policies.settings.affinityCookieSecretTip')}>
          {t('policies.settings.affinityCookieSecret')}
        </label>
        <div className="pol-secret">
          <input
            id={id}
            type="password"
            autoComplete="new-password"
            className="form-input pol-mono"
            value={state === 'changed' ? value : ''}
            placeholder={state === 'stored' ? SECRET_MASK : ''}
            title={t('policies.settings.affinityCookieSecretTip')}
            disabled={readOnly}
            onChange={(e) => {
              const v = e.target.value;
              // Emptying the input means "keep what is stored" (or stay unset).
              if (v === '') onChange(hadStored ? SECRET_MASK : originalValue ?? null);
              else onChange(v);
            }}
          />
          {!readOnly && (
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              title={t('policies.settings.generateSecretTip')}
              onClick={() => onChange(generateSecret())}
            >
              {t('policies.generate')}
            </button>
          )}
          {!readOnly && hadStored && state !== 'cleared' && (
            <button type="button" className="btn btn-secondary btn-sm" title={t('policies.settings.clearSecretTip')} onClick={() => onChange('')}>
              {t('policies.settings.clearSecret')}
            </button>
          )}
          {!readOnly && hadStored && state !== 'stored' && (
            <button type="button" className="btn btn-secondary btn-sm" title={t('policies.settings.keepSecretTip')} onClick={() => onChange(SECRET_MASK)}>
              {t('policies.settings.keepSecret')}
            </button>
          )}
        </div>
        {status && (
          <span className="pol-secret-status" data-state={state} title={t(`policies.settings.secretStateTips.${state}`)}>
            {status}
          </span>
        )}
        <FieldHint>{t('policies.settings.affinityCookieSecretHint')}</FieldHint>
      </div>
    </div>
  );
}

AffinitySecretEditor.propTypes = {
  value: PropTypes.string,
  originalValue: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

// Request history redaction (RequestHistory.Redaction, 7.4.0): the rules every endpoint starts from and the key Hash
// rules use. The key is a stored secret: the server returns it masked, and the mask sent back keeps it.
export function HistoryRedactionEditor({ value, originalHashKey, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const id = useId();
  const v = withDefaults({ ...defaultHistoryRedaction(), hashKey: null }, value);
  delete v.replaceGlobalRules;
  const rules = (Array.isArray(v.rules) ? v.rules : []).map((r) => withDefaults(defaultRedactionRule(), r));
  const state = secretState(v.hashKey);
  const hadStored = originalHashKey === SECRET_MASK;
  const setKey = (k) => onChange({ ...v, rules, hashKey: k });
  const status =
    state === 'stored'
      ? t('policies.settings.secretStored')
      : state === 'cleared'
        ? t('policies.settings.secretWillClear')
        : state === 'unset'
          ? t('policies.redaction.hashKeyDerived')
          : null;
  return (
    <div className="pol-settings-block">
      <p className="pol-help" title={t('policies.redaction.globalHelpTip')}>
        {t('policies.redaction.globalHelp')}
      </p>
      <RedactionRulesEditor rules={rules} readOnly={readOnly} idPrefix="global-redaction" onChange={(r) => onChange({ ...v, rules: r })} />
      <div className="form-group pol-field">
        <label className="form-label" htmlFor={id} title={t('policies.redaction.hashKeyTip')}>
          {t('policies.redaction.hashKey')}
        </label>
        <div className="pol-secret">
          <input
            id={id}
            type="password"
            autoComplete="new-password"
            className="form-input pol-mono"
            value={state === 'changed' ? v.hashKey : ''}
            placeholder={state === 'stored' ? SECRET_MASK : ''}
            title={t('policies.redaction.hashKeyTip')}
            disabled={readOnly}
            onChange={(e) => {
              const k = e.target.value;
              if (k === '') setKey(hadStored ? SECRET_MASK : originalHashKey ?? null);
              else setKey(k);
            }}
          />
          {!readOnly && (
            <button type="button" className="btn btn-secondary btn-sm" title={t('policies.settings.generateSecretTip')} onClick={() => setKey(generateSecret())}>
              {t('policies.generate')}
            </button>
          )}
          {!readOnly && hadStored && state !== 'cleared' && (
            <button type="button" className="btn btn-secondary btn-sm" title={t('policies.settings.clearSecretTip')} onClick={() => setKey('')}>
              {t('policies.settings.clearSecret')}
            </button>
          )}
          {!readOnly && hadStored && state !== 'stored' && (
            <button type="button" className="btn btn-secondary btn-sm" title={t('policies.settings.keepSecretTip')} onClick={() => setKey(SECRET_MASK)}>
              {t('policies.settings.keepSecret')}
            </button>
          )}
        </div>
        {status && (
          <span className="pol-secret-status" data-state={state} title={state === 'unset' ? t('policies.redaction.hashKeyDerivedTip') : t(`policies.settings.secretStateTips.${state}`)}>
            {status}
          </span>
        )}
        <FieldHint>{t('policies.redaction.hashKeyHint')}</FieldHint>
      </div>
    </div>
  );
}

HistoryRedactionEditor.propTypes = {
  value: PropTypes.object,
  originalHashKey: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};
