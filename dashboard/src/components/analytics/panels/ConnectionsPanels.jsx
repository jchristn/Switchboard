// The Connections view's charts (V7_ANALYTICS_PLAN.md "All listeners"): live connections per listener with the
// hour's peak (AN-04, the live route), concurrent connections over time (AN-68, rollups), and connections opened
// and closed with the peak open (AN-17, the gauge sampler). The KPI tiles above them are the view's KpiRow.
// Clicking a listener or a bucket opens TCP Sessions for TCP listeners and Request History for HTTP listeners.

import { useCallback } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { PROTOCOLS, TCP_PROTOCOLS } from '../../../utils/analytics';
import ConcurrencyPanel from './ConcurrencyPanel';
import CapacityPanel from './CapacityPanel';
import {
  gaugeSeriesOf,
  listenerSelection,
  mergeGauge,
  noReadings,
  responseTimes,
  stepOf,
  timeTable,
  useBucketLinks,
  useGauges,
  useLive,
} from './connectionKit';
import './ConnectionPanels.css';

const list = (value) =>
  String(value || '')
    .split(',')
    .map((entry) => entry.trim())
    .filter(Boolean);

/**
 * The live route's listeners as rows, narrowed to the toolbar's listener and protocol filters: with a protocol
 * filter, a listener's open count and peak come from its chosen protocols only.
 */
export function liveListenerRows(live, params) {
  const listeners = list(params.listener).map((id) => id.toLowerCase());
  const protocols = list(params.protocol);
  const connections = live?.connections ?? [];
  return (live?.listeners ?? [])
    .filter((entry) => !listeners.length || listeners.includes(String(entry.listenerId).toLowerCase()))
    .map((entry) => {
      const own = connections
        .filter((row) => row.listenerId === entry.listenerId)
        .sort((a, b) => PROTOCOLS.indexOf(a.protocol) - PROTOCOLS.indexOf(b.protocol));
      const kept = protocols.length ? own.filter((row) => protocols.includes(row.protocol)) : own;
      if (protocols.length && !kept.length) return null;
      return {
        id: entry.listenerId,
        type: entry.type,
        bound: entry.bound,
        protocols: kept,
        open: protocols.length ? kept.reduce((sum, row) => sum + (row.open ?? 0), 0) : entry.openConnections ?? 0,
        peak: protocols.length ? Math.max(0, ...kept.map((row) => row.peakLastHour ?? 0)) : entry.peakConnectionsLastHour ?? 0,
        max: entry.maxConnections ?? null,
      };
    })
    .filter(Boolean);
}

