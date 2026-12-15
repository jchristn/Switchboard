import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, Icons, Segmented, Tooltip } from '../ui';
import { useFormatters } from '../../hooks/useFormatters';
import RedactionRulesEditor from './RedactionRulesEditor';
import ScriptHookFields from './ScriptHookFields';
import { StaticResponseFields, RedirectFields } from './EndpointActionFields';
import {
  KEY_SOURCES,
  KEY_SOURCES_NEEDING_NAME,
  MATCH_SOURCES,
  MATCH_OPERATORS,
  MATCH_GROUP_KINDS,
  MAX_MATCH_EXPRESSION_DEPTH,
  MAX_MATCH_EXPRESSION_NODES,
  VALUELESS_OPERATORS,
  HEADER_PHASES,
  HEADER_ACTIONS,
  IP_FILTER_MODES,
  PINNING_FALLBACKS,
  SAME_SITE_VALUES,
  HTTP_METHODS,
  RANGES,
  COMPRESSION_ENCODINGS,
  COMPRESSION_LEVELS,
  COMPRESSION_TOKENS,
  DEFAULT_COMPRESSION_CONTENT_TYPES,
  MAX_CACHE_VARY_HEADERS,
  MAX_RESPONSE_MODE_RULES,
  RESPONSE_MODES,
  RATE_LIMIT_SCOPES,
  RATE_LIMIT_STORE_FAILURE,
  LEARNED_STORE_FAILURE,
  LEARNED_ORIGIN_UNAVAILABLE,
  negotiateEncoding,
  defaultCors,
  defaultHistory,
  defaultHistoryRedaction,
  defaultMatchCondition,
  defaultMatchGroup,
  defaultMatchLeaf,
  matchSourceNeedsName,
  matchNodeKind,
  matchNodeChildren,
  isMatchGroupKind,
  updateMatchNode,
  removeMatchNode,
  addMatchChild,
  setMatchGroupKind,
  matchExpressionSummary,
  validateMatchExpression,
  defaultHeaderRule,
  defaultStaticKey,
  FORWARD_AUTH_METHODS,
  isBasicPasswordHash,
  shortPasswordHash,
  defaultPinningRule,
  defaultResponseModeRule,
  normalizeEndpointPolicies,
  RESPONSE_RULE_ACTIONS,
  RESPONSE_RULE_OPERATORS,
  MAX_RESPONSE_RULES,
  defaultResponseRule,
  withResponseRuleAction,
  responseRuleLabel,
  endpointHooks,
  hooksAtDefaults,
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
  ValidationList,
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
  'compression',
  'cache',
  'pinning',
  'responseRules',
  'history',
  'hooks',
];

// Sections whose settings an endpoint that answers without an origin (Action Respond or Redirect) ignores
// (PolicyValidator.FindIgnoredForAction, the StaticEndpointIgnoredPolicy warning).
const IGNORED_WITHOUT_ORIGIN = ['retry', 'timeouts', 'affinity', 'cache', 'pinning', 'responseRules'];

const JWT_ALGORITHMS = ['HS256', 'HS384', 'HS512', 'RS256', 'RS384', 'RS512', 'PS256', 'PS384', 'PS512', 'ES256', 'ES384', 'ES512'];

// Editor for every v6 endpoint policy. `form` is the whole endpoint object (camelCase); `setForm` is a
// React state setter, called with updater functions so rapid edits never race. `boundOrigins` is the
// list of origin identifiers bound to the endpoint (null when unknown, e.g. while creating).
export default function EndpointPolicyEditor({ form, setForm, readOnly = false, boundOrigins = null, initialSection = 'hosts', apiClient = null }) {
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
              title={t(`policies.sectionTips.${key}`)}
              onClick={() => setSection(key)}
            >
              <span>{t(`policies.sections.${key}`)}</span>
              {indicator && (
                <span
                  className="pol-nav__count"
                  title={typeof s === 'number' ? t('policies.navCountTip', { count: s }) : t('policies.navEnabledTip')}
                >
                  {indicator}
                </span>
              )}
            </button>
          );
        })}
      </nav>
      <section className="pol-panel" role="tabpanel" aria-label={t(`policies.sections.${section}`)}>
        <h3 className="pol-panel__title" title={t(`policies.sectionTips.${section}`)}>
          {t(`policies.sections.${section}`)}
        </h3>
        {p.action !== 'Proxy' && IGNORED_WITHOUT_ORIGIN.includes(section) && (
          <p className="form-hint pol-action-note" role="note" data-testid="ignored-without-origin">
            {t('policies.action.ignoredNote', { action: t(`policies.action.options.${p.action}`) })}
          </p>
        )}
        {section === 'hosts' && <HostsSection {...shared} />}
        {section === 'match' && <MatchSection {...shared} />}
        {section === 'headers' && <HeaderRulesSection {...shared} />}
        {section === 'rateLimit' && <RateLimitSection {...shared} />}
        {section === 'cors' && <EndpointCorsSection {...shared} />}
        {section === 'affinity' && <AffinitySection {...shared} />}
        {section === 'auth' && <AuthSection {...shared} apiClient={apiClient} />}
        {section === 'ipFilter' && <IpFilterSection {...shared} />}
        {section === 'maintenance' && <MaintenanceSection {...shared} />}
        {section === 'retry' && <RetrySection {...shared} />}
        {section === 'timeouts' && <TimeoutsSection {...shared} />}
        {section === 'compression' && <CompressionSection {...shared} />}
        {section === 'cache' && <CacheSection {...shared} />}
        {section === 'pinning' && <PinningSection {...shared} boundOrigins={boundOrigins} />}
        {section === 'responseRules' && <ResponseRulesSection {...shared} />}
        {section === 'history' && <HistorySection {...shared} />}
        {section === 'hooks' && <HooksSection p={form} set={set} readOnly={readOnly} t={t} apiClient={apiClient} />}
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
  apiClient: PropTypes.object,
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
      <summary title={t('policies.templateHelpTip')}>{t('policies.templateHelpTitle')}</summary>
      <p>{errorTemplates ? t('policies.errorTemplateHelp') : t('policies.templateHelp')}</p>
    </details>
  );
}

TemplateHelp.propTypes = { errorTemplates: PropTypes.bool };

function keySourceOptions(t, { includeGlobal = true, includeLegacy = false } = {}) {
  const opts = KEY_SOURCES.filter((s) => includeGlobal || s !== 'Global').map((s) => ({
    value: s,
    label: t(`policies.keySources.${s}`),
    tip: t(`policies.keySourceTips.${s}`),
  }));
  return includeLegacy ? [{ value: '', label: t('policies.keySourceLegacy'), tip: t('policies.keySourceLegacyTip') }, ...opts] : opts;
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
        tip={t('policies.hosts.tip')}
      />
    </>
  );
}
HostsSection.propTypes = sectionPropTypes;

// ---- Match conditions ----
// One condition's fields (source, name, operator, value, ignore case); shared by the flat list and the leaves
// of the match expression. Switching to a source without a name (Method, Path, Host, ClientIp) clears the name.
function MatchConditionRow({ c, onChange, onRemove, readOnly, t, testId, removeTip }) {
  const valueless = VALUELESS_OPERATORS.includes(c.operator);
  const named = matchSourceNeedsName(c.source);
  const valueHint = c.operator === 'In' ? t('policies.match.valueHintIn') : c.operator === 'Cidr' ? t('policies.match.valueHintCidr') : undefined;
  return (
    <div className="pol-row pol-row--match" data-testid={testId}>
      <SelectField
        label={t('policies.match.source')}
        value={c.source}
        readOnly={readOnly}
        tip={t('policies.match.sourceTip')}
        options={MATCH_SOURCES.map((s) => ({ value: s, label: t(`policies.match.sources.${s}`), tip: t(`policies.match.sourceTips.${s}`) }))}
        onChange={(v) => onChange(matchSourceNeedsName(v) ? { source: v } : { source: v, name: '' })}
      />
      <TextField
        label={t('policies.match.name')}
        value={named ? c.name : ''}
        readOnly={readOnly || !named}
        mono
        placeholder={named ? undefined : t('policies.match.valueNotUsed')}
        tip={named ? t('policies.match.nameTip') : t('policies.match.nameUnusedTip')}
        onChange={(v) => onChange({ name: v })}
      />
      <SelectField
        label={t('policies.match.operator')}
        value={c.operator}
        readOnly={readOnly}
        tip={t('policies.match.operatorTip')}
        options={MATCH_OPERATORS.map((o) => ({ value: o, label: t(`policies.match.operators.${o}`), tip: t(`policies.match.operatorTips.${o}`) }))}
        onChange={(v) => onChange({ operator: v })}
      />
      <TextField
        label={t('policies.match.value')}
        value={valueless ? '' : c.value}
        readOnly={readOnly || valueless}
        mono
        placeholder={valueless ? t('policies.match.valueNotUsed') : valueHint}
        tip={valueless ? t('policies.match.valueUnusedTip') : t('policies.match.valueTip')}
        onChange={(v) => onChange({ value: v })}
      />
      <CheckboxField
        label={t('policies.match.ignoreCase')}
        checked={c.ignoreCase}
        readOnly={readOnly}
        tip={t('policies.match.ignoreCaseTip')}
        onChange={(v) => onChange({ ignoreCase: v })}
      />
      {onRemove ? <RowActions index={0} count={1} readOnly={readOnly} removeTip={removeTip} onRemove={() => onRemove()} /> : <span />}
    </div>
  );
}

MatchConditionRow.propTypes = {
  c: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  onRemove: PropTypes.func,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
  testId: PropTypes.string,
  removeTip: PropTypes.string,
};

function MatchSection({ p, set, readOnly, t }) {
  const rows = p.matchConditions;
  const update = (i, patch) => set('matchConditions', rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <>
      <Help>{t('policies.match.help')}</Help>
      <div className="pol-subhead" title={t('policies.match.flatTitleTip')}>
        {t('policies.match.flatTitle')}
      </div>
      {rows.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rows.map((r, i) => (
        <MatchConditionRow
          key={i}
          c={r}
          testId={`match-row-${i}`}
          readOnly={readOnly}
          t={t}
          removeTip={t('policies.match.removeTip')}
          onChange={(patch) => update(i, patch)}
          onRemove={() => set('matchConditions', rows.filter((_, j) => j !== i))}
        />
      ))}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" title={t('policies.match.addRowTip')} onClick={() => set('matchConditions', [...rows, defaultMatchCondition()])}>
          <Icons.Plus size={14} />
          {t('policies.match.addRow')}
        </button>
      )}
      <MatchExpressionEditor expr={p.match} onChange={(v) => set('match', v)} readOnly={readOnly} t={t} />
    </>
  );
}
MatchSection.propTypes = sectionPropTypes;

