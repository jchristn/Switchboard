// Data hooks of the Origins and Hotspots panels and the detail-view Analytics tabs (../../../../../archive/V7_ANALYTICS_PLAN.md AN-10,
// AN-11, AN-12, AN-13, AN-18, AN-19). Each request is built from the toolbar's params (or the detail tab's own
// params), so the range, the custom window, and the filters drive every chart. Modeled on PepperX
// `views/analytics/panelKit.jsx`.

import { useNavigate } from 'react-router-dom';
import { useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { analyticsQuery, counterQuery, gaugeQuery, latencyQuery, scopedProtocols } from '../../../utils/analytics';

/**
 * Restrict a request to some protocols: the chosen ones within `allowed`, all of `allowed` when none is chosen,
 * or null when every chosen protocol is outside it (the chart is not applicable to the filters).
 */
export function protocolOverride(params, allowed) {
  if (!allowed) return {};
  const protocol = scopedProtocols(params, allowed);
  return protocol ? { protocol } : null;
}

/** `GET /analytics/series`; `protocols` scopes the protocol filter, `enabled: false` skips the request. */
export function useSeries(overrides = {}, { protocols = null, enabled = true } = {}) {
  const { params } = useAnalytics();
  const scope = protocolOverride(params, protocols);
  const request = scope
    ? overrides.metric === 'latency'
      ? latencyQuery(params, overrides.latency ?? 'total', { ...overrides, ...scope })
      : analyticsQuery(params, { ...overrides, ...scope })
    : null;
  const result = useAnalyticsData((client) => client.getAnalyticsSeries(request), ['series', request], { enabled: enabled && Boolean(request) });
  return { ...result, notApplicable: !scope };
}

/** `GET /analytics/breakdown`, scoped like useSeries. */
export function useBreakdown(overrides = {}, { protocols = null, enabled = true } = {}) {
  const { params } = useAnalytics();
  const scope = protocolOverride(params, protocols);
  const request = scope ? analyticsQuery(params, { ...overrides, ...scope }) : null;
  const result = useAnalyticsData((client) => client.getAnalyticsBreakdown(request), ['breakdown', request], { enabled: enabled && Boolean(request) });
  return { ...result, notApplicable: !scope };
}

/** `GET /analytics/gauges`: the window plus only the filters the gauges route accepts. */
export function useGauges(metrics, overrides = {}, { enabled = true } = {}) {
  const { params } = useAnalytics();
  const request = gaugeQuery(params, { metric: metrics.join(','), ...overrides });
  return useAnalyticsData((client) => client.getAnalyticsGauges(request), ['gauges', request], { enabled });
}

/** A counter series (`metric=counter`), with only the filters on the counter's dimensions (others are 400). */
export function useCounter(counter, overrides = {}, { enabled = true } = {}) {
  const { params } = useAnalytics();
  const request = counterQuery(params, counter, overrides);
  return useAnalyticsData((client) => client.getAnalyticsSeries(request), ['counter', request], { enabled });
}

/**
 * Live origin health (`/origins/health`, one bounded page of 100): current state, ejection end, latency EWMA,
 * and open TCP connections. Keyed by identifier. Not windowed; reloads with the page's refresh.
 */
export function useOriginHealth({ enabled = true } = {}) {
  return useAnalyticsData(
    async (client) => {
      const page = await client.enumerateOriginsHealth({ maxResults: 100, ordering: 'NameAscending' });
      const list = Array.isArray(page?.objects) ? page.objects : [];
      return { byIdentifier: Object.fromEntries(list.map((entry) => [entry.identifier, entry])), total: page?.totalRecords ?? list.length, shown: list.length };
    },
    ['originHealth'],
    { enabled }
  );
}

/**
 * Click-through and custom window for a time chart (AN-14): a bucket opens its records in the matching history
 * tab with the window and `selection` (listener, endpoint, tcpEndpoint, origin, statusClass, protocol); a drag
 * across buckets sets a custom window on the toolbar. Either is null when the page does not offer it.
 */
export function useBucketActions(times, selection = {}) {
  const navigate = useNavigate();
  const { historyLinkFor, setWindow, window: timeWindow } = useAnalytics();
  const step = (times.length > 1 ? times[1] - times[0] : timeWindow?.stepMs) || 60000;
  const onSelect = historyLinkFor
    ? (index) => {
        if (times[index] === undefined) return;
        const href = historyLinkFor({ ...selection, fromMs: times[index], toMs: times[index] + step });
        if (href) navigate(href);
      }
    : null;
  const onWindow = setWindow
    ? (from, to) => {
        if (times[from] === undefined || times[to] === undefined) return;
        setWindow(times[from], times[to] + step);
      }
    : null;
  return { onSelect, onWindow };
}
