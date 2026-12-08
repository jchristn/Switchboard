// The Hotspots view's sketch tables (../../../../../archive/V7_ANALYTICS_PLAN.md AN-43 Top hosts and AN-49 Top clients): the busiest
// Host header values, and the busiest clients by address, User-Agent product token, and credential, from
// `GET /analytics/breakdown?groupBy=host|clientIp|userAgent|credential`. The server keeps these with a bounded
// sketch of 32 values per listener and bucket, so the counts are estimates (`Estimated: true`) and the chart says
// so. Client identities are personal data: with `Analytics.CaptureClients` off the breakdown answers
// `Applicable: false` and the chart says capture is off instead of showing an empty table. Error columns appear
// when the rows carry status per value (statusCounted): rows stored before the server kept it have only the count.
// Request History has
// no host or client filter, so a value narrows nothing; the frame opens the window's records. Modeled on PepperX
// `HotspotsPanel.jsx` (top clients).


import { useTranslation } from 'react-i18next';
import { DataTable } from '../../ui';
import ChartFrame from '../ChartFrame';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, NONE_GROUP, OTHER_GROUP } from '../../../utils/analytics';
import { ChartToggle, sentence, useWindowText } from './chartPanelKit';
import { useBreakdown } from './surfaceHooks';
import { errorCount } from './originsData';
import './surfaces.css';
import './TopValuesPanels.css';

/** The client dimensions AN-49 switches between, in toggle order. */
export const CLIENT_DIMENSIONS = ['clientIp', 'userAgent', 'credential'];

/** Table rows of a sketch breakdown: value, requests, share, errors, and error rate; `(other)` last. */
export function sketchRows(breakdown) {
  return (breakdown?.rows ?? [])
    .filter((row) => row.count > 0)
    .map((row) => ({
      key: row.other ? OTHER_GROUP : row.value ?? NONE_GROUP,
      value: row.other ? null : row.value,
      other: Boolean(row.other),
      count: row.count ?? 0,
      share: (row.sharePercent ?? 0) / 100,
      errors: errorCount(row),
      errorRate: row.errorRate ?? 0,
    }));
}

/**
 * Whether a sketch breakdown carries status counts. The server fills them, but counts stored before it kept status
 * per value read back with zero success and zero errors on every row: then the error columns are left out rather
 * than showing zeros that were never counted.
 */
export function statusCounted(breakdown) {
  return (breakdown?.rows ?? []).some((row) => (row.successCount ?? 0) + errorCount(row) > 0);
}

/**
 * Requests the sketch did not attribute to any value: the window's total less the rows. For credentials these are
 * requests no credential authenticated; for the others, requests the sketch never saw (none, normally).
 */
export function unattributed(breakdown) {
  const total = breakdown?.totalCount ?? 0;
  const counted = (breakdown?.rows ?? []).reduce((sum, row) => sum + (row.count ?? 0), 0);
  return Math.max(0, total - counted);
}

