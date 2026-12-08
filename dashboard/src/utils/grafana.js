// The provisioned Grafana dashboards (Docker/telemetry/grafana/dashboards/switchboard, provisioning in
// Docker/telemetry/grafana/provisioning/dashboards/dashboards.yaml), grouped by Grafana folder. The UIDs are stable:
// dashboards that moved from the v6 layout kept theirs, so links built here keep working across versions.
// Titles are the dashboards' own titles in Grafana, shown as they appear there.

// The compose stack publishes Grafana on 3001; allow a build-time override.
export const GRAFANA_URL = import.meta.env.VITE_GRAFANA_URL || 'http://localhost:3001';

export const GRAFANA_FOLDERS = [
  {
    key: 'overview',
    title: 'Switchboard',
    dashboards: [{ uid: 'sb-overview', title: '00 Overview' }],
  },
  {
    key: 'http',
    title: 'Switchboard / HTTP',
    dashboards: [
      { uid: 'sb-traffic', title: '10 HTTP traffic and endpoints' },
      { uid: 'sb-http-latency', title: '11 HTTP latency' },
      { uid: 'sb-gateway', title: '12 HTTP gateway' },
      { uid: 'sb-http-streams', title: '13 WebSockets, SSE, and gRPC' },
    ],
  },
  {
    key: 'tcp',
    title: 'Switchboard / TCP',
    dashboards: [
      { uid: 'sb-tcp-overview', title: '20 TCP overview' },
      { uid: 'sb-tcp-connections', title: '21 TCP connections' },
      { uid: 'sb-tcp-origins', title: '22 TCP origin saturation and failover' },
    ],
  },
  {
    key: 'shared',
    title: 'Switchboard / Shared',
    dashboards: [
      { uid: 'sb-origins', title: '30 Origins' },
      { uid: 'sb-origin', title: '31 Origin detail' },
      { uid: 'sb-resilience', title: '32 Load balancing and resilience' },
      { uid: 'sb-policies', title: '33 Policies and security' },
      { uid: 'sb-cache', title: '34 Response cache' },
      { uid: 'sb-troubleshooting', title: '35 Traces and logs' },
      { uid: 'sb-instances', title: '36 Instances and analytics recorder' },
    ],
  },
];

// Template variables each dashboard understands (every one has instance, listener, and origin; HTTP dashboards
// have endpoint, TCP dashboards tcp_endpoint, and the overview and the origin and resilience dashboards both).
const VARIABLES = ['instance', 'listener', 'endpoint', 'tcp_endpoint', 'origin', 'origin_type'];

// URL of one dashboard. vars maps a template variable to a value or a list of values; from and to are Grafana time
// expressions (now-1h) or epoch milliseconds; panel opens one panel (`viewPanel`). Unknown variables are ignored.
export function grafanaDashboardUrl(uid, { vars = {}, from, to, panel, baseUrl = GRAFANA_URL } = {}) {
  const params = new URLSearchParams();
  params.set('orgId', '1');
  if (from != null) params.set('from', String(from));
  if (to != null) params.set('to', String(to));
  if (panel != null) params.set('viewPanel', String(panel));
  for (const name of VARIABLES) {
    const value = vars[name];
    if (value == null || value === '') continue;
    for (const v of Array.isArray(value) ? value : [value]) params.append(`var-${name}`, String(v));
  }
  return `${baseUrl}/d/${encodeURIComponent(uid)}?${params.toString()}`;
}

// ---------------------------------------------------------------------------------------------------------
// Per-chart links (AN-44). Each Analytics chart, by the `exportName` its ChartFrame carries, opens the Grafana
// panel that shows the same thing from the Prometheus metrics (panel ids from the dashboard JSON in
// Docker/telemetry/grafana/dashboards/switchboard; `panel: null` opens the dashboard when no panel matches). A chart
// not listed here has no Grafana link. Keep this in step with the dashboards when panels move.

