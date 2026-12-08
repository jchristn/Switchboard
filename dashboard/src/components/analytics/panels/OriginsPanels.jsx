// The Origins view (../../../../../archive/V7_ANALYTICS_PLAN.md "Origins (Origins view, both protocols)"): the origin health timeline
// (AN-18), load distribution per origin for HTTP and TCP (AN-11), and latency by origin beside the EWMA that
// least-latency selection uses (AN-19). Each panel reads the toolbar's window and filters, so picking an
// endpoint or TCP endpoint shows the distribution within it. The panels are also embedded, filtered to one
// endpoint, TCP endpoint, or origin, in the detail views (AN-12, AN-13, AN-26).


import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Badge, DataTable, Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { MISSING_VALUE, useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { HTTP_PROTOCOLS, NONE_GROUP, OTHER_GROUP, TCP_PROTOCOLS, latencyQuery, styleForSeries } from '../../../utils/analytics';
import { useBreakdown, useBucketActions, useCounter, useGauges, useOriginHealth, useSeries, protocolOverride } from './surfaceHooks';
import {
  ORIGIN_STATES,
  STATE_GAUGES,
  STATE_STYLE,
  failuresByOrigin,
  healthTimeline,
  imbalance,
  latencyValues,
  latestByGroup,
  loadRows,
  noLatency,
  responseTimes,
  timelineEmpty,
} from './originsData';
import HealthTimelineChart from './HealthTimelineChart';
import ShareBars from './ShareBars';
import './surfaces.css';

const STATE_TONE = { Healthy: 'success', Draining: 'info', Ejected: 'warning', Unhealthy: 'danger' };
const LATENCY_PCTS = ['p50', 'p95', 'p99', 'p999', 'avg'];

/** An origin state as a badge with its text label (color never carries the state alone). */
export function StateBadge({ state }) {
  const { t } = useTranslation();
  if (!state) return <span>{MISSING_VALUE}</span>;
  return (
    <Badge tone={STATE_TONE[state] ?? 'neutral'} title={t(`analyticsSurfaces.states.${state}Tip`)}>
      {t(`analyticsSurfaces.states.${state}`)}
    </Badge>
  );
}

/** The display name of a group value: `(none)` and `(other)` translated. */
export function useGroupLabel() {
  const { t } = useTranslation();
  return (key) => (key === NONE_GROUP ? t('analyticsSurfaces.none') : key === OTHER_GROUP ? t('analyticsSurfaces.other') : key);
}

/** The filters that narrow which origins a panel shows (and that origin gauges cannot apply themselves). */
function scopingFilters(params) {
  return ['listener', 'endpoint', 'tcpEndpoint', 'protocol'].filter((key) => params[key]);
}

// ---------------------------------------------------------------------------------------------------------
// AN-18: origin health timeline.

export function OriginHealthTimelinePanel() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { params, catalog } = useAnalytics();
  const scoped = scopingFilters(params).length > 0 && !params.origin;
  // Origin gauges have no listener or endpoint dimension, so under those filters the timeline lists the origins
  // that served the filtered traffic.
  const served = useBreakdown({ groupBy: 'origin', top: 50 }, { enabled: scoped });
  const servedOrigins = (served.data?.rows ?? []).filter((row) => !row.other && row.value && row.value !== NONE_GROUP).map((row) => row.value);
  const waiting = scoped && !served.data && !served.error;
  const originOverride = scoped ? { origin: servedOrigins.join(',') || NONE_GROUP } : {};
  const gauges = useGauges(Object.values(STATE_GAUGES), { groupBy: 'origin', top: 50, ...originOverride }, { enabled: !waiting });
  const failures = useCounter('HealthCheckFailures', { groupBy: 'origin', top: 50, ...originOverride }, { enabled: !waiting });

  const timeline = healthTimeline(gauges.data);
  const failed = failuresByOrigin(failures.data);
  const { onSelect, onWindow } = useBucketActions(timeline.times);
  const state = frameState(waiting ? { loading: true } : gauges, catalog, () => timelineEmpty(timeline));
  const title = t('analyticsSurfaces.timeline.title');

  const unhealthyNow = timeline.rows.filter((row) => {
    const last = [...row.cells].reverse().find(Boolean);
    return last && last.state !== 'Healthy';
  });
  const summary = t('analyticsSurfaces.timeline.summary', {
    count: timeline.rows.length,
    attention: unhealthyNow.length ? unhealthyNow.map((row) => row.origin).join(', ') : t('analyticsSurfaces.timeline.allHealthy'),
  });

  return (
    <ChartFrame
      title={title}
      help={t('analyticsSurfaces.timeline.help')}
      state={state}
      emptyMessage={t('analyticsSurfaces.timeline.empty')}
      legend={[
        ...ORIGIN_STATES.map((key) => ({ key, label: t(`analyticsSurfaces.states.${key}`), tip: t(`analyticsSurfaces.states.${key}Tip`), color: STATE_STYLE[key].color, area: true })),
        { key: 'failure', label: t('analyticsSurfaces.timeline.failureMark'), tip: t('analyticsSurfaces.timeline.failureMarkTip'), color: 'var(--color-danger)' },
      ]}
      summary={summary}
      exportName="origin-health-timeline"
      table={{
        columns: [
          { key: 'time', label: t('analyticsSurfaces.columns.bucket'), render: (row) => fmt.dateTime(row.time), csv: (row) => new Date(row.time).toISOString() },
          ...timeline.rows.map((origin, column) => ({
            key: `o${column}`,
            label: origin.origin,
            render: (row) => row.values[column],
            csv: (row) => row.values[column],
          })),
        ],
        rows: timeline.times.map((time, index) => ({
          id: time,
          time,
          values: timeline.rows.map((origin) => {
            const cell = origin.cells[index];
            const failedCount = failed[origin.origin]?.[index] ?? 0;
            const text = cell ? t(`analyticsSurfaces.states.${cell.state}`) : t('analytics.chart.gap');
            return failedCount ? `${text} (${t('analyticsSurfaces.timeline.failures', { count: failedCount })})` : text;
          }),
        })),
      }}
    >
      <HealthTimelineChart timeline={timeline} failures={failed} onSelect={onSelect} onWindow={onWindow} ariaLabel={title} />
    </ChartFrame>
  );
}

