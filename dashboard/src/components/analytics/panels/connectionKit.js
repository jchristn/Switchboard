// Helpers shared by the TCP and Connections views' panels (../../../../../archive/V7_ANALYTICS_PLAN.md AN-04, AN-05, AN-15, AN-17,
// AN-65, AN-68): data hooks bound to the toolbar's window and filters, conversions from the camelCased series and
// gauge responses to chart input, the data tables behind the charts, and the click-through to the TCP Sessions
// and Request History tabs. Modeled on PepperX `views/analytics/panelKit.jsx`.

import { useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { TCP_PROTOCOLS, analyticsQuery, gaugeQuery, gaugeValue, latencyQuery, scopedProtocols } from '../../../utils/analytics';

/** Outcome groups (`TcpOutcomeEnum`) in contract order, each with the status token TCP Sessions uses for it. */
export const OUTCOME_STYLE = {
  Clean: { color: 'var(--color-success)', dash: '' },
  DialFailure: { color: 'var(--color-danger)', dash: '6,3' },
  ResetOrTimeout: { color: 'var(--color-warning)', dash: '2,3' },
  // Not --color-accent: it is green like the success token, so Rejected would read as Clean.
  Rejected: { color: 'var(--color-chart-4)', dash: '8,3,2,3' },
  Drained: { color: 'var(--color-info)', dash: '12,4' },
};

/**
 * `GET /analytics/series` for the toolbar's window and filters plus `overrides`, or nothing when `overrides` is
 * null (the chart does not apply to the filters). Latency kinds go through latencyQuery, which keeps only the
 * filters a setup kind has.
 */
export function useSeries(overrides) {
  const { params } = useAnalytics();
  const request = overrides
    ? overrides.metric === 'latency'
      ? latencyQuery(params, overrides.latency, overrides)
      : analyticsQuery(params, overrides)
    : null;
  return useAnalyticsData((client) => client.getAnalyticsSeries(request), ['series', request], { enabled: Boolean(request) });
}

/** `GET /analytics/gauges` for the toolbar's window and the filters the gauges route takes. */
export function useGauges(metrics, overrides = {}) {
  const { params } = useAnalytics();
  const request = gaugeQuery(params, { metric: metrics.join(','), ...overrides });
  return useAnalyticsData((client) => client.getAnalyticsGauges(request), ['gauges', request]);
}

/** `GET /analytics/live`, reloaded with the page's refresh. */
export function useLive() {
  return useAnalyticsData((client) => client.getAnalyticsLive(), ['live']);
}

/** The protocol filter narrowed to TCP, or null when the chosen protocols are all HTTP (TCP charts do not apply). */
export function useTcpProtocols() {
  const { params } = useAnalytics();
  return scopedProtocols(params, TCP_PROTOCOLS);
}

/** Bucket start times (ms) of a series or gauge response, and the index of the open bucket. */
export function responseTimes(response) {
  const points = response?.series?.[0]?.points ?? [];
  return {
    times: points.map((point) => new Date(point.bucketStartUtc).getTime()),
    openIndex: points.findIndex((point) => point.open),
  };
}

/** The bucket width of a response in milliseconds (falls back to the toolbar's window). */
export function stepOf(response, window) {
  return (response?.bucketSeconds ? response.bucketSeconds * 1000 : null) ?? window.stepMs;
}

/** Whether a series response counted nothing at all. */
export function noRecords(response) {
  return !response?.series?.length || response.series.every((item) => item.points.every((point) => !point.count));
}

/** Whether a latency series response has no samples. */
export function noSamples(response) {
  return !response?.series?.length || response.series.every((item) => item.points.every((point) => !point.latency?.count));
}

/** Whether a gauge response holds no readings at all (every point a gap). */
export function noReadings(response) {
  return !response?.series?.length || response.series.every((item) => item.points.every((point) => !point.sampleCount));
}

/** The series of one gauge in a gauge response. */
export function gaugeSeriesOf(response, gauge) {
  return (response?.series ?? []).filter((item) => item.gauge === gauge);
}

/**
 * Per bucket, a gauge field merged over several series (groups): summed for `sum`, the highest for `max`. A bucket
 * where no series has a reading is a gap (null).
 */
export function mergeGauge(seriesList, count, field) {
  return Array.from({ length: count }, (_, index) => {
    const values = seriesList.map((item) => gaugeValue(item.points[index], field)).filter((value) => value !== null);
    if (!values.length) return null;
    return field === 'max' ? Math.max(...values) : values.reduce((total, value) => total + value, 0);
  });
}

/**
 * The data table behind a time chart: one row per bucket, one column per series, formatted for the screen and
 * raw for the CSV download. A missing value reads "no data".
 */
export function timeTable(times, series, format, t, fmt) {
  const cell = (value, item) => (value === null || value === undefined ? t('analytics.chart.gap') : (item.format ?? format)(value));
  return {
    columns: [
      {
        key: 'time',
        label: t('analytics.conn.bucket'),
        render: (row) => fmt.dateTime(row.time),
        csv: (row) => new Date(row.time).toISOString(),
      },
      ...series.map((item) => ({
        key: item.key,
        label: item.label,
        render: (row) => cell(row.values[item.key], item),
        csv: (row) => row.values[item.key] ?? '',
      })),
    ],
    rows: times.map((time, index) => ({
      id: time,
      time,
      values: Object.fromEntries(series.map((item) => [item.key, item.values[index] ?? null])),
    })),
    rowKey: (row) => row.id,
  };
}

/** The sum of a list of values, skipping nulls; null when every value is null. */
export function sumOf(values) {
  const present = values.filter((value) => value !== null && value !== undefined);
  return present.length ? present.reduce((total, value) => total + value, 0) : null;
}

/**
 * Click-through and drag for a time chart. `selection(index)` adds filters for a bucket (TCP charts pass the TCP
 * protocols so the link opens TCP Sessions, plus an outcome or close reason). Returns { onSelect, onWindow,
 * hrefFor } where `hrefFor` is the link for the whole window.
 */
export function useBucketLinks(times, stepMs, selection = () => ({})) {
  const navigate = useNavigate();
  const { historyLinkFor, setWindow } = useAnalytics();
  const onSelect = useCallback(
    (index) => {
      const start = times[index];
      if (start === undefined) return;
      const href = historyLinkFor({ ...selection(index), fromMs: start, toMs: start + stepMs });
      if (href) navigate(href);
    },
    [times, stepMs, selection, historyLinkFor, navigate]
  );
  const onWindow = useCallback(
    (from, to) => {
      if (times[from] === undefined || times[to] === undefined) return;
      setWindow(times[from], times[to] + stepMs);
    },
    [times, stepMs, setWindow]
  );
  return { onSelect, onWindow, hrefFor: (extra = {}) => historyLinkFor({ ...selection(-1), ...extra }) };
}

/** Selection that sends a TCP chart's click-through to TCP Sessions (the protocols scoped to TCP). */
export function tcpSelection(protocols) {
  return protocols ? { protocol: protocols } : {};
}

/**
 * Selection for an all-listener chart: TCP Sessions when the listener filter names TCP listeners only (by the
 * catalog's listener types) or the protocol filter is TCP only, Request History otherwise.
 */
export function listenerSelection(params, catalog) {
  const chosen = String(params.listener || '')
    .split(',')
    .filter(Boolean);
  if (!chosen.length) return {};
  const types = Object.fromEntries((catalog?.listeners ?? []).map((entry) => [String(entry.value).toLowerCase(), entry.type]));
  return chosen.every((id) => types[id.toLowerCase()] === 'Tcp') ? { protocol: TCP_PROTOCOLS.join(',') } : {};
}
