import { useState, useEffect, useMemo, useCallback, useRef } from 'react';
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
  Badge,
  CopyableId,
  TableSearch,
  EntityLookup,
  Icons,
  Segmented,
} from '../ui';
import EntityAnalytics from '../analytics/panels/EntityAnalytics';
import './ResourceViews.css';
import '../policies/policies.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { MAX_RESULTS_CEILING, orderingFor } from '../../utils/enumeration';
import { clearLookupCache, tcpOriginLookup } from '../../utils/lookups';
import { createdColumn } from './columns';
import { ValidationList, FieldHint } from '../policies/PolicyControls';
import {
  TextField,
  NumberField,
  CheckField,
  withItemTips,
  checkIntField,
  isSettingsFileResource,
  ConfigFilePill,
} from './ResourceFormFields';
import { parseSampleRate } from '../../utils/policies';

// MaxConnectionLifetimeMs is a 64-bit value on the server; this is the largest integer a JavaScript number holds exactly.
const LONG_MAX = Number.MAX_SAFE_INTEGER;

// Load-balancing modes a TCP endpoint accepts (TcpEndpointConfig.LoadBalancing). The labels and tooltips are the
// HTTP endpoint ones.
export const TCP_LB_MODES = ['RoundRobin', 'Random', 'LeastConnections', 'FirstAvailable', 'Hash'];
const LB_MODE_KEY = { RoundRobin: 'roundRobin', Random: 'random', LeastConnections: 'leastConnections', FirstAvailable: 'firstAvailable', Hash: 'hash' };

// TcpEndpointConfig.ProxyProtocol and IpFilter.Mode values.
export const PROXY_PROTOCOLS = ['None', 'V2'];
export const IP_FILTER_MODES = ['Allow', 'Deny'];

// TcpEndpointConfig.History (connection log volume) when set: the HistoryPolicy defaults. Null inherits the listener
// default, else every connection is logged.
export const defaultTcpHistory = () => ({ enabled: true, sampleRate: 1, alwaysRecordErrors: true });

// TcpEndpointConfig.OriginServers holds 1 to 64 origin identifiers.
export const MAX_TCP_ORIGINS = 64;

// Origins shown inline per endpoint in the table; the rest are counted as "+N".
const ORIGINS_PREVIEW = 3;

// Live state (GET /tcp-endpoints/status) is refreshed on this interval, like origin health.
const STATUS_POLL_MS = 15000;

// Defaults mirror TcpEndpointConfig on the server.
const EMPTY_TCP_ENDPOINT = {
  identifier: '',
  name: '',
  listener: '',
  originServers: [],
  loadBalancing: 'RoundRobin',
  connectTimeoutMs: 5000,
  idleTimeoutMs: 0,
  maxConnectionLifetimeMs: 0,
  drainTimeoutMs: 30000,
  ipFilter: { enabled: false, mode: 'Allow', cidrs: [] },
  proxyProtocol: 'None',
};

// Numeric fields with the ranges the server accepts: [field, min, max, label key].
const TCP_NUMBER_FIELDS = [
  ['connectTimeoutMs', 100, 300000, 'tcpEndpoints.connectTimeoutMs'],
  ['idleTimeoutMs', 0, 86400000, 'tcpEndpoints.idleTimeoutMs'],
  ['maxConnectionLifetimeMs', 0, LONG_MAX, 'tcpEndpoints.maxConnectionLifetimeMs'],
  ['drainTimeoutMs', 0, 3600000, 'tcpEndpoints.drainTimeoutMs'],
];

// The TCP listeners this server runs, from GET /listeners (an EnumerationResult of ListenerInfo). Returns null
// when the result is not an enumeration page (the form then takes a typed listener ID).
export function tcpListenersFromEnumeration(result) {
  const objects = result?.objects;
  if (!Array.isArray(objects)) return null;
  return objects.filter((l) => l && l.id && l.type === 'Tcp').map((l) => ({ id: l.id, address: l.address, port: l.port }));
}

// Normalize a TCP endpoint record into the editable form shape. The whole record is kept so a save round-trips
// any field this dashboard does not edit.
export function tcpEndpointToForm(row) {
  const d = EMPTY_TCP_ENDPOINT;
  if (!row) return { ...d, originServers: [], ipFilter: { ...d.ipFilter, cidrs: [] } };
  const ipFilter = row.ipFilter || {};
  return {
    ...row,
    identifier: row.identifier || '',
    name: row.name || '',
    listener: row.listener || '',
    originServers: Array.isArray(row.originServers) ? [...row.originServers] : [],
    loadBalancing: row.loadBalancing || d.loadBalancing,
    connectTimeoutMs: row.connectTimeoutMs ?? d.connectTimeoutMs,
    idleTimeoutMs: row.idleTimeoutMs ?? d.idleTimeoutMs,
    maxConnectionLifetimeMs: row.maxConnectionLifetimeMs ?? d.maxConnectionLifetimeMs,
    drainTimeoutMs: row.drainTimeoutMs ?? d.drainTimeoutMs,
    ipFilter: {
      ...ipFilter,
      enabled: !!ipFilter.enabled,
      mode: IP_FILTER_MODES.includes(ipFilter.mode) ? ipFilter.mode : d.ipFilter.mode,
      cidrs: Array.isArray(ipFilter.cidrs) ? [...ipFilter.cidrs] : [],
    },
    proxyProtocol: row.proxyProtocol || d.proxyProtocol,
    history: row.history ? { ...defaultTcpHistory(), ...row.history } : null,
  };
}

