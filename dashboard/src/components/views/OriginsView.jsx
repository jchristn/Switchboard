import { useState, useEffect, useCallback, useRef } from 'react';
import { flushSync } from 'react-dom';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  Modal,
  ConfirmModal,
  JsonViewerModal,
  HealthBadge,
  HealthHistogram,
  HealthDetailModal,
  Badge,
  CopyableId,
  TableSearch,
  EntityLookup,
  Icons,
  Segmented,
} from '../ui';
import EntityAnalytics from '../analytics/panels/EntityAnalytics';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { MAX_RESULTS_CEILING, cappedListTotal } from '../../utils/enumeration';
import { clearLookupCache, originLookup } from '../../utils/lookups';
import { createdColumn } from './columns';
import { normalizeOriginPolicies, buildOriginPayload, validateOriginPolicies, setIn, RANGES } from '../../utils/policies';
import OriginPolicyEditor from '../policies/OriginPolicyEditor';
import { ValidationList } from '../policies/PolicyControls';
import {
  TextField,
  NumberField,
  CheckField,
  withItemTips,
  checkIntField,
  isSettingsFileResource,
  ConfigFilePill,
} from './ResourceFormFields';

const INT_MAX = 2147483647;

// Placeholder shown for a value that is not set.
const NO_VALUE = '\u2014';

const HEALTH_METHODS = ['HEAD', 'GET', 'OPTIONS', 'POST', 'PUT', 'PATCH', 'DELETE', 'TRACE'];

// Origin types (OriginTypeEnum on the server). HTTP endpoints take only Http origins.
export const ORIGIN_TYPES = ['Http', 'Tcp'];

// Origin label limits, mirroring OriginValidator on the server: at most 4 labels, keys
// ^[a-z][a-z0-9_]{0,31}$ that do not shadow a built-in metric attribute, values up to 64 characters.
export const MAX_ORIGIN_LABELS = 4;
const LABEL_KEY_PATTERN = /^[a-z][a-z0-9_]{0,31}$/;
const MAX_LABEL_VALUE_LENGTH = 64;
const RESERVED_LABEL_KEYS = [
  'code', 'direction', 'encoding', 'endpoint', 'instance', 'job', 'key_source', 'le', 'listener', 'method',
  'origin', 'phase', 'policy', 'protocol', 'quantile', 'reason', 'result', 'scheme', 'service_name', 'stage',
  'status', 'tcp_endpoint', 'version',
];

// Labels are edited as an ordered list of { key, value } rows and sent as an object.
function labelsToRows(labels) {
  if (!labels || typeof labels !== 'object' || Array.isArray(labels)) return [];
  return Object.keys(labels).map((key) => ({ key, value: labels[key] == null ? '' : String(labels[key]) }));
}

function rowsToLabels(rows) {
  const out = {};
  (rows || []).forEach((r) => {
    const key = String(r.key || '').trim();
    if (key) out[key] = String(r.value ?? '');
  });
  return out;
}

// Defaults mirror OriginServerConfig on the server (port 80 instead of the server's 8000, since an
// origin added here is usually a plain web server).
const EMPTY_FORM = {
  identifier: '',
  name: '',
  hostname: '',
  port: 80,
  ssl: false,
  type: 'Http',
  healthFrom: '',
  labels: [],
  healthCheckUrl: '/',
  healthCheckMethod: 'GET',
  healthCheckIntervalMs: 10000,
  unhealthyThreshold: 2,
  healthyThreshold: 2,
  maxParallelRequests: 10,
  rateLimitRequestsThreshold: 30,
  slowStartMs: 0,
  maxFailures: 5,
  ejectionDurationMs: 30000,
  maxEjectionDurationMs: 300000,
  ejectionBackoffWindowMs: 60000,
  logRequest: false,
  logResponse: false,
  logRequestBody: false,
  logResponseBody: false,
  captureRequestHeaders: true,
  captureResponseHeaders: true,
  captureRequestBody: false,
  captureResponseBody: false,
  maxCaptureRequestBodySize: 65536,
  maxCaptureResponseBodySize: 65536,
};

// Smallest HealthCheckIntervalMs the server accepts (OriginServer.MinHealthCheckIntervalMs; 1000 before 7.2.0).
export const MIN_HEALTH_CHECK_INTERVAL_MS = 250;

// General numeric fields with the ranges the server accepts: [field, min, max, label key].
const ORIGIN_NUMBER_FIELDS = [
  ['port', 1, 65535, 'origins.port'],
  ['healthCheckIntervalMs', MIN_HEALTH_CHECK_INTERVAL_MS, INT_MAX, 'origins.healthCheckInterval'],
  ['unhealthyThreshold', 1, INT_MAX, 'origins.unhealthyThreshold'],
  ['healthyThreshold', 1, INT_MAX, 'origins.healthyThreshold'],
  ['maxParallelRequests', 1, INT_MAX, 'origins.maxParallel'],
  ['rateLimitRequestsThreshold', 1, INT_MAX, 'origins.rateLimit'],
  ['slowStartMs', 0, 600000, 'origins.slowStart'],
  ['maxFailures', 0, 1000, 'origins.maxFailures'],
  ['ejectionDurationMs', 1000, 3600000, 'origins.ejectionDuration'],
  ['maxEjectionDurationMs', 1000, 3600000, 'origins.maxEjectionDuration'],
  ['ejectionBackoffWindowMs', 0, 3600000, 'origins.ejectionBackoffWindow'],
  ['maxCaptureRequestBodySize', 0, INT_MAX, 'origins.maxCaptureRequestBodySize'],
  ['maxCaptureResponseBodySize', 0, INT_MAX, 'origins.maxCaptureResponseBodySize'],
];

// General numeric fields only HTTP origins use. A Tcp origin relays raw TCP (TcpProxyService), picks origins without
// weights or slow start (TcpOriginSelector), and is never rate limited, logged, or captured per request; the server
// accepts and ignores these on a Tcp origin, so the form hides them and keeps their values unchanged.
const HTTP_ONLY_NUMBER_FIELDS = ['rateLimitRequestsThreshold', 'slowStartMs', 'maxCaptureRequestBodySize', 'maxCaptureResponseBodySize'];

export const isTcpOrigin = (o) => o?.type === 'Tcp';

const inRange = (value, min, max) => {
  const n = Number(value);
  return String(value ?? '').trim() !== '' && Number.isInteger(n) && n >= min && n <= max;
};

// Change the form's type. Switching to Tcp resets what the server would reject on an origin whose HTTP settings
// are hidden: Ssl goes off (the relay passes TLS through end to end; with Ssl on, the server still validates the
// hidden TLS files), an Http3 protocol goes back to Http11 (Http3 requires Ssl), and hidden HTTP values that are
// out of range return to their defaults. Everything else the server ignores on a Tcp origin is kept. Returns
// { form, reset }, where reset is true when a value the user had set was changed.
export function applyOriginType(form, type) {
  const next = { ...form, type };
  if (type !== 'Tcp') return { form: next, reset: false };
  let reset = false;
  if (next.ssl) {
    next.ssl = false;
    reset = true;
  }
  if (next.connection?.protocol === 'Http3') {
    next.connection = { ...next.connection, protocol: 'Http11' };
    reset = true;
  }
  ORIGIN_NUMBER_FIELDS.forEach(([key, min, max]) => {
    if (HTTP_ONLY_NUMBER_FIELDS.includes(key) && !inRange(next[key], min, max)) next[key] = EMPTY_FORM[key];
  });
  if (!String(next.healthCheckUrl || '').startsWith('/')) next.healthCheckUrl = EMPTY_FORM.healthCheckUrl;
  return { form: next, reset };
}

const boolOr = (value, fallback) => (typeof value === 'boolean' ? value : fallback);

