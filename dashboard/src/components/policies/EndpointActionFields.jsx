import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { TextField, NumberField, SelectField, CheckboxField, KeyValueEditor } from './PolicyControls';
import {
  ENDPOINT_ACTIONS,
  REDIRECT_STATUS_CODES,
  DEFAULT_STATIC_CONTENT_TYPE,
  MAX_STATIC_BODY_LENGTH,
  MAX_STATIC_HEADERS,
  defaultStaticResponse,
  defaultRedirectResponse,
} from '../../utils/policies';
import './policies.css';

// Editors for the 7.4.0 endpoint actions: the endpoint's Action, a static response (Respond), and a redirect
// (Redirect). The static response and redirect editors are shared with response rules. Two columns at most.

/** Picker for the endpoint's Action (Proxy, Respond, Redirect). */
export function EndpointActionSelect({ value, onChange, readOnly = false }) {
  const { t } = useTranslation();
  const action = ENDPOINT_ACTIONS.includes(value) ? value : 'Proxy';
  return (
    <SelectField
      label={t('policies.action.label')}
      tip={`${t('policies.action.tip')}\n\n${t(`policies.action.tips.${action}`)}`}
      value={action}
      readOnly={readOnly}
      onChange={onChange}
      options={ENDPOINT_ACTIONS.map((a) => ({ value: a, label: t(`policies.action.options.${a}`), tip: t(`policies.action.tips.${a}`) }))}
    />
  );
}

EndpointActionSelect.propTypes = {
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

/** Static response editor: status (200-599), content type, body (a template), and headers (name to value template). */
export function StaticResponseFields({ value, onChange, readOnly = false, testId }) {
  const { t } = useTranslation();
  const r = { ...defaultStaticResponse(), ...(value || {}) };
  const set = (patch) => onChange({ ...r, ...patch });
  const headerCount = Object.keys(r.headers || {}).length;
  return (
    <div className="pol-action" data-testid={testId}>
      <div className="pol-grid pol-grid--two">
        <NumberField
          label={t('policies.action.statusCode')}
          tip={t('policies.action.statusCodeTip')}
          value={r.statusCode}
          range={[200, 599]}
          readOnly={readOnly}
          onChange={(v) => set({ statusCode: v })}
        />
        <TextField
          label={t('policies.action.contentType')}
          tip={t('policies.action.contentTypeTip')}
          value={r.contentType}
          placeholder={DEFAULT_STATIC_CONTENT_TYPE}
          mono
          readOnly={readOnly}
          onChange={(v) => set({ contentType: v })}
        />
      </div>
      <TextField
        label={t('policies.action.body')}
        tip={t('policies.action.bodyTip')}
        hint={t('policies.action.bodyHint', { max: MAX_STATIC_BODY_LENGTH })}
        value={r.body}
        multiline
        rows={6}
        mono
        readOnly={readOnly}
        onChange={(v) => set({ body: v })}
      />
      <KeyValueEditor
        label={t('policies.action.headers')}
        tip={t('policies.action.headersTip')}
        hint={t('policies.action.headersHint', { number: headerCount, max: MAX_STATIC_HEADERS })}
        keyLabel={t('policies.headers.name')}
        valueLabel={t('policies.headers.value')}
        keyPlaceholder="Cache-Control"
        valuePlaceholder="max-age=3600"
        value={r.headers}
        readOnly={readOnly}
        onChange={(v) => set({ headers: v })}
      />
    </div>
  );
}

StaticResponseFields.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  testId: PropTypes.string,
};

/** Redirect editor: status (301, 302, 303, 307, 308), Location (a template), and whether the query string is kept. */
export function RedirectFields({ value, onChange, readOnly = false, testId }) {
  const { t } = useTranslation();
  const r = { ...defaultRedirectResponse(), ...(value || {}) };
  const set = (patch) => onChange({ ...r, ...patch });
  const status = String(r.statusCode);
  const options = REDIRECT_STATUS_CODES.map((code) => ({
    value: String(code),
    label: t(`policies.action.redirectStatuses.${code}`),
    tip: t(`policies.action.redirectStatusTips.${code}`),
  }));
  if (!REDIRECT_STATUS_CODES.includes(Number(r.statusCode))) options.push({ value: status, label: status, tip: t('policies.action.redirectStatusUnknownTip') });
  return (
    <div className="pol-action" data-testid={testId}>
      <div className="pol-grid pol-grid--two">
        <SelectField
          label={t('policies.action.statusCode')}
          tip={t('policies.action.redirectStatusTip')}
          value={status}
          options={options}
          readOnly={readOnly}
          onChange={(v) => set({ statusCode: Number(v) })}
        />
        <TextField
          label={t('policies.action.location')}
          tip={t('policies.action.locationTip')}
          hint={t('policies.action.locationHint')}
          value={r.location}
          placeholder="https://example.com/docs/{rest}"
          mono
          readOnly={readOnly}
          onChange={(v) => set({ location: v })}
        />
      </div>
      <CheckboxField
        label={t('policies.action.preserveQuery')}
        tip={t('policies.action.preserveQueryTip')}
        checked={r.preserveQuery === true}
        readOnly={readOnly}
        onChange={(v) => set({ preserveQuery: v })}
      />
    </div>
  );
}

RedirectFields.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  testId: PropTypes.string,
};