// A copy of a record as a new endpoint: server-assigned members dropped, identifier suffixed.
export function duplicateTcpEndpoint(row) {
  const form = tcpEndpointToForm(row);
  delete form.guid;
  delete form.createdUtc;
  delete form.modifiedUtc;
  return { ...form, identifier: form.identifier ? `${form.identifier}-copy` : '' };
}

// Validate the form. Returns a list of translated messages.
export function validateTcpEndpoint(form, t) {
  const errors = [];
  if (!String(form.identifier || '').trim()) errors.push(t('policies.v.required', { field: t('tcpEndpoints.identifier') }));
  if (!String(form.listener || '').trim()) errors.push(t('tcpEndpoints.vListener'));
  const origins = form.originServers || [];
  if (origins.length < 1 || origins.length > MAX_TCP_ORIGINS) errors.push(t('tcpEndpoints.vOrigins', { max: MAX_TCP_ORIGINS }));
  TCP_NUMBER_FIELDS.forEach(([key, min, max, labelKey]) => checkIntField(errors, t, form[key], t(labelKey), min, max));
  if (form.history && parseSampleRate(form.history.sampleRate) == null)
    errors.push(t('policies.v.sampleRate', { field: t('tcpEndpoints.logSampleRate') }));
  return errors;
}

// Save payload: the whole record with numbers coerced, blanks trimmed, and an empty name sent as null.
export function buildTcpEndpointPayload(form) {
  const p = { ...form, ipFilter: { ...form.ipFilter } };
  TCP_NUMBER_FIELDS.forEach(([key]) => {
    p[key] = Number(p[key]);
  });
  p.identifier = String(p.identifier ?? '').trim();
  p.name = String(p.name ?? '').trim() || null;
  p.listener = String(p.listener ?? '').trim();
  p.originServers = (form.originServers || []).map((o) => String(o).trim()).filter(Boolean);
  p.ipFilter.cidrs = (form.ipFilter?.cidrs || []).map((c) => String(c).trim()).filter(Boolean);
  if (form.history) {
    const rate = parseSampleRate(form.history.sampleRate);
    p.history = { ...form.history, sampleRate: rate == null ? 1 : rate };
  } else {
    p.history = null;
  }
  return p;
}

