// The Hotspots view's top endpoints tables (AN-10): HTTP endpoints by requests and TCP endpoints by connections,
// with errors, error rate, the toolbar's percentile of total time (session duration for TCP), and bytes. The
// server ranks the rows (`orderBy`, top 20 plus `(other)`), so sorting a column asks the server again rather
// than reordering one page. An endpoint name narrows the whole view to it; "Records" opens its history.
// Modeled on PepperX `HotspotsPanel.jsx` (top containers).


import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { DataTable } from '../../ui';
import ChartFrame from '../ChartFrame';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, NONE_GROUP, OTHER_GROUP, TCP_PROTOCOLS } from '../../../utils/analytics';
import { useBreakdown } from './surfaceHooks';
import { errorCount } from './originsData';
import { useGroupLabel } from './OriginsPanels';
import './surfaces.css';

/** Table rows of a breakdown grouped by endpoint or TCP endpoint. */
export function endpointRows(breakdown) {
  return (breakdown?.rows ?? []).map((row) => {
    const key = row.other ? OTHER_GROUP : row.value ?? NONE_GROUP;
    return {
      key,
      endpoint: key,
      named: !row.other && Boolean(row.value) && row.value !== NONE_GROUP,
      count: row.count ?? 0,
      share: (row.sharePercent ?? 0) / 100,
      errors: errorCount(row),
      errorRate: row.errorRate ?? 0,
      latency: row.total ?? row.latency ?? null,
      bytesIn: row.bytesIn ?? 0,
      bytesOut: row.bytesOut ?? 0,
    };
  });
}

export function TopEndpointsPanel({ kind = 'http' }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const groupLabel = useGroupLabel();
  const { params, catalog, setFilter, historyLinkFor } = useAnalytics();
  const tcp = kind === 'tcp';
  const dimension = tcp ? 'tcpEndpoint' : 'endpoint';
  const pctLabel = t(`analytics.percentiles.${params.pct}`);
  // Default order: busiest first. A sorted column holds its server ordering in `field` ('p99' follows the toolbar).
  // The sorted column is kept in the URL (AN-38), so a shared link keeps the ordering.
  const [sortKey, setSortKey] = usePanelSetting(`top-${kind}.sort`, ['count', 'errors', 'errorRate', 'latency', 'bytesIn', 'bytesOut'], '');
  const sort = sortKey ? { key: sortKey, field: sortKey === 'latency' ? params.pct : sortKey } : null;
  const orderBy = sort?.field ?? 'count';
  const breakdown = useBreakdown({ groupBy: dimension, orderBy, latency: 'total', top: 20 }, { protocols: tcp ? TCP_PROTOCOLS : HTTP_PROTOCOLS });
  const rows = endpointRows(breakdown.data);
  const title = t(tcp ? 'analyticsSurfaces.top.titleTcp' : 'analyticsSurfaces.top.titleHttp');
  const unit = t(tcp ? 'analyticsSurfaces.columns.connections' : 'analyticsSurfaces.columns.requests');
  const latencyLabel = t(tcp ? 'analyticsSurfaces.top.duration' : 'analyticsSurfaces.top.total', { pct: pctLabel });
  const named = rows.filter((row) => row.named);

  // The server sorts descending only; a click on a sorted column returns to the default (requests).
  const onSortChange = (next) => setSortKey(next ? next.key : '');

  const columns = [
    {
      key: 'endpoint',
      label: t(tcp ? 'analyticsSurfaces.columns.tcpEndpoint' : 'analyticsSurfaces.columns.endpoint'),
      render: (row) =>
        row.named && setFilter ? (
          <button type="button" className="sb-an-cell-link" onClick={() => setFilter(dimension, row.endpoint)} title={t('analyticsSurfaces.filterTo', { value: row.endpoint })}>
            {row.endpoint}
          </button>
        ) : (
          <span className={row.named ? 'sb-an-mono' : undefined}>{groupLabel(row.endpoint)}</span>
        ),
    },
    { key: 'count', label: unit, sortField: 'count', align: 'right', render: (row) => f.count(row.count) },
    { key: 'share', label: t('analyticsSurfaces.columns.share'), align: 'right', render: (row) => f.share(row.share) },
    { key: 'errors', label: t('analyticsSurfaces.columns.errors'), sortField: 'errors', align: 'right', render: (row) => f.count(row.errors) },
    { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), sortField: 'errorRate', align: 'right', render: (row) => f.share(row.errorRate) },
    { key: 'latency', label: latencyLabel, sortField: params.pct, align: 'right', render: (row) => f.latency(row.latency?.[params.pct]) },
    { key: 'bytesIn', label: t('analyticsSurfaces.columns.bytesIn'), sortField: 'bytesIn', align: 'right', render: (row) => f.bytes(row.bytesIn) },
    { key: 'bytesOut', label: t('analyticsSurfaces.columns.bytesOut'), sortField: 'bytesOut', align: 'right', render: (row) => f.bytes(row.bytesOut) },
    {
      key: 'records',
      label: t('analyticsSurfaces.columns.records'),
      isAction: true,
      render: (row) => {
        const href = row.named && historyLinkFor ? historyLinkFor({ [dimension]: row.endpoint, protocol: tcp ? TCP_PROTOCOLS.join(',') : undefined }) : null;
        return href ? (
          <Link className="sb-an-link" to={href} title={t('analytics.chart.openHistoryTip')}>
            {t('analyticsSurfaces.openRecords')}
          </Link>
        ) : null;
      },
    },
  ];

  const summary = named.length
    ? t('analyticsSurfaces.top.summary', { count: breakdown.data?.groupCount ?? named.length, endpoint: named[0].endpoint, share: f.share(named[0].share) })
    : '';

  return (
    <ChartFrame
      title={title}
      help={t(tcp ? 'analyticsSurfaces.top.helpTcp' : 'analyticsSurfaces.top.helpHttp')}
      state={frameState(breakdown, catalog, (data) => !(data.rows ?? []).some((row) => row.count > 0))}
      notApplicable={breakdown.notApplicable}
      notApplicableMessage={t(tcp ? 'analyticsSurfaces.notTcp' : 'analyticsSurfaces.notHttp')}
      summary={summary}
      exportName={tcp ? 'top-tcp-endpoints' : 'top-endpoints'}
      table={{
        columns: [
          { key: 'endpoint', label: t(tcp ? 'analyticsSurfaces.columns.tcpEndpoint' : 'analyticsSurfaces.columns.endpoint') },
          { key: 'count', label: unit },
          { key: 'errors', label: t('analyticsSurfaces.columns.errors') },
          { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), render: (row) => f.share(row.errorRate) },
          { key: 'latency', label: latencyLabel, render: (row) => f.latency(row.latency?.[params.pct]), csv: (row) => row.latency?.[params.pct] ?? '' },
          { key: 'bytesIn', label: t('analyticsSurfaces.columns.bytesIn') },
          { key: 'bytesOut', label: t('analyticsSurfaces.columns.bytesOut') },
        ],
        rows,
        rowKey: (row) => row.key,
      }}
    >
      <DataTable
        columns={columns}
        rows={rows}
        rowKey={(row) => row.key}
        sort={sort ? { key: sort.key, dir: 'desc' } : null}
        onSortChange={onSortChange}
        emptyMessage={t('analytics.empty.noData')}
      />
    </ChartFrame>
  );
}

/** The Hotspots view's panels, below its KPI row. */
export default function HotspotsPanels() {
  return (
    <>
      <TopEndpointsPanel kind="http" />
      <TopEndpointsPanel kind="tcp" />
    </>
  );
}
