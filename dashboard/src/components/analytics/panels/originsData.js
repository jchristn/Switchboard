// Pure conversions for the Origins, Hotspots, and detail-tab panels (AN-10, AN-11, AN-13, AN-18, AN-19): from the
// camelCased analytics responses (ANALYTICS.md) and the live origin health (`/origins/health`) to chart input,
// table rows, and summaries. Kept free of React so the tests can check them directly.

import { NONE_GROUP, OTHER_GROUP, gaugeValue } from '../../../utils/analytics';

/** Origin states, least to most severe; a bucket with more than one shows the most severe. */
export const ORIGIN_STATES = ['Healthy', 'Draining', 'Ejected', 'Unhealthy'];

/** The 0 or 1 gauge of each state (ANALYTICS.md "Gauges"; exactly one is 1 at each sample). */
export const STATE_GAUGES = {
  Healthy: 'OriginHealthy',
  Draining: 'OriginDraining',
  Ejected: 'OriginEjected',
  Unhealthy: 'OriginUnhealthy',
};

/** State colors use the status tokens, never a categorical slot, and every state also has a text label. */
export const STATE_STYLE = {
  Healthy: { color: 'var(--color-success)' },
  Draining: { color: 'var(--color-info)' },
  Ejected: { color: 'var(--color-warning)' },
  Unhealthy: { color: 'var(--color-danger)' },
};

const GAUGE_STATE = Object.fromEntries(Object.entries(STATE_GAUGES).map(([state, gauge]) => [gauge, state]));

/** Bucket start times (ms) and the open bucket's index of a series or gauges response. */
export function responseTimes(response) {
  const points = response?.series?.[0]?.points ?? [];
  return {
    times: points.map((point) => new Date(point.bucketStartUtc).getTime()),
    openIndex: points.findIndex((point) => point.open),
  };
}

/**
 * The origin health timeline (AN-18) from a gauges response for the four state gauges grouped by origin. Each
 * row is one origin; each cell is null for a bucket with no sample (a gap), otherwise the most severe state seen
 * in the bucket and the share of samples in each state (a 0 or 1 gauge's `average`).
 * Returns { times, openIndex, rows: [{ origin, cells: [{ state, shares } | null] }] }, rows by origin name.
 */
export function healthTimeline(response) {
  const { times, openIndex } = responseTimes(response);
  const byOrigin = new Map();
  for (const series of response?.series ?? []) {
    const state = GAUGE_STATE[series.gauge];
    if (!state || series.value === null || series.value === undefined) continue;
    if (!byOrigin.has(series.value)) byOrigin.set(series.value, {});
    byOrigin.get(series.value)[state] = series.points ?? [];
  }
  const rows = [...byOrigin.entries()]
    .sort(([a], [b]) => String(a).localeCompare(String(b), undefined, { numeric: true }))
    .map(([origin, states]) => ({
      origin,
      cells: times.map((_, index) => {
        const shares = {};
        let sampled = false;
        for (const state of ORIGIN_STATES) {
          const value = gaugeValue(states[state]?.[index], 'average');
          shares[state] = value;
          if (value !== null) sampled = true;
        }
        if (!sampled) return null;
        const worst = [...ORIGIN_STATES].reverse().find((state) => (shares[state] ?? 0) > 0) ?? 'Healthy';
        return { state: worst, shares };
      }),
    }));
  return { times, openIndex, rows };
}

/** Whether a timeline has no reading at all (every cell a gap). */
export function timelineEmpty(timeline) {
  return !timeline.rows.length || timeline.rows.every((row) => row.cells.every((cell) => cell === null));
}

/** The newest state of a timeline row, skipping gaps, or null. */
export function latestState(row) {
  for (let index = row.cells.length - 1; index >= 0; index -= 1) if (row.cells[index]) return row.cells[index].state;
  return null;
}

/**
 * An origin's state now from its live health entry: draining, then ejected, then unhealthy, else healthy; null
 * when the origin is not in the health page.
 */
export function currentState(health, nowMs = Date.now()) {
  if (!health) return null;
  if (health.draining) return 'Draining';
  if (health.ejectedUntilUtc && new Date(health.ejectedUntilUtc).getTime() > nowMs) return 'Ejected';
  return health.isHealthy === false ? 'Unhealthy' : 'Healthy';
}

