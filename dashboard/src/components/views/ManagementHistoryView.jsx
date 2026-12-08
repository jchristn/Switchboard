import { useCallback, useEffect, useMemo, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import { useFormatters } from '../../hooks/useFormatters';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  JsonViewerModal,
  Modal,
  CopyButton,
  CopyableId,
  Badge,
  EmptyState,
  ActivityChart,
  TIME_RANGES,
  rangeWindow,
  Metric,
  MethodBadge,
  StatusBadge,
  FilterBar,
  Field,
  FilterGrid,
  FilterActions,
} from '../ui';
import { statusTip, timestampTip } from './RequestDetailsModal';
import './HistoryView.css';
import './ManagementHistoryView.css';
import { useServerTable } from '../../hooks/useServerTable';
import { parseStatusFilter } from '../../utils/statusFilter';
import { summarizeBuckets } from '../../utils/timeseries';
import ManagementUsagePanel from '../analytics/panels/ManagementUsagePanel';

const HTTP_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'];

const AUTH_TONES = { Session: 'accent', Credential: 'info', AdminToken: 'warning', None: 'neutral' };

const TEXT_DEBOUNCE_MS = 300;

const EMPTY_FILTERS = {
  user: '',
  route: '',
  method: '',
  status: '',
  path: '',
  from: '',
  to: '',
  failedOnly: false,
};

function useDebounced(value, ms = TEXT_DEBOUNCE_MS) {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    if (debounced === value) return undefined;
    const id = setTimeout(() => setDebounced(value), ms);
    return () => clearTimeout(id);
  }, [value, ms, debounced]);
  return debounced;
}

