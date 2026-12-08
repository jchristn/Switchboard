// The Grafana base URL the Analytics charts link to (AN-44). The server reports `Telemetry.GrafanaUrl` in the
// analytics catalog (`grafanaUrl`) when telemetry and metrics export are on; a URL set at build time
// (`VITE_GRAFANA_URL`) is the fallback for a server that reports none. Null hides the links.

import { useContext } from 'react';
import { AnalyticsContext } from '../components/analytics/AnalyticsContext';

/** The base URL from an analytics catalog (camelCased), without a trailing slash; null when none is set. */
export function grafanaBaseFromCatalog(catalog, fallback = import.meta.env?.VITE_GRAFANA_URL) {
  const url = String(catalog?.grafanaUrl || fallback || '').trim().replace(/\/+$/, '');
  return url || null;
}

export function useGrafanaBase() {
  const analytics = useContext(AnalyticsContext);
  return analytics?.catalog ? grafanaBaseFromCatalog(analytics.catalog) : null;
}

export default useGrafanaBase;
