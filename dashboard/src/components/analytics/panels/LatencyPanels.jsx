// The Latency view's charts (V7_ANALYTICS_PLAN.md "HTTP listeners"; AD10): AN-08 total time percentiles,
// AN-64 time to first byte (its percentiles, and the toolbar's percentile split into time waiting on the origin
// and time in Switchboard), and AN-65 connection setup on both sides (client TLS and first request per
// listener; origin pool wait, DNS, connect, and TLS per origin; new against reused origin connections). Every
// latency chart shows p50, p95, p99, p99.9, and average, or one line per group at the toolbar's percentile.
// The TCP dial time (`tcpOriginConnect`) is on the TCP view. Modeled on PepperX `views/analytics/LatencyPanel.jsx`.


import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, SETUP_FILTERS, counterQuery, latencyQuery, scopedProtocols, styleForSeries } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting, usePanelToggle } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import { useAnalyticsRequests } from '../KpiRow';
import {
  ChartCheck,
  ChartSelect,
  TimeSeriesFrame,
  groupSeries,
  noRecords,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useIgnoredFilterNote,
  useWindowText,
} from './chartPanelKit';

/** The percentile lines of an unsplit latency chart (AD10), and the maximum on request. */
export const PERCENTILE_LINES = ['p50', 'p95', 'p99', 'p999', 'avg'];

/** Dimensions a request latency chart can split by. */
export const LATENCY_SPLITS = ['none', 'listener', 'protocol', 'endpoint', 'origin', 'instance'];

/**
 * A request latency series (`total` or `ttfb`) on HTTP protocols: every percentile line, or one group per value
 * of `split` at the toolbar's percentile. Null when the protocol filter names only TCP protocols.
 */
export function percentileRequest(params, kind, split = 'none', withMax = false) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return null;
  const overrides =
    split === 'none'
      ? { protocol, percentiles: [...PERCENTILE_LINES, ...(withMax ? ['max'] : [])].join(',') }
      : { protocol, groupBy: split, top: 8, percentiles: params.pct };
  return ['getAnalyticsSeries', latencyQuery(params, kind, overrides)];
}

const latencyOf = (point, pct) => {
  const value = point?.latency?.[pct];
  return value === undefined ? null : value;
};

/**
 * Several requests loaded together (KpiRow's loader, so one failing request never hides the others), as one
 * frame state: loading until the answers are in, the first error, and the combined `partial` flag. `results`
 * holds each answer by id as { data, error }.
 */
export function useCombined(requests) {
  const combined = useAnalyticsRequests(requests);
  const answers = combined.data;
  const ids = Object.keys(requests).filter((key) => requests[key]);
  const results = Object.fromEntries(
    Object.keys(requests).map((key) => [key, { data: answers?.[key]?.data ?? null, error: answers?.[key]?.error ?? null }])
  );
  const error = ids.map((key) => results[key].error).find(Boolean) ?? combined.error ?? null;
  return {
    results,
    result: {
      data: answers && ids.length && !error ? { partial: ids.some((key) => results[key].data?.partial) } : null,
      loading: combined.loading,
      error,
      reload: combined.reload,
    },
  };
}

