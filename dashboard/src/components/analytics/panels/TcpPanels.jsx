// The TCP view's charts (V7_ANALYTICS_PLAN.md "TCP listeners"): connection activity by outcome with a close
// reason 100% toggle (AN-05), throughput in both directions (AN-15), concurrent connections (AN-68, scoped to
// TCP), and dial latency percentiles (AN-65, `tcpOriginConnect`). The KPI tiles above them (AN-66) are the
// view's KpiRow. Every chart reads the rollups (AD2) and clicks through to the TCP Sessions tab with the bucket's
// window and the toolbar's listener, TCP endpoint, and origin.

import { useCallback } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import StackedAreaChart from '../StackedAreaChart';
import StackedBarChart from '../StackedBarChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { OTHER_GROUP, PERCENTILES, TCP_OUTCOMES, styleForSeries } from '../../../utils/analytics';
import { closeReasonLabel, closeReasonTip, outcomeLabel } from '../../views/TcpSessionDetailsModal';
import ConcurrencyPanel from './ConcurrencyPanel';
import SessionDurationPanel from './SessionDurationPanel';
import {
  OUTCOME_STYLE,
  noRecords,
  noSamples,
  responseTimes,
  stepOf,
  tcpSelection,
  timeTable,
  useBucketLinks,
  useSeries,
  useTcpProtocols,
} from './connectionKit';
import './ConnectionPanels.css';

/** The percentiles every latency chart draws (AD10); `max` only on request. */
const LATENCY_LINES = PERCENTILES.filter((pct) => pct !== 'max');

/** Values of a series' points for a field. */
const pointValues = (item, field) => (item?.points ?? []).map((point) => point[field] ?? null);

