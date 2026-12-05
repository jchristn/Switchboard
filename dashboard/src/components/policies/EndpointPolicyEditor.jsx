import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, Icons } from '../ui';
import {
  KEY_SOURCES,
  KEY_SOURCES_NEEDING_NAME,
  MATCH_SOURCES,
  MATCH_OPERATORS,
  VALUELESS_OPERATORS,
  HEADER_PHASES,
  HEADER_ACTIONS,
  IP_FILTER_MODES,
  PINNING_FALLBACKS,
  SAME_SITE_VALUES,
  HTTP_METHODS,
  RANGES,
  defaultCors,
  defaultMatchCondition,
  defaultHeaderRule,
  defaultStaticKey,
  defaultPinningRule,
  normalizeEndpointPolicies,
  sectionSummary,
  setIn,
} from '../../utils/policies';
import {
  TextField,
  NumberField,
  CheckboxField,
  SelectField,
  SecretField,
  StringListEditor,
  KeyValueEditor,
  RowActions,
  moveItem,
  FieldHint,
} from './PolicyControls';
import './policies.css';

export const ENDPOINT_POLICY_SECTIONS = [
  'hosts',
  'match',
  'headers',
  'rateLimit',
  'cors',
  'affinity',
  'auth',
  'ipFilter',
  'maintenance',
  'retry',
  'timeouts',
  'pinning',
];

const JWT_ALGORITHMS = ['HS256', 'HS384', 'HS512', 'RS256', 'RS384', 'RS512', 'PS256', 'PS384', 'PS512', 'ES256', 'ES384', 'ES512'];

// Editor for every v6 endpoint policy. `form` is the whole endpoint object (camelCase); `setForm` is a
// React state setter, called with updater functions so rapid edits never race. `boundOrigins` is the
// list of origin identifiers bound to the endpoint (null when unknown, e.g. while creating).
export default function EndpointPolicyEditor({ form, setForm, readOnly = false, boundOrigins = null, initialSection = 'hosts' }) {
  const { t } = useTranslation();
  const [section, setSection] = useState(initialSection);
  const p = normalizeEndpointPolicies(form);
  const summary = sectionSummary(form);

  // Every edit goes through the normalized object, so missing members materialize with defaults and
  // unknown members are preserved.
  const set = (path, value) => setForm((prev) => setIn(normalizeEndpointPolicies(prev), path, value));

  const shared = { p, set, readOnly, t };

  return (
    <div className="pol-editor">
      <nav className="pol-nav" aria-label={t('policies.tab')} role="tablist" aria-orientation="vertical">
        {ENDPOINT_POLICY_SECTIONS.map((key) => {
          const s = summary[key];
          const indicator =
            typeof s === 'number' ? (s > 0 ? String(s) : null) : s === true ? t('policies.enabled') : null;
          return (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={section === key}
              className={`pol-nav__item ${section === key ? 'pol-nav__item--active' : ''}`.trim()}
              onClick={() => setSection(key)}
            >
              <span>{t(`policies.sections.${key}`)}</span>
              {indicator && <span className="pol-nav__count">{indicator}</span>}
            </button>
          );
        })}
      </nav>
      <section className="pol-panel" role="tabpanel" aria-label={t(`policies.sections.${section}`)}>
        <h3 className="pol-panel__title">{t(`policies.sections.${section}`)}</h3>
        {section === 'hosts' && <HostsSection {...shared} />}
        {section === 'match' && <MatchSection {...shared} />}
        {section === 'headers' && <HeaderRulesSection {...shared} />}
        {section === 'rateLimit' && <RateLimitSection {...shared} />}
        {section === 'cors' && <EndpointCorsSection {...shared} />}
        {section === 'affinity' && <AffinitySection {...shared} />}
        {section === 'auth' && <AuthSection {...shared} />}
        {section === 'ipFilter' && <IpFilterSection {...shared} />}
        {section === 'maintenance' && <MaintenanceSection {...shared} />}
        {section === 'retry' && <RetrySection {...shared} />}
        {section === 'timeouts' && <TimeoutsSection {...shared} />}
        {section === 'pinning' && <PinningSection {...shared} boundOrigins={boundOrigins} />}
      </section>
    </div>
  );
}

