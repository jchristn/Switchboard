// The Traffic view's charts (V7_ANALYTICS_PLAN.md "All listeners"): AN-01 requests by listener, a stacked area
// with one band per HTTP listener (requests) and one per TCP listener (connections), with the window's total and
// its busiest bucket. Modeled on PepperX `views/analytics/ThroughputPanel.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { analyticsQuery } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import {
  TimeSeriesFrame,
  groupSeries,
  noRecords,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useWindowText,
} from './chartPanelKit';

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

export default function TrafficPanels() {
  return (
    <div className="sb-an-grid">
      <RequestsByListener />
    </div>
  );
}
