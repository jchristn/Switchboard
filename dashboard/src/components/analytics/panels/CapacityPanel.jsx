// Capacity against limits on the Connections view (../../../../../archive/V7_ANALYTICS_PLAN.md AN-36): each listener's open connections
// against its `MaxConnections` (TCP listeners), each origin's requests in flight against its `MaxParallelRequests`,
// and each origin's TCP connections against `Connection.MaxConnections` when set. Now (from `GET /analytics/live`)
// and the window's peak (the highest sample, from the gauges' `max`), as bars with the peak marked, and the peak
// share of the limit over time. Limits are per instance, and the peak of a bucket is the highest single sample, so
// the share is one instance's use of its own limit.

import { useCallback } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Badge, Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { TCP_PROTOCOLS, gaugeValue, styleForSeries } from '../../../utils/analytics';
import { gaugeSeriesOf, responseTimes, stepOf, timeTable, useBucketLinks, useGauges, useLive } from './connectionKit';
import { highest, newest, utilizationTone } from './opsKit';
import './LivePanels.css';

/** Origins read for their limits (one page; the chart shows at most eight). */
export const ORIGIN_PAGE = 1000;

/** Most rows drawn over time. */
const LINES = 8;

/**
 * Capacity rows: listeners with a connection limit, and origins (requests against MaxParallelRequests, TCP
 * connections against Connection.MaxConnections when non-zero). Each row has `now`, `peak`, `limit`, and `share`
 * (peak over limit), most used first; origins without a reading in the window are left out.
 */
export function capacityRows(live, listenerGauges, originGauges, origins) {
  const rows = [];
  for (const entry of live?.listeners ?? []) {
    if (!entry.maxConnections) continue;
    const series = gaugeSeriesOf(listenerGauges, 'ConnectionsOpen').find((item) => item.value === entry.listenerId) ?? null;
    const peak = Math.max(entry.openConnections ?? 0, highest(series) ?? 0);
    rows.push({ id: `listener:${entry.listenerId}`, kind: 'listener', name: entry.listenerId, now: entry.openConnections ?? 0, peak, limit: entry.maxConnections, listenerType: entry.type, series });
  }
  for (const origin of origins ?? []) {
    const active = gaugeSeriesOf(originGauges, 'OriginActiveRequests').find((item) => item.value === origin.identifier) ?? null;
    if (origin.maxParallelRequests) {
      rows.push({
        id: `requests:${origin.identifier}`,
        kind: 'requests',
        name: origin.identifier,
        now: newest(active),
        peak: highest(active),
        limit: origin.maxParallelRequests,
        series: active,
      });
    }
    const connections = gaugeSeriesOf(originGauges, 'OriginTcpConnections').find((item) => item.value === origin.identifier) ?? null;
    const limit = origin.connection?.maxConnections ?? 0;
    if (limit > 0) {
      rows.push({ id: `connections:${origin.identifier}`, kind: 'connections', name: origin.identifier, now: newest(connections), peak: highest(connections), limit, series: connections });
    }
  }
  for (const row of rows) row.share = row.peak !== null && row.limit ? row.peak / row.limit : null;
  // An origin without a reading in the window (no traffic, or not sampled) has nothing to compare.
  return rows.filter((row) => row.peak !== null).sort((a, b) => (b.share ?? -1) - (a.share ?? -1) || a.name.localeCompare(b.name));
}