// Composable match expression (endpoint `match`): a tree of All / Any / Not groups over conditions.
function MatchExpressionEditor({ expr, onChange, readOnly, t }) {
  const errors = expr == null ? [] : validateMatchExpression(expr, t);
  return (
    <section className="pol-mexpr" aria-label={t('policies.match.expr.title')} data-testid="match-expression">
      <div className="pol-mexpr__header">
        <div className="pol-subhead" title={t('policies.match.expr.titleTip')}>
          {t('policies.match.expr.title')}
        </div>
        {expr != null && !readOnly && (
          <button type="button" className="btn btn-danger btn-sm" title={t('policies.match.expr.removeAllTip')} onClick={() => onChange(null)}>
            <Icons.Trash size={14} />
            {t('policies.match.expr.removeAll')}
          </button>
        )}
      </div>
      <Help>{t('policies.match.expr.help', { depth: MAX_MATCH_EXPRESSION_DEPTH, nodes: MAX_MATCH_EXPRESSION_NODES })}</Help>
      {expr == null ? (
        <>
          <p className="pol-muted">{t('policies.match.expr.none')}</p>
          {!readOnly && (
            <div className="pol-mexpr__actions">
              <button type="button" className="btn btn-secondary btn-sm" title={t('policies.match.expr.createTip')} onClick={() => onChange(defaultMatchGroup('all'))}>
                <Icons.Plus size={14} />
                {t('policies.match.expr.create')}
              </button>
            </div>
          )}
        </>
      ) : (
        <>
          <div className="pol-mexpr__summary" title={t('policies.match.expr.summaryTip')}>
            <span className="pol-mexpr__summary-label">{t('policies.match.expr.summaryLabel')}</span>
            <code className="pol-mono" data-testid="match-expression-summary">
              {matchExpressionSummary(expr, t)}
            </code>
          </div>
          <MatchNodeEditor root={expr} node={expr} path={[]} onChange={onChange} readOnly={readOnly} t={t} />
          {errors.length > 0 && <ValidationList tone="warning" errors={errors} />}
        </>
      )}
    </section>
  );
}

MatchExpressionEditor.propTypes = {
  expr: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
};

// One node of the expression at `path` (root: []). Groups render their entries indented under a kind toggle;
// leaves render the condition fields. `onRemove` is absent for the root (the expression's own remove button).
function MatchNodeEditor({ root, node, path, onChange, onRemove, readOnly, t }) {
  const kind = matchNodeKind(node);
  const id = path.length === 0 ? 'root' : path.join('-');
  const depth = path.length + 1;
  const update = (fn) => onChange(updateMatchNode(root, path, fn));

  if (kind === 'condition') {
    return (
      <MatchConditionRow
        c={node.condition}
        testId={`match-expr-leaf-${id}`}
        readOnly={readOnly}
        t={t}
        removeTip={t('policies.match.expr.removeConditionTip')}
        onChange={(patch) => update((n) => ({ ...n, condition: { ...n.condition, ...patch } }))}
        onRemove={onRemove}
      />
    );
  }

  if (!isMatchGroupKind(kind)) {
    return (
      <div className="pol-row pol-mexpr__unknown" data-testid={`match-expr-unknown-${id}`}>
        <span className="pol-muted">{t('policies.match.expr.unknownNode')}</span>
        {onRemove && <RowActions index={0} count={1} readOnly={readOnly} removeTip={t('policies.match.expr.removeGroupTip')} onRemove={() => onRemove()} />}
      </div>
    );
  }

  const children = matchNodeChildren(node);
  // A child group starts with one condition, so it needs two more levels; a condition needs one.
  const canAddCondition = depth + 1 <= MAX_MATCH_EXPRESSION_DEPTH && (kind !== 'not' || children.length === 0);
  const canAddGroup = depth + 2 <= MAX_MATCH_EXPRESSION_DEPTH && (kind !== 'not' || children.length === 0);
  const showAdd = !readOnly && (kind !== 'not' || children.length === 0);
  return (
    <div className={`pol-mexpr__group pol-mexpr__group--${kind}`} data-testid={`match-expr-group-${id}`}>
      <div className="pol-mexpr__group-head">
        {readOnly ? (
          <Badge tone="neutral" title={t(`policies.match.expr.kindTips.${kind}`)}>
            {t(`policies.match.expr.kinds.${kind}`)}
          </Badge>
        ) : (
          <Segmented
            size="sm"
            ariaLabel={t('policies.match.expr.kind')}
            value={kind}
            options={MATCH_GROUP_KINDS.map((k) => ({ value: k, label: t(`policies.match.expr.kinds.${k}`), title: t(`policies.match.expr.kindTips.${k}`) }))}
            onChange={(k) => update((n) => setMatchGroupKind(n, k))}
          />
        )}
        <span className="pol-mexpr__kind-help">{t(`policies.match.expr.kindHelp.${kind}`)}</span>
        {onRemove && !readOnly && (
          <Tooltip tip={t('policies.match.expr.removeGroupTip')}>
            <button type="button" className="btn btn-danger btn-sm pol-mexpr__remove" aria-label={t('policies.match.expr.removeGroup')} onClick={() => onRemove()}>
              <Icons.Trash size={14} />
            </button>
          </Tooltip>
        )}
      </div>
      <div className="pol-mexpr__children">
        {children.length === 0 && <p className="pol-muted">{kind === 'not' ? t('policies.match.expr.emptyNot') : t('policies.match.expr.emptyGroup')}</p>}
        {children.map((child, i) => (
          <MatchNodeEditor
            key={i}
            root={root}
            node={child}
            path={[...path, i]}
            onChange={onChange}
            onRemove={() => onChange(removeMatchNode(root, [...path, i]))}
            readOnly={readOnly}
            t={t}
          />
        ))}
      </div>
      {showAdd && (
        <div className="pol-mexpr__actions">
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            disabled={!canAddCondition}
            title={canAddCondition ? t('policies.match.expr.addConditionTip') : t('policies.match.expr.depthLimitTip', { max: MAX_MATCH_EXPRESSION_DEPTH })}
            onClick={() => onChange(addMatchChild(root, path, defaultMatchLeaf()))}
          >
            <Icons.Plus size={14} />
            {t('policies.match.expr.addCondition')}
          </button>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            disabled={!canAddGroup}
            title={canAddGroup ? t('policies.match.expr.addGroupTip') : t('policies.match.expr.depthLimitTip', { max: MAX_MATCH_EXPRESSION_DEPTH })}
            onClick={() => onChange(addMatchChild(root, path, defaultMatchGroup('any')))}
          >
            <Icons.Plus size={14} />
            {t('policies.match.expr.addGroup')}
          </button>
        </div>
      )}
    </div>
  );
}

