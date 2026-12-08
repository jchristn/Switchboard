// AN-33 Slow requests (../../../../../archive/V7_ANALYTICS_PLAN.md F8, Latency view): the requests whose total time reached
// `Analytics.SlowRequestThresholdMs` and the TCP connections whose dial did, newest first, paged on the server
// (`/analytics/slow-requests`, EnumerationQuery and EnumerationResult) with the toolbar's window and filters. They
// are kept apart from request history, so sampled-out requests are here too. A row opens its details, with links
// to the request history (or TCP Sessions) around it and to the stored request when history kept one.

import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../../context/AuthContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { useServerTable } from '../../../hooks/useServerTable';
import { FILTER_KEYS, TCP_PROTOCOLS } from '../../../utils/analytics';
import { Modal, ServerDataTable, StatusBadge } from '../../ui';
import RequestDetailsModal from '../../views/RequestDetailsModal';
import { useAnalytics } from '../AnalyticsContext';

/** How far around a slow request the history link opens, in milliseconds. */
const HISTORY_MARGIN_MS = 60000;

/** The slow request filters for the toolbar's params and window (query names of `GET /analytics/slow-requests`). */
export function slowRequestFilters(params, timeWindow) {
  const filters = {};
  for (const key of FILTER_KEYS) if (params[key]) filters[key] = params[key];
  filters.createdAfterUtc = new Date(timeWindow.fromMs).toISOString();
  filters.createdBeforeUtc = new Date(timeWindow.toMs).toISOString();
  return filters;
}

/** Whether a slow record is a TCP connection. */
export const isTcpRecord = (record) => TCP_PROTOCOLS.includes(record?.protocol);

/**
 * The history selection around a slow record: its listener, endpoint (or TCP endpoint), origin, and a window from a
 * minute before it started to a minute after it ended. TCP records also carry their close reason.
 */
export function slowRecordSelection(record) {
  const start = new Date(record.createdUtc).getTime();
  const end = start + (Number(record.totalMs) || 0);
  const selection = {
    fromMs: start - HISTORY_MARGIN_MS,
    toMs: end + HISTORY_MARGIN_MS,
    listener: record.listenerId ?? undefined,
    origin: record.originIdentifier ?? undefined,
    protocol: record.protocol,
  };
  if (isTcpRecord(record)) {
    selection.tcpEndpoint = record.tcpEndpointIdentifier ?? undefined;
    selection.closeReason = record.closeReason ?? undefined;
  } else {
    selection.endpoint = record.endpointIdentifier ?? undefined;
    if (record.statusCode) selection.status = String(record.statusCode);
  }
  return selection;
}

function SlowRequestDetails({ record, onClose, onOpenStored, storedState }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { historyLinkFor } = useAnalytics();
  if (!record) return null;
  const tcp = isTcpRecord(record);
  const href = historyLinkFor(slowRecordSelection(record));
  const dash = '-';
  const rows = [
    ['created', fmt.dateTime(record.createdUtc)],
    ['instance', record.instanceId],
    ['listener', record.listenerId],
    ['protocol', t(`analytics.protocols.${record.protocol}`, { defaultValue: record.protocol })],
    tcp ? ['tcpEndpoint', record.tcpEndpointIdentifier] : ['endpoint', record.endpointIdentifier],
    ['origin', record.originIdentifier],
    tcp ? null : ['request', record.httpMethod || record.path ? `${record.httpMethod ?? ''} ${record.path ?? ''}`.trim() : null],
    tcp ? ['closeReason', record.closeReason] : ['status', record.statusCode ? `${record.statusCode} (${t(`analytics.http.sources.${record.source}`, { defaultValue: record.source ?? '' })})` : null],
    ['ttfb', f.latency(record.ttfbMs)],
    ['originTime', f.latency(record.originMs)],
    ['total', f.latency(record.totalMs)],
    ['bytes', `${fmt.bytes(record.bytesIn ?? 0)} / ${fmt.bytes(record.bytesOut ?? 0)}`],
    ['client', record.clientIp],
    tcp ? ['connection', record.connectionGuid] : ['requestId', record.requestId],
  ].filter(Boolean);
  return (
    <Modal open onClose={onClose} title={t('analytics.latency.slow.detailTitle')} subtitle={tcp ? record.connectionGuid : record.requestId} size="medium">
      <dl className="sb-an-slow-detail" data-testid="slow-request-detail">
        {rows.map(([key, value]) => (
          <div key={key} className="sb-an-slow-detail__row">
            <dt title={t(`analytics.latency.slow.fields.${key}Tip`)}>{t(`analytics.latency.slow.fields.${key}`)}</dt>
            <dd className="mono">{value === null || value === undefined || value === '' ? dash : value}</dd>
          </div>
        ))}
      </dl>
      <div className="sb-an-slow-detail__actions">
        {href ? (
          <Link className="sb-an-link" to={href} title={t(tcp ? 'analytics.latency.slow.openSessionsTip' : 'analytics.latency.slow.openHistoryTip')}>
            {t(tcp ? 'analytics.latency.slow.openSessions' : 'analytics.latency.slow.openHistory')}
          </Link>
        ) : null}
        {!tcp && record.requestId ? (
          <button type="button" className="sb-btn sb-btn--ghost sb-an-small-btn" onClick={onOpenStored} disabled={storedState === 'loading'} title={t('analytics.latency.slow.openStoredTip')}>
            {t('analytics.latency.slow.openStored')}
          </button>
        ) : null}
      </div>
      {storedState === 'missing' ? (
        <p className="sb-an-note" role="note">
          {t('analytics.latency.slow.notStored')}
        </p>
      ) : null}
    </Modal>
  );
}