function toLocalInputValue(ms) {
  const d = new Date(ms);
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(
    d.getMinutes()
  )}`;
}

function localInputToIso(value) {
  if (!value) return undefined;
  const ms = Date.parse(value);
  if (Number.isNaN(ms)) return undefined;
  return new Date(ms).toISOString();
}

/**
 * The server-side management history query for the filter bar (GET {base}/management-history). Every filter is
 * applied by the server before paging. `status` uses the statusFilter grammar and is only sent when it parses.
 */
export function managementHistoryQueryFilters(filters) {
  const status = String(filters.status || '').trim();
  const parsed = parseStatusFilter(status);
  return {
    user: String(filters.user || '').trim() || undefined,
    route: String(filters.route || '').trim() || undefined,
    method: filters.method || undefined,
    status: status && parsed.valid ? status : undefined,
    success: filters.failedOnly ? false : undefined,
    search: String(filters.path || '').trim() || undefined,
    createdAfterUtc: localInputToIso(filters.from),
    createdBeforeUtc: localInputToIso(filters.to),
  };
}

function prettyBody(value) {
  if (value == null || value === '') return '';
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return String(value);
  }
}

function DetailRow({ label, tip, children }) {
  return (
    <>
      <dt title={tip}>{label}</dt>
      <dd>{children}</dd>
    </>
  );
}

DetailRow.propTypes = {
  label: PropTypes.node,
  tip: PropTypes.string,
  children: PropTypes.node,
};

export function ManagementHistoryDetailModal({ open, record, onClose, onViewJson }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  if (!open || !record) return null;
  const body = prettyBody(record.requestBody);
  const footer = (
    <button type="button" className="sb-btn sb-btn--ghost" title={t('managementHistory.viewJsonTip')} onClick={onViewJson}>
      {t('common.viewJson')}
    </button>
  );
  return (
    <Modal open={open} onClose={onClose} size="large" title={t('managementHistory.detailTitle')} footer={footer}>
      <div className="mh-detail">
        <div className="mh-detail__hero">
          <MethodBadge method={record.httpMethod} />
          <span className="mh-detail__path" title={record.requestPath}>
            {record.requestPath}
          </span>
          <StatusBadge status={record.statusCode} title={statusTip(t, record.statusCode)} />
        </div>
        <dl className="mh-detail__grid">
          <DetailRow label={t('managementHistory.colWhen')} tip={t('managementHistory.colWhenTip')}>
            <span title={timestampTip(t, fmt, record.timestampUtc)}>{fmt.dateTime(record.timestampUtc)}</span>
          </DetailRow>
          <DetailRow label={t('managementHistory.colPrincipal')} tip={t('managementHistory.colPrincipalTip')}>
            {record.principal || t('managementHistory.anonymous')}
          </DetailRow>
          <DetailRow label={t('managementHistory.colAuthMethod')} tip={t('managementHistory.colAuthMethodTip')}>
            <Badge tone={AUTH_TONES[record.authMethod] || 'neutral'}>{record.authMethod || 'None'}</Badge>
          </DetailRow>
          <DetailRow label={t('managementHistory.colRoute')} tip={t('managementHistory.colRouteTip')}>
            <code>{record.routeTemplate}</code>
          </DetailRow>
          <DetailRow label={t('managementHistory.colDuration')} tip={t('managementHistory.colDurationTip')}>
            {record.durationMs == null ? '-' : fmt.duration(record.durationMs)}
          </DetailRow>
          <DetailRow label={t('managementHistory.colClient')} tip={t('managementHistory.colClientTip')}>
            {record.clientIp || '-'}
          </DetailRow>
          <DetailRow label={t('managementHistory.instance')} tip={t('managementHistory.instanceTip')}>
            {record.instanceId || '-'}
          </DetailRow>
          <DetailRow label={t('managementHistory.bodySize')} tip={t('managementHistory.bodySizeTip')}>
            {fmt.bytes(record.requestBodySize ?? 0)}
          </DetailRow>
          <DetailRow label={t('managementHistory.recordId')} tip={t('managementHistory.recordIdTip')}>
            <CopyableId value={record.guid} />
          </DetailRow>
        </dl>
        <div className="mh-detail__body">
          <div className="mh-detail__body-head">
            <span title={t('managementHistory.requestBodyTip')}>{t('managementHistory.requestBody')}</span>
            {body ? <CopyButton value={body} title={t('managementHistory.copyBodyTip')} /> : null}
          </div>
          {body ? (
            <pre className="mh-detail__pre">{body}</pre>
          ) : (
            <div className="mh-detail__empty" title={t('managementHistory.noBodyTip')}>
              {t('managementHistory.noBody')}
            </div>
          )}
        </div>
      </div>
    </Modal>
  );
}

ManagementHistoryDetailModal.propTypes = {
  open: PropTypes.bool,
  record: PropTypes.object,
  onClose: PropTypes.func,
  onViewJson: PropTypes.func,
};

/**
 * Management API history. On its own it has a page header; inside Analytics (`embedded`, the `management` tab)
 * the Analytics page header and toolbar sit above it instead.
 */
function ManagementHistoryView({ embedded = false }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, isAdmin } = useAuth();
  const { showError } = useApp();

  const [rangeId, setRangeId] = useState('day');
  const [timeseries, setTimeseries] = useState([]);
  const [distinctPrincipals, setDistinctPrincipals] = useState(null);
  const [chartLoading, setChartLoading] = useState(true);
  const [seriesNowMs, setSeriesNowMs] = useState(null);
  const [usageWindow, setUsageWindow] = useState(null);
  const [usageReload, setUsageReload] = useState(0);
  const [stats, setStats] = useState(null);
  const [filters, setFilters] = useState({ ...EMPTY_FILTERS });

  const debouncedUser = useDebounced(filters.user);
  const debouncedRoute = useDebounced(filters.route);
  const debouncedStatus = useDebounced(filters.status);
  const debouncedPath = useDebounced(filters.path);
  const queryFilters = useMemo(
    () =>
      managementHistoryQueryFilters({
        ...filters,
        user: debouncedUser,
        route: debouncedRoute,
        status: debouncedStatus,
        path: debouncedPath,
      }),
    [filters, debouncedUser, debouncedRoute, debouncedStatus, debouncedPath]
  );
  const table = useServerTable({
    tableKey: 'managementHistory',
    defaultPageSize: 50,
    fetchPage: (query) => (isAdmin ? apiClient.enumerateManagementHistory(query) : Promise.resolve(null)),
    filters: queryFilters,
  });

  const [viewRecord, setViewRecord] = useState(null);
  const [jsonRecord, setJsonRecord] = useState(null);

  const filtersActive = useMemo(() => Object.keys(EMPTY_FILTERS).some((k) => Boolean(filters[k])), [filters]);

  const updateFilter = (patch) => setFilters((prev) => ({ ...prev, ...patch }));
  const clearFilters = () => setFilters({ ...EMPTY_FILTERS });
  const showFailures = () => setFilters({ ...EMPTY_FILTERS, failedOnly: true });

  const statusFilter = useMemo(() => parseStatusFilter(filters.status), [filters.status]);

  const loadStats = useCallback(async () => {
    if (!isAdmin) return;
    try {
      setStats(await apiClient.getManagementHistoryStats());
    } catch {
      setStats(null);
    }
  }, [apiClient, isAdmin]);

  const loadTimeseries = useCallback(async () => {
    if (!isAdmin) return;
    const win = rangeWindow(rangeId);
    setUsageWindow({ start: win.start, end: win.end });
    setChartLoading(true);
    try {
      const data = await apiClient.getManagementHistoryTimeseries({
        start: win.start,
        end: win.end,
        intervalMinutes: win.intervalMinutes,
      });
      setTimeseries(Array.isArray(data?.buckets) ? data.buckets : []);
      setDistinctPrincipals(typeof data?.distinctPrincipals === 'number' ? data.distinctPrincipals : null);
      setSeriesNowMs(win.endMs);
    } catch {
      setTimeseries([]);
      setDistinctPrincipals(null);
    } finally {
      setChartLoading(false);
    }
  }, [apiClient, isAdmin, rangeId]);

  useEffect(() => {
    loadStats();
  }, [loadStats]);

  useEffect(() => {
    loadTimeseries();
  }, [loadTimeseries]);

  const refreshAll = () => {
    table.reload();
    loadStats();
    loadTimeseries();
    setUsageReload((value) => value + 1);
  };

  // AN-52: a bar of the usage panel filters the table to that user, or to the paths of that route group.
  const pickUsage = ({ user, routeGroup }) => {
    if (user) setFilters({ ...EMPTY_FILTERS, user });
    else if (routeGroup) setFilters({ ...EMPTY_FILTERS, path: `${apiClient?.basePath ?? '/_sb/v1.0'}/${routeGroup}` });
  };

  const handleBucketClick = (bucket) => {
    if (!bucket) return;
    const range = TIME_RANGES[rangeId] || TIME_RANGES.hour;
    const startMs = bucket.startMs != null ? bucket.startMs : Date.parse(bucket.bucketStartUtc);
    if (Number.isNaN(startMs)) return;
    updateFilter({ from: toLocalInputValue(startMs), to: toLocalInputValue(startMs + range.bucketMs) });
  };

  const openDetail = async (row, mode) => {
    try {
      const full = await apiClient.getManagementHistoryDetail(row.guid ?? row.id);
      const record = full || row;
      if (mode === 'json') setJsonRecord(record);
      else setViewRecord(record);
    } catch (err) {
      showError(err?.message || t('managementHistory.detailLoadError'));
    }
  };

  const rangeSummary = useMemo(() => summarizeBuckets(timeseries), [timeseries]);
  const rangeReady = !chartLoading || timeseries.length > 0;

  const columns = useMemo(
    () => [
      {
        key: 'timestampUtc',
        label: t('managementHistory.colWhen'),
        sortField: 'Created',
        tooltip: t('managementHistory.colWhenTip'),
        render: (r) => <span title={timestampTip(t, fmt, r.timestampUtc)}>{fmt.dateTime(r.timestampUtc)}</span>,
      },
      {
        key: 'principal',
        label: t('managementHistory.colPrincipal'),
        tooltip: t('managementHistory.colPrincipalTip'),
        render: (r) =>
          r.principal ? (
            <button
              type="button"
              className="mh-link"
              title={t('managementHistory.principalCellTip', { principal: r.principal })}
              onClick={(e) => {
                e.stopPropagation();
                updateFilter({ user: r.principal });
              }}
            >
              {r.principal}
            </button>
          ) : (
            <span className="mh-muted" title={t('managementHistory.anonymousTip')}>
              {t('managementHistory.anonymous')}
            </span>
          ),
      },
      {
        key: 'authMethod',
        label: t('managementHistory.colAuthMethod'),
        tooltip: t('managementHistory.colAuthMethodTip'),
        render: (r) => <Badge tone={AUTH_TONES[r.authMethod] || 'neutral'}>{r.authMethod || 'None'}</Badge>,
      },
      {
        key: 'httpMethod',
        label: t('managementHistory.colMethod'),
        tooltip: t('managementHistory.colMethodTip'),
        render: (r) => <MethodBadge method={r.httpMethod} />,
      },
      {
        key: 'routeTemplate',
        label: t('managementHistory.colRoute'),
        tooltip: t('managementHistory.colRouteTip'),
        sortField: 'Name',
        mono: true,
        render: (r) => (
          <span className="history-path" title={r.requestPath}>
            {r.routeTemplate}
          </span>
        ),
      },
      {
        key: 'statusCode',
        label: t('managementHistory.colStatus'),
        align: 'center',
        tooltip: t('managementHistory.colStatusTip'),
        render: (r) => <StatusBadge status={r.statusCode} title={statusTip(t, r.statusCode)} />,
      },
      {
        key: 'durationMs',
        label: t('managementHistory.colDuration'),
        align: 'end',
        tooltip: t('managementHistory.colDurationTip'),
        render: (r) => (r.durationMs == null ? '-' : fmt.duration(r.durationMs)),
      },
      {
        key: 'clientIp',
        label: t('managementHistory.colClient'),
        mono: true,
        tooltip: t('managementHistory.colClientTip'),
        render: (r) => r.clientIp || '-',
      },
      {
        key: 'actions',
        label: t('common.actions'),
        tooltip: t('managementHistory.colActionsTip'),
        align: 'end',
        isAction: true,
        width: 56,
        render: (r) => (
          <ActionMenu
            items={entityActions(t, {
              onView: () => openDetail(r, 'view'),
              onViewJson: () => openDetail(r, 'json'),
            })}
          />
        ),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, fmt]
  );

  if (!isAdmin) {
    return (
      <div className="view history-view">
        {embedded ? null : <PageHeader title={t('managementHistory.title')} subtitle={t('managementHistory.subtitle')} />}
        <EmptyState message={t('managementHistory.adminOnly')} hint={t('managementHistory.adminOnlyHint')} />
      </div>
    );
  }

  return (
    <div className="view history-view">
      {embedded ? null : <PageHeader title={t('managementHistory.title')} subtitle={t('managementHistory.subtitle')} />}

      <div className="history-chart" title={t('managementHistory.chartTip')}>
        <ActivityChart
          exportName="management-api-activity"
          data={timeseries}
          rangeId={rangeId}
          onRangeChange={setRangeId}
          onBucketClick={handleBucketClick}
          onRefresh={loadTimeseries}
          loading={chartLoading}
          nowMs={seriesNowMs || undefined}
        />
      </div>

      <div className="history-kpis">
        <div className="history-kpi" title={t('managementHistory.kpiRequestsTip')}>
          <Metric
            label={t('managementHistory.kpiRequests')}
            value={rangeReady ? fmt.number(rangeSummary.total) : '-'}
            note={stats ? t('kpi.allTimeCount', { count: fmt.number(stats.totalRequests ?? 0) }) : null}
            onClick={clearFilters}
          />
        </div>
        <div className="history-kpi" title={t('managementHistory.kpiFailuresTip')}>
          <Metric
            label={t('managementHistory.kpiFailures')}
            value={rangeReady ? fmt.number(rangeSummary.failure) : '-'}
            note={stats ? t('kpi.allTimeCount', { count: fmt.number(stats.failedRequests ?? 0) }) : null}
            tone={rangeSummary.failure > 0 ? 'danger' : 'neutral'}
            onClick={showFailures}
          />
        </div>
        <div className="history-kpi" title={t('managementHistory.kpiUsersTip')}>
          <Metric
            label={t('managementHistory.kpiUsers')}
            value={rangeReady && distinctPrincipals != null ? fmt.number(distinctPrincipals) : '-'}
          />
        </div>
      </div>

      <ManagementUsagePanel start={usageWindow?.start} end={usageWindow?.end} reloadKey={usageReload} onPick={pickUsage} />

      <FilterBar>
        <FilterGrid>
          <Field label={<span title={t('managementHistory.filterUserTip')}>{t('managementHistory.filterUser')}</span>}>
            <input
              type="text"
              className="sb-input"
              title={t('managementHistory.filterUserTip')}
              placeholder={t('managementHistory.userAny')}
              value={filters.user}
              onChange={(e) => updateFilter({ user: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('managementHistory.filterRouteTip')}>{t('managementHistory.filterRoute')}</span>}>
            <input
              type="text"
              className="sb-input"
              title={t('managementHistory.filterRouteTip')}
              placeholder="/_sb/v1.0/origins/{guid}"
              value={filters.route}
              onChange={(e) => updateFilter({ route: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('history.filterMethodTip')}>{t('history.filterMethod')}</span>}>
            <select
              className="sb-input"
              title={t('history.filterMethodTip')}
              value={filters.method}
              onChange={(e) => updateFilter({ method: e.target.value })}
            >
              <option value="">{t('history.methodAny')}</option>
              {HTTP_METHODS.map((m) => (
                <option key={m} value={m}>
                  {m}
                </option>
              ))}
            </select>
          </Field>
          <Field
            className="history-status-field"
            label={<span title={t('history.filterStatusTip')}>{t('history.filterStatus')}</span>}
            hint={
              statusFilter.valid ? null : (
                <span className="history-status-error" role="alert">
                  {t('history.statusInvalid', { term: statusFilter.invalidTerm })}
                </span>
              )
            }
          >
            <input
              type="text"
              className="sb-input"
              title={t('history.filterStatusTip')}
              aria-invalid={statusFilter.valid ? undefined : true}
              placeholder={t('history.statusAny')}
              value={filters.status}
              onChange={(e) => updateFilter({ status: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('history.filterPathTip')}>{t('history.filterPath')}</span>}>
            <input
              type="text"
              className="sb-input"
              title={t('history.filterPathTip')}
              value={filters.path}
              onChange={(e) => updateFilter({ path: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('history.filterFromTip')}>{t('history.filterFrom')}</span>}>
            <input
              type="datetime-local"
              className="sb-input"
              title={t('history.filterFromTip')}
              value={filters.from}
              onChange={(e) => updateFilter({ from: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('history.filterToTip')}>{t('history.filterTo')}</span>}>
            <input
              type="datetime-local"
              className="sb-input"
              title={t('history.filterToTip')}
              value={filters.to}
              onChange={(e) => updateFilter({ to: e.target.value })}
            />
          </Field>
          <Field label="">
            <label className="history-toggle" title={t('history.failedOnlyTip')}>
              <input
                type="checkbox"
                title={t('history.failedOnlyTip')}
                checked={filters.failedOnly}
                onChange={(e) => updateFilter({ failedOnly: e.target.checked })}
              />
              <span>{t('history.failedOnly')}</span>
            </label>
          </Field>
        </FilterGrid>
        {filtersActive && (
          <FilterActions>
            <button type="button" className="sb-btn sb-btn--ghost" title={t('history.clearFiltersTip')} onClick={clearFilters}>
              {t('common.clear')}
            </button>
          </FilterActions>
        )}
      </FilterBar>

      <ServerDataTable
        table={table}
        onRefresh={refreshAll}
        columns={columns}
        rowKey={(r) => r.guid ?? r.id}
        onRowClick={(r) => openDetail(r, 'view')}
        emptyMessage={filtersActive ? t('managementHistory.emptyNoMatch') : t('managementHistory.emptyNoCalls')}
        emptyHint={filtersActive ? t('common.clear') : t('table.emptyHint')}
      />

      <ManagementHistoryDetailModal
        open={Boolean(viewRecord)}
        record={viewRecord}
        onClose={() => setViewRecord(null)}
        onViewJson={() => {
          setJsonRecord(viewRecord);
          setViewRecord(null);
        }}
      />

      <JsonViewerModal
        open={Boolean(jsonRecord)}
        onClose={() => setJsonRecord(null)}
        data={jsonRecord}
        id={jsonRecord?.guid}
        title={t('managementHistory.detailTitle')}
      />
    </div>
  );
}

ManagementHistoryView.propTypes = {
  embedded: PropTypes.bool,
};

export default ManagementHistoryView;
