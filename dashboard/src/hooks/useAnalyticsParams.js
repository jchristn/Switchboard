// The Analytics page's range, custom window, filters, auto refresh, and percentile, kept in the query string
// (AN-38). One hook parses and writes them with `URLSearchParams`, so a deep link pins a view, a range, and
// filters (`/dashboard/analytics/latency?range=week&listener=web&pct=p999`), the back button works, and
// switching views keeps all of it. Modeled on PepperX `hooks/useAnalyticsParams.js`.

import { useCallback, useMemo } from 'react';
import { useSearchParams } from 'react-router-dom';
import { FILTER_KEYS, analyticsQuery, parseAnalyticsParams, writeAnalyticsParams } from '../utils/analytics';

export function useAnalyticsParams() {
  const [searchParams, setSearchParams] = useSearchParams();
  const search = searchParams.toString();

  const params = useMemo(() => parseAnalyticsParams(search), [search]);

  /** Apply a patch; empty values remove a key. Filter changes replace history, range changes push. */
  const update = useCallback(
    (patch, { replace = false } = {}) => {
      setSearchParams((previous) => writeAnalyticsParams(previous, patch), { replace });
    },
    [setSearchParams]
  );

  /** Pick a preset range; it clears any custom window. */
  const setRange = useCallback((range) => update({ range, from: null, to: null }), [update]);

  /** Set a custom window (a drag across a chart), kept beside the range so removing it returns there. */
  const setWindow = useCallback(
    (fromMs, toMs) => update({ from: new Date(Math.min(fromMs, toMs)).toISOString(), to: new Date(Math.max(fromMs, toMs)).toISOString() }),
    [update]
  );

  const clearWindow = useCallback(() => update({ from: null, to: null }), [update]);

  const setFilter = useCallback((name, value) => update({ [name]: value || null }, { replace: true }), [update]);

  /** Remove every filter at once (one history entry), keeping the range and the view. */
  const clearFilters = useCallback(
    () => update(Object.fromEntries(FILTER_KEYS.map((key) => [key, null])), { replace: true }),
    [update]
  );

  const setRefresh = useCallback((seconds) => update({ refresh: seconds }, { replace: true }), [update]);
  const setPercentile = useCallback((pct) => update({ pct }, { replace: true }), [update]);

  /** A panel's own control (usePanelSetting); null removes it. Replaces history like a filter. */
  const setPanelSetting = useCallback(
    (key, value) =>
      setSearchParams(
        (previous) => {
          const next = new URLSearchParams(previous);
          if (value === null || value === undefined || value === '') next.delete(key);
          else next.set(key, String(value));
          return next;
        },
        { replace: true }
      ),
    [setSearchParams]
  );

  /** The common query parameters for an API call, plus route-specific overrides. */
  const query = useCallback((overrides = {}) => analyticsQuery(params, overrides), [params]);

  return { params, search, update, setRange, setWindow, clearWindow, setFilter, clearFilters, setRefresh, setPercentile, setPanelSetting, query };
}

export default useAnalyticsParams;