/** AN-05: connections ended per bucket, stacked by outcome group, or each close reason's share (100% area). */
export function TcpOutcomesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window, historyLinkFor } = useAnalytics();
  const protocols = useTcpProtocols();
  const [mode, setMode] = usePanelSetting('tcpOutcomes.mode', ['outcome', 'reason'], 'outcome');
  const reasons = mode === 'reason';
  const result = useSeries(protocols ? { metric: 'requests', protocol: protocols, groupBy: reasons ? 'closeReason' : 'outcome', top: reasons ? 8 : 10 } : null);
  const data = result.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => tcpSelection(protocols), [protocols]);
  const links = useBucketLinks(times, step, selection);

  const groups = (data?.series ?? [])
    .filter((item) => item.points.some((point) => point.count))
    .sort((a, b) => (reasons ? 0 : TCP_OUTCOMES.indexOf(a.value) - TCP_OUTCOMES.indexOf(b.value)));
  const labelOf = (item) =>
    item.other ? t('analytics.conn.other') : reasons ? closeReasonLabel(t, item.value) : outcomeLabel(t, item.value);
  const counts = groups.map((item, index) => ({
    key: item.other ? OTHER_GROUP : item.value,
    value: item.value,
    other: item.other,
    label: labelOf(item),
    ...(reasons ? styleForSeries(item.other ? OTHER_GROUP : item.value, index) : OUTCOME_STYLE[item.value] ?? styleForSeries(item.value, index)),
    values: pointValues(item, 'count'),
    total: item.points.reduce((sum, point) => sum + (point.count ?? 0), 0),
  }));
  const bucketTotals = times.map((_, index) => counts.reduce((sum, item) => sum + (item.values[index] ?? 0), 0));
  // The 100% view: each reason's share of the bucket; a bucket where nothing ended is a gap, not 0%.
  const shares = counts.map((item) => ({
    ...item,
    values: item.values.map((value, index) => (bucketTotals[index] ? (value ?? 0) / bucketTotals[index] : null)),
  }));
  const total = data?.totals?.count ?? 0;

  const legend = counts.map((item) => ({
    key: item.key,
    label: item.label,
    color: item.color,
    dash: item.dash,
    area: true,
    tip: reasons && !item.other ? closeReasonTip(t, item.value) : undefined,
  }));
  const table = timeTable(
    times,
    reasons
      ? counts.flatMap((item, index) => [
          item,
          { key: `${item.key}-share`, label: t('analytics.conn.shareOf', { name: item.label }), values: shares[index].values, format: f.share },
        ])
      : counts,
    f.count,
    t,
    fmt
  );
  const summary = total
    ? t('analytics.conn.outcomes.summary', {
        total: f.count(total),
        count: total,
        parts: counts.map((item) => `${item.label} ${f.count(item.total)} (${f.share(item.total / total)})`).join(', '),
      })
    : '';
  const title = t('analytics.conn.outcomes.title');

  // Per-group links to the matching sessions over the whole window.
  const groupLinks = counts
    .filter((item) => !item.other && item.total > 0)
    .map((item) => ({
      key: item.key,
      label: t('analytics.conn.outcomes.linkLabel', { name: item.label, count: f.count(item.total) }),
      href: historyLinkFor({ ...tcpSelection(protocols), [reasons ? 'closeReason' : 'outcome']: item.value }),
    }))
    .filter((item) => item.href);

  return (
    <ChartFrame
      title={title}
      help={t(reasons ? 'analytics.conn.outcomes.helpReason' : 'analytics.conn.outcomes.help')}
      legend={legend}
      summary={summary}
      state={frameState(result, catalog, noRecords)}
      table={table}
      notApplicable={!protocols}
      notApplicableMessage={t('analytics.conn.notTcp')}
      exportName={reasons ? 'tcp-close-reasons' : 'tcp-outcomes'}
      historyHref={links.hrefFor()}
      actions={
        <Segmented
          size="sm"
          ariaLabel={t('analytics.conn.outcomes.modeLabel')}
          value={mode}
          onChange={setMode}
          options={[
            { value: 'outcome', label: t('analytics.conn.outcomes.modeOutcome'), title: t('analytics.conn.outcomes.modeOutcomeTip') },
            { value: 'reason', label: t('analytics.conn.outcomes.modeReason'), title: t('analytics.conn.outcomes.modeReasonTip') },
          ]}
        />
      }
    >
      {reasons ? (
        <StackedAreaChart
          times={times}
          series={shares}
          formatValue={(value) => f.share(value)}
          onSelect={links.onSelect}
          onWindow={links.onWindow}
          ariaLabel={title}
          openIndex={openIndex}
          height={280}
        />
      ) : (
        <StackedBarChart
          times={times}
          series={counts}
          formatValue={f.count}
          onSelect={links.onSelect}
          onWindow={links.onWindow}
          ariaLabel={title}
          openIndex={openIndex}
          height={280}
        />
      )}
      {groupLinks.length ? (
        <p className="sb-an-conn-links">
          <span>{t('analytics.conn.outcomes.linksLabel')}</span>
          {groupLinks.map((item) => (
            <Link key={item.key} className="sb-an-link" to={item.href} title={t('analytics.conn.outcomes.linkTip')}>
              {item.label}
            </Link>
          ))}
        </p>
      ) : null}
    </ChartFrame>
  );
}

