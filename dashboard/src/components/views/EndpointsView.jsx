import { useState, useEffect, useMemo, useRef, useCallback } from 'react';
import PropTypes from 'prop-types';
import { useLocation } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import { useTranslation } from 'react-i18next';
import {
  PageHeader,
  DataTable,
  TablePagination,
  ActionMenu,
  entityActions,
  Modal,
  ConfirmModal,
  JsonViewerModal,
  Badge,
  MethodBadge,
  Segmented,
  CopyableId,
  EmptyState,
  Icons,
} from '../ui';
import { routePatternError, isCatchAllPattern } from '../../utils/routePattern';
import {
  normalizeEndpointPolicies,
  buildEndpointPayload,
  validateEndpointPolicies,
  deepEqual,
} from '../../utils/policies';
import EndpointPolicyEditor from '../policies/EndpointPolicyEditor';
import PolicyBadges from '../policies/PolicyBadges';
import { ValidationList } from '../policies/PolicyControls';
import './EndpointsView.css';
import { usePersistentPageSize } from '../../hooks/usePersistentPageSize';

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

const HTTP_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];

const LB_MODES = ['RoundRobin', 'Random', 'LeastConnections', 'PowerOfTwoChoices', 'Weighted', 'LatencyBased'];

// Short i18n key suffix per load-balancing mode; used for both the select options and the table badge.
const LB_MODE_KEY = {
  RoundRobin: 'roundRobin',
  Random: 'random',
  LeastConnections: 'leastConnections',
  PowerOfTwoChoices: 'powerOfTwoChoices',
  Weighted: 'weighted',
  LatencyBased: 'latencyBased',
};

const EMPTY_ENDPOINT = {
  identifier: '',
  name: '',
  loadBalancingMode: 'RoundRobin',
  timeoutMs: 60000,
  blockHttp10: false,
  maxRequestBodySize: 536870912,
  includeAuthContextHeader: false,
  authContextHeader: '',
  useGlobalBlockedHeaders: true,
  stickySessionEnabled: false,
  stickySessionHeader: '',
  maxRetries: 0,
  retryOn5xx: true,
};

// Normalize an endpoint record into the editable form shape. The whole record is kept (policies and
// any fields this dashboard does not edit) so a save round-trips everything; the general fields are
// normalized for the inputs.
export function endpointToForm(e) {
  if (!e) return normalizeEndpointPolicies({ ...EMPTY_ENDPOINT });
  return {
    ...normalizeEndpointPolicies(e),
    identifier: e.identifier || '',
    name: e.name || '',
    loadBalancingMode: e.loadBalancingMode || 'RoundRobin',
    timeoutMs: e.timeoutMs ?? 60000,
    blockHttp10: e.blockHttp10 || false,
    maxRequestBodySize: e.maxRequestBodySize ?? 536870912,
    includeAuthContextHeader: e.includeAuthContextHeader || false,
    authContextHeader: e.authContextHeader || '',
    useGlobalBlockedHeaders: e.useGlobalBlockedHeaders !== false,
    stickySessionEnabled: e.stickySessionEnabled || false,
    stickySessionHeader: e.stickySessionHeader || '',
    maxRetries: e.maxRetries ?? 0,
    retryOn5xx: e.retryOn5xx !== false,
  };
}