// Normalize an origin record into the editable form shape. The whole record is kept (policies and
// any fields this dashboard does not edit) so a save round-trips everything.
export function originToForm(row) {
  const d = EMPTY_FORM;
  if (!row) return normalizeOriginPolicies({ ...d });
  return {
    ...normalizeOriginPolicies(row),
    identifier: row.identifier || '',
    name: row.name || '',
    hostname: row.hostname || '',
    port: row.port ?? d.port,
    ssl: boolOr(row.ssl, d.ssl),
    type: ORIGIN_TYPES.includes(row.type) ? row.type : d.type,
    healthFrom: row.healthFrom || '',
    labels: labelsToRows(row.labels),
    healthCheckUrl: row.healthCheckUrl || d.healthCheckUrl,
    healthCheckMethod: String(row.healthCheckMethod || d.healthCheckMethod).toUpperCase(),
    healthCheckIntervalMs: row.healthCheckIntervalMs ?? d.healthCheckIntervalMs,
    unhealthyThreshold: row.unhealthyThreshold ?? d.unhealthyThreshold,
    healthyThreshold: row.healthyThreshold ?? d.healthyThreshold,
    maxParallelRequests: row.maxParallelRequests ?? d.maxParallelRequests,
    rateLimitRequestsThreshold: row.rateLimitRequestsThreshold ?? d.rateLimitRequestsThreshold,
    slowStartMs: row.slowStartMs ?? d.slowStartMs,
    maxFailures: row.maxFailures ?? d.maxFailures,
    ejectionDurationMs: row.ejectionDurationMs ?? d.ejectionDurationMs,
    maxEjectionDurationMs: row.maxEjectionDurationMs ?? d.maxEjectionDurationMs,
    ejectionBackoffWindowMs: row.ejectionBackoffWindowMs ?? d.ejectionBackoffWindowMs,
    logRequest: boolOr(row.logRequest, d.logRequest),
    logResponse: boolOr(row.logResponse, d.logResponse),
    logRequestBody: boolOr(row.logRequestBody, d.logRequestBody),
    logResponseBody: boolOr(row.logResponseBody, d.logResponseBody),
    captureRequestHeaders: boolOr(row.captureRequestHeaders, d.captureRequestHeaders),
    captureResponseHeaders: boolOr(row.captureResponseHeaders, d.captureResponseHeaders),
    captureRequestBody: boolOr(row.captureRequestBody, d.captureRequestBody),
    captureResponseBody: boolOr(row.captureResponseBody, d.captureResponseBody),
    maxCaptureRequestBodySize: row.maxCaptureRequestBodySize ?? d.maxCaptureRequestBodySize,
    maxCaptureResponseBodySize: row.maxCaptureResponseBodySize ?? d.maxCaptureResponseBodySize,
  };
}

// Validate the general (non-policy) origin fields. Returns a list of translated messages.
export function validateOriginGeneral(form, t) {
  const errors = [];
  if (!String(form.identifier || '').trim()) errors.push(t('policies.v.required', { field: t('origins.identifier') }));
  const host = String(form.hostname || '').trim();
  if (!host) errors.push(t('policies.v.required', { field: t('origins.hostname') }));
  else if (/[\s/]/.test(host) || host.includes('://')) errors.push(t('origins.v.hostname', { value: host }));
  if (!String(form.healthCheckUrl || '').startsWith('/')) errors.push(t('origins.v.healthCheckUrl'));
  const healthFrom = String(form.healthFrom || '').trim();
  if (healthFrom && healthFrom === String(form.identifier || '').trim()) errors.push(t('origins.vHealthFromSelf'));
  const labelRows = (form.labels || []).filter((r) => String(r.key || '').trim() || String(r.value || ''));
  if (labelRows.length > MAX_ORIGIN_LABELS) errors.push(t('origins.vLabelsMax', { max: MAX_ORIGIN_LABELS }));
  const seen = new Set();
  labelRows.forEach((r) => {
    const key = String(r.key || '').trim();
    if (!LABEL_KEY_PATTERN.test(key)) errors.push(t('origins.vLabelKey', { key }));
    else if (RESERVED_LABEL_KEYS.includes(key)) errors.push(t('origins.vLabelKeyReserved', { key }));
    else if (seen.has(key)) errors.push(t('origins.vLabelKeyDuplicate', { key }));
    seen.add(key);
    if (String(r.value ?? '').length > MAX_LABEL_VALUE_LENGTH) errors.push(t('origins.vLabelValue', { key, max: MAX_LABEL_VALUE_LENGTH }));
  });
  ORIGIN_NUMBER_FIELDS.forEach(([key, min, max, labelKey]) => checkIntField(errors, t, form[key], t(labelKey), min, max));
  return errors;
}

// The server's HealthCheckTimeoutExceedsInterval warning, checked in the form: the probe timeout is greater than the
// interval, so a check that runs to the timeout delays the next one. Returns { timeoutMs, intervalMs } or null.
export function healthTimeoutExceedsInterval(form) {
  const intervalMs = Number(form?.healthCheckIntervalMs);
  const timeoutMs = Number(normalizeOriginPolicies(form || {}).healthCheckRules?.timeoutMs);
  if (!Number.isFinite(intervalMs) || !Number.isFinite(timeoutMs) || String(form?.healthCheckIntervalMs ?? '').trim() === '') return null;
  return timeoutMs > intervalMs ? { timeoutMs, intervalMs } : null;
}

// Save payload: whole record via the policy builder, with general numbers coerced to numbers.
export function buildOriginSavePayload(form) {
  const p = buildOriginPayload(form);
  ORIGIN_NUMBER_FIELDS.forEach(([key]) => {
    p[key] = Number(p[key]);
  });
  p.hostname = String(p.hostname ?? '').trim();
  p.name = String(p.name ?? '').trim() || null;
  p.type = ORIGIN_TYPES.includes(p.type) ? p.type : 'Http';
  p.healthFrom = String(p.healthFrom ?? '').trim() || null;
  p.labels = rowsToLabels(form.labels);
  return p;
}

function DetailItem({ label, children, full = false, mono = false, title }) {
  return (
    <div className={`rv-detail-item ${full ? 'rv-detail-item--full' : ''}`.trim()}>
      <span className="rv-detail-label" title={title}>{label}</span>
      <span className={`rv-detail-value ${mono ? 'rv-detail-value--mono' : ''}`.trim()}>
        {children}
      </span>
    </div>
  );
}

DetailItem.propTypes = {
  label: PropTypes.node,
  children: PropTypes.node,
  full: PropTypes.bool,
  mono: PropTypes.bool,
  title: PropTypes.string,
};

// Drain options (7.2.0, POST /origins/{id}/drain body). An empty deadline keeps each endpoint's own drain timeouts.
const DRAIN_DEADLINE_MAX = 3600000;
const DRAIN_OPTION_DEFAULTS = { deadlineMs: '', closeWebSockets: false, webSocketCloseCode: 1001 };

// Close codes a server may send: 1000 to 1003, 1007 to 1011, and 3000 to 4999.
function isSendableCloseCode(code) {
  return Number.isInteger(code) && ((code >= 1000 && code <= 1003) || (code >= 1007 && code <= 1011) || (code >= 3000 && code <= 4999));
}

function drainOptionErrors(t, options) {
  const errors = [];
  if (options.deadlineMs !== '' && options.deadlineMs != null) {
    const n = Number(options.deadlineMs);
    if (!Number.isInteger(n) || n < 0 || n > DRAIN_DEADLINE_MAX)
      errors.push(t('policies.v.range', { field: t('origins.drainDeadlineMs'), min: 0, max: DRAIN_DEADLINE_MAX }));
  }
  if (options.closeWebSockets) {
    const code = options.webSocketCloseCode === '' ? NaN : Number(options.webSocketCloseCode);
    if (!isSendableCloseCode(code)) errors.push(t('origins.drainCloseCodeInvalid'));
  }
  return errors;
}