MatchNodeEditor.propTypes = {
  root: PropTypes.object.isRequired,
  node: PropTypes.any,
  path: PropTypes.arrayOf(PropTypes.number).isRequired,
  onChange: PropTypes.func.isRequired,
  onRemove: PropTypes.func,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
};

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
            tip={t('policies.headers.phaseTip')}
            options={HEADER_PHASES.map((s) => ({ value: s, label: t(`policies.headers.phases.${s}`), tip: t(`policies.headers.phaseTips.${s}`) }))}
            onChange={(v) => update(i, { phase: v })}
          />
          <SelectField
            label={t('policies.headers.action')}
            value={r.action}
            readOnly={readOnly}
            tip={t('policies.headers.actionTip')}
            options={HEADER_ACTIONS.map((s) => ({ value: s, label: t(`policies.headers.actions.${s}`), tip: t(`policies.headers.actionTips.${s}`) }))}
            onChange={(v) => update(i, { action: v })}
          />
          <TextField
            label={t('policies.headers.name')}
            value={r.name}
            readOnly={readOnly}
            mono
            tip={t('policies.headers.nameTip')}
            onChange={(v) => update(i, { name: v })}
          />
          <TextField
            label={t('policies.headers.value')}
            value={r.action === 'Remove' ? '' : r.value}
            readOnly={readOnly || r.action === 'Remove'}
            mono
            placeholder={r.action === 'Remove' ? t('policies.match.valueNotUsed') : '{client_ip}'}
            tip={r.action === 'Remove' ? t('policies.headers.valueUnusedTip') : t('policies.headers.valueTip')}
            onChange={(v) => update(i, { value: v })}
          />
          <RowActions
            index={i}
            count={rows.length}
            readOnly={readOnly}
            removeTip={t('policies.headers.removeTip')}
            onMove={(from, to) => set('headerRules', moveItem(rows, from, to))}
            onRemove={(idx) => set('headerRules', rows.filter((_, j) => j !== idx))}
          />
        </div>
      ))}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" title={t('policies.headers.addRowTip')} onClick={() => set('headerRules', [...rows, defaultHeaderRule()])}>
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
      <CheckboxField label={t('policies.rateLimit.enabled')} tip={t('policies.rateLimit.enabledTip')} checked={rl.enabled} readOnly={readOnly} onChange={(v) => set('rateLimit.enabled', v)} />
      <div className="pol-grid">
        <NumberField label={t('policies.rateLimit.permitLimit')} tip={t('policies.rateLimit.permitLimitTip')} value={rl.permitLimit} range={RANGES['rateLimit.permitLimit']} readOnly={readOnly} onChange={(v) => set('rateLimit.permitLimit', v)} />
        <NumberField label={t('policies.rateLimit.windowSeconds')} tip={t('policies.rateLimit.windowSecondsTip')} value={rl.windowSeconds} range={RANGES['rateLimit.windowSeconds']} readOnly={readOnly} onChange={(v) => set('rateLimit.windowSeconds', v)} />
        <NumberField
          label={t('policies.rateLimit.burst')}
          value={rl.burst}
          range={RANGES['rateLimit.burst']}
          hint={t('policies.rateLimit.burstHint')}
          tip={t('policies.rateLimit.burstTip')}
          readOnly={readOnly}
          onChange={(v) => set('rateLimit.burst', v)}
        />
        <SelectField label={t('policies.keySource')} tip={t('policies.rateLimit.keySourceTip')} value={rl.keySource} options={keySourceOptions(t)} readOnly={readOnly} onChange={(v) => set('rateLimit.keySource', v)} />
        <TextField
          label={t('policies.keyName')}
          value={rl.keyName}
          mono
          readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(rl.keySource)}
          hint={t('policies.keyNameHint')}
          tip={t('policies.keyNameTip')}
          onChange={(v) => set('rateLimit.keyName', v)}
        />
      </div>
      <CheckboxField label={t('policies.rateLimit.includeHeaders')} tip={t('policies.rateLimit.includeHeadersTip')} checked={rl.includeHeaders} readOnly={readOnly} onChange={(v) => set('rateLimit.includeHeaders', v)} />
      <div className="pol-grid">
        <SelectField
          label={t('policies.rateLimit.scope')}
          tip={t('policies.rateLimit.scopeTip')}
          value={rl.scope}
          options={RATE_LIMIT_SCOPES.map((v) => ({ value: v, label: t(`policies.rateLimit.scopes.${v}`), tip: t(`policies.rateLimit.scopeTips.${v}`) }))}
          readOnly={readOnly}
          onChange={(v) => set('rateLimit.scope', v)}
        />
        <SelectField
          label={t('policies.rateLimit.onStoreFailure')}
          tip={t('policies.rateLimit.onStoreFailureTip')}
          value={rl.onStoreFailure}
          options={RATE_LIMIT_STORE_FAILURE.map((v) => ({ value: v, label: t(`policies.rateLimit.storeFailure.${v}`), tip: t(`policies.rateLimit.storeFailureTips.${v}`) }))}
          readOnly={readOnly || rl.scope !== 'Shared'}
          onChange={(v) => set('rateLimit.onStoreFailure', v)}
        />
      </div>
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
      <CheckboxField label={t('policies.cors.enabled')} tip={t('policies.cors.enabledTip')} checked={c.enabled} readOnly={readOnly} onChange={(v) => patch('enabled', v)} />
      <StringListEditor
        label={t('policies.cors.allowedOrigins')}
        values={c.allowedOrigins}
        readOnly={readOnly}
        placeholder="https://app.example.com"
        hint={t('policies.cors.allowedOriginsHint')}
        tip={t('policies.cors.allowedOriginsTip')}
        onChange={(v) => patch('allowedOrigins', v)}
      />
      <StringListEditor
        label={t('policies.cors.allowedMethods')}
        values={c.allowedMethods}
        readOnly={readOnly}
        placeholder="GET"
        suggestions={[...HTTP_METHODS, '*']}
        tip={t('policies.cors.allowedMethodsTip')}
        onChange={(v) => patch('allowedMethods', [...new Set(v.map((m) => String(m).toUpperCase()))])}
      />
      <StringListEditor label={t('policies.cors.allowedHeaders')} tip={t('policies.cors.allowedHeadersTip')} values={c.allowedHeaders} readOnly={readOnly} placeholder="content-type" onChange={(v) => patch('allowedHeaders', v)} />
      <StringListEditor label={t('policies.cors.exposedHeaders')} tip={t('policies.cors.exposedHeadersTip')} values={c.exposedHeaders} readOnly={readOnly} placeholder="x-request-id" onChange={(v) => patch('exposedHeaders', v)} />
      <div className="pol-grid">
        <NumberField label={t('policies.cors.maxAgeSeconds')} tip={t('policies.cors.maxAgeSecondsTip')} value={c.maxAgeSeconds} range={RANGES['cors.maxAgeSeconds']} readOnly={readOnly} onChange={(v) => patch('maxAgeSeconds', v)} />
      </div>
      <CheckboxField label={t('policies.cors.allowCredentials')} tip={t('policies.cors.allowCredentialsTip')} checked={c.allowCredentials} readOnly={readOnly} onChange={(v) => patch('allowCredentials', v)} />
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
        <legend className="form-label" title={t('policies.cors.modeTip')}>
          {t('policies.cors.mode')}
        </legend>
        <label className="form-checkbox" title={t('policies.cors.inheritTip')}>
          <input type="radio" name="cors-mode" title={t('policies.cors.inheritTip')} checked={!custom} onChange={() => set('cors', null)} />
          <span>{t('policies.cors.inherit')}</span>
        </label>
        <label className="form-checkbox" title={t('policies.cors.customTip')}>
          <input
            type="radio"
            name="cors-mode"
            title={t('policies.cors.customTip')}
            checked={custom}
            onChange={() => set('cors', { ...defaultCors(), enabled: true })}
          />
          <span>{t('policies.cors.custom')}</span>
        </label>
      </fieldset>
      {custom ? <CorsFields cors={p.cors} readOnly={readOnly} onChange={(v) => set('cors', v)} /> : <p className="pol-muted" title={t('policies.cors.inheritTip')}>{t('policies.cors.inheritHint')}</p>}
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
          tip={t('policies.affinity.keySourceTip')}
          options={keySourceOptions(t, { includeGlobal: false, includeLegacy: true })}
          readOnly={readOnly}
          onChange={(v) => set('affinity.keySource', v || null)}
        />
        <TextField
          label={t('policies.keyName')}
          value={a.keyName}
          mono
          hint={t('policies.keyNameHint')}
          tip={t('policies.keyNameTip')}
          readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(a.keySource)}
          onChange={(v) => set('affinity.keyName', v)}
        />
        <TextField
          label={t('policies.affinity.learnFromResponseHeader')}
          value={a.learnFromResponseHeader}
          mono
          placeholder="Mcp-Session-Id"
          hint={t('policies.affinity.learnFromResponseHeaderHint')}
          tip={t('policies.affinity.learnFromResponseHeaderTip')}
          readOnly={readOnly}
          onChange={(v) => set('affinity.learnFromResponseHeader', v)}
        />
        <NumberField
          label={t('policies.affinity.learnedTtlSeconds')}
          value={a.learnedTtlSeconds}
          range={RANGES['affinity.learnedTtlSeconds']}
          tip={t('policies.affinity.learnedTtlSecondsTip')}
          readOnly={readOnly || !a.learnFromResponseHeader}
          onChange={(v) => set('affinity.learnedTtlSeconds', v)}
        />
        <NumberField
          label={t('policies.affinity.drainTimeoutMs')}
          value={a.drainTimeoutMs}
          range={RANGES['affinity.drainTimeoutMs']}
          tip={t('policies.affinity.drainTimeoutMsTip')}
          readOnly={readOnly || (!a.learnFromResponseHeader && !a.cookie.enabled)}
          onChange={(v) => set('affinity.drainTimeoutMs', v)}
        />
        <SelectField
          label={t('policies.affinity.learnedOnStoreFailure')}
          tip={t('policies.affinity.learnedOnStoreFailureTip')}
          value={a.learnedOnStoreFailure ?? 'Balance'}
          options={LEARNED_STORE_FAILURE.map((v) => ({ value: v, label: t(`policies.affinity.storeFailure.${v}`), tip: t(`policies.affinity.storeFailureTips.${v}`) }))}
          readOnly={readOnly || !a.learnFromResponseHeader}
          onChange={(v) => set('affinity.learnedOnStoreFailure', v)}
        />
        <SelectField
          label={t('policies.affinity.learnedOnOriginUnavailable')}
          tip={t('policies.affinity.learnedOnOriginUnavailableTip')}
          value={a.learnedOnOriginUnavailable ?? 'Forget'}
          options={LEARNED_ORIGIN_UNAVAILABLE.map((v) => ({ value: v, label: t(`policies.affinity.originUnavailable.${v}`), tip: t(`policies.affinity.originUnavailableTips.${v}`) }))}
          readOnly={readOnly || !a.learnFromResponseHeader}
          onChange={(v) => set('affinity.learnedOnOriginUnavailable', v)}
        />
        <NumberField
          label={t('policies.affinity.learnedRefreshIntervalSeconds')}
          value={a.learnedRefreshIntervalSeconds ?? 0}
          range={RANGES['affinity.learnedRefreshIntervalSeconds']}
          hint={t('policies.affinity.learnedRefreshIntervalSecondsHint')}
          tip={t('policies.affinity.learnedRefreshIntervalSecondsTip')}
          readOnly={readOnly || !a.learnFromResponseHeader}
          onChange={(v) => set('affinity.learnedRefreshIntervalSeconds', v)}
        />
      </div>
      <fieldset className="pol-fieldset">
        <legend className="form-label" title={t('policies.affinity.cookieTip')}>
          {t('policies.affinity.cookie')}
        </legend>
        <CheckboxField label={t('policies.affinity.cookieEnabled')} tip={t('policies.affinity.cookieEnabledTip')} checked={ck.enabled} readOnly={readOnly} onChange={(v) => set('affinity.cookie.enabled', v)} />
        <div className="pol-grid">
          <TextField label={t('policies.affinity.cookieName')} tip={t('policies.affinity.cookieNameTip')} value={ck.name} mono readOnly={readOnly} onChange={(v) => set('affinity.cookie.name', v)} />
          <NumberField
            label={t('policies.affinity.ttlSeconds')}
            value={ck.ttlSeconds}
            range={RANGES['affinity.cookie.ttlSeconds']}
            hint={t('policies.affinity.ttlHint')}
            tip={t('policies.affinity.ttlSecondsTip')}
            readOnly={readOnly}
            onChange={(v) => set('affinity.cookie.ttlSeconds', v)}
          />
          <TextField label={t('policies.affinity.path')} tip={t('policies.affinity.pathTip')} value={ck.path} mono readOnly={readOnly} onChange={(v) => set('affinity.cookie.path', v)} />
          <SelectField
            label={t('policies.affinity.sameSite')}
            value={ck.sameSite}
            tip={t('policies.affinity.sameSiteTip')}
            options={SAME_SITE_VALUES.map((v) => ({ value: v, label: v, tip: t(`policies.affinity.sameSiteTips.${v}`) }))}
            readOnly={readOnly}
            onChange={(v) => set('affinity.cookie.sameSite', v)}
          />
        </div>
        <CheckboxField label={t('policies.affinity.secure')} tip={t('policies.affinity.secureTip')} checked={ck.secure} readOnly={readOnly} onChange={(v) => set('affinity.cookie.secure', v)} />
        <CheckboxField label={t('policies.affinity.httpOnly')} tip={t('policies.affinity.httpOnlyTip')} checked={ck.httpOnly} readOnly={readOnly} onChange={(v) => set('affinity.cookie.httpOnly', v)} />
      </fieldset>
    </>
  );
}
AffinitySection.propTypes = sectionPropTypes;

