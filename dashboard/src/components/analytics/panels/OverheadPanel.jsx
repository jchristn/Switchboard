// AN-16 Gateway overhead (../../../../../archive/V7_ANALYTICS_PLAN.md "HTTP listeners", Latency view): time spent in Switchboard
// (routing, policies, queueing for a connection; ANALYTICS.md latency kind `overhead`) against time waiting on
// the origin (`origin`), as two lines at the toolbar's percentile, or every percentile of the overhead (AD10),
// with the endpoints that spend the most time in Switchboard below. Requests that reached an origin only.


import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { HTTP_PROTOCOLS, OTHER_GROUP, analyticsQuery, latencyQuery, scopedProtocols, styleForSeries } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import { PERCENTILE_LINES, useCombined } from './LatencyPanels';
import { ChartToggle, SegmentBars, TimeSeriesFrame, noRecords, sentence, seriesTimes, useAnalyticsRequest, useGroupLabel, useWindowText } from './chartPanelKit';

const OVERHEAD_COLOR = 'var(--color-chart-5)';
const ORIGIN_COLOR = 'var(--color-chart-1)';

/** The AN-16 requests: overhead and origin time at the toolbar's percentile, or every overhead percentile. */
export function overheadRequests(params, mode) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return { overhead: null, origin: null };
  if (mode === 'percentiles') {
    return { overhead: ['getAnalyticsSeries', latencyQuery(params, 'overhead', { protocol, percentiles: PERCENTILE_LINES.join(',') })], origin: null };
  }
  const overrides = { protocol, percentiles: params.pct };
  return {
    overhead: ['getAnalyticsSeries', latencyQuery(params, 'overhead', overrides)],
    origin: ['getAnalyticsSeries', latencyQuery(params, 'origin', overrides)],
  };
}

/** The per-endpoint requests: overhead and origin time per endpoint, ranked by overhead at the percentile. */
export function overheadEndpointRequests(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return { overhead: null, origin: null };
  const base = { protocol, groupBy: 'endpoint', top: 10 };
  return {
    overhead: ['getAnalyticsBreakdown', analyticsQuery(params, { ...base, latency: 'overhead', orderBy: params.pct })],
    origin: ['getAnalyticsBreakdown', analyticsQuery(params, { ...base, latency: 'origin', top: 50 })],
  };
}

const latencyOf = (point, pct) => {
  const value = point?.latency?.[pct];
  return value === undefined ? null : value;
};

/** AN-16: overhead against origin time over time. */
export function OverheadOverTime() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const [mode, setMode] = usePanelSetting('overhead.mode', ['compare', 'percentiles'], 'compare');
  const requests = overheadRequests(params, mode);
  const { results, result } = useCombined(requests);
  const overhead = results.overhead.data;
  const { times, openIndex, stepMs } = seriesTimes(overhead, timeWindow.stepMs);
  const pctLabel = (pct) => t(`analytics.percentiles.${pct}`);
  let series;
  let parts;
  if (mode === 'compare') {
    series = [
      { key: 'overhead', label: t('analytics.http.latency.partSwitchboard'), color: OVERHEAD_COLOR, dash: '', values: (overhead?.series?.[0]?.points ?? []).map((point) => latencyOf(point, params.pct)) },
      { key: 'origin', label: t('analytics.http.latency.partOrigin'), color: ORIGIN_COLOR, dash: '6,3', values: (results.origin.data?.series?.[0]?.points ?? []).map((point) => latencyOf(point, params.pct)) },
    ];
    const ours = overhead?.totals?.latency?.[params.pct];
    const theirs = results.origin.data?.totals?.latency?.[params.pct];
    parts = [
      `${t('analytics.http.latency.partSwitchboard')} ${f.latency(ours)}`,
      `${t('analytics.http.latency.partOrigin')} ${f.latency(theirs)}`,
      ours !== null && ours !== undefined && theirs ? t('analytics.latency.overhead.shareSummary', { value: f.share(ours / (ours + theirs)) }) : null,
    ];
  } else {
    const points = overhead?.series?.[0]?.points ?? [];
    series = PERCENTILE_LINES.map((pct, index) => ({ key: pct, label: pctLabel(pct), ...styleForSeries(pct, index), values: points.map((point) => latencyOf(point, pct)) }));
    parts = PERCENTILE_LINES.map((pct) => `${pctLabel(pct)} ${f.latency(overhead?.totals?.latency?.[pct])}`);
  }
  const title = mode === 'compare' ? t('analytics.latency.overhead.title', { pct: pctLabel(params.pct) }) : t('analytics.latency.overhead.percentilesTitle');
  const samples = overhead?.totals?.latency?.count;
  const summary = sentence(title, windowText, [...parts, samples ? t('analytics.http.summary.samples', { value: f.count(samples), count: samples }) : null]);
  return (
    <TimeSeriesFrame
      id="an-16-time"
      title={title}
      help={t('analytics.latency.overhead.help')}
      kind="line"
      state={frameState(result, catalog, () => noRecords(overhead))}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.latency}
      summary={summary}
      actions={
        <ChartToggle
          label={t('analytics.latency.overhead.mode')}
          value={mode}
          onChange={setMode}
          options={[
            { value: 'compare', label: t('analytics.latency.overhead.compare'), title: t('analytics.latency.overhead.compareTip') },
            { value: 'percentiles', label: t('analytics.latency.overhead.percentiles'), title: t('analytics.latency.overhead.percentilesTip') },
          ]}
        />
      }
      notApplicable={!requests.overhead}
      notApplicableMessage={t('analytics.http.httpOnly')}
      emptyMessage={t('analytics.latency.overhead.none')}
      exportName="gateway-overhead"
    />
  );
}