/** AN-33 Slow requests. */
export default function SlowRequestsPanel() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { apiClient } = useAuth();
  const { params, window: timeWindow, refreshKey } = useAnalytics();
  const filters = useMemo(() => slowRequestFilters(params, timeWindow), [params, timeWindow]);
  const table = useServerTable({
    tableKey: 'analyticsSlowRequests',
    defaultPageSize: 25,
    fetchPage: (query) => apiClient.enumerateSlowRequests(query),
    filters,
    errorMessage: t('analytics.latency.slow.loadError'),
  });
  const { reload } = table;
  useEffect(() => {
    if (refreshKey) reload();
  }, [refreshKey, reload]);

  const [selected, setSelected] = useState(null);
  const [stored, setStored] = useState(null);
  const [storedState, setStoredState] = useState(null);
  const openStored = async () => {
    if (!selected?.requestId) return;
    setStoredState('loading');
    try {
      const record = await apiClient.getHistoryDetail(selected.requestId);
      setStored(record);
      setStoredState(null);
    } catch {
      setStoredState('missing');
    }
  };
  const close = () => {
    setSelected(null);
    setStoredState(null);
  };

  const dash = <span title={t('analytics.latency.slow.noneTip')}>-</span>;
  const columns = [
    {
      key: 'createdUtc',
      label: t('analytics.latency.slow.fields.created'),
      tooltip: t('analytics.latency.slow.fields.createdTip'),
      sortField: 'Created',
      render: (r) => fmt.dateTime(r.createdUtc),
    },
    { key: 'listenerId', label: t('analytics.latency.slow.fields.listener'), tooltip: t('analytics.latency.slow.fields.listenerTip'), mono: true, render: (r) => r.listenerId ?? dash },
    {
      key: 'protocol',
      label: t('analytics.latency.slow.fields.protocol'),
      tooltip: t('analytics.latency.slow.fields.protocolTip'),
      render: (r) => t(`analytics.protocols.${r.protocol}`, { defaultValue: r.protocol }),
    },
    {
      key: 'endpoint',
      label: t('analytics.latency.slow.fields.endpoint'),
      tooltip: t('analytics.latency.slow.fields.endpointTip'),
      mono: true,
      render: (r) => r.endpointIdentifier ?? r.tcpEndpointIdentifier ?? dash,
    },
    { key: 'originIdentifier', label: t('analytics.latency.slow.fields.origin'), tooltip: t('analytics.latency.slow.fields.originTip'), mono: true, render: (r) => r.originIdentifier ?? dash },
    {
      key: 'path',
      label: t('analytics.latency.slow.fields.request'),
      tooltip: t('analytics.latency.slow.fields.requestTip'),
      mono: true,
      defaultHidden: false,
      render: (r) => (r.path ? `${r.httpMethod ?? ''} ${r.path}`.trim() : dash),
    },
    {
      key: 'status',
      label: t('analytics.latency.slow.fields.status'),
      tooltip: t('analytics.latency.slow.fields.statusTip'),
      render: (r) =>
        r.statusCode ? (
          <StatusBadge status={r.statusCode} title={t(`analytics.http.sources.${r.source}`, { defaultValue: r.source ?? '' })} />
        ) : (
          <span title={t('analytics.latency.slow.fields.closeReasonTip')}>{r.closeReason ?? r.statusClass}</span>
        ),
    },
    { key: 'ttfbMs', label: t('analytics.latency.slow.fields.ttfb'), tooltip: t('analytics.latency.slow.fields.ttfbTip'), align: 'right', render: (r) => f.latency(r.ttfbMs) },
    {
      key: 'totalMs',
      label: t('analytics.latency.slow.fields.total'),
      tooltip: t('analytics.latency.slow.fields.totalSortTip'),
      align: 'right',
      sortField: 'Name',
      render: (r) => f.latency(r.totalMs),
    },
    {
      key: 'bytes',
      label: t('analytics.latency.slow.fields.bytes'),
      tooltip: t('analytics.latency.slow.fields.bytesTip'),
      align: 'right',
      defaultHidden: true,
      render: (r) => `${fmt.bytes(r.bytesIn ?? 0)} / ${fmt.bytes(r.bytesOut ?? 0)}`,
    },
  ];

  return (
    <section id="an-33" className="sb-an-group" aria-labelledby="an-33-title" data-surface="slow-requests">
      <h3 className="sb-an-group__title" id="an-33-title" title={t('analytics.latency.slow.groupTip')}>
        {t('analytics.latency.slow.title')}
      </h3>
      <p className="sb-an-frame__help">{t('analytics.latency.slow.help')}</p>
      <ServerDataTable
        table={table}
        columns={columns}
        rowKey={(r) => r.id}
        onRowClick={(r) => setSelected(r)}
        emptyMessage={t('analytics.latency.slow.none')}
        emptyHint={t('analytics.latency.slow.noneHint')}
      />
      <SlowRequestDetails record={selected} onClose={close} onOpenStored={openStored} storedState={storedState} />
      <RequestDetailsModal open={Boolean(stored)} record={stored} onClose={() => setStored(null)} />
    </section>
  );
}
