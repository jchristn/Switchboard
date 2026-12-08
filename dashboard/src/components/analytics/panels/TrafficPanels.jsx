// The Traffic view's charts, the Analytics landing page (V7_ANALYTICS_PLAN.md "All listeners"): AN-01 requests by
// listener, a stacked area with one band per HTTP listener (requests) and one per TCP listener (connections), with
// the window's total and its busiest bucket; then four at-a-glance cards, each a compact form of a detail view's
// chart with a "More on <view>" link that keeps the range and filters: status over time (Errors), latency
// percentiles (Latency), top HTTP and TCP endpoints (Hotspots), and traffic by origin (Origins). The cards have no
// controls of their own and send the same requests as the KPI row and the detail views, so identical GETs in
// flight are shared (ApiClient). Every card is full width, like every chart on the Analytics page. Modeled on
// PepperX `views/analytics/ThroughputPanel.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import {
  HTTP_PROTOCOLS,
  SERIES_COLORS,
  STATUS_STYLE,
  TCP_PROTOCOLS,
  analyticsQuery,
  scopedProtocols,
  styleForSeries,
  viewLink,
} from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import {
  SegmentBars,
  TimeSeriesFrame,
  groupSeries,
  noRecords,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useWindowText,
} from './chartPanelKit';
import { PERCENTILE_LINES, percentileRequest } from './LatencyPanels';
import { endpointRows } from './HotspotsPanels';
import { ORIGIN_STATES, STATE_STYLE, loadRows } from './originsData';
import { useBreakdown, useOriginHealth } from './surfaceHooks';

/** The AN-01 request: requests and connections per bucket, one group per listener. */
export function listenerRequest(params) {
  return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', groupBy: 'listener', top: 8 })];
}

/** AN-01 Requests by listener. */
export function RequestsByListener() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const result = useAnalyticsRequest(listenerRequest(params));
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = groupSeries(data, (point) => point.count, labelOf);
  const totals = data?.totals;
  const title = t('analytics.http.byListener.title');
  const summary = sentence(title, windowText, [
    totals ? t('analytics.http.summary.total', { value: f.count(totals.count) }) : null,
    totals?.peakBucketStartUtc
      ? t('analytics.http.summary.busiest', { time: fmt.dateTime(totals.peakBucketStartUtc), value: f.rate(totals.peakRequestsPerSecond) })
      : null,
    t('analytics.http.summary.groups', { groups: data?.groupCount ?? series.length, count: data?.groupCount ?? series.length }),
  ]);
  return (
    <TimeSeriesFrame
      id="an-01"
      title={title}
      help={t('analytics.http.byListener.help', { minutes: data?.bucketMinutes ?? timeWindow.bucketMinutes })}
      kind="area"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={summary}
      exportName="requests-by-listener"
    />
  );
}

/** The height of the overview cards' time charts (the detail views draw theirs at 280). */
const CARD_HEIGHT = 220;

/** Ranked rows the endpoint and origin cards show. */
export const TOP_ROWS = 8;

/** The "More on <view>" footer link of a card: the detail view with the toolbar's range and filters. */
function useMoreLink(view) {
  const { t } = useTranslation();
  const { params } = useAnalytics();
  const name = t(`analytics.views.${view}.title`);
  return { href: viewLink(view, params), label: t('analytics.traffic.more', { view: name }), tip: t('analytics.traffic.moreTip', { view: name }) };
}

/**
 * The status request: HTTP requests per bucket with their success, client error, and server error counts. The
 * KPI row's HTTP series (kpis.js `requestsHttp`) is the same request, so the two share one GET.
 */
export function statusRequest(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  return protocol ? ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', protocol })] : null;
}

const STATUS_PARTS = [
  { key: 'Success', field: 'successCount' },
  { key: 'ClientError', field: 'clientErrorCount' },
  { key: 'ServerError', field: 'serverErrorCount' },
];