/** Health check failures per origin and bucket from a `HealthCheckFailures` counter grouped by origin. */
export function failuresByOrigin(response) {
  const out = {};
  for (const series of response?.series ?? []) {
    if (series.other || series.value === null || series.value === undefined) continue;
    out[series.value] = (series.points ?? []).map((point) => point.counterValue ?? 0);
  }
  return out;
}

/** The newest reading of a gauge per group value (`last`), skipping gaps. */
export function latestByGroup(response, gauge) {
  const out = {};
  for (const series of response?.series ?? []) {
    if (series.gauge !== gauge || series.value === null || series.value === undefined) continue;
    const points = series.points ?? [];
    for (let index = points.length - 1; index >= 0; index -= 1) {
      const value = gaugeValue(points[index], 'last');
      if (value !== null) {
        out[series.value] = value;
        break;
      }
    }
  }
  return out;
}

/** Error count of a breakdown row or series point. */
export function errorCount(row) {
  return (row?.clientErrorCount ?? 0) + (row?.serverErrorCount ?? 0);
}

/** A group's value as a key and a label: `(other)` and `(none)` keep their meaning. */
export function groupKey(row) {
  if (row.other) return OTHER_GROUP;
  return row.value ?? NONE_GROUP;
}

/**
 * Rows of the origin load distribution (AN-11): one per origin from a breakdown grouped by origin, with its
 * share, requests or connections, bytes, error rate, the live state and ejection end, and `active` (open TCP
 * connections for TCP, the newest `OriginActiveRequests` reading for HTTP).
 */
export function loadRows(breakdown, healthById = {}, activeByOrigin = {}, { tcp = false, nowMs = Date.now() } = {}) {
  return (breakdown?.rows ?? []).map((row) => {
    const key = groupKey(row);
    const named = !row.other && row.value && row.value !== NONE_GROUP;
    const health = named ? healthById[row.value] : null;
    let active = null;
    if (named) active = tcp ? health?.tcpConnections ?? null : activeByOrigin[row.value] ?? null;
    return {
      key,
      origin: key,
      named,
      count: row.count ?? 0,
      share: (row.sharePercent ?? 0) / 100,
      errors: errorCount(row),
      errorRate: row.errorRate ?? 0,
      bytesIn: row.bytesIn ?? 0,
      bytesOut: row.bytesOut ?? 0,
      bytes: (row.bytesIn ?? 0) + (row.bytesOut ?? 0),
      active,
      state: named ? currentState(health, nowMs) : null,
      ejectedUntilUtc: health?.ejectedUntilUtc ?? null,
      ewmaMs: health?.latencyEwmaMs ?? null,
    };
  });
}

/**
 * How unevenly load is spread over the named origins: the busiest origin's share against an even share
 * (1 is perfectly even). Null with fewer than two origins.
 */
export function imbalance(rows) {
  const named = rows.filter((row) => row.named && row.count > 0);
  if (named.length < 2) return null;
  const total = named.reduce((sum, row) => sum + row.count, 0);
  const busiest = Math.max(...named.map((row) => row.count));
  return busiest / (total / named.length);
}

/** One latency value per bucket of a latency series point (`pct` is a PERCENTILES key); null for a gap. */
export function latencyValues(series, pct) {
  return (series?.points ?? []).map((point) => {
    const value = point.latency?.[pct];
    return point.latency && value !== null && value !== undefined ? value : null;
  });
}

/** Count fields of every bucket of a series, as numbers (a bucket with no records is 0, not a gap). */
export function countValues(series, field) {
  return (series?.points ?? []).map((point) => point[field] ?? 0);
}

/** Whether a series response holds no records at all. */
export function noRecords(response) {
  return !response?.series?.length || response.series.every((series) => (series.points ?? []).every((point) => !point.count));
}

/** Whether a latency series response holds no latency sample at all. */
export function noLatency(response) {
  return !response?.series?.length || response.series.every((series) => (series.points ?? []).every((point) => !point.latency));
}
