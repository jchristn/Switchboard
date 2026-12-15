import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, Collapsible, Icons, JsonField, MethodBadge } from '../ui';
import { CheckboxField, RowActions, SelectField, StringListEditor, TextField } from './PolicyControls';
import { HTTP_METHODS } from '../../utils/policies';
import { routePatternError } from '../../utils/routePattern';
import { PARAMETER_LOCATIONS, RESPONSE_CODE, SCHEMA_TYPES, documentationRows, withRouteEntry } from '../../utils/openApiDocs';
import './policies.css';

// Editor for an endpoint's OpenAPI documentation (OpenApiDocumentation, 7.4.1): one row per route, one open at a time,
// two columns at most. Members keep the server's PascalCase spelling (see openApiDocs.js).

const DEFAULT_MEDIA_TYPE = 'application/json';
// Examples shown in empty fields and under the schema editor; values of the API, not text to translate.
const SAMPLE = { format: 'uuid', operationId: 'getUser', security: 'bearerAuth', reference: '{ "$ref": "#/components/schemas/Name" }' };

// The value itself when the list does not know it, so a document written by hand keeps it.
const withCurrent = (values, current) => (!current || values.includes(current) ? values : [...values, current]);
const asOptions = (values) => values.map((v) => ({ value: v, label: v }));

// Type and example of a parameter or media type: a simple type with a format, or a full JSON schema.
function SchemaFields({ value, onChange, readOnly, defaultType }) {
  const { t } = useTranslation();
  const full = value.Schema !== null && value.Schema !== undefined;
  const type = value.SchemaType || defaultType;
  return (
    <>
      <div className="pol-grid pol-grid--two">
        <SelectField
          label={t('apiDocs.schemaKind')}
          tip={t('apiDocs.schemaKindTip')}
          value={full ? 'json' : 'simple'}
          readOnly={readOnly}
          onChange={(kind) => onChange({ ...value, Schema: kind === 'json' ? { type } : null })}
          options={[
            { value: 'simple', label: t('apiDocs.schemaSimple') },
            { value: 'json', label: t('apiDocs.schemaJson') },
          ]}
        />
      </div>
      {full ? (
        <JsonField
          label={t('apiDocs.schemaJson')}
          tip={t('apiDocs.schemaJsonTip')}
          hint={<code>{SAMPLE.reference}</code>}
          objectOnly
          rows={10}
          value={value.Schema}
          readOnly={readOnly}
          onChange={(schema) => onChange({ ...value, Schema: schema ?? {} })}
        />
      ) : (
        <div className="pol-grid pol-grid--two">
          <SelectField
            label={t('apiDocs.type')}
            tip={t('apiDocs.typeTip')}
            value={type}
            readOnly={readOnly}
            onChange={(v) => onChange({ ...value, SchemaType: v })}
            options={asOptions(withCurrent(SCHEMA_TYPES, type))}
          />
          <TextField
            label={t('apiDocs.format')}
            tip={t('apiDocs.formatTip')}
            value={value.SchemaFormat}
            placeholder={SAMPLE.format}
            mono
            readOnly={readOnly}
            onChange={(v) => onChange({ ...value, SchemaFormat: v || null })}
          />
        </div>
      )}
      <JsonField
        label={t('apiDocs.example')}
        tip={t('apiDocs.exampleTip')}
        hint={t('apiDocs.exampleHint')}
        rows={4}
        value={value.Example}
        readOnly={readOnly}
        onChange={(v) => onChange({ ...value, Example: v })}
      />
    </>
  );
}

const schemaFieldsProps = {
  value: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
};

SchemaFields.propTypes = { ...schemaFieldsProps, defaultType: PropTypes.string.isRequired };