// The request body, or null when nothing was set (the 7.1.0 request without a body).
function drainOptionsPayload(options) {
  const hasDeadline = options.deadlineMs !== '' && options.deadlineMs != null;
  if (!hasDeadline && !options.closeWebSockets) return null;
  return {
    deadlineMs: hasDeadline ? Number(options.deadlineMs) : null,
    closeWebSockets: !!options.closeWebSockets,
    webSocketCloseCode: options.closeWebSockets ? Number(options.webSocketCloseCode) : 1001,
  };
}

// Sections of the origin create/edit form, in order. A Tcp origin has no TLS, logging, or capture settings.
function originFormSections(tcp, t) {
  return [
    { id: 'general', label: t('policies.general') },
    { id: 'health', label: t('origins.sectionHealth') },
    { id: 'resilience', label: tcp ? t('origins.sectionResilienceTcp') : t('origins.sectionResilience') },
    { id: 'connection', label: tcp ? t('policies.origin.connectionTcp') : t('policies.origin.connection') },
    ...(tcp ? [] : [{ id: 'tls', label: t('policies.origin.tls') }]),
    { id: 'labels', label: t('origins.sectionLabels') },
    ...(tcp ? [] : [{ id: 'logging', label: t('origins.sectionLogging') }]),
  ];
}

