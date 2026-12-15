import { useState, useEffect, useMemo, useRef, useCallback } from 'react';
import PropTypes from 'prop-types';
import { useLocation } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import { useTranslation } from 'react-i18next';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  Modal,
  ConfirmModal,
  JsonViewerModal,
  Badge,
  MethodBadge,
  Segmented,
  CopyableId,
  TableSearch,
  EntityLookup,
  Icons,
} from '../ui';
import { routePatternError, isCatchAllPattern, routePatternTip } from '../../utils/routePattern';
import {
  normalizeEndpointPolicies,
  buildEndpointPayload,
  validateEndpointPolicies,
  activePolicyBadges,
  endpointMatchSummary,
  deepEqual,
  LB_KEY_SOURCES,
  LB_FALLBACK_MODES,
  KEY_SOURCES_NEEDING_NAME,
  isStaticEndpoint,
  withEndpointAction,
} from '../../utils/policies';
import EndpointPolicyEditor from '../policies/EndpointPolicyEditor';
import EndpointDocumentationEditor from '../policies/EndpointDocumentationEditor';
import { validateDocumentation } from '../../utils/openApiDocs';
import { EndpointActionSelect, StaticResponseFields, RedirectFields } from '../policies/EndpointActionFields';
import { TextField, NumberField, CheckField, withItemTips, checkIntField, ConfigFilePill } from './ResourceFormFields';
import PolicyBadges from '../policies/PolicyBadges';
import { ValidationList } from '../policies/PolicyControls';
import './EndpointsView.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useResolved } from '../../hooks/useResolved';
import { useFormatters } from '../../hooks/useFormatters';
import { MAX_RESULTS_CEILING } from '../../utils/enumeration';
import { endpointLookup, originLookup, clearLookupCache } from '../../utils/lookups';
import { createdColumn } from './columns';
import EndpointListenersPicker, {
  httpListenersFromEnumeration,
  LISTENER_ID_PATTERN,
  MAX_ENDPOINT_LISTENERS,
} from '../policies/EndpointListenersPicker';
import EntityAnalytics from '../analytics/panels/EntityAnalytics';

// Routes shown inline per endpoint in the master table; the cell asks for this many and shows "+N" for the
// rest using the server's TotalRecords.
const ROUTES_PREVIEW = 4;

// Remove every origin mapping of an endpoint. An endpoint whose Action is Respond or Redirect answers without an
// origin, and the server refuses to save one that still lists origins, so the mappings go before the save. Pages
// until none is left (each page is deleted before the next is read). Returns the number removed.
export async function detachAllMappings(apiClient, endpointIdentifier) {
  let removed = 0;
  for (let pass = 0; pass < 100; pass++) {
    const result = await apiClient.enumerateMappings({ filters: { endpoint: endpointIdentifier }, maxResults: MAX_RESULTS_CEILING });
    const rows = result?.objects || [];
    if (rows.length === 0) break;
    for (const m of rows) {
      await apiClient.deleteMapping(m.id);
      removed++;
    }
  }
  return removed;
}

// Origin identifiers mapped to an endpoint, for pinning-rule validation. One bounded request (the server
// ceiling); null when the endpoint has more mappings than that, which turns the bound-origin check off.
export async function loadBoundOrigins(apiClient, endpointIdentifier) {
  const result = await apiClient.enumerateMappings({ filters: { endpoint: endpointIdentifier }, maxResults: MAX_RESULTS_CEILING });
  if (result.totalRecords > result.objects.length) return null;
  return result.objects.map((m) => m.originIdentifier);
}

// Every route of an endpoint (one bounded request, the server ceiling), for the documentation tab.
export async function loadEndpointRoutes(apiClient, endpointIdentifier) {
  const result = await apiClient.enumerateRoutes({ filters: { endpoint: endpointIdentifier }, maxResults: MAX_RESULTS_CEILING, ordering: 'NameAscending' });
  // More routes than one page: the rest are unknown, so no documented entry can be called unmatched.
  if (result.totalRecords > result.objects.length) return null;
  return result.objects;
}

// An endpoint from the server's configuration file (Source "SettingsFile"). The file stays the source of truth,
// so the management API refuses to update or delete it (409) and the dashboard shows it read-only.
export function isSettingsFileEndpoint(endpoint) {
  return endpoint?.source === 'SettingsFile';
}

// Marks a route whose pattern ends in a catch-all ({*name}), which only serves requests no other route matches.
function CatchAllBadge({ pattern }) {
  const { t } = useTranslation();
  if (!isCatchAllPattern(pattern)) return null;
  return (
    <Badge tone="info" title={t('routePattern.catchAllTip')}>
      {t('routePattern.catchAll')}
    </Badge>
  );
}

CatchAllBadge.propTypes = {
  pattern: PropTypes.string,
};

// Detail tabs that edit the endpoint record, saved together from the footer.
const SETTINGS_TABS = ['settings', 'policies', 'documentation'];

const HTTP_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];

const LB_MODES = ['RoundRobin', 'Random', 'LeastConnections', 'PowerOfTwoChoices', 'Weighted', 'LatencyBased', 'Hash', 'FirstAvailable'];

// Short i18n key suffix per load-balancing mode; used for both the select options and the table badge.
const LB_MODE_KEY = {
  RoundRobin: 'roundRobin',
  Random: 'random',
  LeastConnections: 'leastConnections',
  PowerOfTwoChoices: 'powerOfTwoChoices',
  Weighted: 'weighted',
  LatencyBased: 'latencyBased',
  Hash: 'hash',
  FirstAvailable: 'firstAvailable',
};

const INT_MAX = 2147483647;
// MaxRequestBodySize is a 64-bit value on the server; this is the largest integer a JavaScript number holds exactly.
const LONG_MAX = Number.MAX_SAFE_INTEGER;

// Defaults mirror ApiEndpointConfig on the server so a new endpoint behaves the same whether it is
// created here or through the API.
const EMPTY_ENDPOINT = {
  identifier: '',
  name: '',
  loadBalancingMode: 'RoundRobin',
  timeoutMs: 60000,
  blockHttp10: false,
  preserveHost: false,
  preservePathDotSegments: false,
  maxRequestBodySize: 536870912,
  includeAuthContextHeader: true,
  authContextHeader: 'x-sb-auth-context',
  useGlobalBlockedHeaders: true,
  stickySessionEnabled: false,
  stickySessionHeader: '',
  maxRetries: 0,
  retryOn5xx: true,
  logRequestFull: false,
  logRequestBody: false,
  logResponseBody: false,
  captureRequestHeaders: true,
  captureResponseHeaders: true,
  captureRequestBody: false,
  captureResponseBody: false,
  maxCaptureRequestBodySize: 65536,
  maxCaptureResponseBodySize: 65536,
  listeners: [],
  openApiDocumentation: null,
};

// General numeric fields with the ranges the server accepts: [field, min, max, label key].
const ENDPOINT_NUMBER_FIELDS = [
  ['timeoutMs', 0, INT_MAX, 'endpoints.timeoutMs'],
  ['maxRequestBodySize', 0, LONG_MAX, 'endpoints.maxRequestBodySize'],
  ['maxRetries', 0, 10, 'endpoints.maxRetries'],
  ['maxCaptureRequestBodySize', 0, INT_MAX, 'endpoints.maxCaptureRequestBodySize'],
  ['maxCaptureResponseBodySize', 0, INT_MAX, 'endpoints.maxCaptureResponseBodySize'],
];

const boolOr = (value, fallback) => (typeof value === 'boolean' ? value : fallback);

// Normalize an endpoint record into the editable form shape. The whole record is kept (policies and
// any fields this dashboard does not edit) so a save round-trips everything; the general fields are
// normalized for the inputs.
export function endpointToForm(e) {
  if (!e) return normalizeEndpointPolicies({ ...EMPTY_ENDPOINT });
  const d = EMPTY_ENDPOINT;
  return {
    ...normalizeEndpointPolicies(e),
    identifier: e.identifier || '',
    name: e.name || '',
    loadBalancingMode: e.loadBalancingMode || 'RoundRobin',
    timeoutMs: e.timeoutMs ?? d.timeoutMs,
    blockHttp10: boolOr(e.blockHttp10, d.blockHttp10),
    preserveHost: boolOr(e.preserveHost, d.preserveHost),
    preservePathDotSegments: boolOr(e.preservePathDotSegments, d.preservePathDotSegments),
    maxRequestBodySize: e.maxRequestBodySize ?? d.maxRequestBodySize,
    includeAuthContextHeader: boolOr(e.includeAuthContextHeader, d.includeAuthContextHeader),
    authContextHeader: e.authContextHeader ?? d.authContextHeader,
    useGlobalBlockedHeaders: boolOr(e.useGlobalBlockedHeaders, d.useGlobalBlockedHeaders),
    stickySessionEnabled: boolOr(e.stickySessionEnabled, d.stickySessionEnabled),
    stickySessionHeader: e.stickySessionHeader || '',
    maxRetries: e.maxRetries ?? d.maxRetries,
    retryOn5xx: boolOr(e.retryOn5xx, d.retryOn5xx),
    logRequestFull: boolOr(e.logRequestFull, d.logRequestFull),
    logRequestBody: boolOr(e.logRequestBody, d.logRequestBody),
    logResponseBody: boolOr(e.logResponseBody, d.logResponseBody),
    captureRequestHeaders: boolOr(e.captureRequestHeaders, d.captureRequestHeaders),
    captureResponseHeaders: boolOr(e.captureResponseHeaders, d.captureResponseHeaders),
    captureRequestBody: boolOr(e.captureRequestBody, d.captureRequestBody),
    captureResponseBody: boolOr(e.captureResponseBody, d.captureResponseBody),
    openApiDocumentation: e.openApiDocumentation ?? null,
    maxCaptureRequestBodySize: e.maxCaptureRequestBodySize ?? d.maxCaptureRequestBodySize,
    maxCaptureResponseBodySize: e.maxCaptureResponseBodySize ?? d.maxCaptureResponseBodySize,
    listeners: Array.isArray(e.listeners) ? e.listeners : [],
  };
}