/** AN-04: client connections open now on each listener, with the hour's peak and the listener's limit. */
export function LiveConnectionsPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, historyLinkFor } = useAnalytics();
  const result = useLive();
  const live = result.data;
  const rows = liveListenerRows(live, params);
  const scale = Math.max(1, ...rows.map((row) => Math.max(row.open, row.peak, row.max ?? 0)));
  const open = rows.reduce((sum, row) => sum + row.open, 0);
  const peak = rows.reduce((sum, row) => sum + row.peak, 0);
  const protocolText = (row) =>
    row.protocols.map((entry) => `${t(`analytics.protocols.${entry.protocol}`, { defaultValue: entry.protocol })} ${f.exact(entry.open)}`).join(', ');
  const hrefFor = (row) => historyLinkFor({ listener: row.id, protocol: row.type === 'Tcp' ? TCP_PROTOCOLS.join(',') : undefined });
  const otherInstances = (live?.otherInstances ?? []).filter((entry) => entry.isAlive);
  const instanceFilter = list(params.instance);
  const notThisInstance = Boolean(live && instanceFilter.length && !instanceFilter.includes(live.instanceId));
  const title = t('analytics.conn.live.title');

  const table = {
    columns: [
      { key: 'id', label: t('analytics.conn.live.colListener') },
      { key: 'type', label: t('analytics.conn.live.colType'), render: (row) => t(`analytics.listenerTypes.${row.type}`, { defaultValue: row.type }) },
      { key: 'protocols', label: t('analytics.conn.live.colProtocols'), render: protocolText, csv: (row) => row.protocols.map((entry) => `${entry.protocol}=${entry.open}`).join(' ') },
      { key: 'open', label: t('analytics.conn.live.colOpen'), render: (row) => f.exact(row.open) },
      { key: 'peak', label: t('analytics.conn.live.colPeak'), render: (row) => f.exact(row.peak) },
      { key: 'max', label: t('analytics.conn.live.colLimit'), render: (row) => (row.max ? f.exact(row.max) : t('analytics.conn.live.unlimited')), csv: (row) => row.max ?? '' },
      {
        key: 'use',
        label: t('analytics.conn.live.colUse'),
        render: (row) => (row.max ? f.share(row.open / row.max) : '-'),
        csv: (row) => (row.max ? row.open / row.max : ''),
      },
    ],
    rows,
    rowKey: (row) => row.id,
  };

  const otherOpen = otherInstances.reduce((sum, entry) => sum + (entry.openConnections ?? 0), 0);
  const note = notThisInstance
    ? t('analytics.conn.live.otherInstanceFilter', { id: live.instanceId })
    : otherInstances.length
      ? t('analytics.conn.live.otherInstances', {
          instances: f.exact(otherInstances.length),
          open: f.exact(otherOpen),
          count: otherOpen,
        })
      : null;

  return (
    <ChartFrame
      title={title}
      help={t('analytics.conn.live.help')}
      legend={[
        { key: 'open', label: t('analytics.conn.live.legendOpen'), color: 'var(--color-chart-1)', area: true },
        { key: 'peak', label: t('analytics.conn.live.legendPeak'), color: 'var(--color-text)', dash: '2,2' },
        { key: 'max', label: t('analytics.conn.live.legendLimit'), color: 'var(--color-danger)' },
      ]}
      summary={rows.length ? t('analytics.conn.live.summary', { open: f.exact(open), listeners: f.exact(rows.length), peak: f.exact(peak), time: fmt.dateTime(live.asOfUtc) }) : ''}
      note={note}
      state={frameState(result, catalog, () => rows.length === 0)}
      emptyMessage={t('analytics.conn.live.empty')}
      table={table}
      exportName="live-connections"
    >
      <ul className="sb-an-conn-bars" aria-label={title}>
        {rows.map((row) => {
          const href = hrefFor(row);
          const tip = t('analytics.conn.live.barTip', {
            id: row.id,
            open: f.exact(row.open),
            peak: f.exact(row.peak),
            limit: row.max ? f.exact(row.max) : t('analytics.conn.live.unlimited'),
          });
          return (
            <li key={row.id} className="sb-an-conn-bar" title={tip}>
              <div className="sb-an-conn-bar__head">
                {href ? (
                  <Link className="sb-an-link sb-an-conn-bar__name" to={href} title={t('analytics.conn.live.openTip', { id: row.id })}>
                    {row.id}
                  </Link>
                ) : (
                  <span className="sb-an-conn-bar__name">{row.id}</span>
                )}
                <Badge tone={row.type === 'Tcp' ? 'info' : 'neutral'}>{t(`analytics.listenerTypes.${row.type}`, { defaultValue: row.type })}</Badge>
                {!row.bound ? <Badge tone="warning">{t('analytics.conn.live.unbound')}</Badge> : null}
                <span className="sb-an-conn-bar__value">
                  {t('analytics.conn.live.values', { open: f.exact(row.open), peak: f.exact(row.peak) })}
                  {row.max ? ` ${t('analytics.conn.live.ofLimit', { limit: f.exact(row.max) })}` : ''}
                </span>
              </div>
              <div className="sb-an-conn-bar__track" role="img" aria-label={tip}>
                <span className="sb-an-conn-bar__fill" style={{ width: `${(row.open / scale) * 100}%` }} />
                <span className="sb-an-conn-bar__peak" style={{ insetInlineStart: `calc(${(row.peak / scale) * 100}% - 1px)` }} />
                {row.max ? <span className="sb-an-conn-bar__limit" style={{ insetInlineStart: `calc(${(row.max / scale) * 100}% - 2px)` }} /> : null}
              </div>
              {row.protocols.length ? <div className="sb-an-conn-bar__protocols">{protocolText(row)}</div> : null}
            </li>
          );
        })}
      </ul>
    </ChartFrame>
  );
}