// ---- Authentication ----
function AuthSection({ p, set, readOnly, t, apiClient }) {
  const ak = p.authentication.apiKey;
  const jwt = p.authentication.jwt;
  const keys = ak.keys;
  const updateKey = (i, patch) => set('authentication.apiKey.keys', keys.map((k, j) => (j === i ? { ...k, ...patch } : k)));
  return (
    <>
      <Help>{t('policies.auth.help')}</Help>
      <Help>{t('policies.auth.orderHelp')}</Help>
      <fieldset className="pol-fieldset">
        <legend className="form-label" title={t('policies.auth.apiKeyTip')}>
          {t('policies.auth.apiKey')}
        </legend>
        <CheckboxField label={t('policies.auth.apiKeyEnabled')} tip={t('policies.auth.apiKeyEnabledTip')} checked={ak.enabled} readOnly={readOnly} onChange={(v) => set('authentication.apiKey.enabled', v)} />
        <div className="pol-grid">
          <TextField label={t('policies.auth.headerName')} tip={t('policies.auth.headerNameTip')} value={ak.headerName} mono readOnly={readOnly} onChange={(v) => set('authentication.apiKey.headerName', v)} />
          <TextField
            label={t('policies.auth.queryParameter')}
            value={ak.queryParameter}
            mono
            hint={t('policies.auth.queryParameterHint')}
            tip={t('policies.auth.queryParameterTip')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.apiKey.queryParameter', v)}
          />
        </div>
        <div className="pol-subhead" title={t('policies.auth.keysTip')}>
          {t('policies.auth.keys')}
        </div>
        <FieldHint>{t('policies.auth.keyHint')}</FieldHint>
        {keys.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
        {keys.map((k, i) => (
          <div className="pol-row pol-row--key" key={i} data-testid={`apikey-row-${i}`}>
            <TextField label={t('policies.auth.keyName')} tip={t('policies.auth.keyNameTip')} value={k.name} readOnly={readOnly} onChange={(v) => updateKey(i, { name: v })} />
            <SecretField label={t('policies.auth.key')} tip={t('policies.auth.keyTip')} value={k.key ?? ''} readOnly={readOnly} onChange={(v) => updateKey(i, { key: v })} />
            <TextField
              label={t('policies.auth.keySha256')}
              tip={t('policies.auth.keySha256Tip')}
              value={k.keySha256}
              mono
              readOnly={readOnly}
              onChange={(v) => updateKey(i, { keySha256: v })}
            />
            <CheckboxField label={t('policies.auth.keyActive')} tip={t('policies.auth.keyActiveTip')} checked={k.active} readOnly={readOnly} onChange={(v) => updateKey(i, { active: v })} />
            <RowActions index={i} count={keys.length} readOnly={readOnly} removeTip={t('policies.auth.removeKeyTip')} onRemove={(idx) => set('authentication.apiKey.keys', keys.filter((_, j) => j !== idx))} />
          </div>
        ))}
        {!readOnly && (
          <button type="button" className="btn btn-secondary btn-sm" title={t('policies.auth.addKeyTip')} onClick={() => set('authentication.apiKey.keys', [...keys, defaultStaticKey()])}>
            <Icons.Plus size={14} />
            {t('policies.auth.addKey')}
          </button>
        )}
        <CheckboxField
          label={t('policies.auth.useCredentialStore')}
          tip={t('policies.auth.useCredentialStoreTip')}
          checked={ak.useCredentialStore}
          readOnly={readOnly}
          onChange={(v) => set('authentication.apiKey.useCredentialStore', v)}
        />
        <CheckboxField label={t('policies.auth.stripFromRequest')} tip={t('policies.auth.stripFromRequestTip')} checked={ak.stripFromRequest} readOnly={readOnly} onChange={(v) => set('authentication.apiKey.stripFromRequest', v)} />
      </fieldset>

      <fieldset className="pol-fieldset">
        <legend className="form-label" title={t('policies.auth.jwtTip')}>
          {t('policies.auth.jwt')}
        </legend>
        <CheckboxField label={t('policies.auth.jwtEnabled')} tip={t('policies.auth.jwtEnabledTip')} checked={jwt.enabled} readOnly={readOnly} onChange={(v) => set('authentication.jwt.enabled', v)} />
        <div className="pol-grid">
          <TextField
            label={t('policies.auth.jwksUrl')}
            value={jwt.jwksUrl}
            mono
            placeholder="https://issuer.example.com/.well-known/jwks.json"
            tip={t('policies.auth.jwksUrlTip')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.jwksUrl', v)}
          />
          <SecretField
            label={t('policies.auth.signingKey')}
            value={jwt.signingKey ?? ''}
            hint={t('policies.auth.signingKeyHint')}
            tip={t('policies.auth.signingKeyTip')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.signingKey', v)}
          />
          <TextField label={t('policies.auth.identityClaim')} tip={t('policies.auth.identityClaimTip')} value={jwt.identityClaim} mono readOnly={readOnly} onChange={(v) => set('authentication.jwt.identityClaim', v)} />
          <NumberField
            label={t('policies.auth.clockSkewSeconds')}
            value={jwt.clockSkewSeconds}
            range={RANGES['authentication.jwt.clockSkewSeconds']}
            tip={t('policies.auth.clockSkewSecondsTip')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.clockSkewSeconds', v)}
          />
          <NumberField
            label={t('policies.auth.jwksRefreshSeconds')}
            value={jwt.jwksRefreshSeconds}
            range={RANGES['authentication.jwt.jwksRefreshSeconds']}
            tip={t('policies.auth.jwksRefreshSecondsTip')}
            readOnly={readOnly}
            onChange={(v) => set('authentication.jwt.jwksRefreshSeconds', v)}
          />
        </div>
        <StringListEditor label={t('policies.auth.validIssuers')} tip={t('policies.auth.validIssuersTip')} values={jwt.validIssuers} readOnly={readOnly} onChange={(v) => set('authentication.jwt.validIssuers', v)} />
        <StringListEditor label={t('policies.auth.validAudiences')} tip={t('policies.auth.validAudiencesTip')} values={jwt.validAudiences} readOnly={readOnly} onChange={(v) => set('authentication.jwt.validAudiences', v)} />
        <StringListEditor
          label={t('policies.auth.allowedAlgorithms')}
          values={jwt.allowedAlgorithms}
          readOnly={readOnly}
          suggestions={JWT_ALGORITHMS}
          hint={t('policies.auth.allowedAlgorithmsHint')}
          tip={t('policies.auth.allowedAlgorithmsTip')}
          onChange={(v) => set('authentication.jwt.allowedAlgorithms', v)}
        />
        <KeyValueEditor
          label={t('policies.auth.requiredClaims')}
          tip={t('policies.auth.requiredClaimsTip')}
          value={jwt.requiredClaims}
          keyLabel={t('policies.auth.claim')}
          valueLabel={t('policies.auth.claimValue')}
          keyTip={t('policies.auth.requiredClaimTip')}
          valueTip={t('policies.auth.claimValueTip')}
          readOnly={readOnly}
          onChange={(v) => set('authentication.jwt.requiredClaims', v)}
        />
        <KeyValueEditor
          label={t('policies.auth.forwardClaims')}
          tip={t('policies.auth.forwardClaimsTip')}
          value={jwt.forwardClaims}
          keyLabel={t('policies.auth.claim')}
          valueLabel={t('policies.auth.forwardHeader')}
          keyTip={t('policies.auth.forwardClaimTip')}
          valueTip={t('policies.auth.forwardHeaderTip')}
          valuePlaceholder="x-user-id"
          readOnly={readOnly}
          onChange={(v) => set('authentication.jwt.forwardClaims', v)}
        />
      </fieldset>

      <BasicAuthFields p={p} set={set} readOnly={readOnly} t={t} apiClient={apiClient} />
      <ForwardAuthFields p={p} set={set} readOnly={readOnly} t={t} />

      <CheckboxField
        label={t('policies.auth.invokeCallback')}
        tip={t('policies.auth.invokeCallbackTip')}
        checked={p.authentication.invokeCallback}
        readOnly={readOnly}
        onChange={(v) => set('authentication.invokeCallback', v)}
      />
    </>
  );
}
AuthSection.propTypes = { ...sectionPropTypes, apiClient: PropTypes.object };

// HTTP Basic users (7.4.0). Passwords are typed into the adder, hashed by the management API, and only the hash
// goes into the policy; the typed password lives in this component's state until the hash comes back.
function BasicAuthFields({ p, set, readOnly, t, apiClient }) {
  const basic = p.authentication.basic;
  const users = basic.users;
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const updateUser = (i, patch) => set('authentication.basic.users', users.map((u, j) => (j === i ? { ...u, ...patch } : u)));

  const hashAndAdd = async () => {
    const name = username.trim();
    setError(null);
    if (name === '') {
      setError(t('policies.auth.basicUsernameRequired'));
      return;
    }
    if (password.length < 8 || password.length > 256) {
      setError(t('policies.auth.basicPasswordPolicy'));
      return;
    }
    if (!apiClient || typeof apiClient.hashBasicPassword !== 'function') {
      setError(t('policies.auth.basicHashUnavailable'));
      return;
    }
    setBusy(true);
    try {
      const result = await apiClient.hashBasicPassword(password);
      const hash = result?.passwordHash ?? result?.PasswordHash;
      if (!hash) throw new Error(t('policies.auth.basicHashUnavailable'));
      const existing = users.findIndex((u) => u.username === name);
      if (existing >= 0) updateUser(existing, { passwordHash: hash });
      else set('authentication.basic.users', [...users, { username: name, passwordHash: hash, active: true }]);
      setUsername('');
      setPassword('');
    } catch (e) {
      setError(e?.message || t('policies.auth.basicHashUnavailable'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <fieldset className="pol-fieldset">
      <legend className="form-label" title={t('policies.auth.basicTip')}>
        {t('policies.auth.basic')}
      </legend>
      <CheckboxField label={t('policies.auth.basicEnabled')} tip={t('policies.auth.basicEnabledTip')} checked={basic.enabled} readOnly={readOnly} onChange={(v) => set('authentication.basic.enabled', v)} />
      <div className="pol-grid">
        <TextField label={t('policies.auth.basicRealm')} tip={t('policies.auth.basicRealmTip')} value={basic.realm} readOnly={readOnly} onChange={(v) => set('authentication.basic.realm', v)} />
      </div>
      <div className="pol-subhead" title={t('policies.auth.basicUsersTip')}>
        {t('policies.auth.basicUsers')}
      </div>
      {users.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {users.map((u, i) => {
        const valid = isBasicPasswordHash(u.passwordHash);
        return (
          <div className="pol-row pol-row--basic-user" key={i} data-testid={`basic-user-row-${i}`}>
            <TextField label={t('policies.auth.basicUsername')} tip={t('policies.auth.basicUsernameTip')} value={u.username} readOnly={readOnly} onChange={(v) => updateUser(i, { username: v })} />
            <div className="form-group pol-field">
              <span className="form-label" title={t('policies.auth.basicHashTip')}>
                {t('policies.auth.basicHash')}
              </span>
              <span className="pol-mono pol-basic-hash" title={u.passwordHash} data-testid={`basic-user-hash-${i}`}>
                {valid ? shortPasswordHash(u.passwordHash) : u.passwordHash ? u.passwordHash.slice(0, 16) + '…' : ''}
              </span>{' '}
              <Badge tone={valid ? 'success' : 'danger'} title={valid ? t('policies.auth.basicHashValidTip') : t('policies.auth.basicHashInvalidTip')}>
                {valid ? t('policies.auth.basicHashValid') : t('policies.auth.basicHashInvalid')}
              </Badge>
            </div>
            <CheckboxField label={t('policies.auth.keyActive')} tip={t('policies.auth.basicActiveTip')} checked={u.active} readOnly={readOnly} onChange={(v) => updateUser(i, { active: v })} />
            <RowActions index={i} count={users.length} readOnly={readOnly} removeTip={t('policies.auth.basicRemoveTip')} onRemove={(idx) => set('authentication.basic.users', users.filter((_, j) => j !== idx))} />
          </div>
        );
      })}
      {!readOnly && (
        <div className="pol-row" data-testid="basic-user-adder">
          <TextField label={t('policies.auth.basicUsername')} tip={t('policies.auth.basicUsernameTip')} value={username} onChange={setUsername} />
          <SecretField label={t('policies.auth.basicPassword')} tip={t('policies.auth.basicPasswordTip')} hint={t('policies.auth.basicPasswordHint')} value={password} onChange={setPassword} />
          <button type="button" className="btn btn-secondary btn-sm" title={t('policies.auth.basicHashAddTip')} disabled={busy} onClick={hashAndAdd}>
            <Icons.Plus size={14} />
            {t('policies.auth.basicHashAdd')}
          </button>
        </div>
      )}
      {error && (
        <p className="pol-error" role="alert">
          {error}
        </p>
      )}
      <CheckboxField label={t('policies.auth.basicStrip')} tip={t('policies.auth.basicStripTip')} checked={basic.stripFromRequest} readOnly={readOnly} onChange={(v) => set('authentication.basic.stripFromRequest', v)} />
    </fieldset>
  );
}
BasicAuthFields.propTypes = { ...sectionPropTypes, apiClient: PropTypes.object };

// Forward authentication (7.4.0): a subrequest to an external service decides.
function ForwardAuthFields({ p, set, readOnly, t }) {
  const fa = p.authentication.forwardAuth;
  const tls = fa.tls;
  return (
    <fieldset className="pol-fieldset">
      <legend className="form-label" title={t('policies.auth.forwardAuthTip')}>
        {t('policies.auth.forwardAuth')}
      </legend>
      <CheckboxField label={t('policies.auth.forwardAuthEnabled')} tip={t('policies.auth.forwardAuthEnabledTip')} checked={fa.enabled} readOnly={readOnly} onChange={(v) => set('authentication.forwardAuth.enabled', v)} />
      <div className="pol-grid">
        <TextField
          label={t('policies.auth.forwardAuthUrl')}
          tip={t('policies.auth.forwardAuthUrlTip')}
          value={fa.url}
          mono
          placeholder="http://auth.internal:9091/api/verify"
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.url', v)}
        />
        <SelectField
          label={t('policies.auth.forwardAuthMethod')}
          tip={t('policies.auth.forwardAuthMethodTip')}
          value={fa.method}
          options={FORWARD_AUTH_METHODS.map((m) => ({ value: m, label: m }))}
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.method', v)}
        />
        <NumberField
          label={t('policies.auth.forwardAuthTimeoutMs')}
          tip={t('policies.auth.forwardAuthTimeoutMsTip')}
          value={fa.timeoutMs}
          range={RANGES['authentication.forwardAuth.timeoutMs']}
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.timeoutMs', v)}
        />
        <TextField
          label={t('policies.auth.forwardAuthIdentityHeader')}
          tip={t('policies.auth.forwardAuthIdentityHeaderTip')}
          value={fa.identityHeader}
          mono
          placeholder="Remote-User"
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.identityHeader', v)}
        />
      </div>
      <StringListEditor
        label={t('policies.auth.forwardAuthRequestHeaders')}
        tip={t('policies.auth.forwardAuthRequestHeadersTip')}
        values={fa.requestHeaders}
        readOnly={readOnly}
        onChange={(v) => set('authentication.forwardAuth.requestHeaders', v)}
      />
      <StringListEditor
        label={t('policies.auth.forwardAuthResponseHeaders')}
        tip={t('policies.auth.forwardAuthResponseHeadersTip')}
        hint={t('policies.auth.forwardAuthResponseHeadersHint')}
        values={fa.responseHeaders}
        readOnly={readOnly}
        onChange={(v) => set('authentication.forwardAuth.responseHeaders', v)}
      />
      <div className="pol-subhead" title={t('policies.auth.forwardAuthCacheTip')}>
        {t('policies.auth.forwardAuthCache')}
      </div>
      <div className="pol-grid">
        <NumberField
          label={t('policies.auth.forwardAuthCacheTtlSeconds')}
          tip={t('policies.auth.forwardAuthCacheTtlSecondsTip')}
          value={fa.cacheTtlSeconds}
          range={RANGES['authentication.forwardAuth.cacheTtlSeconds']}
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.cacheTtlSeconds', v)}
        />
        <TextField
          label={t('policies.auth.forwardAuthCacheKeyHeader')}
          tip={t('policies.auth.forwardAuthCacheKeyHeaderTip')}
          value={fa.cacheKeyHeader}
          mono
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.cacheKeyHeader', v)}
        />
        <TextField
          label={t('policies.auth.forwardAuthCacheKeyCookie')}
          tip={t('policies.auth.forwardAuthCacheKeyCookieTip')}
          value={fa.cacheKeyCookie}
          mono
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.cacheKeyCookie', v)}
        />
        <NumberField
          label={t('policies.auth.forwardAuthCacheMaxEntries')}
          tip={t('policies.auth.forwardAuthCacheMaxEntriesTip')}
          value={fa.cacheMaxEntries}
          range={RANGES['authentication.forwardAuth.cacheMaxEntries']}
          readOnly={readOnly}
          onChange={(v) => set('authentication.forwardAuth.cacheMaxEntries', v)}
        />
      </div>
      <div className="pol-subhead" title={t('policies.auth.forwardAuthTlsTip')}>
        {t('policies.auth.forwardAuthTls')}
      </div>
      <CheckboxField
        label={t('policies.auth.forwardAuthTlsValidate')}
        tip={t('policies.auth.forwardAuthTlsValidateTip')}
        checked={tls.validateCertificate}
        readOnly={readOnly}
        onChange={(v) => set('authentication.forwardAuth.tls.validateCertificate', v)}
      />
      <div className="pol-grid">
        <TextField label={t('policies.auth.forwardAuthTlsCa')} tip={t('policies.auth.forwardAuthTlsCaTip')} value={tls.trustedCaCertificateFile} mono readOnly={readOnly} onChange={(v) => set('authentication.forwardAuth.tls.trustedCaCertificateFile', v)} />
        <TextField label={t('policies.auth.forwardAuthTlsServerName')} tip={t('policies.auth.forwardAuthTlsServerNameTip')} value={tls.serverName} mono readOnly={readOnly} onChange={(v) => set('authentication.forwardAuth.tls.serverName', v)} />
        <TextField label={t('policies.auth.forwardAuthTlsClientCert')} tip={t('policies.auth.forwardAuthTlsClientCertTip')} value={tls.clientCertificateFile} mono readOnly={readOnly} onChange={(v) => set('authentication.forwardAuth.tls.clientCertificateFile', v)} />
        <TextField label={t('policies.auth.forwardAuthTlsClientKey')} tip={t('policies.auth.forwardAuthTlsClientKeyTip')} value={tls.clientKeyFile} mono readOnly={readOnly} onChange={(v) => set('authentication.forwardAuth.tls.clientKeyFile', v)} />
      </div>
    </fieldset>
  );
}
ForwardAuthFields.propTypes = sectionPropTypes;

// ---- IP filter ----
function IpFilterSection({ p, set, readOnly, t }) {
  const f = p.ipFilter;
  return (
    <>
      <Help>{t('policies.ipFilter.help')}</Help>
      <CheckboxField label={t('policies.ipFilter.enabled')} tip={t('policies.ipFilter.enabledTip')} checked={f.enabled} readOnly={readOnly} onChange={(v) => set('ipFilter.enabled', v)} />
      <div className="pol-grid">
        <SelectField
          label={t('policies.ipFilter.mode')}
          value={f.mode}
          tip={t('policies.ipFilter.modeTip')}
          options={IP_FILTER_MODES.map((m) => ({ value: m, label: t(`policies.ipFilter.modes.${m}`), tip: t(`policies.ipFilter.modeTips.${m}`) }))}
          readOnly={readOnly}
          onChange={(v) => set('ipFilter.mode', v)}
        />
      </div>
      <StringListEditor
        label={t('policies.ipFilter.cidrs')}
        values={f.cidrs}
        readOnly={readOnly}
        placeholder={t('policies.ipFilter.placeholder')}
        tip={t('policies.ipFilter.cidrsTip')}
        onChange={(v) => set('ipFilter.cidrs', v)}
      />
      {f.enabled && f.mode === 'Allow' && f.cidrs.length === 0 && (
        <p className="pol-warning" role="note" title={t('policies.ipFilter.allowEmptyWarningTip')}>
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
      <CheckboxField label={t('policies.maintenance.enabled')} tip={t('policies.maintenance.enabledTip')} checked={m.enabled} readOnly={readOnly} onChange={(v) => set('maintenance.enabled', v)} />
      <div className="pol-grid">
        <NumberField
          label={t('policies.maintenance.statusCode')}
          value={m.statusCode}
          range={RANGES['maintenance.statusCode']}
          tip={t('policies.maintenance.statusCodeTip')}
          readOnly={readOnly}
          onChange={(v) => set('maintenance.statusCode', v)}
        />
        <TextField label={t('policies.maintenance.contentType')} tip={t('policies.maintenance.contentTypeTip')} value={m.contentType} mono readOnly={readOnly} onChange={(v) => set('maintenance.contentType', v)} />
        <NumberField
          label={t('policies.maintenance.retryAfterSeconds')}
          value={m.retryAfterSeconds}
          range={RANGES['maintenance.retryAfterSeconds']}
          hint={t('policies.maintenance.retryAfterHint')}
          tip={t('policies.maintenance.retryAfterSecondsTip')}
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
        tip={t('policies.maintenance.bodyTip')}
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
      tip={t(`policies.retry.${key}Tip`)}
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
        tip={t('policies.retry.retryOnStatusCodesTip')}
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
        {num('waitForOriginMs', { hint: t('policies.retry.waitForOriginMsHint') })}
        {num('waitForOriginPollMs')}
      </div>
      <CheckboxField label={t('policies.retry.jitter')} tip={t('policies.retry.jitterTip')} checked={r.jitter} readOnly={readOnly} onChange={(v) => set('retryPolicy.jitter', v)} />
      <CheckboxField label={t('policies.retry.respectRetryAfter')} tip={t('policies.retry.respectRetryAfterTip')} checked={r.respectRetryAfter} readOnly={readOnly} onChange={(v) => set('retryPolicy.respectRetryAfter', v)} />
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
            tip={t(`policies.timeouts.${k}Tip`)}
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

// ---- Cache ----

function CacheSection({ p, set, readOnly, t }) {
  const c = p.cache;
  return (
    <>
      <Help>{t('policies.cache.help')}</Help>
      <CheckboxField
        label={t('policies.cache.enabled')}
        tip={t('policies.cache.enabledTip')}
        checked={c.enabled}
        readOnly={readOnly}
        onChange={(v) => set('cache.enabled', v)}
      />
      <div className="pol-grid">
        <NumberField
          label={t('policies.cache.defaultTtlSeconds')}
          value={c.defaultTtlSeconds}
          range={RANGES['cache.defaultTtlSeconds']}
          hint={t('policies.cache.defaultTtlSecondsHint')}
          tip={t('policies.cache.defaultTtlSecondsTip')}
          readOnly={readOnly}
          onChange={(v) => set('cache.defaultTtlSeconds', v)}
        />
        <NumberField
          label={t('policies.cache.maxEntryBytes')}
          value={c.maxEntryBytes}
          range={RANGES['cache.maxEntryBytes']}
          hint={t('policies.cache.maxEntryBytesHint')}
          tip={t('policies.cache.maxEntryBytesTip')}
          readOnly={readOnly}
          onChange={(v) => set('cache.maxEntryBytes', v)}
        />
        <NumberField
          label={t('policies.cache.staleRetentionSeconds')}
          value={c.staleRetentionSeconds}
          range={RANGES['cache.staleRetentionSeconds']}
          hint={t('policies.cache.staleRetentionSecondsHint')}
          tip={t('policies.cache.staleRetentionSecondsTip')}
          readOnly={readOnly}
          onChange={(v) => set('cache.staleRetentionSeconds', v)}
        />
        <NumberField
          label={t('policies.cache.staleWhileRevalidateSeconds')}
          value={c.staleWhileRevalidateSeconds}
          range={RANGES['cache.staleWhileRevalidateSeconds']}
          hint={t('policies.cache.staleWhileRevalidateSecondsHint')}
          tip={t('policies.cache.staleWhileRevalidateSecondsTip')}
          readOnly={readOnly}
          onChange={(v) => set('cache.staleWhileRevalidateSeconds', v)}
        />
        <NumberField
          label={t('policies.cache.staleIfErrorSeconds')}
          value={c.staleIfErrorSeconds}
          range={RANGES['cache.staleIfErrorSeconds']}
          hint={t('policies.cache.staleIfErrorSecondsHint')}
          tip={t('policies.cache.staleIfErrorSecondsTip')}
          readOnly={readOnly}
          onChange={(v) => set('cache.staleIfErrorSeconds', v)}
        />
      </div>
      <StringListEditor
        label={t('policies.cache.varyHeaders')}
        values={c.varyHeaders}
        placeholder="X-Tenant"
        hint={t('policies.cache.varyHeadersHint', { max: MAX_CACHE_VARY_HEADERS })}
        tip={t('policies.cache.varyHeadersTip')}
        readOnly={readOnly}
        onChange={(v) => set('cache.varyHeaders', v)}
      />
      <CheckboxField
        label={t('policies.cache.coalesceMisses')}
        tip={t('policies.cache.coalesceMissesTip')}
        hint={t('policies.cache.coalesceMissesHint')}
        checked={c.coalesceMisses}
        readOnly={readOnly}
        onChange={(v) => set('cache.coalesceMisses', v)}
      />
      <CheckboxField
        label={t('policies.cache.cacheAuthenticated')}
        tip={t('policies.cache.cacheAuthenticatedTip')}
        hint={t('policies.cache.cacheAuthenticatedHint')}
        checked={c.cacheAuthenticated}
        readOnly={readOnly}
        onChange={(v) => set('cache.cacheAuthenticated', v)}
      />
      {c.cacheAuthenticated && (
        <p className="pol-warning" role="note" title={t('policies.cache.cacheAuthenticatedWarningTip')}>
          {t('policies.cache.cacheAuthenticatedWarning')}
        </p>
      )}
      <p className="pol-muted">{t('policies.cache.storeNote')}</p>
    </>
  );
}

CacheSection.propTypes = sectionPropTypes;

// ---- Compression ----

// Accept-Encoding headers of common clients, for the "who gets what" preview.
const COMPRESSION_SAMPLE_CLIENTS = [
  { key: 'browser', header: 'gzip, deflate, br, zstd' },
  { key: 'curl', header: 'deflate, gzip' },
  { key: 'gzipOnly', header: 'gzip' },
  { key: 'none', header: '' },
];

function CompressionSection({ p, set, readOnly, t }) {
  const c = p.compression;
  const [tryHeader, setTryHeader] = useState('');
  const offered = c.encodings;
  const others = COMPRESSION_ENCODINGS.filter((e) => !offered.includes(e));
  const setEncodings = (next) => set('compression.encodings', next);
  const toggle = (e, on) => setEncodings(on ? [...offered, e] : offered.filter((x) => x !== e));
  const typesAreDefault =
    c.contentTypes.length === DEFAULT_COMPRESSION_CONTENT_TYPES.length &&
    c.contentTypes.every((v, i) => v === DEFAULT_COMPRESSION_CONTENT_TYPES[i]);

  const outcome = (header) => {
    const e = negotiateEncoding(header, offered);
    return e ? (
      <span className="pol-compress__result" title={t('policies.compression.previewEncodedTip', { encoding: COMPRESSION_TOKENS[e] })}>
        <code>{COMPRESSION_TOKENS[e]}</code>
      </span>
    ) : (
      <span className="pol-muted" title={t('policies.compression.previewIdentityTip')}>
        {t('policies.compression.previewIdentity')}
      </span>
    );
  };

  const encodingRow = (e, index) => {
    const on = index >= 0;
    return (
      <li key={e} className={`pol-compress__enc ${on ? '' : 'pol-compress__enc--off'}`.trim()}>
        <span className="pol-compress__rank" aria-hidden="true">
          {on ? index + 1 : ''}
        </span>
        <label className="form-checkbox pol-check" title={t(`policies.compression.encodingTips.${e}`)}>
          <input
            type="checkbox"
            checked={on}
            disabled={readOnly || (on && offered.length === 1)}
            title={on && offered.length === 1 ? t('policies.compression.lastEncodingTip') : t(`policies.compression.encodingTips.${e}`)}
            onChange={(ev) => toggle(e, ev.target.checked)}
          />
          <span>{t(`policies.compression.encodings.${e}`)}</span>
        </label>
        <code className="pol-compress__token" title={t('policies.compression.tokenTip', { token: COMPRESSION_TOKENS[e] })}>
          {COMPRESSION_TOKENS[e]}
        </code>
        <span className="pol-compress__moves">
          {on && !readOnly && offered.length > 1 && (
            <>
              <Tooltip tip={t('policies.compression.moveUpTip')}>
                <button
                  type="button"
                  className="btn btn-secondary btn-sm"
                  aria-label={t('policies.moveUp')}
                  disabled={index === 0}
                  onClick={() => setEncodings(moveItem(offered, index, index - 1))}
                >
                  <Icons.ChevronUp size={14} />
                </button>
              </Tooltip>
              <Tooltip tip={t('policies.compression.moveDownTip')}>
                <button
                  type="button"
                  className="btn btn-secondary btn-sm"
                  aria-label={t('policies.moveDown')}
                  disabled={index === offered.length - 1}
                  onClick={() => setEncodings(moveItem(offered, index, index + 1))}
                >
                  <Icons.ChevronDown size={14} />
                </button>
              </Tooltip>
            </>
          )}
        </span>
      </li>
    );
  };

  return (
    <>
      <Help>{t('policies.compression.help')}</Help>
      <CheckboxField
        label={t('policies.compression.enabled')}
        tip={t('policies.compression.enabledTip')}
        checked={c.enabled}
        readOnly={readOnly}
        onChange={(v) => set('compression.enabled', v)}
      />

      <fieldset className="pol-fieldset" disabled={readOnly}>
        <legend className="pol-subhead" title={t('policies.compression.encodingsTip')}>
          {t('policies.compression.encodingsLabel')}
        </legend>
        <ul className="pol-compress__encs">
          {offered.map((e, i) => encodingRow(e, i))}
          {others.map((e) => encodingRow(e, -1))}
        </ul>
        <FieldHint>{t('policies.compression.encodingsHint')}</FieldHint>
      </fieldset>

      <div className="pol-grid">
        <SelectField
          label={t('policies.compression.level')}
          value={c.level}
          tip={t('policies.compression.levelTip')}
          options={COMPRESSION_LEVELS.map((l) => ({
            value: l,
            label: t(`policies.compression.levels.${l}`),
            tip: t(`policies.compression.levelTips.${l}`),
          }))}
          hint={t(`policies.compression.levelTips.${c.level}`)}
          readOnly={readOnly}
          onChange={(v) => set('compression.level', v)}
        />
        <NumberField
          label={t('policies.compression.minSizeBytes')}
          value={c.minSizeBytes}
          range={RANGES['compression.minSizeBytes']}
          hint={t('policies.compression.minSizeBytesHint')}
          tip={t('policies.compression.minSizeBytesTip')}
          readOnly={readOnly}
          onChange={(v) => set('compression.minSizeBytes', v)}
        />
      </div>
      <CheckboxField
        label={t('policies.compression.compressStreaming')}
        tip={t('policies.compression.compressStreamingTip')}
        hint={t('policies.compression.compressStreamingHint')}
        checked={c.compressStreaming}
        readOnly={readOnly}
        onChange={(v) => set('compression.compressStreaming', v)}
      />

      <StringListEditor
        label={t('policies.compression.contentTypes')}
        values={c.contentTypes}
        placeholder="application/json"
        hint={t('policies.compression.contentTypesHint')}
        tip={t('policies.compression.contentTypesTip')}
        readOnly={readOnly}
        onChange={(v) => set('compression.contentTypes', v)}
      />
      {!readOnly && !typesAreDefault && (
        <div>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            title={t('policies.compression.resetTypesTip')}
            onClick={() => set('compression.contentTypes', [...DEFAULT_COMPRESSION_CONTENT_TYPES])}
          >
            {t('policies.compression.resetTypes')}
          </button>
        </div>
      )}

      <fieldset className="pol-fieldset pol-compress__preview">
        <legend className="pol-subhead" title={t('policies.compression.previewTip')}>
          {t('policies.compression.preview')}
        </legend>
        {!c.enabled && (
          <p className="pol-muted" title={t('policies.compression.previewDisabledTip')}>
            {t('policies.compression.previewDisabled')}
          </p>
        )}
        <table className="pol-compress__table">
          <thead>
            <tr>
              <th scope="col" title={t('policies.compression.previewClientTip')}>{t('policies.compression.previewClient')}</th>
              <th scope="col" title={t('policies.compression.previewHeaderTip')}>{'Accept-Encoding'}</th>
              <th scope="col" title={t('policies.compression.previewResultTip')}>{t('policies.compression.previewResult')}</th>
            </tr>
          </thead>
          <tbody>
            {COMPRESSION_SAMPLE_CLIENTS.map((s) => (
              <tr key={s.key}>
                <td title={t(`policies.compression.clientTips.${s.key}`)}>{t(`policies.compression.clients.${s.key}`)}</td>
                <td>{s.header ? <code>{s.header}</code> : <span className="pol-muted">{t('policies.compression.previewNoHeader')}</span>}</td>
                <td>{c.enabled ? outcome(s.header) : <span className="pol-muted">{t('policies.compression.previewIdentity')}</span>}</td>
              </tr>
            ))}
            <tr>
              <td>
                <label htmlFor="pol-compress-try" title={t('policies.compression.previewTryTip')}>
                  {t('policies.compression.previewTry')}
                </label>
              </td>
              <td>
                <input
                  id="pol-compress-try"
                  className="form-input pol-mono pol-compress__try"
                  value={tryHeader}
                  disabled={readOnly}
                  dir="ltr"
                  placeholder="br;q=0.5, gzip"
                  title={t('policies.compression.previewTryTip')}
                  onChange={(ev) => setTryHeader(ev.target.value)}
                />
              </td>
              <td>{tryHeader.trim() === '' ? null : c.enabled ? outcome(tryHeader) : <span className="pol-muted">{t('policies.compression.previewIdentity')}</span>}</td>
            </tr>
          </tbody>
        </table>
        <FieldHint>{t('policies.compression.previewHint', { min: c.minSizeBytes })}</FieldHint>
      </fieldset>

      <p className="pol-help" title={t('policies.compression.neverTip')}>
        {t('policies.compression.never')}
      </p>
      {c.enabled && (
        <p className="pol-warning" role="note" title={t('policies.compression.breachTip')}>
          <Icons.Warning size={14} /> {t('policies.compression.breach')}
        </p>
      )}

      <fieldset className="pol-fieldset">
        <legend className="pol-subhead" title={t('policies.compression.requestBodiesTip')}>
          {t('policies.compression.requestBodies')}
        </legend>
        <CheckboxField
          label={t('policies.compression.decompressRequests')}
          tip={t('policies.compression.decompressRequestsTip')}
          hint={t('policies.compression.decompressRequestsHint')}
          checked={c.decompressRequests}
          readOnly={readOnly}
          onChange={(v) => set('compression.decompressRequests', v)}
        />
        {c.decompressRequests && (
          <div className="pol-grid">
            <NumberField
              label={t('policies.compression.maxDecompressedRequestBytes')}
              value={c.maxDecompressedRequestBytes}
              range={RANGES['compression.maxDecompressedRequestBytes']}
              hint={t('policies.compression.maxDecompressedRequestBytesHint')}
              tip={t('policies.compression.maxDecompressedRequestBytesTip')}
              readOnly={readOnly}
              onChange={(v) => set('compression.maxDecompressedRequestBytes', v)}
            />
          </div>
        )}
      </fieldset>
    </>
  );
}
CompressionSection.propTypes = sectionPropTypes;

// ---- Pinning ----
function PinningSection({ p, set, readOnly, t, boundOrigins }) {
  const rules = p.pinningRules;
  const update = (i, patch) => set('pinningRules', rules.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const originOptions = (current) => {
    const list = Array.isArray(boundOrigins) ? boundOrigins : [];
    const opts = [
      { value: '', label: t('policies.pinning.selectOrigin'), tip: t('policies.pinning.selectOriginTip') },
      ...list.map((o) => ({ value: o, label: o, tip: t('policies.pinning.boundOriginTip', { origin: o }) })),
    ];
    if (current && !list.includes(current)) {
      opts.push({ value: current, label: t('policies.pinning.notBound', { origin: current }), tip: t('policies.pinning.notBoundTip', { origin: current }) });
    }
    return opts;
  };
  return (
    <>
      <Help>{t('policies.pinning.help')}</Help>
      {p.action === 'Proxy' && Array.isArray(boundOrigins) && boundOrigins.length === 0 && <p className="pol-muted" title={t('policies.pinning.originTip')}>{t('policies.pinning.noOriginsHint')}</p>}
      {rules.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rules.map((r, i) => (
        <fieldset className="pol-fieldset pol-pin" key={i} data-testid={`pinning-row-${i}`}>
          <legend className="form-label" title={t('policies.pinning.ruleTip', { n: i + 1 })}>
            {t('policies.pinning.rule', { n: i + 1 })}
            {r.name ? `: ${r.name}` : ''}
            {r.enabled === false && (
              <Badge tone="neutral" className="pol-legend-badge" title={t('policies.pinning.disabledTip')}>
                {t('common.disabled')}
              </Badge>
            )}
          </legend>
          <div className="pol-grid">
            <TextField label={t('policies.pinning.name')} tip={t('policies.pinning.nameTip')} value={r.name} readOnly={readOnly} onChange={(v) => update(i, { name: v })} />
            <SelectField
              label={t('policies.keySource')}
              value={r.keySource}
              tip={t('policies.pinning.keySourceTip')}
              options={keySourceOptions(t, { includeGlobal: false })}
              readOnly={readOnly}
              onChange={(v) => update(i, { keySource: v })}
            />
            <TextField
              label={t('policies.keyName')}
              value={r.keyName}
              mono
              readOnly={readOnly || !KEY_SOURCES_NEEDING_NAME.includes(r.keySource)}
              tip={t('policies.keyNameTip')}
              onChange={(v) => update(i, { keyName: v })}
            />
            {Array.isArray(boundOrigins) ? (
              <SelectField label={t('policies.pinning.origin')} tip={t('policies.pinning.originTip')} value={r.origin || ''} options={originOptions(r.origin)} readOnly={readOnly} onChange={(v) => update(i, { origin: v })} />
            ) : (
              <TextField label={t('policies.pinning.origin')} tip={t('policies.pinning.originTip')} value={r.origin} mono readOnly={readOnly} onChange={(v) => update(i, { origin: v })} />
            )}
            <SelectField
              label={t('policies.pinning.fallback')}
              value={r.fallback}
              tip={t('policies.pinning.fallbackTip')}
              options={PINNING_FALLBACKS.map((f) => ({ value: f, label: t(`policies.pinning.fallbacks.${f}`), tip: t(`policies.pinning.fallbackTips.${f}`) }))}
              readOnly={readOnly}
              onChange={(v) => update(i, { fallback: v })}
            />
          </div>
          <StringListEditor label={t('policies.pinning.values')} tip={t('policies.pinning.valuesTip')} values={r.values} readOnly={readOnly} split={false} onChange={(v) => update(i, { values: v.map(String) })} />
          <div className="pol-row-footer">
            <CheckboxField label={t('policies.pinning.enabled')} tip={t('policies.pinning.enabledTip')} checked={r.enabled !== false} readOnly={readOnly} onChange={(v) => update(i, { enabled: v })} />
            <RowActions
              index={i}
              count={rules.length}
              readOnly={readOnly}
              removeTip={t('policies.pinning.removeTip')}
              onMove={(from, to) => set('pinningRules', moveItem(rules, from, to))}
              onRemove={(idx) => set('pinningRules', rules.filter((_, j) => j !== idx))}
            />
          </div>
        </fieldset>
      ))}
      {!readOnly && (
        <button type="button" className="btn btn-secondary btn-sm" title={t('policies.pinning.addRuleTip')} onClick={() => set('pinningRules', [...rules, defaultPinningRule()])}>
          <Icons.Plus size={14} />
          {t('policies.pinning.addRule')}
        </button>
      )}
    </>
  );
}
PinningSection.propTypes = { ...sectionPropTypes, boundOrigins: PropTypes.arrayOf(PropTypes.string) };

// ---- Response rules (7.4.0) ----
// Ordered rules over the origin's response: the first whose Match holds replaces the response (Respond, Redirect,
// Template) or sends the request to another origin (Forward).
function ResponseRulesSection({ p, set, readOnly, t }) {
  const rules = p.responseRules;
  const update = (i, next) => set('responseRules', rules.map((r, j) => (j === i ? next : r)));
  const patch = (i, values) => update(i, { ...rules[i], ...values });
  const patchMatch = (i, values) => patch(i, { match: { ...rules[i].match, ...values } });
  const full = rules.length >= MAX_RESPONSE_RULES;
  return (
    <>
      <Help>{t('policies.responseRules.help')}</Help>
      <TemplateHelp />
      {rules.length === 0 && <p className="pol-muted">{t('policies.empty')}</p>}
      {rules.map((r, i) => {
        const header = String(r.match.header ?? '').trim();
        const valueless = VALUELESS_OPERATORS.includes(r.match.operator);
        return (
          <fieldset className="pol-fieldset pol-response-rule" key={i} data-testid={`response-rule-${i}`}>
            <legend className="form-label" title={t('policies.responseRules.ruleTip')}>
              {responseRuleLabel(r, i, t)}
            </legend>
            <div className="pol-grid pol-grid--two">
              <TextField
                label={t('policies.responseRules.name')}
                tip={t('policies.responseRules.nameTip')}
                value={r.name}
                mono
                readOnly={readOnly}
                onChange={(v) => patch(i, { name: v })}
              />
              <SelectField
                label={t('policies.responseRules.action')}
                tip={`${t('policies.responseRules.actionTip')}\n\n${t(`policies.responseRules.actionTips.${r.action}`)}`}
                value={r.action}
                options={RESPONSE_RULE_ACTIONS.map((a) => ({
                  value: a,
                  label: t(`policies.responseRules.actions.${a}`),
                  tip: t(`policies.responseRules.actionTips.${a}`),
                }))}
                readOnly={readOnly}
                onChange={(v) => update(i, withResponseRuleAction(r, v))}
              />
            </div>
            <div className="pol-subhead" title={t('policies.responseRules.matchTip')}>
              {t('policies.responseRules.match')}
            </div>
            <div className="pol-grid pol-grid--two">
              <TextField
                label={t('policies.responseRules.statusCodes')}
                tip={t('policies.responseRules.statusCodesTip')}
                value={r.match.statusCodes}
                placeholder="404,500-599"
                mono
                readOnly={readOnly}
                onChange={(v) => patchMatch(i, { statusCodes: v })}
              />
              <TextField
                label={t('policies.responseRules.header')}
                tip={t('policies.responseRules.headerTip')}
                value={r.match.header}
                placeholder="x-error-code"
                mono
                readOnly={readOnly}
                onChange={(v) => patchMatch(i, { header: v })}
              />
              <SelectField
                label={t('policies.responseRules.operator')}
                tip={t('policies.responseRules.operatorTip')}
                value={r.match.operator}
                options={RESPONSE_RULE_OPERATORS.map((op) => ({ value: op, label: t(`policies.match.operators.${op}`) }))}
                readOnly={readOnly || !header}
                onChange={(v) => patchMatch(i, { operator: v })}
              />
              <TextField
                label={t('policies.responseRules.value')}
                tip={t('policies.responseRules.valueTip')}
                value={header && !valueless ? r.match.value : ''}
                mono
                readOnly={readOnly || !header || valueless}
                onChange={(v) => patchMatch(i, { value: v })}
              />
            </div>
            <CheckboxField
              label={t('policies.responseRules.ignoreCase')}
              tip={t('policies.responseRules.ignoreCaseTip')}
              checked={r.match.ignoreCase !== false}
              readOnly={readOnly || !header}
              onChange={(v) => patchMatch(i, { ignoreCase: v })}
            />
            <div className="pol-subhead" title={t(`policies.responseRules.actionTips.${r.action}`)}>
              {t(`policies.responseRules.actions.${r.action}`)}
            </div>
            {r.action === 'Respond' && (
              <StaticResponseFields value={r.respond} readOnly={readOnly} onChange={(v) => patch(i, { respond: v })} testId={`response-rule-${i}-respond`} />
            )}
            {r.action === 'Redirect' && (
              <RedirectFields value={r.redirect} readOnly={readOnly} onChange={(v) => patch(i, { redirect: v })} testId={`response-rule-${i}-redirect`} />
            )}
            {r.action === 'Template' && (
              <div className="pol-grid pol-grid--two">
                <NumberField
                  label={t('policies.responseRules.templateStatus')}
                  tip={t('policies.responseRules.templateStatusTip')}
                  hint={t('policies.responseRules.templateStatusHint')}
                  value={r.template?.statusCode ?? 0}
                  readOnly={readOnly}
                  onChange={(v) => patch(i, { template: { ...(r.template || {}), statusCode: v } })}
                />
              </div>
            )}
            {r.action === 'Forward' && (
              <div className="pol-grid pol-grid--two">
                <TextField
                  label={t('policies.responseRules.forwardOrigin')}
                  tip={t('policies.responseRules.forwardOriginTip')}
                  value={r.forward?.origin}
                  placeholder="fallback-origin"
                  mono
                  readOnly={readOnly}
                  onChange={(v) => patch(i, { forward: { ...(r.forward || {}), origin: v } })}
                />
                <TextField
                  label={t('policies.responseRules.forwardPath')}
                  tip={t('policies.responseRules.forwardPathTip')}
                  hint={t('policies.responseRules.forwardPathHint')}
                  value={r.forward?.path}
                  placeholder="/fallback{path}"
                  mono
                  readOnly={readOnly}
                  onChange={(v) => patch(i, { forward: { ...(r.forward || {}), path: v } })}
                />
              </div>
            )}
            <div className="pol-row-footer">
              <span />
              <RowActions
                index={i}
                count={rules.length}
                readOnly={readOnly}
                removeTip={t('policies.responseRules.removeTip')}
                onMove={(from, to) => set('responseRules', moveItem(rules, from, to))}
                onRemove={(idx) => set('responseRules', rules.filter((_, j) => j !== idx))}
              />
            </div>
          </fieldset>
        );
      })}
      {!readOnly && (
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          disabled={full}
          title={full ? t('policies.responseRules.fullTip', { max: MAX_RESPONSE_RULES }) : t('policies.responseRules.addTip')}
          onClick={() => set('responseRules', [...rules, defaultResponseRule()])}
        >
          <Icons.Plus size={14} />
          {t('policies.responseRules.add')}
        </button>
      )}
    </>
  );
}
ResponseRulesSection.propTypes = sectionPropTypes;

// ---- History ----
function HistorySection({ p, set, readOnly, t }) {
  const custom = p.history != null;
  const h = p.history || defaultHistory();
  return (
    <>
      <Help>{t('policies.history.help')}</Help>
      <fieldset className="pol-radios" disabled={readOnly}>
        <legend className="form-label" title={t('policies.history.modeTip')}>
          {t('policies.history.mode')}
        </legend>
        <label className="form-checkbox" title={t('policies.history.inheritTip')}>
          <input type="radio" name="history-mode" title={t('policies.history.inheritTip')} checked={!custom} onChange={() => set('history', null)} />
          <span>{t('policies.history.inherit')}</span>
        </label>
        <label className="form-checkbox" title={t('policies.history.customTip')}>
          <input type="radio" name="history-mode" title={t('policies.history.customTip')} checked={custom} onChange={() => set('history', defaultHistory())} />
          <span>{t('policies.history.custom')}</span>
        </label>
      </fieldset>
      {custom ? (
        <>
          <CheckboxField label={t('policies.history.enabled')} tip={t('policies.history.enabledTip')} checked={h.enabled} readOnly={readOnly} onChange={(v) => set('history.enabled', v)} />
          <div className="pol-grid">
            <NumberField
              label={t('policies.history.sampleRate')}
              tip={t('policies.history.sampleRateTip')}
              hint={t('policies.history.sampleRateHint')}
              value={h.sampleRate}
              range={[0, 1]}
              step={0.01}
              readOnly={readOnly}
              onChange={(v) => set('history.sampleRate', v)}
            />
          </div>
          <CheckboxField
            label={t('policies.history.alwaysRecordErrors')}
            tip={t('policies.history.alwaysRecordErrorsTip')}
            checked={h.alwaysRecordErrors}
            readOnly={readOnly}
            onChange={(v) => set('history.alwaysRecordErrors', v)}
          />
          <fieldset className="pol-fieldset" data-testid="history-redaction">
            <legend className="form-label" title={t('policies.redaction.endpointTip')}>
              {t('policies.redaction.endpointTitle')}
            </legend>
            <Help>{t('policies.redaction.endpointHelp')}</Help>
            <RedactionRulesEditor
              rules={h.redaction?.rules ?? []}
              readOnly={readOnly}
              idPrefix="history-redaction"
              onChange={(rules) =>
                set('history.redaction', rules.length === 0 && !h.redaction?.replaceGlobalRules ? null : { ...defaultHistoryRedaction(), ...h.redaction, rules })
              }
            />
            <CheckboxField
              label={t('policies.redaction.replaceGlobalRules')}
              tip={t('policies.redaction.replaceGlobalRulesTip')}
              checked={!!h.redaction?.replaceGlobalRules}
              readOnly={readOnly}
              onChange={(v) => set('history.redaction', { ...defaultHistoryRedaction(), ...h.redaction, replaceGlobalRules: v })}
            />
          </fieldset>
        </>
      ) : (
        <p className="pol-muted" title={t('policies.history.inheritTip')}>
          {t('policies.history.inheritHint')}
        </p>
      )}
    </>
  );
}
HistorySection.propTypes = sectionPropTypes;

// ---- Hooks ----
// Hooks are code in the application that embeds Switchboard, named here by key. The keys and limits are read-only: the
// section reads the loaded record (not the normalized one) and has no inputs for them, so a save sends them back as they
// were loaded. The response mode rules (7.2.0) are edited below them.
function HooksSection({ p, set, readOnly, t, apiClient }) {
  const fmt = useFormatters();
  const h = endpointHooks(p);
  const notSet = (
    <span className="pol-muted" title={t('policies.hooks.notSetTip')}>
      {t('policies.hooks.notSet')}
    </span>
  );
  const key = (value) => (value ? <code className="pol-mono pol-hooks__key">{value}</code> : notSet);
  // A method -> patterns dictionary as a list, or "Every route" (with its own tip) when empty.
  const routeList = (dict, allTip) => {
    const routes = Object.entries(dict).filter(([, patterns]) => Array.isArray(patterns) && patterns.length > 0);
    if (routes.length === 0) {
      return (
        <span className="pol-muted" title={t(allTip)}>
          {t('policies.hooks.decisionBodyRoutesAll')}
        </span>
      );
    }
    return (
      <ul className="pol-hooks__routes">
        {routes.map(([method, patterns]) => (
          <li key={method}>
            <code className="pol-mono">{method}</code>{' '}
            {patterns.map((pattern) => (
              <code key={pattern} className="pol-mono pol-hooks__pattern">
                {pattern}
              </code>
            ))}
          </li>
        ))}
      </ul>
    );
  };
  const rows = [
    ['decisionHandler', key(h.decisionHandler)],
    [
      'decisionTimeout',
      h.decisionTimeoutMs == null ? (
        <span className="pol-muted" title={t('policies.hooks.decisionTimeoutInheritTip')}>
          {t('policies.hooks.decisionTimeoutInherit')}
        </span>
      ) : (
        <span title={t('policies.hooks.msTip', { ms: fmt.number(h.decisionTimeoutMs) })}>{fmt.duration(h.decisionTimeoutMs)}</span>
      ),
    ],
    [
      'decisionBodyLimit',
      h.decisionBodyLimitBytes > 0 ? (
        <span title={t('policies.hooks.bytesTip', { bytes: fmt.number(h.decisionBodyLimitBytes) })}>{fmt.bytes(h.decisionBodyLimitBytes)}</span>
      ) : (
        <span className="pol-muted" title={t('policies.hooks.decisionBodyNoneTip')}>
          {t('policies.hooks.decisionBodyNone')}
        </span>
      ),
    ],
    ['decisionBodyRoutes', routeList(h.decisionBodyRoutes, 'policies.hooks.decisionBodyRoutesAllTip')],
    [
      'decisionBodyUnknownLength',
      h.decisionBodyBufferUnknownLength ? (
        <span title={t('policies.hooks.decisionBodyUnknownLengthOnTip')}>{t('policies.hooks.decisionBodyUnknownLengthOn')}</span>
      ) : (
        <span className="pol-muted" title={t('policies.hooks.decisionBodyUnknownLengthOffTip')}>
          {t('policies.hooks.decisionBodyUnknownLengthOff')}
        </span>
      ),
    ],
    [
      'requestBodyFilter',
      h.requestBodyFilter ? (
        <span title={t('policies.hooks.requestBodyFilterOnTip')}>{t('policies.hooks.requestBodyFilterOn')}</span>
      ) : (
        <span className="pol-muted" title={t('policies.hooks.requestBodyFilterOffTip')}>
          {t('policies.hooks.requestBodyFilterOff')}
        </span>
      ),
    ],
    ['requestBodyFilterRoutes', routeList(h.requestBodyFilterRoutes, 'policies.hooks.requestBodyFilterRoutesAllTip')],
    ['webSocketInterceptor', key(h.webSocketInterceptor)],
    [
      'webSocketMaxMessage',
      <span key="ws" title={t('policies.hooks.bytesTip', { bytes: fmt.number(h.webSocketMaxMessageBytes) })}>
        {fmt.bytes(h.webSocketMaxMessageBytes)}
      </span>,
    ],
  ];
  return (
    <>
      <ScriptHookFields handler={h.decisionHandler} bodyLimit={h.decisionBodyLimitBytes} set={set} readOnly={readOnly} t={t} apiClient={apiClient} />
      <p className="pol-help" role="note" title={t('policies.hooks.readOnlyTip')}>
        <Badge tone="neutral" title={t('policies.hooks.readOnlyTip')}>
          {t('policies.hooks.readOnly')}
        </Badge>{' '}
        {t('policies.hooks.help')}
      </p>
      {hooksAtDefaults(p) ? (
        <p className="pol-hooks__none" data-testid="hooks-none" title={t('policies.hooks.noneTip')}>
          {t('policies.hooks.none')}
        </p>
      ) : (
        <dl className="pol-hooks" data-testid="hooks-list">
          {rows.map(([name, value]) => (
            <div key={name} className="pol-hooks__row">
              <dt title={t(`policies.hooks.${name}Tip`)}>{t(`policies.hooks.${name}`)}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      )}
      <ResponseModeRulesEditor rules={h.responseModeRules} set={set} readOnly={readOnly} t={t} />
    </>
  );
}
HooksSection.propTypes = { ...sectionPropTypes, apiClient: PropTypes.object };

// Hooks.ResponseModeRules: content type and mode per rule, first match wins, at most MAX_RESPONSE_MODE_RULES.
function ResponseModeRulesEditor({ rules, set, readOnly, t }) {
  const save = (next) => set(['hooks', 'responseModeRules'], next);
  const update = (i, patch) => save(rules.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const modeOptions = RESPONSE_MODES.map((m) => ({ value: m, label: m, tip: t(`policies.hooks.modeTips.${m}`) }));
  const full = rules.length >= MAX_RESPONSE_MODE_RULES;
  return (
    <fieldset className="pol-fieldset" data-testid="response-mode-rules">
      <legend className="form-label" title={t('policies.hooks.responseModeRulesTip')}>
        {t('policies.hooks.responseModeRules')}
      </legend>
      <Help>{t('policies.hooks.responseModeRulesHelp', { max: MAX_RESPONSE_MODE_RULES })}</Help>
      {rules.map((r, i) => (
        <div className="pol-grid" key={i} data-testid={`response-mode-rule-${i}`} title={t('policies.hooks.rule', { n: i + 1 })}>
          <TextField
            label={t('policies.hooks.ruleContentType')}
            tip={t('policies.hooks.ruleContentTypeTip')}
            value={r?.contentType ?? ''}
            mono
            readOnly={readOnly}
            onChange={(v) => update(i, { contentType: v })}
          />
          <SelectField
            label={t('policies.hooks.ruleMode')}
            tip={t('policies.hooks.ruleModeTip')}
            value={r?.mode ?? ''}
            options={RESPONSE_MODES.includes(r?.mode) ? modeOptions : [{ value: r?.mode ?? '', label: String(r?.mode ?? ''), tip: t('policies.hooks.ruleModeTip') }, ...modeOptions]}
            readOnly={readOnly}
            onChange={(v) => update(i, { mode: v })}
          />
          <RowActions
            index={i}
            count={rules.length}
            readOnly={readOnly}
            removeTip={t('policies.hooks.removeRuleTip')}
            onMove={(from, to) => save(moveItem(rules, from, to))}
            onRemove={(idx) => save(rules.filter((_, j) => j !== idx))}
          />
        </div>
      ))}
      {full && <p className="pol-muted">{t('policies.hooks.rulesMax', { max: MAX_RESPONSE_MODE_RULES })}</p>}
      {!readOnly && (
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          title={t('policies.hooks.addRuleTip')}
          disabled={full}
          onClick={() => save([...rules, defaultResponseModeRule()])}
        >
          <Icons.Plus size={14} />
          {t('policies.hooks.addRule')}
        </button>
      )}
    </fieldset>
  );
}
ResponseModeRulesEditor.propTypes = {
  rules: PropTypes.arrayOf(PropTypes.object).isRequired,
  set: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
};