// Validate the general (non-policy) endpoint fields. Returns a list of translated messages.
export function validateEndpointGeneral(form, t) {
  const errors = [];
  if (!String(form.identifier || '').trim()) errors.push(t('policies.v.required', { field: t('endpoints.identifier') }));
  ENDPOINT_NUMBER_FIELDS.forEach(([key, min, max, labelKey]) => checkIntField(errors, t, form[key], t(labelKey), min, max));
  if (form.includeAuthContextHeader && /[\s:]/.test(String(form.authContextHeader || '').trim())) {
    errors.push(t('endpoints.v.authContextHeader'));
  }
  if (form.stickySessionEnabled && /[\s:]/.test(String(form.stickySessionHeader || '').trim())) {
    errors.push(t('endpoints.v.stickySessionHeader'));
  }
  const listeners = Array.isArray(form.listeners) ? form.listeners : [];
  if (listeners.length > MAX_ENDPOINT_LISTENERS) errors.push(t('endpoints.v.listenersMax', { max: MAX_ENDPOINT_LISTENERS }));
  listeners
    .filter((id) => !LISTENER_ID_PATTERN.test(String(id)))
    .forEach((id) => errors.push(t('endpoints.v.listenerId', { id })));
  return errors;
}

// Build the save payload: the whole record via the policy builder, with general numbers coerced and
// optional header names trimmed (blank becomes null so the server applies its default).
export function buildEndpointSavePayload(form) {
  const p = buildEndpointPayload(form);
  ENDPOINT_NUMBER_FIELDS.forEach(([key]) => {
    p[key] = Number(p[key]);
  });
  p.name = String(p.name ?? '').trim() || null;
  p.authContextHeader = String(p.authContextHeader ?? '').trim() || null;
  p.stickySessionHeader = String(p.stickySessionHeader ?? '').trim() || null;
  return p;
}

