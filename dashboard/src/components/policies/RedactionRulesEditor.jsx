import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Icons } from '../ui';
import { TextField, NumberField, SelectField, RowActions, FieldHint, moveItem } from './PolicyControls';
import {
  REDACTION_TARGETS,
  REDACTION_NAMED_TARGETS,
  MAX_REDACTION_RULES,
  defaultRedactionRule,
  redactionActionsFor,
} from '../../utils/policies';

// Request history redaction rules (7.4.0), shared by the global settings (RequestHistory.Redaction.Rules) and the
// endpoint History policy (History.Redaction.Rules). Each rule names a target, which header or query parameter when
// the target has names, and an action. Fields a target or action does not use are hidden and cleared on save.
export default function RedactionRulesEditor({ rules, onChange, readOnly = false, idPrefix = 'redaction' }) {
  const { t } = useTranslation();
  const list = Array.isArray(rules) ? rules : [];
  const update = (i, patch) => onChange(list.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const setTarget = (i, target) => {
    const rule = list[i];
    const actions = redactionActionsFor(target);
    update(i, { target, action: actions.includes(rule.action) ? rule.action : actions[0] });
  };

  return (
    <div className="pol-redaction" data-testid={`${idPrefix}-rules`}>
      {list.length === 0 && (
        <p className="pol-muted" title={t('policies.redaction.emptyTip')}>
          {t('policies.redaction.empty')}
        </p>
      )}
      {list.map((r, i) => {
        const named = REDACTION_NAMED_TARGETS.includes(r.target);
        const actions = redactionActionsFor(r.target);
        return (
          <fieldset className="pol-fieldset" key={i} data-testid={`${idPrefix}-rule-${i}`}>
            <legend className="form-label" title={t('policies.redaction.ruleTip', { n: i + 1 })}>
              {t('policies.redaction.rule', { n: i + 1 })}
            </legend>
            <div className="pol-grid">
              <SelectField
                label={t('policies.redaction.target')}
                tip={t('policies.redaction.targetTip')}
                value={r.target}
                readOnly={readOnly}
                options={REDACTION_TARGETS.map((v) => ({
                  value: v,
                  label: t(`policies.redaction.targets.${v}`),
                  tip: t(`policies.redaction.targetTips.${v}`),
                }))}
                onChange={(v) => setTarget(i, v)}
              />
              <SelectField
                label={t('policies.redaction.action')}
                tip={t('policies.redaction.actionTip')}
                value={r.action}
                readOnly={readOnly}
                options={actions.map((v) => ({
                  value: v,
                  label: t(`policies.redaction.actions.${v}`),
                  tip: t(`policies.redaction.actionTips.${v}`),
                }))}
                onChange={(v) => update(i, { action: v })}
              />
              {named && (
                <TextField
                  label={t('policies.redaction.name')}
                  tip={t('policies.redaction.nameTip')}
                  value={r.name ?? ''}
                  mono
                  readOnly={readOnly}
                  placeholder={r.target === 'QueryParameter' ? 'token' : 'X-Session-Id'}
                  onChange={(v) => update(i, { name: v })}
                />
              )}
              {named && (
                <TextField
                  label={t('policies.redaction.namePattern')}
                  tip={t('policies.redaction.namePatternTip')}
                  value={r.namePattern ?? ''}
                  mono
                  readOnly={readOnly}
                  placeholder="^x-internal-"
                  onChange={(v) => update(i, { namePattern: v === '' ? null : v })}
                />
              )}
              {r.action === 'Replace' && (
                <TextField
                  label={t('policies.redaction.pattern')}
                  tip={t('policies.redaction.patternTip')}
                  hint={t('policies.redaction.patternHint')}
                  value={r.pattern ?? ''}
                  mono
                  readOnly={readOnly}
                  onChange={(v) => update(i, { pattern: v === '' ? null : v })}
                />
              )}
              {r.action === 'Replace' && (
                <TextField
                  label={t('policies.redaction.replacement')}
                  tip={t('policies.redaction.replacementTip')}
                  value={r.replacement ?? ''}
                  mono
                  readOnly={readOnly}
                  placeholder="[redacted]"
                  onChange={(v) => update(i, { replacement: v === '' ? null : v })}
                />
              )}
              {r.action === 'Mask' && (
                <NumberField
                  label={t('policies.redaction.ipv4Prefix')}
                  tip={t('policies.redaction.ipv4PrefixTip')}
                  value={r.iPv4PrefixLength}
                  range={[0, 32]}
                  readOnly={readOnly}
                  onChange={(v) => update(i, { iPv4PrefixLength: v })}
                />
              )}
              {r.action === 'Mask' && (
                <NumberField
                  label={t('policies.redaction.ipv6Prefix')}
                  tip={t('policies.redaction.ipv6PrefixTip')}
                  value={r.iPv6PrefixLength}
                  range={[0, 128]}
                  readOnly={readOnly}
                  onChange={(v) => update(i, { iPv6PrefixLength: v })}
                />
              )}
            </div>
            {r.action === 'Hash' && <FieldHint>{t('policies.redaction.hashHint')}</FieldHint>}
            <RowActions
              index={i}
              count={list.length}
              readOnly={readOnly}
              removeTip={t('policies.redaction.removeTip')}
              onMove={(from, to) => onChange(moveItem(list, from, to))}
              onRemove={(idx) => onChange(list.filter((_, j) => j !== idx))}
            />
          </fieldset>
        );
      })}
      {!readOnly && list.length < MAX_REDACTION_RULES && (
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          title={t('policies.redaction.addRuleTip')}
          onClick={() => onChange([...list, defaultRedactionRule()])}
        >
          <Icons.Plus size={14} />
          {t('policies.redaction.addRule')}
        </button>
      )}
    </div>
  );
}

RedactionRulesEditor.propTypes = {
  rules: PropTypes.arrayOf(PropTypes.object),
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  idPrefix: PropTypes.string,
};
