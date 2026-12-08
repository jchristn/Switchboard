import { useCallback, useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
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
  ConfirmModal,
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
  EntityLookup,
} from '../ui';
import RequestDetailsModal, { statusTip, timestampTip } from './RequestDetailsModal';
import './HistoryView.css';
import { useServerTable } from '../../hooks/useServerTable';
import { parseStatusFilter } from '../../utils/statusFilter';
import { summarizeBuckets } from '../../utils/timeseries';
import { endpointLookup, originLookup } from '../../utils/lookups';
import { MAX_RESULTS_CEILING } from '../../utils/enumeration';
import { historyWindow } from '../../utils/analytics';

const HTTP_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];

const TEXT_DEBOUNCE_MS = 300;

const EMPTY_FILTERS = {
  method: '',
  status: '',
  path: '',
  from: '',
  to: '',
  failedOnly: false,
  endpoint: '',
  origin: '',
  listener: '',
};

// Typed text (status grammar, path) waits for a pause before it becomes a server request.
function useDebounced(value, ms = TEXT_DEBOUNCE_MS) {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    if (debounced === value) return undefined;
    const id = setTimeout(() => setDebounced(value), ms);
    return () => clearTimeout(id);
  }, [value, ms, debounced]);
  return debounced;
}

/**
 * The server-side history query for the filter bar: every filter goes to the server
 * (GET {base}/history), which applies them to the whole retained history before paging.
 * `status` uses the statusFilter grammar and is only sent when it parses.
 */
export function historyQueryFilters(filters) {
  const status = String(filters.status || '').trim();
  const parsed = parseStatusFilter(status);
  return {
    method: filters.method || undefined,
    status: status && parsed.valid ? status : undefined,
    success: filters.failedOnly ? false : undefined,
    endpoint: filters.endpoint || undefined,
    origin: filters.origin || undefined,
    listener: String(filters.listener || '').trim() || undefined,
    search: String(filters.path || '').trim() || undefined,
    createdAfterUtc: localInputToIso(filters.from),
    createdBeforeUtc: localInputToIso(filters.to),
  };
}