// ---------------------------------------------------------------------------------------------------------
// AN-11: origin load distribution, HTTP or TCP.

export function OriginLoadPanel({ kind = 'http' }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const groupLabel = useGroupLabel();
  const { catalog, setFilter, historyLinkFor } = useAnalytics();
  const tcp = kind === 'tcp';
  const protocols = tcp ? TCP_PROTOCOLS : HTTP_PROTOCOLS;
  const breakdown = useBreakdown({ groupBy: 'origin', top: 20 }, { protocols });
  const active = useGauges(['OriginActiveRequests'], { groupBy: 'origin', top: 50 }, { enabled: !tcp && !breakdown.notApplicable });
  const health = useOriginHealth({ enabled: !breakdown.notApplicable });

  const rows = loadRows(breakdown.data, health.data?.byIdentifier ?? {}, latestByGroup(active.data, 'OriginActiveRequests'), { tcp });
  const title = t(tcp ? 'analyticsSurfaces.load.titleTcp' : 'analyticsSurfaces.load.titleHttp');
  const unit = t(tcp ? 'analyticsSurfaces.columns.connections' : 'analyticsSurfaces.columns.requests');
  const skew = imbalance(rows);
  const busiest = rows.find((row) => row.named);

  const summary = busiest
    ? t('analyticsSurfaces.load.summary', { count: rows.filter((row) => row.named).length, origin: busiest.origin, share: f.share(busiest.share) })
    : '';
  const note = skew !== null && skew >= 1.5 ? t('analyticsSurfaces.load.skewed', { value: fmt.number(skew, { maximumFractionDigits: 1 }) }) : null;

  const columns = [
    {
      key: 'origin',
      label: t('analyticsSurfaces.columns.origin'),
      render: (row) =>
        row.named && setFilter ? (
          <button type="button" className="sb-an-cell-link" onClick={() => setFilter('origin', row.origin)} title={t('analyticsSurfaces.filterTo', { value: row.origin })}>
            {row.origin}
          </button>
        ) : (
          <span className={row.named ? 'sb-an-mono' : undefined}>{groupLabel(row.origin)}</span>
        ),
    },
    { key: 'count', label: unit, align: 'right', render: (row) => f.count(row.count) },
    { key: 'share', label: t('analyticsSurfaces.columns.share'), align: 'right', render: (row) => f.share(row.share) },
    {
      key: 'active',
      label: t(tcp ? 'analyticsSurfaces.columns.openNow' : 'analyticsSurfaces.columns.activeNow'),
      tooltip: t(tcp ? 'analyticsSurfaces.columns.openNowTip' : 'analyticsSurfaces.columns.activeNowTip'),
      align: 'right',
      render: (row) => f.exact(row.active),
    },
    { key: 'bytes', label: t('analyticsSurfaces.columns.bytes'), align: 'right', render: (row) => f.bytes(row.bytes) },
    { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), align: 'right', render: (row) => f.share(row.errorRate) },
    {
      key: 'state',
      label: t('analyticsSurfaces.columns.state'),
      tooltip: t('analyticsSurfaces.columns.stateTip'),
      render: (row) => (
        <span className="sb-an-state">
          <StateBadge state={row.state} />
          {row.state === 'Ejected' && row.ejectedUntilUtc ? (
            <span className="sb-an-state__until">{t('analyticsSurfaces.load.until', { time: fmt.dateTime(row.ejectedUntilUtc, { hour: '2-digit', minute: '2-digit' }) })}</span>
          ) : null}
        </span>
      ),
    },
    {
      key: 'records',
      label: t('analyticsSurfaces.columns.records'),
      isAction: true,
      render: (row) => {
        const href = row.named && historyLinkFor ? historyLinkFor({ origin: row.origin, protocol: tcp ? TCP_PROTOCOLS.join(',') : undefined }) : null;
        return href ? (
          <Link className="sb-an-link" to={href} title={t('analytics.chart.openHistoryTip')}>
            {t('analyticsSurfaces.openRecords')}
          </Link>
        ) : null;
      },
    },
  ];

  return (
    <ChartFrame
      title={title}
      help={t(tcp ? 'analyticsSurfaces.load.helpTcp' : 'analyticsSurfaces.load.helpHttp')}
      state={frameState(breakdown, catalog, (data) => !(data.rows ?? []).some((row) => row.count > 0))}
      notApplicable={breakdown.notApplicable}
      notApplicableMessage={t(tcp ? 'analyticsSurfaces.notTcp' : 'analyticsSurfaces.notHttp')}
      summary={summary}
      note={note}
      exportName={tcp ? 'origin-load-tcp' : 'origin-load-http'}
      table={{
        columns: [
          { key: 'origin', label: t('analyticsSurfaces.columns.origin'), csv: (row) => row.origin },
          { key: 'count', label: unit },
          { key: 'share', label: t('analyticsSurfaces.columns.share'), render: (row) => f.share(row.share) },
          { key: 'active', label: t(tcp ? 'analyticsSurfaces.columns.openNow' : 'analyticsSurfaces.columns.activeNow') },
          { key: 'bytesIn', label: t('analyticsSurfaces.columns.bytesIn') },
          { key: 'bytesOut', label: t('analyticsSurfaces.columns.bytesOut') },
          { key: 'errors', label: t('analyticsSurfaces.columns.errors') },
          { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), render: (row) => f.share(row.errorRate) },
          { key: 'state', label: t('analyticsSurfaces.columns.state'), render: (row) => (row.state ? t(`analyticsSurfaces.states.${row.state}`) : MISSING_VALUE), csv: (row) => row.state ?? '' },
        ],
        rows,
        rowKey: (row) => row.key,
      }}
    >
      <ShareBars
        label={title}
        rows={rows.map((row) => ({
          key: row.key,
          label: groupLabel(row.origin),
          share: row.share,
          text: `${f.count(row.count)} (${f.share(row.share)})`,
          badge: row.state && row.state !== 'Healthy' ? <StateBadge state={row.state} /> : null,
        }))}
      />
      <div className="sb-an-frame__inline-table">
        <DataTable columns={columns} rows={rows} rowKey={(row) => row.key} emptyMessage={t('analytics.empty.noData')} />
      </div>
    </ChartFrame>
  );
}