/** A request latency chart with every percentile, or split by a dimension at the toolbar's percentile. */
function PercentileChart({ id, kind, title, help, exportName, extraActions = null }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const [split, setSplit] = usePanelSetting(`${id}.split`, LATENCY_SPLITS, 'none');
  const [withMax, setWithMax] = usePanelToggle(`${id}.max`, false);
  const request = percentileRequest(params, kind, split, withMax);
  const result = useAnalyticsRequest(request);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const pctLabel = (pct) => t(`analytics.percentiles.${pct}`);

  let series;
  if (split === 'none') {
    const points = data?.series?.[0]?.points ?? [];
    series = [...PERCENTILE_LINES, ...(withMax ? ['max'] : [])].map((pct, index) => ({
      key: pct,
      label: pctLabel(pct),
      ...styleForSeries(pct, index),
      values: points.map((point) => latencyOf(point, pct)),
    }));
  } else {
    series = groupSeries(data, (point) => latencyOf(point, params.pct), labelOf);
  }

  const summaryLatency = data?.totals?.latency;
  const summary = sentence(title, windowText, [
    split === 'none'
      ? PERCENTILE_LINES.map((pct) => `${pctLabel(pct)} ${f.latency(summaryLatency?.[pct])}`).join(', ')
      : t('analytics.http.latency.splitSummary', { pct: pctLabel(params.pct), value: f.latency(summaryLatency?.[params.pct]), groups: data?.groupCount ?? series.length, count: data?.groupCount ?? series.length }),
    summaryLatency ? t('analytics.http.summary.samples', { value: f.count(summaryLatency.count), count: summaryLatency.count }) : null,
  ]);

  const actions = (
    <>
      {extraActions}
      <ChartSelect
        label={t('analytics.http.splitBy')}
        tip={t('analytics.http.latency.splitTip', { pct: pctLabel(params.pct) })}
        value={split}
        onChange={setSplit}
        options={LATENCY_SPLITS.map((value) => ({ value, label: value === 'none' ? t('analytics.http.latency.allPercentiles') : t(`analytics.filters.${value}`) }))}
      />
      {split === 'none' ? (
        <ChartCheck label={t('analytics.http.latency.showMax')} tip={t('analytics.http.latency.showMaxTip')} checked={withMax} onChange={setWithMax} />
      ) : null}
    </>
  );

  return (
    <TimeSeriesFrame
      id={id}
      title={title}
      help={help}
      kind="line"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.latency}
      summary={summary}
      actions={actions}
      notApplicable={!request}
      notApplicableMessage={t('analytics.http.httpOnly')}
      exportName={exportName}
    />
  );
}

/** AN-08 Latency percentiles (total time), with time to first byte and connection setup one click away. */
export function TotalLatency() {
  const { t } = useTranslation();
  return (
    <PercentileChart
      id="an-08"
      kind="total"
      title={t('analytics.http.latency.totalTitle')}
      help={t('analytics.http.latency.totalHelp')}
      exportName="latency-total"
      extraActions={
        <span className="sb-an-jump">
          <Link className="sb-an-link" to={{ hash: '#an-64' }} title={t('analytics.http.latency.jumpTtfbTip')}>
            {t('analytics.http.latency.jumpTtfb')}
          </Link>
          <Link className="sb-an-link" to={{ hash: '#an-65' }} title={t('analytics.http.latency.jumpSetupTip')}>
            {t('analytics.http.latency.jumpSetup')}
          </Link>
        </span>
      }
    />
  );
}

/** AN-64 Time to first byte percentiles. */
export function FirstByteLatency() {
  const { t } = useTranslation();
  return (
    <PercentileChart id="an-64" kind="ttfb" title={t('analytics.http.latency.ttfbTitle')} help={t('analytics.http.latency.ttfbHelp')} exportName="latency-ttfb" />
  );
}

/** The AN-64 split: time to first byte, origin wait, and time in Switchboard, each at the toolbar's percentile. */
export function firstByteSplitRequests(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return { ttfb: null, origin: null, overhead: null };
  const overrides = { protocol, percentiles: params.pct };
  return {
    ttfb: ['getAnalyticsSeries', latencyQuery(params, 'ttfb', overrides)],
    origin: ['getAnalyticsSeries', latencyQuery(params, 'origin', overrides)],
    overhead: ['getAnalyticsSeries', latencyQuery(params, 'overhead', overrides)],
  };
}

const SPLIT_PARTS = [
  { id: 'ttfb', label: 'analytics.http.latency.partTtfb' },
  { id: 'origin', label: 'analytics.http.latency.partOrigin' },
  { id: 'overhead', label: 'analytics.http.latency.partSwitchboard' },
];