// A text box and an Add button for a new key (a media type, a response code).
function AddKey({ label, tip, placeholder, initial = '', isValid, onAdd }) {
  const [draft, setDraft] = useState(initial);
  const key = draft.trim();
  const ok = key !== '' && isValid(key);
  const add = () => {
    if (!ok) return;
    onAdd(key);
    setDraft('');
  };
  return (
    <div className="pol-add-row">
      <input
        type="text"
        className="form-input pol-mono"
        aria-label={label}
        title={tip}
        placeholder={placeholder}
        value={draft}
        onChange={(e) => setDraft(e.target.value)}
        onKeyDown={(e) => {
          if (e.key !== 'Enter') return;
          e.preventDefault();
          add();
        }}
      />
      <button type="button" className="btn btn-secondary btn-sm" title={tip} disabled={!ok} onClick={add}>
        <Icons.Plus size={14} />
        {label}
      </button>
    </div>
  );
}

AddKey.propTypes = {
  label: PropTypes.string.isRequired,
  tip: PropTypes.string,
  placeholder: PropTypes.string,
  initial: PropTypes.string,
  isValid: PropTypes.func.isRequired,
  onAdd: PropTypes.func.isRequired,
};

const withoutKey = (map, key) => Object.fromEntries(Object.entries(map).filter(([k]) => k !== key));

// Content by media type, of a request body or a response.
function MediaTypes({ content, onChange, readOnly }) {
  const { t } = useTranslation();
  const map = content || {};
  return (
    <>
      {Object.entries(map).map(([mediaType, value]) => (
        <Collapsible
          key={mediaType}
          className="pol-doc-item"
          title={<code>{mediaType}</code>}
          right={
            <RowActions index={0} count={1} readOnly={readOnly} removeTip={t('apiDocs.removeMediaTypeTip')} onRemove={() => onChange(withoutKey(map, mediaType))} />
          }
        >
          <div className="pol-action">
            <SchemaFields value={value || {}} defaultType="object" readOnly={readOnly} onChange={(v) => onChange({ ...map, [mediaType]: v })} />
          </div>
        </Collapsible>
      ))}
      {!readOnly && (
        <AddKey
          label={t('apiDocs.addMediaType')}
          tip={t('apiDocs.addMediaTypeTip')}
          placeholder={DEFAULT_MEDIA_TYPE}
          initial={Object.keys(map).length === 0 ? DEFAULT_MEDIA_TYPE : ''}
          isValid={(key) => key.includes('/') && !(key in map)}
          onAdd={(key) => onChange({ ...map, [key]: { SchemaType: 'object' } })}
        />
      )}
    </>
  );
}

MediaTypes.propTypes = { content: PropTypes.object, onChange: PropTypes.func.isRequired, readOnly: PropTypes.bool };