/** Status over time: successful requests, client errors, and server errors per bucket, as stacked counts. */
export function StatusOverTimeCard() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const more = useMoreLink('errors');
  const request = statusRequest(params);
  const result = useAnalyticsRequest(request);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const points = data?.series?.[0]?.points ?? [];
  const series = STATUS_PARTS.map(({ key, field }) => ({
    key,
    label: t(`analytics.statusClasses.${key}`),
    ...STATUS_STYLE[key],
    values: points.map((point) => point[field] ?? 0),
  }));
  const totals = data?.totals;
  const title = t('analytics.traffic.status.title');
  const summary = sentence(title, windowText, [
    totals ? t('analytics.http.summary.total', { value: f.count(totals.count) }) : null,
    totals ? t('analytics.traffic.status.successes', { value: f.count(totals.successCount), count: totals.successCount }) : null,
    totals
      ? t('analytics.http.summary.errors', {
          client: t('analytics.http.summary.clientErrors', { value: f.count(totals.clientErrorCount), count: totals.clientErrorCount }),
          server: t('analytics.http.summary.serverErrors', { value: f.count(totals.serverErrorCount), count: totals.serverErrorCount }),
        })
      : null,
  ]);
  return (
    <TimeSeriesFrame
      id="an-traffic-status"
      title={title}
      help={t('analytics.traffic.status.help', { minutes: data?.bucketMinutes ?? timeWindow.bucketMinutes })}
      kind="bar"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={summary}
      notApplicable={!request}
      notApplicableMessage={t('analytics.http.httpOnly')}
      emptyMessage={t('analytics.traffic.status.none')}
      exportName="traffic-status"
      more={more}
      height={CARD_HEIGHT}
    />
  );
}

/** The percentile lines the latency card draws (the request asks for all of the Latency view's, so it is shared). */
export const CARD_PERCENTILES = ['p50', 'p95', 'p99'];

/** Latency over time: total request time at p50, p95, and p99, HTTP only. */
export function LatencyOverTimeCard() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const more = useMoreLink('latency');
  // The Latency view's default chart request (AN-08, every percentile line, unsplit), so the two are one query.
  const request = percentileRequest(params, 'total');
  const result = useAnalyticsRequest(request);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const points = data?.series?.[0]?.points ?? [];
  const series = CARD_PERCENTILES.map((pct) => ({
    key: pct,
    label: t(`analytics.percentiles.${pct}`),
    // The Latency view's color and dash for each percentile.
    ...styleForSeries(pct, PERCENTILE_LINES.indexOf(pct)),
    values: points.map((point) => point.latency?.[pct] ?? null),
  }));
  const latency = data?.totals?.latency;
  const title = t('analytics.traffic.latency.title');
  const summary = sentence(title, windowText, [
    CARD_PERCENTILES.map((pct) => `${t(`analytics.percentiles.${pct}`)} ${f.latency(latency?.[pct])}`).join(', '),
    latency ? t('analytics.http.summary.samples', { value: f.count(latency.count), count: latency.count }) : null,
  ]);
  return (
    <TimeSeriesFrame
      id="an-traffic-latency"
      title={title}
      help={t('analytics.traffic.latency.help', { minutes: data?.bucketMinutes ?? timeWindow.bucketMinutes })}
      kind="line"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.latency}
      summary={summary}
      notApplicable={!request}
      notApplicableMessage={t('analytics.http.httpOnly')}
      exportName="traffic-latency"
      more={more}
      height={CARD_HEIGHT}
    />
  );
}

/**
 * One frame state for an HTTP and a TCP request: loading until every applicable answer is in, the first error,
 * and the combined `partial` flag. A request the protocol filter rules out is left out.
 */
export function combinedState(parts, catalog, isEmpty) {
  const live = parts.filter((part) => !part.notApplicable);
  const loaded = live.length > 0 && live.every((part) => part.data);
  return frameState(
    {
      data: loaded ? { partial: live.some((part) => part.data.partial) } : null,
      loading: live.some((part) => part.loading),
      error: live.map((part) => part.error).find(Boolean) ?? null,
      reload: () => live.forEach((part) => part.reload()),
    },
    catalog,
    isEmpty
  );
}

/** HTTP rows and TCP rows ranked together by count, busiest first, at most TOP_ROWS. */
export function rankRows(http, tcp, limit = TOP_ROWS) {
  return [...http.map((row) => ({ ...row, tcp: false })), ...tcp.map((row) => ({ ...row, tcp: true }))]
    .filter((row) => row.named && row.count > 0)
    .sort((a, b) => b.count - a.count)
    .slice(0, limit);
}