// Master-table cell: the first few routes of one endpoint (a filtered enumeration with a small MaxResults)
// plus "+N" from TotalRecords, so the table never loads every route.
function EndpointRoutesCell({ apiClient, identifier, reloadKey, t }) {
  const [state, setState] = useState(null);
  useEffect(() => {
    let cancelled = false;
    apiClient
      .enumerateRoutes({ filters: { endpoint: identifier }, maxResults: ROUTES_PREVIEW, ordering: 'NameAscending' })
      .then((result) => {
        if (!cancelled) setState(result);
      })
      .catch(() => {
        if (!cancelled) setState({ objects: [], totalRecords: 0, failed: true });
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient, identifier, reloadKey]);

  if (!state) {
    return (
      <span className="ep-muted" title={t('endpoints.routesLoadingTip')}>
        …
      </span>
    );
  }
  const rowRoutes = state.objects || [];
  if (rowRoutes.length === 0) {
    return (
      <span className="ep-muted" title={state.failed ? t('endpoints.routesLoadErrorTip') : t('endpoints.routesNoneTip')}>
        {state.failed ? '—' : t('common.none')}
      </span>
    );
  }
  const more = Math.max(0, (state.totalRecords || 0) - rowRoutes.length);
  return (
    <div className="ep-routes-cell">
      {rowRoutes.map((r) => (
        <div className="ep-route-line" key={r.id}>
          <MethodBadge method={r.httpMethod} title={t('endpoints.methodBadgeTip', { method: r.httpMethod })} />
          <code className="ep-code" title={routePatternTip(t, r.urlPattern)}>{r.urlPattern}</code>
          <CatchAllBadge pattern={r.urlPattern} />
          {r.requiresAuthentication && (
            <span className="ep-route-auth" role="img" aria-label={t('endpoints.authRequired')} title={t('endpoints.authRequiredTip')}>
              <Icons.Shield size={12} aria-hidden="true" />
            </span>
          )}
        </div>
      ))}
      {more > 0 && (
        <span className="ep-muted" title={t('endpoints.moreRoutesTip', { count: more })}>
          +{more}
        </span>
      )}
    </div>
  );
}

EndpointRoutesCell.propTypes = {
  apiClient: PropTypes.object.isRequired,
  identifier: PropTypes.string.isRequired,
  reloadKey: PropTypes.number,
  t: PropTypes.func.isRequired,
};

function policyBadgesTip(t, endpoint) {
  const badges = activePolicyBadges(endpoint);
  if (badges.length === 0) return t('endpoints.policiesNoneTip');
  return t('endpoints.policiesCellTip', {
    list: badges
      .map((b) => {
        const tip =
          b.key === 'match'
            ? t('endpoints.policyBadgeTip.match', { summary: endpointMatchSummary(endpoint, t) })
            : t(`endpoints.policyBadgeTip.${b.key}`);
        return `${t(`policies.badges.${b.key}`)}: ${tip}`;
      })
      .join('\n'),
  });
}

function EndpointsView() {
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const { t } = useTranslation();
  const fmt = useFormatters();
  const location = useLocation();
  const endpointsLookup = useMemo(() => endpointLookup(apiClient), [apiClient]);
  const originsLookup = useMemo(() => originLookup(apiClient), [apiClient]);

  // HTTP listeners this server runs (GET /listeners, Type Http), for the endpoint listener picker. Null
  // when the listeners cannot be read; the picker then takes typed IDs only.
  const [httpListeners, setHttpListeners] = useState(null);
  useEffect(() => {
    let cancelled = false;
    Promise.resolve(apiClient.enumerateListeners ? apiClient.enumerateListeners({ maxResults: MAX_RESULTS_CEILING }) : null)
      .then((result) => {
        if (!cancelled) setHttpListeners(httpListenersFromEnumeration(result));
      })
      .catch(() => {
        if (!cancelled) setHttpListeners(null);
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient]);

  // ---- Master list (server-paged) ----
  const table = useServerTable({
    tableKey: 'endpoints',
    errorMessage: t('endpoints.loadError'),
    fetchPage: (query) => apiClient.enumerateEndpoints(query),
  });
  const [routesReloadKey, setRoutesReloadKey] = useState(0);
  const loadEndpoints = useCallback(() => {
    clearLookupCache(apiClient, 'endpoint');
    table.reload();
    setRoutesReloadKey((n) => n + 1);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [apiClient, table.reload]);

  // ---- Create / edit endpoint modal ----
  const [formOpen, setFormOpen] = useState(false);
  const [editingGuid, setEditingGuid] = useState(null);
  const [form, setForm] = useState(() => endpointToForm(null));
  const [saving, setSaving] = useState(false);
  const [formTab, setFormTab] = useState('general');
  const [formBoundOrigins, setFormBoundOrigins] = useState(null);
  const [formRoutes, setFormRoutes] = useState(undefined);
  const [formErrors, setFormErrors] = useState([]);
  const [formServerError, setFormServerError] = useState(null);

  // ---- JSON + delete ----
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleting, setDeleting] = useState(false);

  // ---- Detail modal ----
  const [detail, setDetail] = useState(null); // the endpoint being inspected
  const [activeTab, setActiveTab] = useState('routes');
  const [boundOrigins, setBoundOrigins] = useState(null);
  const [detailRoutes, setDetailRoutes] = useState(undefined);
  const [settingsForm, setSettingsForm] = useState(() => endpointToForm(null));
  const [savingSettings, setSavingSettings] = useState(false);
  const [settingsErrors, setSettingsErrors] = useState([]);
  const [settingsServerError, setSettingsServerError] = useState(null);
  const [confirmDiscard, setConfirmDiscard] = useState(false);

  // ---- Route / mapping mutations ----
  const [newRoute, setNewRoute] = useState({ httpMethod: 'GET', urlPattern: '/', requiresAuthentication: false });
  const [editingRoute, setEditingRoute] = useState(null); // { id, ... } while editing
  const [deleteRoute, setDeleteRoute] = useState(null);
  const [detachTarget, setDetachTarget] = useState(null);
  const [attachValue, setAttachValue] = useState('');
  const [attachItem, setAttachItem] = useState(null);

  const pendingSelect = useRef(location.state?.selectIdentifier || null);

  // ---- Detail data: routes and origin mappings of the open endpoint, each server-paged ----
  const detailIdentifier = detail?.identifier || '';
  const routesTable = useServerTable({
    tableKey: 'endpointRoutes',
    fetchPage: (query) => apiClient.enumerateRoutes(query),
    filters: { endpoint: detailIdentifier },
    enabled: Boolean(detailIdentifier),
  });
  const mappingsTable = useServerTable({
    tableKey: 'endpointMappings',
    fetchPage: (query) => apiClient.enumerateMappings(query),
    filters: { endpoint: detailIdentifier },
    enabled: Boolean(detailIdentifier),
  });
  const mappingOrigins = useResolved(
    mappingsTable.rows.map((m) => m.originIdentifier),
    originsLookup.resolve
  );

  const refreshBound = useCallback(
    async (identifier) => {
      try {
        setBoundOrigins(await loadBoundOrigins(apiClient, identifier));
      } catch {
        setBoundOrigins(null);
      }
      try {
        setDetailRoutes(await loadEndpointRoutes(apiClient, identifier));
      } catch {
        setDetailRoutes(null);
      }
    },
    [apiClient]
  );

  const loadDetailData = useCallback(
    (identifier) => {
      routesTable.reload();
      mappingsTable.reload();
      refreshBound(identifier);
      setRoutesReloadKey((n) => n + 1);
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [routesTable.reload, mappingsTable.reload, refreshBound]
  );

  const openDetail = useCallback(
    (endpoint) => {
      setDetail(endpoint);
      setActiveTab('routes');
      setSettingsForm(endpointToForm(endpoint));
      setSettingsErrors([]);
      setSettingsServerError(null);
      setNewRoute({ httpMethod: 'GET', urlPattern: '/', requiresAuthentication: false });
      setEditingRoute(null);
      setAttachValue('');
      setAttachItem(null);
      setBoundOrigins(null);
      setDetailRoutes(undefined);
      refreshBound(endpoint.identifier);
    },
    [refreshBound]
  );

  // Deep-link: open an endpoint by identifier passed via router state (resolved with one exact lookup,
  // whatever page it is on).
  useEffect(() => {
    const wanted = pendingSelect.current;
    if (!wanted) return;
    pendingSelect.current = null;
    Promise.resolve(endpointsLookup.resolve(wanted))
      .then((match) => {
        if (match) openDetail(match);
      })
      .catch(() => {});
  }, [endpointsLookup, openDetail]);

  // ---- Endpoint create / edit ----
  const resetFormState = () => {
    setFormTab('general');
    setFormErrors([]);
    setFormServerError(null);
  };

  const openCreate = () => {
    setEditingGuid(null);
    setForm(endpointToForm(null));
    setFormBoundOrigins(null);
    setFormRoutes(undefined);
    resetFormState();
    setFormOpen(true);
  };

  const openEdit = (endpoint) => {
    setEditingGuid(endpoint.guid);
    setForm(endpointToForm(endpoint));
    setFormBoundOrigins(null);
    setFormRoutes(undefined);
    resetFormState();
    setFormOpen(true);
    // Pinning rules may only target origins bound to the endpoint; load them for the origin picker.
    loadBoundOrigins(apiClient, endpoint.identifier)
      .then(setFormBoundOrigins)
      .catch(() => setFormBoundOrigins(null));
    loadEndpointRoutes(apiClient, endpoint.identifier)
      .then(setFormRoutes)
      .catch(() => setFormRoutes(null));
  };

  // Duplicate: the create form filled from an existing endpoint, without its GUID, identifier, or creation
  // time. Routes and origin mappings belong to the endpoint and are not copied.
  const openDuplicate = (endpoint) => {
    const { guid: _guid, id: _id, createdUtc: _created, ...rest } = endpoint;
    setEditingGuid(null);
    setForm({ ...endpointToForm(rest), identifier: '' });
    setFormBoundOrigins(null);
    setFormRoutes(undefined);
    resetFormState();
    setFormOpen(true);
  };

  const submitForm = async (e) => {
    e.preventDefault();
    const generalProblems = validateEndpointGeneral(form, t);
    const policyProblems = validateEndpointPolicies(form, t, editingGuid ? formBoundOrigins : null);
    const documentationProblems = validateDocumentation(form.openApiDocumentation, t);
    const problems = [...generalProblems, ...policyProblems, ...documentationProblems];
    setFormErrors(problems);
    setFormServerError(null);
    if (problems.length > 0) {
      if (generalProblems.length > 0) setFormTab('general');
      else setFormTab(policyProblems.length > 0 ? 'policies' : 'documentation');
      return;
    }
    setSaving(true);
    try {
      const payload = buildEndpointSavePayload(form);
      if (editingGuid) {
        const detached = isStaticEndpoint(payload) ? await detachAllMappings(apiClient, payload.identifier) : 0;
        await apiClient.updateEndpoint(editingGuid, payload);
        showSuccess(detached > 0 ? t('endpoints.updatedDetached', { number: detached }) : t('endpoints.updated'));
      } else {
        await apiClient.createEndpoint(payload);
        showSuccess(t('endpoints.created'));
      }
      setFormOpen(false);
      loadEndpoints();
    } catch (err) {
      setFormServerError(err.message || t('endpoints.saveError'));
      showError((t('endpoints.saveError')) + ': ' + (err.message || ''));
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget) return;
    setDeleting(true);
    try {
      await apiClient.deleteEndpoint(deleteTarget.guid);
      showSuccess(t('endpoints.deleted'));
      setDeleteTarget(null);
      if (detail && detail.guid === deleteTarget.guid) setDetail(null);
      loadEndpoints();
    } catch (err) {
      showError((t('endpoints.deleteError')) + ': ' + (err.message || ''));
    } finally {
      setDeleting(false);
    }
  };

  // ---- Detail: settings ----
  const settingsDirty = useMemo(() => {
    if (!detail) return false;
    return !deepEqual(endpointToForm(detail), settingsForm);
  }, [detail, settingsForm]);

  const resetSettings = () => {
    setSettingsForm(endpointToForm(detail));
    setSettingsErrors([]);
    setSettingsServerError(null);
  };

  const saveSettings = async () => {
    if (!detail) return;
    const problems = [
      ...validateEndpointGeneral(settingsForm, t),
      ...validateEndpointPolicies(settingsForm, t, boundOrigins),
      ...validateDocumentation(settingsForm.openApiDocumentation, t),
    ];
    setSettingsErrors(problems);
    setSettingsServerError(null);
    if (problems.length > 0) return;
    setSavingSettings(true);
    try {
      const payload = buildEndpointSavePayload(settingsForm);
      const detached = isStaticEndpoint(payload) ? await detachAllMappings(apiClient, detail.identifier) : 0;
      const updated = await apiClient.updateEndpoint(detail.guid, payload);
      showSuccess(detached > 0 ? t('endpoints.settingsSavedDetached', { number: detached }) : t('endpoints.settingsSaved'));
      if (detached > 0) loadDetailData(detail.identifier);
      const next = updated || { ...detail, ...payload };
      setDetail(next);
      setSettingsForm(endpointToForm(next));
      table.reload();
    } catch (err) {
      setSettingsServerError(err.message || t('endpoints.saveError'));
      showError((t('endpoints.saveError')) + ': ' + (err.message || ''));
    } finally {
      setSavingSettings(false);
    }
  };

  // Guard the detail modal close when settings are dirty.
  const requestCloseDetail = () => {
    if (settingsDirty) setConfirmDiscard(true);
    else setDetail(null);
  };
  const closeDetailNow = () => {
    setConfirmDiscard(false);
    setDetail(null);
  };

  // ---- Detail: routes ----
  const addRoute = async () => {
    const patternError = routePatternError(t, newRoute.urlPattern);
    if (patternError) {
      showError(patternError);
      return;
    }
    try {
      await apiClient.createRoute({
        endpointIdentifier: detail.identifier,
        endpointGuid: detail.guid,
        httpMethod: newRoute.httpMethod,
        urlPattern: newRoute.urlPattern.trim(),
        requiresAuthentication: newRoute.requiresAuthentication,
      });
      showSuccess(t('endpoints.routeAdded'));
      setNewRoute({ httpMethod: 'GET', urlPattern: '/', requiresAuthentication: false });
      loadDetailData(detail.identifier);
    } catch (err) {
      showError((t('endpoints.routeSaveError')) + ': ' + (err.message || ''));
    }
  };

  const saveRouteEdit = async () => {
    if (!editingRoute) return;
    const patternError = routePatternError(t, editingRoute.urlPattern);
    if (patternError) {
      showError(patternError);
      return;
    }
    try {
      await apiClient.updateRoute(editingRoute.id, {
        endpointIdentifier: detail.identifier,
        endpointGuid: detail.guid,
        httpMethod: editingRoute.httpMethod,
        urlPattern: editingRoute.urlPattern.trim(),
        requiresAuthentication: editingRoute.requiresAuthentication,
        sortOrder: editingRoute.sortOrder,
      });
      showSuccess(t('endpoints.routeUpdated'));
      setEditingRoute(null);
      loadDetailData(detail.identifier);
    } catch (err) {
      showError((t('endpoints.routeSaveError')) + ': ' + (err.message || ''));
    }
  };

  const confirmDeleteRoute = async () => {
    if (!deleteRoute) return;
    try {
      await apiClient.deleteRoute(deleteRoute.id);
      showSuccess(t('endpoints.routeDeleted'));
      setDeleteRoute(null);
      loadDetailData(detail.identifier);
    } catch (err) {
      showError((t('endpoints.routeDeleteError')) + ': ' + (err.message || ''));
    }
  };

  // ---- Detail: origin mappings ----
  const originByIdentifier = (identifier) => mappingOrigins[identifier] || null;

  const attachOrigin = async (originIdentifier, extra = {}) => {
    const origin =
      attachItem && attachItem.identifier === originIdentifier ? attachItem : await originsLookup.resolve(originIdentifier);
    if (!origin) return;
    try {
      await apiClient.createMapping({
        endpointIdentifier: detail.identifier,
        endpointGuid: detail.guid,
        originIdentifier: origin.identifier,
        originGuid: origin.guid,
        weight: Number.isFinite(extra.weight) ? extra.weight : 100,
        priority: Number.isFinite(extra.priority) ? extra.priority : 0,
        canaryHeader: extra.canaryHeader || null,
        canaryValue: extra.canaryValue || null,
      });
      showSuccess(t('endpoints.originAttached'));
      setAttachValue('');
      setAttachItem(null);
      loadDetailData(detail.identifier);
    } catch (err) {
      showError((t('endpoints.attachError')) + ': ' + (err.message || ''));
    }
  };

  const confirmDetach = async () => {
    if (!detachTarget) return;
    try {
      await apiClient.deleteMapping(detachTarget.id);
      showSuccess(t('endpoints.originDetached'));
      setDetachTarget(null);
      loadDetailData(detail.identifier);
    } catch (err) {
      showError((t('endpoints.detachError')) + ': ' + (err.message || ''));
    }
  };

  // ---- Master table columns ----
  const endpointMenuTips = {
    view: t('endpoints.menuViewTip'),
    routes: isAdmin ? t('endpoints.menuEditRoutesTip') : t('endpoints.menuViewRoutesTip'),
    viewJson: t('endpoints.menuJsonTip'),
    edit: t('endpoints.menuEditTip'),
    duplicate: t('endpoints.menuDuplicateTip'),
    delete: t('endpoints.menuDeleteTip'),
  };

  const columns = [
    {
      key: 'identifier',
      label: t('endpoints.identifier'),
      tooltip: t('endpoints.colIdentifierTip'),
      mono: true,
      pinned: true,
      render: (row) => (
        <span className="ep-identifier-cell">
          <CopyableId value={row.identifier} />
          {isSettingsFileEndpoint(row) && <ConfigFilePill tip={t('endpoints.configPillTip')} />}
        </span>
      ),
    },
    {
      key: 'name',
      label: t('endpoints.name'),
      tooltip: t('endpoints.colNameTip'),
      sortField: 'Name',
      render: (row) =>
        row.name ? (
          <span title={t('endpoints.nameCellTip', { name: row.name })}>{row.name}</span>
        ) : (
          <span className="ep-muted" title={t('endpoints.nameEmptyTip')}>—</span>
        ),
    },
    {
      key: 'routes',
      label: t('endpoints.tabRoutes'),
      tooltip: t('endpoints.colRoutesTip'),
      render: (row) => (
        <EndpointRoutesCell apiClient={apiClient} identifier={row.identifier} reloadKey={routesReloadKey} t={t} />
      ),
    },
    {
      key: 'policies',
      label: t('policies.column'),
      tooltip: t('endpoints.colPoliciesTip'),
      render: (row) => (
        <span className="ep-policies-cell" title={policyBadgesTip(t, row)}>
          <PolicyBadges endpoint={row} emptyLabel="—" />
        </span>
      ),
    },
    {
      key: 'loadBalancingMode',
      label: t('endpoints.loadBalancing'),
      tooltip: t('endpoints.colLoadBalancingTip'),
      render: (row) => {
        if (isStaticEndpoint(row)) {
          return (
            <span className="ep-muted" title={t('endpoints.lbNoOriginTip')}>
              —
            </span>
          );
        }
        const key = LB_MODE_KEY[row.loadBalancingMode];
        return (
          <Badge tone="info" title={key ? t(`endpoints.lbTip.${key}`) : t('endpoints.lbUnknownTip')}>
            {key ? t(`endpoints.${key}`) : row.loadBalancingMode || '—'}
          </Badge>
        );
      },
    },
    createdColumn(t, fmt),
    {
      key: 'actions',
      label: '',
      tooltip: t('endpoints.colActionsTip'),
      isAction: true,
      align: 'end',
      render: (row) => {
        // A configuration-file endpoint offers View instead of Edit and no Delete; Duplicate still makes an
        // editable copy.
        const editable = isAdmin && !isSettingsFileEndpoint(row);
        return (
          <ActionMenu
            label={t('endpoints.actionsFor', { name: row.name || row.identifier })}
            items={withItemTips(
              entityActions(t, {
                onView: () => openDetail(row),
                onViewJson: () => setJsonRow(row),
                onEdit: editable ? () => openEdit(row) : null,
                onDuplicate: () => openDuplicate(row),
                onDelete: () => setDeleteTarget(row),
                canEdit: isAdmin,
                canDelete: editable,
                extra: [
                  {
                    key: 'routes',
                    label: editable ? t('endpoints.editRoutes') : t('endpoints.viewRoutes'),
                    icon: <Icons.Route size={16} />,
                    onClick: () => openDetail(row),
                  },
                ],
              }),
              editable || !isAdmin ? endpointMenuTips : { ...endpointMenuTips, routes: t('endpoints.sourceSettingsFileTip') }
            )}
          />
        );
      },
    },
  ];

  // The detail modal is read-only for a configuration-file endpoint, as for a read-only account.
  const detailEditable = isAdmin && !isSettingsFileEndpoint(detail);

  return (
    <div className="view">
      <PageHeader
        title={<span title={t('endpoints.pageTip')}>{t('endpoints.title')}</span>}
        subtitle={t('endpoints.subtitle')}
        actions={
          isAdmin && (
            <button type="button" className="btn btn-primary" onClick={openCreate} title={t('endpoints.addTip')}>
              <Icons.Plus size={16} />
              {t('endpoints.add')}
            </button>
          )
        }
      />

      <ServerDataTable
        table={table}
        onRefresh={loadEndpoints}
        toolbar={<TableSearch {...table.searchProps} title={t('endpoints.searchTip')} />}
        columns={columns}
        rowKey={(row) => row.guid}
        onRowClick={(r) => (isAdmin && !isSettingsFileEndpoint(r) ? openEdit(r) : openDetail(r))}
        emptyMessage={t('endpoints.empty')}
        emptyHint={t('endpoints.emptyHint')}
      />

      {/* Create / edit endpoint */}
      {formOpen && (
        <Modal
          open
          onClose={() => setFormOpen(false)}
          size={formTab === 'documentation' ? 'full' : 'large'}
          title={editingGuid ? t('endpoints.editTitle') : t('endpoints.createTitle')}
          footer={
            <>
              <button
                type="button"
                className="sb-btn sb-btn--ghost"
                onClick={() => setFormOpen(false)}
                disabled={saving}
                title={t('endpoints.cancelFormTip')}
              >
                {t('common.cancel')}
              </button>
              <button
                type="submit"
                form="endpoint-form"
                className="sb-btn sb-btn--primary"
                disabled={saving}
                title={editingGuid ? t('endpoints.updateTip') : t('endpoints.createTip')}
              >
                {saving ? t('common.saving') : editingGuid ? t('common.update') : t('common.create')}
              </button>
            </>
          }
        >
          <form id="endpoint-form" onSubmit={submitForm}>
            <Segmented
              className="ep-tabs"
              ariaLabel={editingGuid ? t('endpoints.editTitle') : t('endpoints.createTitle')}
              value={formTab}
              onChange={setFormTab}
              options={[
                { value: 'general', label: t('policies.general'), title: t('endpoints.tabGeneralTip') },
                { value: 'policies', label: t('policies.tab'), title: t('endpoints.tabPoliciesTip') },
                { value: 'documentation', label: t('apiDocs.tab'), title: t('apiDocs.tabTip') },
              ]}
            />
            {formTab === 'documentation' && (
              <EndpointDocumentationEditor
                value={form.openApiDocumentation}
                onChange={(v) => setForm((prev) => ({ ...prev, openApiDocumentation: v }))}
                routes={formRoutes}
                canAdd={!editingGuid}
              />
            )}
            {formTab === 'general' && (
              <>
                <EndpointFormFields
                  form={form}
                  setForm={setForm}
                  disableIdentifier={!!editingGuid}
                  t={t}
                  listeners={httpListeners}
                  boundOriginCount={editingGuid && Array.isArray(formBoundOrigins) ? formBoundOrigins.length : 0}
                />
                {!editingGuid && (
                  <p className="form-hint" title={t('endpoints.createHintTip')}>
                    {t('endpoints.createHint')}
                  </p>
                )}
              </>
            )}
            {formTab === 'policies' && (
              <EndpointPolicyEditor
                form={form}
                setForm={setForm}
                boundOrigins={editingGuid ? formBoundOrigins : null}
                apiClient={apiClient}
              />
            )}
            <div className="ep-form-messages">
              <ValidationList title={t('policies.validationTitle')} errors={formErrors} />
              {formServerError && (
                <ValidationList title={t('policies.serverError')} errors={[formServerError]} />
              )}
            </div>
          </form>
        </Modal>
      )}

      {/* Detail modal */}
      {detail && (
        <Modal
          open
          onClose={requestCloseDetail}
          size={activeTab === 'documentation' ? 'full' : 'xl'}
          title={detail.name || detail.identifier}
          subtitle={
            <span className="ep-detail-subtitle">
              <CopyableId value={detail.identifier} />
              {isSettingsFileEndpoint(detail) && <ConfigFilePill tip={t('endpoints.configPillTip')} />}
              <span className="ep-policies-cell" title={policyBadgesTip(t, detail)}>
                <PolicyBadges endpoint={detail} />
              </span>
            </span>
          }
          footer={
            <>
              {/* Settings and policy edits are saved from the footer so Save is always visible; the
                  unsaved-changes notice stays on every tab, because the edits survive tab switches. */}
              {detailEditable && settingsDirty && (
                <span className="sb-modal__footer-status" role="status" title={t('endpoints.unsavedChangesTip')}>
                  {t('endpoints.unsavedChanges')}
                </span>
              )}
              <button
                type="button"
                className="sb-btn sb-btn--ghost"
                onClick={requestCloseDetail}
                disabled={savingSettings}
                title={t('endpoints.closeDetailTip')}
              >
                {t('common.close')}
              </button>
              {detailEditable && (settingsDirty || SETTINGS_TABS.includes(activeTab)) && (
                <>
                  <button
                    type="button"
                    className="sb-btn sb-btn--ghost"
                    onClick={resetSettings}
                    disabled={savingSettings || !settingsDirty}
                    title={t('endpoints.resetTip')}
                  >
                    {t('endpoints.reset')}
                  </button>
                  <button
                    type="button"
                    className="sb-btn sb-btn--primary"
                    onClick={saveSettings}
                    disabled={savingSettings || !settingsDirty}
                    title={t('endpoints.saveSettingsTip')}
                  >
                    {savingSettings ? t('common.saving') : t('common.save')}
                  </button>
                </>
              )}
            </>
          }
        >
          {isSettingsFileEndpoint(detail) && (
            <p className="form-hint" role="note" title={t('endpoints.sourceSettingsFileTip')}>
              {t('endpoints.settingsFileNotice')}
            </p>
          )}
          <Segmented
            className="ep-tabs"
            ariaLabel={t('endpoints.title')}
            value={activeTab}
            onChange={setActiveTab}
            options={[
              { value: 'routes', label: `${t('endpoints.tabRoutes')} (${fmt.number(routesTable.total)})`, title: t('endpoints.tabRoutesTip') },
              // An endpoint that answers without an origin has no Origins tab, unless mappings are left over to remove.
              ...(isStaticEndpoint(detail) && !(mappingsTable.total > 0)
                ? []
                : [{ value: 'origins', label: `${t('endpoints.tabOrigins')} (${fmt.number(mappingsTable.total)})`, title: t('endpoints.tabOriginsTip') }]),
              { value: 'settings', label: t('endpoints.tabSettings'), title: t('endpoints.tabSettingsTip') },
              { value: 'policies', label: t('policies.tab'), title: t('endpoints.tabPoliciesTip') },
              { value: 'documentation', label: t('apiDocs.tab'), title: t('apiDocs.tabTip') },
              { value: 'analytics', label: t('analyticsSurfaces.entity.tab'), title: t('analyticsSurfaces.entity.tabEndpointTip') },
            ]}
          />

          <div className="ep-tabpanel">
            {activeTab === 'analytics' && <EntityAnalytics kind="endpoint" identifier={detail.identifier} />}

            {activeTab === 'routes' && (
              <RoutesTab
                t={t}
                isAdmin={detailEditable}
                routesTable={routesTable}
                newRoute={newRoute}
                setNewRoute={setNewRoute}
                onAddRoute={addRoute}
                editingRoute={editingRoute}
                setEditingRoute={setEditingRoute}
                onSaveRouteEdit={saveRouteEdit}
                onDeleteRoute={setDeleteRoute}
              />
            )}

            {activeTab === 'origins' && (
              <OriginsTab
                t={t}
                isAdmin={detailEditable}
                mappingsTable={mappingsTable}
                originByIdentifier={originByIdentifier}
                originsLookup={originsLookup}
                boundOrigins={boundOrigins}
                attachValue={attachValue}
                setAttachValue={(identifier, item) => {
                  setAttachValue(identifier);
                  setAttachItem(item || null);
                }}
                onAttach={attachOrigin}
                onDetach={setDetachTarget}
                staticEndpoint={isStaticEndpoint(detail)}
              />
            )}

            {SETTINGS_TABS.includes(activeTab) && (
              <div className="ep-settings">
                {activeTab === 'settings' && (
                  <EndpointFormFields
                    form={settingsForm}
                    setForm={setSettingsForm}
                    disableIdentifier
                    readOnly={!detailEditable}
                    t={t}
                    idPrefix="ep-settings"
                    listeners={httpListeners}
                    boundOriginCount={Array.isArray(boundOrigins) ? boundOrigins.length : mappingsTable.total || 0}
                  />
                )}
                {activeTab === 'documentation' && (
                  <EndpointDocumentationEditor
                    value={settingsForm.openApiDocumentation}
                    onChange={(v) => setSettingsForm((prev) => ({ ...prev, openApiDocumentation: v }))}
                    routes={detailRoutes}
                    readOnly={!detailEditable}
                  />
                )}
                {activeTab === 'policies' && (
                  <EndpointPolicyEditor
                    form={settingsForm}
                    setForm={setSettingsForm}
                    readOnly={!detailEditable}
                    boundOrigins={boundOrigins}
                    apiClient={apiClient}
                  />
                )}
                <ValidationList title={t('policies.validationTitle')} errors={settingsErrors} />
                {settingsServerError && (
                  <ValidationList title={t('policies.serverError')} errors={[settingsServerError]} />
                )}
              </div>
            )}
          </div>
        </Modal>
      )}

      {/* JSON viewer */}
      {jsonRow && (
        <JsonViewerModal
          open
          onClose={() => setJsonRow(null)}
          data={jsonRow}
          id={jsonRow.identifier}
          title={t('endpoints.viewTitle')}
        />
      )}

      {/* Delete endpoint */}
      <ConfirmModal
        open={!!deleteTarget}
        onCancel={() => setDeleteTarget(null)}
        onConfirm={confirmDelete}
        title={t('endpoints.deleteTitle')}
        message={t('endpoints.deleteMessage', { name: deleteTarget?.name || deleteTarget?.identifier || '' })}
        variant="danger"
        confirmLabel={t('common.delete')}
        busy={deleting}
      />

      {/* Delete route */}
      <ConfirmModal
        open={!!deleteRoute}
        onCancel={() => setDeleteRoute(null)}
        onConfirm={confirmDeleteRoute}
        title={t('endpoints.deleteRouteTitle')}
        message={t('endpoints.deleteRouteMessage', {
          route: deleteRoute ? `${deleteRoute.httpMethod || 'ANY'} ${deleteRoute.urlPattern}` : '',
        })}
        variant="danger"
        confirmLabel={t('common.delete')}
      />

      {/* Detach origin */}
      <ConfirmModal
        open={!!detachTarget}
        onCancel={() => setDetachTarget(null)}
        onConfirm={confirmDetach}
        title={t('endpoints.detachTitle')}
        message={t('endpoints.detachMessage', {
          name: detachTarget
            ? originByIdentifier(detachTarget.originIdentifier)?.name || detachTarget.originIdentifier
            : '',
        })}
        variant="danger"
        confirmLabel={t('endpoints.detach')}
      />

      {/* Discard unsaved settings */}
      <ConfirmModal
        open={confirmDiscard}
        onCancel={() => setConfirmDiscard(false)}
        onConfirm={closeDetailNow}
        title={t('endpoints.discardTitle')}
        message={t('endpoints.discardMessage')}
        variant="warning"
        confirmLabel={t('endpoints.discard')}
      />
    </div>
  );
}

// ---------------------------------------------------------------------------
// Hash load balancing key (LoadBalancingKey, 7.4.0): where the key comes from and the mode for requests without it.
function HashKeyFields({ form, set, id, readOnly, t }) {
  const key = { keySource: 'ClientIp', keyName: null, fallback: 'RoundRobin', ...(form.loadBalancingKey || {}) };
  const setKey = (patch) => set({ loadBalancingKey: { ...key, ...patch } });
  const needsName = KEY_SOURCES_NEEDING_NAME.includes(key.keySource);
  return (
    <div className="form-row">
      <div className="form-group">
        <label className="form-label" htmlFor={id('lb-key-source')} title={t('endpoints.lbKeySourceTip')}>
          {t('endpoints.lbKeySource')}
        </label>
        <select
          id={id('lb-key-source')}
          className="form-input"
          value={key.keySource}
          onChange={(e) => setKey({ keySource: e.target.value })}
          disabled={readOnly}
          title={t('endpoints.lbKeySourceTip')}
        >
          {LB_KEY_SOURCES.map((s) => (
            <option key={s} value={s} title={t(`policies.keySourceTips.${s}`)}>
              {t(`policies.keySources.${s}`)}
            </option>
          ))}
        </select>
      </div>
      <TextField
        id={id('lb-key-name')}
        label={t('endpoints.lbKeyName')}
        tip={t('endpoints.lbKeyNameTip')}
        value={needsName ? key.keyName ?? '' : ''}
        onChange={(v) => setKey({ keyName: v })}
        disabled={readOnly || !needsName}
        placeholder={needsName ? 'x-tenant-id' : ''}
        mono
      />
      <div className="form-group">
        <label className="form-label" htmlFor={id('lb-fallback')} title={t('endpoints.lbFallbackTip')}>
          {t('endpoints.lbFallback')}
        </label>
        <select
          id={id('lb-fallback')}
          className="form-input"
          value={key.fallback}
          onChange={(e) => setKey({ fallback: e.target.value })}
          disabled={readOnly}
          title={t('endpoints.lbFallbackTip')}
        >
          {LB_FALLBACK_MODES.map((mode) => (
            <option key={mode} value={mode} title={t(`endpoints.lbTip.${LB_MODE_KEY[mode]}`)}>
              {t(`endpoints.${LB_MODE_KEY[mode]}`)}
            </option>
          ))}
        </select>
      </div>
    </div>
  );
}

HashKeyFields.propTypes = {
  form: PropTypes.object.isRequired,
  set: PropTypes.func.isRequired,
  id: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
};

// ---------------------------------------------------------------------------
// Shared endpoint field set (create modal + settings tab).
function EndpointFormFields({ form, setForm, disableIdentifier = false, readOnly = false, t, idPrefix = 'ep', listeners = null, boundOriginCount = 0 }) {
  const set = (patch) => setForm((prev) => ({ ...prev, ...patch }));
  const action = form.action || 'Proxy';
  const proxy = action === 'Proxy';
  const id = (name) => `${idPrefix}-${name}`;
  const bind = (key) => ({ value: form[key], onChange: (v) => set({ [key]: v }), disabled: readOnly });
  const check = (key) => ({ checked: form[key], onChange: (v) => set({ [key]: v }), disabled: readOnly });
  return (
    <>
      <div className="form-row">
        <TextField
          id={id('identifier')}
          label={t('endpoints.identifier')}
          tip={t('endpoints.identifierTip')}
          value={form.identifier}
          onChange={(v) => set({ identifier: v })}
          disabled={disableIdentifier || readOnly}
          required
          mono
          placeholder="my-api"
        />
        <TextField
          id={id('name')}
          label={t('endpoints.name')}
          tip={t('endpoints.nameTip')}
          placeholder={t('endpoints.namePlaceholder')}
          {...bind('name')}
        />
      </div>

      <h4 className="ep-form-section" title={t('endpoints.sectionActionTip')}>
        {t('endpoints.sectionAction')}
      </h4>
      <div className="form-row">
        <EndpointActionSelect value={action} readOnly={readOnly} onChange={(v) => setForm((prev) => withEndpointAction(prev, v))} />
      </div>
      {!proxy && (
        <p className="form-hint ep-action-note" role="note" data-testid="endpoint-action-note">
          {t('endpoints.actionNoOrigins')}
        </p>
      )}
      {!proxy && boundOriginCount > 0 && (
        <p className="form-hint ep-warning ep-action-note" role="alert" data-testid="endpoint-action-detach">
          {t('endpoints.actionDetachWarning', { number: boundOriginCount })}
        </p>
      )}
      {action === 'Respond' && (
        <StaticResponseFields value={form.respond} readOnly={readOnly} onChange={(v) => set({ respond: v })} testId={id('respond')} />
      )}
      {action === 'Redirect' && (
        <RedirectFields value={form.redirect} readOnly={readOnly} onChange={(v) => set({ redirect: v })} testId={id('redirect')} />
      )}

      <h4 className="ep-form-section" title={t('endpoints.sectionRoutingTip')}>
        {t(proxy ? 'endpoints.sectionRouting' : 'endpoints.sectionRoutingNoOrigin')}
      </h4>
      {proxy && (
        <>
          <div className="form-row">
            <div className="form-group">
              <label className="form-label" htmlFor={id('lb')} title={t('endpoints.loadBalancingTip')}>
                {t('endpoints.loadBalancing')}
              </label>
              <select
                id={id('lb')}
                className="form-input"
                value={form.loadBalancingMode}
                onChange={(e) => set({ loadBalancingMode: e.target.value })}
                disabled={readOnly}
                title={
                  LB_MODE_KEY[form.loadBalancingMode]
                    ? `${t('endpoints.loadBalancingTip')}\n\n${t(`endpoints.lbTip.${LB_MODE_KEY[form.loadBalancingMode]}`)}`
                    : t('endpoints.loadBalancingTip')
                }
              >
                {LB_MODES.map((mode) => (
                  <option key={mode} value={mode} title={t(`endpoints.lbTip.${LB_MODE_KEY[mode]}`)}>
                    {t(`endpoints.${LB_MODE_KEY[mode]}`)}
                  </option>
                ))}
                {!LB_MODE_KEY[form.loadBalancingMode] && form.loadBalancingMode && (
                  <option value={form.loadBalancingMode} title={t('endpoints.lbUnknownTip')}>
                    {form.loadBalancingMode}
                  </option>
                )}
              </select>
            </div>
            <NumberField
              id={id('timeout')}
              label={t('endpoints.timeoutMs')}
              tip={t('endpoints.timeoutMsTip')}
              min={0}
              max={INT_MAX}
              {...bind('timeoutMs')}
            />
          </div>
          {form.loadBalancingMode === 'Hash' && <HashKeyFields form={form} set={set} id={id} readOnly={readOnly} t={t} />}

          <div className="form-row">
            <NumberField
              id={id('retries')}
              label={t('endpoints.maxRetries')}
              tip={t('endpoints.maxRetriesTip')}
              min={0}
              max={10}
              hint={t('endpoints.maxRetriesHint')}
              {...bind('maxRetries')}
            />
            <TextField
              id={id('sticky-header')}
              label={t('endpoints.stickySessionHeader')}
              tip={t('endpoints.stickySessionHeaderTip')}
              placeholder={t('endpoints.stickySessionHeaderPlaceholder')}
              hint={t('endpoints.stickySessionHeaderHint')}
              mono
              {...bind('stickySessionHeader')}
              disabled={readOnly || !form.stickySessionEnabled}
            />
          </div>
        </>
      )}
      <EndpointListenersPicker
        value={form.listeners}
        onChange={(v) => set({ listeners: v })}
        available={listeners}
        readOnly={readOnly}
      />
      {proxy && (
        <div className="form-checks">
          <CheckField label={t('endpoints.retryOn5xx')} tip={t('endpoints.retryOn5xxTip')} {...check('retryOn5xx')} />
          <CheckField
            label={t('endpoints.stickySessionEnabled')}
            tip={t('endpoints.stickySessionEnabledTip')}
            {...check('stickySessionEnabled')}
          />
        </div>
      )}

      <h4 className="ep-form-section" title={t('endpoints.sectionRequestTip')}>
        {t('endpoints.sectionRequest')}
      </h4>
      <div className="form-row">
        <NumberField
          id={id('max-body')}
          label={t('endpoints.maxRequestBodySize')}
          tip={t('endpoints.maxRequestBodySizeTip')}
          min={0}
          max={LONG_MAX}
          {...bind('maxRequestBodySize')}
        />
        <TextField
          id={id('auth-header')}
          label={t('endpoints.authContextHeader')}
          tip={t('endpoints.authContextHeaderTip')}
          placeholder="x-sb-auth-context"
          mono
          {...bind('authContextHeader')}
          disabled={readOnly || !form.includeAuthContextHeader}
        />
      </div>
      <div className="form-checks">
        <CheckField
          label={t('endpoints.includeAuthContextHeader')}
          tip={t('endpoints.includeAuthContextHeaderTip')}
          {...check('includeAuthContextHeader')}
        />
        <CheckField
          label={t('endpoints.useGlobalBlockedHeaders')}
          tip={t('endpoints.useGlobalBlockedHeadersTip')}
          {...check('useGlobalBlockedHeaders')}
        />
        <CheckField label={t('endpoints.blockHttp10')} tip={t('endpoints.blockHttp10Tip')} {...check('blockHttp10')} />
        <CheckField label={t('endpoints.preserveHost')} tip={t('endpoints.preserveHostTip')} {...check('preserveHost')} />
        <CheckField
          label={t('endpoints.preservePathDotSegments')}
          tip={t('endpoints.preservePathDotSegmentsTip')}
          {...check('preservePathDotSegments')}
        />
      </div>
      {form.preservePathDotSegments && (
        <p className="form-hint" role="note">
          {t('endpoints.preservePathDotSegmentsWarning')}
        </p>
      )}

      <h4 className="ep-form-section" title={t('endpoints.sectionLoggingTip')}>
        {t('endpoints.sectionLogging')}
      </h4>
      <div className="form-checks">
        <CheckField label={t('endpoints.logRequestFull')} tip={t('endpoints.logRequestFullTip')} {...check('logRequestFull')} />
        <CheckField label={t('endpoints.logRequestBody')} tip={t('endpoints.logRequestBodyTip')} {...check('logRequestBody')} />
        <CheckField label={t('endpoints.logResponseBody')} tip={t('endpoints.logResponseBodyTip')} {...check('logResponseBody')} />
      </div>

      <h4 className="ep-form-section" title={t('endpoints.sectionCaptureTip')}>
        {t('endpoints.sectionCapture')}
      </h4>
      <div className="form-checks">
        <CheckField
          label={t('endpoints.captureRequestHeaders')}
          tip={t('endpoints.captureRequestHeadersTip')}
          {...check('captureRequestHeaders')}
        />
        <CheckField
          label={t('endpoints.captureResponseHeaders')}
          tip={t('endpoints.captureResponseHeadersTip')}
          {...check('captureResponseHeaders')}
        />
        <CheckField
          label={t('endpoints.captureRequestBody')}
          tip={t('endpoints.captureRequestBodyTip')}
          {...check('captureRequestBody')}
        />
        <CheckField
          label={t('endpoints.captureResponseBody')}
          tip={t('endpoints.captureResponseBodyTip')}
          {...check('captureResponseBody')}
        />
      </div>
      <div className="form-row ep-form-row--spaced">
        <NumberField
          id={id('cap-req')}
          label={t('endpoints.maxCaptureRequestBodySize')}
          tip={t('endpoints.maxCaptureRequestBodySizeTip')}
          min={0}
          max={INT_MAX}
          {...bind('maxCaptureRequestBodySize')}
        />
        <NumberField
          id={id('cap-res')}
          label={t('endpoints.maxCaptureResponseBodySize')}
          tip={t('endpoints.maxCaptureResponseBodySizeTip')}
          min={0}
          max={INT_MAX}
          {...bind('maxCaptureResponseBodySize')}
        />
      </div>
    </>
  );
}

EndpointFormFields.propTypes = {
  form: PropTypes.object.isRequired,
  setForm: PropTypes.func.isRequired,
  disableIdentifier: PropTypes.bool,
  readOnly: PropTypes.bool,
  t: PropTypes.func.isRequired,
  idPrefix: PropTypes.string,
  listeners: PropTypes.array,
  boundOriginCount: PropTypes.number,
};

// ---------------------------------------------------------------------------
// Routes tab.
// Right-hand reference for the URL pattern syntax used by routes (and rewrite sources).
function PatternLegend({ t }) {
  const rows = [
    { pattern: '/api/users', label: t('routePattern.legendLiteral'), desc: t('routePattern.legendLiteralDesc') },
    { pattern: '/api/users/{id}', label: t('routePattern.legendParam'), desc: t('routePattern.legendParamDesc') },
    { pattern: '/api/{*rest}', label: t('routePattern.legendCatchAll'), desc: t('routePattern.legendCatchAllDesc') },
  ];
  return (
    <aside className="ep-pattern-legend" aria-label={t('routePattern.legendTitle')}>
      <h3 className="ep-pattern-legend__title" title={t('routePattern.legendTitleTip')}>
        {t('routePattern.legendTitle')}
      </h3>
      <dl className="ep-pattern-legend__list">
        {rows.map((r) => (
          <div className="ep-pattern-legend__item" key={r.pattern}>
            <dt title={r.desc}>
              <code className="ep-code">{r.pattern}</code>
              <span className="ep-pattern-legend__kind">{r.label}</span>
            </dt>
            <dd>{r.desc}</dd>
          </div>
        ))}
      </dl>
      <p className="ep-pattern-legend__note">{t('routePattern.legendPrecedence')}</p>
      <p className="ep-pattern-legend__note">{t('routePattern.legendQuery')}</p>
    </aside>
  );
}

PatternLegend.propTypes = {
  t: PropTypes.func.isRequired,
};

function RoutesTab({
  t,
  isAdmin,
  routesTable,
  newRoute,
  setNewRoute,
  onAddRoute,
  editingRoute,
  setEditingRoute,
  onSaveRouteEdit,
  onDeleteRoute,
}) {
  const [jsonRoute, setJsonRoute] = useState(null);
  const columns = [
    {
      key: 'httpMethod',
      label: t('endpoints.httpMethod'),
      tooltip: t('endpoints.colMethodTip'),
      width: 120,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <select
            className="form-input"
            value={editingRoute.httpMethod}
            onChange={(e) => setEditingRoute({ ...editingRoute, httpMethod: e.target.value })}
            aria-label={t('endpoints.httpMethod')}
            title={t('endpoints.httpMethodTip')}
          >
            {HTTP_METHODS.map((m) => (
              <option key={m} value={m}>
                {m}
              </option>
            ))}
          </select>
        ) : (
          <MethodBadge method={row.httpMethod} title={t('endpoints.methodBadgeTip', { method: row.httpMethod })} />
        ),
    },
    {
      key: 'urlPattern',
      label: t('endpoints.urlPattern'),
      tooltip: t('endpoints.colUrlPatternTip'),
      mono: true,
      pinned: true,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <input
            type="text"
            className="form-input"
            value={editingRoute.urlPattern}
            onChange={(e) => setEditingRoute({ ...editingRoute, urlPattern: e.target.value })}
            aria-label={t('endpoints.urlPattern')}
            title={t('endpoints.urlPatternTip')}
          />
        ) : (
          <span className="ep-route-line">
            <code className="ep-code" title={routePatternTip(t, row.urlPattern)}>{row.urlPattern}</code>
            <CatchAllBadge pattern={row.urlPattern} />
          </span>
        ),
    },
    {
      key: 'requiresAuthentication',
      label: t('endpoints.requiresAuth'),
      tooltip: t('endpoints.colRequiresAuthTip'),
      width: 140,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <label className="form-checkbox" title={t('endpoints.requiresAuthTip')}>
            <input
              type="checkbox"
              checked={editingRoute.requiresAuthentication}
              onChange={(e) => setEditingRoute({ ...editingRoute, requiresAuthentication: e.target.checked })}
              aria-label={t('endpoints.requiresAuth')}
              title={t('endpoints.requiresAuthTip')}
            />
          </label>
        ) : (
          <Badge
            tone={row.requiresAuthentication ? 'success' : 'neutral'}
            title={row.requiresAuthentication ? t('endpoints.authRequiredTip') : t('endpoints.authPublicTip')}
          >
            {row.requiresAuthentication ? t('endpoints.authRequired') : t('endpoints.authPublic')}
          </Badge>
        ),
    },
    {
      key: 'actions',
      label: '',
      tooltip: t('endpoints.colRouteActionsTip'),
      isAction: true,
      align: 'end',
      width: 96,
      render: (row) => {
        if (editingRoute && editingRoute.id === row.id) {
          return (
            <div className="ep-row-actions">
              <button type="button" className="btn btn-primary btn-sm" onClick={onSaveRouteEdit} title={t('endpoints.saveRouteTip')}>
                {t('common.save')}
              </button>
              <button
                type="button"
                className="btn btn-secondary btn-sm"
                onClick={() => setEditingRoute(null)}
                title={t('endpoints.cancelRouteTip')}
              >
                {t('common.cancel')}
              </button>
            </div>
          );
        }
        return (
          <ActionMenu
            label={t('endpoints.routeActionsFor', { route: `${row.httpMethod} ${row.urlPattern}` })}
            items={withItemTips(
              entityActions(t, {
                onViewJson: () => setJsonRoute(row),
                onEdit: () => setEditingRoute({ ...row }),
                onDuplicate: () =>
                  setNewRoute({
                    httpMethod: row.httpMethod || 'GET',
                    urlPattern: row.urlPattern || '/',
                    requiresAuthentication: Boolean(row.requiresAuthentication),
                  }),
                onDelete: () => onDeleteRoute(row),
                canEdit: isAdmin,
                canDelete: isAdmin,
              }),
              {
                viewJson: t('endpoints.menuJsonRouteTip'),
                edit: t('endpoints.menuEditRouteTip'),
                duplicate: t('endpoints.menuDuplicateRouteTip'),
                delete: t('endpoints.menuDeleteRouteTip'),
              }
            )}
          />
        );
      },
    },
  ];

  return (
    <div className="ep-routes-layout">
      <div className="ep-routes-main">
        {isAdmin && (
          <div className="ep-inline-form">
            <select
              className="form-input ep-inline-form__method"
              value={newRoute.httpMethod}
              onChange={(e) => setNewRoute({ ...newRoute, httpMethod: e.target.value })}
              aria-label={t('endpoints.httpMethod')}
              title={t('endpoints.httpMethodTip')}
            >
              {HTTP_METHODS.map((m) => (
                <option key={m} value={m}>
                  {m}
                </option>
              ))}
            </select>
            <input
              type="text"
              className="form-input ep-inline-form__grow"
              placeholder="/api/resource/{id}"
              value={newRoute.urlPattern}
              onChange={(e) => setNewRoute({ ...newRoute, urlPattern: e.target.value })}
              aria-label={t('endpoints.urlPattern')}
              title={t('endpoints.urlPatternTip')}
            />
            <label className="form-checkbox" title={t('endpoints.requiresAuthTip')}>
              <input
                type="checkbox"
                aria-label={t('endpoints.requiresAuth')}
                checked={newRoute.requiresAuthentication}
                onChange={(e) => setNewRoute({ ...newRoute, requiresAuthentication: e.target.checked })}
                title={t('endpoints.requiresAuthTip')}
              />
              {t('endpoints.requiresAuth')}
            </label>
            <button type="button" className="btn btn-primary" onClick={onAddRoute} title={t('endpoints.addRouteTip')}>
              <Icons.Plus size={16} />
              {t('endpoints.addRoute')}
            </button>
          </div>
        )}

        <ServerDataTable
          table={routesTable}
          toolbar={<TableSearch {...routesTable.searchProps} title={t('endpoints.routesSearchTip')} />}
          columns={columns}
          rowKey={(row) => row.id}
          onRowClick={(row) => {
            // Admins edit the route in place; everyone else sees its JSON.
            if (!isAdmin) setJsonRoute(row);
            else if (!editingRoute || editingRoute.id !== row.id) setEditingRoute({ ...row });
          }}
          emptyMessage={t('endpoints.routesEmpty')}
        />
      </div>
      <PatternLegend t={t} />
      {jsonRoute && (
        <JsonViewerModal
          open
          onClose={() => setJsonRoute(null)}
          data={jsonRoute}
          id={jsonRoute.id != null ? String(jsonRoute.id) : undefined}
          title={t('endpoints.routeJsonTitle')}
        />
      )}
    </div>
  );
}

RoutesTab.propTypes = {
  t: PropTypes.func.isRequired,
  isAdmin: PropTypes.bool,
  routesTable: PropTypes.object.isRequired,
  newRoute: PropTypes.object.isRequired,
  setNewRoute: PropTypes.func.isRequired,
  onAddRoute: PropTypes.func.isRequired,
  editingRoute: PropTypes.object,
  setEditingRoute: PropTypes.func.isRequired,
  onSaveRouteEdit: PropTypes.func.isRequired,
  onDeleteRoute: PropTypes.func.isRequired,
};

// ---------------------------------------------------------------------------
// Origins tab.
function OriginsTab({
  t,
  isAdmin,
  mappingsTable,
  originByIdentifier,
  originsLookup,
  boundOrigins,
  attachValue,
  setAttachValue,
  onAttach,
  onDetach,
  staticEndpoint = false,
}) {
  const [jsonMapping, setJsonMapping] = useState(null);
  // Per-mapping routing parameters for the origin being attached.
  const [attachWeight, setAttachWeight] = useState(100);
  const [attachPriority, setAttachPriority] = useState(0);
  const [attachCanaryHeader, setAttachCanaryHeader] = useState('');
  const [attachCanaryValue, setAttachCanaryValue] = useState('');

  const resetAttachParams = () => {
    setAttachWeight(100);
    setAttachPriority(0);
    setAttachCanaryHeader('');
    setAttachCanaryValue('');
  };

  const columns = [
    {
      key: 'originIdentifier',
      label: t('endpoints.origin'),
      tooltip: t('endpoints.colOriginTip'),
      mono: true,
      render: (row) => <CopyableId value={row.originIdentifier} />,
    },
    {
      key: 'name',
      label: t('endpoints.name'),
      tooltip: t('endpoints.colOriginNameTip'),
      render: (row) => {
        const o = originByIdentifier(row.originIdentifier);
        if (!o) {
          return (
            <span className="ep-muted" title={t('endpoints.originMissingTip')}>
              {t('common.none')}
            </span>
          );
        }
        return o.name ? (
          <span className="ep-origin-name">{o.name}</span>
        ) : (
          <span className="ep-muted" title={t('endpoints.nameEmptyTip')}>{t('common.none')}</span>
        );
      },
    },
    {
      key: 'host',
      label: t('origins.hostname'),
      tooltip: t('endpoints.colOriginHostTip'),
      render: (row) => {
        const o = originByIdentifier(row.originIdentifier);
        if (!o) return <span className="ep-muted" title={t('endpoints.originMissingTip')}>—</span>;
        return (
          <code
            className="ep-code"
            title={t('endpoints.originHostCellTip', { url: `${o.ssl ? 'https' : 'http'}://${o.hostname}:${o.port}` })}
          >
            {o.hostname}:{o.port}
          </code>
        );
      },
    },
    {
      key: 'weight',
      label: t('endpoints.weight'),
      tooltip: t('endpoints.weightTip'),
      align: 'end',
      render: (row) =>
        row.weight === 0 ? (
          <Badge tone="warning" title={t('endpoints.drainedTip')}>
            {t('endpoints.drained')}
          </Badge>
        ) : (
          <span title={t('endpoints.weightCellTip', { weight: row.weight ?? 100 })}>{row.weight ?? 100}</span>
        ),
    },
    {
      key: 'priority',
      label: t('endpoints.priority'),
      tooltip: t('endpoints.priorityTip'),
      align: 'end',
      render: (row) => (
        <span title={t('endpoints.priorityCellTip', { priority: row.priority ?? 0 })}>{row.priority ?? 0}</span>
      ),
    },
    {
      key: 'canary',
      label: t('endpoints.canary'),
      tooltip: t('endpoints.colCanaryTip'),
      render: (row) =>
        row.canaryHeader ? (
          <code
            className="ep-code"
            title={t('endpoints.canaryCellTip', { header: row.canaryHeader, value: row.canaryValue ?? '' })}
          >
            {row.canaryHeader}={row.canaryValue}
          </code>
        ) : (
          <span className="ep-muted" title={t('endpoints.canaryNoneTip')}>—</span>
        ),
    },
    {
      key: 'actions',
      label: '',
      tooltip: t('endpoints.colMappingActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('endpoints.mappingActionsFor', { name: row.originIdentifier })}
          items={withItemTips(
            entityActions(t, {
              onViewJson: () => setJsonMapping(row),
              onDelete: () => onDetach(row),
              canDelete: isAdmin,
            }).map((item) => (item.key === 'delete' ? { ...item, label: t('endpoints.detach') } : item)),
            { viewJson: t('endpoints.menuJsonMappingTip'), delete: t('endpoints.detachTip') }
          )}
        />
      ),
    },
  ];

  const submitAttach = () => {
    if (!attachValue) return;
    onAttach(attachValue, {
      weight: attachWeight,
      priority: attachPriority,
      canaryHeader: attachCanaryHeader.trim() || null,
      canaryValue: attachCanaryValue.trim() || null,
    });
    resetAttachParams();
  };

  return (
    <div>
      {staticEndpoint && (
        <p className="form-hint ep-warning" role="note" data-testid="origins-static-note">
          {t('endpoints.originsStaticNote')}
        </p>
      )}
      {isAdmin && !staticEndpoint && (
        <div className="ep-attach">
          <div className="ep-inline-form">
            <EntityLookup
              className="ep-inline-form__grow"
              value={attachValue}
              onChange={(identifier, item) => setAttachValue(identifier, item)}
              fetchPage={originsLookup.fetchPage}
              resolve={originsLookup.resolve}
              getValue={originsLookup.getValue}
              getLabel={originsLookup.getLabel}
              getDetail={originsLookup.getDetail}
              isOptionDisabled={(o) => Array.isArray(boundOrigins) && boundOrigins.includes(o.identifier)}
              getOptionTip={(o) =>
                Array.isArray(boundOrigins) && boundOrigins.includes(o.identifier)
                  ? t('endpoints.originAlreadyMappedTip', { name: o.name || o.identifier })
                  : t('endpoints.originOptionTip', { name: o.name || o.identifier })
              }
              placeholder={t('endpoints.selectOrigin')}
              ariaLabel={t('endpoints.selectOrigin')}
              title={t('endpoints.selectOriginTip')}
            />
            {/* UT-12: each mapping input has a visible label, which is also its accessible name. */}
            <label className="ep-attach__field ep-attach__field--num" title={t('endpoints.weightTip')}>
              <span className="ep-attach__label">{t('endpoints.weight')}</span>
              <input
                type="number"
                className="form-input ep-attach__num"
                value={attachWeight}
                min={0}
                max={10000}
                onChange={(e) => setAttachWeight(Math.min(10000, Math.max(0, parseInt(e.target.value, 10) || 0)))}
              />
            </label>
            <label className="ep-attach__field ep-attach__field--num" title={t('endpoints.priorityTip')}>
              <span className="ep-attach__label">{t('endpoints.priority')}</span>
              <input
                type="number"
                className="form-input ep-attach__num"
                value={attachPriority}
                min={0}
                max={1000}
                onChange={(e) => setAttachPriority(Math.min(1000, Math.max(0, parseInt(e.target.value, 10) || 0)))}
              />
            </label>
            <label className="ep-attach__field ep-attach__field--text" title={t('endpoints.canaryHeaderTip')}>
              <span className="ep-attach__label">{t('endpoints.canaryHeader')}</span>
              <input
                type="text"
                className="form-input ep-attach__text"
                value={attachCanaryHeader}
                onChange={(e) => setAttachCanaryHeader(e.target.value)}
                placeholder={t('endpoints.canaryHeaderPlaceholder')}
              />
            </label>
            <label className="ep-attach__field ep-attach__field--text" title={t('endpoints.canaryValueTip')}>
              <span className="ep-attach__label">{t('endpoints.canaryValue')}</span>
              <input
                type="text"
                className="form-input ep-attach__text"
                value={attachCanaryValue}
                onChange={(e) => setAttachCanaryValue(e.target.value)}
                placeholder={t('endpoints.canaryValuePlaceholder')}
              />
            </label>
            <button
              type="button"
              className="btn btn-primary"
              onClick={submitAttach}
              disabled={!attachValue}
              title={attachValue ? t('endpoints.attachOriginTip') : t('endpoints.attachOriginDisabledTip')}
            >
              <Icons.Plus size={16} />
              {t('endpoints.attachOrigin')}
            </button>
          </div>
          <p className="form-hint" title={t('endpoints.mappingParamsHintTip')}>
            {t('endpoints.mappingParamsHint')}
          </p>
        </div>
      )}

      <div title={mappingsTable.total === 0 ? t('endpoints.originsEmptyTip') : undefined}>
        <ServerDataTable
          table={mappingsTable}
          columns={columns}
          rowKey={(row) => row.id}
          onRowClick={(row) => setJsonMapping(row)}
          emptyMessage={t('endpoints.originsEmpty')}
          emptyHint={t('endpoints.originsEmptyHint')}
        />
      </div>
      {jsonMapping && (
        <JsonViewerModal
          open
          onClose={() => setJsonMapping(null)}
          data={jsonMapping}
          id={jsonMapping.id != null ? String(jsonMapping.id) : undefined}
          title={t('endpoints.mappingJsonTitle')}
        />
      )}
    </div>
  );
}

OriginsTab.propTypes = {
  t: PropTypes.func.isRequired,
  isAdmin: PropTypes.bool,
  mappingsTable: PropTypes.object.isRequired,
  originByIdentifier: PropTypes.func.isRequired,
  originsLookup: PropTypes.object.isRequired,
  boundOrigins: PropTypes.arrayOf(PropTypes.string),
  staticEndpoint: PropTypes.bool,
  attachValue: PropTypes.string.isRequired,
  setAttachValue: PropTypes.func.isRequired,
  onAttach: PropTypes.func.isRequired,
  onDetach: PropTypes.func.isRequired,
};

export default EndpointsView;
