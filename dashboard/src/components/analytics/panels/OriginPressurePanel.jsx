// AN-29: origin connection pressure on the Origins view. Per HTTP origin, the requests it is working on
// (`OriginActiveRequests`) and the requests waiting for one of its `MaxParallelRequests` slots
// (`OriginPendingRequests`), at the highest sample in each bucket, with the origin's limits: `MaxParallelRequests`
// caps the active requests, and past `RateLimitRequestsThreshold` active plus pending a new request gets 429. With
// one origin on the chart the limits are drawn as lines; the table lists every origin's peaks against its limits.
// The origin gauges carry no listener or endpoint, so under those filters the chart lists the origins that served
// the filtered traffic (as the health timeline does).


import { useTranslation } from 'react-i18next';
import { DataTable, Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { MISSING_VALUE, useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { NONE_GROUP, gaugeValue, styleForSeries } from '../../../utils/analytics';
import { useBreakdown, useBucketActions, useGauges } from './surfaceHooks';
import { responseTimes } from './originsData';
import { timeTable } from './connectionKit';
import './surfaces.css';

export const PRESSURE_MEASURES = ['active', 'pending', 'total'];
const ACTIVE = 'OriginActiveRequests';
const PENDING = 'OriginPendingRequests';
const MAX_LINES = 8;

/** The highest reading per bucket of one gauge, per origin: { origin: (number|null)[] }. A bucket with no sample is null. */
function peaksByOrigin(response, gauge) {
  const out = {};
  for (const series of response?.series ?? []) {
    if (series.gauge !== gauge || series.other || series.value === null || series.value === undefined) continue;
    out[series.value] = (series.points ?? []).map((point) => gaugeValue(point, 'max'));
  }
  return out;
}

/**
 * Per origin and bucket, the pressure for a measure: active, pending, or both added (each at its highest sample in
 * the bucket, so the sum is an upper bound). Origins in `exclude` (TCP origins) are left out.
 * Returns [{ origin, values, peak }] busiest first.
 */
export function pressureSeries(response, measure, exclude = new Set()) {
  const active = peaksByOrigin(response, ACTIVE);
  const pending = peaksByOrigin(response, PENDING);
  const origins = [...new Set([...Object.keys(active), ...Object.keys(pending)])].filter((origin) => !exclude.has(origin));
  return origins
    .map((origin) => {
      const a = active[origin] ?? [];
      const p = pending[origin] ?? [];
      const length = Math.max(a.length, p.length);
      const values = Array.from({ length }, (_, index) => {
        if (measure === 'active') return a[index] ?? null;
        if (measure === 'pending') return p[index] ?? null;
        if ((a[index] ?? null) === null && (p[index] ?? null) === null) return null;
        return (a[index] ?? 0) + (p[index] ?? 0);
      });
      const peak = Math.max(-1, ...values.filter((value) => value !== null));
      return { origin, values, peak: peak < 0 ? null : peak };
    })
    .sort((x, y) => (y.peak ?? -1) - (x.peak ?? -1) || x.origin.localeCompare(y.origin, undefined, { numeric: true }));
}

/**
 * One table row per origin: its highest active and pending readings in the window, its limits (when the origin list
 * has it), and the highest active plus pending as a share of the 429 threshold. Busiest against its threshold first.
 */
export function pressureRows(response, limitsById = {}, exclude = new Set()) {
  const active = peaksByOrigin(response, ACTIVE);
  const pending = peaksByOrigin(response, PENDING);
  const origins = [...new Set([...Object.keys(active), ...Object.keys(pending)])].filter((origin) => !exclude.has(origin));
  const peakOf = (values) => {
    const present = (values ?? []).filter((value) => value !== null);
    return present.length ? Math.max(...present) : null;
  };
  return origins
    .map((origin) => {
      const a = active[origin] ?? [];
      const p = pending[origin] ?? [];
      const totals = Array.from({ length: Math.max(a.length, p.length) }, (_, index) =>
        (a[index] ?? null) === null && (p[index] ?? null) === null ? null : (a[index] ?? 0) + (p[index] ?? 0)
      );
      const limits = limitsById[origin] ?? null;
      const peakTotal = peakOf(totals);
      const threshold = limits?.rateLimitRequestsThreshold ?? null;
      return {
        origin,
        peakActive: peakOf(a),
        peakPending: peakOf(p),
        peakTotal,
        maxParallel: limits?.maxParallelRequests ?? null,
        threshold,
        utilization: peakTotal !== null && threshold ? peakTotal / threshold : null,
      };
    })
    .sort((x, y) => (y.utilization ?? -1) - (x.utilization ?? -1) || (y.peakTotal ?? -1) - (x.peakTotal ?? -1) || x.origin.localeCompare(y.origin));
}

/** Whether a gauges response has no reading of either gauge. */
function noPressure(response) {
  return !(response?.series ?? []).some((series) => (series.points ?? []).some((point) => point.sampleCount));
}

/** The origins list (one bounded page) as { identifier: { type, maxParallelRequests, rateLimitRequestsThreshold } }. */
function useOriginLimits() {
  return useAnalyticsData(
    async (client) => {
      const page = await client.enumerateOrigins({ maxResults: 100 });
      const list = Array.isArray(page?.objects) ? page.objects : [];
      return Object.fromEntries(
        list.map((origin) => [
          origin.identifier,
          { type: origin.type ?? 'Http', maxParallelRequests: origin.maxParallelRequests ?? null, rateLimitRequestsThreshold: origin.rateLimitRequestsThreshold ?? null },
        ])
      );
    },
    ['originLimits']
  );
}

export default function OriginPressurePanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { params, catalog } = useAnalytics();
  const [measure, setMeasure] = usePanelSetting('pressure.measure', PRESSURE_MEASURES, 'active');

  // Origin gauges have no listener or endpoint dimension: under those filters, chart the origins that served it.
  const scoped = ['listener', 'endpoint', 'tcpEndpoint', 'protocol'].some((key) => params[key]) && !params.origin;
  const served = useBreakdown({ groupBy: 'origin', top: 50 }, { enabled: scoped });
  const servedOrigins = (served.data?.rows ?? []).filter((row) => !row.other && row.value && row.value !== NONE_GROUP).map((row) => row.value);
  const waiting = scoped && !served.data && !served.error;
  const originOverride = scoped ? { origin: servedOrigins.join(',') || NONE_GROUP } : {};
  const gauges = useGauges([ACTIVE, PENDING], { groupBy: 'origin', top: 50, ...originOverride }, { enabled: !waiting });
  const limits = useOriginLimits();
  const limitsById = limits.data ?? {};
  const tcpOrigins = new Set(Object.entries(limitsById).filter(([, value]) => value.type === 'Tcp').map(([key]) => key));

  const { times, openIndex } = responseTimes(gauges.data);
  const all = pressureSeries(gauges.data, measure, tcpOrigins);
  const shown = all.slice(0, MAX_LINES);
  const single = shown.length === 1 ? shown[0].origin : null;
  const { onSelect, onWindow } = useBucketActions(times, single ? { origin: single } : {});
  const series = shown.map((item, index) => ({ key: item.origin, label: item.origin, ...styleForSeries(item.origin, index), values: item.values }));
  const rows = pressureRows(gauges.data, limitsById, tcpOrigins);

  const own = single ? limitsById[single] : null;
  const references = [];
  if (own && measure !== 'pending' && own.maxParallelRequests) references.push({ value: own.maxParallelRequests, label: t('analyticsSurfaces.pressure.maxParallel', { value: f.exact(own.maxParallelRequests) }) });
  if (own && measure === 'total' && own.rateLimitRequestsThreshold) references.push({ value: own.rateLimitRequestsThreshold, label: t('analyticsSurfaces.pressure.threshold', { value: f.exact(own.rateLimitRequestsThreshold) }) });

  const top = rows[0];
  const summary = top
    ? top.utilization !== null
      ? t('analyticsSurfaces.pressure.summary', { origin: top.origin, active: f.exact(top.peakActive), pending: f.exact(top.peakPending), share: f.share(top.utilization) })
      : t('analyticsSurfaces.pressure.summaryNoLimit', { origin: top.origin, active: f.exact(top.peakActive), pending: f.exact(top.peakPending) })
    : '';
  const severalInstances = (catalog?.instances ?? []).length > 1 && !params.instance;
  const title = t('analyticsSurfaces.pressure.title');
  const state = frameState(waiting ? { loading: true } : gauges, catalog, noPressure);

  return (
    <ChartFrame
      title={title}
      help={t('analyticsSurfaces.pressure.help')}
      state={state}
      emptyMessage={t('analyticsSurfaces.pressure.empty')}
      legend={[
        ...series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })),
        ...references.map((line, index) => ({ key: `limit-${index}`, label: line.label, color: 'var(--color-text-subtle)', dash: '4,4' })),
      ]}
      summary={summary}
      note={severalInstances ? t('analyticsSurfaces.pressure.perInstance') : null}
      exportName={`origin-pressure-${measure}`}
      table={timeTable(times, series, f.exact, t, fmt)}
      actions={
        <Segmented
          size="sm"
          ariaLabel={t('analyticsSurfaces.pressure.measure')}
          value={measure}
          onChange={setMeasure}
          options={PRESSURE_MEASURES.map((key) => ({ value: key, label: t(`analyticsSurfaces.pressure.${key}`), title: t(`analyticsSurfaces.pressure.${key}Tip`) }))}
        />
      }
    >
      <MultiLineChart
        times={times}
        series={series}
        references={references}
        formatValue={f.exact}
        integer
        onSelect={onSelect}
        onWindow={onWindow}
        openIndex={openIndex}
        ariaLabel={t('analyticsSurfaces.pressure.aria', { measure: t(`analyticsSurfaces.pressure.${measure}`) })}
        height={260}
      />
      <div className="sb-an-frame__inline-table">
        <DataTable
          columns={[
            { key: 'origin', label: t('analyticsSurfaces.columns.origin'), render: (row) => <span className="sb-an-mono">{row.origin}</span> },
            { key: 'peakActive', label: t('analyticsSurfaces.pressure.peakActive'), tooltip: t('analyticsSurfaces.pressure.activeTip'), align: 'right', render: (row) => f.exact(row.peakActive) },
            { key: 'peakPending', label: t('analyticsSurfaces.pressure.peakPending'), tooltip: t('analyticsSurfaces.pressure.pendingTip'), align: 'right', render: (row) => f.exact(row.peakPending) },
            { key: 'maxParallel', label: t('analyticsSurfaces.pressure.maxParallelColumn'), tooltip: t('analyticsSurfaces.pressure.maxParallelTip'), align: 'right', render: (row) => (row.maxParallel === null ? MISSING_VALUE : f.exact(row.maxParallel)) },
            { key: 'threshold', label: t('analyticsSurfaces.pressure.thresholdColumn'), tooltip: t('analyticsSurfaces.pressure.thresholdTip'), align: 'right', render: (row) => (row.threshold === null ? MISSING_VALUE : f.exact(row.threshold)) },
            {
              key: 'utilization',
              label: t('analyticsSurfaces.pressure.utilization'),
              tooltip: t('analyticsSurfaces.pressure.utilizationTip'),
              align: 'right',
              render: (row) => <span className={row.utilization >= 0.8 ? 'sb-an-strong' : undefined}>{row.utilization === null ? MISSING_VALUE : f.share(row.utilization)}</span>,
            },
          ]}
          rows={rows}
          rowKey={(row) => row.origin}
          emptyMessage={t('analytics.empty.noData')}
        />
      </div>
    </ChartFrame>
  );
}