/** The note for a card when the protocol filter leaves one protocol's traffic out. */
function hiddenNote(t, http, tcp) {
  if (http.notApplicable) return t('analytics.traffic.httpHidden');
  if (tcp.notApplicable) return t('analytics.traffic.tcpHidden');
  return null;
}

const PROTOCOL_SEGMENTS = [
  { key: 'http', color: SERIES_COLORS[0] },
  { key: 'tcp', color: SERIES_COLORS[1] },
];

/** A name with its protocol tag ("HTTP", "TCP"), so the protocol never rests on the bar's color alone. */
function TaggedName({ name, tcp }) {
  const { t } = useTranslation();
  return (
    <>
      <span className="sb-an-proto-tag">{t(tcp ? 'analytics.listenerTypes.Tcp' : 'analytics.listenerTypes.Http')}</span>
      {name}
    </>
  );
}

/** Top endpoints: HTTP endpoints by requests and TCP endpoints by connections in one ranked list. */
export function TopEndpointsCard() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const more = useMoreLink('hotspots');
  // The Hotspots view's default requests (AN-10, busiest first), so the two share their GETs.
  const http = useBreakdown({ groupBy: 'endpoint', orderBy: 'count', latency: 'total', top: 20 }, { protocols: HTTP_PROTOCOLS });
  const tcp = useBreakdown({ groupBy: 'tcpEndpoint', orderBy: 'count', latency: 'total', top: 20 }, { protocols: TCP_PROTOCOLS });
  const rows = rankRows(endpointRows(http.data), endpointRows(tcp.data));
  const countText = (row) => t(row.tcp ? 'analytics.traffic.connections' : 'analytics.traffic.requests', { value: f.count(row.count), count: row.count });
  const segments = PROTOCOL_SEGMENTS.map((segment) => ({ ...segment, label: t(segment.key === 'tcp' ? 'analytics.listenerTypes.Tcp' : 'analytics.listenerTypes.Http') }));
  const title = t('analytics.traffic.top.title');
  const summary = rows.length
    ? sentence(title, windowText, [t('analytics.traffic.top.summary', { count: rows.length, name: rows[0].endpoint, value: countText(rows[0]) })])
    : '';
  const bars = rows.map((row) => ({
    key: `${row.tcp ? 'tcp' : 'http'}:${row.key}`,
    label: <TaggedName name={row.endpoint} tcp={row.tcp} />,
    href: historyLinkFor
      ? historyLinkFor(row.tcp ? { tcpEndpoint: row.endpoint, protocol: TCP_PROTOCOLS.join(',') } : { endpoint: row.endpoint, protocol: undefined })
      : null,
    total: row.count,
    segments: [{ key: row.tcp ? 'tcp' : 'http', value: row.count }],
  }));
  return (
    <div id="an-traffic-top" className="sb-an-slot" data-surface="traffic-top-endpoints">
      <ChartFrame
        title={title}
        help={t('analytics.traffic.top.help')}
        legend={segments.map((segment) => ({ key: segment.key, label: segment.label, color: segment.color, area: true }))}
        state={combinedState([http, tcp], catalog, () => rows.length === 0)}
        note={hiddenNote(t, http, tcp)}
        summary={summary}
        emptyMessage={t('analytics.traffic.top.none')}
        exportName="traffic-top-endpoints"
        more={more}
        table={{
          columns: [
            { key: 'endpoint', label: t('analyticsSurfaces.columns.endpoint') },
            { key: 'protocol', label: t('analytics.filters.protocol'), render: (row) => t(row.tcp ? 'analytics.listenerTypes.Tcp' : 'analytics.listenerTypes.Http') },
            { key: 'count', label: t('analyticsSurfaces.columns.count'), align: 'right', render: (row) => countText(row) },
            { key: 'errors', label: t('analyticsSurfaces.columns.errors'), align: 'right', render: (row) => f.count(row.errors) },
          ],
          rows,
          rowKey: (row) => `${row.tcp ? 'tcp' : 'http'}:${row.key}`,
        }}
      >
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={(value) => f.count(value)} linkTip={t('analytics.chart.openHistoryTip')} />
      </ChartFrame>
    </div>
  );
}