/** AN-64 Where the time to first byte goes: waiting on the origin against time in Switchboard. */
export function FirstByteSplit() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const requests = firstByteSplitRequests(params);
  const { results, result } = useCombined(requests);
  const { times, openIndex, stepMs } = seriesTimes(results.ttfb.data, timeWindow.stepMs);
  const pctLabel = t(`analytics.percentiles.${params.pct}`);
  const series = SPLIT_PARTS.map((part, index) => ({
    key: part.id,
    label: t(part.label),
    ...styleForSeries(part.id, index),
    values: (results[part.id].data?.series?.[0]?.points ?? []).map((point) => latencyOf(point, params.pct)),
  }));
  const title = t('analytics.http.latency.splitTitle', { pct: pctLabel });
  const summary = sentence(
    title,
    windowText,
    SPLIT_PARTS.map((part) => `${t(part.label)} ${f.latency(results[part.id].data?.totals?.latency?.[params.pct])}`)
  );
  return (
    <TimeSeriesFrame
      id="an-64-split"
      title={title}
      help={t('analytics.http.latency.splitHelp')}
      kind="line"
      state={frameState(result, catalog, () => noRecords(results.ttfb.data))}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.latency}
      summary={summary}
      notApplicable={!requests.ttfb}
      notApplicableMessage={t('analytics.http.httpOnly')}
      exportName="latency-ttfb-split"
    />
  );
}

/** Client-side setup kinds (per listener) and origin-side setup kinds (per origin). */
export const CLIENT_SETUP = ['clientTls', 'clientFirstRequest'];
export const ORIGIN_SETUP = ['originPoolWait', 'originDns', 'originConnect', 'originTls'];

/** Origin setup kinds that leave HTTP/3 origin connections out (`SetupMeasured: false`). */
export const CALLBACK_SETUP = ['originDns', 'originConnect', 'originTls'];

/** Setup kind requests at the toolbar's percentile; each keeps only the filters on its dimensions. */
export function setupRequests(params, kinds) {
  return Object.fromEntries(kinds.map((kind) => [kind, ['getAnalyticsSeries', latencyQuery(params, kind, { percentiles: params.pct })]]));
}

/** Whether any answer says HTTP/3 origin connections were left out of a setup kind. */
export function setupGaps(results, kinds) {
  return kinds.filter((kind) => (results[kind]?.data?.series ?? []).some((entry) => entry.setupMeasured === false));
}

function SetupChart({ id, kinds, title, help, exportName, applies }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const { results, result } = useCombined(setupRequests(params, kinds));
  const first = kinds.map((kind) => results[kind].data).find(Boolean);
  const { times, openIndex, stepMs } = seriesTimes(first, timeWindow.stepMs);
  const series = kinds.map((kind, index) => ({
    key: kind,
    label: t(`analytics.http.setup.kinds.${kind}`),
    ...styleForSeries(kind, index),
    values: (results[kind].data?.series?.[0]?.points ?? []).map((point) => latencyOf(point, params.pct)),
  }));
  const ignored = useIgnoredFilterNote(applies);
  const gaps = setupGaps(results, kinds);
  const gapNote = gaps.length
    ? t('analytics.http.setup.notMeasured', { kinds: gaps.map((kind) => t(`analytics.http.setup.kinds.${kind}`)).join(', ') })
    : null;
  const note = [gapNote, ignored].filter(Boolean).join(' ') || null;
  const summary = sentence(
    title,
    windowText,
    kinds.map((kind) => {
      const latency = results[kind].data?.totals?.latency;
      return t('analytics.http.setup.kindSummary', {
        name: t(`analytics.http.setup.kinds.${kind}`),
        value: f.latency(latency?.[params.pct]),
        samples: f.count(latency?.count ?? 0),
        count: latency?.count ?? 0,
      });
    })
  );
  return (
    <TimeSeriesFrame
      id={id}
      title={title}
      help={help}
      kind="line"
      state={frameState(result, catalog, () => kinds.every((kind) => noRecords(results[kind].data)))}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.latency}
      summary={summary}
      note={note}
      emptyMessage={t('analytics.http.setup.none')}
      exportName={exportName}
    />
  );
}