/** AN-16: the endpoints with the most time in Switchboard, with their origin time beside it. */
export function OverheadByEndpoint() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { params, catalog, historyLinkFor } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const requests = overheadEndpointRequests(params);
  const overhead = useAnalyticsRequest(requests.overhead);
  const origin = useAnalyticsRequest(requests.origin);
  const pct = params.pct;
  const originOf = new Map((origin.data?.rows ?? []).map((row) => [row.other ? OTHER_GROUP : row.value, row.latency?.[pct] ?? null]));
  const rows = (overhead.data?.rows ?? [])
    .filter((row) => row.latency?.count)
    .map((row) => {
      const key = row.other ? OTHER_GROUP : row.value;
      return { key, label: key === OTHER_GROUP ? t('analytics.panel.other') : labelOf('endpoint', key), overhead: row.latency?.[pct] ?? 0, origin: originOf.get(key) ?? null, count: row.latency.count };
    });
  const segments = [{ key: 'overhead', label: t('analytics.http.latency.partSwitchboard'), color: OVERHEAD_COLOR }];
  const bars = rows.map((row) => ({
    key: row.key,
    label: row.label,
    href: row.key === OTHER_GROUP || row.key === '(none)' ? null : historyLinkFor({ endpoint: row.key }),
    total: row.overhead,
    note: t('analytics.latency.overhead.originNote', { value: f.latency(row.origin) }),
    segments: [{ key: 'overhead', value: row.overhead }],
  }));
  const pctLabel = t(`analytics.percentiles.${pct}`);
  const title = t('analytics.latency.overhead.endpointsTitle', { pct: pctLabel });
  const summary = sentence(title, windowText, rows.slice(0, 5).map((row) => `${row.label} ${f.latency(row.overhead)}`));
  const table = {
    columns: [
      { key: 'label', label: t('analytics.filters.endpoint') },
      { key: 'overhead', label: t('analytics.http.latency.partSwitchboard'), align: 'right', render: (row) => f.latency(row.overhead), csv: (row) => row.overhead },
      { key: 'origin', label: t('analytics.http.latency.partOrigin'), align: 'right', render: (row) => f.latency(row.origin), csv: (row) => row.origin ?? '' },
      { key: 'count', label: t('analytics.latency.overhead.samples'), align: 'right', render: (row) => fmt.number(row.count) },
    ],
    rows: rows.map((row) => ({ ...row, id: row.key })),
    rowKey: (row) => row.id,
  };
  return (
    <div id="an-16-endpoints" className="sb-an-slot" data-surface="gateway-overhead-endpoints">
      <ChartFrame
        title={title}
        help={t('analytics.latency.overhead.endpointsHelp')}
        summary={summary}
        state={frameState({ ...overhead, error: overhead.error ?? origin.error }, catalog, () => rows.length === 0)}
        table={table}
        notApplicable={!requests.overhead}
        notApplicableMessage={t('analytics.http.httpOnly')}
        emptyMessage={t('analytics.latency.overhead.none')}
        exportName="gateway-overhead-endpoints"
        historyHref={historyLinkFor({})}
      >
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={f.latency} linkTip={t('analytics.counters.linkTip')} />
      </ChartFrame>
    </div>
  );
}

/** AN-16 Gateway overhead. */
export default function OverheadPanel() {
  const { t } = useTranslation();
  return (
    <section id="an-16" className="sb-an-group" aria-labelledby="an-16-title">
      <h3 className="sb-an-group__title" id="an-16-title" title={t('analytics.latency.overhead.groupTip')}>
        {t('analytics.latency.overhead.group')}
      </h3>
      <div className="sb-an-grid">
        <OverheadOverTime />
        <OverheadByEndpoint />
      </div>
    </section>
  );
}
