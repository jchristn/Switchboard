// The Instances view's panels (../../../../../archive/V7_ANALYTICS_PLAN.md "All listeners"): AN-32 instance readiness and uptime, AN-35
// instance comparison (one metric per instance over time, and a table of every instance), AN-42 process resources per
// instance (CPU, memory, GC, thread pool, handles), and AN-41 the shared state store (up, operations, failures,
// latency, and rate limit decisions taken without it). Every Switchboard instance sharing the database is listed
// from the catalog and the gauge samples, so no call is made to another instance.

import { useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Badge, Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsRequests } from '../KpiRow';
import { MISSING_VALUE, useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import {
  HTTP_PROTOCOLS,
  TCP_PROTOCOLS,
  analyticsQuery,
  counterQuery,
  gaugeQuery,
  latencyQuery,
  scopedProtocols,
  styleForSeries,
} from '../../../utils/analytics';
import { ChartSelect } from './chartPanelKit';
import { noReadings, timeTable, useGauges } from './connectionKit';
import { stateTone } from './LivePanels';
import {
  bucketTimes,
  counterTotal,
  counterValues,
  gaugeLines,
  groupSeriesOf,
  isOther,
  newest,
  seriesOfGauge,
  stateFromGauges,
  uptimeText,
} from './opsKit';
import './LivePanels.css';

const STATE_GAUGES = ['InstanceReady', 'InstanceDrained', 'InstanceShuttingDown', 'InstanceUptimeSeconds'];

/** Bucket click-through and drag for an instance chart (history has no instance filter, so the window only). */
function useWindowActions(times, stepMs) {
  const navigate = useNavigate();
  const { historyLinkFor, setWindow } = useAnalytics();
  const onSelect = useCallback(
    (index) => {
      const start = times[index];
      if (start === undefined) return;
      const href = historyLinkFor({ fromMs: start, toMs: start + stepMs });
      if (href) navigate(href);
    },
    [times, stepMs, historyLinkFor, navigate]
  );
  const onWindow = useCallback(
    (from, to) => {
      if (times[from] === undefined || times[to] === undefined) return;
      setWindow(times[from], times[to] + stepMs);
    },
    [times, stepMs, setWindow]
  );
  return { onSelect, onWindow };
}

/**
 * Every instance known from the catalog (with liveness, last flush, and version) and from the state gauges, with its
 * newest state and uptime. The answering instance's state comes from the live route when it is given, and so does
 * the liveness of the others (`otherInstances`: the catalog's two flush intervals, measured now rather than when the
 * catalog was read). `reporting` is true for this instance and for one that flushed within that window, false for
 * one that did not, and null when nothing says. An instance that is not reporting has no state: its newest
 * readiness sample is from before it stopped, so it says nothing about now. Instances not reporting sort last.
 */
export function instanceRows(catalog, gauges, live = null) {
  const byId = new Map();
  for (const entry of catalog?.instances ?? []) byId.set(entry.instanceId, { id: entry.instanceId, ...entry });
  for (const item of seriesOfGauge(gauges, 'InstanceUptimeSeconds')) {
    if (item.value && !byId.has(item.value)) byId.set(item.value, { id: item.value, instanceId: item.value, isAlive: null });
  }
  const others = new Map((live?.otherInstances ?? []).map((entry) => [entry.instanceId, entry]));
  const known = (value) => typeof value === 'boolean';
  return [...byId.values()]
    .map((row) => {
      const self = Boolean(live?.instanceId) && live.instanceId === row.id;
      const other = others.get(row.id);
      const reporting = self ? true : known(other?.isAlive) ? other.isAlive : known(row.isAlive) ? row.isAlive : null;
      let state = null;
      if (self) state = live.state;
      else if (reporting !== false) {
        state =
          other?.state ??
          stateFromGauges(
            groupSeriesOf(gauges, 'InstanceReady', row.id),
            groupSeriesOf(gauges, 'InstanceDrained', row.id),
            groupSeriesOf(gauges, 'InstanceShuttingDown', row.id)
          );
      }
      return { ...row, reporting, state, uptime: newest(groupSeriesOf(gauges, 'InstanceUptimeSeconds', row.id)) };
    })
    .sort((a, b) => Number(a.reporting === false) - Number(b.reporting === false) || String(a.id).localeCompare(String(b.id)));
}

/** IDs of the catalog's instances that did not flush within two flush intervals. */
export function staleInstances(catalog) {
  return new Set((catalog?.instances ?? []).filter((entry) => entry.isAlive === false).map((entry) => entry.instanceId));
}

/** An instance's uptime cell: none for one not reporting (its newest sample is from before it stopped). */
export function uptimeCell(t, row) {
  if (row.reporting === false) return MISSING_VALUE;
  return uptimeText(t, row.uptime) ?? '-';
}

/** The readiness help, with the staleness window in seconds when the catalog gives the flush interval. */
export function statusHelp(t, catalog) {
  const help = t('analytics.instance.status.help');
  const interval = catalog?.settings?.flushIntervalSeconds;
  return interval > 0 ? `${help} ${t('analytics.instance.status.flushWindow', { seconds: interval * 2 })}` : help;
}

/** The status summary: instances ready among those reporting, and how many are not reporting. */
export function instanceSummary(t, f, rows) {
  if (!rows.length) return '';
  const current = rows.filter((row) => row.reporting !== false);
  const stale = rows.length - current.length;
  const ready = current.filter((row) => row.state === 'Ready').length;
  if (!stale) return t('analytics.instance.status.summary', { instances: f.exact(rows.length), ready: f.exact(ready) });
  return t('analytics.instance.status.summaryStale', { ready: f.exact(ready), reporting: f.exact(current.length), stale: f.exact(stale) });
}

/** AN-32: each instance's state, uptime, last flush, and version, and its readiness over the window. */
export function InstanceStatusPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window } = useAnalytics();
  const result = useGauges(STATE_GAUGES, { groupBy: 'instance', top: 50 });
  const live = useAnalyticsData((client) => client.getAnalyticsLive(), ['live']);
  const data = result.data;
  const rows = instanceRows(catalog, data, live.data);
  const { times, openIndex } = bucketTimes(data);
  const stepMs = data?.bucketSeconds ? data.bucketSeconds * 1000 : window.stepMs;
  const actions = useWindowActions(times, stepMs);
  const series = gaugeLines(seriesOfGauge(data, 'InstanceReady'), 'average');
  const title = t('analytics.instance.status.title');
  const stateText = (row) => {
    if (row.reporting === false) return t('analytics.instance.states.NotReporting');
    return t(`analytics.instance.states.${row.state ?? 'Unknown'}`);
  };

  const table = {
    columns: [
      { key: 'id', label: t('analytics.instance.colInstance') },
      { key: 'state', label: t('analytics.instance.colState'), render: stateText, csv: (row) => (row.reporting === false ? 'NotReporting' : row.state ?? '') },
      { key: 'uptime', label: t('analytics.instance.colUptime'), render: (row) => uptimeCell(t, row), csv: (row) => (row.reporting === false ? '' : row.uptime ?? '') },
      { key: 'flush', label: t('analytics.instance.colFlush'), render: (row) => (row.lastFlushUtc ? fmt.relative(row.lastFlushUtc) : '-'), csv: (row) => row.lastFlushUtc ?? '' },
      { key: 'version', label: t('analytics.instance.colVersion'), render: (row) => row.version ?? '-', csv: (row) => row.version ?? '' },
    ],
    rows,
    rowKey: (row) => row.id,
  };

  return (
    <ChartFrame
      title={title}
      help={statusHelp(t, catalog)}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={instanceSummary(t, f, rows)}
      state={frameState(result, catalog, () => rows.length === 0)}
      emptyMessage={t('analytics.instance.status.empty')}
      table={{ ...table, rows: [...rows] }}
      exportName="instance-status"
    >
      <div className="sb-an-live">
        <div className="sb-an-table-scroll">
          <table className="sb-an-ops-table">
            <thead>
              <tr>
                {table.columns.map((column) => (
                  <th key={column.key} scope="col">
                    {column.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr key={row.id}>
                  <td>
                    <span className="sb-an-live__mono">{row.id}</span>
                    {live.data?.instanceId === row.id ? <span className="sb-an-meter__value"> {t('analytics.instance.thisInstance')}</span> : null}
                  </td>
                  <td>
                    <Badge tone={row.reporting === false ? 'danger' : stateTone(row.state)}>{stateText(row)}</Badge>
                  </td>
                  <td>{uptimeCell(t, row)}</td>
                  <td title={row.lastFlushUtc ? fmt.dateTime(row.lastFlushUtc) : undefined}>{row.lastFlushUtc ? fmt.relative(row.lastFlushUtc) : '-'}</td>
                  <td>{row.version ?? '-'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {times.length && series.length ? (
          <>
            <h4 className="sb-an-live__subtitle">{t('analytics.instance.status.chartTitle')}</h4>
            <MultiLineChart
              times={times}
              series={series}
              formatValue={f.share}
              onSelect={actions.onSelect}
              onWindow={actions.onWindow}
              ariaLabel={t('analytics.instance.status.chartTitle')}
              openIndex={openIndex}
              height={200}
            />
          </>
        ) : null}
      </div>
    </ChartFrame>
  );
}

/** The metrics instance comparison draws, each as [request builder, value of a point, format kind]. */
export const COMPARE_METRICS = ['requests', 'errorRate', 'latency', 'throughput', 'connections', 'cpu', 'memory'];

// Metrics of HTTP requests only (UT-03): a TCP connection is not a request and its lifetime is not a request
// latency, so these agree with the Traffic and Latency views.
const HTTP_METRICS = ['requests', 'errorRate', 'latency'];

/**
 * The request of a comparison metric, grouped by instance. Requests, error rate, and latency are scoped to the HTTP
 * protocols; null when the protocol filter names none of them (the chart does not apply).
 */
export function compareRequest(params, metric) {
  const group = { groupBy: 'instance', top: 50 };
  if (HTTP_METRICS.includes(metric) || !COMPARE_METRICS.includes(metric)) {
    const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
    if (!protocol) return null;
    group.protocol = protocol;
  }
  switch (metric) {
    case 'errorRate':
      return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', ...group })];
    case 'latency':
      return ['getAnalyticsSeries', latencyQuery(params, 'total', { percentiles: params.pct, ...group })];
    case 'throughput':
      return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'bytesOut', ...group })];
    case 'connections':
      return ['getAnalyticsGauges', gaugeQuery(params, { metric: 'ConnectionsOpen', ...group })];
    case 'cpu':
      return ['getAnalyticsGauges', gaugeQuery(params, { metric: 'ProcessCpuPercent', ...group })];
    case 'memory':
      return ['getAnalyticsGauges', gaugeQuery(params, { metric: 'ProcessWorkingSetBytes', ...group })];
    default:
      return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', ...group })];
  }
}

/** Lines per instance from a comparison response. */
export function compareLines(data, metric, pct) {
  const lines = (data?.series ?? []).map((item, index) => {
    const key = isOther(item) ? '(other)' : item.value ?? item.name;
    const value = (point) => {
      switch (metric) {
        case 'errorRate':
          return point.count ? point.errorRate : null;
        case 'latency':
          return point.latency?.count ? point.latency[pct] ?? null : null;
        case 'throughput':
          return point.bytesOutPerSecond ?? 0;
        case 'connections':
        case 'cpu':
        case 'memory':
          return point.sampleCount ? point.average : null;
        default:
          return point.count ?? 0;
      }
    };
    return { key, label: key, ...styleForSeries(key, index), values: (item.points ?? []).map(value) };
  });
  // Gauges answer per instance; ConnectionsOpen also per listener and protocol, so sum the instance's series.
  if (metric !== 'connections') return lines;
  const merged = new Map();
  for (const line of lines) {
    const existing = merged.get(line.key);
    if (!existing) merged.set(line.key, { ...line });
    else existing.values = existing.values.map((value, index) => (value === null && line.values[index] === null ? null : (value ?? 0) + (line.values[index] ?? 0)));
  }
  return [...merged.values()];
}

/** The breakdown query of the instance table for some protocols, or null when the protocol filter excludes them all. */
export function instanceBreakdownQuery(params, protocols) {
  const protocol = scopedProtocols(params, protocols);
  return protocol ? analyticsQuery(params, { groupBy: 'instance', top: 50, orderBy: 'count', protocol }) : null;
}

/**
 * One row per instance from the HTTP and TCP breakdowns (UT-03): HTTP requests, share, error rate, and request
 * latency from the first; TCP connections and session duration from the second; bytes from both. Ordered by
 * HTTP requests, then TCP connections.
 */
export function comparisonRows(httpRows, tcpRows) {
  const rows = new Map();
  const row = (value) => {
    if (!rows.has(value)) rows.set(value, { value, http: null, tcp: null });
    return rows.get(value);
  };
  for (const item of (httpRows ?? []).filter((item) => !item.other)) row(item.value).http = item;
  for (const item of (tcpRows ?? []).filter((item) => !item.other)) row(item.value).tcp = item;
  return [...rows.values()]
    .map((item) => ({
      ...item,
      bytesIn: (item.http?.bytesIn ?? 0) + (item.tcp?.bytesIn ?? 0),
      bytesOut: (item.http?.bytesOut ?? 0) + (item.tcp?.bytesOut ?? 0),
    }))
    .sort((a, b) => (b.http?.count ?? 0) - (a.http?.count ?? 0) || (b.tcp?.count ?? 0) - (a.tcp?.count ?? 0));
}

/** AN-35: one metric per instance over the window, and every instance's totals side by side. */
export function InstanceComparisonPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window, setFilter } = useAnalytics();
  const [metric, setMetric] = usePanelSetting('instances.metric', COMPARE_METRICS, 'requests');
  const request = compareRequest(params, metric);
  const result = useAnalyticsData((client) => client[request[0]](request[1]), ['compare', request], { enabled: Boolean(request) });
  const httpQuery = instanceBreakdownQuery(params, HTTP_PROTOCOLS);
  const tcpQuery = instanceBreakdownQuery(params, TCP_PROTOCOLS);
  const httpBreakdown = useAnalyticsData((client) => client.getAnalyticsBreakdown(httpQuery), ['breakdown-instance-http', httpQuery], { enabled: Boolean(httpQuery) });
  const tcpBreakdown = useAnalyticsData((client) => client.getAnalyticsBreakdown(tcpQuery), ['breakdown-instance-tcp', tcpQuery], { enabled: Boolean(tcpQuery) });
  const data = result.data;
  const { times, openIndex } = bucketTimes(data);
  const stepMs = data?.bucketSeconds ? data.bucketSeconds * 1000 : window.stepMs;
  const actions = useWindowActions(times, stepMs);
  const series = compareLines(data, metric, params.pct);
  const pctLabel = t(`analytics.percentiles.${params.pct}`);
  const formats = {
    requests: f.count,
    errorRate: f.share,
    latency: f.latency,
    throughput: f.bytesRate,
    connections: f.decimal,
    cpu: f.percentValue,
    memory: f.bytes,
  };
  const format = formats[metric];
  const metricLabel = (value) => t(`analytics.instance.compare.metrics.${value}`, { pct: pctLabel });
  const title = t('analytics.instance.compare.title');
  const isEmpty = (response) =>
    !response?.series?.length || series.every((item) => item.values.every((value) => value === null || value === 0));
  const rows = comparisonRows(httpQuery ? httpBreakdown.data?.rows : [], tcpQuery ? tcpBreakdown.data?.rows : []);
  const missing = (value, format) => (value === null || value === undefined ? MISSING_VALUE : format(value));
  // Instances that stopped flushing still served the window's traffic, so they stay, marked as not reporting.
  const stale = staleInstances(catalog);

  const table = {
    columns: [
      { key: 'value', label: t('analytics.instance.colInstance') },
      {
        key: 'count',
        label: t('analytics.instance.compare.colRequests'),
        tip: t('analytics.instance.compare.colRequestsTip'),
        align: 'right',
        render: (row) => f.count(row.http?.count ?? 0),
        csv: (row) => row.http?.count ?? 0,
      },
      {
        key: 'share',
        label: t('analytics.instance.compare.colShare'),
        align: 'right',
        render: (row) => missing(row.http?.sharePercent, (value) => f.share(value / 100)),
        csv: (row) => row.http?.sharePercent ?? '',
      },
      { key: 'errorRate', label: t('analytics.instance.compare.colErrors'), align: 'right', render: (row) => missing(row.http?.errorRate, f.share), csv: (row) => row.http?.errorRate ?? '' },
      {
        key: 'latency',
        label: t('analytics.instance.compare.colLatency', { pct: pctLabel }),
        tip: t('analytics.instance.compare.colLatencyTip'),
        align: 'right',
        render: (row) => missing(row.http?.total?.[params.pct], f.latency),
        csv: (row) => row.http?.total?.[params.pct] ?? '',
      },
      {
        key: 'tcpConnections',
        label: t('analytics.instance.compare.colTcpConnections'),
        tip: t('analytics.instance.compare.colTcpConnectionsTip'),
        align: 'right',
        render: (row) => f.count(row.tcp?.count ?? 0),
        csv: (row) => row.tcp?.count ?? 0,
      },
      {
        key: 'tcpDuration',
        label: t('analytics.instance.compare.colTcpDuration', { pct: pctLabel }),
        tip: t('analytics.instance.compare.colTcpDurationTip'),
        align: 'right',
        render: (row) => missing(row.tcp?.total?.[params.pct], f.latency),
        csv: (row) => row.tcp?.total?.[params.pct] ?? '',
      },
      { key: 'bytesIn', label: t('analytics.instance.compare.colBytesIn'), align: 'right', render: (row) => f.bytes(row.bytesIn), csv: (row) => row.bytesIn },
      { key: 'bytesOut', label: t('analytics.instance.compare.colBytesOut'), align: 'right', render: (row) => f.bytes(row.bytesOut), csv: (row) => row.bytesOut },
    ],
    rows,
    rowKey: (row) => row.value,
  };

  return (
    <ChartFrame
      title={title}
      help={t('analytics.instance.compare.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={rows.length ? t('analytics.instance.compare.summary', { metric: metricLabel(metric), instances: f.exact(rows.length) }) : ''}
      state={frameState(result, catalog, isEmpty)}
      notApplicable={!request}
      table={timeTable(times, series, format, t, fmt)}
      note={t('analytics.instance.compare.splitNote')}
      exportName={`instances-${metric}`}
      actions={
        <ChartSelect
          label={t('analytics.instance.compare.metricLabel')}
          tip={t('analytics.instance.compare.metricTip')}
          value={metric}
          onChange={setMetric}
          options={COMPARE_METRICS.map((value) => ({ value, label: metricLabel(value) }))}
        />
      }
    >
      <div className="sb-an-live">
        <MultiLineChart
          times={times}
          series={series}
          formatValue={format}
          onSelect={actions.onSelect}
          onWindow={actions.onWindow}
          ariaLabel={`${title}: ${metricLabel(metric)}`}
          openIndex={openIndex}
          height={240}
        />
        {rows.length ? (
          <div className="sb-an-table-scroll">
            <table className="sb-an-ops-table">
              <caption className="sb-an-live__caption">{t('analytics.instance.compare.tableCaption')}</caption>
              <thead>
                <tr>
                  {table.columns.map((column) => (
                    <th key={column.key} scope="col" style={{ textAlign: column.align || undefined }} title={column.tip}>
                      {column.label}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => (
                  <tr key={row.value}>
                    {table.columns.map((column) => (
                      <td key={column.key} style={{ textAlign: column.align || undefined }}>
                        {column.key === 'value' ? (
                          <>
                            <button
                              type="button"
                              className="sb-btn sb-btn--ghost sb-an-small-btn sb-an-live__mono"
                              title={t('analytics.instance.compare.filterTip', { id: row.value })}
                              onClick={() => setFilter('instance', row.value)}
                            >
                              {row.value}
                            </button>
                            {stale.has(row.value) ? ' ' : null}
                            {stale.has(row.value) ? <Badge tone="danger">{t('analytics.instance.states.NotReporting')}</Badge> : null}
                          </>
                        ) : (
                          column.render(row)
                        )}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </div>
    </ChartFrame>
  );
}

/** Process gauges, in selector order, with the reading each chart draws (a level's average, a delta's sum). */
export const PROCESS_GAUGES = [
  { key: 'ProcessCpuPercent', field: 'average', format: 'percentValue' },
  { key: 'ProcessWorkingSetBytes', field: 'average', format: 'bytes' },
  { key: 'GcHeapBytes', field: 'average', format: 'bytes' },
  { key: 'GcPauseMs', field: 'sum', format: 'latency' },
  { key: 'GcCollections', field: 'sum', format: 'count' },
  { key: 'ThreadPoolQueueLength', field: 'average', format: 'decimal' },
  { key: 'ThreadPoolThreads', field: 'average', format: 'decimal' },
  { key: 'ProcessHandles', field: 'average', format: 'exact' },
];

/** AN-42: CPU, memory, GC, thread pool, and handles per instance. */
export function ProcessResourcesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window } = useAnalytics();
  const [gauge, setGauge] = usePanelSetting('process.gauge', PROCESS_GAUGES.map((entry) => entry.key), 'ProcessCpuPercent');
  const result = useGauges(
    PROCESS_GAUGES.map((entry) => entry.key),
    { groupBy: 'instance', top: 50 }
  );
  const data = result.data;
  const chosen = PROCESS_GAUGES.find((entry) => entry.key === gauge);
  const format = f[chosen.format];
  const { times, openIndex } = bucketTimes(data);
  const stepMs = data?.bucketSeconds ? data.bucketSeconds * 1000 : window.stepMs;
  const actions = useWindowActions(times, stepMs);
  const series = gaugeLines(seriesOfGauge(data, gauge), chosen.field);
  const instances = [...new Set(seriesOfGauge(data, 'ProcessWorkingSetBytes').map((item) => item.value))].filter(Boolean).sort();
  const gaugeLabel = (key) => t(`analytics.instance.process.gauges.${key}`);
  const title = t('analytics.instance.process.title');
  // "Now" covers only instances still reporting: a stopped instance's newest sample is from before it stopped.
  const stale = staleInstances(catalog);
  const current = instances.filter((id) => !stale.has(id)).map((id) => ({
    id,
    values: Object.fromEntries(PROCESS_GAUGES.map((entry) => [entry.key, newest(groupSeriesOf(data, entry.key, id), entry.field === 'sum' ? 'sum' : 'last')])),
  }));

  return (
    <ChartFrame
      title={title}
      help={t('analytics.instance.process.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={
        current.length
          ? t('analytics.instance.process.summary', {
              gauge: gaugeLabel(gauge),
              values: current.map((row) => `${row.id} ${format(row.values[gauge])}`).join(', '),
            })
          : ''
      }
      state={frameState(result, catalog, noReadings)}
      table={timeTable(times, series, format, t, fmt)}
      note={chosen.field === 'sum' ? t('analytics.instance.process.deltaNote') : null}
      exportName={`process-${gauge}`}
      actions={
        <ChartSelect
          label={t('analytics.instance.process.gaugeLabel')}
          tip={t('analytics.instance.process.gaugeTip')}
          value={gauge}
          onChange={setGauge}
          options={PROCESS_GAUGES.map((entry) => ({ value: entry.key, label: gaugeLabel(entry.key) }))}
        />
      }
    >
      <div className="sb-an-live">
        <MultiLineChart
          times={times}
          series={series}
          formatValue={format}
          onSelect={actions.onSelect}
          onWindow={actions.onWindow}
          ariaLabel={`${title}: ${gaugeLabel(gauge)}`}
          openIndex={openIndex}
          height={240}
        />
        {current.length ? (
          <div className="sb-an-table-scroll">
            <table className="sb-an-ops-table">
              <caption className="sb-an-live__caption">{t('analytics.instance.process.tableCaption')}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('analytics.instance.colInstance')}</th>
                  {PROCESS_GAUGES.map((entry) => (
                    <th key={entry.key} scope="col" style={{ textAlign: 'right' }}>
                      {gaugeLabel(entry.key)}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {current.map((row) => (
                  <tr key={row.id}>
                    <td className="sb-an-live__mono">{row.id}</td>
                    {PROCESS_GAUGES.map((entry) => (
                      <td key={entry.key} style={{ textAlign: 'right' }}>
                        {f[entry.format](row.values[entry.key])}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
      </div>
    </ChartFrame>
  );
}

/** The counters the shared store panel reads, by request id. */
export function storeRequests(params) {
  return {
    operations: ['getAnalyticsSeries', counterQuery(params, 'SharedStoreOperations')],
    failures: ['getAnalyticsSeries', counterQuery(params, 'SharedStoreFailures')],
    micros: ['getAnalyticsSeries', counterQuery(params, 'SharedStoreMicroseconds')],
    fallbacks: ['getAnalyticsSeries', counterQuery(params, 'RateLimitStoreFallbacks')],
    up: ['getAnalyticsGauges', gaugeQuery(params, { metric: 'SharedStoreUp', groupBy: 'instance', top: 50 })],
  };
}

/** Average latency in milliseconds per bucket from operation counts and their total microseconds (gap with none). */
export function averageLatencyMs(operations, micros) {
  return operations.map((count, index) => (count ? (micros[index] ?? 0) / count / 1000 : null));
}

/** AN-41: the shared state store: up per instance, operations, failures, average latency, and fallbacks. */
export function SharedStorePanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window } = useAnalytics();
  const [mode, setMode] = usePanelSetting('sharedStore.mode', ['operations', 'latency', 'up'], 'operations');
  const result = useAnalyticsRequests(storeRequests(params));
  const answers = result.data;
  const failed = answers ? Object.values(answers).find((answer) => answer.error) : null;
  const pick = (id) => answers?.[id]?.data ?? null;
  const operationsData = pick('operations');
  const { times, openIndex } = bucketTimes(operationsData);
  const stepMs = operationsData?.bucketSeconds ? operationsData.bucketSeconds * 1000 : window.stepMs;
  const actions = useWindowActions(times, stepMs);
  const operations = counterValues(operationsData);
  const failures = counterValues(pick('failures'));
  const fallbacks = counterValues(pick('fallbacks'));
  const latency = averageLatencyMs(operations, counterValues(pick('micros')));
  const upSeries = gaugeLines(seriesOfGauge(pick('up'), 'SharedStoreUp'), 'average');
  // "Now" covers only instances still reporting, as in the process summary.
  const stale = staleInstances(catalog);
  const upNow = seriesOfGauge(pick('up'), 'SharedStoreUp')
    .filter((item) => !stale.has(item.value))
    .map((item) => ({ id: item.value, up: newest(item) }));
  const totalOps = counterTotal(operationsData) ?? 0;
  const totalFailures = counterTotal(pick('failures')) ?? 0;
  const totalMicros = counterTotal(pick('micros')) ?? 0;
  const totalFallbacks = counterTotal(pick('fallbacks')) ?? 0;
  const avgMs = totalOps ? totalMicros / totalOps / 1000 : null;

  const lines = {
    operations: [
      { key: 'operations', label: t('analytics.instance.store.operations'), color: 'var(--color-chart-1)', dash: '', values: operations },
      { key: 'failures', label: t('analytics.instance.store.failures'), color: 'var(--color-danger)', dash: '6,3', values: failures },
      { key: 'fallbacks', label: t('analytics.instance.store.fallbacks'), color: 'var(--color-warning)', dash: '2,3', values: fallbacks },
    ],
    latency: [{ key: 'latency', label: t('analytics.instance.store.latency'), color: 'var(--color-chart-2)', dash: '', values: latency }],
    up: upSeries,
  }[mode];
  const format = mode === 'latency' ? f.latency : mode === 'up' ? f.share : f.count;
  const upTimes = bucketTimes(pick('up')).times;
  const chartTimes = mode === 'up' ? upTimes : times;
  const title = t('analytics.instance.store.title');
  const state = answers
    ? frameState({ data: failed ? null : answers, error: failed?.error ?? null, loading: false, reload: result.reload }, catalog, () =>
        !totalOps && !upNow.some((entry) => entry.up !== null)
      )
    : frameState(result, catalog);

  return (
    <ChartFrame
      title={title}
      help={t('analytics.instance.store.help')}
      legend={lines.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={
        answers
          ? t('analytics.instance.store.summary', {
              operations: f.count(totalOps),
              failures: f.count(totalFailures),
              latency: f.latency(avgMs),
              fallbacks: f.count(totalFallbacks),
            })
          : ''
      }
      state={state}
      emptyMessage={t('analytics.instance.store.empty')}
      table={timeTable(chartTimes, lines, format, t, fmt)}
      exportName={`shared-store-${mode}`}
      actions={
        <Segmented
          size="sm"
          ariaLabel={t('analytics.instance.store.modeLabel')}
          value={mode}
          onChange={setMode}
          options={['operations', 'latency', 'up'].map((value) => ({
            value,
            label: t(`analytics.instance.store.modes.${value}`),
            title: t(`analytics.instance.store.modeTips.${value}`),
          }))}
        />
      }
    >
      <div className="sb-an-live">
        <p className="sb-an-ops-metric">
          <span>
            {t('analytics.instance.store.upNow')}{' '}
            {upNow.length
              ? upNow.map((entry) => (
                  <Badge key={entry.id} tone={entry.up === null ? 'neutral' : entry.up >= 1 ? 'success' : 'danger'}>
                    {`${entry.id}: ${entry.up === null ? t('analytics.instance.store.unknown') : entry.up >= 1 ? t('analytics.instance.store.up') : t('analytics.instance.store.down')}`}
                  </Badge>
                ))
              : t('analytics.instance.store.noReadings')}
          </span>
          <span>
            {t('analytics.instance.store.operations')} <strong>{f.count(totalOps)}</strong>
          </span>
          <span>
            {t('analytics.instance.store.failures')} <strong>{f.count(totalFailures)}</strong> ({f.share(totalOps ? totalFailures / totalOps : null)})
          </span>
          <span>
            {t('analytics.instance.store.latency')} <strong>{f.latency(avgMs)}</strong>
          </span>
          <span>
            {t('analytics.instance.store.fallbacks')} <strong>{f.count(totalFallbacks)}</strong>
          </span>
        </p>
        <MultiLineChart
          times={chartTimes}
          series={lines}
          formatValue={format}
          onSelect={actions.onSelect}
          onWindow={actions.onWindow}
          ariaLabel={`${title}: ${t(`analytics.instance.store.modes.${mode}`)}`}
          openIndex={mode === 'up' ? bucketTimes(pick('up')).openIndex : openIndex}
          height={220}
        />
      </div>
    </ChartFrame>
  );
}

/** The Instances view below its KPI row. */
export default function InstancesPanels() {
  return (
    <div className="sb-an-grid" data-testid="analytics-instances-panels">
      <InstanceStatusPanel />
      <InstanceComparisonPanel />
      <ProcessResourcesPanel />
      <SharedStorePanel />
    </div>
  );
}