export const GRAFANA_PANELS = {
  // Traffic, protocols, errors, throughput.
  'requests-by-listener': { uid: 'sb-traffic', panel: 27 },
  'traffic-status': { uid: 'sb-traffic', panel: 14 },
  'traffic-latency': { uid: 'sb-http-latency', panel: 8 },
  'traffic-top-endpoints': { uid: 'sb-traffic', panel: 11 },
  'traffic-origins': { uid: 'sb-origins', panel: 20 },
  'requests-by-protocol': { uid: 'sb-traffic', panel: null },
  'requests-by-status': { uid: 'sb-traffic', panel: 14 },
  'error-rate': { uid: 'sb-overview', panel: 42 },
  'status-codes': { uid: 'sb-traffic', panel: 19 },
  statusCode: { uid: 'sb-traffic', panel: 19 },
  protocol: { uid: 'sb-traffic', panel: null },
  endpoint: { uid: 'sb-traffic', panel: 13 },
  'throughput-in': { uid: 'sb-overview', panel: 29 },
  'throughput-out': { uid: 'sb-overview', panel: 29 },
  'top-endpoints': { uid: 'sb-traffic', panel: 11 },
  'gateway-rejections': { uid: 'sb-gateway', panel: 16 },
  'gateway-rejection-reasons': { uid: 'sb-gateway', panel: 16 },
  timeouts: { uid: 'sb-resilience', panel: 16 },
  'timeouts-by-group': { uid: 'sb-resilience', panel: 17 },
  // Latency.
  'latency-total': { uid: 'sb-http-latency', panel: 8 },
  'latency-ttfb': { uid: 'sb-http-latency', panel: 15 },
  'latency-ttfb-split': { uid: 'sb-http-latency', panel: 15 },
  'setup-client': { uid: 'sb-http-latency', panel: 16 },
  'setup-origin': { uid: 'sb-http-latency', panel: 17 },
  'origin-connection-reuse': { uid: 'sb-http-latency', panel: 17 },
  'gateway-overhead': { uid: 'sb-http-latency', panel: null },
  'gateway-overhead-endpoints': { uid: 'sb-http-latency', panel: 10 },
  // Connections and TCP.
  'live-connections': { uid: 'sb-gateway', panel: 37 },
  concurrency: { uid: 'sb-gateway', panel: 37 },
  'tcp-concurrency': { uid: 'sb-tcp-overview', panel: 9 },
  'connection-churn': { uid: 'sb-tcp-overview', panel: 13 },
  'tcp-outcomes': { uid: 'sb-tcp-overview', panel: 14 },
  'connections-by-outcome': { uid: 'sb-tcp-overview', panel: 14 },
  'tcp-close-reasons': { uid: 'sb-tcp-connections', panel: 11 },
  closeReason: { uid: 'sb-tcp-connections', panel: 12 },
  'tcp-throughput': { uid: 'sb-tcp-overview', panel: 19 },
  'tcp-dial-latency': { uid: 'sb-tcp-connections', panel: 8 },
  'latency-tcpOriginConnect': { uid: 'sb-tcp-connections', panel: 8 },
  'top-tcp-endpoints': { uid: 'sb-tcp-overview', panel: 10 },
  tcpEndpoint: { uid: 'sb-tcp-overview', panel: 10 },
  // Origins.
  'origin-health-timeline': { uid: 'sb-origins', panel: 31 },
  'origin-load-http': { uid: 'sb-origins', panel: 20 },
  'origin-load-tcp': { uid: 'sb-origins', panel: 27 },
  'latency-by-origin': { uid: 'sb-origins', panel: 16 },
  'origin-pressure-active': { uid: 'sb-origins', panel: 18 },
  'origin-pressure-pending': { uid: 'sb-origins', panel: 17 },
  'origin-pressure-total': { uid: 'sb-origins', panel: null },
  // Resilience and policies.
  retries: { uid: 'sb-resilience', panel: 5 },
  'retries-by-group': { uid: 'sb-resilience', panel: 5 },
  ejections: { uid: 'sb-resilience', panel: 9 },
  'ejections-by-origin': { uid: 'sb-resilience', panel: 9 },
  affinity: { uid: 'sb-resilience', panel: 26 },
  'affinity-sessions': { uid: 'sb-instances', panel: 18 },
  'rate-limiting': { uid: 'sb-policies', panel: 11 },
  'rate-limiting-by-group': { uid: 'sb-policies', panel: 11 },
  'cache-results': { uid: 'sb-cache', panel: 9 },
  'cache-stores': { uid: 'sb-cache', panel: 13 },
  'auth-failures': { uid: 'sb-policies', panel: 17 },
  'auth-failures-by-group': { uid: 'sb-policies', panel: 17 },
  'management-logins': { uid: 'sb-instances', panel: 7 },
  // Wave B live, instances, and security; wave C HTTP and operations. Charts with no matching provisioned panel
  // (live now, drain, capacity, DNS changes, client TLS, large bodies, top hosts and clients, process resources,
  // instance comparison, management usage, PROXY v2) have no link.
  'instance-status': { uid: 'sb-instances', panel: 8 },
  'shared-store-operations': { uid: 'sb-instances', panel: 15 },
  'shared-store-latency': { uid: 'sb-instances', panel: 16 },
  'shared-store-up': { uid: 'sb-instances', panel: 11 },
  'history-capture': { uid: 'sb-instances', panel: 20 },
  'history-capture-by-group': { uid: 'sb-instances', panel: 20 },
  certificates: { uid: 'sb-gateway', panel: 43 },
  'acme-renewals': { uid: 'sb-gateway', panel: 44 },
  'origin-protocol-mix': { uid: 'sb-gateway', panel: 24 },
  'protocol-downgrades-time': { uid: 'sb-gateway', panel: 25 },
  'protocol-downgrades-origin': { uid: 'sb-gateway', panel: 25 },
  'body-sizes-requestBytes': { uid: 'sb-traffic', panel: 20 },
  'body-sizes-responseBytes': { uid: 'sb-traffic', panel: 21 },
  'body-sizes-by-endpoint': { uid: 'sb-traffic', panel: null },
  compression: { uid: 'sb-traffic', panel: 23 },
  'compression-by-group': { uid: 'sb-traffic', panel: 23 },
  'compression-bytes-saved': { uid: 'sb-traffic', panel: 24 },
  'websocket-tunnels': { uid: 'sb-http-streams', panel: 8 },
  'websocket-bytes': { uid: 'sb-http-streams', panel: 9 },
  'websocket-duration-histogram': { uid: 'sb-http-streams', panel: 10 },
  'websocket-duration-time': { uid: 'sb-http-streams', panel: 10 },
  'sse-streams': { uid: 'sb-http-streams', panel: null },
  'sse-events': { uid: 'sb-http-streams', panel: null },
  'sse-duration-histogram': { uid: 'sb-http-streams', panel: null },
  'sse-duration-time': { uid: 'sb-http-streams', panel: null },
  'grpc-status': { uid: 'sb-http-streams', panel: null },
  'tcp-session-duration-histogram': { uid: 'sb-tcp-connections', panel: 14 },
  'tcp-session-duration-time': { uid: 'sb-tcp-connections', panel: 15 },
};

