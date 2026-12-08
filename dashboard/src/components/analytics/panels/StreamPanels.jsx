// Server-sent event streams on the Protocols view and gRPC status codes on the Errors view (../../../../../archive/V7_ANALYTICS_PLAN.md
// AN-51, AN-50). SSE: streams open (the `SseStreamsOpen` gauge, average and peak per bucket), streams ended (the
// `Sse` records, one when a stream closes), events relayed (the `SseEventsRelayed` counter, counted on the
// blank-line event terminators the gateway relays), and how long streams stay open (DurationPanel narrowed to
// `Sse`). gRPC: calls per `grpc-status` value from `breakdown?groupBy=grpcStatus`, which is kept apart from the
// HTTP status (a failed call is usually HTTP 200). Modeled on WebSocketPanels.jsx (AN-24).

import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { OTHER_GROUP, counterQuery, scopedProtocols } from '../../../utils/analytics';
import { gaugeSeriesOf, mergeGauge, noReadings, responseTimes, stepOf, timeTable, useBucketLinks, useGauges, useSeries } from './connectionKit';
import { SegmentBars, sentence, useAnalyticsRequest, useIgnoredFilterNote, useWindowText } from './chartPanelKit';
import { DurationPanel } from './SessionDurationPanel';
import { useBreakdown } from './surfaceHooks';
import './LivePanels.css';

export const SSE = ['Sse'];
export const GRPC = ['Grpc'];

/** gRPC status values in code order (`OK` is 0); anything else sorts after them. */
export const GRPC_STATUSES = [
  'OK',
  'CANCELLED',
  'UNKNOWN',
  'INVALID_ARGUMENT',
  'DEADLINE_EXCEEDED',
  'NOT_FOUND',
  'ALREADY_EXISTS',
  'PERMISSION_DENIED',
  'RESOURCE_EXHAUSTED',
  'FAILED_PRECONDITION',
  'ABORTED',
  'OUT_OF_RANGE',
  'UNIMPLEMENTED',
  'INTERNAL',
  'UNAVAILABLE',
  'DATA_LOSS',
  'UNAUTHENTICATED',
];

/** SSE stream lines: open (average and peak per bucket of the gauge) and streams ended (records per bucket). */
export function streamLines(gauges, ended, t) {
  const count = gauges?.series?.[0]?.points?.length ?? ended?.series?.[0]?.points?.length ?? 0;
  const open = gaugeSeriesOf(gauges, 'SseStreamsOpen');
  const endedPoints = ended?.series?.[0]?.points ?? [];
  return [
    { key: 'open', label: t('analyticsBreakdowns.sse.open'), color: 'var(--color-chart-1)', dash: '', values: mergeGauge(open, count, 'average') },
    { key: 'peak', label: t('analyticsBreakdowns.sse.peak'), color: 'var(--color-chart-1)', dash: '2,3', width: 1.25, values: mergeGauge(open, count, 'max') },
    { key: 'ended', label: t('analyticsBreakdowns.sse.ended'), color: 'var(--color-chart-3)', dash: '6,3', values: endedPoints.map((point) => point.count ?? 0) },
  ];
}

/** AN-51 SSE streams: open and ended, or events relayed. */
export function SseStreamsPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window } = useAnalytics();
  const [mode, setMode] = usePanelSetting('sse.mode', ['streams', 'events'], 'streams');
  const protocols = scopedProtocols(params, SSE);
  const gauges = useGauges(['SseStreamsOpen'], { groupBy: 'endpoint', top: 20 });
  const ended = useSeries(protocols ? { metric: 'requests', protocol: protocols } : null);
  const events = useAnalyticsRequest(protocols && mode === 'events' ? ['getAnalyticsSeries', counterQuery(params, 'SseEventsRelayed')] : null);
  const response = mode === 'events' ? events.data : ended.data ?? gauges.data;
  const { times, openIndex } = responseTimes(response);
  const step = stepOf(response, window);
  const selection = useCallback(() => ({ protocol: 'Sse' }), []);
  const links = useBucketLinks(times, step, selection);
  const lines = streamLines(gauges.data, ended.data, t);
  const eventValues = (events.data?.series?.[0]?.points ?? []).map((point) => point.counterValue ?? 0);
  const series =
    mode === 'events'
      ? [{ key: 'events', label: t('analyticsBreakdowns.sse.events'), color: 'var(--color-chart-2)', dash: '', values: eventValues }]
      : lines;
  const format = mode === 'events' ? f.count : f.decimal;
  const endedTotal = ended.data?.totals?.count ?? 0;
  const peak = Math.max(0, ...lines[1].values.filter((value) => value !== null));
  const eventTotal = events.data?.totals?.counterValue ?? 0;
  const title = t('analyticsBreakdowns.sse.title');
  const windowText = useWindowText();
  const ignored = useIgnoredFilterNote(['instance', 'listener', 'endpoint']);
  const summary =
    mode === 'events'
      ? events.data
        ? sentence(title, windowText, [t('analyticsBreakdowns.sse.eventsSummary', { events: f.count(eventTotal), streams: f.count(endedTotal), average: f.decimal(endedTotal ? eventTotal / endedTotal : null) })])
        : ''
      : ended.data
        ? sentence(title, windowText, [t('analyticsBreakdowns.sse.summary', { ended: f.count(endedTotal), peak: f.exact(peak) })])
        : '';
  // Streams: empty only when no stream ended and no stream was ever sampled open (a long stream has no record yet).
  const streamsEmpty = () => !endedTotal && noReadings(gauges.data);
  const state =
    mode === 'events'
      ? frameState(events, catalog, () => eventTotal === 0)
      : frameState({ ...ended, loading: ended.loading || gauges.loading, error: ended.error ?? gauges.error }, catalog, streamsEmpty);
  const note = [mode === 'streams' ? t('analyticsBreakdowns.sse.sampledNote') : t('analyticsBreakdowns.sse.eventsNote'), mode === 'events' ? ignored : null].filter(Boolean).join(' ');

  return (
    <div id="an-51" className="sb-an-slot" data-surface="sse-streams">
      <ChartFrame
        title={title}
        help={t('analyticsBreakdowns.sse.help')}
        legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
        summary={summary}
        state={state}
        table={timeTable(times, series, format, t, fmt)}
        notApplicable={!protocols}
        notApplicableMessage={t('analyticsBreakdowns.sse.notApplicable')}
        note={note}
        emptyMessage={t('analyticsBreakdowns.sse.none')}
        exportName={`sse-${mode}`}
        historyHref={links.hrefFor()}
        actions={
          <Segmented
            size="sm"
            ariaLabel={t('analyticsBreakdowns.sse.modeLabel')}
            value={mode}
            onChange={setMode}
            options={[
              { value: 'streams', label: t('analyticsBreakdowns.sse.modeStreams'), title: t('analyticsBreakdowns.sse.modeStreamsTip') },
              { value: 'events', label: t('analyticsBreakdowns.sse.modeEvents'), title: t('analyticsBreakdowns.sse.modeEventsTip') },
            ]}
          />
        }
      >
        <MultiLineChart
          times={times}
          series={series}
          formatValue={format}
          onSelect={links.onSelect}
          onWindow={links.onWindow}
          ariaLabel={`${title}: ${t(mode === 'events' ? 'analyticsBreakdowns.sse.modeEvents' : 'analyticsBreakdowns.sse.modeStreams')}`}
          openIndex={openIndex}
          height={260}
        />
      </ChartFrame>
    </div>
  );
}