function Parameters({ list, onChange, readOnly }) {
  const { t } = useTranslation();
  const replace = (index, value) => onChange(list.map((p, i) => (i === index ? value : p)));
  return (
    <div className="pol-action">
      {list.map((p, index) => {
        const param = p || {};
        const where = param.In || 'query';
        const set = (patch) => replace(index, { ...param, ...patch });
        return (
          <Collapsible
            key={index}
            className="pol-doc-item"
            defaultOpen={!param.Name}
            title={
              <>
                <code>{param.Name || '?'}</code> <span className="pol-muted">{where}</span>
              </>
            }
            right={
              <RowActions
                index={index}
                count={list.length}
                readOnly={readOnly}
                removeTip={t('apiDocs.removeParameterTip')}
                onRemove={() => onChange(list.filter((_, i) => i !== index))}
              />
            }
          >
            <div className="pol-action">
              <div className="pol-grid pol-grid--two">
                <TextField label={t('apiDocs.parameterName')} tip={t('apiDocs.parameterNameTip')} value={param.Name} mono readOnly={readOnly} onChange={(v) => set({ Name: v })} />
                <SelectField
                  label={t('apiDocs.parameterIn')}
                  tip={t('apiDocs.parameterInTip')}
                  value={where}
                  readOnly={readOnly}
                  // OpenAPI requires every path parameter to be marked as required.
                  onChange={(v) => set(v === 'path' ? { In: v, Required: true } : { In: v })}
                  options={asOptions(withCurrent(PARAMETER_LOCATIONS, where))}
                />
                <CheckboxField label={t('apiDocs.required')} tip={t('apiDocs.requiredTip')} checked={param.Required} readOnly={readOnly} onChange={(v) => set({ Required: v })} />
                <CheckboxField label={t('apiDocs.deprecated')} tip={t('apiDocs.deprecatedTip')} checked={param.Deprecated} readOnly={readOnly} onChange={(v) => set({ Deprecated: v })} />
              </div>
              <TextField label={t('apiDocs.description')} tip={t('apiDocs.descriptionTip')} value={param.Description} readOnly={readOnly} onChange={(v) => set({ Description: v || null })} />
              <SchemaFields value={param} defaultType="string" readOnly={readOnly} onChange={(v) => replace(index, v)} />
            </div>
          </Collapsible>
        );
      })}
      {!readOnly && (
        <div>
          <button type="button" className="btn btn-secondary btn-sm" title={t('apiDocs.addParameterTip')} onClick={() => onChange([...list, { Name: '', In: 'query', SchemaType: 'string' }])}>
            <Icons.Plus size={14} />
            {t('apiDocs.addParameter')}
          </button>
        </div>
      )}
    </div>
  );
}

Parameters.propTypes = { list: PropTypes.array.isRequired, onChange: PropTypes.func.isRequired, readOnly: PropTypes.bool };

function RequestBody({ value, onChange, readOnly }) {
  const { t } = useTranslation();
  const set = (patch) => onChange({ ...value, ...patch });
  return (
    <div className="pol-action">
      <CheckboxField
        label={t('apiDocs.hasRequestBody')}
        tip={t('apiDocs.hasRequestBodyTip')}
        checked={!!value}
        readOnly={readOnly}
        onChange={(v) => onChange(v ? { Required: true, Content: { [DEFAULT_MEDIA_TYPE]: { SchemaType: 'object' } } } : null)}
      />
      {value && (
        <>
          <CheckboxField label={t('apiDocs.required')} tip={t('apiDocs.requiredTip')} checked={value.Required} readOnly={readOnly} onChange={(v) => set({ Required: v })} />
          <TextField label={t('apiDocs.description')} tip={t('apiDocs.descriptionTip')} value={value.Description} readOnly={readOnly} onChange={(v) => set({ Description: v || null })} />
          <MediaTypes content={value.Content} readOnly={readOnly} onChange={(v) => set({ Content: v })} />
        </>
      )}
    </div>
  );
}

RequestBody.propTypes = { value: PropTypes.object, onChange: PropTypes.func.isRequired, readOnly: PropTypes.bool };

function Responses({ map, onChange, readOnly }) {
  const { t } = useTranslation();
  return (
    <div className="pol-action">
      {Object.entries(map).map(([code, response]) => {
        const set = (patch) => onChange({ ...map, [code]: { ...(response || {}), ...patch } });
        return (
          <Collapsible
            key={code}
            className="pol-doc-item"
            title={
              <>
                <code>{code}</code> <span className="pol-muted">{response?.Description}</span>
              </>
            }
            right={<RowActions index={0} count={1} readOnly={readOnly} removeTip={t('apiDocs.removeResponseTip')} onRemove={() => onChange(withoutKey(map, code))} />}
          >
            <div className="pol-action">
              <TextField label={t('apiDocs.description')} tip={t('apiDocs.descriptionTip')} value={response?.Description} readOnly={readOnly} onChange={(v) => set({ Description: v || null })} />
              <MediaTypes content={response?.Content} readOnly={readOnly} onChange={(v) => set({ Content: v })} />
            </div>
          </Collapsible>
        );
      })}
      {!readOnly && (
        <AddKey
          label={t('apiDocs.addResponse')}
          tip={t('apiDocs.addResponseTip')}
          placeholder="200"
          isValid={(key) => RESPONSE_CODE.test(key) && !(key in map)}
          onAdd={(key) => onChange({ ...map, [key]: { Content: {} } })}
        />
      )}
    </div>
  );
}