export default function OriginsView() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();

  const table = useServerTable({
    tableKey: 'origins',
    errorMessage: t('origins.loadError'),
    fetchPage: (query) => apiClient.enumerateOrigins(query),
  });
  const rows = table.rows;
  const load = useCallback(() => {
    clearLookupCache(apiClient);
    table.reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [apiClient, table.reload]);

  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState(null);
  const [form, setForm] = useState(() => originToForm(null));
  // The create/edit form shows one section at a time (ORIGIN_FORM_SECTIONS); a new form opens on the first.
  const [formSection, setFormSection] = useState('general');
  const [saving, setSaving] = useState(false);
  const [formErrors, setFormErrors] = useState([]);
  const [formServerError, setFormServerError] = useState(null);
  // True after switching the form to Tcp changed a value the server would reject (see applyOriginType).
  const [typeReset, setTypeReset] = useState(false);

  const [viewRow, setViewRow] = useState(null);
  // The view modal's tab: the details, or the Analytics tab (AN-13, AN-26); every opened row starts on details.
  const [viewTab, setViewTab] = useState('details');
  useEffect(() => setViewTab('details'), [viewRow?.guid]);
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);
  // Drain or undrain confirmation: { row, drain: boolean }.
  const [drainAction, setDrainAction] = useState(null);
  const [drainBusy, setDrainBusy] = useState(false);
  // Optional drain options (7.2.0); every drain dialog starts from the defaults, which send no body.
  const [drainOptions, setDrainOptions] = useState(DRAIN_OPTION_DEFAULTS);
  useEffect(() => setDrainOptions(DRAIN_OPTION_DEFAULTS), [drainAction]);
  const drainErrors = drainAction?.drain ? drainOptionErrors(t, drainOptions) : [];

  // Live per-origin health keyed by GUID, refreshed on an interval separate from the config load.
  const [health, setHealth] = useState({});
  const [healthDetail, setHealthDetail] = useState(null);

  // Health for the visible page: one bounded health page (the server ceiling, 1000 origins) covers most
  // installations in a single request; any visible origin it did not include is fetched by GUID, so the
  // number of requests is bounded by the page size and never walks the whole collection.
  const visibleGuids = useRef([]);
  visibleGuids.current = rows.map((r) => r.guid);
  const visibleKey = visibleGuids.current.join(',');

  const loadHealth = useCallback(async () => {
    try {
      const data = await apiClient.enumerateOriginsHealth({ maxResults: MAX_RESULTS_CEILING });
      const map = {};
      (data?.objects || []).forEach((h) => {
        if (h && h.guid) map[h.guid] = h;
      });
      const missing = visibleGuids.current.filter((g) => g && !map[g]);
      const extra = await Promise.allSettled(missing.map((g) => apiClient.getOriginHealth(g)));
      extra.forEach((r) => {
        if (r.status === 'fulfilled' && r.value?.guid) map[r.value.guid] = r.value;
      });
      setHealth(map);
    } catch {
      // Health is best-effort telemetry; leave the last known map in place on a transient failure.
    }
    // visibleKey re-runs the poll when a new page shows origins the last poll did not cover.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [apiClient, visibleKey]);

  // Poll health every 15s, matching the sibling dashboards.
  useEffect(() => {
    loadHealth();
    const id = setInterval(loadHealth, 15000);
    return () => clearInterval(id);
  }, [loadHealth]);

  // Keep the open detail modal's data fresh as health polls in.
  useEffect(() => {
    if (healthDetail && health[healthDetail.guid]) setHealthDetail(health[healthDetail.guid]);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [health]);

  const openCreate = () => {
    setEditing(null);
    setForm(originToForm(null));
    setFormErrors([]);
    setFormServerError(null);
    setTypeReset(false);
    setFormSection('general');
    setFormOpen(true);
  };

  // Duplicate: the create form filled from an existing origin, without its identity (GUID, identifier,
  // creation time), so the user names the copy and saves a new record.
  const openDuplicate = (row) => {
    const { guid: _guid, id: _id, createdUtc: _created, ...rest } = row;
    setEditing(null);
    setFormErrors([]);
    setFormServerError(null);
    setTypeReset(false);
    setForm({ ...originToForm(rest), identifier: '' });
    setFormSection('general');
    setFormOpen(true);
  };

  const openEdit = (row) => {
    setEditing(row);
    setFormErrors([]);
    setFormServerError(null);
    setTypeReset(false);
    // Keep the whole record (policies and any fields not edited here) so a save round-trips it.
    setForm(originToForm(row));
    setFormSection('general');
    setFormOpen(true);
  };

  const setField = (key, value) => setForm((prev) => ({ ...prev, [key]: value }));
  const setPolicy = (path, value) => setForm((prev) => setIn(normalizeOriginPolicies(prev), path, value));
  const changeType = (type) => {
    const result = applyOriginType(form, type);
    setForm(result.form);
    setTypeReset(type === 'Tcp' && (result.reset || typeReset));
  };
  const tcp = isTcpOrigin(form);
  const healthTimeoutWarning = healthTimeoutExceedsInterval(form);

  // "Health from" picks an existing origin. The origin being edited and origins that follow another
  // origin themselves (one level only, as the server requires) are left out of the choices.
  const origins = originLookup(apiClient);
  const healthFromCandidates = async (query) => {
    const result = await origins.fetchPage(query);
    const self = String(form.identifier || '').trim();
    const objects = (result?.objects || []).filter(
      (o) => o.identifier !== self && (!editing || o.guid !== editing.guid) && !o.healthFrom
    );
    const removed = (result?.objects || []).length - objects.length;
    return { ...result, objects, totalRecords: Math.max(objects.length, (result?.totalRecords ?? 0) - removed) };
  };

  const setLabel = (index, part, value) =>
    setForm((prev) => ({
      ...prev,
      labels: (prev.labels || []).map((r, i) => (i === index ? { ...r, [part]: value } : r)),
    }));
  const addLabel = () =>
    setForm((prev) => ({ ...prev, labels: [...(prev.labels || []), { key: '', value: '' }] }));
  const removeLabel = (index) =>
    setForm((prev) => ({ ...prev, labels: (prev.labels || []).filter((_, i) => i !== index) }));

  const submit = async (e) => {
    e.preventDefault();
    const problems = [...validateOriginGeneral(form, t), ...validateOriginPolicies(form, t)];
    setFormErrors(problems);
    setFormServerError(null);
    if (problems.length > 0) return;
    setSaving(true);
    try {
      const payload = buildOriginSavePayload(form);
      if (editing) {
        await apiClient.updateOrigin(editing.guid, payload);
        showSuccess(t('origins.updated'));
      } else {
        await apiClient.createOrigin(payload);
        showSuccess(t('origins.created'));
      }
      setFormOpen(false);
      load();
    } catch (err) {
      setFormServerError(err.message || t('origins.saveError'));
      showError(`${t('origins.saveError')}: ${err.message}`);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteOrigin(deleteRow.guid);
      showSuccess(t('origins.deleted'));
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('origins.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const confirmDrain = async () => {
    if (!drainAction) return;
    const { row, drain } = drainAction;
    setDrainBusy(true);
    try {
      if (drain) {
        const options = drainOptionsPayload(drainOptions);
        if (options) await apiClient.drainOrigin(row.guid, options);
        else await apiClient.drainOrigin(row.guid);
      } else {
        await apiClient.undrainOrigin(row.guid);
      }
      showSuccess(drain ? t('origins.drained') : t('origins.undrained'));
      setDrainAction(null);
      loadHealth();
    } catch (err) {
      showError(`${t('origins.drainError')}: ${err.message}`);
    } finally {
      setDrainBusy(false);
    }
  };

  // Health cell: live badge + recent probe histogram when telemetry is available, else the record's flag.
  const healthTip = (h, fallbackHealthy) => {
    if (!h) {
      return fallbackHealthy == null ? t('origins.healthUnknownTip') : fallbackHealthy ? t('origins.healthyTip') : t('origins.unhealthyTip');
    }
    return `${h.isHealthy ? t('origins.healthyTip') : t('origins.unhealthyTip')}\n${t('origins.healthHistogramTip')}`;
  };

  // One line per DNS instance for the instances tooltip.
  const instanceLine = (i) => {
    const state = i.draining ? t('origins.draining') : i.isHealthy ? t('status.healthy') : t('status.unhealthy');
    const srv = i.srvTarget ? ` (${t('origins.instanceSrv', { target: i.srvTarget, priority: i.srvPriority ?? 0, weight: i.srvWeight ?? 0 })})` : '';
    return `${i.identifier}: ${state}${srv}`;
  };

  const renderHealth = (r, width) => {
    const h = health[r.guid];
    if (!h) {
      return r.healthy == null ? (
        <Badge tone="neutral" className="rv-health-cell-unknown" title={healthTip(null, null)}>
          {t('common.unknown')}
        </Badge>
      ) : (
        <HealthBadge healthy={r.healthy} title={healthTip(null, r.healthy)} />
      );
    }
    const openDetail = (e) => {
      e.stopPropagation();
      setHealthDetail(h);
    };
    return (
      <span
        className="sb-health-cell"
        role="button"
        tabIndex={0}
        aria-label={t('health.details')}
        title={healthTip(h)}
        onClick={openDetail}
        onKeyDown={(e) => {
          if (e.key === 'Enter' || e.key === ' ') openDetail(e);
        }}
      >
        <HealthBadge healthy={!!h.isHealthy} />
        <HealthHistogram history={h.history || []} slots={10} width={width} height={18} />
        {h.healthFrom && (
          <span className="rv-health-from" title={t('origins.healthFromCellTip', { id: h.healthFrom })}>
            {t('origins.healthFromNote', { id: h.healthFrom })}
          </span>
        )}
        {h.draining && (
          <Badge tone="warning" title={t('origins.drainingTip')}>
            {t('origins.draining')}
          </Badge>
        )}
        {Array.isArray(h.instances) && (
          <span className="rv-health-from" title={h.instances.map((i) => instanceLine(i)).join('\n') || t('origins.instancesNoneTip')}>
            {t('origins.instancesNote', { count: cappedListTotal(h.instances, h.instanceCount) })}
          </span>
        )}
      </span>
    );
  };

  // Open TCP connections relayed to a Tcp origin on this instance (TcpConnections from /origins/health).
  const renderTcpConnections = (r) => {
    if (r.type !== 'Tcp') return <span title={t('origins.tcpConnectionsNaTip')} />;
    const h = health[r.guid];
    if (!h) return <span title={t('origins.tcpConnectionsUnknownTip')}>-</span>;
    const count = fmt.number(h.tcpConnections ?? 0);
    return <span title={t('origins.tcpConnectionsCellTip', { connections: count })}>{count}</span>;
  };

  const menuTips = {
    view: t('origins.menuViewTip'),
    viewJson: t('origins.menuJsonTip'),
    edit: t('origins.menuEditTip'),
    duplicate: t('origins.menuDuplicateTip'),
    delete: t('origins.menuDeleteTip'),
  };

  const columns = [
    {
      key: 'identifier',
      label: t('origins.identifier'),
      tooltip: t('origins.colIdentifierTip'),
      mono: true,
      pinned: true,
      render: (r) => (
        <span className="rv-identifier-cell">
          <CopyableId value={r.identifier} />
          {isSettingsFileResource(r) && <ConfigFilePill tip={t('origins.configPillTip')} />}
        </span>
      ),
    },
    {
      key: 'name',
      label: t('origins.name'),
      tooltip: t('origins.colNameTip'),
      sortField: 'Name',
      render: (r) =>
        r.name ? (
          <span title={t('origins.nameCellTip', { name: r.name })}>{r.name}</span>
        ) : (
          <span title={t('origins.nameEmptyTip')}>—</span>
        ),
    },
    {
      key: 'hostname',
      label: t('origins.hostname'),
      tooltip: t('origins.colHostnameTip'),
      mono: true,
      render: (r) => (
        <span
          title={
            isTcpOrigin(r)
              ? t('origins.hostnameTcpCellTip', { address: `${r.hostname}:${r.port}` })
              : t('origins.hostnameCellTip', { url: `${r.ssl ? 'https' : 'http'}://${r.hostname}:${r.port}` })
          }
        >
          {r.hostname}
        </span>
      ),
    },
    {
      key: 'port',
      label: t('origins.port'),
      tooltip: t('origins.colPortTip'),
      align: 'end',
      render: (r) => <span title={t('origins.portCellTip', { port: r.port })}>{r.port}</span>,
    },
    {
      key: 'ssl',
      label: t('origins.ssl'),
      tooltip: t('origins.colSslTip'),
      // SSL is an HTTP setting: a TCP origin relays bytes as they are, so TLS passes through end to end.
      render: (r) =>
        isTcpOrigin(r) ? (
          <span title={t('origins.notApplicableTcpTip')} />
        ) : (
          <Badge tone={r.ssl ? 'success' : 'neutral'} title={r.ssl ? t('origins.sslOnTip') : t('origins.sslOffTip')}>
            {r.ssl ? t('common.yes') : t('common.no')}
          </Badge>
        ),
    },
    {
      key: 'type',
      label: t('origins.type'),
      tooltip: t('origins.colTypeTip'),
      render: (r) => {
        const type = ORIGIN_TYPES.includes(r.type) ? r.type : 'Http';
        return (
          <Badge tone={type === 'Tcp' ? 'info' : 'neutral'} title={t(`origins.type${type}Tip`)}>
            {t(`origins.type${type}`)}
          </Badge>
        );
      },
    },
    {
      key: 'healthFrom',
      label: t('origins.healthFrom'),
      tooltip: t('origins.colHealthFromTip'),
      mono: true,
      // The health cell already says "health from <id>", so this column starts hidden.
      defaultHidden: true,
      render: (r) =>
        r.healthFrom ? (
          <span title={t('origins.healthFromCellTip', { id: r.healthFrom })}>{r.healthFrom}</span>
        ) : (
          <span title={t('origins.healthFromEmptyTip')} />
        ),
    },
    {
      key: 'health',
      label: t('origins.health'),
      tooltip: t('origins.colHealthTip'),
      render: (r) => renderHealth(r, 90),
    },
    {
      key: 'tcpConnections',
      label: t('origins.tcpConnections'),
      tooltip: t('origins.colTcpConnectionsTip'),
      align: 'end',
      render: (r) => renderTcpConnections(r),
    },
    {
      key: 'maxParallelRequests',
      label: t('origins.maxParallel'),
      tooltip: t('origins.colMaxParallelTip'),
      align: 'end',
      defaultHidden: true,
      render: (r) => (
        <span
          title={
            isTcpOrigin(r)
              ? t('origins.maxConnectionsTcpCellTip', { count: r.maxParallelRequests })
              : t('origins.maxParallelCellTip', { count: r.maxParallelRequests })
          }
        >
          {r.maxParallelRequests}
        </span>
      ),
    },
    createdColumn(t, fmt),
    {
      key: 'actions',
      label: '',
      tooltip: t('origins.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('origins.actionsFor', { name: row.name || row.identifier })}
          items={withItemTips(
            entityActions(t, {
              onView: () => setViewRow(row),
              onViewJson: () => setJsonRow(row),
              // A configuration-file origin offers View instead of Edit and no Delete; Duplicate still makes an
              // editable copy, and drain and undrain still work.
              onEdit: isSettingsFileResource(row) ? null : () => openEdit(row),
              onDuplicate: () => openDuplicate(row),
              onDelete: isSettingsFileResource(row) ? null : () => setDeleteRow(row),
              extra: isAdmin
                ? [
                    health[row.guid]?.draining
                      ? {
                          key: 'undrain',
                          label: t('origins.undrain'),
                          tooltip: t('origins.undrainTip'),
                          icon: <Icons.Power size={16} />,
                          onClick: () => setDrainAction({ row, drain: false }),
                        }
                      : {
                          key: 'drain',
                          label: t('origins.drain'),
                          tooltip: t('origins.drainTip'),
                          icon: <Icons.Power size={16} />,
                          onClick: () => setDrainAction({ row, drain: true }),
                        },
                  ]
                : [],
            }),
            menuTips
          )}
        />
      ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader
        title={<span title={t('origins.pageTip')}>{t('origins.title')}</span>}
        subtitle={t('origins.subtitle')}
        actions={
          <button type="button" className="btn btn-primary" onClick={openCreate} title={t('origins.addTip')}>
            <Icons.Plus size={16} />
            <span>{t('origins.add')}</span>
          </button>
        }
      />

      <ServerDataTable
        table={table}
        onRefresh={load}
        toolbar={<TableSearch {...table.searchProps} title={t('origins.searchTip')} />}
        columns={columns}
        rowKey={(r) => r.guid}
        onRowClick={(r) => (isSettingsFileResource(r) ? setViewRow(r) : openEdit(r))}
        emptyMessage={t('origins.empty')}
        emptyHint={t('origins.emptyHint')}
      />

      {/* Create / Edit form */}
      <Modal
        open={formOpen}
        onClose={() => setFormOpen(false)}
        size="full"
        className="ov-origin-modal"
        title={editing ? t('origins.editTitle') : t('origins.createTitle')}
        footer={
          <>
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setFormOpen(false)}
              title={t('origins.cancelFormTip')}
            >
              {t('common.cancel')}
            </button>
            <button
              type="submit"
              form="origin-form"
              className="btn btn-primary"
              disabled={saving}
              title={editing ? t('origins.updateTip') : t('origins.createTip')}
            >
              {saving ? t('common.saving') : editing ? t('common.update') : t('common.create')}
            </button>
          </>
        }
      >
        <form
          id="origin-form"
          className="ov-form"
          onSubmit={submit}
          onInvalidCapture={(e) => {
            // A required field in a hidden section cannot be focused: show its section before the browser reports it.
            const pane = e.target.closest?.('[data-origin-section]');
            if (pane && pane.hidden) flushSync(() => setFormSection(pane.dataset.originSection));
          }}
        >
          <nav className="pol-nav ov-form__nav" aria-label={editing ? t('origins.editTitle') : t('origins.createTitle')}>
            {originFormSections(tcp, t).map((sec) => (
              <button
                key={sec.id}
                type="button"
                className={`pol-nav__item${formSection === sec.id ? ' pol-nav__item--active' : ''}`}
                aria-current={formSection === sec.id ? 'true' : undefined}
                data-testid={`origin-nav-${sec.id}`}
                onClick={() => setFormSection(sec.id)}
              >
                <span>{sec.label}</span>
              </button>
            ))}
          </nav>
          <div className="ov-form__panes">
          <section className="ov-form__pane" data-origin-section="general" hidden={formSection !== 'general'}>
          <div className="rv-form-grid">
            <TextField
              id="o-identifier"
              label={t('origins.identifier')}
              tip={t('origins.identifierTip')}
              value={form.identifier}
              onChange={(v) => setField('identifier', v)}
              required
              mono
              disabled={!!editing}
              placeholder="web-1"
            />
            <TextField
              id="o-name"
              label={t('origins.name')}
              tip={t('origins.nameTip')}
              value={form.name}
              onChange={(v) => setField('name', v)}
              placeholder={t('origins.namePlaceholder')}
            />
          </div>

          <h4 className="rv-form-section-title" title={tcp ? t('origins.sectionConnectionTcpTip') : t('origins.sectionConnectionTip')}>
            {t('origins.sectionConnection')}
          </h4>
          <div className="rv-form-grid">
            <TextField
              id="o-hostname"
              label={t('origins.hostname')}
              tip={t('origins.hostnameTip')}
              value={form.hostname}
              onChange={(v) => setField('hostname', v)}
              required
              mono
              placeholder="10.0.0.12"
            />
            <NumberField
              id="o-port"
              label={t('origins.port')}
              tip={tcp ? t('origins.portTcpTip') : t('origins.portTip')}
              value={form.port}
              onChange={(v) => setField('port', v)}
              min={1}
              max={65535}
            />
          </div>
          {!tcp && (
            <div className="rv-checks">
              <CheckField
                className="rv-check"
                label={t('origins.useSsl')}
                tip={t('origins.useSslTip')}
                checked={form.ssl}
                onChange={(v) => setField('ssl', v)}
              />
            </div>
          )}
          <div className="rv-form-grid">
            <div className="form-group">
              <label className="form-label" htmlFor="o-type" title={t('origins.typeTip')}>
                {t('origins.type')}
              </label>
              <select
                id="o-type"
                className="form-input"
                title={t('origins.typeTip')}
                value={form.type}
                onChange={(e) => changeType(e.target.value)}
              >
                {ORIGIN_TYPES.map((type) => (
                  <option key={type} value={type} title={t(`origins.type${type}Tip`)}>
                    {t(`origins.type${type}`)}
                  </option>
                ))}
              </select>
              {tcp && <span className="form-hint">{t('origins.typeTcpHint')}</span>}
              {tcp && typeReset && (
                <span className="form-hint" role="status">
                  {t('origins.typeTcpResetHint')}
                </span>
              )}
              {editing && form.type !== (ORIGIN_TYPES.includes(editing.type) ? editing.type : 'Http') && (
                <span className="form-hint">{t('origins.typeChangeHint')}</span>
              )}
            </div>
            <div />
          </div>
          <div className="rv-form-grid">
            <NumberField
              id="o-maxpar"
              label={tcp ? t('origins.maxConnectionsTcp') : t('origins.maxParallel')}
              tip={tcp ? t('origins.maxConnectionsTcpTip') : t('origins.maxParallelTip')}
              value={form.maxParallelRequests}
              onChange={(v) => setField('maxParallelRequests', v)}
              min={1}
              max={INT_MAX}
            />
            {tcp ? (
              <div />
            ) : (
              <NumberField
                id="o-rate"
                label={t('origins.rateLimit')}
                tip={t('origins.rateLimitTip')}
                value={form.rateLimitRequestsThreshold}
                onChange={(v) => setField('rateLimitRequestsThreshold', v)}
                min={1}
                max={INT_MAX}
              />
            )}
          </div>

          </section>

          <section className="ov-form__pane" data-origin-section="health" hidden={formSection !== 'health'}>
          <h4 className="rv-form-section-title" title={tcp ? t('origins.sectionHealthTcpTip') : t('origins.sectionHealthTip')}>
            {t('origins.sectionHealth')}
          </h4>
          {tcp && <p className="rv-modal-intro">{t('origins.healthTcpHint')}</p>}
          <div className="rv-form-grid">
            <div className="form-group">
              <label className="form-label" htmlFor="o-healthfrom" title={t('origins.healthFromTip')}>
                {t('origins.healthFrom')}
              </label>
              <EntityLookup
                id="o-healthfrom"
                value={form.healthFrom}
                onChange={(v) => setField('healthFrom', v || '')}
                fetchPage={healthFromCandidates}
                resolve={origins.resolve}
                getValue={origins.getValue}
                getLabel={origins.getLabel}
                getDetail={origins.getDetail}
                getOptionTip={(o) => t('origins.healthFromOptionTip', { name: o.name || o.identifier })}
                placeholder={t('origins.healthFromPlaceholder')}
                ariaLabel={t('origins.healthFrom')}
                title={t('origins.healthFromTip')}
              />
              <span className="form-hint">{t('origins.healthFromHint')}</span>
            </div>
            <div />
          </div>
          {!tcp && (
            <div className="rv-form-grid">
              <TextField
                id="o-hcurl"
                label={t('origins.healthCheckUrl')}
                tip={t('origins.healthCheckUrlTip')}
                value={form.healthCheckUrl}
                onChange={(v) => setField('healthCheckUrl', v)}
                mono
                placeholder="/healthz"
              />
              <div className="form-group">
                <label className="form-label" htmlFor="o-hcmethod" title={t('origins.healthCheckMethodTip')}>
                  {t('origins.healthCheckMethod')}
                </label>
                <select
                  id="o-hcmethod"
                  className="form-input"
                  title={t('origins.healthCheckMethodTip')}
                  value={form.healthCheckMethod}
                  onChange={(e) => setField('healthCheckMethod', e.target.value)}
                >
                  {(HEALTH_METHODS.includes(form.healthCheckMethod)
                    ? HEALTH_METHODS
                    : [...HEALTH_METHODS, form.healthCheckMethod]
                  ).map((m) => (
                    <option key={m} value={m} title={t(`origins.healthMethodTip.${m}`, { defaultValue: t('origins.healthMethodTip.other') })}>
                      {m}
                    </option>
                  ))}
                </select>
              </div>
            </div>
          )}
          <div className="rv-form-grid">
            <NumberField
              id="o-hcint"
              label={t('origins.healthCheckInterval')}
              tip={tcp ? t('origins.healthCheckIntervalTcpTip') : t('origins.healthCheckIntervalTip')}
              value={form.healthCheckIntervalMs}
              onChange={(v) => setField('healthCheckIntervalMs', v)}
              min={MIN_HEALTH_CHECK_INTERVAL_MS}
              max={INT_MAX}
              hint={healthTimeoutWarning ? t('origins.healthTimeoutExceedsInterval', healthTimeoutWarning) : undefined}
            />
            {tcp ? (
              <NumberField
                id="o-hctimeout"
                label={t('origins.connectTimeoutTcp')}
                tip={t('origins.connectTimeoutTcpTip')}
                value={normalizeOriginPolicies(form).healthCheckRules.timeoutMs}
                onChange={(v) => setPolicy('healthCheckRules.timeoutMs', v)}
                min={RANGES['healthCheckRules.timeoutMs'][0]}
                max={RANGES['healthCheckRules.timeoutMs'][1]}
              />
            ) : (
              <div />
            )}
          </div>
          <div className="rv-form-grid">
            <NumberField
              id="o-unhealthy"
              label={t('origins.unhealthyThreshold')}
              tip={t('origins.unhealthyThresholdTip')}
              value={form.unhealthyThreshold}
              onChange={(v) => setField('unhealthyThreshold', v)}
              min={1}
              max={INT_MAX}
            />
            <NumberField
              id="o-healthy"
              label={t('origins.healthyThreshold')}
              tip={t('origins.healthyThresholdTip')}
              value={form.healthyThreshold}
              onChange={(v) => setField('healthyThreshold', v)}
              min={1}
              max={INT_MAX}
            />
          </div>

          <OriginPolicyEditor form={form} setForm={setForm} section="health" />
          </section>

          <section className="ov-form__pane" data-origin-section="resilience" hidden={formSection !== 'resilience'}>
          <h4 className="rv-form-section-title" title={tcp ? t('origins.sectionResilienceTcpTip') : t('origins.sectionResilienceTip')}>
            {tcp ? t('origins.sectionResilienceTcp') : t('origins.sectionResilience')}
          </h4>
          <div className="rv-form-grid">
            <NumberField
              id="o-maxfail"
              label={t('origins.maxFailures')}
              tip={tcp ? t('origins.maxFailuresTcpTip') : t('origins.maxFailuresTip')}
              value={form.maxFailures}
              onChange={(v) => setField('maxFailures', v)}
              min={0}
              max={1000}
              hint={tcp ? t('origins.maxFailuresTcpHint') : t('origins.maxFailuresHint')}
            />
            <NumberField
              id="o-eject"
              label={t('origins.ejectionDuration')}
              tip={t('origins.ejectionDurationTip')}
              value={form.ejectionDurationMs}
              onChange={(v) => setField('ejectionDurationMs', v)}
              min={1000}
              max={3600000}
              hint={t('origins.ejectionDurationHint')}
            />
          </div>
          <div className="rv-form-grid">
            <NumberField
              id="o-maxeject"
              label={t('origins.maxEjectionDuration')}
              tip={t('origins.maxEjectionDurationTip')}
              value={form.maxEjectionDurationMs}
              onChange={(v) => setField('maxEjectionDurationMs', v)}
              min={1000}
              max={3600000}
              hint={t('origins.maxEjectionDurationHint')}
            />
            <NumberField
              id="o-ejectwindow"
              label={t('origins.ejectionBackoffWindow')}
              tip={t('origins.ejectionBackoffWindowTip')}
              value={form.ejectionBackoffWindowMs}
              onChange={(v) => setField('ejectionBackoffWindowMs', v)}
              min={0}
              max={3600000}
              hint={t('origins.ejectionBackoffWindowHint')}
            />
          </div>
          {!tcp && (
            <div className="rv-form-grid">
              <NumberField
                id="o-slowstart"
                label={t('origins.slowStart')}
                tip={t('origins.slowStartTip')}
                value={form.slowStartMs}
                onChange={(v) => setField('slowStartMs', v)}
                min={0}
                max={600000}
                hint={t('origins.slowStartHint')}
              />
              <div />
            </div>
          )}

          </section>

          <section className="ov-form__pane" data-origin-section="labels" hidden={formSection !== 'labels'}>
          <h4 className="rv-form-section-title" title={t('origins.sectionLabelsTip')}>
            {t('origins.sectionLabels')}
          </h4>
          {(form.labels || []).map((r, i) => (
            <div className="rv-form-grid" key={`label-${i}`}>
              <TextField
                id={`o-label-key-${i}`}
                label={t('origins.labelKey')}
                tip={t('origins.labelKeyTip')}
                value={r.key}
                onChange={(v) => setLabel(i, 'key', v)}
                mono
                placeholder="node_id"
              />
              <div className="rv-label-value">
                <TextField
                  id={`o-label-value-${i}`}
                  label={t('origins.labelValue')}
                  tip={t('origins.labelValueTip')}
                  value={r.value}
                  onChange={(v) => setLabel(i, 'value', v)}
                  mono
                  placeholder="node-a"
                />
                <button
                  type="button"
                  className="btn btn-secondary btn-sm"
                  onClick={() => removeLabel(i)}
                  title={t('origins.removeLabelTip')}
                  aria-label={t('origins.removeLabel')}
                >
                  {t('origins.removeLabel')}
                </button>
              </div>
            </div>
          ))}
          <div className="rv-checks">
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              onClick={addLabel}
              disabled={(form.labels || []).length >= MAX_ORIGIN_LABELS}
              title={t('origins.addLabelTip', { max: MAX_ORIGIN_LABELS })}
            >
              <Icons.Plus size={14} />
              <span>{t('origins.addLabel')}</span>
            </button>
          </div>

          </section>

          {!tcp && (
            <section className="ov-form__pane" data-origin-section="logging" hidden={formSection !== 'logging'}>
              <h4 className="rv-form-section-title" title={t('origins.sectionLoggingTip')}>
                {t('origins.sectionLogging')}
              </h4>
              <div className="rv-checks">
                <CheckField
                  className="rv-check"
                  label={t('origins.logRequestBody')}
                  tip={t('origins.logRequestBodyTip')}
                  checked={form.logRequestBody}
                  onChange={(v) => setField('logRequestBody', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.logResponseBody')}
                  tip={t('origins.logResponseBodyTip')}
                  checked={form.logResponseBody}
                  onChange={(v) => setField('logResponseBody', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.logRequest')}
                  tip={t('origins.logRequestTip')}
                  checked={form.logRequest}
                  onChange={(v) => setField('logRequest', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.logResponse')}
                  tip={t('origins.logResponseTip')}
                  checked={form.logResponse}
                  onChange={(v) => setField('logResponse', v)}
                />
              </div>

              <h4 className="rv-form-section-title" title={t('origins.sectionCaptureTip')}>
                {t('origins.sectionCapture')}
              </h4>
              <div className="rv-checks">
                <CheckField
                  className="rv-check"
                  label={t('origins.captureRequestHeaders')}
                  tip={t('origins.captureRequestHeadersTip')}
                  checked={form.captureRequestHeaders}
                  onChange={(v) => setField('captureRequestHeaders', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.captureResponseHeaders')}
                  tip={t('origins.captureResponseHeadersTip')}
                  checked={form.captureResponseHeaders}
                  onChange={(v) => setField('captureResponseHeaders', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.captureRequestBody')}
                  tip={t('origins.captureRequestBodyTip')}
                  checked={form.captureRequestBody}
                  onChange={(v) => setField('captureRequestBody', v)}
                />
                <CheckField
                  className="rv-check"
                  label={t('origins.captureResponseBody')}
                  tip={t('origins.captureResponseBodyTip')}
                  checked={form.captureResponseBody}
                  onChange={(v) => setField('captureResponseBody', v)}
                />
              </div>
              <div className="rv-form-grid">
                <NumberField
                  id="o-cap-req"
                  label={t('origins.maxCaptureRequestBodySize')}
                  tip={t('origins.maxCaptureRequestBodySizeTip')}
                  value={form.maxCaptureRequestBodySize}
                  onChange={(v) => setField('maxCaptureRequestBodySize', v)}
                  min={0}
                  max={INT_MAX}
                />
                <NumberField
                  id="o-cap-res"
                  label={t('origins.maxCaptureResponseBodySize')}
                  tip={t('origins.maxCaptureResponseBodySizeTip')}
                  value={form.maxCaptureResponseBodySize}
                  onChange={(v) => setField('maxCaptureResponseBodySize', v)}
                  min={0}
                  max={INT_MAX}
                />
              </div>
            </section>
          )}

          <section className="ov-form__pane" data-origin-section="connection" hidden={formSection !== 'connection'}>
            <OriginPolicyEditor form={form} setForm={setForm} section="connection" />
          </section>
          {!tcp && (
            <section className="ov-form__pane" data-origin-section="tls" hidden={formSection !== 'tls'}>
              <OriginPolicyEditor form={form} setForm={setForm} section="tls" />
            </section>
          )}

          <ValidationList title={t('policies.validationTitle')} errors={formErrors} />
          {formServerError && <ValidationList title={t('policies.serverError')} errors={[formServerError]} />}
          </div>
        </form>
      </Modal>

      {/* View detail */}
      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size={viewTab === 'analytics' ? 'xl' : 'medium'} title={t('origins.viewTitle')}>
        {viewRow && (
          <Segmented
            className="sb-an-entity-tabs"
            ariaLabel={t('origins.viewTitle')}
            value={viewTab}
            onChange={setViewTab}
            options={[
              { value: 'details', label: t('analyticsSurfaces.entity.details'), title: t('analyticsSurfaces.entity.detailsTip') },
              { value: 'analytics', label: t('analyticsSurfaces.entity.tab'), title: t('analyticsSurfaces.entity.tabOriginTip') },
            ]}
          />
        )}
        {viewRow && viewTab === 'analytics' && <EntityAnalytics kind="origin" identifier={viewRow.identifier} />}
        {viewRow && viewTab === 'details' && isSettingsFileResource(viewRow) && (
          <p className="form-hint" role="note" title={t('origins.sourceSettingsFileTip')}>
            {t('origins.settingsFileNotice')}
          </p>
        )}
        {viewRow && viewTab === 'details' && (
          <div className="rv-detail-grid">
            <DetailItem label={t('origins.guid')} title={t('origins.guidTip')} full mono>
              <CopyableId value={viewRow.guid} />
            </DetailItem>
            <DetailItem label={t('origins.identifier')} title={t('origins.identifierTip')} mono>{viewRow.identifier}</DetailItem>
            <DetailItem label={t('origins.name')} title={t('origins.nameTip')}>{viewRow.name || '—'}</DetailItem>
            <DetailItem label={t('origins.hostname')} title={t('origins.hostnameTip')} mono>{viewRow.hostname}</DetailItem>
            <DetailItem label={t('origins.port')} title={isTcpOrigin(viewRow) ? t('origins.portTcpTip') : t('origins.portTip')}>{viewRow.port}</DetailItem>
            {!isTcpOrigin(viewRow) && (
              <DetailItem label={t('origins.ssl')} title={t('origins.useSslTip')}>{viewRow.ssl ? t('common.yes') : t('common.no')}</DetailItem>
            )}
            <DetailItem label={t('origins.type')} title={t('origins.typeTip')}>
              {t(`origins.type${ORIGIN_TYPES.includes(viewRow.type) ? viewRow.type : 'Http'}`)}
            </DetailItem>
            <DetailItem label={t('origins.healthFrom')} title={t('origins.healthFromTip')} mono>
              {viewRow.healthFrom || t('common.none')}
            </DetailItem>
            <DetailItem label={t('origins.sectionLabels')} title={t('origins.sectionLabelsTip')} full mono>
              {labelsToRows(viewRow.labels).length > 0
                ? labelsToRows(viewRow.labels).map((r) => `${r.key}=${r.value}`).join(', ')
                : t('common.none')}
            </DetailItem>
            <DetailItem label={t('origins.health')} title={t('origins.healthTip')} full>
              {renderHealth(viewRow, 140)}
            </DetailItem>
            {viewRow.type === 'Tcp' && (
              <DetailItem label={t('origins.tcpConnections')} title={t('origins.colTcpConnectionsTip')}>
                {renderTcpConnections(viewRow)}
              </DetailItem>
            )}
            {isTcpOrigin(viewRow) ? (
              <>
                <DetailItem label={t('origins.healthCheckInterval')} title={t('origins.healthCheckIntervalTcpTip')}>{viewRow.healthCheckIntervalMs ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.connectTimeoutTcp')} title={t('origins.connectTimeoutTcpTip')}>
                  {viewRow.healthCheckRules?.timeoutMs ?? NO_VALUE}
                </DetailItem>
                <DetailItem label={t('origins.unhealthyThreshold')} title={t('origins.unhealthyThresholdTip')}>{viewRow.unhealthyThreshold ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.healthyThreshold')} title={t('origins.healthyThresholdTip')}>{viewRow.healthyThreshold ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.maxConnectionsTcp')} title={t('origins.maxConnectionsTcpTip')}>{viewRow.maxParallelRequests ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.maxFailures')} title={t('origins.maxFailuresTcpTip')}>{viewRow.maxFailures ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.ejectionDuration')} title={t('origins.ejectionDurationTip')}>{viewRow.ejectionDurationMs ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.maxEjectionDuration')} title={t('origins.maxEjectionDurationTip')}>{viewRow.maxEjectionDurationMs ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('origins.ejectionBackoffWindow')} title={t('origins.ejectionBackoffWindowTip')}>{viewRow.ejectionBackoffWindowMs ?? NO_VALUE}</DetailItem>
                <DetailItem label={t('policies.origin.expandAddresses')} title={t('policies.origin.expandAddressesTip')}>
                  {viewRow.connection?.expandAddresses ? t('common.yes') : t('common.no')}
                </DetailItem>
                <DetailItem label={t('origins.httpSettings')} title={t('origins.notApplicableTcpTip')} full>
                  {t('origins.notApplicableTcp')}
                </DetailItem>
              </>
            ) : (
              <>
                <DetailItem label={t('origins.healthCheckMethod')} title={t('origins.healthCheckMethodTip')}>{viewRow.healthCheckMethod || '—'}</DetailItem>
                <DetailItem label={t('origins.healthCheckUrl')} title={t('origins.healthCheckUrlTip')} mono>{viewRow.healthCheckUrl || '—'}</DetailItem>
                <DetailItem label={t('origins.healthCheckInterval')} title={t('origins.healthCheckIntervalTip')}>{viewRow.healthCheckIntervalMs ?? '—'}</DetailItem>
                <DetailItem label={t('origins.maxParallel')} title={t('origins.maxParallelTip')}>{viewRow.maxParallelRequests ?? '—'}</DetailItem>
                <DetailItem label={t('origins.rateLimit')} title={t('origins.rateLimitTip')}>{viewRow.rateLimitRequestsThreshold ?? '—'}</DetailItem>
                <DetailItem label={t('origins.unhealthyThreshold')} title={t('origins.unhealthyThresholdTip')}>{viewRow.unhealthyThreshold ?? '—'}</DetailItem>
                <DetailItem label={t('origins.healthyThreshold')} title={t('origins.healthyThresholdTip')}>{viewRow.healthyThreshold ?? '—'}</DetailItem>
                <DetailItem label={t('origins.slowStart')} title={t('origins.slowStartTip')}>{viewRow.slowStartMs ?? '—'}</DetailItem>
                <DetailItem label={t('origins.maxFailures')} title={t('origins.maxFailuresTip')}>{viewRow.maxFailures ?? '—'}</DetailItem>
                <DetailItem label={t('origins.ejectionDuration')} title={t('origins.ejectionDurationTip')}>{viewRow.ejectionDurationMs ?? '—'}</DetailItem>
                <DetailItem label={t('origins.maxEjectionDuration')} title={t('origins.maxEjectionDurationTip')}>{viewRow.maxEjectionDurationMs ?? '—'}</DetailItem>
                <DetailItem label={t('origins.ejectionBackoffWindow')} title={t('origins.ejectionBackoffWindowTip')}>{viewRow.ejectionBackoffWindowMs ?? '—'}</DetailItem>
                <DetailItem label={t('origins.logRequestBody')} title={t('origins.logRequestBodyTip')}>
                  {viewRow.logRequestBody ? t('common.yes') : t('common.no')}
                </DetailItem>
                <DetailItem label={t('origins.logResponseBody')} title={t('origins.logResponseBodyTip')}>
                  {viewRow.logResponseBody ? t('common.yes') : t('common.no')}
                </DetailItem>
                <DetailItem label={t('origins.captureRequestBody')} title={t('origins.captureRequestBodyTip')}>
                  {viewRow.captureRequestBody ? t('common.yes') : t('common.no')}
                </DetailItem>
                <DetailItem label={t('origins.captureResponseBody')} title={t('origins.captureResponseBodyTip')}>
                  {viewRow.captureResponseBody ? t('common.yes') : t('common.no')}
                </DetailItem>
                <DetailItem
                  label={t('policies.origin.expectedStatusCodes')}
                  title={t('origins.expectedStatusCodesDetailTip')}
                  mono
                >
                  {viewRow.healthCheckRules?.expectedStatusCodes || '—'}
                </DetailItem>
                <DetailItem label={t('policies.origin.maxConnections')} title={t('origins.maxConnectionsDetailTip')}>
                  {viewRow.connection?.maxConnections ?? '—'}
                </DetailItem>
              </>
            )}
          </div>
        )}
      </Modal>

      <HealthDetailModal open={!!healthDetail} onClose={() => setHealthDetail(null)} health={healthDetail} />

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.guid}
        title={t('origins.viewTitle')}
      />

      <ConfirmModal
        open={!!drainAction}
        onCancel={() => setDrainAction(null)}
        onConfirm={confirmDrain}
        variant="warning"
        title={drainAction?.drain ? t('origins.drainTitle') : t('origins.undrainTitle')}
        message={
          drainAction?.drain ? (
            <>
              <p>{t('origins.drainMessage', { name: drainAction?.row?.name || drainAction?.row?.identifier })}</p>
              <NumberField
                id="o-drain-deadline"
                label={t('origins.drainDeadlineMs')}
                tip={t('origins.drainDeadlineMsTip')}
                value={drainOptions.deadlineMs}
                onChange={(v) => setDrainOptions((o) => ({ ...o, deadlineMs: v }))}
                min={0}
                max={DRAIN_DEADLINE_MAX}
                hint={t('origins.drainDeadlineMsHint')}
              />
              <CheckField
                className="rv-check"
                label={t('origins.drainCloseWebSockets')}
                tip={t('origins.drainCloseWebSocketsTip')}
                checked={drainOptions.closeWebSockets}
                onChange={(v) => setDrainOptions((o) => ({ ...o, closeWebSockets: v }))}
              />
              <NumberField
                id="o-drain-close-code"
                label={t('origins.drainCloseCode')}
                tip={t('origins.drainCloseCodeTip')}
                value={drainOptions.webSocketCloseCode}
                onChange={(v) => setDrainOptions((o) => ({ ...o, webSocketCloseCode: v }))}
                disabled={!drainOptions.closeWebSockets}
                min={1000}
                max={4999}
              />
              <ValidationList title={t('policies.validationTitle')} errors={drainErrors} />
            </>
          ) : (
            t('origins.undrainMessage', { name: drainAction?.row?.name || drainAction?.row?.identifier })
          )
        }
        confirmLabel={drainAction?.drain ? t('origins.drain') : t('origins.undrain')}
        busy={drainBusy}
        confirmDisabled={drainErrors.length > 0}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('origins.deleteTitle')}
        message={t('origins.deleteMessage', { name: deleteRow?.name || deleteRow?.identifier })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}