function EndpointsView() {
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const { t } = useTranslation();
  const location = useLocation();

  // ---- Master list ----
  const [endpoints, setEndpoints] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [search, setSearch] = useState('');
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = usePersistentPageSize('endpoints', 25);

  // ---- Create / edit endpoint modal ----
  const [formOpen, setFormOpen] = useState(false);
  const [editingGuid, setEditingGuid] = useState(null);
  const [form, setForm] = useState(() => endpointToForm(null));
  const [saving, setSaving] = useState(false);
  const [formTab, setFormTab] = useState('general');
  const [formBoundOrigins, setFormBoundOrigins] = useState(null);
  const [formErrors, setFormErrors] = useState([]);
  const [formServerError, setFormServerError] = useState(null);

  // ---- JSON + delete ----
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleting, setDeleting] = useState(false);

  // ---- Detail modal ----
  const [detail, setDetail] = useState(null); // the endpoint being inspected
  const [activeTab, setActiveTab] = useState('routes');
  const [routes, setRoutes] = useState([]);
  const [mappings, setMappings] = useState([]);
  const [origins, setOrigins] = useState([]);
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

  const pendingSelect = useRef(location.state?.selectIdentifier || null);

  const loadEndpoints = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      // Endpoints carry no routes of their own; fetch routes too so the master table can show the
      // method + URL pattern(s) for each endpoint at a glance.
      const [data, routesData] = await Promise.all([
        apiClient.getEndpoints({ search: search || undefined }),
        apiClient.getRoutes(),
      ]);
      const eps = Array.isArray(data) ? data : [];
      const allRoutes = Array.isArray(routesData) ? routesData : [];
      const byEndpoint = new Map();
      for (const r of allRoutes) {
        if (!byEndpoint.has(r.endpointIdentifier)) byEndpoint.set(r.endpointIdentifier, []);
        byEndpoint.get(r.endpointIdentifier).push(r);
      }
      setEndpoints(eps.map((e) => ({ ...e, routes: byEndpoint.get(e.identifier) || [] })));
    } catch (err) {
      setError(err.message || t('endpoints.loadError'));
    } finally {
      setLoading(false);
    }
  }, [apiClient, search, t]);

  useEffect(() => {
    loadEndpoints();
  }, [loadEndpoints]);

  // ---- Detail data ----
  const loadDetailData = useCallback(
    async (identifier) => {
      try {
        const [routesData, mappingsData, originsData] = await Promise.all([
          apiClient.getRoutes(),
          apiClient.getMappings(),
          apiClient.getOrigins(),
        ]);
        setRoutes((Array.isArray(routesData) ? routesData : []).filter((r) => r.endpointIdentifier === identifier));
        setMappings((Array.isArray(mappingsData) ? mappingsData : []).filter((m) => m.endpointIdentifier === identifier));
        setOrigins(Array.isArray(originsData) ? originsData : []);
      } catch (err) {
        showError(err.message || t('endpoints.loadError'));
      }
    },
    [apiClient, showError, t]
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
      setRoutes([]);
      setMappings([]);
      loadDetailData(endpoint.identifier);
    },
    [loadDetailData]
  );

  // Deep-link: select an endpoint by identifier passed via router state.
  useEffect(() => {
    if (pendingSelect.current && endpoints.length > 0) {
      const match = endpoints.find((e) => e.identifier === pendingSelect.current);
      if (match) openDetail(match);
      pendingSelect.current = null;
    }
  }, [endpoints, openDetail]);

  // ---- Derived list (client-side search + pagination) ----
  const total = endpoints.length;
  const pageRows = useMemo(() => {
    const start = (pageNumber - 1) * pageSize;
    return endpoints.slice(start, start + pageSize);
  }, [endpoints, pageNumber, pageSize]);

  useEffect(() => {
    // Clamp page if the list shrank.
    const pages = Math.max(1, Math.ceil(total / pageSize));
    if (pageNumber > pages) setPageNumber(pages);
  }, [total, pageSize, pageNumber]);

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
    resetFormState();
    setFormOpen(true);
  };

  const openEdit = (endpoint) => {
    setEditingGuid(endpoint.guid);
    setForm(endpointToForm(endpoint));
    setFormBoundOrigins(null);
    resetFormState();
    setFormOpen(true);
    // Pinning rules may only target origins bound to the endpoint; load them for the origin picker.
    apiClient
      .getMappings()
      .then((data) => {
        const list = (Array.isArray(data) ? data : [])
          .filter((m) => m.endpointIdentifier === endpoint.identifier)
          .map((m) => m.originIdentifier);
        setFormBoundOrigins(list);
      })
      .catch(() => setFormBoundOrigins(null));
  };

  const submitForm = async (e) => {
    e.preventDefault();
    if (!String(form.identifier || '').trim()) {
      setFormErrors([t('policies.v.required', { field: t('endpoints.identifier') })]);
      setFormTab('general');
      return;
    }
    const problems = validateEndpointPolicies(form, t, editingGuid ? formBoundOrigins : null);
    setFormErrors(problems);
    setFormServerError(null);
    if (problems.length > 0) {
      setFormTab('policies');
      return;
    }
    setSaving(true);
    try {
      const payload = buildEndpointPayload(form);
      if (editingGuid) {
        await apiClient.updateEndpoint(editingGuid, payload);
        showSuccess(t('endpoints.updated'));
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
    const problems = validateEndpointPolicies(
      settingsForm,
      t,
      mappings.map((m) => m.originIdentifier)
    );
    setSettingsErrors(problems);
    setSettingsServerError(null);
    if (problems.length > 0) return;
    setSavingSettings(true);
    try {
      const payload = buildEndpointPayload(settingsForm);
      const updated = await apiClient.updateEndpoint(detail.guid, payload);
      showSuccess(t('endpoints.settingsSaved'));
      // Routes are attached client-side for the master table; carry them over.
      const next = { ...(updated || { ...detail, ...payload }), routes: detail.routes };
      setDetail(next);
      setSettingsForm(endpointToForm(next));
      setEndpoints((prev) => prev.map((e) => (e.guid === next.guid ? next : e)));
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
  const unmappedOrigins = useMemo(() => {
    const mapped = new Set(mappings.map((m) => m.originIdentifier));
    return origins.filter((o) => !mapped.has(o.identifier));
  }, [origins, mappings]);

  const originByIdentifier = (identifier) => origins.find((o) => o.identifier === identifier);

  const attachOrigin = async (originIdentifier, extra = {}) => {
    const origin = originByIdentifier(originIdentifier);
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
  const columns = [
    {
      key: 'identifier',
      label: t('endpoints.identifier'),
      mono: true,
      sortable: true,
      filterable: true,
      render: (row) => <CopyableId value={row.identifier} />,
    },
    { key: 'name', label: t('endpoints.name'), sortable: true, filterable: true },
    {
      key: 'routes',
      label: t('endpoints.tabRoutes'),
      render: (row) => {
        const rowRoutes = row.routes || [];
        if (rowRoutes.length === 0) return <span className="ep-muted">{t('common.none')}</span>;
        return (
          <div className="ep-routes-cell">
            {rowRoutes.slice(0, 4).map((r) => (
              <div className="ep-route-line" key={r.id}>
                <MethodBadge method={r.httpMethod} />
                <code className="ep-code">{r.urlPattern}</code>
                <CatchAllBadge pattern={r.urlPattern} />
              </div>
            ))}
            {rowRoutes.length > 4 && (
              <span className="ep-muted">+{rowRoutes.length - 4}</span>
            )}
          </div>
        );
      },
    },
    {
      key: 'policies',
      label: t('policies.column'),
      render: (row) => <PolicyBadges endpoint={row} emptyLabel="—" />,
    },
    {
      key: 'loadBalancingMode',
      label: t('endpoints.loadBalancing'),
      sortable: true,
      render: (row) => {
        const key = LB_MODE_KEY[row.loadBalancingMode];
        return <Badge tone="info">{key ? t(`endpoints.${key}`) : row.loadBalancingMode || '—'}</Badge>;
      },
    },
    {
      key: 'actions',
      label: '',
      isAction: true,
      align: 'end',
      render: (row) => (
        <ActionMenu
          items={entityActions(t, {
            onView: () => openDetail(row),
            onViewJson: () => setJsonRow(row),
            onEdit: () => openEdit(row),
            onDelete: () => setDeleteTarget(row),
            canEdit: isAdmin,
            canDelete: isAdmin,
            extra: [
              {
                key: 'routes',
                label: isAdmin ? t('endpoints.editRoutes') : t('endpoints.viewRoutes'),
                icon: <Icons.Route size={16} />,
                onClick: () => openDetail(row),
              },
            ],
          })}
        />
      ),
    },
  ];

  return (
    <div className="view">
      <PageHeader
        title={t('endpoints.title')}
        subtitle={t('endpoints.subtitle')}
        actions={
          isAdmin && (
            <button type="button" className="btn btn-primary" onClick={openCreate}>
              <Icons.Plus size={16} />
              {t('endpoints.add')}
            </button>
          )
        }
      />

      <TablePagination
        total={total}
        pageNumber={pageNumber}
        pageSize={pageSize}
        onPageChange={setPageNumber}
        onPageSizeChange={(s) => {
          setPageSize(s);
          setPageNumber(1);
        }}
        onRefresh={loadEndpoints}
      >
        <div className="ep-search">
          <Icons.Search size={16} className="ep-search__icon" />
          <input
            type="text"
            className="form-input ep-search__input"
            placeholder={t('common.search')}
            value={search}
            onChange={(e) => {
              setSearch(e.target.value);
              setPageNumber(1);
            }}
            aria-label={t('common.search')}
            title={t('endpoints.searchTip')}
          />
        </div>
      </TablePagination>

      <DataTable
        columns={columns}
        rows={pageRows}
        rowKey={(row) => row.guid}
        loading={loading}
        error={error}
        onRetry={loadEndpoints}
        onRowClick={(r) => (isAdmin ? openEdit(r) : openDetail(r))}
        emptyMessage={t('endpoints.empty')}
        emptyHint={t('endpoints.emptyHint')}
      />

      {/* Create / edit endpoint */}
      {formOpen && (
        <Modal
          open
          onClose={() => setFormOpen(false)}
          size="large"
          title={editingGuid ? t('endpoints.editTitle') : t('endpoints.createTitle')}
          footer={
            <>
              <button type="button" className="sb-btn sb-btn--ghost" onClick={() => setFormOpen(false)} disabled={saving}>
                {t('common.cancel')}
              </button>
              <button type="submit" form="endpoint-form" className="sb-btn sb-btn--primary" disabled={saving}>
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
                { value: 'general', label: t('policies.general') },
                { value: 'policies', label: t('policies.tab') },
              ]}
            />
            {formTab === 'general' ? (
              <>
                <EndpointFormFields form={form} setForm={setForm} disableIdentifier={!!editingGuid} t={t} />
                {!editingGuid && <p className="form-hint">{t('endpoints.createHint')}</p>}
              </>
            ) : (
              <EndpointPolicyEditor
                form={form}
                setForm={setForm}
                boundOrigins={editingGuid ? formBoundOrigins : null}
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
          size="xl"
          title={detail.name || detail.identifier}
          subtitle={
            <span className="ep-detail-subtitle">
              <CopyableId value={detail.identifier} />
              <PolicyBadges endpoint={detail} />
            </span>
          }
          footer={
            <button type="button" className="sb-btn sb-btn--ghost" onClick={requestCloseDetail}>
              {t('common.close')}
            </button>
          }
        >
          <Segmented
            className="ep-tabs"
            ariaLabel={t('endpoints.title')}
            value={activeTab}
            onChange={setActiveTab}
            options={[
              { value: 'routes', label: `${t('endpoints.tabRoutes')} (${routes.length})` },
              { value: 'origins', label: `${t('endpoints.tabOrigins')} (${mappings.length})` },
              { value: 'settings', label: t('endpoints.tabSettings') },
              { value: 'policies', label: t('policies.tab') },
            ]}
          />

          <div className="ep-tabpanel">
            {activeTab === 'routes' && (
              <RoutesTab
                t={t}
                isAdmin={isAdmin}
                routes={routes}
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
                isAdmin={isAdmin}
                mappings={mappings}
                originByIdentifier={originByIdentifier}
                unmappedOrigins={unmappedOrigins}
                attachValue={attachValue}
                setAttachValue={setAttachValue}
                onAttach={attachOrigin}
                onDetach={setDetachTarget}
              />
            )}

            {(activeTab === 'settings' || activeTab === 'policies') && (
              <div className="ep-settings">
                {activeTab === 'settings' ? (
                  <EndpointFormFields form={settingsForm} setForm={setSettingsForm} disableIdentifier readOnly={!isAdmin} t={t} />
                ) : (
                  <EndpointPolicyEditor
                    form={settingsForm}
                    setForm={setSettingsForm}
                    readOnly={!isAdmin}
                    boundOrigins={mappings.map((m) => m.originIdentifier)}
                  />
                )}
                <ValidationList title={t('policies.validationTitle')} errors={settingsErrors} />
                {settingsServerError && (
                  <ValidationList title={t('policies.serverError')} errors={[settingsServerError]} />
                )}
                {isAdmin && settingsDirty && (
                  <div className="ep-settings__actions">
                    <span className="ep-settings__dirty">{t('endpoints.unsavedChanges')}</span>
                    <button type="button" className="btn btn-secondary" onClick={resetSettings} disabled={savingSettings}>
                      {t('endpoints.reset')}
                    </button>
                    <button type="button" className="btn btn-primary" onClick={saveSettings} disabled={savingSettings}>
                      {savingSettings ? t('common.saving') : t('common.save')}
                    </button>
                  </div>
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
// Shared endpoint field set (create modal + settings tab).
function EndpointFormFields({ form, setForm, disableIdentifier = false, readOnly = false, t }) {
  const set = (patch) => setForm((prev) => ({ ...prev, ...patch }));
  return (
    <>
      <div className="form-row">
        <div className="form-group">
          <label className="form-label" title={t('endpoints.identifierTip')}>{t('endpoints.identifier')}</label>
          <input
            type="text"
            className="form-input"
            value={form.identifier}
            onChange={(e) => set({ identifier: e.target.value })}
            disabled={disableIdentifier}
            required
            placeholder="my-api"
            title={t('endpoints.identifierTip')}
          />
        </div>
        <div className="form-group">
          <label className="form-label" title={t('endpoints.nameTip')}>{t('endpoints.name')}</label>
          <input
            type="text"
            className="form-input"
            value={form.name}
            onChange={(e) => set({ name: e.target.value })}
            disabled={readOnly}
            placeholder="My API"
            title={t('endpoints.nameTip')}
          />
        </div>
      </div>

      <div className="form-row">
        <div className="form-group">
          <label className="form-label" title={t('endpoints.loadBalancingTip')}>{t('endpoints.loadBalancing')}</label>
          <select
            className="form-input"
            value={form.loadBalancingMode}
            onChange={(e) => set({ loadBalancingMode: e.target.value })}
            disabled={readOnly}
            title={t('endpoints.loadBalancingTip')}
          >
            {LB_MODES.map((mode) => (
              <option key={mode} value={mode}>
                {t(`endpoints.${LB_MODE_KEY[mode]}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="form-group">
          <label className="form-label" title={t('endpoints.timeoutMsTip')}>{t('endpoints.timeoutMs')}</label>
          <input
            type="number"
            className="form-input"
            value={form.timeoutMs}
            onChange={(e) => set({ timeoutMs: parseInt(e.target.value, 10) || 0 })}
            disabled={readOnly}
            title={t('endpoints.timeoutMsTip')}
          />
        </div>
      </div>

      <div className="form-row">
        <div className="form-group">
          <label className="form-label" title={t('endpoints.maxRequestBodySizeTip')}>{t('endpoints.maxRequestBodySize')}</label>
          <input
            type="number"
            className="form-input"
            value={form.maxRequestBodySize}
            onChange={(e) => set({ maxRequestBodySize: parseInt(e.target.value, 10) || 0 })}
            disabled={readOnly}
            title={t('endpoints.maxRequestBodySizeTip')}
          />
        </div>
        <div className="form-group">
          <label className="form-label" title={t('endpoints.authContextHeaderTip')}>{t('endpoints.authContextHeader')}</label>
          <input
            type="text"
            className="form-input"
            value={form.authContextHeader}
            onChange={(e) => set({ authContextHeader: e.target.value })}
            disabled={readOnly || !form.includeAuthContextHeader}
            placeholder="X-Auth-Context"
            title={t('endpoints.authContextHeaderTip')}
          />
        </div>
      </div>

      <div className="form-row">
        <div className="form-group">
          <label className="form-label" title={t('endpoints.maxRetriesTip')}>{t('endpoints.maxRetries')}</label>
          <input
            type="number"
            className="form-input"
            value={form.maxRetries}
            onChange={(e) => set({ maxRetries: parseInt(e.target.value, 10) || 0 })}
            disabled={readOnly}
            title={t('endpoints.maxRetriesTip')}
          />
          <span className="form-hint">{t('endpoints.maxRetriesHint')}</span>
        </div>
        <div className="form-group">
          <label className="form-label" title={t('endpoints.stickySessionHeaderTip')}>{t('endpoints.stickySessionHeader')}</label>
          <input
            type="text"
            className="form-input"
            value={form.stickySessionHeader}
            onChange={(e) => set({ stickySessionHeader: e.target.value })}
            disabled={readOnly || !form.stickySessionEnabled}
            placeholder={t('endpoints.stickySessionHeaderPlaceholder')}
            title={t('endpoints.stickySessionHeaderTip')}
          />
          <span className="form-hint">{t('endpoints.stickySessionHeaderHint')}</span>
        </div>
      </div>

      <div className="form-checks">
        <label className="form-checkbox" title={t('endpoints.blockHttp10Tip')}>
          <input
            type="checkbox"
            checked={form.blockHttp10}
            onChange={(e) => set({ blockHttp10: e.target.checked })}
            disabled={readOnly}
            title={t('endpoints.blockHttp10Tip')}
          />
          {t('endpoints.blockHttp10')}
        </label>
        <label className="form-checkbox" title={t('endpoints.includeAuthContextHeaderTip')}>
          <input
            type="checkbox"
            checked={form.includeAuthContextHeader}
            onChange={(e) => set({ includeAuthContextHeader: e.target.checked })}
            disabled={readOnly}
            title={t('endpoints.includeAuthContextHeaderTip')}
          />
          {t('endpoints.includeAuthContextHeader')}
        </label>
        <label className="form-checkbox" title={t('endpoints.useGlobalBlockedHeadersTip')}>
          <input
            type="checkbox"
            checked={form.useGlobalBlockedHeaders}
            onChange={(e) => set({ useGlobalBlockedHeaders: e.target.checked })}
            disabled={readOnly}
            title={t('endpoints.useGlobalBlockedHeadersTip')}
          />
          {t('endpoints.useGlobalBlockedHeaders')}
        </label>
        <label className="form-checkbox" title={t('endpoints.stickySessionEnabledTip')}>
          <input
            type="checkbox"
            checked={form.stickySessionEnabled}
            onChange={(e) => set({ stickySessionEnabled: e.target.checked })}
            disabled={readOnly}
            title={t('endpoints.stickySessionEnabledTip')}
          />
          {t('endpoints.stickySessionEnabled')}
        </label>
        <label className="form-checkbox" title={t('endpoints.retryOn5xxTip')}>
          <input
            type="checkbox"
            checked={form.retryOn5xx}
            onChange={(e) => set({ retryOn5xx: e.target.checked })}
            disabled={readOnly}
            title={t('endpoints.retryOn5xxTip')}
          />
          {t('endpoints.retryOn5xx')}
        </label>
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
      <h3 className="ep-pattern-legend__title">{t('routePattern.legendTitle')}</h3>
      <dl className="ep-pattern-legend__list">
        {rows.map((r) => (
          <div className="ep-pattern-legend__item" key={r.pattern}>
            <dt>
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
  routes,
  newRoute,
  setNewRoute,
  onAddRoute,
  editingRoute,
  setEditingRoute,
  onSaveRouteEdit,
  onDeleteRoute,
}) {
  const columns = [
    {
      key: 'httpMethod',
      label: t('endpoints.httpMethod'),
      width: 120,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <select
            className="form-input"
            value={editingRoute.httpMethod}
            onChange={(e) => setEditingRoute({ ...editingRoute, httpMethod: e.target.value })}
            title={t('endpoints.httpMethodTip')}
          >
            {HTTP_METHODS.map((m) => (
              <option key={m} value={m}>
                {m}
              </option>
            ))}
          </select>
        ) : (
          <MethodBadge method={row.httpMethod} />
        ),
    },
    {
      key: 'urlPattern',
      label: t('endpoints.urlPattern'),
      mono: true,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <input
            type="text"
            className="form-input"
            value={editingRoute.urlPattern}
            onChange={(e) => setEditingRoute({ ...editingRoute, urlPattern: e.target.value })}
            title={t('endpoints.urlPatternTip')}
          />
        ) : (
          <span className="ep-route-line">
            <code className="ep-code">{row.urlPattern}</code>
            <CatchAllBadge pattern={row.urlPattern} />
          </span>
        ),
    },
    {
      key: 'requiresAuthentication',
      label: t('endpoints.requiresAuth'),
      width: 140,
      render: (row) =>
        editingRoute && editingRoute.id === row.id ? (
          <label className="form-checkbox" title={t('endpoints.requiresAuthTip')}>
            <input
              type="checkbox"
              checked={editingRoute.requiresAuthentication}
              onChange={(e) => setEditingRoute({ ...editingRoute, requiresAuthentication: e.target.checked })}
              title={t('endpoints.requiresAuthTip')}
            />
          </label>
        ) : (
          <Badge tone={row.requiresAuthentication ? 'success' : 'neutral'}>
            {row.requiresAuthentication ? t('endpoints.authRequired') : t('endpoints.authPublic')}
          </Badge>
        ),
    },
    {
      key: 'actions',
      label: '',
      isAction: true,
      align: 'end',
      width: 96,
      render: (row) => {
        if (!isAdmin) return null;
        if (editingRoute && editingRoute.id === row.id) {
          return (
            <div className="ep-row-actions">
              <button type="button" className="btn btn-primary btn-sm" onClick={onSaveRouteEdit}>
                {t('common.save')}
              </button>
              <button type="button" className="btn btn-secondary btn-sm" onClick={() => setEditingRoute(null)}>
                {t('common.cancel')}
              </button>
            </div>
          );
        }
        return (
          <ActionMenu
            items={entityActions(t, {
              onEdit: () => setEditingRoute({ ...row }),
              onDelete: () => onDeleteRoute(row),
              canEdit: isAdmin,
              canDelete: isAdmin,
            })}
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
                checked={newRoute.requiresAuthentication}
                onChange={(e) => setNewRoute({ ...newRoute, requiresAuthentication: e.target.checked })}
                title={t('endpoints.requiresAuthTip')}
              />
              {t('endpoints.requiresAuth')}
            </label>
            <button type="button" className="btn btn-primary" onClick={onAddRoute}>
              <Icons.Plus size={16} />
              {t('endpoints.addRoute')}
            </button>
          </div>
        )}

        <DataTable
          columns={columns}
          rows={routes}
          rowKey={(row) => row.id}
          onRowClick={
            isAdmin
              ? (row) => {
                  if (!editingRoute || editingRoute.id !== row.id) setEditingRoute({ ...row });
                }
              : undefined
          }
          emptyMessage={t('endpoints.routesEmpty')}
        />
      </div>
      <PatternLegend t={t} />
    </div>
  );
}

RoutesTab.propTypes = {
  t: PropTypes.func.isRequired,
  isAdmin: PropTypes.bool,
  routes: PropTypes.array.isRequired,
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
  mappings,
  originByIdentifier,
  unmappedOrigins,
  attachValue,
  setAttachValue,
  onAttach,
  onDetach,
}) {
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
      mono: true,
      render: (row) => <CopyableId value={row.originIdentifier} />,
    },
    {
      key: 'name',
      label: t('endpoints.name'),
      render: (row) => {
        const o = originByIdentifier(row.originIdentifier);
        return o?.name || <span className="ep-muted">{t('common.none')}</span>;
      },
    },
    {
      key: 'host',
      label: t('origins.hostname'),
      render: (row) => {
        const o = originByIdentifier(row.originIdentifier);
        if (!o) return <span className="ep-muted">—</span>;
        return (
          <code className="ep-code">
            {o.hostname}:{o.port}
          </code>
        );
      },
    },
    {
      key: 'weight',
      label: t('endpoints.weight'),
      align: 'end',
      render: (row) =>
        row.weight === 0 ? <Badge tone="warning">{t('endpoints.drained')}</Badge> : (row.weight ?? 100),
    },
    { key: 'priority', label: t('endpoints.priority'), align: 'end', render: (row) => row.priority ?? 0 },
    {
      key: 'canary',
      label: t('endpoints.canary'),
      render: (row) =>
        row.canaryHeader ? (
          <code className="ep-code">
            {row.canaryHeader}={row.canaryValue}
          </code>
        ) : (
          <span className="ep-muted">—</span>
        ),
    },
    {
      key: 'actions',
      label: '',
      isAction: true,
      align: 'end',
      width: 96,
      render: (row) =>
        isAdmin ? (
          <button type="button" className="btn btn-danger btn-sm" onClick={() => onDetach(row)}>
            {t('endpoints.detach')}
          </button>
        ) : null,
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
      {isAdmin && (
        <div className="ep-attach">
          <div className="ep-inline-form">
            <select
              className="form-input ep-inline-form__grow"
              value={attachValue}
              onChange={(e) => setAttachValue(e.target.value)}
              disabled={unmappedOrigins.length === 0}
              aria-label={t('endpoints.selectOrigin')}
              title={t('endpoints.selectOriginTip')}
            >
              <option value="">
                {unmappedOrigins.length === 0 ? t('endpoints.allOriginsMapped') : t('endpoints.selectOrigin')}
              </option>
              {unmappedOrigins.map((o) => (
                <option key={o.guid} value={o.identifier}>
                  {o.name || o.identifier} ({o.hostname}:{o.port})
                </option>
              ))}
            </select>
            <input
              type="number"
              className="form-input ep-attach__num"
              value={attachWeight}
              onChange={(e) => setAttachWeight(parseInt(e.target.value, 10) || 0)}
              aria-label={t('endpoints.weight')}
              title={t('endpoints.weightTip')}
            />
            <input
              type="number"
              className="form-input ep-attach__num"
              value={attachPriority}
              onChange={(e) => setAttachPriority(parseInt(e.target.value, 10) || 0)}
              aria-label={t('endpoints.priority')}
              title={t('endpoints.priorityTip')}
            />
            <input
              type="text"
              className="form-input ep-attach__text"
              value={attachCanaryHeader}
              onChange={(e) => setAttachCanaryHeader(e.target.value)}
              aria-label={t('endpoints.canaryHeader')}
              placeholder={t('endpoints.canaryHeaderPlaceholder')}
              title={t('endpoints.canaryHeaderTip')}
            />
            <input
              type="text"
              className="form-input ep-attach__text"
              value={attachCanaryValue}
              onChange={(e) => setAttachCanaryValue(e.target.value)}
              aria-label={t('endpoints.canaryValue')}
              placeholder={t('endpoints.canaryValuePlaceholder')}
              title={t('endpoints.canaryValueTip')}
            />
            <button type="button" className="btn btn-primary" onClick={submitAttach} disabled={!attachValue}>
              <Icons.Plus size={16} />
              {t('endpoints.attachOrigin')}
            </button>
          </div>
          <p className="form-hint">{t('endpoints.mappingParamsHint')}</p>
        </div>
      )}

      {mappings.length === 0 ? (
        <EmptyState message={t('endpoints.originsEmpty')} hint={t('endpoints.originsEmptyHint')} />
      ) : (
        <DataTable columns={columns} rows={mappings} rowKey={(row) => row.id} emptyMessage={t('endpoints.originsEmpty')} />
      )}
    </div>
  );
}

OriginsTab.propTypes = {
  t: PropTypes.func.isRequired,
  isAdmin: PropTypes.bool,
  mappings: PropTypes.array.isRequired,
  originByIdentifier: PropTypes.func.isRequired,
  unmappedOrigins: PropTypes.array.isRequired,
  attachValue: PropTypes.string.isRequired,
  setAttachValue: PropTypes.func.isRequired,
  onAttach: PropTypes.func.isRequired,
  onDetach: PropTypes.func.isRequired,
};

export default EndpointsView;