EndpointPolicyEditor.propTypes = {
  form: PropTypes.object.isRequired,
  setForm: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  boundOrigins: PropTypes.arrayOf(PropTypes.string),
  initialSection: PropTypes.oneOf(ENDPOINT_POLICY_SECTIONS),
};

const sectionPropTypes = {
  p: PropTypes.object.isRequired,
  set: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
};

function Help({ children }) {
  return <p className="pol-help">{children}</p>;
}

Help.propTypes = { children: PropTypes.node };

export function TemplateHelp({ errorTemplates = false }) {
  const { t } = useTranslation();
  return (
    <details className="pol-template-help">
      <summary>{t('policies.templateHelpTitle')}</summary>
      <p>{errorTemplates ? t('policies.errorTemplateHelp') : t('policies.templateHelp')}</p>
    </details>
  );
}

TemplateHelp.propTypes = { errorTemplates: PropTypes.bool };

function keySourceOptions(t, { includeGlobal = true, includeLegacy = false } = {}) {
  const opts = KEY_SOURCES.filter((s) => includeGlobal || s !== 'Global').map((s) => ({
    value: s,
    label: t(`policies.keySources.${s}`),
  }));
  return includeLegacy ? [{ value: '', label: t('policies.keySourceLegacy') }, ...opts] : opts;
}

// ---- Hosts ----
function HostsSection({ p, set, readOnly, t }) {
  return (
    <>
      <Help>{t('policies.hosts.help')}</Help>
      <StringListEditor
        label={t('policies.sections.hosts')}
        values={p.hosts}
        onChange={(v) => set('hosts', v)}
        readOnly={readOnly}
        placeholder={t('policies.hosts.placeholder')}
      />
    </>
  );
}
HostsSection.propTypes = sectionPropTypes;

// ---- Match conditions ----
function MatchSection({ p, set, readOnly, t }) {
  const rows = p.matchConditions;
  const update = (i, patch) => set('matchConditions', rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <>
      <Help>{t('policies.match.help')}</Help>
      {rows.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rows.map((r, i) => {
        const valueless = VALUELESS_OPERATORS.includes(r.operator);
        return (
          <div className="pol-row pol-row--match" key={i} data-testid={`match-row-${i}`}>
            <SelectField
              label={t('policies.match.source')}
              value={r.source}
              readOnly={readOnly}
              options={MATCH_SOURCES.map((s) => ({ value: s, label: t(`policies.match.sources.${s}`) }))}
              onChange={(v) => update(i, { source: v })}
            />
            <TextField label={t('policies.match.name')} value={r.name} readOnly={readOnly} mono onChange={(v) => update(i, { name: v })} />
            <SelectField
              label={t('policies.match.operator')}
              value={r.operator}
              readOnly={readOnly}
              options={MATCH_OPERATORS.map((o) => ({ value: o, label: t(`policies.match.operators.${o}`) }))}
              onChange={(v) => update(i, { operator: v })}
            />
            <TextField
              label={t('policies.match.value')}
              value={valueless ? '' : r.value}
              readOnly={readOnly || valueless}
              mono
              placeholder={valueless ? t('policies.match.valueNotUsed') : r.operator === 'In' ? t('policies.match.valueHintIn') : undefined}
              onChange={(v) => update(i, { value: v })}
            />
            <CheckboxField label={t('policies.match.ignoreCase')} checked={r.ignoreCase} readOnly={readOnly} onChange={(v) => update(i, { ignoreCase: v })} />
            <RowActions
              index={i}
              count={rows.length}
              readOnly={readOnly}
              onRemove={(idx) => set('matchConditions', rows.filter((_, j) => j !== idx))}
            />
          </div>
        );
      })}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" onClick={() => set('matchConditions', [...rows, defaultMatchCondition()])}>
          <Icons.Plus size={14} />
          {t('policies.match.addRow')}
        </button>
      )}
    </>
  );
}
MatchSection.propTypes = sectionPropTypes;

