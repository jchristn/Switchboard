import { describe, it, expect } from 'vitest';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { GRAFANA_FOLDERS, GRAFANA_PANELS, grafanaChartUrl, grafanaDashboardUrl } from './grafana';
import { grafanaBaseFromCatalog } from '../hooks/useGrafanaBase';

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

// Every provisioned dashboard, by UID, with the ids of its panels (rows included).
function provisionedDashboards() {
  const root = resolve(process.cwd(), '../Docker/telemetry/grafana/dashboards');
  const out = {};
  const walk = (dir) => {
    for (const name of readdirSync(dir)) {
      const path = join(dir, name);
      if (statSync(path).isDirectory()) walk(path);
      else if (name.endsWith('.json')) {
        const dashboard = JSON.parse(readFileSync(path, 'utf8'));
        const ids = new Set();
        const collect = (panels) => (panels ?? []).forEach((panel) => { ids.add(panel.id); collect(panel.panels); });
        collect(dashboard.panels);
        out[dashboard.uid] = ids;
      }
    }
  };
  walk(root);
  return out;
}

describe('Grafana chart links (AN-44)', () => {
  it('points every chart at a provisioned dashboard and an existing panel', () => {
    const dashboards = provisionedDashboards();
    for (const [name, target] of Object.entries(GRAFANA_PANELS)) {
      expect(dashboards[target.uid], name).toBeTruthy();
      if (target.panel !== null) expect(dashboards[target.uid].has(target.panel), `${name} panel ${target.panel}`).toBe(true);
    }
  });

  it('opens the panel with the toolbar window and the listener, endpoint, and origin filters', () => {
    const url = new URL(grafanaChartUrl('origin-pressure-pending', { range: 'week', origin: 'a,b', listener: 'web', instance: 'node-1' }, 'http://g:3001'));
    expect(url.pathname).toBe('/d/sb-origins');
    expect(url.searchParams.get('viewPanel')).toBe('17');
    expect(url.searchParams.get('from')).toBe('now-7d');
    expect(url.searchParams.get('to')).toBe('now');
    expect(url.searchParams.getAll('var-origin')).toEqual(['a', 'b']);
    expect(url.searchParams.get('var-listener')).toBe('web');
    // The analytics instance id is not Grafana's service instance id, so it is not passed on.
    expect(url.searchParams.has('var-instance')).toBe(false);
  });

  it('turns a custom window into epoch milliseconds and maps the TCP endpoint filter', () => {
    const url = new URL(grafanaChartUrl('tcp-outcomes', { from: '2026-12-07T10:00:00Z', to: '2026-12-07T11:00:00Z', tcpEndpoint: 'resp' }, 'http://g:3001'));
    expect(url.searchParams.get('from')).toBe(String(Date.parse('2026-12-07T10:00:00Z')));
    expect(url.searchParams.get('to')).toBe(String(Date.parse('2026-12-07T11:00:00Z')));
    expect(url.searchParams.get('var-tcp_endpoint')).toBe('resp');
  });

  it('opens the whole dashboard when no panel matches, and gives no link without a mapping or a Grafana URL', () => {
    expect(grafanaChartUrl('origin-pressure-total', { range: 'hour' }, 'http://g')).not.toContain('viewPanel');
    expect(grafanaChartUrl('not-a-chart', { range: 'hour' }, 'http://g')).toBeNull();
    expect(grafanaChartUrl('retries', { range: 'hour' }, null)).toBeNull();
  });

  it('takes the Grafana URL from the analytics catalog, trimming a trailing slash', () => {
    expect(grafanaBaseFromCatalog({ grafanaUrl: 'http://grafana:3001/' }, undefined)).toBe('http://grafana:3001');
    expect(grafanaBaseFromCatalog({ grafanaUrl: null }, undefined)).toBeNull();
    expect(grafanaBaseFromCatalog({ grafanaUrl: null }, 'http://built-in:3001')).toBe('http://built-in:3001');
  });
});
