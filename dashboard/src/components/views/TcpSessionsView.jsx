import { useCallback, useEffect, useMemo, useState } from 'react';
import PropTypes from 'prop-types';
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
  Badge,
  FilterBar,
  Field,
  FilterGrid,
  FilterActions,
  EntityLookup,
} from '../ui';
import TcpSessionDetailsModal, {
  CLOSE_REASONS,
  OUTCOMES,
  FAILED_OUTCOMES,
  closeReasonLabel,
  closeReasonTip,
  outcomeLabel,
  outcomeTone,
  endPoint,
  preciseMs,
} from './TcpSessionDetailsModal';
import { timestampTip } from './RequestDetailsModal';
import './HistoryView.css';
import './TcpSessionsView.css';
import { useServerTable } from '../../hooks/useServerTable';
import { summarizeBuckets } from '../../utils/timeseries';
import { tcpEndpointLookup, tcpOriginLookup } from '../../utils/lookups';
import { MAX_RESULTS_CEILING } from '../../utils/enumeration';
import { historyWindow } from '../../utils/analytics';

const TEXT_DEBOUNCE_MS = 300;

const EMPTY_FILTERS = {
  listener: '',
  tcpEndpoint: '',
  origin: '',
  clientIp: '',
  closeReasons: [],
  outcomes: [],
  minDurationMs: '',
  minBytes: '',
  search: '',
  from: '',
  to: '',
};

// Chart series: one stacked segment per outcome group, in the order of the contract.
const OUTCOME_SERIES = [
  { key: 'clean', outcome: 'Clean', color: 'var(--color-success)' },
  { key: 'dialFailure', outcome: 'DialFailure', color: 'var(--color-danger)' },
  { key: 'resetOrTimeout', outcome: 'ResetOrTimeout', color: 'var(--color-warning)' },
  { key: 'rejected', outcome: 'Rejected', color: 'var(--color-accent)' },
  { key: 'drained', outcome: 'Drained', color: 'var(--color-info)' },
];

// Typed text waits for a pause before it becomes a server request.
function useDebounced(value, ms = TEXT_DEBOUNCE_MS) {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    if (debounced === value) return undefined;
    const id = setTimeout(() => setDebounced(value), ms);
    return () => clearTimeout(id);
  }, [value, ms, debounced]);
  return debounced;
}

// A non-negative number typed in a filter box, or undefined.
function nonNegative(value) {
  const s = String(value ?? '').trim();
  if (!s) return undefined;
  const n = Number(s);
  return Number.isFinite(n) && n >= 0 ? n : undefined;
}

/**
 * The server-side closed-session query for the filter bar (GET {base}/tcp-sessions). closeReason and outcome
 * are arrays that the API client joins with commas; a negative or non-numeric minimum is not sent.
 */
export function tcpSessionQueryFilters(filters) {
  return {
    listener: String(filters.listener || '').trim() || undefined,
    tcpEndpoint: filters.tcpEndpoint || undefined,
    origin: filters.origin || undefined,
    clientIp: String(filters.clientIp || '').trim() || undefined,
    closeReason: filters.closeReasons?.length ? [...filters.closeReasons] : undefined,
    outcome: filters.outcomes?.length ? [...filters.outcomes] : undefined,
    minDurationMs: nonNegative(filters.minDurationMs),
    minBytes: nonNegative(filters.minBytes),
    search: String(filters.search || '').trim() || undefined,
    createdAfterUtc: localInputToIso(filters.from),
    createdBeforeUtc: localInputToIso(filters.to),
  };
}

/** The live-session query: the live route takes only the identity filters and search. */
export function activeSessionQueryFilters(filters) {
  const q = tcpSessionQueryFilters(filters);
  return { listener: q.listener, tcpEndpoint: q.tcpEndpoint, origin: q.origin, clientIp: q.clientIp, search: q.search };
}

// Converts a millisecond timestamp into the value format a datetime-local input expects, in local time.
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

