// How long connections stay open (../../../../../archive/V7_ANALYTICS_PLAN.md AN-45 TCP session duration, and the duration part of
// AN-24 WebSocket tunnels): the distribution of a session's total time from `GET /analytics/histogram` with
// `measure=total` and the protocol filter narrowed to the session's protocols, its p50, p95, p99, p99.9, and
// average, and the same percentiles over the window from the latency series. The toolbar's percentile is drawn
// heavier and leads the summary.

import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import HistogramChart from '../HistogramChart';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { PERCENTILES, TCP_PROTOCOLS, analyticsQuery, scopedProtocols, styleForSeries } from '../../../utils/analytics';
import { noSamples, responseTimes, stepOf, timeTable, useBucketLinks, useSeries } from './connectionKit';
import './LivePanels.css';

/** The percentiles a duration surface shows: p50, p95, p99, p99.9, and average. */
export const DURATION_LINES = PERCENTILES.filter((pct) => pct !== 'max');

/** The histogram request for sessions of `protocols` (a comma list), or null when not applicable. */
export function durationHistogramQuery(params, protocols) {
  return protocols ? analyticsQuery(params, { measure: 'total', protocol: protocols }) : null;
}

/** Whether a histogram response has no sessions. */
export function noSessions(response) {
  return !response?.count && !(response?.bins ?? []).some((bin) => bin.count > 0);
}

/**
 * A session duration panel for `allowed` protocols: the histogram, or the percentiles over time. `id` names the
 * surface, `prefix` its strings (`title`, `help`, `summary`, `notApplicable`).
 */
export function DurationPanel({ id, allowed, prefix, exportName }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window } = useAnalytics();
  const [mode, setMode] = usePanelSetting(`${id}.mode`, ['histogram', 'time'], 'histogram');
  const protocols = scopedProtocols(params, allowed);
  const pct = params.pct;
  const pctLabel = t(`analytics.percentiles.${pct}`);
  const histogramQuery = durationHistogramQuery(params, protocols);
  const histogram = useAnalyticsData((client) => client.getAnalyticsHistogram(histogramQuery), ['histogram', histogramQuery], {
    enabled: Boolean(histogramQuery),
  });
  const percentiles = [...new Set([...DURATION_LINES, pct])];
  const over = useSeries(protocols && mode === 'time' ? { metric: 'latency', latency: 'total', protocol: protocols, percentiles: percentiles.join(',') } : null);
  const data = over.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => ({ protocol: protocols }), [protocols]);
  const links = useBucketLinks(times, step, selection);
  const series = percentiles.map((value, index) => ({
    key: value,
    label: t(`analytics.percentiles.${value}`),
    ...styleForSeries(value, index),
    dash: value === 'avg' ? '6,3' : styleForSeries(value, index).dash,
    width: value === pct ? 3.5 : 1.75,
    values: (data?.series?.[0]?.points ?? []).map((point) => point.latency?.[value] ?? null),
  }));
  const summaryData = histogram.data?.summary ?? null;
  const title = t(`${prefix}.title`);
  const bins = histogram.data?.bins ?? [];
  const lines = DURATION_LINES.map((value) => ({ key: value, label: t(`analytics.percentiles.${value}`), value: summaryData?.[value] ?? null }));
  const histogramTable = {
    columns: [
      { key: 'from', label: t('analytics.duration.colFrom'), render: (row) => f.latency(row.lowerBound), csv: (row) => row.lowerBound },
      { key: 'to', label: t('analytics.duration.colTo'), render: (row) => f.latency(row.upperBound), csv: (row) => row.upperBound },
      { key: 'count', label: t('analytics.duration.colCount'), align: 'right', render: (row) => f.exact(row.count), csv: (row) => row.count },
    ],
    rows: bins.filter((bin) => bin.count > 0),
    rowKey: (row) => `${row.lowerBound}-${row.upperBound}`,
  };
  const summary = summaryData?.count
    ? t(`${prefix}.summary`, {
        pct: pctLabel,
        value: f.latency(summaryData[pct]),
        total: f.count(summaryData.count),
        count: summaryData.count,
        all: lines.map((line) => `${line.label} ${f.latency(line.value)}`).join(', '),
      })
    : '';
  const state = mode === 'time' ? frameState(over, catalog, noSamples) : frameState(histogram, catalog, noSessions);

  return (
    <div id={id} className="sb-an-slot" data-surface={exportName}>
      <ChartFrame
        title={title}
        help={t(`${prefix}.help`)}
        legend={mode === 'time' ? series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })) : []}
        summary={summary}
        state={state}
        table={mode === 'time' ? timeTable(times, series, f.latency, t, fmt) : histogramTable}
        notApplicable={!protocols}
        notApplicableMessage={t(`${prefix}.notApplicable`)}
        exportName={`${exportName}-${mode}`}
        historyHref={links.hrefFor()}
        actions={
          <Segmented
            size="sm"
            ariaLabel={t('analytics.duration.modeLabel')}
            value={mode}
            onChange={setMode}
            options={[
              { value: 'histogram', label: t('analytics.duration.modeHistogram'), title: t('analytics.duration.modeHistogramTip') },
              { value: 'time', label: t('analytics.duration.modeTime'), title: t('analytics.duration.modeTimeTip') },
            ]}
          />
        }
      >
        <div className="sb-an-live">
          <dl className="sb-an-live__stats" aria-label={t('analytics.duration.percentilesLabel')}>
            {lines.map((line) => (
              <div key={line.key} className="sb-an-live__stat" data-active={line.key === pct || undefined} title={t('analytics.duration.statTip', { pct: line.label })}>
                <dt>{line.label}</dt>
                <dd>{f.latency(line.value)}</dd>
              </div>
            ))}
          </dl>
          {mode === 'time' ? (
            <MultiLineChart
              times={times}
              series={series}
              formatValue={f.latency}
              onSelect={links.onSelect}
              onWindow={links.onWindow}
              ariaLabel={`${title}: ${t('analytics.duration.modeTime')}`}
              openIndex={openIndex}
              height={240}
            />
          ) : (
            <HistogramChart bins={bins} formatBound={f.latency} ariaLabel={`${title}: ${t('analytics.duration.modeHistogram')}`} height={240} />
          )}
        </div>
      </ChartFrame>
    </div>
  );
}

/** AN-45 TCP session duration: accept to close of TCP and PROXY v2 sessions. */
export default function SessionDurationPanel() {
  return <DurationPanel id="an-45" allowed={TCP_PROTOCOLS} prefix="analytics.duration.tcp" exportName="tcp-session-duration" />;
}