function DetailItem({ label, children, full = false, mono = false, title }) {
  return (
    <div className={`rv-detail-item ${full ? 'rv-detail-item--full' : ''}`.trim()}>
      <span className="rv-detail-label" title={title}>{label}</span>
      <span className={`rv-detail-value ${mono ? 'rv-detail-value--mono' : ''}`.trim()}>{children}</span>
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

export default function TcpEndpointsView() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const originsLookup = useMemo(() => tcpOriginLookup(apiClient), [apiClient]);

  // TCP listeners this server runs (GET /listeners, Type Tcp), for the listener select. Null when the listeners
  // cannot be read; the form then takes a typed listener ID.
  const [tcpListeners, setTcpListeners] = useState(null);
  useEffect(() => {
    let cancelled = false;
    Promise.resolve(apiClient.enumerateListeners ? apiClient.enumerateListeners({ maxResults: MAX_RESULTS_CEILING }) : null)
      .then((result) => {
        if (!cancelled) setTcpListeners(tcpListenersFromEnumeration(result));
      })
      .catch(() => {
        if (!cancelled) setTcpListeners(null);
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient]);

  const table = useServerTable({
    tableKey: 'tcpEndpoints',
    errorMessage: t('tcpEndpoints.loadError'),
    fetchPage: (query) => apiClient.enumerateTcpEndpoints(query),
  });
  const rows = table.rows;
  const load = useCallback(() => {
    clearLookupCache(apiClient, 'origin');
    table.reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [apiClient, table.reload]);

  // Live state for the visible page: GET /tcp-endpoints/status with the same page, ordering, and search as the
  // table, keyed by GUID. Best-effort: a failed poll keeps the last known values.
  const [status, setStatus] = useState({});
  const statusQuery = useRef(null);
  statusQuery.current = {
    page: table.page,
    pageSize: table.pageSize,
    ordering: table.sort ? orderingFor(table.sort.field, table.sort.dir) : undefined,
    search: table.search.trim() || undefined,
  };
  const visibleKey = rows.map((r) => r.guid).join(',');

  const loadStatus = useCallback(async () => {
    if (!visibleKey) return;
    try {
      const data = await apiClient.enumerateTcpEndpointStatus(statusQuery.current);
      const map = {};
      (data?.objects || []).forEach((s) => {
        if (s && s.guid) map[s.guid] = s;
      });
      setStatus(map);
    } catch {
      // Live state is telemetry; leave the last known values in place on a transient failure.
    }
  }, [apiClient, visibleKey]);

  useEffect(() => {
    loadStatus();
    const id = setInterval(loadStatus, STATUS_POLL_MS);
    return () => clearInterval(id);
  }, [loadStatus]);

  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState(null);
  const [form, setForm] = useState(() => tcpEndpointToForm(null));
  const [saving, setSaving] = useState(false);
  const [formErrors, setFormErrors] = useState([]);
  const [formServerError, setFormServerError] = useState(null);

  const [viewRow, setViewRow] = useState(null);
  // The view modal's tab: the details, or the Analytics tab (AN-13, AN-26); every opened row starts on details.
  const [viewTab, setViewTab] = useState('details');
  useEffect(() => setViewTab('details'), [viewRow?.guid]);
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);

  const openForm = (record, editRow) => {
    setEditing(editRow);
    setForm(record);
    setFormErrors([]);
    setFormServerError(null);
    setFormOpen(true);
  };
  const openCreate = () => openForm(tcpEndpointToForm(null), null);
  const openEdit = (row) => openForm(tcpEndpointToForm(row), row);
  const openDuplicate = (row) => openForm(duplicateTcpEndpoint(row), null);

  const submit = async (e) => {
    e.preventDefault();
    const problems = validateTcpEndpoint(form, t);
    setFormErrors(problems);
    setFormServerError(null);
    if (problems.length > 0) return;
    setSaving(true);
    try {
      const payload = buildTcpEndpointPayload(form);
      if (editing) {
        await apiClient.updateTcpEndpoint(editing.guid, payload);
        showSuccess(t('tcpEndpoints.updated'));
      } else {
        await apiClient.createTcpEndpoint(payload);
        showSuccess(t('tcpEndpoints.created'));
      }
      setFormOpen(false);
      load();
    } catch (err) {
      // The server's message carries the error code (for example "TcpEndpointListenerInUse: ...").
      setFormServerError(err.message || t('tcpEndpoints.saveError'));
      showError(`${t('tcpEndpoints.saveError')}: ${err.message}`);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteTcpEndpoint(deleteRow.guid);
      showSuccess(t('tcpEndpoints.deleted'));
      if (viewRow && viewRow.guid === deleteRow.guid) setViewRow(null);
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('tcpEndpoints.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const lbBadge = (mode) => {
    const key = LB_MODE_KEY[mode];
    return (
      <Badge tone="info" title={key ? t(`endpoints.lbTip.${key}`) : t('endpoints.lbUnknownTip')}>
        {key ? t(`endpoints.${key}`) : mode || '-'}
      </Badge>
    );
  };

  const proxyBadge = (value) =>
    PROXY_PROTOCOLS.includes(value) ? (
      <Badge tone={value === 'V2' ? 'accent' : 'neutral'} title={t(`tcpEndpoints.proxy${value}Tip`)}>
        {t(`tcpEndpoints.proxy${value}`)}
      </Badge>
    ) : (
      <Badge tone="neutral" title={t('tcpEndpoints.colProxyProtocolTip')}>
        {String(value ?? '-')}
      </Badge>
    );

  const listenerCell = (r) => {
    const s = status[r.guid];
    const inactive = s && s.listenerActive === false;
    return (
      <span className="rv-badge-row">
        <span title={t('tcpEndpoints.listenerCellTip', { id: r.listener })}>{r.listener}</span>
        {inactive && (
          <Badge tone="warning" title={t('tcpEndpoints.listenerInactiveTip', { id: r.listener })}>
            {t('tcpEndpoints.listenerInactive')}
          </Badge>
        )}
      </span>
    );
  };

  const originsCell = (r) => {
    const list = Array.isArray(r.originServers) ? r.originServers : [];
    if (list.length === 0) return <span title={t('tcpEndpoints.originsNoneTip')}>-</span>;
    const shown = list.slice(0, ORIGINS_PREVIEW);
    return (
      <span title={t('tcpEndpoints.originsCellTip', { list: list.join(', ') })}>
        {shown.join(', ')}
        {list.length > shown.length && ` ${t('tcpEndpoints.originsMore', { extra: list.length - shown.length })}`}
      </span>
    );
  };

  const activeCell = (r) => {
    const s = status[r.guid];
    if (!s) return <span title={t('tcpEndpoints.statusUnknownTip')}>-</span>;
    return (
      <span
        title={t('tcpEndpoints.activeCellTip', {
          active: fmt.number(s.activeConnections ?? 0),
          draining: fmt.number(s.drainingConnections ?? 0),
        })}
      >
        {fmt.number(s.activeConnections ?? 0)}
      </span>
    );
  };

  const menuTips = {
    view: t('tcpEndpoints.menuViewTip'),
    duplicate: t('tcpEndpoints.menuDuplicateTip'),
    viewJson: t('tcpEndpoints.menuJsonTip'),
    edit: t('tcpEndpoints.menuEditTip'),
    delete: t('tcpEndpoints.menuDeleteTip'),
  };

  const columns = [
    {
      key: 'identifier',
      label: t('tcpEndpoints.identifier'),
      tooltip: t('tcpEndpoints.colIdentifierTip'),
      mono: true,
      pinned: true,
      render: (r) => (
        <span className="rv-identifier-cell">
          <CopyableId value={r.identifier} />
          {isSettingsFileResource(r) && <ConfigFilePill tip={t('tcpEndpoints.configPillTip')} />}
        </span>
      ),
    },
    {
      key: 'name',
      label: t('tcpEndpoints.name'),
      tooltip: t('tcpEndpoints.colNameTip'),
      sortField: 'Name',
      render: (r) =>
        r.name ? (
          <span title={t('tcpEndpoints.nameCellTip', { name: r.name })}>{r.name}</span>
        ) : (
          <span title={t('tcpEndpoints.nameEmptyTip')}>-</span>
        ),
    },
    {
      key: 'listener',
      label: t('tcpEndpoints.listener'),
      tooltip: t('tcpEndpoints.colListenerTip'),
      mono: true,
      render: listenerCell,
    },
    {
      key: 'originServers',
      label: t('tcpEndpoints.origins'),
      tooltip: t('tcpEndpoints.colOriginsTip'),
      mono: true,
      render: originsCell,
    },
    {
      key: 'loadBalancing',
      label: t('tcpEndpoints.loadBalancing'),
      tooltip: t('tcpEndpoints.colLoadBalancingTip'),
      render: (r) => lbBadge(r.loadBalancing),
    },
    {
      key: 'proxyProtocol',
      label: t('tcpEndpoints.proxyProtocol'),
      tooltip: t('tcpEndpoints.colProxyProtocolTip'),
      render: (r) => proxyBadge(r.proxyProtocol),
    },
    {
      key: 'activeConnections',
      label: t('tcpEndpoints.activeConnections'),
      tooltip: t('tcpEndpoints.colActiveConnectionsTip'),
      align: 'end',
      render: activeCell,
    },
    createdColumn(t, fmt),
    {
      key: 'actions',
      label: '',
      tooltip: t('tcpEndpoints.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('tcpEndpoints.actionsFor', { name: row.name || row.identifier })}
          items={withItemTips(
            entityActions(t, {
              onView: () => setViewRow(row),
              onViewJson: () => setJsonRow(row),
              // A configuration-file TCP endpoint offers View instead of Edit and no Delete; Duplicate still makes
              // an editable copy.
              onEdit: isSettingsFileResource(row) ? null : () => openEdit(row),
              onDuplicate: () => openDuplicate(row),
              onDelete: () => setDeleteRow(row),
              canEdit: isAdmin,
              canDelete: isAdmin && !isSettingsFileResource(row),
              entity: t('tcpEndpoints.entity'),
            }),
            menuTips
          )}
        />
      ),
    },
  ];

  const viewStatus = viewRow ? status[viewRow.guid] : null;

  return (
    <div className="rv-view">
      <PageHeader
        title={<span title={t('tcpEndpoints.pageTip')}>{t('tcpEndpoints.title')}</span>}
        subtitle={t('tcpEndpoints.subtitle')}
        actions={
          isAdmin && (
            <button type="button" className="btn btn-primary" onClick={openCreate} title={t('tcpEndpoints.addTip')}>
              <Icons.Plus size={16} />
              <span>{t('tcpEndpoints.add')}</span>
            </button>
          )
        }
      />

      <ServerDataTable
        table={table}
        onRefresh={load}
        toolbar={<TableSearch {...table.searchProps} title={t('tcpEndpoints.searchTip')} />}
        columns={columns}
        rowKey={(r) => r.guid}
        onRowClick={(r) => (isAdmin && !isSettingsFileResource(r) ? openEdit(r) : setViewRow(r))}
        emptyMessage={t('tcpEndpoints.empty')}
        emptyHint={t('tcpEndpoints.emptyHint')}
      />

      {/* Create / Edit form */}
      {formOpen && (
        <Modal
          open
          onClose={() => setFormOpen(false)}
          size="large"
          title={editing ? t('tcpEndpoints.editTitle') : t('tcpEndpoints.createTitle')}
          footer={
            <>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => setFormOpen(false)}
                disabled={saving}
                title={t('tcpEndpoints.cancelFormTip')}
              >
                {t('common.cancel')}
              </button>
              <button
                type="submit"
                form="tcp-endpoint-form"
                className="btn btn-primary"
                disabled={saving}
                title={editing ? t('tcpEndpoints.updateTip') : t('tcpEndpoints.createTip')}
              >
                {saving ? t('common.saving') : editing ? t('common.update') : t('common.create')}
              </button>
            </>
          }
        >
          <form id="tcp-endpoint-form" onSubmit={submit}>
            <TcpEndpointFormFields
              form={form}
              setForm={setForm}
              disableIdentifier={!!editing}
              listeners={tcpListeners}
              originsLookup={originsLookup}
              t={t}
            />
            <ValidationList title={t('policies.validationTitle')} errors={formErrors} />
            {formServerError && <ValidationList title={t('policies.serverError')} errors={[formServerError]} />}
          </form>
        </Modal>
      )}

      {/* View detail */}
      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size={viewTab === 'analytics' ? 'xl' : 'medium'} title={t('tcpEndpoints.viewTitle')}>
        {viewRow && (
          <Segmented
            className="sb-an-entity-tabs"
            ariaLabel={t('tcpEndpoints.viewTitle')}
            value={viewTab}
            onChange={setViewTab}
            options={[
              { value: 'details', label: t('analyticsSurfaces.entity.details'), title: t('analyticsSurfaces.entity.detailsTip') },
              { value: 'analytics', label: t('analyticsSurfaces.entity.tab'), title: t('analyticsSurfaces.entity.tabTcpEndpointTip') },
            ]}
          />
        )}
        {viewRow && viewTab === 'analytics' && <EntityAnalytics kind="tcpEndpoint" identifier={viewRow.identifier} />}
        {viewRow && viewTab === 'details' && isSettingsFileResource(viewRow) && (
          <p className="form-hint" role="note" title={t('tcpEndpoints.sourceSettingsFileTip')}>
            {t('tcpEndpoints.settingsFileNotice')}
          </p>
        )}
        {viewRow && viewTab === 'details' && (
          <div className="rv-detail-grid">
            <DetailItem label={t('tcpEndpoints.guid')} title={t('tcpEndpoints.guidTip')} full mono>
              <CopyableId value={viewRow.guid} />
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.identifier')} title={t('tcpEndpoints.identifierTip')} mono>
              {viewRow.identifier}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.name')} title={t('tcpEndpoints.nameTip')}>{viewRow.name || '-'}</DetailItem>
            <DetailItem label={t('tcpEndpoints.listener')} title={t('tcpEndpoints.listenerTip')} mono>
              {viewRow.listener}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.listenerActive')} title={t('tcpEndpoints.listenerActiveTip')}>
              {viewStatus ? (viewStatus.listenerActive ? t('common.yes') : t('common.no')) : t('common.unknown')}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.activeConnections')} title={t('tcpEndpoints.colActiveConnectionsTip')}>
              {viewStatus ? fmt.number(viewStatus.activeConnections ?? 0) : t('common.unknown')}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.drainingConnections')} title={t('tcpEndpoints.drainingConnectionsTip')}>
              {viewStatus ? fmt.number(viewStatus.drainingConnections ?? 0) : t('common.unknown')}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.loadBalancing')} title={t('tcpEndpoints.loadBalancingTip')}>
              {lbBadge(viewRow.loadBalancing)}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.proxyProtocol')} title={t('tcpEndpoints.proxyProtocolTip')}>
              {proxyBadge(viewRow.proxyProtocol)}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.handler')} title={t('tcpEndpoints.handlerTip')} mono>
              {viewRow.handler || '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.origins')} title={t('tcpEndpoints.originsTip')} full mono>
              {Array.isArray(viewRow.originServers) && viewRow.originServers.length > 0 ? (
                <ul className="rv-listener-endpoints">
                  {viewRow.originServers.map((id) => (
                    <li key={id}>{id}</li>
                  ))}
                </ul>
              ) : (
                t('common.none')
              )}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.connectTimeoutMs')} title={t('tcpEndpoints.connectTimeoutMsTip')}>
              {viewRow.connectTimeoutMs ?? '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.idleTimeoutMs')} title={t('tcpEndpoints.idleTimeoutMsTip')}>
              {viewRow.idleTimeoutMs ?? '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.maxConnectionLifetimeMs')} title={t('tcpEndpoints.maxConnectionLifetimeMsTip')}>
              {viewRow.maxConnectionLifetimeMs ?? '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.drainTimeoutMs')} title={t('tcpEndpoints.drainTimeoutMsTip')}>
              {viewRow.drainTimeoutMs ?? '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.sectionIpFilter')} title={t('tcpEndpoints.sectionIpFilterTip')} full mono>
              {viewRow.ipFilter?.enabled
                ? `${IP_FILTER_MODES.includes(viewRow.ipFilter.mode) ? t(`tcpEndpoints.mode${viewRow.ipFilter.mode}`) : viewRow.ipFilter.mode}: ${
                    (viewRow.ipFilter.cidrs || []).join(', ') || t('common.none')
                  }`
                : t('common.disabled')}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.sectionLogs')} title={t('tcpEndpoints.sectionLogsTip')} full>
              {logsSummary(viewRow.history, t)}
            </DetailItem>
            <DetailItem label={t('table.created')} title={t('table.createdTip')}>
              {viewRow.createdUtc ? fmt.dateTime(viewRow.createdUtc) : '-'}
            </DetailItem>
            <DetailItem label={t('tcpEndpoints.modified')} title={t('tcpEndpoints.modifiedTip')}>
              {viewRow.modifiedUtc ? fmt.dateTime(viewRow.modifiedUtc) : '-'}
            </DetailItem>
          </div>
        )}
      </Modal>

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.identifier}
        title={t('tcpEndpoints.viewTitle')}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('tcpEndpoints.deleteTitle')}
        message={t('tcpEndpoints.deleteMessage', { name: deleteRow?.name || deleteRow?.identifier })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}

