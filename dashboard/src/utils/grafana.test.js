import { describe, it, expect } from 'vitest';
import { GRAFANA_FOLDERS, grafanaDashboardUrl } from './grafana';

describe('Grafana dashboard links', () => {
  it('lists the four folders with unique UIDs, keeping the v6 UIDs of dashboards that moved whole', () => {
    expect(GRAFANA_FOLDERS.map((f) => f.title)).toEqual([
      'Switchboard',
      'Switchboard / HTTP',
      'Switchboard / TCP',
      'Switchboard / Shared',
    ]);
    const uids = GRAFANA_FOLDERS.flatMap((f) => f.dashboards.map((d) => d.uid));
    expect(new Set(uids).size).toBe(uids.length);
    for (const kept of ['sb-overview', 'sb-traffic', 'sb-gateway', 'sb-origins', 'sb-origin', 'sb-resilience', 'sb-policies', 'sb-cache', 'sb-troubleshooting']) {
      expect(uids).toContain(kept);
    }
  });

  it('builds a dashboard URL with time range and template variables', () => {
    const url = grafanaDashboardUrl('sb-tcp-connections', {
      baseUrl: 'http://grafana:3000',
      from: 'now-6h',
      to: 'now',
      vars: { listener: 'resp', tcp_endpoint: ['a', 'b'], origin: '', unknown: 'x' },
    });
    expect(url).toBe('http://grafana:3000/d/sb-tcp-connections?orgId=1&from=now-6h&to=now&var-listener=resp&var-tcp_endpoint=a&var-tcp_endpoint=b');
  });

  it('defaults to the bundled Grafana address and no variables', () => {
    expect(grafanaDashboardUrl('sb-overview')).toMatch(/\/d\/sb-overview\?orgId=1$/);
  });
});