/**
 * AN-17: connections opened and closed per bucket, and the most open at once. Opens are counted on every
 * listener, closes on TCP listeners only (the HTTP server raises no close event); the peak is the exact TCP peak
 * or, for HTTP listeners, the highest sampled level.
 */
export function ChurnPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window, params } = useAnalytics();
  const result = useGauges(['ConnectionsOpened', 'ConnectionsClosed', 'ConnectionsPeak', 'ConnectionsOpen']);
  const data = result.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => listenerSelection(params, catalog), [params, catalog]);
  const links = useBucketLinks(times, step, selection);
  const count = times.length;
  const opened = mergeGauge(gaugeSeriesOf(data, 'ConnectionsOpened'), count, 'sum');
  const closed = mergeGauge(gaugeSeriesOf(data, 'ConnectionsClosed'), count, 'sum');
  const peakTcp = mergeGauge(gaugeSeriesOf(data, 'ConnectionsPeak'), count, 'max');
  const level = mergeGauge(gaugeSeriesOf(data, 'ConnectionsOpen'), count, 'max');
  const peak = times.map((_, index) => {
    const values = [peakTcp[index], level[index]].filter((value) => value !== null);
    return values.length ? Math.max(...values) : null;
  });
  const series = [
    { key: 'opened', label: t('analytics.conn.churn.opened'), color: 'var(--color-chart-1)', dash: '', values: opened },
    { key: 'closed', label: t('analytics.conn.churn.closed'), color: 'var(--color-chart-4)', dash: '6,3', values: closed },
    { key: 'peak', label: t('analytics.conn.churn.peak'), color: 'var(--color-chart-2)', dash: '2,3', values: peak },
  ];
  const total = (values) => values.reduce((sum, value) => sum + (value ?? 0), 0);
  const highest = Math.max(0, ...peak.filter((value) => value !== null));
  const title = t('analytics.conn.churn.title');
  const summary = data
    ? t('analytics.conn.churn.summary', { opened: f.count(total(opened)), closed: f.count(total(closed)), peak: f.exact(highest) })
    : '';
  // The connection gauges carry listener and protocol only; the other toolbar filters do not narrow them.
  const ignored = ['endpoint', 'tcpEndpoint', 'origin', 'statusClass'].filter((key) => params[key]).map((key) => t(`analytics.filters.${key}`));

  return (
    <ChartFrame
      title={title}
      help={t('analytics.conn.churn.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={summary}
      note={ignored.length ? t('analytics.conn.notNarrowed', { filters: ignored.join(', ') }) : null}
      state={frameState(result, catalog, noReadings)}
      table={timeTable(times, series, f.count, t, fmt)}
      exportName="connection-churn"
      historyHref={links.hrefFor()}
    >
      <MultiLineChart
        times={times}
        series={series}
        formatValue={f.count}
        onSelect={links.onSelect}
        onWindow={links.onWindow}
        ariaLabel={title}
        openIndex={openIndex}
        height={260}
      />
    </ChartFrame>
  );
}

/** The Connections view below its KPI row. */
export default function ConnectionsPanels() {
  return (
    <div className="sb-an-conn-grid" data-testid="analytics-connections-panels">
      <div className="sb-an-conn-grid__wide">
        <LiveConnectionsPanel />
      </div>
      <ConcurrencyPanel scope="all" />
      <ChurnPanel />
      <div className="sb-an-conn-grid__wide">
        <CapacityPanel />
      </div>
    </div>
  );
}
