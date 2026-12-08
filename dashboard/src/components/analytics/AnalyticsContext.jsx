// State shared by every panel on the Analytics page: the toolbar's range and filters, the window they describe,
// the catalog, a refresh counter, and the click-through helper. Every chart and KPI tile reads its window from
// here, which is what makes the one range control drive everything on a view. Modeled on PepperX
// `components/analytics/AnalyticsContext.jsx`.

import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { isAnalyticsUnavailable } from '../../utils/analytics';

export const AnalyticsContext = createContext(null);

export function useAnalytics() {
  const context = useContext(AnalyticsContext);
  if (!context) throw new Error('useAnalytics must be used inside the Analytics page.');
  return context;
}

/**
 * Run a loader and keep its latest answer. Reloads when the key (anything JSON-serializable that identifies
 * the request) or `refreshKey` changes; a generation counter keeps a slow response from overwriting a newer
 * one, and a refresh keeps the previous data on screen until the new answer arrives.
 * Returns { data, error, loading, reload }.
 */
export function useAsyncData(loader, key, { refreshKey = 0, track = null, enabled = true } = {}) {
  const [state, setState] = useState({ data: null, error: null, loading: Boolean(enabled) });
  const generation = useRef(0);
  const loaderRef = useRef(loader);
  loaderRef.current = loader;
  const keyText = JSON.stringify(key);
  const [manual, setManual] = useState(0);

  useEffect(() => {
    if (!enabled) return undefined;
    generation.current += 1;
    const mine = generation.current;
    setState((previous) => ({ ...previous, loading: true }));
    const promise = Promise.resolve().then(() => loaderRef.current());
    if (track) track(promise);
    promise.then(
      (data) => {
        if (generation.current === mine) setState({ data, error: null, loading: false });
      },
      (error) => {
        if (generation.current === mine) setState({ data: null, error, loading: false });
      }
    );
    return undefined;
  }, [keyText, refreshKey, manual, enabled, track]);

  const reload = useCallback(() => setManual((value) => value + 1), []);
  return { ...state, reload };
}

/**
 * Load one analytics request through the signed-in ApiClient, tied to the page's refresh counter and busy
 * tracking (auto refresh skips a tick while anything is loading).
 *
 * @param {(client: import('../../utils/api').ApiClient) => Promise<any>} loader
 * @param {any} key
 */
export function useAnalyticsData(loader, key, { enabled = true } = {}) {
  const { apiClient } = useAuth();
  const { refreshKey, track } = useAnalytics();
  return useAsyncData(() => (apiClient ? loader(apiClient) : Promise.resolve(null)), key, {
    refreshKey,
    track,
    enabled: enabled && Boolean(apiClient),
  });
}

/**
 * The ChartFrame state for a load: loading only until the first answer (a refresh keeps the old chart),
 * unavailable on a server without the routes, disabled when the catalog says recording is off and there is
 * nothing stored, empty when `isEmpty(data)`, partial when the server says so.
 */
export function frameState(result, catalog, isEmpty = () => false) {
  const data = result?.data ?? null;
  const unavailable = isAnalyticsUnavailable(result?.error);
  const empty = data ? Boolean(isEmpty(data)) : false;
  return {
    loading: Boolean(result?.loading) && !data && !result?.error,
    error: unavailable ? null : result?.error ?? null,
    unavailable,
    onRetry: result?.reload ?? null,
    empty,
    disabled: empty && catalog?.enable === false,
    partial: Boolean(data?.partial),
  };
}