/** AN-51 stream duration. */
export function SseDurationPanel() {
  return <DurationPanel id="an-51-duration" allowed={SSE} prefix="analyticsBreakdowns.sse.duration" exportName="sse-duration" />;
}

/** Bars rows of a grpcStatus breakdown, in status code order with `(other)` last. */
export function grpcRows(breakdown) {
  const order = (value) => {
    const index = GRPC_STATUSES.indexOf(value);
    return index < 0 ? GRPC_STATUSES.length : index;
  };
  return (breakdown?.rows ?? [])
    .filter((row) => row.count > 0)
    .map((row) => ({ key: row.other ? OTHER_GROUP : row.value, other: Boolean(row.other), ok: row.value === 'OK', count: row.count, share: (row.sharePercent ?? 0) / 100 }))
    .sort((a, b) => (a.other ? 1 : b.other ? -1 : order(a.key) - order(b.key)));
}

/** AN-50 gRPC status codes. */
export function GrpcStatusPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const breakdown = useBreakdown({ groupBy: 'grpcStatus', top: 20 }, { protocols: GRPC });
  const rows = grpcRows(breakdown.data);
  const total = rows.reduce((sum, row) => sum + row.count, 0);
  const failed = rows.filter((row) => !row.ok).reduce((sum, row) => sum + row.count, 0);
  const segments = [
    { key: 'ok', label: t('analyticsBreakdowns.grpc.ok'), color: 'var(--color-success)' },
    { key: 'failed', label: t('analyticsBreakdowns.grpc.failed'), color: 'var(--color-danger)' },
  ];
  const nameOf = (row) => (row.other ? t('analytics.panel.other') : row.key);
  const bars = rows.map((row) => ({
    key: row.key,
    label: nameOf(row),
    href: null,
    total: row.count,
    note: `(${f.share(row.share)})`,
    segments: [{ key: row.ok ? 'ok' : 'failed', value: row.count }],
  }));
  const title = t('analyticsBreakdowns.grpc.title');
  const summary = total
    ? sentence(title, windowText, [
        t('analyticsBreakdowns.grpc.summary', { calls: f.count(total), failed: f.count(failed), share: f.share(total ? failed / total : null) }),
        ...rows.filter((row) => !row.ok).slice(0, 3).map((row) => `${nameOf(row)} ${f.count(row.count)}`),
      ])
    : '';
  return (
    <div id="an-50" className="sb-an-slot" data-surface="grpc-status">
      <ChartFrame
        title={title}
        help={t('analyticsBreakdowns.grpc.help')}
        legend={segments.map((segment) => ({ ...segment, area: true }))}
        summary={summary}
        state={frameState(breakdown, catalog, () => total === 0)}
        notApplicable={breakdown.notApplicable}
        notApplicableMessage={t('analyticsBreakdowns.grpc.notApplicable')}
        emptyMessage={t('analyticsBreakdowns.grpc.none')}
        exportName="grpc-status"
        historyHref={historyLinkFor ? historyLinkFor({}) : null}
        table={{
          columns: [
            { key: 'label', label: t('analyticsBreakdowns.grpc.status') },
            { key: 'count', label: t('analyticsBreakdowns.grpc.calls'), align: 'right', render: (row) => f.exact(row.count), csv: (row) => row.count },
            { key: 'share', label: t('analyticsSurfaces.columns.share'), align: 'right', render: (row) => f.share(row.share), csv: (row) => row.share },
          ],
          rows: rows.map((row) => ({ ...row, label: nameOf(row) })),
          rowKey: (row) => row.key,
        }}
      >
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={f.count} linkTip={t('analytics.counters.linkTip')} />
      </ChartFrame>
    </div>
  );
}

/** The wave C Protocols panels, after AN-24: server-sent event streams, then their duration. */
export default function StreamPanels() {
  return (
    <div className="sb-an-grid">
      <SseStreamsPanel />
      <SseDurationPanel />
    </div>
  );
}
