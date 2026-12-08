// Client TLS on the Security view (../../../../../archive/V7_ANALYTICS_PLAN.md AN-54), built from what can be measured. The web server
// (Watson 8.0.1) gives no handshake hook (AD19), so TLS handshakes, handshake failures, TLS versions, cipher
// suites, and mutual TLS failures are not counted; the panel says so in words and never draws them as zeros.
// What it shows: requests per HTTP listener, marked TLS or plain by the listener's settings (`/listeners`, `Tls`),
// and the HTTP version clients used on the TLS listeners, which is what ALPN negotiated during the handshake.

import { useTranslation } from 'react-i18next';
import ChartFrame from '../ChartFrame';
import { frameState, useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, OTHER_GROUP } from '../../../utils/analytics';
import { SegmentBars, sentence, useGroupLabel, useWindowText } from './chartPanelKit';
import { useBreakdown } from './surfaceHooks';

/** What a TLS-terminating listener cannot report on this web server (ANALYTICS.md counters, AD19). */
export const NOT_MEASURED = ['handshakes', 'failures', 'versions', 'ciphers', 'mutualTls'];

/** HTTP listener ids with TLS on, from a `/listeners` page (case-insensitive ids, as the analytics filter). */
export function tlsListenerIds(page) {
  return (page?.objects ?? []).filter((entry) => entry.type === 'Http' && entry.tls).map((entry) => entry.id);
}

/**
 * The listener filter for the version breakdown: the TLS listeners, narrowed to the toolbar's listeners when it
 * names any. Null when none is left (nothing to ask).
 */
export function tlsListenerFilter(tlsIds, toolbarListener) {
  const chosen = String(toolbarListener || '')
    .split(',')
    .filter(Boolean)
    .map((id) => id.toLowerCase());
  const ids = chosen.length ? tlsIds.filter((id) => chosen.includes(id.toLowerCase())) : tlsIds;
  return ids.length ? ids.join(',') : null;
}

/** Rows of a listener breakdown, each marked TLS or plain. Listeners not in the page are unknown. */
export function listenerTlsRows(breakdown, page) {
  const byId = Object.fromEntries((page?.objects ?? []).map((entry) => [String(entry.id).toLowerCase(), entry]));
  return (breakdown?.rows ?? [])
    .filter((row) => row.count > 0)
    .map((row) => {
      const key = row.other ? OTHER_GROUP : row.value;
      const entry = row.other ? null : byId[String(row.value).toLowerCase()];
      return { key, other: Boolean(row.other), count: row.count, kind: entry ? (entry.tls ? 'tls' : 'plain') : 'unknown' };
    });
}

/** The requests over TLS listeners as a share of all HTTP requests in the rows (null without requests). */
export function tlsShare(rows) {
  const total = rows.reduce((sum, row) => sum + row.count, 0);
  const tls = rows.filter((row) => row.kind === 'tls').reduce((sum, row) => sum + row.count, 0);
  return total ? tls / total : null;
}