// ---- Header rules ----
function HeaderRulesSection({ p, set, readOnly, t }) {
  const rows = p.headerRules;
  const update = (i, patch) => set('headerRules', rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <>
      <Help>{t('policies.headers.help')}</Help>
      <TemplateHelp />
      {rows.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rows.map((r, i) => (
        <div className="pol-row pol-row--header" key={i} data-testid={`header-row-${i}`}>
          <SelectField
            label={t('policies.headers.phase')}
            value={r.phase}
            readOnly={readOnly}
            options={HEADER_PHASES.map((s) => ({ value: s, label: t(`policies.headers.phases.${s}`) }))}
            onChange={(v) => update(i, { phase: v })}
          />
          <SelectField
            label={t('policies.headers.action')}
            value={r.action}
            readOnly={readOnly}
            options={HEADER_ACTIONS.map((s) => ({ value: s, label: t(`policies.headers.actions.${s}`) }))}
            onChange={(v) => update(i, { action: v })}
          />
          <TextField label={t('policies.headers.name')} value={r.name} readOnly={readOnly} mono onChange={(v) => update(i, { name: v })} />
          <TextField
            label={t('policies.headers.value')}
            value={r.action === 'Remove' ? '' : r.value}
            readOnly={readOnly || r.action === 'Remove'}
            mono
            placeholder={r.action === 'Remove' ? t('policies.match.valueNotUsed') : '{client_ip}'}
            onChange={(v) => update(i, { value: v })}
          />
          <RowActions
            index={i}
            count={rows.length}
            readOnly={readOnly}
            onMove={(from, to) => set('headerRules', moveItem(rows, from, to))}
            onRemove={(idx) => set('headerRules', rows.filter((_, j) => j !== idx))}
          />
        </div>
      ))}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" onClick={() => set('headerRules', [...rows, defaultHeaderRule()])}>
          <Icons.Plus size={14} />
          {t('policies.headers.addRow')}
        </button>
      )}
    </>
  );
}
HeaderRulesSection.propTypes = sectionPropTypes;

// ---- Rate limit ----
function RateLimitSection({ p, set, readOnly, t }) {
  const rl = p.rateLimit;
  return (
    <>
      <Help>{t('policies.rateLimit.help')}</Help>
      <CheckboxField label={t('policies.rateLimit.enabled')} checked={rl.enabled} readOnly={readOnly} onChange={(v) => set('rateLimit.enabled', v)} />
      <div className="pol-grid">
        <NumberField label={t('policies.rateLimit.permitLimit')} value={rl.permitLimit} range={RANGES['rateLimit.permitLimit']} readOnly={readOnly} onChange={(v) => set('rateLimit.permitLimit', v)} />
        <NumberField label={t('policies.rateLimit.windowSeconds')} value={rl.windowSeconds} range={RANGES['rateLimit.windowSeconds']} readOnly={readOnly} onChange={(v) => set('rateLimit.windowSeconds', v)} />
        <NumberField
          label={t('policies.rateLimit.burst')}
          value={rl.burst}
          range={RANGES['rateLimit.burst']}
          hint={t('policies.rateLimit.burstHint')}
          readOnly={readOnly}
          onChange={(v) => set('rateLimit.burst', v)}
        />
        <SelectField label={t('policies.keySource')} value={rl.keySource} options={keySourceOptions(t)} readOnly={readOnly} onChange={(v) => set('rateLimit.keySource', v)} />
        <TextField
          label={t('policies.keyName')}
          value={rl.keyName}
          mono
          readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(rl.keySource)}
          hint={t('policies.keyNameHint')}
          onChange={(v) => set('rateLimit.keyName', v)}
        />
      </div>
      <CheckboxField label={t('policies.rateLimit.includeHeaders')} checked={rl.includeHeaders} readOnly={readOnly} onChange={(v) => set('rateLimit.includeHeaders', v)} />
    </>
  );
}
RateLimitSection.propTypes = sectionPropTypes;

