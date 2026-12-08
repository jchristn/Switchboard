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
// expressions (now-1h) or epoch milliseconds. Unknown variables are ignored.
export function grafanaDashboardUrl(uid, { vars = {}, from, to, baseUrl = GRAFANA_URL } = {}) {
  const params = new URLSearchParams();
  params.set('orgId', '1');
  if (from != null) params.set('from', String(from));
  if (to != null) params.set('to', String(to));
  for (const name of VARIABLES) {
    const value = vars[name];
    if (value == null || value === '') continue;
    for (const v of Array.isArray(value) ? value : [value]) params.append(`var-${name}`, String(v));
  }
  return `${baseUrl}/d/${encodeURIComponent(uid)}?${params.toString()}`;
}