/** AN-54 Client TLS: requests per listener over TLS or plain, and the HTTP version negotiated on TLS. */
export function ClientTlsPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const { params, catalog, historyLinkFor } = useAnalytics();
  const listeners = useAnalyticsData((client) => client.enumerateListeners({ maxResults: 100 }), ['listeners']);
  const byListener = useBreakdown({ groupBy: 'listener', orderBy: 'count', top: 20 }, { protocols: HTTP_PROTOCOLS });
  const tlsIds = tlsListenerIds(listeners.data);
  const versionFilter = tlsListenerFilter(tlsIds, params.listener);
  const versions = useBreakdown(
    { groupBy: 'clientHttpVersion', orderBy: 'count', top: 3, listener: versionFilter ?? undefined },
    { protocols: HTTP_PROTOCOLS, enabled: Boolean(versionFilter) }
  );

  const rows = listenerTlsRows(byListener.data, listeners.data);
  const segments = [
    { key: 'tls', label: t('analyticsBreakdowns.tls.tls'), color: 'var(--color-success)' },
    { key: 'plain', label: t('analyticsBreakdowns.tls.plain'), color: 'var(--color-chart-4)' },
    { key: 'unknown', label: t('analyticsBreakdowns.tls.unknown'), color: 'var(--color-text-muted)' },
  ];
  const usedSegments = segments.filter((segment) => rows.some((row) => row.kind === segment.key));
  const nameOf = (row) => (row.other ? t('analytics.panel.other') : labelOf('listener', row.key));
  const bars = rows.map((row) => ({
    key: row.key,
    label: nameOf(row),
    href: row.other || !historyLinkFor ? null : historyLinkFor({ listener: row.key }),
    total: row.count,
    note: `(${t(`analyticsBreakdowns.tls.${row.kind}`)})`,
    segments: [{ key: row.kind, value: row.count }],
  }));
  const share = tlsShare(rows);
  const title = t('analyticsBreakdowns.tls.title');
  const summary = rows.length
    ? sentence(title, windowText, [
        t('analyticsBreakdowns.tls.summary', { share: f.share(share), listeners: tlsIds.length }),
      ])
    : '';
  const listenerState = frameState(
    { ...byListener, loading: byListener.loading || listeners.loading, error: byListener.error ?? listeners.error, data: listeners.data ? byListener.data : null },
    catalog,
    (data) => !(data.rows ?? []).some((row) => row.count > 0)
  );

  const versionRows = (versions.data?.rows ?? [])
    .filter((row) => row.count > 0)
    .map((row) => ({ key: row.other ? OTHER_GROUP : row.value, count: row.count, share: (row.sharePercent ?? 0) / 100 }));
  const versionSegments = versionRows.map((row, index) => ({
    key: row.key,
    label: labelOf('clientHttpVersion', row.key),
    color: `var(--color-chart-${(index % 8) + 1})`,
  }));
  const versionBars = versionRows.map((row) => ({
    key: row.key,
    label: labelOf('clientHttpVersion', row.key),
    href: null,
    total: row.count,
    note: `(${f.share(row.share)})`,
    segments: [{ key: row.key, value: row.count }],
  }));
  const versionTitle = t('analyticsBreakdowns.tls.versionsTitle');
  const versionSummary = versionRows.length
    ? sentence(
        versionTitle,
        windowText,
        versionRows.map((row) => `${labelOf('clientHttpVersion', row.key)} ${f.share(row.share)}`)
      )
    : '';
  const versionsNotApplicable = listeners.data && !versionFilter;

  return (
    <section id="an-54" className="sb-an-group" aria-labelledby="an-54-title">
      <h3 className="sb-an-group__title" id="an-54-title" title={t('analyticsBreakdowns.tls.groupTip')}>
        {t('analyticsBreakdowns.tls.group')}
      </h3>
      <div className="sb-an-note" role="note" data-testid="client-tls-not-measured">
        <strong>{t('analyticsBreakdowns.tls.notMeasuredTitle')}</strong> {t('analyticsBreakdowns.tls.notMeasured', { items: NOT_MEASURED.map((key) => t(`analyticsBreakdowns.tls.missing.${key}`)).join(', ') })}
      </div>
      <div className="sb-an-grid">
        <div id="an-54-listeners" className="sb-an-slot" data-surface="client-tls-listeners">
          <ChartFrame
            title={title}
            help={t('analyticsBreakdowns.tls.help')}
            legend={usedSegments.map((segment) => ({ ...segment, area: true }))}
            summary={summary}
            state={listenerState}
            notApplicable={byListener.notApplicable}
            notApplicableMessage={t('analyticsSurfaces.notHttp')}
            emptyMessage={t('analyticsBreakdowns.tls.none')}
            exportName="client-tls-listeners"
            historyHref={historyLinkFor ? historyLinkFor({}) : null}
            table={{
              columns: [
                { key: 'label', label: t('analytics.filters.listener') },
                { key: 'kind', label: t('analyticsBreakdowns.tls.transport'), render: (row) => t(`analyticsBreakdowns.tls.${row.kind}`), csv: (row) => row.kind },
                { key: 'count', label: t('analyticsSurfaces.columns.requests'), align: 'right', render: (row) => f.exact(row.count), csv: (row) => row.count },
              ],
              rows: rows.map((row) => ({ ...row, label: nameOf(row) })),
              rowKey: (row) => row.key,
            }}
          >
            <SegmentBars rows={bars} segments={usedSegments} label={title} formatValue={f.count} linkTip={t('analytics.counters.linkTip')} />
          </ChartFrame>
        </div>
        <div id="an-54-versions" className="sb-an-slot" data-surface="client-tls-versions">
          <ChartFrame
            title={versionTitle}
            help={t('analyticsBreakdowns.tls.versionsHelp')}
            summary={versionSummary}
            state={frameState(versions, catalog, () => !versionRows.length)}
            notApplicable={versions.notApplicable || versionsNotApplicable}
            notApplicableMessage={versions.notApplicable ? t('analyticsSurfaces.notHttp') : t('analyticsBreakdowns.tls.noTlsListener')}
            emptyMessage={t('analyticsBreakdowns.tls.versionsNone')}
            exportName="client-tls-versions"
            historyHref={historyLinkFor && versionFilter && !versionFilter.includes(',') ? historyLinkFor({ listener: versionFilter }) : null}
            table={{
              columns: [
                { key: 'label', label: t('analytics.filters.protocol') },
                { key: 'count', label: t('analyticsSurfaces.columns.requests'), align: 'right', render: (row) => f.exact(row.count), csv: (row) => row.count },
                { key: 'share', label: t('analyticsSurfaces.columns.share'), align: 'right', render: (row) => f.share(row.share), csv: (row) => row.share },
              ],
              rows: versionRows.map((row) => ({ ...row, label: labelOf('clientHttpVersion', row.key) })),
              rowKey: (row) => row.key,
            }}
          >
            <SegmentBars rows={versionBars} segments={versionSegments} label={versionTitle} formatValue={f.count} linkTip={t('analytics.counters.linkTip')} />
          </ChartFrame>
        </div>
      </div>
    </section>
  );
}

export default function ClientTlsPanels() {
  return (
    <div className="sb-an-grid">
      <ClientTlsPanel />
    </div>
  );
}
