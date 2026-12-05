import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Collapsible } from '../ui';
import { RANGES, normalizeOriginPolicies, setIn } from '../../utils/policies';
import { TextField, NumberField, KeyValueEditor } from './PolicyControls';
import './policies.css';

// Health check rules and connection settings for an origin. `form` is the whole origin object;
// `setForm` is a React state setter.
export default function OriginPolicyEditor({ form, setForm, readOnly = false }) {
  const { t } = useTranslation();
  const p = normalizeOriginPolicies(form);
  const h = p.healthCheckRules;
  const c = p.connection;
  const set = (path, value) => setForm((prev) => setIn(normalizeOriginPolicies(prev), path, value));

  return (
    <div className="pol-origin">
      <Collapsible title={t('policies.origin.healthRules')} defaultOpen={false}>
        <div className="pol-grid">
          <TextField
            label={t('policies.origin.expectedStatusCodes')}
            value={h.expectedStatusCodes}
            mono
            placeholder="200-299,301"
            hint={t('policies.origin.expectedStatusCodesHint')}
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.expectedStatusCodes', v)}
          />
          <TextField
            label={t('policies.origin.bodyContains')}
            value={h.bodyContains}
            mono
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.bodyContains', v)}
          />
          <TextField
            label={t('policies.origin.hostHeader')}
            value={h.hostHeader}
            mono
            placeholder="internal.example.com"
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.hostHeader', v)}
          />
          <NumberField
            label={t('policies.origin.probePort')}
            value={h.port}
            range={RANGES['healthCheckRules.port']}
            hint={t('policies.origin.probePortHint')}
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.port', v)}
          />
          <NumberField
            label={t('policies.origin.probeTimeoutMs')}
            value={h.timeoutMs}
            range={RANGES['healthCheckRules.timeoutMs']}
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.timeoutMs', v)}
          />
        </div>
        <KeyValueEditor
          label={t('policies.origin.probeHeaders')}
          value={h.headers}
          keyLabel={t('policies.headers.name')}
          valueLabel={t('policies.headers.value')}
          readOnly={readOnly}
          onChange={(v) => set('healthCheckRules.headers', v)}
        />
      </Collapsible>
      <Collapsible title={t('policies.origin.connection')} defaultOpen={false}>
        <div className="pol-grid">
          <NumberField
            label={t('policies.origin.dnsRefreshSeconds')}
            value={c.dnsRefreshSeconds}
            range={RANGES['connection.dnsRefreshSeconds']}
            hint={t('policies.origin.dnsRefreshHint')}
            readOnly={readOnly}
            onChange={(v) => set('connection.dnsRefreshSeconds', v)}
          />
          <NumberField
            label={t('policies.origin.idleConnectionSeconds')}
            value={c.idleConnectionSeconds}
            range={RANGES['connection.idleConnectionSeconds']}
            readOnly={readOnly}
            onChange={(v) => set('connection.idleConnectionSeconds', v)}
          />
          <NumberField
            label={t('policies.origin.maxConnections')}
            value={c.maxConnections}
            range={RANGES['connection.maxConnections']}
            hint={t('policies.origin.maxConnectionsHint')}
            readOnly={readOnly}
            onChange={(v) => set('connection.maxConnections', v)}
          />
        </div>
      </Collapsible>
    </div>
  );
}

OriginPolicyEditor.propTypes = {
  form: PropTypes.object.isRequired,
  setForm: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};