// ---------------------------------------------------------------------------
// Create / edit field set.
function TcpEndpointFormFields({ form, setForm, disableIdentifier, listeners, originsLookup, t }) {
  const set = (patch) => setForm((prev) => ({ ...prev, ...patch }));
  const setIpFilter = (patch) => setForm((prev) => ({ ...prev, ipFilter: { ...prev.ipFilter, ...patch } }));
  const setHistory = (patch) => setForm((prev) => ({ ...prev, history: { ...(prev.history || defaultTcpHistory()), ...patch } }));
  const history = form.history || null;
  const bind = (key) => ({ value: form[key], onChange: (v) => set({ [key]: v }) });

  // Origin picker: the lookup is remounted after each pick so it clears for the next one.
  const [pickKey, setPickKey] = useState(0);
  const origins = form.originServers || [];
  const hasOrigin = (id) => origins.some((o) => o.toLowerCase() === String(id).toLowerCase());
  const addOrigin = (id) => {
    if (id && !hasOrigin(id) && origins.length < MAX_TCP_ORIGINS) set({ originServers: [...origins, id] });
    setPickKey((n) => n + 1);
  };
  const removeOrigin = (id) => set({ originServers: origins.filter((o) => o !== id) });

  // CIDR list editor.
  const [cidrInput, setCidrInput] = useState('');
  const cidrs = form.ipFilter?.cidrs || [];
  const cidrTrim = cidrInput.trim();
  const canAddCidr = cidrTrim && !/\s/.test(cidrTrim) && !cidrs.includes(cidrTrim);
  const addCidr = () => {
    if (!canAddCidr) return;
    setIpFilter({ cidrs: [...cidrs, cidrTrim] });
    setCidrInput('');
  };

  const knownListeners = Array.isArray(listeners) ? listeners : null;
  const listenerUnknown = knownListeners && form.listener && !knownListeners.some((l) => l.id === form.listener);

  return (
    <>
      <div className="rv-form-grid">
        <TextField
          id="tcp-identifier"
          label={t('tcpEndpoints.identifier')}
          tip={t('tcpEndpoints.identifierTip')}
          value={form.identifier}
          onChange={(v) => set({ identifier: v })}
          disabled={disableIdentifier}
          required
          mono
          placeholder="redis-cache"
        />
        <TextField
          id="tcp-name"
          label={t('tcpEndpoints.name')}
          tip={t('tcpEndpoints.nameTip')}
          placeholder={t('tcpEndpoints.namePlaceholder')}
          {...bind('name')}
        />
      </div>

      <h4 className="rv-form-section-title" title={t('tcpEndpoints.sectionRoutingTip')}>
        {t('tcpEndpoints.sectionRouting')}
      </h4>
      <div className="rv-form-grid">
        {knownListeners ? (
          <div className="form-group">
            <label className="form-label" htmlFor="tcp-listener" title={t('tcpEndpoints.listenerTip')}>
              {t('tcpEndpoints.listener')}
            </label>
            <select
              id="tcp-listener"
              className="form-input"
              value={form.listener}
              onChange={(e) => set({ listener: e.target.value })}
              title={t('tcpEndpoints.listenerTip')}
            >
              <option value="" title={t('tcpEndpoints.listenerSelectTip')}>
                {t('tcpEndpoints.listenerSelect')}
              </option>
              {knownListeners.map((l) => (
                <option key={l.id} value={l.id} title={t('tcpEndpoints.listenerOptionTip', { id: l.id, address: `${l.address}:${l.port}` })}>
                  {`${l.id} (${l.address}:${l.port})`}
                </option>
              ))}
              {listenerUnknown && (
                <option value={form.listener} title={t('tcpEndpoints.listenerUnknownTip', { id: form.listener })}>
                  {t('tcpEndpoints.listenerUnknown', { id: form.listener })}
                </option>
              )}
            </select>
            {knownListeners.length === 0 && <span className="form-hint">{t('tcpEndpoints.listenersNoneKnown')}</span>}
          </div>
        ) : (
          <TextField
            id="tcp-listener"
            label={t('tcpEndpoints.listener')}
            tip={t('tcpEndpoints.listenerTip')}
            mono
            placeholder="resp-in"
            hint={t('tcpEndpoints.listenerTypedHint')}
            {...bind('listener')}
          />
        )}
        <div className="form-group">
          <label className="form-label" htmlFor="tcp-lb" title={t('tcpEndpoints.loadBalancingTip')}>
            {t('tcpEndpoints.loadBalancing')}
          </label>
          <select
            id="tcp-lb"
            className="form-input"
            value={form.loadBalancing}
            onChange={(e) => set({ loadBalancing: e.target.value })}
            title={t('tcpEndpoints.loadBalancingTip')}
          >
            {TCP_LB_MODES.map((mode) => (
              <option key={mode} value={mode} title={mode === 'Hash' ? t('tcpEndpoints.lbHashTip') : t(`endpoints.lbTip.${LB_MODE_KEY[mode]}`)}>
                {t(`endpoints.${LB_MODE_KEY[mode]}`)}
              </option>
            ))}
          </select>
        </div>
      </div>

      <fieldset className="pol-fieldset pol-picker">
        <legend className="form-label" title={t('tcpEndpoints.originsTip')}>
          {t('tcpEndpoints.origins')}
        </legend>
        <FieldHint>{t('tcpEndpoints.originsHint', { selected: origins.length, max: MAX_TCP_ORIGINS })}</FieldHint>
        <div className="pol-picker__list">
          {origins.map((id) => (
            <label key={id} className="form-checkbox pol-check" title={t('tcpEndpoints.removeOriginTip', { id })}>
              <input type="checkbox" checked title={t('tcpEndpoints.removeOriginTip', { id })} onChange={() => removeOrigin(id)} />
              <span className="pol-mono">{id}</span>
            </label>
          ))}
          {origins.length === 0 && (
            <span className="pol-muted" title={t('tcpEndpoints.originsNoneTip')}>
              {t('tcpEndpoints.originsNone')}
            </span>
          )}
        </div>
        <div className="form-row pol-picker__add">
          <EntityLookup
            key={pickKey}
            value=""
            onChange={(identifier) => addOrigin(identifier)}
            fetchPage={originsLookup.fetchPage}
            resolve={originsLookup.resolve}
            getValue={originsLookup.getValue}
            getLabel={originsLookup.getLabel}
            getDetail={originsLookup.getDetail}
            isOptionDisabled={(o) => hasOrigin(o.identifier)}
            getOptionTip={(o) =>
              hasOrigin(o.identifier)
                ? t('tcpEndpoints.originAlreadyTip', { name: o.name || o.identifier })
                : t('tcpEndpoints.originOptionTip', { name: o.name || o.identifier })
            }
            disabled={origins.length >= MAX_TCP_ORIGINS}
            placeholder={t('tcpEndpoints.selectOrigin')}
            ariaLabel={t('tcpEndpoints.selectOrigin')}
            title={t('tcpEndpoints.selectOriginTip')}
          />
        </div>
      </fieldset>

      <h4 className="rv-form-section-title" title={t('tcpEndpoints.sectionConnectionTip')}>
        {t('tcpEndpoints.sectionConnection')}
      </h4>
      <div className="rv-form-grid">
        <NumberField
          id="tcp-connect-timeout"
          label={t('tcpEndpoints.connectTimeoutMs')}
          tip={t('tcpEndpoints.connectTimeoutMsTip')}
          min={100}
          max={300000}
          {...bind('connectTimeoutMs')}
        />
        <NumberField
          id="tcp-idle-timeout"
          label={t('tcpEndpoints.idleTimeoutMs')}
          tip={t('tcpEndpoints.idleTimeoutMsTip')}
          min={0}
          max={86400000}
          hint={t('tcpEndpoints.zeroMeansNone')}
          {...bind('idleTimeoutMs')}
        />
      </div>
      <div className="rv-form-grid">
        <NumberField
          id="tcp-max-lifetime"
          label={t('tcpEndpoints.maxConnectionLifetimeMs')}
          tip={t('tcpEndpoints.maxConnectionLifetimeMsTip')}
          min={0}
          max={LONG_MAX}
          hint={t('tcpEndpoints.zeroMeansNone')}
          {...bind('maxConnectionLifetimeMs')}
        />
        <NumberField
          id="tcp-drain-timeout"
          label={t('tcpEndpoints.drainTimeoutMs')}
          tip={t('tcpEndpoints.drainTimeoutMsTip')}
          min={0}
          max={3600000}
          {...bind('drainTimeoutMs')}
        />
      </div>
      <div className="rv-form-grid">
        <div className="form-group">
          <label className="form-label" htmlFor="tcp-proxy-protocol" title={t('tcpEndpoints.proxyProtocolTip')}>
            {t('tcpEndpoints.proxyProtocol')}
          </label>
          <select
            id="tcp-proxy-protocol"
            className="form-input"
            value={form.proxyProtocol}
            onChange={(e) => set({ proxyProtocol: e.target.value })}
            title={t('tcpEndpoints.proxyProtocolTip')}
          >
            {PROXY_PROTOCOLS.map((p) => (
              <option key={p} value={p} title={t(`tcpEndpoints.proxy${p}Tip`)}>
                {t(`tcpEndpoints.proxy${p}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="form-group">
          <label className="form-label" htmlFor="tcp-handler" title={t('tcpEndpoints.handlerTip')}>
            {t('tcpEndpoints.handler')}
          </label>
          <input
            id="tcp-handler"
            className="form-input pol-mono"
            value={form.handler || ''}
            placeholder={t('tcpEndpoints.handlerNone')}
            readOnly
            title={t('tcpEndpoints.handlerTip')}
          />
          <span className="form-hint">{t('tcpEndpoints.handlerHint')}</span>
        </div>
      </div>

      <h4 className="rv-form-section-title" title={t('tcpEndpoints.sectionIpFilterTip')}>
        {t('tcpEndpoints.sectionIpFilter')}
      </h4>
      <div className="rv-checks">
        <CheckField
          className="rv-check"
          label={t('tcpEndpoints.ipFilterEnabled')}
          tip={t('tcpEndpoints.ipFilterEnabledTip')}
          checked={form.ipFilter?.enabled}
          onChange={(v) => setIpFilter({ enabled: v })}
        />
      </div>
      <div className="rv-form-grid">
        <div className="form-group">
          <label className="form-label" htmlFor="tcp-ip-mode" title={t('tcpEndpoints.ipFilterModeTip')}>
            {t('tcpEndpoints.ipFilterMode')}
          </label>
          <select
            id="tcp-ip-mode"
            className="form-input"
            value={form.ipFilter?.mode || 'Allow'}
            onChange={(e) => setIpFilter({ mode: e.target.value })}
            disabled={!form.ipFilter?.enabled}
            title={t('tcpEndpoints.ipFilterModeTip')}
          >
            {IP_FILTER_MODES.map((m) => (
              <option key={m} value={m} title={t(`tcpEndpoints.mode${m}Tip`)}>
                {t(`tcpEndpoints.mode${m}`)}
              </option>
            ))}
          </select>
        </div>
        <div />
      </div>
      <fieldset className="pol-fieldset pol-picker" disabled={!form.ipFilter?.enabled}>
        <legend className="form-label" title={t('tcpEndpoints.cidrsTip')}>
          {t('tcpEndpoints.cidrs')}
        </legend>
        <div className="pol-picker__list">
          {cidrs.map((c) => (
            <label key={c} className="form-checkbox pol-check" title={t('tcpEndpoints.removeCidrTip', { cidr: c })}>
              <input
                type="checkbox"
                checked
                title={t('tcpEndpoints.removeCidrTip', { cidr: c })}
                onChange={() => setIpFilter({ cidrs: cidrs.filter((x) => x !== c) })}
              />
              <span className="pol-mono">{c}</span>
            </label>
          ))}
          {cidrs.length === 0 && (
            <span className="pol-muted" title={t('tcpEndpoints.cidrsNoneTip')}>
              {t('tcpEndpoints.cidrsNone')}
            </span>
          )}
        </div>
        <div className="form-row pol-picker__add">
          <input
            className="form-input pol-mono"
            value={cidrInput}
            placeholder="10.0.0.0/8"
            aria-label={t('tcpEndpoints.addCidr')}
            title={t('tcpEndpoints.addCidrTip')}
            onChange={(e) => setCidrInput(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault();
                addCidr();
              }
            }}
          />
          <button type="button" className="btn btn-secondary" onClick={addCidr} disabled={!canAddCidr} title={t('tcpEndpoints.addCidrTip')}>
            {t('tcpEndpoints.addCidr')}
          </button>
        </div>
      </fieldset>

      <h4 className="rv-form-section-title" title={t('tcpEndpoints.sectionLogsTip')}>
        {t('tcpEndpoints.sectionLogs')}
      </h4>
      <FieldHint>{t('tcpEndpoints.logsHelp')}</FieldHint>
      <fieldset className="pol-fieldset">
        <legend className="form-label" title={t('tcpEndpoints.logsModeTip')}>
          {t('tcpEndpoints.logsMode')}
        </legend>
        <label className="form-checkbox" title={t('tcpEndpoints.logsInheritTip')}>
          <input
            type="radio"
            name="tcp-history-mode"
            title={t('tcpEndpoints.logsInheritTip')}
            checked={!history}
            onChange={() => set({ history: null })}
          />
          <span>{t('tcpEndpoints.logsInherit')}</span>
        </label>
        <label className="form-checkbox" title={t('tcpEndpoints.logsCustomTip')}>
          <input
            type="radio"
            name="tcp-history-mode"
            title={t('tcpEndpoints.logsCustomTip')}
            checked={!!history}
            onChange={() => set({ history: defaultTcpHistory() })}
          />
          <span>{t('tcpEndpoints.logsCustom')}</span>
        </label>
      </fieldset>
      {history ? (
        <>
          <div className="rv-checks">
            <CheckField
              className="rv-check"
              label={t('tcpEndpoints.logsEnabled')}
              tip={t('tcpEndpoints.logsEnabledTip')}
              checked={history.enabled}
              onChange={(v) => setHistory({ enabled: v })}
            />
            <CheckField
              className="rv-check"
              label={t('tcpEndpoints.logsKeepResets')}
              tip={t('tcpEndpoints.logsKeepResetsTip')}
              checked={history.alwaysRecordErrors}
              onChange={(v) => setHistory({ alwaysRecordErrors: v })}
            />
          </div>
          <div className="rv-form-grid">
            <div className="form-group">
              <label className="form-label" htmlFor="tcp-log-sample-rate" title={t('tcpEndpoints.logSampleRateTip')}>
                {t('tcpEndpoints.logSampleRate')}
              </label>
              <input
                id="tcp-log-sample-rate"
                type="number"
                className="form-input"
                min={0}
                max={1}
                step={0.01}
                value={history.sampleRate ?? ''}
                title={t('tcpEndpoints.logSampleRateTip')}
                onChange={(e) => setHistory({ sampleRate: e.target.value })}
              />
              <span className="form-hint">{t('tcpEndpoints.logSampleRateHint')}</span>
            </div>
            <div />
          </div>
        </>
      ) : (
        <p className="pol-muted" title={t('tcpEndpoints.logsInheritTip')}>
          {t('tcpEndpoints.logsInheritHint')}
        </p>
      )}
    </>
  );
}

// One line for the detail view: inherit, off, or the sample rate and whether resets are kept.
export function logsSummary(history, t) {
  if (!history) return t('tcpEndpoints.logsInherit');
  if (!history.enabled) return t('tcpEndpoints.logsOff');
  return t(history.alwaysRecordErrors ? 'tcpEndpoints.logsSummaryResets' : 'tcpEndpoints.logsSummary', {
    rate: history.sampleRate ?? 1,
  });
}

TcpEndpointFormFields.propTypes = {
  form: PropTypes.object.isRequired,
  setForm: PropTypes.func.isRequired,
  disableIdentifier: PropTypes.bool,
  listeners: PropTypes.arrayOf(PropTypes.shape({ id: PropTypes.string.isRequired, address: PropTypes.string, port: PropTypes.number })),
  originsLookup: PropTypes.object.isRequired,
  t: PropTypes.func.isRequired,
};
