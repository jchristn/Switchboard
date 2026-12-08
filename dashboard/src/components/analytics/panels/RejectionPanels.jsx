// The Errors view's wave B charts (V7_ANALYTICS_PLAN.md "HTTP listeners"): AN-23 gateway rejections, the
// requests Switchboard refused before reaching an origin (no route, blocked, CORS, IP filter, maintenance,
// authentication, rate limit, too large) by reason or by listener, with the CORS preflights it answered; and
// AN-28 timeouts by kind (connect, first byte, idle, and the endpoint's overall TimeoutMs) over time and per
// endpoint or origin. Rejections are the rollups' response source; timeouts are named counters.


import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { HTTP_PROTOCOLS, OTHER_GROUP, analyticsQuery, counterQuery, scopedProtocols, styleForSeries } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import { useCombined } from './LatencyPanels';
import { ChartToggle, SegmentBars, TimeSeriesFrame, groupSeries, sentence, seriesTimes, useGroupLabel, useWindowText } from './chartPanelKit';
import { CounterBars, CounterChart, counterTotal } from './counterPanelKit';
import { useCounterLabels } from './ResiliencePanels';

/** Response sources that are a refusal before any origin was tried (ANALYTICS.md "Response source"). */
export const REJECTION_SOURCES = ['NoRoute', 'Blocked', 'Cors', 'IpFilter', 'Maintenance', 'AuthFailed', 'RateLimited', 'TooLarge'];

/** The status a rejection is answered with, as Request History's status filter (statusFilter grammar). */
export const REJECTION_STATUS = {
  NoRoute: '400',
  Blocked: '400,505',
  Cors: '204',
  IpFilter: '403',
  Maintenance: '5xx',
  AuthFailed: '401',
  RateLimited: '429',
  TooLarge: '413',
};

export const TIMEOUT_COUNTERS = ['TimeoutsConnect', 'TimeoutsFirstByte', 'TimeoutsIdle', 'TimeoutsTotal'];

/** The AN-23 requests: rejections grouped by reason or listener, their totals by reason, and CORS preflights. */
export function rejectionRequests(params, split) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return { series: null, reasons: null, preflights: null };
  const source = REJECTION_SOURCES.join(',');
  return {
    series: ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', protocol, source, groupBy: split, top: 10 })],
    reasons: ['getAnalyticsBreakdown', analyticsQuery(params, { protocol, source, groupBy: 'source', top: 20 })],
    preflights: ['getAnalyticsSeries', counterQuery(params, 'CorsPreflights')],
  };
}

/** A reason's fixed style: its place in REJECTION_SOURCES, so a reason keeps its color across charts. */
const reasonStyle = (reason) => styleForSeries(reason, Math.max(0, REJECTION_SOURCES.indexOf(reason)));