/** A sketch breakdown as a table in its frame. */
function SketchTable({ id, dimension, title, help, valueLabel, emptyMessage, exportName, actions = null, extraNote = null }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const breakdown = useBreakdown({ groupBy: dimension, orderBy: 'count', top: 20 }, { protocols: HTTP_PROTOCOLS });
  const data = breakdown.data;
  const rows = sketchRows(data);
  const notCaptured = data && data.applicable === false;
  const nameOf = (row) => (row.other ? t('analytics.panel.other') : row.value);
  const leftOver = unattributed(data);
  const named = rows.filter((row) => !row.other);
  const summary = named.length
    ? sentence(title, windowText, [
        t('analyticsBreakdowns.top.summary', { count: data?.groupCount ?? named.length, value: named[0].value, share: f.share(named[0].share) }),
        ...(dimension === 'credential' && leftOver ? [t('analyticsBreakdowns.clients.noCredential', { count: f.count(leftOver) })] : []),
      ])
    : '';
  const notes = [data?.estimated ? t('analyticsBreakdowns.top.estimated') : null, extraNote].filter(Boolean).join(' ') || null;
  const withStatus = statusCounted(data);
  const keep = (column) => withStatus || (column.key !== 'errors' && column.key !== 'errorRate');

  const columns = [
    { key: 'value', label: valueLabel, render: (row) => <span className={row.other ? undefined : 'sb-an-sketch-value'}>{nameOf(row)}</span> },
    { key: 'count', label: t('analyticsSurfaces.columns.requests'), align: 'right', render: (row) => f.count(row.count) },
    { key: 'share', label: t('analyticsSurfaces.columns.share'), align: 'right', render: (row) => f.share(row.share) },
    { key: 'errors', label: t('analyticsSurfaces.columns.errors'), align: 'right', render: (row) => f.count(row.errors) },
    { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), align: 'right', render: (row) => f.share(row.errorRate) },
  ].filter(keep);

  return (
    <div id={id} className="sb-an-slot" data-surface={exportName}>
      <ChartFrame
        title={title}
        help={help}
        state={frameState(breakdown, catalog, (value) => value.applicable !== false && !sketchRows(value).length)}
        notApplicable={breakdown.notApplicable || notCaptured}
        notApplicableMessage={notCaptured ? t('analyticsBreakdowns.clients.notCaptured') : t('analyticsSurfaces.notHttp')}
        summary={summary}
        note={notes}
        actions={actions}
        emptyMessage={emptyMessage}
        exportName={exportName}
        historyHref={historyLinkFor ? historyLinkFor({}) : null}
        table={{
          columns: [
            { key: 'value', label: valueLabel, render: (row) => nameOf(row), csv: (row) => (row.other ? OTHER_GROUP : row.value) },
            { key: 'count', label: t('analyticsSurfaces.columns.requests') },
            { key: 'share', label: t('analyticsSurfaces.columns.share'), render: (row) => f.share(row.share), csv: (row) => row.share },
            { key: 'errors', label: t('analyticsSurfaces.columns.errors') },
            { key: 'errorRate', label: t('analyticsSurfaces.columns.errorRate'), render: (row) => f.share(row.errorRate), csv: (row) => row.errorRate },
          ].filter(keep),
          rows,
          rowKey: (row) => row.key,
        }}
      >
        <DataTable columns={columns} rows={rows} rowKey={(row) => row.key} emptyMessage={t('analytics.empty.noData')} />
      </ChartFrame>
    </div>
  );
}

/** AN-43 Top hosts. */
export function TopHostsPanel() {
  const { t } = useTranslation();
  return (
    <SketchTable
      id="an-43"
      dimension="host"
      title={t('analyticsBreakdowns.hosts.title')}
      help={t('analyticsBreakdowns.hosts.help')}
      valueLabel={t('analyticsBreakdowns.hosts.column')}
      emptyMessage={t('analyticsBreakdowns.hosts.none')}
      exportName="top-hosts"
    />
  );
}

/** AN-49 Top clients, by address, User-Agent product, or credential. */
export function TopClientsPanel() {
  const { t } = useTranslation();
  const [dimension, setDimension] = usePanelSetting('topClients.by', CLIENT_DIMENSIONS, CLIENT_DIMENSIONS[0]);
  return (
    <SketchTable
      id="an-49"
      dimension={dimension}
      title={t('analyticsBreakdowns.clients.title')}
      help={t('analyticsBreakdowns.clients.help')}
      valueLabel={t(`analyticsBreakdowns.clients.${dimension}`)}
      emptyMessage={t(`analyticsBreakdowns.clients.${dimension}None`)}
      exportName={`top-clients-${dimension}`}
      extraNote={t('analyticsBreakdowns.clients.privacy')}
      actions={
        <ChartToggle
          label={t('analyticsBreakdowns.clients.by')}
          value={dimension}
          onChange={setDimension}
          options={CLIENT_DIMENSIONS.map((value) => ({ value, label: t(`analyticsBreakdowns.clients.${value}`), title: t(`analyticsBreakdowns.clients.${value}Tip`) }))}
        />
      }
    />
  );
}

/** The wave C Hotspots panels, after the top endpoints tables. */
export default function TopValuesPanels() {
  return (
    <>
      <TopHostsPanel />
      <TopClientsPanel />
    </>
  );
}