// Analytics filters and the Grafana variable each sets. `instance` is left out: Grafana's instance variable is the
// OpenTelemetry service instance id, which is not the analytics instance id.
const FILTER_VARIABLES = { listener: 'listener', endpoint: 'endpoint', tcpEndpoint: 'tcp_endpoint', origin: 'origin' };
const RANGE_FROM = { hour: 'now-1h', day: 'now-24h', week: 'now-7d', month: 'now-30d' };

/**
 * The Grafana link of an Analytics chart, or null when the chart has no matching panel or no Grafana URL is set.
 * params are the Analytics params (range, from, to, filters, as parseAnalyticsParams returns them).
 */
export function grafanaChartUrl(exportName, params, baseUrl) {
  const target = GRAFANA_PANELS[exportName];
  if (!target || !baseUrl) return null;
  const vars = {};
  for (const [filter, variable] of Object.entries(FILTER_VARIABLES)) {
    const values = String(params?.[filter] || '').split(',').filter(Boolean);
    if (values.length) vars[variable] = values;
  }
  const custom = params?.from && params?.to;
  return grafanaDashboardUrl(target.uid, {
    baseUrl,
    vars,
    panel: target.panel ?? undefined,
    from: custom ? new Date(params.from).getTime() : RANGE_FROM[params?.range] ?? RANGE_FROM.day,
    to: custom ? new Date(params.to).getTime() : 'now',
  });
}
