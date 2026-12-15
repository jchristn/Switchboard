import { useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { NumberField, SelectField } from './PolicyControls';
import { RANGES } from '../../utils/policies';

// The script of an endpoint (7.5.0). A script is a decision handler that the server registers under the script's name, so
// choosing one sets hooks.decisionHandler. A handler that is not a script (an embedding application's) stays selectable.
// Hidden while the list loads and with a server that has no GET /scripts.
export default function ScriptHookFields({ handler, bodyLimit, set, readOnly, t, apiClient }) {
  const [scripts, setScripts] = useState(null);

  useEffect(() => {
    let current = true;
    if (typeof apiClient?.getScripts !== 'function') return undefined;
    apiClient
      .getScripts()
      .then((status) => {
        if (current) setScripts(Array.isArray(status?.scripts) ? status.scripts : []);
      })
      .catch(() => {
        if (current) setScripts(null);
      });
    return () => {
      current = false;
    };
  }, [apiClient]);

  if (!scripts) return null;

  const selected = scripts.find((s) => s.name === handler);
  const options = [{ value: '', label: t('policies.hooks.scriptNone'), tip: t('policies.hooks.scriptNoneTip') }];
  if (handler && !selected) {
    options.push({ value: handler, label: t('policies.hooks.scriptOther', { name: handler }), tip: t('policies.hooks.scriptOtherTip') });
  }
  scripts.forEach((s) => options.push({ value: s.name, label: `${s.name} (${s.language})`, tip: s.file }));

  return (
    <fieldset className="pol-fieldset" data-testid="script-fields">
      <legend className="form-label" title={t('policies.hooks.scriptTip')}>
        {t('policies.hooks.script')}
      </legend>
      <div className="pol-grid">
        <SelectField
          label={t('policies.hooks.scriptName')}
          tip={t('policies.hooks.scriptTip')}
          value={handler ?? ''}
          options={options}
          readOnly={readOnly}
          hint={scripts.length === 0 ? t('scripts.emptyHint') : undefined}
          onChange={(v) => set(['hooks', 'decisionHandler'], v || null)}
        />
        {selected && (
          <NumberField
            label={t('policies.hooks.scriptBodyLimit')}
            tip={t('policies.hooks.scriptBodyLimitTip')}
            value={bodyLimit}
            range={RANGES['hooks.decisionBodyLimitBytes']}
            readOnly={readOnly}
            onChange={(v) => set(['hooks', 'decisionBodyLimitBytes'], v)}
          />
        )}
      </div>
    </fieldset>
  );
}

ScriptHookFields.propTypes = {
  handler: PropTypes.string,
  bodyLimit: PropTypes.number,
  set: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
  apiClient: PropTypes.object,
};
