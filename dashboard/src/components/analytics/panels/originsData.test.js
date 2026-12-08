import { describe, it, expect } from 'vitest';
import {
  currentState,
  failuresByOrigin,
  healthTimeline,
  imbalance,
  latencyValues,
  latestByGroup,
  latestState,
  loadRows,
  noLatency,
  noRecords,
  timelineEmpty,
} from './originsData';
import { endpointRows } from './HotspotsPanels';
import { listenerTiles, sparkPoints } from './ListenerKpiStrip';

const T0 = Date.UTC(2026, 11, 7, 10, 0);
const at = (minute) => new Date(T0 + minute * 60000).toISOString();
const point = (minute, average, extra = {}) =>
  average === null
    ? { bucketStartUtc: at(minute), open: false, last: null, min: null, max: null, average: null, sum: null, sampleCount: 0, ...extra }
    : { bucketStartUtc: at(minute), open: false, last: average, min: 0, max: 1, average, sum: average, sampleCount: 1, ...extra };

function gauges(origin, states) {
  // states: { OriginHealthy: [..averages], ... }
  return Object.entries(states).map(([gauge, values]) => ({
    gauge,
    dimension: 'Origin',
    value: origin,
    points: values.map((value, minute) => point(minute, value, { open: minute === values.length - 1 })),
  }));
}

describe('healthTimeline (AN-18)', () => {
  const response = {
    series: [
      ...gauges('web-2', { OriginHealthy: [1, 0.5, null, 0], OriginUnhealthy: [0, 0.5, null, 0], OriginEjected: [0, 0, null, 0], OriginDraining: [0, 0, null, 1] }),
      ...gauges('web-1', { OriginHealthy: [1, 1, 1, 1], OriginUnhealthy: [0, 0, 0, 0], OriginEjected: [0, 0, 0, 0], OriginDraining: [0, 0, 0, 0] }),
    ],
  };

  it('has one row per origin, sorted, and one cell per bucket', () => {
    const timeline = healthTimeline(response);
    expect(timeline.times).toEqual([0, 1, 2, 3].map((minute) => T0 + minute * 60000));
    expect(timeline.openIndex).toBe(3);
    expect(timeline.rows.map((row) => row.origin)).toEqual(['web-1', 'web-2']);
  });

  it('shows the most severe state in a bucket and keeps a missing sample as a gap', () => {
    const [, web2] = healthTimeline(response).rows;
    expect(web2.cells[0].state).toBe('Healthy');
    expect(web2.cells[1].state).toBe('Unhealthy');
    expect(web2.cells[1].shares).toMatchObject({ Healthy: 0.5, Unhealthy: 0.5 });
    expect(web2.cells[2]).toBeNull();
    expect(web2.cells[3].state).toBe('Draining');
    expect(latestState(web2)).toBe('Draining');
  });

  it('is empty when nothing was sampled', () => {
    expect(timelineEmpty(healthTimeline({ series: gauges('a', { OriginHealthy: [null, null] }) }))).toBe(true);
    expect(timelineEmpty(healthTimeline(null))).toBe(true);
    expect(timelineEmpty(healthTimeline(response))).toBe(false);
  });
});