const selectedValues = (e) => [...e.target.selectedOptions].map((o) => o.value);

/**
 * The filters and chart range a link opens TCP Sessions with. Analytics click-through from TCP charts and the old
 * `/dashboard/tcp-sessions` address both pass them in the query string: `listener`, `tcpEndpoint`, `origin`,
 * comma-separated `outcome` and `closeReason` lists (unknown values are dropped, case is ignored), a custom window
 * as `from` and `to` (ISO 8601), or a preset `range`.
 */
export function tcpSessionStateFromSearch(searchParams, nowMs = Date.now()) {
  const values = (name) =>
    String(searchParams.get(name) || '')
      .split(',')
      .map((value) => value.trim())
      .filter(Boolean);
  const single = (name) => {
    const list = values(name);
    return list.length === 1 ? list[0] : '';
  };
  const known = (name, allowed) => {
    const lower = allowed.map((value) => value.toLowerCase());
    return [...new Set(values(name).map((value) => allowed[lower.indexOf(value.toLowerCase())]).filter(Boolean))];
  };
  const filters = {
    ...EMPTY_FILTERS,
    listener: single('listener'),
    tcpEndpoint: single('tcpEndpoint'),
    origin: single('origin'),
    outcomes: known('outcome', OUTCOMES),
    closeReasons: known('closeReason', CLOSE_REASONS),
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
 * TCP Sessions. On its own it has a page header; inside Analytics (`embedded`, the `tcp-sessions` tab) the
 * Analytics page header and toolbar sit above it instead, and the cleanup button moves to a row of its own.
 */
function TcpSessionsView({ embedded = false }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const [searchParams] = useSearchParams();
  const [initial] = useState(() => tcpSessionStateFromSearch(searchParams));

  // Chart state.
  const [rangeId, setRangeId] = useState(initial.rangeId);
  const [timeseries, setTimeseries] = useState([]);
  const [chartLoading, setChartLoading] = useState(true);
  const [seriesNowMs, setSeriesNowMs] = useState(null);

  // KPI stats.
  const [stats, setStats] = useState(null);

  // Filters, seeded from the address (Analytics click-through filters and window).
  const [filters, setFilters] = useState(initial.filters);
  const tcpEndpoints = useMemo(() => tcpEndpointLookup(apiClient), [apiClient]);
  const origins = useMemo(() => tcpOriginLookup(apiClient), [apiClient]);

  // TCP listener IDs for the listener filter (GET /listeners). Null when they cannot be read; the filter is
  // then a text box for a typed listener ID.
  const [listenerIds, setListenerIds] = useState(null);
  useEffect(() => {
    let cancelled = false;
    Promise.resolve(apiClient.enumerateListeners ? apiClient.enumerateListeners({ maxResults: MAX_RESULTS_CEILING }) : null)
      .then((result) => {
        if (cancelled) return;
        const objects = Array.isArray(result?.objects) ? result.objects : null;
        setListenerIds(objects ? objects.filter((l) => l && l.id && l.type === 'Tcp').map((l) => l.id) : null);
      })
      .catch(() => {
        if (!cancelled) setListenerIds(null);
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient]);

  // Tables: one server page at a time, every filter applied by the server.
  const debouncedListener = useDebounced(filters.listener);
  const debouncedClientIp = useDebounced(filters.clientIp);
  const debouncedSearch = useDebounced(filters.search);
  const debouncedMinDuration = useDebounced(filters.minDurationMs);
  const debouncedMinBytes = useDebounced(filters.minBytes);
  const debounced = useMemo(
    () => ({
      ...filters,
      listener: debouncedListener,
      clientIp: debouncedClientIp,
      search: debouncedSearch,
      minDurationMs: debouncedMinDuration,
      minBytes: debouncedMinBytes,
    }),
    [filters, debouncedListener, debouncedClientIp, debouncedSearch, debouncedMinDuration, debouncedMinBytes]
  );
  const queryFilters = useMemo(() => tcpSessionQueryFilters(debounced), [debounced]);
  const activeFilters = useMemo(() => activeSessionQueryFilters(debounced), [debounced]);

  const table = useServerTable({
    tableKey: 'tcpSessions',
    defaultPageSize: 50,
    fetchPage: (query) => apiClient.enumerateTcpSessions(query),
    filters: queryFilters,
    errorMessage: t('tcpSessions.loadError'),
  });
  const liveTable = useServerTable({
    tableKey: 'tcpSessionsActive',
    defaultPageSize: 25,
    fetchPage: (query) => apiClient.enumerateActiveTcpSessions(query),
    filters: activeFilters,
    errorMessage: t('tcpSessions.liveLoadError'),
  });

  // Modals.
  const [viewRecord, setViewRecord] = useState(null);
  const [jsonRecord, setJsonRecord] = useState(null);
  const [cleanupOpen, setCleanupOpen] = useState(false);
  const [cleanupDays, setCleanupDays] = useState('30');
  const [cleaning, setCleaning] = useState(false);

  const filtersActive = useMemo(
    () =>
      Boolean(
        filters.listener ||
          filters.tcpEndpoint ||
          filters.origin ||
          filters.clientIp ||
          filters.closeReasons.length ||
          filters.outcomes.length ||
          filters.minDurationMs ||
          filters.minBytes ||
          filters.search ||
          filters.from ||
          filters.to
      ),
    [filters]
  );

  const updateFilter = (patch) => {
    setFilters((prev) => ({ ...prev, ...patch }));
  };

  const clearFilters = () => {
    setFilters({ ...EMPTY_FILTERS });
  };

  // "Failed" KPI card: failed outcomes only, other filters cleared.
  const showFailures = () => {
    setFilters({ ...EMPTY_FILTERS, outcomes: [...FAILED_OUTCOMES] });
  };

  // ---- Stats ----
  const loadStats = useCallback(async () => {
    try {
      const data = await apiClient.getTcpSessionStats();
      setStats(data);
    } catch {
      setStats(null);
    }
  }, [apiClient]);

  // ---- Timeseries (chart) ----
  const loadTimeseries = useCallback(async () => {
    const win = rangeWindow(rangeId);
    setChartLoading(true);
    try {
      const data = await apiClient.getTcpSessionTimeseries({
        start: win.start,
        end: win.end,
        intervalMinutes: win.intervalMinutes,
      });
      setTimeseries(Array.isArray(data?.buckets) ? data.buckets : Array.isArray(data) ? data : []);
      setSeriesNowMs(win.endMs);
    } catch {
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

  const refreshLive = () => {
    liveTable.reload();
    loadStats();
  };

  // Clicking a chart bucket scopes the from/to filters (ClosedUtc) to that bucket's window.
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
      const full = await apiClient.getTcpSessionDetail(row.connectionGuid ?? row.id);
      const record = full || row;
      if (mode === 'json') setJsonRecord(record);
      else setViewRecord(record);
    } catch (err) {
      showError(err?.message || t('tcpSessions.detailLoadError'));
    }
  };

  const cleanupDaysValue = Number.parseInt(cleanupDays, 10);
  const cleanupValid = Number.isFinite(cleanupDaysValue) && cleanupDaysValue > 0;

  const confirmCleanup = async () => {
    if (!cleanupValid) {
      showError(t('tcpSessions.cleanupDaysInvalid'));
      return;
    }
    setCleaning(true);
    try {
      const result = await apiClient.runTcpSessionCleanup(cleanupDaysValue);
      showSuccess(t('tcpSessions.cleanupDone', { count: fmt.number(result?.deletedRecords ?? 0) }));
      setCleanupOpen(false);
      refreshAll();
    } catch (err) {
      showError(err?.message || t('tcpSessions.cleanupError'));
    } finally {
      setCleaning(false);
    }
  };

  // ---- KPIs ----
  // The tiles describe the same window as the activity chart above them; all-time counts from
  // /tcp-sessions/stats are shown as notes. Active now is this instance's open connections.
  const rangeSummary = useMemo(() => summarizeBuckets(timeseries), [timeseries]);
  const rangeReady = !chartLoading || timeseries.length > 0;

  const chartSeries = useMemo(
    () =>
      OUTCOME_SERIES.map((s) => ({
        key: s.key,
        color: s.color,
        label: outcomeLabel(t, s.outcome),
        tip: t(`tcpSessions.outcomeTips.${s.outcome}`),
      })),
    [t]
  );

  // ---- Shared cells ----
  const idCell = (value, cellTipKey, noneTipKey) =>
    value ? (
      <span title={t(cellTipKey, { value })}>{value}</span>
    ) : (
      <span title={t(noneTipKey)}>-</span>
    );

  const bytesCell = (r) => {
    const inBytes = Number(r.bytesFromClient) || 0;
    const outBytes = Number(r.bytesToClient) || 0;
    return (
      <span
        title={t('tcpSessions.bytesCellTip', {
          fromClient: fmt.number(inBytes),
          toClient: fmt.number(outBytes),
        })}
      >
        {fmt.bytes(inBytes)} / {fmt.bytes(outBytes)}
      </span>
    );
  };

  const clientCell = (r) => {
    const client = endPoint(r.clientAddress, r.clientPort);
    return client ? <span title={t('tcpSessions.clientCellTip', { client })}>{client}</span> : '-';
  };

  const sniCell = (r) =>
    r.sniHostname ? (
      <span title={t('tcpSessions.sniCellTip', { sni: r.sniHostname })}>{r.sniHostname}</span>
    ) : (
      <span title={t('tcpSessions.sniNoneTip')}>-</span>
    );

  // ---- Closed-session columns ----
  const columns = useMemo(
    () => [
      {
        key: 'closedUtc',
        label: t('tcpSessions.colClosed'),
        sortField: 'Created',
        tooltip: t('tcpSessions.colClosedTip'),
        render: (r) => <span title={timestampTip(t, fmt, r.closedUtc)}>{fmt.dateTime(r.closedUtc)}</span>,
      },
      {
        key: 'clientAddress',
        label: t('tcpSessions.colClient'),
        sortField: 'Name',
        tooltip: t('tcpSessions.colClientTip'),
        mono: true,
        render: clientCell,
      },
      {
        key: 'listenerId',
        label: t('tcpSessions.colListener'),
        tooltip: t('tcpSessions.colListenerTip'),
        mono: true,
        render: (r) => idCell(r.listenerId, 'tcpSessions.listenerCellTip', 'tcpSessions.noneValueTip'),
      },
      {
        key: 'tcpEndpointIdentifier',
        label: t('tcpSessions.colEndpoint'),
        tooltip: t('tcpSessions.colEndpointTip'),
        mono: true,
        render: (r) => idCell(r.tcpEndpointIdentifier, 'tcpSessions.endpointCellTip', 'tcpSessions.endpointNoneTip'),
      },
      {
        key: 'originIdentifier',
        label: t('tcpSessions.colOrigin'),
        tooltip: t('tcpSessions.colOriginTip'),
        mono: true,
        render: (r) => idCell(r.originIdentifier, 'tcpSessions.originCellTip', 'tcpSessions.originNoneTip'),
      },
      {
        key: 'durationMs',
        label: t('tcpSessions.colDuration'),
        align: 'end',
        tooltip: t('tcpSessions.colDurationTip'),
        render: (r) => (
          <span title={t('tcpSessions.durationCellTip', { ms: fmt.number(r.durationMs ?? 0) })}>
            {preciseMs(fmt, r.durationMs)}
          </span>
        ),
      },
      {
        key: 'bytes',
        label: t('tcpSessions.colBytes'),
        align: 'end',
        tooltip: t('tcpSessions.colBytesTip'),
        render: bytesCell,
      },
      {
        key: 'closeReason',
        label: t('tcpSessions.colCloseReason'),
        tooltip: t('tcpSessions.colCloseReasonTip'),
        render: (r) => (
          <Badge tone={outcomeTone(r.outcome)} title={closeReasonTip(t, r.closeReason)}>
            {closeReasonLabel(t, r.closeReason)}
          </Badge>
        ),
      },
      {
        key: 'sniHostname',
        label: t('tcpSessions.colSni'),
        tooltip: t('tcpSessions.colSniTip'),
        mono: true,
        defaultHidden: true,
        render: sniCell,
      },
      {
        key: 'actions',
        label: t('common.actions'),
        tooltip: t('tcpSessions.colActionsTip'),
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

  // ---- Live-session columns ----
  const liveColumns = useMemo(
    () => [
      {
        key: 'connectedUtc',
        label: t('tcpSessions.colConnected'),
        sortField: 'Created',
        tooltip: t('tcpSessions.colConnectedTip'),
        render: (r) => <span title={timestampTip(t, fmt, r.connectedUtc)}>{fmt.dateTime(r.connectedUtc)}</span>,
      },
      {
        key: 'ageMs',
        label: t('tcpSessions.colAge'),
        align: 'end',
        tooltip: t('tcpSessions.colAgeTip'),
        render: (r) => <span title={t('tcpSessions.colAgeTip')}>{preciseMs(fmt, r.ageMs)}</span>,
      },
      {
        key: 'clientAddress',
        label: t('tcpSessions.colClient'),
        sortField: 'Name',
        tooltip: t('tcpSessions.colClientTip'),
        mono: true,
        render: clientCell,
      },
      {
        key: 'listenerId',
        label: t('tcpSessions.colListener'),
        tooltip: t('tcpSessions.colListenerTip'),
        mono: true,
        render: (r) => idCell(r.listenerId, 'tcpSessions.listenerCellTip', 'tcpSessions.noneValueTip'),
      },
      {
        key: 'tcpEndpointIdentifier',
        label: t('tcpSessions.colEndpoint'),
        tooltip: t('tcpSessions.colEndpointTip'),
        mono: true,
        render: (r) => idCell(r.tcpEndpointIdentifier, 'tcpSessions.endpointCellTip', 'tcpSessions.endpointNoneTip'),
      },
      {
        key: 'originIdentifier',
        label: t('tcpSessions.colOrigin'),
        tooltip: t('tcpSessions.colOriginTip'),
        mono: true,
        render: (r) => idCell(r.originIdentifier, 'tcpSessions.originCellTip', 'tcpSessions.originConnectingTip'),
      },
      {
        key: 'bytes',
        label: t('tcpSessions.colBytes'),
        align: 'end',
        tooltip: t('tcpSessions.colBytesTip'),
        render: bytesCell,
      },
      {
        key: 'sniHostname',
        label: t('tcpSessions.colSni'),
        tooltip: t('tcpSessions.colSniTip'),
        mono: true,
        defaultHidden: true,
        render: sniCell,
      },
      {
        key: 'draining',
        label: t('tcpSessions.colState'),
        tooltip: t('tcpSessions.colStateTip'),
        render: (r) =>
          r.draining ? (
            <Badge tone="warning" title={t('tcpSessions.drainingTip')}>
              {t('tcpSessions.draining')}
            </Badge>
          ) : (
            <Badge tone="success" title={t('tcpSessions.openTip')}>
              {t('tcpSessions.open')}
            </Badge>
          ),
      },
      {
        key: 'actions',
        label: t('common.actions'),
        tooltip: t('tcpSessions.colLiveActionsTip'),
        align: 'end',
        isAction: true,
        width: 56,
        render: (r) => <ActionMenu items={entityActions(t, { onViewJson: () => setJsonRecord(r) })} />,
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, fmt]
  );

  const emptyMessage = filtersActive ? t('tcpSessions.emptyNoMatch') : t('tcpSessions.emptyNoSessions');
  const liveEmptyMessage = filtersActive ? t('tcpSessions.liveEmptyNoMatch') : t('tcpSessions.liveEmpty');

  const failedNote =
    stats ? t('kpi.allTimeCount', { count: fmt.number(stats.failedSessions ?? 0) }) : null;

  const cleanupButton = (
    <button
      type="button"
      className="sb-btn sb-btn--ghost"
      title={t('tcpSessions.cleanupTip')}
      onClick={() => setCleanupOpen(true)}
    >
      {t('tcpSessions.cleanup')}
    </button>
  );

  return (
    <div className="view history-view tcp-sessions-view">
      {embedded ? (
        <div className="tcp-sessions-actions">{cleanupButton}</div>
      ) : (
        <PageHeader title={t('tcpSessions.title')} subtitle={t('tcpSessions.subtitle')} actions={cleanupButton} />
      )}

      <div className="history-chart" title={t('tcpSessions.chartTip')}>
        <ActivityChart
          exportName="tcp-session-activity"
          data={timeseries}
          rangeId={rangeId}
          onRangeChange={setRangeId}
          onBucketClick={handleBucketClick}
          onRefresh={loadTimeseries}
          loading={chartLoading}
          nowMs={seriesNowMs || undefined}
          title={t('tcpSessions.chartTitle')}
          series={chartSeries}
        />
      </div>

      <div className="history-kpis">
        <div className="history-kpi" title={t('tcpSessions.kpiTotalTip')}>
          <Metric
            label={t('tcpSessions.kpiTotal')}
            value={rangeReady ? fmt.number(rangeSummary.total) : '-'}
            note={stats ? t('kpi.allTimeCount', { count: fmt.number(stats.totalSessions ?? 0) }) : null}
            onClick={clearFilters}
          />
        </div>
        <div className="history-kpi" title={t('tcpSessions.kpiFailedTip')}>
          <Metric
            label={t('tcpSessions.kpiFailed')}
            value={rangeReady ? fmt.number(rangeSummary.failure) : '-'}
            note={failedNote}
            tone={rangeSummary.failure > 0 ? 'danger' : 'neutral'}
            onClick={showFailures}
          />
        </div>
        <div className="history-kpi" title={t('tcpSessions.kpiSuccessRateTip')}>
          <Metric
            label={t('tcpSessions.kpiSuccessRate')}
            value={rangeReady && rangeSummary.successRate != null ? fmt.percent(rangeSummary.successRate, 1) : '-'}
            note={stats?.successRate != null ? t('kpi.allTimeRate', { rate: fmt.percent(stats.successRate, 1) }) : null}
            tone="success"
          />
        </div>
        <div className="history-kpi" title={t('tcpSessions.kpiActiveTip')}>
          <Metric
            label={t('tcpSessions.kpiActive')}
            value={stats ? fmt.number(stats.activeSessions ?? 0) : '-'}
            tone="info"
          />
        </div>
      </div>

      <FilterBar>
        <FilterGrid>
          <Field label={<span title={t('tcpSessions.filterListenerTip')}>{t('tcpSessions.filterListener')}</span>}>
            {Array.isArray(listenerIds) ? (
              <select
                className="sb-input"
                title={t('tcpSessions.filterListenerTip')}
                aria-label={t('tcpSessions.filterListener')}
                value={filters.listener}
                onChange={(e) => updateFilter({ listener: e.target.value })}
              >
                <option value="">{t('tcpSessions.listenerAny')}</option>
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
                title={t('tcpSessions.filterListenerTip')}
                aria-label={t('tcpSessions.filterListener')}
                placeholder={t('tcpSessions.listenerAny')}
                value={filters.listener}
                onChange={(e) => updateFilter({ listener: e.target.value })}
              />
            )}
          </Field>
          <Field label={<span title={t('tcpSessions.filterEndpointTip')}>{t('tcpSessions.filterEndpoint')}</span>}>
            {isAdmin ? (
              <EntityLookup
                value={filters.tcpEndpoint}
                onChange={(identifier) => updateFilter({ tcpEndpoint: identifier })}
                fetchPage={tcpEndpoints.fetchPage}
                resolve={tcpEndpoints.resolve}
                getValue={tcpEndpoints.getValue}
                getLabel={tcpEndpoints.getLabel}
                inputClassName="sb-input"
                placeholder={t('tcpSessions.endpointAny')}
                ariaLabel={t('tcpSessions.filterEndpoint')}
                title={t('tcpSessions.filterEndpointTip')}
              />
            ) : (
              <input
                type="text"
                className="sb-input"
                title={t('tcpSessions.filterEndpointTip')}
                aria-label={t('tcpSessions.filterEndpoint')}
                placeholder={t('tcpSessions.endpointAny')}
                value={filters.tcpEndpoint}
                onChange={(e) => updateFilter({ tcpEndpoint: e.target.value.trim() })}
              />
            )}
          </Field>
          <Field label={<span title={t('tcpSessions.filterOriginTip')}>{t('tcpSessions.filterOrigin')}</span>}>
            <EntityLookup
              value={filters.origin}
              onChange={(identifier) => updateFilter({ origin: identifier })}
              fetchPage={origins.fetchPage}
              resolve={origins.resolve}
              getValue={origins.getValue}
              getLabel={origins.getLabel}
              getDetail={origins.getDetail}
              inputClassName="sb-input"
              placeholder={t('tcpSessions.originAny')}
              ariaLabel={t('tcpSessions.filterOrigin')}
              title={t('tcpSessions.filterOriginTip')}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterClientIpTip')}>{t('tcpSessions.filterClientIp')}</span>}>
            <input
              type="text"
              className="sb-input"
              title={t('tcpSessions.filterClientIpTip')}
              aria-label={t('tcpSessions.filterClientIp')}
              value={filters.clientIp}
              onChange={(e) => updateFilter({ clientIp: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterSearchTip')}>{t('tcpSessions.filterSearch')}</span>}>
            <input
              type="text"
              className="sb-input"
              title={t('tcpSessions.filterSearchTip')}
              aria-label={t('tcpSessions.filterSearch')}
              value={filters.search}
              onChange={(e) => updateFilter({ search: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterMinDurationTip')}>{t('tcpSessions.filterMinDuration')}</span>}>
            <input
              type="number"
              min="0"
              className="sb-input"
              title={t('tcpSessions.filterMinDurationTip')}
              aria-label={t('tcpSessions.filterMinDuration')}
              value={filters.minDurationMs}
              onChange={(e) => updateFilter({ minDurationMs: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterMinBytesTip')}>{t('tcpSessions.filterMinBytes')}</span>}>
            <input
              type="number"
              min="0"
              step="1"
              className="sb-input"
              title={t('tcpSessions.filterMinBytesTip')}
              aria-label={t('tcpSessions.filterMinBytes')}
              value={filters.minBytes}
              onChange={(e) => updateFilter({ minBytes: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterFromTip')}>{t('tcpSessions.filterFrom')}</span>}>
            <input
              type="datetime-local"
              className="sb-input"
              title={t('tcpSessions.filterFromTip')}
              value={filters.from}
              onChange={(e) => updateFilter({ from: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterToTip')}>{t('tcpSessions.filterTo')}</span>}>
            <input
              type="datetime-local"
              className="sb-input"
              title={t('tcpSessions.filterToTip')}
              value={filters.to}
              onChange={(e) => updateFilter({ to: e.target.value })}
            />
          </Field>
          <Field label={<span title={t('tcpSessions.filterOutcomeTip')}>{t('tcpSessions.filterOutcome')}</span>}>
            <select
              multiple
              size={5}
              className="sb-input tcp-sessions-multi"
              title={t('tcpSessions.filterOutcomeTip')}
              aria-label={t('tcpSessions.filterOutcome')}
              value={filters.outcomes}
              onChange={(e) => updateFilter({ outcomes: selectedValues(e) })}
            >
              {OUTCOMES.map((o) => (
                <option key={o} value={o} title={t(`tcpSessions.outcomeTips.${o}`)}>
                  {outcomeLabel(t, o)}
                </option>
              ))}
            </select>
          </Field>
          <Field label={<span title={t('tcpSessions.filterCloseReasonTip')}>{t('tcpSessions.filterCloseReason')}</span>}>
            <select
              multiple
              size={5}
              className="sb-input tcp-sessions-multi"
              title={t('tcpSessions.filterCloseReasonTip')}
              aria-label={t('tcpSessions.filterCloseReason')}
              value={filters.closeReasons}
              onChange={(e) => updateFilter({ closeReasons: selectedValues(e) })}
            >
              {CLOSE_REASONS.map((r) => (
                <option key={r} value={r} title={closeReasonTip(t, r)}>
                  {closeReasonLabel(t, r)}
                </option>
              ))}
            </select>
          </Field>
        </FilterGrid>
        {filtersActive && (
          <FilterActions>
            <button
              type="button"
              className="sb-btn sb-btn--ghost"
              title={t('tcpSessions.clearFiltersTip')}
              onClick={clearFilters}
            >
              {t('common.clear')}
            </button>
          </FilterActions>
        )}
      </FilterBar>

      <section className="tcp-sessions-section">
        <h2 className="tcp-sessions-section__title" title={t('tcpSessions.closedSectionTip')}>
          {t('tcpSessions.closedSection')}
        </h2>
        <ServerDataTable
          table={table}
          onRefresh={refreshAll}
          columns={columns}
          rowKey={(r) => r.connectionGuid ?? r.id}
          onRowClick={(r) => openDetail(r, 'view')}
          emptyMessage={emptyMessage}
          emptyHint={filtersActive ? t('common.clear') : t('table.emptyHint')}
        />
      </section>

      <section className="tcp-sessions-section">
        <h2 className="tcp-sessions-section__title" title={t('tcpSessions.liveSectionTip')}>
          {t('tcpSessions.liveSection')}
        </h2>
        <ServerDataTable
          table={liveTable}
          onRefresh={refreshLive}
          columns={liveColumns}
          rowKey={(r) => r.connectionGuid}
          onRowClick={(r) => setJsonRecord(r)}
          emptyMessage={liveEmptyMessage}
          emptyHint={filtersActive ? t('common.clear') : t('table.emptyHint')}
        />
      </section>

      <TcpSessionDetailsModal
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
        id={jsonRecord?.connectionGuid}
        title={t('tcpSessions.detailTitle')}
      />

      <ConfirmModal
        open={cleanupOpen}
        onCancel={() => setCleanupOpen(false)}
        onConfirm={confirmCleanup}
        variant="danger"
        title={t('tcpSessions.cleanupTitle')}
        message={
          <div className="tcp-sessions-cleanup">
            <p>{t('tcpSessions.cleanupMessage')}</p>
            <Field label={<span title={t('tcpSessions.cleanupDaysTip')}>{t('tcpSessions.cleanupDays')}</span>}>
              <input
                type="number"
                min="1"
                step="1"
                className="sb-input"
                title={t('tcpSessions.cleanupDaysTip')}
                aria-label={t('tcpSessions.cleanupDays')}
                value={cleanupDays}
                onChange={(e) => setCleanupDays(e.target.value)}
              />
            </Field>
          </div>
        }
        confirmLabel={t('common.delete')}
        busy={cleaning}
      />
    </div>
  );
}

TcpSessionsView.propTypes = {
  embedded: PropTypes.bool,
};

export default TcpSessionsView;