/** AN-15: bytes per second each way, client to origin against origin to client. */
export function TcpThroughputPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window } = useAnalytics();
  const protocols = useTcpProtocols();
  const result = useSeries(protocols ? { metric: 'bytesOut', protocol: protocols } : null);
  const data = result.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => tcpSelection(protocols), [protocols]);
  const links = useBucketLinks(times, step, selection);
  const all = data?.series?.[0];
  const series = [
    { key: 'in', label: t('analytics.conn.throughput.clientToOrigin'), color: 'var(--color-chart-1)', dash: '', values: pointValues(all, 'bytesInPerSecond') },
    { key: 'out', label: t('analytics.conn.throughput.originToClient'), color: 'var(--color-chart-2)', dash: '6,3', values: pointValues(all, 'bytesOutPerSecond') },
  ];
  const bytesIn = data?.totals?.bytesIn ?? 0;
  const bytesOut = data?.totals?.bytesOut ?? 0;
  const title = t('analytics.conn.throughput.title');
  const summary = data
    ? t('analytics.conn.throughput.summary', { in: f.bytes(bytesIn), out: f.bytes(bytesOut) })
    : '';
  const empty = (response) => !(response?.totals?.bytesIn || response?.totals?.bytesOut) && noRecords(response);

  return (
    <ChartFrame
      title={title}
      help={t('analytics.conn.throughput.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={summary}
      state={frameState(result, catalog, empty)}
      table={timeTable(times, series, f.bytesRate, t, fmt)}
      notApplicable={!protocols}
      notApplicableMessage={t('analytics.conn.notTcp')}
      exportName="tcp-throughput"
      historyHref={links.hrefFor()}
    >
      <MultiLineChart
        times={times}
        series={series}
        formatValue={f.bytesRate}
        onSelect={links.onSelect}
        onWindow={links.onWindow}
        ariaLabel={title}
        openIndex={openIndex}
        height={260}
      />
    </ChartFrame>
  );
}

/**
 * AN-65, TCP part: accept to origin connected (PROXY v2 header included), as p50, p95, p99, p99.9, and average
 * over time with the toolbar's percentile drawn heavier, or the toolbar's percentile per origin.
 */
export function TcpDialLatencyPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window, params } = useAnalytics();
  const protocols = useTcpProtocols();
  const [mode, setMode] = usePanelSetting('tcpDial.mode', ['percentiles', 'origin'], 'percentiles');
  const byOrigin = mode === 'origin';
  const pct = params.pct;
  const pctLabel = t(`analytics.percentiles.${pct}`);
  const percentiles = byOrigin ? [pct] : [...new Set([...LATENCY_LINES, pct])];
  const result = useSeries(
    protocols
      ? { metric: 'latency', latency: 'tcpOriginConnect', protocol: protocols, percentiles: percentiles.join(','), ...(byOrigin ? { groupBy: 'origin', top: 8 } : {}) }
      : null
  );
  const data = result.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => tcpSelection(protocols), [protocols]);
  const links = useBucketLinks(times, step, selection);

  const latencyValues = (item, field) => (item?.points ?? []).map((point) => point.latency?.[field] ?? null);
  const series = byOrigin
    ? (data?.series ?? []).map((item, index) => {
        const name = item.other ? OTHER_GROUP : item.value ?? item.name;
        return { key: name, label: item.other ? t('analytics.conn.other') : name, ...styleForSeries(name, index), values: latencyValues(item, pct) };
      })
    : percentiles.map((value, index) => ({
        key: value,
        label: t(`analytics.percentiles.${value}`),
        ...styleForSeries(value, index),
        dash: value === 'avg' ? '6,3' : styleForSeries(value, index).dash,
        width: value === pct ? 3.5 : 1.75,
        values: latencyValues(data?.series?.[0], value),
      }));
  const summaryValue = data?.totals?.latency?.[pct];
  const title = t('analytics.conn.dial.title');
  const summary = data?.totals?.latency?.count
    ? t('analytics.conn.dial.summary', { pct: pctLabel, value: f.latency(summaryValue), connections: f.count(data.totals.latency.count), count: data.totals.latency.count })
    : '';

  return (
    <ChartFrame
      title={title}
      help={t('analytics.conn.dial.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={summary}
      note={t('analytics.conn.dial.phases')}
      state={frameState(result, catalog, noSamples)}
      table={timeTable(times, series, f.latency, t, fmt)}
      notApplicable={!protocols}
      notApplicableMessage={t('analytics.conn.notTcp')}
      exportName="tcp-dial-latency"
      historyHref={links.hrefFor()}
      actions={
        <Segmented
          size="sm"
          ariaLabel={t('analytics.conn.dial.modeLabel')}
          value={mode}
          onChange={setMode}
          options={[
            { value: 'percentiles', label: t('analytics.conn.dial.modePercentiles'), title: t('analytics.conn.dial.modePercentilesTip') },
            { value: 'origin', label: t('analytics.conn.dial.modeOrigin', { pct: pctLabel }), title: t('analytics.conn.dial.modeOriginTip', { pct: pctLabel }) },
          ]}
        />
      }
    >
      <MultiLineChart
        times={times}
        series={series}
        formatValue={f.latency}
        onSelect={links.onSelect}
        onWindow={links.onWindow}
        ariaLabel={title}
        openIndex={openIndex}
        height={260}
      />
    </ChartFrame>
  );
}

/** The TCP view below its KPI row. */
export default function TcpPanels() {
  return (
    <div className="sb-an-conn-grid" data-testid="analytics-tcp-panels">
      <div className="sb-an-conn-grid__wide">
        <TcpOutcomesPanel />
      </div>
      <TcpThroughputPanel />
      <ConcurrencyPanel scope="tcp" />
      <div className="sb-an-conn-grid__wide">
        <TcpDialLatencyPanel />
      </div>
      <div className="sb-an-conn-grid__wide">
        <SessionDurationPanel />
      </div>
    </div>
  );
}