// ---- CORS ----
// Shared by the endpoint editor (path "cors") and the global settings page.
export function CorsFields({ cors, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const c = cors || defaultCors();
  const patch = (k, v) => onChange({ ...c, [k]: v });
  return (
    <div className="pol-cors">
      <CheckboxField label={t('policies.cors.enabled')} checked={c.enabled} readOnly={readOnly} onChange={(v) => patch('enabled', v)} />
      <StringListEditor
        label={t('policies.cors.allowedOrigins')}
        values={c.allowedOrigins}
        readOnly={readOnly}
        placeholder="https://app.example.com"
        hint={t('policies.cors.allowedOriginsHint')}
        onChange={(v) => patch('allowedOrigins', v)}
      />
      <StringListEditor
        label={t('policies.cors.allowedMethods')}
        values={c.allowedMethods}
        readOnly={readOnly}
        placeholder="GET"
        suggestions={[...HTTP_METHODS, '*']}
        onChange={(v) => patch('allowedMethods', [...new Set(v.map((m) => String(m).toUpperCase()))])}
      />
      <StringListEditor label={t('policies.cors.allowedHeaders')} values={c.allowedHeaders} readOnly={readOnly} placeholder="content-type" onChange={(v) => patch('allowedHeaders', v)} />
      <StringListEditor label={t('policies.cors.exposedHeaders')} values={c.exposedHeaders} readOnly={readOnly} placeholder="x-request-id" onChange={(v) => patch('exposedHeaders', v)} />
      <div className="pol-grid">
        <NumberField label={t('policies.cors.maxAgeSeconds')} value={c.maxAgeSeconds} range={RANGES['cors.maxAgeSeconds']} readOnly={readOnly} onChange={(v) => patch('maxAgeSeconds', v)} />
      </div>
      <CheckboxField label={t('policies.cors.allowCredentials')} checked={c.allowCredentials} readOnly={readOnly} onChange={(v) => patch('allowCredentials', v)} />
    </div>
  );
}

CorsFields.propTypes = {
  cors: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

function EndpointCorsSection({ p, set, readOnly, t }) {
  const custom = p.cors != null;
  return (
    <>
      <Help>{t('policies.cors.help')}</Help>
      <fieldset className="pol-radios" disabled={readOnly}>
        <legend className="form-label">{t('policies.cors.mode')}</legend>
        <label className="form-checkbox">
          <input type="radio" name="cors-mode" checked={!custom} onChange={() => set('cors', null)} />
          <span>{t('policies.cors.inherit')}</span>
        </label>
        <label className="form-checkbox">
          <input type="radio" name="cors-mode" checked={custom} onChange={() => set('cors', { ...defaultCors(), enabled: true })} />
          <span>{t('policies.cors.custom')}</span>
        </label>
      </fieldset>
      {custom ? <CorsFields cors={p.cors} readOnly={readOnly} onChange={(v) => set('cors', v)} /> : <p className="pol-muted">{t('policies.cors.inheritHint')}</p>}
    </>
  );
}
EndpointCorsSection.propTypes = sectionPropTypes;

// ---- Affinity ----
function AffinitySection({ p, set, readOnly, t }) {
  const a = p.affinity;
  const ck = a.cookie;
  return (
    <>
      <Help>{t('policies.affinity.help')}</Help>
      <div className="pol-grid">
        <SelectField
          label={t('policies.keySource')}
          value={a.keySource || ''}
          options={keySourceOptions(t, { includeGlobal: false, includeLegacy: true })}
          readOnly={readOnly}
          onChange={(v) => set('affinity.keySource', v || null)}
        />
        <TextField
          label={t('policies.keyName')}
          value={a.keyName}
          mono
          hint={t('policies.keyNameHint')}
          readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(a.keySource)}
          onChange={(v) => set('affinity.keyName', v)}
        />
      </div>
      <fieldset className="pol-fieldset">
        <legend className="form-label">{t('policies.affinity.cookie')}</legend>
        <CheckboxField label={t('policies.affinity.cookieEnabled')} checked={ck.enabled} readOnly={readOnly} onChange={(v) => set('affinity.cookie.enabled', v)} />
        <div className="pol-grid">
          <TextField label={t('policies.affinity.cookieName')} value={ck.name} mono readOnly={readOnly} onChange={(v) => set('affinity.cookie.name', v)} />
          <NumberField
            label={t('policies.affinity.ttlSeconds')}
            value={ck.ttlSeconds}
            range={RANGES['affinity.cookie.ttlSeconds']}
            hint={t('policies.affinity.ttlHint')}
            readOnly={readOnly}
            onChange={(v) => set('affinity.cookie.ttlSeconds', v)}
          />
          <TextField label={t('policies.affinity.path')} value={ck.path} mono readOnly={readOnly} onChange={(v) => set('affinity.cookie.path', v)} />
          <SelectField
            label={t('policies.affinity.sameSite')}
            value={ck.sameSite}
            options={SAME_SITE_VALUES.map((v) => ({ value: v, label: v }))}
            readOnly={readOnly}
            onChange={(v) => set('affinity.cookie.sameSite', v)}
          />
        </div>
        <CheckboxField label={t('policies.affinity.secure')} checked={ck.secure} readOnly={readOnly} onChange={(v) => set('affinity.cookie.secure', v)} />
        <CheckboxField label={t('policies.affinity.httpOnly')} checked={ck.httpOnly} readOnly={readOnly} onChange={(v) => set('affinity.cookie.httpOnly', v)} />
      </fieldset>
    </>
  );
}
AffinitySection.propTypes = sectionPropTypes;

// ---- Authentication ----
function AuthSection({ p, set, readOnly, t }) {
  const ak = p.authentication.apiKey;
  const jwt = p.authentication.jwt;
  const keys = ak.keys;
  const updateKey = (i, patch) => set('authentication.apiKey.keys', keys.map((k, j) => (j === i ? { ...k, ...patch } : k)));
  return (
    <>
      <Help>{t('policies.auth.help')}</Help>
      <fieldset className="pol-fieldset">
        <legend className="form-label">{t('policies.auth.apiKey')}</legend>
        <CheckboxField label={t('policies.auth.apiKeyEnabled')} checked={ak.enabled} readOnly={readOnly} onChange={(v) => set('authentication.apiKey.enabled', v)} />
        <div className="pol-grid">
          <TextField label={t('policies.auth.headerName')} value={ak.headerName} mono readOnly={readOnly} onChange={(v) => set('authentication.apiKey.headerName', v)} />
          <TextField
            label={t('policies.auth.queryParameter')}
            value={ak.queryParameter}
            mono
            hint={t('policies.auth.queryParameterHint')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.apiKey.queryParameter', v)}
          />
        </div>
        <div className="pol-subhead">{t('policies.auth.keys')}</div>
        <FieldHint>{t('policies.auth.keyHint')}</FieldHint>
        {keys.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
        {keys.map((k, i) => (
          <div className="pol-row pol-row--key" key={i} data-testid={`apikey-row-${i}`}>
            <TextField label={t('policies.auth.keyName')} value={k.name} readOnly={readOnly} onChange={(v) => updateKey(i, { name: v })} />
            <SecretField label={t('policies.auth.key')} value={k.key ?? ''} readOnly={readOnly} onChange={(v) => updateKey(i, { key: v })} />
            <TextField label={t('policies.auth.keySha256')} value={k.keySha256} mono readOnly={readOnly} onChange={(v) => updateKey(i, { keySha256: v })} />
            <CheckboxField label={t('policies.auth.keyActive')} checked={k.active} readOnly={readOnly} onChange={(v) => updateKey(i, { active: v })} />
            <RowActions index={i} count={keys.length} readOnly={readOnly} onRemove={(idx) => set('authentication.apiKey.keys', keys.filter((_, j) => j !== idx))} />
          </div>
        ))}
        {!readOnly && (
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => set('authentication.apiKey.keys', [...keys, defaultStaticKey()])}>
            <Icons.Plus size={14} />
            {t('policies.auth.addKey')}
          </button>
        )}
        <CheckboxField
          label={t('policies.auth.useCredentialStore')}
          checked={ak.useCredentialStore}
          readOnly={readOnly}
          onChange={(v) => set('authentication.apiKey.useCredentialStore', v)}
        />
        <CheckboxField label={t('policies.auth.stripFromRequest')} checked={ak.stripFromRequest} readOnly={readOnly} onChange={(v) => set('authentication.apiKey.stripFromRequest', v)} />
      </fieldset>

      <fieldset className="pol-fieldset">
        <legend className="form-label">{t('policies.auth.jwt')}</legend>
        <CheckboxField label={t('policies.auth.jwtEnabled')} checked={jwt.enabled} readOnly={readOnly} onChange={(v) => set('authentication.jwt.enabled', v)} />
        <div className="pol-grid">
          <TextField
            label={t('policies.auth.jwksUrl')}
            value={jwt.jwksUrl}
            mono
            placeholder="https://issuer.example.com/.well-known/jwks.json"
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.jwksUrl', v)}
          />
          <SecretField
            label={t('policies.auth.signingKey')}
            value={jwt.signingKey ?? ''}
            hint={t('policies.auth.signingKeyHint')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.signingKey', v)}
          />
          <TextField label={t('policies.auth.identityClaim')} value={jwt.identityClaim} mono readOnly={readOnly} onChange={(v) => set('authentication.jwt.identityClaim', v)} />
          <NumberField
            label={t('policies.auth.clockSkewSeconds')}
            value={jwt.clockSkewSeconds}
            range={RANGES['authentication.jwt.clockSkewSeconds']}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.clockSkewSeconds', v)}
          />
          <NumberField
            label={t('policies.auth.jwksRefreshSeconds')}
            value={jwt.jwksRefreshSeconds}
            range={RANGES['authentication.jwt.jwksRefreshSeconds']}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.jwksRefreshSeconds', v)}
          />
        </div>
        <StringListEditor label={t('policies.auth.validIssuers')} values={jwt.validIssuers} readOnly={readOnly} onChange={(v) => set('authentication.jwt.validIssuers', v)} />
        <StringListEditor label={t('policies.auth.validAudiences')} values={jwt.validAudiences} readOnly={readOnly} onChange={(v) => set('authentication.jwt.validAudiences', v)} />
        <StringListEditor
          label={t('policies.auth.allowedAlgorithms')}
          values={jwt.allowedAlgorithms}
          readOnly={readOnly}
          suggestions={JWT_ALGORITHMS}
          hint={t('policies.auth.allowedAlgorithmsHint')}
          onChange={(v) => set('authentication.jwt.allowedAlgorithms', v)}
        />
        <KeyValueEditor
          label={t('policies.auth.requiredClaims')}
          value={jwt.requiredClaims}
          keyLabel={t('policies.auth.claim')}
          valueLabel={t('policies.auth.claimValue')}
          readOnly={readOnly}
          onChange={(v) => set('authentication.jwt.requiredClaims', v)}
        />
        <KeyValueEditor
          label={t('policies.auth.forwardClaims')}
          value={jwt.forwardClaims}
          keyLabel={t('policies.auth.claim')}
          valueLabel={t('policies.auth.forwardHeader')}
          valuePlaceholder="x-user-id"
          readOnly={readOnly}
          onChange={(v) => set('authentication.jwt.forwardClaims', v)}
        />
      </fieldset>

      <CheckboxField
        label={t('policies.auth.invokeCallback')}
        checked={p.authentication.invokeCallback}
        readOnly={readOnly}
        onChange={(v) => set('authentication.invokeCallback', v)}
      />
    </>
  );
}
AuthSection.propTypes = sectionPropTypes;

// ---- IP filter ----
function IpFilterSection({ p, set, readOnly, t }) {
  const f = p.ipFilter;
  return (
    <>
      <Help>{t('policies.ipFilter.help')}</Help>
      <CheckboxField label={t('policies.ipFilter.enabled')} checked={f.enabled} readOnly={readOnly} onChange={(v) => set('ipFilter.enabled', v)} />
      <div className="pol-grid">
        <SelectField
          label={t('policies.ipFilter.mode')}
          value={f.mode}
          options={IP_FILTER_MODES.map((m) => ({ value: m, label: t(`policies.ipFilter.modes.${m}`) }))}
          readOnly={readOnly}
          onChange={(v) => set('ipFilter.mode', v)}
        />
      </div>
      <StringListEditor
        label={t('policies.ipFilter.cidrs')}
        values={f.cidrs}
        readOnly={readOnly}
        placeholder={t('policies.ipFilter.placeholder')}
        onChange={(v) => set('ipFilter.cidrs', v)}
      />
      {f.enabled && f.mode === 'Allow' && f.cidrs.length === 0 && (
        <p className="pol-warning" role="note">
          <Icons.Warning size={14} /> {t('policies.ipFilter.allowEmptyWarning')}
        </p>
      )}
    </>
  );
}
IpFilterSection.propTypes = sectionPropTypes;

// ---- Maintenance ----
function MaintenanceSection({ p, set, readOnly, t }) {
  const m = p.maintenance;
  return (
    <>
      <Help>{t('policies.maintenance.help')}</Help>
      <CheckboxField label={t('policies.maintenance.enabled')} checked={m.enabled} readOnly={readOnly} onChange={(v) => set('maintenance.enabled', v)} />
      <div className="pol-grid">
        <NumberField
          label={t('policies.maintenance.statusCode')}
          value={m.statusCode}
          range={RANGES['maintenance.statusCode']}
          readOnly={readOnly}
          onChange={(v) => set('maintenance.statusCode', v)}
        />
        <TextField label={t('policies.maintenance.contentType')} value={m.contentType} mono readOnly={readOnly} onChange={(v) => set('maintenance.contentType', v)} />
        <NumberField
          label={t('policies.maintenance.retryAfterSeconds')}
          value={m.retryAfterSeconds}
          range={RANGES['maintenance.retryAfterSeconds']}
          hint={t('policies.maintenance.retryAfterHint')}
          readOnly={readOnly}
          onChange={(v) => set('maintenance.retryAfterSeconds', v)}
        />
      </div>
      <TextField
        label={t('policies.maintenance.body')}
        value={m.body}
        multiline
        mono
        hint={t('policies.maintenance.bodyHint')}
        readOnly={readOnly}
        onChange={(v) => set('maintenance.body', v)}
      />
      <TemplateHelp />
    </>
  );
}
MaintenanceSection.propTypes = sectionPropTypes;

// ---- Retry ----
function RetrySection({ p, set, readOnly, t }) {
  const r = p.retryPolicy;
  const num = (key, extra = {}) => (
    <NumberField
      key={key}
      label={t(`policies.retry.${key}`)}
      value={r[key]}
      range={RANGES[`retryPolicy.${key}`]}
      readOnly={readOnly}
      onChange={(v) => set(`retryPolicy.${key}`, v)}
      {...extra}
    />
  );
  return (
    <>
      <Help>{t('policies.retry.help')}</Help>
      <StringListEditor
        label={t('policies.retry.retryOnStatusCodes')}
        values={r.retryOnStatusCodes}
        numeric
        placeholder="502"
        hint={t('policies.retry.retryOnStatusCodesHint')}
        readOnly={readOnly}
        onChange={(v) => set('retryPolicy.retryOnStatusCodes', v)}
      />
      <div className="pol-grid">
        {num('backoffBaseMs')}
        {num('backoffMaxMs')}
        {num('budgetPercent', { hint: t('policies.retry.budgetPercentHint') })}
        {num('budgetMinRetries')}
        {num('budgetWindowSeconds')}
        {num('maxRetryAfterMs')}
      </div>
      <CheckboxField label={t('policies.retry.jitter')} checked={r.jitter} readOnly={readOnly} onChange={(v) => set('retryPolicy.jitter', v)} />
      <CheckboxField label={t('policies.retry.respectRetryAfter')} checked={r.respectRetryAfter} readOnly={readOnly} onChange={(v) => set('retryPolicy.respectRetryAfter', v)} />
    </>
  );
}
RetrySection.propTypes = sectionPropTypes;

// ---- Timeouts ----
function TimeoutsSection({ p, set, readOnly, t }) {
  return (
    <>
      <Help>{t('policies.timeouts.help')}</Help>
      <div className="pol-grid">
        {['connectTimeoutMs', 'responseHeadersTimeoutMs', 'idleTimeoutMs'].map((k) => (
          <NumberField
            key={k}
            label={t(`policies.timeouts.${k}`)}
            value={p.timeouts[k]}
            range={RANGES[`timeouts.${k}`]}
            readOnly={readOnly}
            onChange={(v) => set(`timeouts.${k}`, v)}
          />
        ))}
      </div>
    </>
  );
}
TimeoutsSection.propTypes = sectionPropTypes;

// ---- Pinning ----
function PinningSection({ p, set, readOnly, t, boundOrigins }) {
  const rules = p.pinningRules;
  const update = (i, patch) => set('pinningRules', rules.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const originOptions = (current) => {
    const list = Array.isArray(boundOrigins) ? boundOrigins : [];
    const opts = [{ value: '', label: t('policies.pinning.selectOrigin') }, ...list.map((o) => ({ value: o, label: o }))];
    if (current && !list.includes(current)) opts.push({ value: current, label: t('policies.pinning.notBound', { origin: current }) });
    return opts;
  };
  return (
    <>
      <Help>{t('policies.pinning.help')}</Help>
      {Array.isArray(boundOrigins) && boundOrigins.length === 0 && <p className="pol-muted">{t('policies.pinning.noOriginsHint')}</p>}
      {rules.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rules.map((r, i) => (
        <fieldset className="pol-fieldset pol-pin" key={i} data-testid={`pinning-row-${i}`}>
          <legend className="form-label">
            {t('policies.pinning.rule', { n: i + 1 })}
            {r.name ? ` — ${r.name}` : ''}
            {r.enabled === false && (
              <Badge tone="neutral" className="pol-legend-badge">
                {t('common.disabled')}
              </Badge>
            )}
          </legend>
          <div className="pol-grid">
            <TextField label={t('policies.pinning.name')} value={r.name} readOnly={readOnly} onChange={(v) => update(i, { name: v })} />
            <SelectField
              label={t('policies.keySource')}
              value={r.keySource}
              options={keySourceOptions(t, { includeGlobal: false })}
              readOnly={readOnly}
              onChange={(v) => update(i, { keySource: v })}
            />
            <TextField
              label={t('policies.keyName')}
              value={r.keyName}
              mono
              readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(r.keySource)}
              onChange={(v) => update(i, { keyName: v })}
            />
            {Array.isArray(boundOrigins) ? (
              <SelectField label={t('policies.pinning.origin')} value={r.origin || ''} options={originOptions(r.origin)} readOnly={readOnly} onChange={(v) => update(i, { origin: v })} />
            ) : (
              <TextField label={t('policies.pinning.origin')} value={r.origin} mono readOnly={readOnly} onChange={(v) => update(i, { origin: v })} />
            )}
            <SelectField
              label={t('policies.pinning.fallback')}
              value={r.fallback}
              options={PINNING_FALLBACKS.map((f) => ({ value: f, label: t(`policies.pinning.fallbacks.${f}`) }))}
              readOnly={readOnly}
              onChange={(v) => update(i, { fallback: v })}
            />
          </div>
          <StringListEditor label={t('policies.pinning.values')} values={r.values} readOnly={readOnly} split={false} onChange={(v) => update(i, { values: v.map(String) })} />
          <div className="pol-row-footer">
            <CheckboxField label={t('policies.pinning.enabled')} checked={r.enabled !== false} readOnly={readOnly} onChange={(v) => update(i, { enabled: v })} />
            <RowActions
              index={i}
              count={rules.length}
              readOnly={readOnly}
              onMove={(from, to) => set('pinningRules', moveItem(rules, from, to))}
              onRemove={(idx) => set('pinningRules', rules.filter((_, j) => j !== idx))}
            />
          </div>
        </fieldset>
      ))}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" onClick={() => set('pinningRules', [...rules, defaultPinningRule()])}>
          <Icons.Plus size={14} />
          {t('policies.pinning.addRule')}
        </button>
      )}
    </>
  );
}
PinningSection.propTypes = { ...sectionPropTypes, boundOrigins: PropTypes.arrayOf(PropTypes.string) };