// Converts a millisecond timestamp into the value format a datetime-local input
// expects ("YYYY-MM-DDTHH:mm") in the viewer's local time.
function toLocalInputValue(ms) {
  const d = new Date(ms);
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(
    d.getMinutes()
  )}`;
}

// Converts a datetime-local value (local time) into an ISO8601 UTC string for the API.
function localInputToIso(value) {
  if (!value) return undefined;
  const ms = Date.parse(value);
  if (Number.isNaN(ms)) return undefined;
  return new Date(ms).toISOString();
}

/**
 * The filters and chart range a link opens Request History with. Analytics click-through (AN-14) and the old
 * `/dashboard/history` address both pass them in the query string: `listener`, `endpoint`, `origin`, `status`
 * (statusFilter grammar), `failed=1`, a custom window as `from` and `to` (ISO 8601), or a preset `range`.
 */
export function historyStateFromSearch(searchParams, nowMs = Date.now()) {
  const single = (name) => {
    const values = String(searchParams.get(name) || '')
      .split(',')
      .map((value) => value.trim())
      .filter(Boolean);
    return values.length === 1 ? values[0] : '';
  };
  const filters = {
    ...EMPTY_FILTERS,
    failedOnly: searchParams.get('failed') === '1',
    listener: single('listener'),
    endpoint: single('endpoint'),
    origin: single('origin'),
    status: String(searchParams.get('status') || '').trim(),
  };
  let rangeId = TIME_RANGES[String(searchParams.get('range') || '').toLowerCase()] ? String(searchParams.get('range')).toLowerCase() : 'hour';
  if (searchParams.get('from') && searchParams.get('to')) {
    const win = historyWindow(searchParams, nowMs);
    if (win) {
      filters.from = toLocalInputValue(win.fromMs);
      filters.to = toLocalInputValue(win.toMs);
      // The chart shows the narrowest range that still reaches back to the window's start.
      rangeId = Object.keys(TIME_RANGES).find((id) => nowMs - TIME_RANGES[id].windowMs <= win.fromMs) || 'month';
    }
  }
  return { filters, rangeId };
}

/**
 * Request History. On its own it has a page header; inside Analytics (`embedded`, AD6) the Analytics page header
 * and toolbar sit above it instead.
 */
function HistoryView({ embedded = false }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient } = useAuth();
  const { showSuccess, showError } = useApp();
  const [searchParams] = useSearchParams();
  const [initial] = useState(() => historyStateFromSearch(searchParams));

  // Chart state.
  const [rangeId, setRangeId] = useState(initial.rangeId);
  const [timeseries, setTimeseries] = useState([]);
  const [chartLoading, setChartLoading] = useState(true);
  // The "now" the loaded series was fetched for; the chart draws exactly that window.
  const [seriesNowMs, setSeriesNowMs] = useState(null);

  // KPI stats.
  const [stats, setStats] = useState(null);

  // Filters, seeded from the address (`?failed=1`, Analytics click-through filters and window).
  const [filters, setFilters] = useState(initial.filters);
  const endpoints = useMemo(() => endpointLookup(apiClient), [apiClient]);
  const origins = useMemo(() => originLookup(apiClient), [apiClient]);

  // HTTP listener IDs for the listener filter (GET /listeners). Null when they cannot be read; the filter is
  // then a text box for a typed listener ID.
  const [listenerIds, setListenerIds] = useState(null);
  useEffect(() => {
    let cancelled = false;
    Promise.resolve(apiClient.enumerateListeners ? apiClient.enumerateListeners({ maxResults: MAX_RESULTS_CEILING }) : null)
      .then((result) => {
        if (cancelled) return;
        const objects = Array.isArray(result?.objects) ? result.objects : null;
        setListenerIds(objects ? objects.filter((l) => l && l.id && l.type === 'Http').map((l) => l.id) : null);
      })
      .catch(() => {
        if (!cancelled) setListenerIds(null);
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient]);

  // Table state: one server page at a time, every filter applied by the server.
  const debouncedStatus = useDebounced(filters.status);
  const debouncedPath = useDebounced(filters.path);
  const debouncedListener = useDebounced(filters.listener);
  const queryFilters = useMemo(
    () => historyQueryFilters({ ...filters, status: debouncedStatus, path: debouncedPath, listener: debouncedListener }),
    [filters, debouncedStatus, debouncedPath, debouncedListener]
  );
  const table = useServerTable({
    tableKey: 'history',
    defaultPageSize: 50,
    fetchPage: (query) => apiClient.enumerateHistory(query),
    filters: queryFilters,
  });

  // Modals.
  const [viewRecord, setViewRecord] = useState(null);
  const [jsonRecord, setJsonRecord] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleting, setDeleting] = useState(false);

  const filtersActive = useMemo(
    () =>
      Boolean(
        filters.method ||
          filters.status ||
          filters.path ||
          filters.from ||
          filters.to ||
          filters.failedOnly ||
          filters.endpoint ||
          filters.origin ||
          filters.listener
      ),
    [filters]
  );

  // Any filter change sends a new server query starting at page one (useServerTable resets the page).
  const updateFilter = (patch) => {
    setFilters((prev) => ({ ...prev, ...patch }));
  };

  const clearFilters = () => {
    setFilters({ ...EMPTY_FILTERS });
  };

  // "Failures" KPI card: failed requests only (success=false on the server), other filters cleared.
  const showFailures = () => {
    setFilters({ ...EMPTY_FILTERS, failedOnly: true });
  };

  const statusFilter = useMemo(() => parseStatusFilter(filters.status), [filters.status]);

  // ---- Stats ----
  const loadStats = useCallback(async () => {
    try {
      const data = await apiClient.getHistoryStats();
      setStats(data);
    } catch {
      setStats(null);
    }
  }, [apiClient]);

  // ---- Timeseries (chart) ----
  const loadTimeseries = useCallback(async () => {
    // Same aligned window as Overview (rangeWindow), so both charts and the KPI tiles agree.
    const win = rangeWindow(rangeId);
    setChartLoading(true);
    try {
      const data = await apiClient.getHistoryTimeseries({
        start: win.start,
        end: win.end,
        intervalMinutes: win.intervalMinutes,
      });
      // The endpoint returns { startUtc, endUtc, intervalMinutes, buckets: [...] }; the chart wants the buckets.
      setTimeseries(Array.isArray(data?.buckets) ? data.buckets : Array.isArray(data) ? data : []);
      setSeriesNowMs(win.endMs);
    } catch {
      // New endpoint may not exist yet (404) — render the chart empty rather than error.
      setTimeseries([]);
    } finally {
      setChartLoading(false);
    }
  }, [apiClient, rangeId]);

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
  };

  // Clicking a chart bucket scopes the from/to filters to that bucket's window.
  const handleBucketClick = (bucket) => {
    if (!bucket) return;
    const range = TIME_RANGES[rangeId] || TIME_RANGES.hour;
    const startMs = bucket.startMs != null ? bucket.startMs : Date.parse(bucket.bucketStartUtc);
    if (Number.isNaN(startMs)) return;
    updateFilter({
      from: toLocalInputValue(startMs),
      to: toLocalInputValue(startMs + range.bucketMs),
    });
  };

  // ---- Row actions ----
  const openDetail = async (row, mode) => {
    try {
      // Request history is keyed by RequestId (a GUID); the numeric Id is not populated, so it must
      // not take precedence or every lookup would resolve to 0.
      const id = row.requestId ?? row.id;
      const full = await apiClient.getHistoryDetail(id);
      const record = full || row;
      if (mode === 'json') setJsonRecord(record);
      else setViewRecord(record);
    } catch (err) {
      showError(err?.message || t('history.detailLoadError'));
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget) return;
    setDeleting(true);
    try {
      await apiClient.deleteHistory(deleteTarget.requestId ?? deleteTarget.id);
      showSuccess(t('history.deleted'));
      setDeleteTarget(null);
      refreshAll();
    } catch (err) {
      showError(err?.message || t('history.loadError'));
    } finally {
      setDeleting(false);
    }
  };

  // ---- KPIs ----
  // The tiles describe the same window as the activity chart above them (the selected range), so the
  // chart and the numbers always agree. All-time totals from /history/stats are shown as notes.
  const rangeSummary = useMemo(() => summarizeBuckets(timeseries), [timeseries]);
  const rangeReady = !chartLoading || timeseries.length > 0;

  // ---- Table columns ----
  const columns = useMemo(
    () => [
      {
        key: 'timestampUtc',
        label: t('history.colWhen'),
        sortField: 'Created',
        tooltip: t('history.colWhenTip'),
        render: (r) => <span title={timestampTip(t, fmt, r.timestampUtc)}>{fmt.dateTime(r.timestampUtc)}</span>,
      },
      {
        key: 'httpMethod',
        label: t('history.colMethod'),
        tooltip: t('history.colMethodTip'),
        render: (r) => (
          <MethodBadge
            method={r.httpMethod}
            title={t('history.methodCellTip', { method: String(r.httpMethod || '').toUpperCase() || '—' })}
          />
        ),
      },
      {
        key: 'requestPath',
        label: t('history.colPath'),
        tooltip: t('history.colPathTip'),
        sortField: 'Name',
        mono: true,
        render: (r) => (
          <span className="history-path" title={`${r.requestPath || ''}${r.queryString || ''}`}>
            {r.requestPath}
            {r.queryString ? <span className="history-path__query">{r.queryString}</span> : null}
          </span>
        ),
      },
      {
        key: 'statusCode',
        label: t('history.colStatus'),
        align: 'center',
        tooltip: t('history.colStatusTip'),
        render: (r) => <StatusBadge status={r.statusCode} title={statusTip(t, r.statusCode)} />,
      },
      {
        key: 'durationMs',
        label: t('history.colDuration'),
        align: 'end',
        tooltip: t('history.colDurationTip'),
        render: (r) =>
          r.durationMs == null ? (
            '—'
          ) : (
            <span
              title={t('history.durationCellTip', {
                duration: fmt.duration(r.durationMs),
                ms: fmt.number(r.durationMs),
              })}
            >
              {fmt.duration(r.durationMs)}
            </span>
          ),
      },
      {
        key: 'endpointIdentifier',
        label: t('history.colEndpoint'),
        tooltip: t('history.colEndpointTip'),
        mono: true,
        render: (r) =>
          r.endpointIdentifier ? (
            <span title={t('history.endpointCellTip', { endpoint: r.endpointIdentifier, origin: r.originIdentifier || '—' })}>
              {r.endpointIdentifier}
            </span>
          ) : (
            <span title={t('history.endpointNoneTip')}>—</span>
          ),
      },
      {
        key: 'listenerId',
        label: t('history.colListener'),
        tooltip: t('history.colListenerTip'),
        mono: true,
        render: (r) =>
          r.listenerId ? (
            <span title={t('history.listenerCellTip', { listener: r.listenerId })}>{r.listenerId}</span>
          ) : (
            <span title={t('history.listenerNoneTip')}>-</span>
          ),
      },
      {
        key: 'clientIp',
        label: t('history.colClient'),
        mono: true,
        tooltip: t('history.colClientTip'),
        render: (r) =>
          r.clientIp ? <span title={t('history.clientCellTip', { ip: r.clientIp })}>{r.clientIp}</span> : '—',
      },
      {
        key: 'actions',
        label: t('common.actions'),
        tooltip: t('history.colActionsTip'),
        align: 'end',
        isAction: true,
        width: 56,
        render: (r) => (
          <ActionMenu
            items={entityActions(t, {
              onView: () => openDetail(r, 'view'),
              onViewJson: () => openDetail(r, 'json'),
              onDelete: () => setDeleteTarget(r),
            })}
          />
        ),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, fmt]
  );

  const emptyMessage = filtersActive
    ? t('history.emptyNoMatch')
    : t('history.emptyNoTraffic');

  return (
    <div className="view history-view">
      {embedded ? null : <PageHeader title={t('history.title')} subtitle={t('history.subtitle')} />}

      <div className="history-chart" title={t('history.chartTip')}>
        <ActivityChart
          exportName="request-activity"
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
        <div className="history-kpi" title={t('history.kpiAllTip')}>
          <Metric
            label={t('history.kpiRetained')}
            value={rangeReady ? fmt.number(rangeSummary.total) : '—'}
            note={stats ? t('kpi.allTimeCount', { count: fmt.number(stats.totalRequests ?? 0) }) : null}
            onClick={clearFilters}
          />
        </div>
        <div className="history-kpi" title={t('history.kpiFailuresTip')}>
          <Metric
            label={t('history.kpiFailures')}
            value={rangeReady ? fmt.number(rangeSummary.failure) : '—'}
            note={stats ? t('kpi.allTimeCount', { count: fmt.number(stats.failedRequests ?? 0) }) : null}
            tone={rangeSummary.failure > 0 ? 'danger' : 'neutral'}
            onClick={showFailures}
          />
        </div>
        <div className="history-kpi" title={t('history.kpiSuccessRateTip')}>
          <Metric
            label={t('history.kpiSuccessRate')}
            value={rangeReady && rangeSummary.successRate != null ? fmt.percent(rangeSummary.successRate, 1) : '—'}
            note={stats?.successRate != null ? t('kpi.allTimeRate', { rate: fmt.percent(stats.successRate, 1) }) : null}
            tone="success"
          />
        </div>
        <div className="history-kpi" title={t('history.kpiAvgDurationTip')}>
          <Metric
            label={t('history.kpiAvgDuration')}
            value={rangeReady && rangeSummary.avgDurationMs != null ? fmt.duration(rangeSummary.avgDurationMs) : '—'}
          />
        </div>
      </div>

      <FilterBar>
          <FilterGrid>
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
            <Field label={<span title={t('history.filterEndpointTip')}>{t('history.filterEndpoint')}</span>}>
              <EntityLookup
                value={filters.endpoint}
                onChange={(identifier) => updateFilter({ endpoint: identifier })}
                fetchPage={endpoints.fetchPage}
                resolve={endpoints.resolve}
                getValue={endpoints.getValue}
                getLabel={endpoints.getLabel}
                inputClassName="sb-input"
                placeholder={t('history.endpointAny')}
                ariaLabel={t('history.filterEndpoint')}
                title={t('history.filterEndpointTip')}
              />
            </Field>
            <Field label={<span title={t('history.filterOriginTip')}>{t('history.filterOrigin')}</span>}>
              <EntityLookup
                value={filters.origin}
                onChange={(identifier) => updateFilter({ origin: identifier })}
                fetchPage={origins.fetchPage}
                resolve={origins.resolve}
                getValue={origins.getValue}
                getLabel={origins.getLabel}
                getDetail={origins.getDetail}
                inputClassName="sb-input"
                placeholder={t('history.originAny')}
                ariaLabel={t('history.filterOrigin')}
                title={t('history.filterOriginTip')}
              />
            </Field>
            <Field label={<span title={t('history.filterListenerTip')}>{t('history.filterListener')}</span>}>
              {Array.isArray(listenerIds) ? (
                <select
                  className="sb-input"
                  title={t('history.filterListenerTip')}
                  aria-label={t('history.filterListener')}
                  value={filters.listener}
                  onChange={(e) => updateFilter({ listener: e.target.value })}
                >
                  <option value="">{t('history.listenerAny')}</option>
                  {filters.listener && !listenerIds.includes(filters.listener) && (
                    <option value={filters.listener}>{filters.listener}</option>
                  )}
                  {listenerIds.map((id) => (
                    <option key={id} value={id}>
                      {id}
                    </option>
                  ))}
                </select>
              ) : (
                <input
                  type="text"
                  className="sb-input"
                  title={t('history.filterListenerTip')}
                  aria-label={t('history.filterListener')}
                  placeholder={t('history.listenerAny')}
                  value={filters.listener}
                  onChange={(e) => updateFilter({ listener: e.target.value })}
                />
              )}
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
              <button
                type="button"
                className="sb-btn sb-btn--ghost"
                title={t('history.clearFiltersTip')}
                onClick={clearFilters}
              >
                {t('common.clear')}
              </button>
            </FilterActions>
          )}
      </FilterBar>

      <ServerDataTable
        table={table}
        onRefresh={refreshAll}
        columns={columns}
        rowKey={(r) => r.requestId ?? r.guid ?? r.id}
        onRowClick={(r) => openDetail(r, 'view')}
        emptyMessage={emptyMessage}
        emptyHint={filtersActive ? t('common.clear') : t('table.emptyHint')}
      />

      <RequestDetailsModal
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
        id={jsonRecord?.requestId}
        title={t('history.detailTitle')}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        onCancel={() => setDeleteTarget(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('history.deleteConfirmTitle')}
        message={t('history.deleteConfirmMessage')}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}

export default HistoryView;