const UNKNOWN_STATE = 'unknown';

/** Traffic by origin: requests (HTTP) and connections (TCP) per origin, each bar in its origin's current state. */
export function TrafficByOriginCard() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const more = useMoreLink('origins');
  // The Origins view's load requests (AN-11) and its live origin health, so the two share their GETs.
  const http = useBreakdown({ groupBy: 'origin', top: 20 }, { protocols: HTTP_PROTOCOLS });
  const tcp = useBreakdown({ groupBy: 'origin', top: 20 }, { protocols: TCP_PROTOCOLS });
  const health = useOriginHealth();
  const byIdentifier = health.data?.byIdentifier ?? {};
  const rows = rankRows(loadRows(http.data, byIdentifier), loadRows(tcp.data, byIdentifier, {}, { tcp: true }));
  const countText = (row) => t(row.tcp ? 'analytics.traffic.connections' : 'analytics.traffic.requests', { value: f.count(row.count), count: row.count });
  const stateOf = (row) => row.state ?? UNKNOWN_STATE;
  const stateLabel = (state) => (state === UNKNOWN_STATE ? t('analytics.traffic.origins.unknown') : t(`analyticsSurfaces.states.${state}`));
  const shown = new Set(rows.map(stateOf));
  const segments = [...ORIGIN_STATES, UNKNOWN_STATE]
    .filter((state) => shown.has(state))
    .map((state) => ({ key: state, label: stateLabel(state), color: STATE_STYLE[state]?.color ?? 'var(--color-text-subtle)' }));
  const title = t('analytics.traffic.origins.title');
  const summary = rows.length
    ? sentence(title, windowText, [t('analytics.traffic.origins.summary', { count: rows.length, name: rows[0].origin, value: countText(rows[0]) })])
    : '';
  const bars = rows.map((row) => ({
    key: `${row.tcp ? 'tcp' : 'http'}:${row.key}`,
    label: <TaggedName name={row.origin} tcp={row.tcp} />,
    href: historyLinkFor ? historyLinkFor({ origin: row.origin, protocol: row.tcp ? TCP_PROTOCOLS.join(',') : undefined }) : null,
    total: row.count,
    // The state in words beside the value when it is not healthy, so color never carries it alone.
    note: row.state && row.state !== 'Healthy' ? stateLabel(row.state) : null,
    segments: [{ key: stateOf(row), value: row.count }],
  }));
  return (
    <div id="an-traffic-origins" className="sb-an-slot" data-surface="traffic-origins">
      <ChartFrame
        title={title}
        help={t('analytics.traffic.origins.help')}
        legend={segments.map((segment) => ({ key: segment.key, label: segment.label, color: segment.color, area: true }))}
        state={combinedState([http, tcp], catalog, () => rows.length === 0)}
        note={hiddenNote(t, http, tcp)}
        summary={summary}
        emptyMessage={t('analytics.traffic.origins.none')}
        exportName="traffic-origins"
        more={more}
        table={{
          columns: [
            { key: 'origin', label: t('analyticsSurfaces.columns.origin') },
            { key: 'protocol', label: t('analytics.filters.protocol'), render: (row) => t(row.tcp ? 'analytics.listenerTypes.Tcp' : 'analytics.listenerTypes.Http') },
            { key: 'count', label: t('analyticsSurfaces.columns.count'), align: 'right', render: (row) => countText(row) },
            { key: 'state', label: t('analyticsSurfaces.columns.state'), render: (row) => stateLabel(stateOf(row)), csv: (row) => row.state ?? '' },
          ],
          rows,
          rowKey: (row) => `${row.tcp ? 'tcp' : 'http'}:${row.key}`,
        }}
      >
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={(value) => f.count(value)} linkTip={t('analytics.chart.openHistoryTip')} />
      </ChartFrame>
    </div>
  );
}

export default function TrafficPanels() {
  return (
    <div className="sb-an-grid">
      <RequestsByListener />
      <StatusOverTimeCard />
      <LatencyOverTimeCard />
      <TopEndpointsCard />
      <TrafficByOriginCard />
    </div>
  );
}