Responses.propTypes = { map: PropTypes.object.isRequired, onChange: PropTypes.func.isRequired, readOnly: PropTypes.bool };

// Everything documented about one route.
function RouteEntry({ entry, onChange, readOnly }) {
  const { t } = useTranslation();
  const set = (patch) => onChange({ ...entry, ...patch });
  const parameters = entry.Parameters || [];
  const responses = entry.Responses || {};
  return (
    <div className="pol-action">
      <div className="pol-grid pol-grid--two">
        <TextField label={t('apiDocs.summary')} tip={t('apiDocs.summaryTip')} value={entry.Summary} readOnly={readOnly} onChange={(v) => set({ Summary: v || null })} />
        <TextField label={t('apiDocs.operationId')} tip={t('apiDocs.operationIdTip')} value={entry.OperationId} placeholder={SAMPLE.operationId} mono readOnly={readOnly} onChange={(v) => set({ OperationId: v || null })} />
      </div>
      <TextField label={t('apiDocs.description')} tip={t('apiDocs.descriptionTip')} value={entry.Description} multiline rows={3} readOnly={readOnly} onChange={(v) => set({ Description: v || null })} />
      <div className="pol-grid pol-grid--two">
        <StringListEditor label={t('apiDocs.tags')} tip={t('apiDocs.tagsTip')} values={entry.Tags} split={false} readOnly={readOnly} onChange={(v) => set({ Tags: v })} />
        <StringListEditor label={t('apiDocs.security')} tip={t('apiDocs.securityTip')} values={entry.Security} placeholder={SAMPLE.security} readOnly={readOnly} onChange={(v) => set({ Security: v })} />
      </div>
      <CheckboxField label={t('apiDocs.deprecated')} tip={t('apiDocs.deprecatedTip')} checked={entry.Deprecated} readOnly={readOnly} onChange={(v) => set({ Deprecated: v })} />
      <Collapsible title={`${t('apiDocs.parameters')} (${parameters.length})`} tooltip={t('apiDocs.parametersTip')}>
        <Parameters list={parameters} readOnly={readOnly} onChange={(v) => set({ Parameters: v })} />
      </Collapsible>
      <Collapsible title={`${t('apiDocs.requestBody')} (${entry.RequestBody ? 1 : 0})`} tooltip={t('apiDocs.hasRequestBodyTip')}>
        <RequestBody value={entry.RequestBody} readOnly={readOnly} onChange={(v) => set({ RequestBody: v })} />
      </Collapsible>
      <Collapsible title={`${t('apiDocs.responses')} (${Object.keys(responses).length})`} tooltip={t('apiDocs.responsesTip')}>
        <Responses map={responses} readOnly={readOnly} onChange={(v) => set({ Responses: v })} />
      </Collapsible>
    </div>
  );
}

RouteEntry.propTypes = { entry: PropTypes.object.isRequired, onChange: PropTypes.func.isRequired, readOnly: PropTypes.bool };