// ---------------------------------------------------------------------------------------------------------
// AN-19: latency by origin, with the EWMA.

export function OriginLatencyPanel({ allowTcp = true, allowHttp = true }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const groupLabel = useGroupLabel();
  const { params, catalog } = useAnalytics();
  const [kind, setKind] = usePanelSetting(
    'originLatency.kind',
    [allowHttp ? 'origin' : null, allowTcp ? 'tcpOriginConnect' : null].filter(Boolean),
    allowHttp ? 'origin' : 'tcpOriginConnect'
  );
  const tcp = kind === 'tcpOriginConnect';
  const pct = params.pct;
  const pctLabel = t(`analytics.percentiles.${pct}`);

  const series = useSeries(
    { metric: 'latency', latency: kind, percentiles: pct, groupBy: 'origin', top: 8 },
    { protocols: tcp ? TCP_PROTOCOLS : HTTP_PROTOCOLS }
  );
  // The table: every percentile per origin from one breakdown (a setup kind keeps only its own filters).
  const scope = protocolOverride(params, tcp ? TCP_PROTOCOLS : HTTP_PROTOCOLS);
  let request = null;
  if (scope) {
    request = latencyQuery(params, kind, { groupBy: 'origin', top: 20, orderBy: pct, ...(tcp ? {} : scope) });
    delete request.metric;
  }
  const breakdown = useAnalyticsData((client) => client.getAnalyticsBreakdown(request), ['breakdown', request], { enabled: Boolean(request) });
  const health = useOriginHealth({ enabled: !tcp && Boolean(scope) });
  const byIdentifier = health.data?.byIdentifier ?? {};

  const { times, openIndex } = responseTimes(series.data);
  const { onSelect, onWindow } = useBucketActions(times, tcp ? { protocol: TCP_PROTOCOLS.join(',') } : {});
  const lines = (series.data?.series ?? []).map((entry, index) => {
    const name = entry.other ? OTHER_GROUP : entry.value ?? entry.name;
    return { key: name, label: groupLabel(name), ...styleForSeries(name, index), values: latencyValues(entry, pct) };
  });
  const title = t('analyticsSurfaces.latency.title');
  const rows = (breakdown.data?.rows ?? []).map((row) => {
    const key = row.other ? OTHER_GROUP : row.value ?? NONE_GROUP;
    return { key, origin: key, count: row.count ?? 0, latency: row.latency ?? null, ewma: row.other ? null : byIdentifier[row.value]?.latencyEwmaMs ?? null };
  });
  const slowest = rows.filter((row) => row.origin !== OTHER_GROUP && row.origin !== NONE_GROUP && row.latency?.[pct] !== undefined)[0];

  return (
    <ChartFrame
      title={title}
      help={t(tcp ? 'analyticsSurfaces.latency.helpTcp' : 'analyticsSurfaces.latency.helpHttp', { pct: pctLabel })}
      state={frameState(series, catalog, noLatency)}
      notApplicable={series.notApplicable}
      notApplicableMessage={t(tcp ? 'analyticsSurfaces.notTcp' : 'analyticsSurfaces.notHttp')}
      legend={lines.map((line) => ({ key: line.key, label: line.label, color: line.color, dash: line.dash }))}
      summary={slowest ? t('analyticsSurfaces.latency.summary', { origin: slowest.origin, pct: pctLabel, value: f.latency(slowest.latency?.[pct]) }) : ''}
      exportName="latency-by-origin"
      actions={
        allowHttp && allowTcp ? (
          <Segmented
            size="sm"
            ariaLabel={t('analyticsSurfaces.latency.kind')}
            value={kind}
            onChange={setKind}
            options={[
              { value: 'origin', label: t('analyticsSurfaces.latency.kindHttp'), title: t('analyticsSurfaces.latency.kindHttpTip') },
              { value: 'tcpOriginConnect', label: t('analyticsSurfaces.latency.kindTcp'), title: t('analyticsSurfaces.latency.kindTcpTip') },
            ]}
          />
        ) : null
      }
      table={{
        columns: [
          { key: 'time', label: t('analyticsSurfaces.columns.bucket'), render: (row) => fmt.dateTime(row.time), csv: (row) => new Date(row.time).toISOString() },
          ...lines.map((line) => ({ key: `s-${line.key}`, label: line.label, render: (row) => f.latency(row.values[line.key]), csv: (row) => row.values[line.key] ?? '' })),
        ],
        rows: times.map((time, index) => ({ id: time, time, values: Object.fromEntries(lines.map((line) => [line.key, line.values[index]])) })),
      }}
    >
      <MultiLineChart
        times={times}
        series={lines}
        formatValue={f.latency}
        onSelect={onSelect}
        onWindow={onWindow}
        openIndex={openIndex}
        ariaLabel={t('analyticsSurfaces.latency.aria', { pct: pctLabel })}
        height={260}
      />
      <div className="sb-an-frame__inline-table">
        <DataTable
          columns={[
            { key: 'origin', label: t('analyticsSurfaces.columns.origin'), render: (row) => <span className="sb-an-mono">{groupLabel(row.origin)}</span> },
            { key: 'count', label: t(tcp ? 'analyticsSurfaces.columns.connections' : 'analyticsSurfaces.columns.requests'), align: 'right', render: (row) => f.count(row.count) },
            ...LATENCY_PCTS.map((key) => ({
              key,
              label: t(`analytics.percentiles.${key}`),
              align: 'right',
              render: (row) => <span className={key === pct ? 'sb-an-strong' : undefined}>{f.latency(row.latency?.[key])}</span>,
            })),
            ...(tcp
              ? []
              : [
                  {
                    key: 'ewma',
                    label: t('analyticsSurfaces.columns.ewma'),
                    tooltip: t('analyticsSurfaces.columns.ewmaTip'),
                    align: 'right',
                    render: (row) => f.latency(row.ewma),
                  },
                ]),
          ]}
          rows={rows}
          rowKey={(row) => row.key}
          emptyMessage={t('analytics.empty.noData')}
        />
      </div>
    </ChartFrame>
  );
}

/** The Origins view's panels, below its KPI row. */
export default function OriginsPanels() {
  return (
    <>
      <OriginHealthTimelinePanel />
      {/* Full width each: the load tables carry seven columns. */}
      <OriginLoadPanel kind="http" />
      <OriginLoadPanel kind="tcp" />
      <OriginLatencyPanel />
    </>
  );
}