/** AN-36 Capacity against limits. */
export default function CapacityPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window, historyLinkFor } = useAnalytics();
  const [mode, setMode] = usePanelSetting('capacity.mode', ['bars', 'time'], 'bars');
  const live = useLive();
  const gauges = useGauges(['OriginActiveRequests', 'OriginTcpConnections'], { groupBy: 'origin', top: 50 });
  const listenerGauges = useGauges(['ConnectionsOpen'], { groupBy: 'listener', top: 50 });
  const origins = useAnalyticsData((client) => client.enumerateOrigins({ maxResults: ORIGIN_PAGE }), ['capacity-origins']);
  const rows = capacityRows(live.data, listenerGauges.data, gauges.data, origins.data?.objects ?? []);
  const { times, openIndex } = responseTimes(gauges.data);
  const step = stepOf(gauges.data, window);
  const selection = useCallback(() => ({}), []);
  const links = useBucketLinks(times, step, selection);
  const kindLabel = (row) => t(`analytics.capacity.kinds.${row.kind}`);
  const series = rows
    .filter((row) => row.series)
    .slice(0, LINES)
    .map((row, index) => ({
      key: row.id,
      label: `${row.name} (${kindLabel(row)})`,
      ...styleForSeries(row.id, index),
      values: (row.series.points ?? []).map((point) => {
        const value = gaugeValue(point, 'max');
        return value === null ? null : value / row.limit;
      }),
    }));
  const title = t('analytics.capacity.title');
  const top = rows.find((row) => row.share !== null);
  const failed = live.error || origins.error ? { error: live.error || origins.error } : null;
  const state = frameState(
    { data: gauges.data && listenerGauges.data && live.data && origins.data ? gauges.data : null, error: failed?.error ?? gauges.error ?? listenerGauges.error ?? null, loading: gauges.loading || listenerGauges.loading || live.loading || origins.loading, reload: gauges.reload },
    catalog,
    () => rows.length === 0
  );
  const table = {
    columns: [
      { key: 'name', label: t('analytics.capacity.colName') },
      { key: 'kind', label: t('analytics.capacity.colKind'), render: kindLabel, csv: (row) => row.kind },
      { key: 'now', label: t('analytics.capacity.colNow'), align: 'right', render: (row) => f.exact(row.now), csv: (row) => row.now ?? '' },
      { key: 'peak', label: t('analytics.capacity.colPeak'), align: 'right', render: (row) => f.exact(row.peak), csv: (row) => row.peak ?? '' },
      { key: 'limit', label: t('analytics.capacity.colLimit'), align: 'right', render: (row) => f.exact(row.limit), csv: (row) => row.limit },
      { key: 'share', label: t('analytics.capacity.colShare'), align: 'right', render: (row) => f.share(row.share), csv: (row) => row.share ?? '' },
    ],
    rows,
    rowKey: (row) => row.id,
  };

  return (
    <div id="an-36" className="sb-an-slot" data-surface="capacity">
      <ChartFrame
        title={title}
        help={t('analytics.capacity.help')}
        legend={mode === 'time' ? series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })) : []}
        summary={top ? t('analytics.capacity.summary', { name: top.name, kind: kindLabel(top), share: f.share(top.share), peak: f.exact(top.peak), limit: f.exact(top.limit) }) : ''}
        state={state}
        emptyMessage={t('analytics.capacity.empty')}
        table={mode === 'time' ? timeTable(times, series, f.share, t, fmt) : table}
        note={t('analytics.capacity.note')}
        exportName={`capacity-${mode}`}
        historyHref={links.hrefFor()}
        actions={
          <Segmented
            size="sm"
            ariaLabel={t('analytics.capacity.modeLabel')}
            value={mode}
            onChange={setMode}
            options={[
              { value: 'bars', label: t('analytics.capacity.modeBars'), title: t('analytics.capacity.modeBarsTip') },
              { value: 'time', label: t('analytics.capacity.modeTime'), title: t('analytics.capacity.modeTimeTip') },
            ]}
          />
        }
      >
        {mode === 'time' ? (
          <MultiLineChart
            times={times}
            series={series}
            formatValue={f.share}
            reference={{ value: 1, label: t('analytics.capacity.limitLine') }}
            onSelect={links.onSelect}
            onWindow={links.onWindow}
            ariaLabel={`${title}: ${t('analytics.capacity.modeTime')}`}
            openIndex={openIndex}
            height={260}
          />
        ) : (
          <ul className="sb-an-meter-list" aria-label={title}>
            {rows.map((row) => {
              const tone = utilizationTone(row.share);
              const tip = t('analytics.capacity.barTip', { name: row.name, kind: kindLabel(row), now: f.exact(row.now), peak: f.exact(row.peak), limit: f.exact(row.limit) });
              const href =
                row.kind === 'listener'
                  ? historyLinkFor({ listener: row.name, protocol: row.listenerType === 'Tcp' ? TCP_PROTOCOLS.join(',') : undefined })
                  : historyLinkFor({ origin: row.name });
              const nowShare = row.now !== null && row.limit ? Math.min(1, row.now / row.limit) : 0;
              const peakShare = row.share !== null ? Math.min(1, row.share) : null;
              return (
                <li key={row.id} title={tip}>
                  <div className="sb-an-meter__head">
                    <span className="sb-an-meter__name">
                      {href ? (
                        <Link className="sb-an-link sb-an-live__mono" to={href} title={t('analytics.capacity.openTip', { id: row.name })}>
                          {row.name}
                        </Link>
                      ) : (
                        <span className="sb-an-live__mono">{row.name}</span>
                      )}
                      <Badge tone="neutral">{kindLabel(row)}</Badge>
                    </span>
                    <span className="sb-an-meter__value">
                      {t('analytics.capacity.values', { now: f.exact(row.now), peak: f.exact(row.peak), limit: f.exact(row.limit) })}{' '}
                      <Badge tone={tone === 'neutral' ? 'success' : tone}>{f.share(row.share)}</Badge>
                    </span>
                  </div>
                  <div className="sb-an-meter__track" role="img" aria-label={tip}>
                    <span
                      className={`sb-an-meter__fill${tone === 'danger' ? ' sb-an-meter__fill--danger' : tone === 'warning' ? ' sb-an-meter__fill--warning' : ''}`}
                      style={{ width: `${nowShare * 100}%` }}
                    />
                    {peakShare !== null ? <span className="sb-an-meter__peak" style={{ insetInlineStart: `calc(${peakShare * 100}% - 1px)` }} /> : null}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </ChartFrame>
    </div>
  );
}
