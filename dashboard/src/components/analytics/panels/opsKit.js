// Helpers shared by the wave B panels (Live, Instances, Security, and the WebSocket, origin protocol, session
// duration, and capacity panels on other views): gauge series per group, counter values per bucket, the newest
// reading of a group, and duration texts. Pure, so the panels and their tests agree.

import { OTHER_GROUP, gaugeValue, styleForSeries } from '../../../utils/analytics';

/** The gauge series of one gauge in a gauge response (grouped or not). */
export function seriesOfGauge(response, gauge) {
  return (response?.series ?? []).filter((item) => item.gauge === gauge);
}

/**
 * Chart series from the series of one gauge, one per group (`value`, or `name` when ungrouped), reading `field`
 * per bucket (`average` for a level, `sum` for a delta); a bucket without a reading is a gap.
 */
export function gaugeLines(seriesList, field, labelOf = (value) => value) {
  return seriesList.map((item, index) => {
    const key = item.value ?? item.gauge;
    return {
      key,
      label: labelOf(key),
      ...styleForSeries(key, index),
      values: (item.points ?? []).map((point) => gaugeValue(point, field)),
    };
  });
}

/** The newest reading of a gauge series (skipping gaps), from `field`. */
export function newest(item, field = 'last') {
  const points = item?.points ?? [];
  for (let index = points.length - 1; index >= 0; index -= 1) {
    const value = gaugeValue(points[index], field);
    if (value !== null) return value;
  }
  return null;
}

/** The highest reading of a gauge series over the window (from `max`), or null. */
export function highest(item) {
  const values = (item?.points ?? []).map((point) => gaugeValue(point, 'max')).filter((value) => value !== null);
  return values.length ? Math.max(...values) : null;
}

/** The sum of a delta gauge series over the window (from `sum`), or null with no readings. */
export function total(item) {
  const values = (item?.points ?? []).map((point) => gaugeValue(point, 'sum')).filter((value) => value !== null);
  return values.length ? values.reduce((sum, value) => sum + value, 0) : null;
}

/** The group keys of a gauge response for one gauge, in response order. */
export function groupsOf(response, gauge) {
  return seriesOfGauge(response, gauge).map((item) => item.value ?? item.gauge);
}

/** The series of a gauge for one group value. */
export function groupSeriesOf(response, gauge, value) {
  return seriesOfGauge(response, gauge).find((item) => (item.value ?? null) === value) ?? null;
}

/** Counter values per bucket of a counter series response (null for none). */
export function counterValues(response) {
  return (response?.series?.[0]?.points ?? []).map((point) => point.counterValue ?? 0);
}

/** A counter's total over the window. */
export function counterTotal(response) {
  return response?.totals?.counterValue ?? null;
}

/** Bucket start times of a response (series or gauges), and the open bucket's index. */
export function bucketTimes(response) {
  const points = response?.series?.[0]?.points ?? [];
  return {
    times: points.map((point) => new Date(point.bucketStartUtc).getTime()),
    openIndex: points.findIndex((point) => point.open),
  };
}

/** Whether a group is the merged rest. */
export function isOther(item) {
  return Boolean(item?.other) || item?.value === OTHER_GROUP;
}

/**
 * Uptime as text: "3 d 4 h", "5 h 12 min", or "42 min", from seconds. Null for no reading.
 */
export function uptimeText(t, seconds) {
  if (seconds === null || seconds === undefined || Number.isNaN(seconds)) return null;
  const whole = Math.max(0, Math.floor(seconds));
  const days = Math.floor(whole / 86400);
  const hours = Math.floor((whole % 86400) / 3600);
  const minutes = Math.floor((whole % 3600) / 60);
  if (days > 0) return t('analytics.instance.uptimeDays', { days, hours });
  if (hours > 0) return t('analytics.instance.uptimeHours', { hours, minutes });
  return t('analytics.instance.uptimeMinutes', { minutes });
}

/**
 * An instance's state from the newest readings of its `InstanceReady`, `InstanceDrained`, and `InstanceShuttingDown`
 * series: ShuttingDown, Drained, Ready, Starting (sampled but none set), or null without a reading.
 */
export function stateFromGauges(ready, drained, shuttingDown) {
  const values = [newest(ready), newest(drained), newest(shuttingDown)];
  if (values.every((value) => value === null)) return null;
  if (values[2] >= 1) return 'ShuttingDown';
  if (values[1] >= 1) return 'Drained';
  if (values[0] >= 1) return 'Ready';
  return 'Starting';
}

/** Utilization tone: danger at 90% and above, warning at 75%. */
export function utilizationTone(share) {
  if (share === null || share === undefined) return 'neutral';
  if (share >= 0.9) return 'danger';
  if (share >= 0.75) return 'warning';
  return 'neutral';
}