/** AN-23 Gateway rejections. */
export function GatewayRejections() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { params, catalog, window: timeWindow, historyLinkFor } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const [split, setSplit] = usePanelSetting('rejections.split', ['source', 'listener'], 'source');
  const requests = rejectionRequests(params, split);
  const { results, result } = useCombined(requests);
  const data = results.series.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const reasonLabel = (reason) => (reason === OTHER_GROUP ? t('analytics.panel.other') : t(`analytics.http.sources.${reason}`, { defaultValue: reason }));
  const series =
    split === 'source'
      ? (data?.series ?? [])
          .filter((entry) => entry.points.some((point) => point.count))
          .map((entry) => {
            const key = entry.other ? OTHER_GROUP : entry.value;
            return { key, label: reasonLabel(key), ...reasonStyle(key), values: entry.points.map((point) => point.count) };
          })
      : groupSeries(data, (point) => point.count, labelOf);
  const rows = (results.reasons.data?.rows ?? []).filter((row) => row.count > 0);
  const total = rows.reduce((sum, row) => sum + row.count, 0);
  const preflights = counterTotal(results.preflights.data);
  const bars = rows.map((row) => {
    const key = row.other ? OTHER_GROUP : row.value;
    return {
      key,
      label: reasonLabel(key),
      href: key === OTHER_GROUP ? null : historyLinkFor({ status: REJECTION_STATUS[key] ?? '4xx,5xx' }),
      total: row.count,
      note: total ? `(${f.share(row.count / total)})` : null,
      segments: [{ key, value: row.count }],
    };
  });
  const title = t('analytics.errors.rejections.title');
  const summary = sentence(title, windowText, [
    t('analytics.http.summary.total', { value: f.count(total) }),
    ...rows.slice(0, 5).map((row) => `${reasonLabel(row.other ? OTHER_GROUP : row.value)} ${fmt.number(row.count)}`),
    t('analytics.errors.rejections.preflightsSummary', { value: f.count(preflights) }),
  ]);
  return (
    <section id="an-23" className="sb-an-group" aria-labelledby="an-23-title">
      <h3 className="sb-an-group__title" id="an-23-title" title={t('analytics.errors.rejections.groupTip')}>
        {t('analytics.errors.rejections.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <TimeSeriesFrame
          id="an-23-time"
          title={title}
          help={t('analytics.errors.rejections.help')}
          kind={split === 'source' ? 'bar' : 'area'}
          state={frameState(result, catalog, () => total === 0)}
          times={times}
          openIndex={openIndex}
          stepMs={stepMs}
          series={series}
          format={f.count}
          summary={summary}
          selection={{ status: '4xx,5xx' }}
          note={preflights ? t('analytics.errors.rejections.preflightsNote', { value: f.count(preflights) }) : null}
          actions={
            <ChartToggle
              label={t('analytics.http.splitBy')}
              value={split}
              onChange={setSplit}
              options={[
                { value: 'source', label: t('analytics.errors.rejections.byReason'), title: t('analytics.errors.rejections.byReasonTip') },
                { value: 'listener', label: t('analytics.filters.listener'), title: t('analytics.errors.rejections.byListenerTip') },
              ]}
            />
          }
          notApplicable={!requests.series}
          notApplicableMessage={t('analytics.http.httpOnly')}
          emptyMessage={t('analytics.errors.rejections.none')}
          exportName="gateway-rejections"
        />
        <div id="an-23-reasons" className="sb-an-slot" data-surface="gateway-rejection-reasons">
          <ChartFrame
            title={t('analytics.errors.rejections.reasonsTitle')}
            help={t('analytics.errors.rejections.reasonsHelp')}
            summary={summary}
            state={frameState(result, catalog, () => total === 0)}
            table={{
              columns: [
                { key: 'label', label: t('analytics.errors.rejections.reason') },
                { key: 'status', label: t('analytics.errors.rejections.status') },
                { key: 'count', label: t('analytics.chart.total'), align: 'right', render: (row) => fmt.number(row.count) },
                { key: 'share', label: t('analytics.chart.share'), align: 'right', render: (row) => f.share(row.share), csv: (row) => row.share },
              ],
              rows: bars.map((bar) => ({ id: bar.key, label: bar.label, status: REJECTION_STATUS[bar.key] ?? '', count: bar.total, share: total ? bar.total / total : 0 })),
              rowKey: (row) => row.id,
            }}
            notApplicable={!requests.series}
            notApplicableMessage={t('analytics.http.httpOnly')}
            emptyMessage={t('analytics.errors.rejections.none')}
            exportName="gateway-rejection-reasons"
            historyHref={historyLinkFor({ status: '4xx,5xx' })}
          >
            <SegmentBars
              rows={bars}
              segments={bars.map((bar) => ({ key: bar.key, label: bar.label, color: reasonStyle(bar.key).color }))}
              label={t('analytics.errors.rejections.reasonsTitle')}
              formatValue={f.count}
              linkTip={t('analytics.http.status.linkTip')}
            />
          </ChartFrame>
        </div>
      </div>
    </section>
  );
}

/** AN-28 Timeouts by kind. */
export function TimeoutsByKind() {
  const { t } = useTranslation();
  const counters = useCounterLabels(TIMEOUT_COUNTERS);
  return (
    <section id="an-28" className="sb-an-group" aria-labelledby="an-28-title">
      <h3 className="sb-an-group__title" id="an-28-title" title={t('analytics.errors.timeouts.groupTip')}>
        {t('analytics.errors.timeouts.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <CounterChart
          id="an-28-time"
          title={t('analytics.errors.timeouts.title')}
          help={t('analytics.errors.timeouts.help')}
          counters={counters}
          kind="bar"
          selection={{ status: '504' }}
          emptyMessage={t('analytics.errors.timeouts.none')}
          exportName="timeouts"
        />
        <CounterBars
          id="an-28-groups"
          title={t('analytics.errors.timeouts.barsTitle')}
          help={t('analytics.errors.timeouts.barsHelp')}
          counters={counters}
          dimensions={['endpoint', 'origin']}
          selection={{ status: '504' }}
          emptyMessage={t('analytics.errors.timeouts.none')}
          exportName="timeouts-by-group"
        />
      </div>
    </section>
  );
}

export default function RejectionPanels() {
  return (
    <>
      <GatewayRejections />
      <TimeoutsByKind />
    </>
  );
}