// Method and pattern of a route to document before the route exists (a new endpoint has none yet).
function AddRoute({ labels, onAdd }) {
  const { t } = useTranslation();
  const [method, setMethod] = useState('GET');
  const [pattern, setPattern] = useState('');
  const trimmed = pattern.trim();
  const problem = trimmed ? routePatternError(t, trimmed) : null;
  const ok = trimmed !== '' && !problem && !labels.includes(`${method} ${trimmed}`);
  const add = () => {
    if (!ok) return;
    onAdd(method, trimmed);
    setPattern('');
  };
  return (
    <div>
      <div className="pol-add-row">
        <select className="form-input pol-doc-method" aria-label={t('endpoints.httpMethod')} title={t('endpoints.httpMethod')} value={method} onChange={(e) => setMethod(e.target.value)}>
          {HTTP_METHODS.map((m) => (
            <option key={m} value={m}>
              {m}
            </option>
          ))}
        </select>
        <input
          type="text"
          className="form-input pol-mono"
          aria-label={t('endpoints.urlPattern')}
          title={t('apiDocs.addRouteTip')}
          placeholder="/users/{id}"
          value={pattern}
          onChange={(e) => setPattern(e.target.value)}
          onKeyDown={(e) => {
            if (e.key !== 'Enter') return;
            e.preventDefault();
            add();
          }}
        />
        <button type="button" className="btn btn-secondary btn-sm" title={t('apiDocs.addRouteTip')} disabled={!ok} onClick={add}>
          <Icons.Plus size={14} />
          {t('policies.add')}
        </button>
      </div>
      {problem && <span className="form-hint pol-json-error">{problem}</span>}
    </div>
  );
}

AddRoute.propTypes = { labels: PropTypes.arrayOf(PropTypes.string).isRequired, onAdd: PropTypes.func.isRequired };

/**
 * `routes` are the endpoint's routes: undefined while they load, null when they are not known. `canAdd` offers documenting a method and pattern by
 * hand, for an endpoint that is being created and has no routes yet.
 */
export default function EndpointDocumentationEditor({ value, onChange, routes, canAdd = false, readOnly = false }) {
  const { t } = useTranslation();
  const [openLabel, setOpenLabel] = useState(null);
  const rows = documentationRows(value, routes);
  let status = 'endpoints.routesEmpty';
  if (routes === undefined) status = 'common.loading';
  else if (routes === null) status = 'endpoints.routesLoadErrorTip';
  return (
    <div className="pol-action" data-testid="endpoint-documentation">
      <p className="form-hint pol-action-note">{t(canAdd ? 'apiDocs.introCreate' : 'apiDocs.intro')}</p>
      {rows.length === 0 && !canAdd && <span className="pol-muted">{t(status)}</span>}
      {rows.map(({ label, method, pattern, entry, orphan }) => (
        <Collapsible
          key={label}
          open={openLabel === label}
          onToggle={(open) => setOpenLabel(open ? label : null)}
          title={
            <span className="pol-doc-route">
              <MethodBadge method={method.toUpperCase()} />
              <code>{pattern}</code>
              {entry?.Summary && <span className="pol-muted">{entry.Summary}</span>}
            </span>
          }
          right={
            <span className="pol-doc-route">
              {orphan && (
                <Badge tone="warning" title={t('apiDocs.noRouteTip')}>
                  {t('apiDocs.noRoute')}
                </Badge>
              )}
              {entry && !orphan && (
                <Badge tone="info" title={t('apiDocs.documentedTip')}>
                  {t('apiDocs.documented')}
                </Badge>
              )}
              {entry && (
                <RowActions index={0} count={1} readOnly={readOnly} removeTip={t('apiDocs.removeEntryTip')} onRemove={() => onChange(withRouteEntry(value, method, pattern, null))} />
              )}
            </span>
          }
        >
          <RouteEntry entry={entry || {}} readOnly={readOnly} onChange={(v) => onChange(withRouteEntry(value, method, pattern, v))} />
        </Collapsible>
      ))}
      {canAdd && !readOnly && (
        <AddRoute
          labels={rows.map((r) => r.label)}
          onAdd={(method, pattern) => {
            onChange(withRouteEntry(value, method, pattern, {}));
            setOpenLabel(`${method} ${pattern}`);
          }}
        />
      )}
    </div>
  );
}

EndpointDocumentationEditor.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  routes: PropTypes.arrayOf(PropTypes.object),
  canAdd: PropTypes.bool,
  readOnly: PropTypes.bool,
};
