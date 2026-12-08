// The Throughput view's charts (../../../../../archive/V7_ANALYTICS_PLAN.md "All listeners" and "HTTP listeners"): AN-09 bytes in and
// out per second, stacked by listener or by protocol. Bytes in are request bodies (TCP: client to origin) and
// bytes out response bodies (TCP: origin to client), so TCP relay bytes and WebSocket tunnel bytes are in the
// same bands as HTTP bodies. Modeled on PepperX `views/analytics/ThroughputPanel.jsx`.


import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { analyticsQuery } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import {
  ChartToggle,
  TimeSeriesFrame,
  groupSeries,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useWindowText,
} from './chartPanelKit';

/** Dimensions the throughput charts stack by. */
export const THROUGHPUT_SPLITS = ['listener', 'protocol', 'instance'];

/** An AN-09 request: `bytesIn` or `bytesOut` per bucket, grouped by listener or protocol (ranked by those bytes). */
export function throughputRequest(params, direction, split) {
  return ['getAnalyticsSeries', analyticsQuery(params, { metric: direction, groupBy: split, top: 8 })];
}

const FIELDS = {
  bytesIn: { rate: 'bytesInPerSecond', total: 'bytesIn' },
  bytesOut: { rate: 'bytesOutPerSecond', total: 'bytesOut' },
};

function noBytes(data, direction) {
  return !(data?.series ?? []).some((entry) => entry.points.some((point) => point[FIELDS[direction].total] > 0));
}

function ThroughputChart({ direction, split, actions }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const result = useAnalyticsRequest(throughputRequest(params, direction, split));
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = groupSeries(data, (point) => point[FIELDS[direction].rate], labelOf);
  const total = data?.totals?.[FIELDS[direction].total];
  const peak = Math.max(0, ...times.map((_, index) => series.reduce((sum, item) => sum + (item.values[index] ?? 0), 0)));
  const title = t(`analytics.http.throughput.${direction}Title`);
  const summary = sentence(title, windowText, [
    t('analytics.http.throughput.totalSummary', { value: f.bytes(total) }),
    t('analytics.http.throughput.peakSummary', { value: f.bytesRate(peak) }),
    t('analytics.http.summary.groups', { groups: data?.groupCount ?? series.length, count: data?.groupCount ?? series.length }),
  ]);
  return (
    <TimeSeriesFrame
      id={direction === 'bytesIn' ? 'an-09-in' : 'an-09-out'}
      title={title}
      help={t(`analytics.http.throughput.${direction}Help`)}
      kind="area"
      state={frameState(result, catalog, (value) => noBytes(value, direction))}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.bytesRate}
      summary={summary}
      actions={actions}
      exportName={direction === 'bytesIn' ? 'throughput-in' : 'throughput-out'}
    />
  );
}

/** AN-09 Throughput by listener and protocol. */
export function Throughput() {
  const { t } = useTranslation();
  const [split, setSplit] = usePanelSetting('throughput.split', THROUGHPUT_SPLITS, 'listener');
  const toggle = (
    <ChartToggle
      label={t('analytics.http.throughput.stackBy')}
      value={split}
      onChange={setSplit}
      options={THROUGHPUT_SPLITS.map((value) => ({
        value,
        label: t(`analytics.filters.${value}`),
        title: t(`analytics.http.throughput.${value}Tip`),
      }))}
    />
  );
  return (
    <>
      <ThroughputChart direction="bytesIn" split={split} actions={toggle} />
      <ThroughputChart direction="bytesOut" split={split} actions={toggle} />
    </>
  );
}

export default function ThroughputPanels() {
  return (
    <div className="sb-an-grid">
      <Throughput />
    </div>
  );
}
