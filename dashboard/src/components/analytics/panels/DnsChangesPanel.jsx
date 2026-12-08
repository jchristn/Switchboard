// AN-58 DNS instance changes, on the Origins view (../../../../../archive/V7_ANALYTICS_PLAN.md "Origins"): for origins with
// `Connection.ExpandAddresses`, the addresses DNS added and removed and the lookups that failed over time (the
// `DnsAddressesAdded`, `DnsAddressesRemoved`, and `DnsResolutionFailures` counters, per origin), and a table of
// the expanded origins with the instances they have now (live, from `/origins/health`) beside the window's
// changes. Instances always roll up to their origin in analytics, so the counters name the origin.

import { useTranslation } from 'react-i18next';
import { DataTable } from '../../ui';
import ChartFrame from '../ChartFrame';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { OTHER_GROUP } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import { CounterChart } from './counterPanelKit';
import { sentence, useWindowText } from './chartPanelKit';
import { useCounter, useOriginHealth } from './surfaceHooks';

/** The DNS expansion counters, in drawing order. */
export const DNS_COUNTERS = ['DnsAddressesAdded', 'DnsAddressesRemoved', 'DnsResolutionFailures'];

/** Status colors: an address added is growth, one removed a warning, a failed lookup an error. */
export const DNS_COLORS = {
  DnsAddressesAdded: 'var(--color-success)',
  DnsAddressesRemoved: 'var(--color-warning)',
  DnsResolutionFailures: 'var(--color-danger)',
};

/** A grouped counter answer as totals by origin. */
export function totalsByOrigin(data) {
  const out = {};
  for (const entry of data?.series ?? []) {
    const key = entry.other ? OTHER_GROUP : entry.value ?? entry.name;
    out[key] = (out[key] ?? 0) + entry.points.reduce((sum, point) => sum + (point.counterValue ?? 0), 0);
  }
  return out;
}

/**
 * One row per expanded origin: live instances (and how many are healthy) from the origin health page, and the
 * window's added, removed, and failed counts. An origin that changed in the window but is no longer expanded
 * (or not on the health page) is listed too, with no live counts.
 */
export function dnsRows(health, counts) {
  const rows = new Map();
  for (const entry of Object.values(health?.byIdentifier ?? {})) {
    if (!Array.isArray(entry.instances)) continue;
    rows.set(entry.identifier, {
      key: entry.identifier,
      origin: entry.identifier,
      hostname: entry.hostname ?? null,
      instances: entry.instanceCount ?? entry.instances.length,
      healthy: entry.instances.filter((instance) => instance.isHealthy).length,
    });
  }
  for (const name of DNS_COUNTERS) {
    for (const [origin, value] of Object.entries(counts[name] ?? {})) {
      if (!value) continue;
      const row = rows.get(origin) ?? { key: origin, origin, hostname: null, instances: null, healthy: null };
      row[name] = (row[name] ?? 0) + value;
      rows.set(origin, row);
    }
  }
  return [...rows.values()].sort((a, b) => (a.origin === OTHER_GROUP ? 1 : b.origin === OTHER_GROUP ? -1 : a.origin.localeCompare(b.origin)));
}

/** Expanded origins now, with the window's changes. */
export function DnsOriginsTable() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog } = useAnalytics();
  const windowText = useWindowText();
  const health = useOriginHealth();
  const added = useCounter('DnsAddressesAdded', { groupBy: 'origin', top: 50 });
  const removed = useCounter('DnsAddressesRemoved', { groupBy: 'origin', top: 50 });
  const failed = useCounter('DnsResolutionFailures', { groupBy: 'origin', top: 50 });
  const counts = {
    DnsAddressesAdded: totalsByOrigin(added.data),
    DnsAddressesRemoved: totalsByOrigin(removed.data),
    DnsResolutionFailures: totalsByOrigin(failed.data),
  };
  const rows = dnsRows(health.data, counts);
  const title = t('analyticsOps.dns.tableTitle');
  const live = rows.filter((row) => row.instances !== null);
  const summary = sentence(title, windowText, [
    t('analyticsOps.dns.tableSummary', { origins: f.exact(live.length), instances: f.exact(live.reduce((sum, row) => sum + row.instances, 0)) }),
  ]);
  const loading = { loading: added.loading || health.loading, data: added.data ?? null, error: added.error ?? health.error, reload: added.reload };
  const columns = [
    { key: 'origin', label: t('analyticsSurfaces.columns.origin'), render: (row) => <span className="sb-an-mono">{row.origin === OTHER_GROUP ? t('analytics.panel.other') : row.origin}</span> },
    { key: 'hostname', label: t('analyticsOps.dns.hostname'), render: (row) => row.hostname ?? t('analyticsOps.dns.unknown') },
    { key: 'instances', label: t('analyticsOps.dns.instances'), tooltip: t('analyticsOps.dns.instancesTip'), align: 'right', render: (row) => (row.instances === null ? t('analyticsOps.dns.unknown') : f.exact(row.instances)) },
    { key: 'healthy', label: t('analyticsOps.dns.healthy'), align: 'right', render: (row) => (row.healthy === null ? t('analyticsOps.dns.unknown') : f.exact(row.healthy)) },
    ...DNS_COUNTERS.map((name) => ({ key: name, label: t(`analyticsOps.dns.counters.${name}`), align: 'right', render: (row) => f.count(row[name] ?? 0), csv: (row) => row[name] ?? 0 })),
  ];
  return (
    <div id="an-58-origins" className="sb-an-slot" data-surface="dns-origins">
      <ChartFrame
        title={title}
        help={t('analyticsOps.dns.tableHelp')}
        summary={summary}
        state={frameState(loading, catalog, () => rows.length === 0)}
        table={{ columns, rows, rowKey: (row) => row.key }}
        emptyMessage={t('analyticsOps.dns.none')}
        exportName="dns-origins"
      >
        <div className="sb-an-frame__inline-table">
          <DataTable columns={columns} rows={rows} rowKey={(row) => row.key} emptyMessage={t('analytics.empty.noData')} />
        </div>
      </ChartFrame>
    </div>
  );
}

/** AN-58 DNS instance changes. */
export default function DnsChangesPanel() {
  const { t } = useTranslation();
  const counters = DNS_COUNTERS.map((name) => ({ name, label: t(`analyticsOps.dns.counters.${name}`), color: DNS_COLORS[name] }));
  return (
    <section id="an-58" className="sb-an-group" aria-labelledby="an-58-title">
      <h3 className="sb-an-group__title" id="an-58-title" title={t('analyticsOps.dns.groupTip')}>
        {t('analyticsOps.dns.group')}
      </h3>
      <div className="sb-an-grid">
        <CounterChart
          id="an-58-time"
          title={t('analyticsOps.dns.title')}
          help={t('analyticsOps.dns.help')}
          counters={counters}
          colors={DNS_COLORS}
          kind="bar"
          splits={['origin']}
          emptyMessage={t('analyticsOps.dns.noChanges')}
          exportName="dns-changes"
        />
        <DnsOriginsTable />
      </div>
    </section>
  );
}