/** The new and reused origin connection counters (AN-65). */
export function reuseRequests(params) {
  return {
    created: ['getAnalyticsSeries', counterQuery(params, 'OriginConnectionsNew')],
    reused: ['getAnalyticsSeries', counterQuery(params, 'OriginConnectionsReused')],
  };
}

function OriginReuse() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const { results, result } = useCombined(reuseRequests(params));
  const { times, openIndex, stepMs } = seriesTimes(results.created.data, timeWindow.stepMs);
  const parts = [
    { id: 'created', label: t('analytics.http.setup.newConnections') },
    { id: 'reused', label: t('analytics.http.setup.reusedConnections') },
  ];
  const series = parts.map((part, index) => ({
    key: part.id,
    label: part.label,
    ...styleForSeries(part.id, index),
    values: (results[part.id].data?.series?.[0]?.points ?? []).map((point) => point.counterValue ?? 0),
  }));
  const created = results.created.data?.totals?.counterValue ?? 0;
  const reused = results.reused.data?.totals?.counterValue ?? 0;
  const title = t('analytics.http.setup.reuseTitle');
  const summary = sentence(title, windowText, [
    t('analytics.http.setup.reuseSummary', { created: f.count(created), reused: f.count(reused), share: f.share(created + reused ? created / (created + reused) : null) }),
  ]);
  const note = useIgnoredFilterNote(['instance', 'origin']);
  return (
    <TimeSeriesFrame
      id="an-65-reuse"
      title={title}
      help={t('analytics.http.setup.reuseHelp')}
      kind="bar"
      state={frameState(result, catalog, () => created + reused === 0)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={summary}
      note={note}
      exportName="origin-connection-reuse"
    />
  );
}

/**
 * AN-65 client side: the client TLS handshake and accept to first request are not measured in v7.0 (AD19: the web
 * server gives no accept or handshake timestamps), so the chart says so plainly instead of showing an empty chart.
 */
export function ClientSetupNotMeasured() {
  const { t } = useTranslation();
  return (
    <div id="an-65-client" className="sb-an-slot" data-surface="setup-client">
      <ChartFrame title={t('analytics.http.setup.clientTitle')} exportName="setup-client" share={false}>
        <p className="sb-an-notice" role="note" data-testid="client-setup-not-measured">
          {t('analytics.http.setup.clientNotMeasured')}
        </p>
      </ChartFrame>
    </div>
  );
}

/** AN-65 Connection setup time (the HTTP side; the TCP dial is on the TCP view). */
export function ConnectionSetup() {
  const { t } = useTranslation();
  return (
    <section id="an-65" className="sb-an-group" aria-labelledby="an-65-title">
      <h3 className="sb-an-group__title" id="an-65-title" title={t('analytics.http.setup.help')}>
        {t('analytics.http.setup.title')}
      </h3>
      {/* The client side is not measured in v7.0: a short full-width card, rather than a near-empty card paired with
          the much taller origin chart. The measured origin side follows as a pair. */}
      <ClientSetupNotMeasured />
      <div className="sb-an-grid sb-an-grid--two">
        <SetupChart
          id="an-65-origin"
          kinds={ORIGIN_SETUP}
          title={t('analytics.http.setup.originTitle')}
          help={t('analytics.http.setup.originHelp')}
          applies={SETUP_FILTERS.originDns}
          exportName="setup-origin"
        />
        <OriginReuse />
      </div>
    </section>
  );
}

export default function LatencyPanels() {
  return (
    <div className="sb-an-grid">
      <TotalLatency />
      <FirstByteLatency />
      <FirstByteSplit />
      <ConnectionSetup />
    </div>
  );
}