describe('origin state and load (AN-11)', () => {
  it('reads the state now from live health: draining, ejected, unhealthy, healthy', () => {
    const now = T0;
    expect(currentState(null)).toBeNull();
    expect(currentState({ isHealthy: true, draining: true }, now)).toBe('Draining');
    expect(currentState({ isHealthy: true, ejectedUntilUtc: at(5) }, now)).toBe('Ejected');
    expect(currentState({ isHealthy: true, ejectedUntilUtc: at(-5) }, now)).toBe('Healthy');
    expect(currentState({ isHealthy: false }, now)).toBe('Unhealthy');
  });

  const breakdown = {
    rows: [
      { value: 'redis-a', other: false, count: 70, sharePercent: 70, clientErrorCount: 1, serverErrorCount: 2, errorRate: 3 / 70, bytesIn: 10, bytesOut: 20 },
      { value: 'redis-b', other: false, count: 25, sharePercent: 25, clientErrorCount: 0, serverErrorCount: 0, errorRate: 0, bytesIn: 1, bytesOut: 2 },
      { value: '(none)', other: false, count: 5, sharePercent: 5, clientErrorCount: 0, serverErrorCount: 5, errorRate: 1, bytesIn: 0, bytesOut: 0 },
    ],
  };
  const health = {
    'redis-a': { identifier: 'redis-a', isHealthy: true, tcpConnections: 12, latencyEwmaMs: 3.5 },
    'redis-b': { identifier: 'redis-b', isHealthy: true, draining: true, tcpConnections: 1 },
  };

  it('merges the breakdown with live health and active readings', () => {
    const rows = loadRows(breakdown, health, { 'redis-a': 4 }, { tcp: true, nowMs: T0 });
    expect(rows.map((row) => row.origin)).toEqual(['redis-a', 'redis-b', '(none)']);
    expect(rows[0]).toMatchObject({ named: true, count: 70, share: 0.7, errors: 3, bytes: 30, active: 12, state: 'Healthy', ewmaMs: 3.5 });
    expect(rows[1].state).toBe('Draining');
    expect(rows[2]).toMatchObject({ named: false, active: null, state: null });
    const http = loadRows(breakdown, health, { 'redis-a': 4 }, { tcp: false, nowMs: T0 });
    expect(http[0].active).toBe(4);
  });

  it('measures how far the busiest origin is above an even share', () => {
    const rows = loadRows(breakdown, health, {}, { tcp: true });
    expect(imbalance(rows)).toBeCloseTo(70 / ((70 + 25) / 2));
    expect(imbalance(rows.slice(0, 1))).toBeNull();
  });

  it('takes the newest gauge reading per group, skipping gaps', () => {
    const response = {
      series: [
        { gauge: 'OriginActiveRequests', value: 'a', points: [point(0, 3), point(1, 5), point(2, null)] },
        { gauge: 'OriginActiveRequests', value: 'b', points: [point(0, null)] },
        { gauge: 'OriginPendingRequests', value: 'a', points: [point(0, 9)] },
      ],
    };
    expect(latestByGroup(response, 'OriginActiveRequests')).toEqual({ a: 5 });
  });

  it('reads health check failures per origin and bucket', () => {
    const response = {
      series: [
        { value: 'a', other: false, points: [{ counterValue: 0 }, { counterValue: 2 }] },
        { value: null, other: true, points: [{ counterValue: 9 }] },
      ],
    };
    expect(failuresByOrigin(response)).toEqual({ a: [0, 2] });
  });
});

describe('latency and series helpers (AN-19)', () => {
  it('reads one percentile per bucket, a bucket with no samples as a gap', () => {
    const series = { points: [{ latency: { p99: 12 } }, { latency: null }, { latency: { p99: 0 } }] };
    expect(latencyValues(series, 'p99')).toEqual([12, null, 0]);
    expect(noLatency({ series: [series] })).toBe(false);
    expect(noLatency({ series: [{ points: [{ latency: null }] }] })).toBe(true);
    expect(noRecords({ series: [{ points: [{ count: 0 }] }] })).toBe(true);
  });
});

describe('top endpoints (AN-10)', () => {
  it('maps breakdown rows, with (other) and (none) kept apart from named endpoints', () => {
    const rows = endpointRows({
      rows: [
        { value: 'orders-api', other: false, count: 80, sharePercent: 80, clientErrorCount: 1, serverErrorCount: 1, errorRate: 0.025, total: { p99: 30 }, bytesIn: 5, bytesOut: 6 },
        { value: null, other: true, count: 20, sharePercent: 20, clientErrorCount: 0, serverErrorCount: 0, errorRate: 0, total: null, bytesIn: 0, bytesOut: 0 },
      ],
    });
    expect(rows[0]).toMatchObject({ endpoint: 'orders-api', named: true, errors: 2, share: 0.8, latency: { p99: 30 } });
    expect(rows[1]).toMatchObject({ endpoint: '(other)', named: false });
  });
});

describe('listener strip (AN-03)', () => {
  it('lists live listeners first, idle ones included, then listeners seen only in the rollups', () => {
    const live = {
      listeners: [
        { listenerId: 'web', type: 'Http', bound: true, requestsPerSecond: 4, openConnections: 3, maxConnections: null },
        { listenerId: 'redis', type: 'Tcp', bound: false, requestsPerSecond: 0, openConnections: 0, maxConnections: 1000 },
      ],
    };
    const breakdown = { rows: [{ value: 'web', count: 240, errorRate: 0.01, total: { p99: 22 } }, { value: 'old', count: 3, errorRate: 0, total: null }, { value: null, other: true, count: 1 }] };
    const series = { series: [{ value: 'web', points: [{ count: 1 }, { count: 3 }] }] };
    const tiles = listenerTiles(live, breakdown, series);
    expect(tiles.map((tile) => tile.id)).toEqual(['web', 'redis', 'old']);
    expect(tiles[0]).toMatchObject({ type: 'Http', bound: true, rate: 4, open: 3, count: 240, errorRate: 0.01, p99: 22, spark: [1, 3] });
    expect(tiles[1]).toMatchObject({ type: 'Tcp', bound: false, maxConnections: 1000, errorRate: null, spark: [] });
    expect(tiles[2]).toMatchObject({ type: null, rate: null, count: 3 });
  });

  it('draws a sparkline only from two points', () => {
    expect(sparkPoints([5])).toBe('');
    expect(sparkPoints([0, 10], 100, 20)).toBe('0.0,19.0 100.0,1.0');
  });
});
