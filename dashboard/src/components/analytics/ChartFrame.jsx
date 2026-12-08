// The frame every Analytics chart sits in: a <figure> with a title, a legend, the chart, and a <figcaption>
// holding a summary sentence built from the data; the loading, error, and empty states; a "Show data table"
// toggle that renders the same points in a DataTable, so color never carries meaning alone and every value is
// reachable without the chart; an icon-only share menu with "Copy CSV" (the data table) and "Copy PNG" (the frame
// as an image with the time window); an "Open in history" link (AN-14); and a Grafana link to the matching
// dashboard panel with the same window and filters (AN-44), shown when a Grafana URL is set.
// Modeled on PepperX `components/analytics/ChartFrame.jsx`.
//
// Layout, top to bottom: the header (title and help on the left; the icon actions, data table and share, at the
// top right, the same place on every chart whatever its width); the chart's own controls (`actions`: measure,
// split, and mode switches) on their own row; notes, legend, chart, and caption; then the links out of the chart
// (Open in history, Open in Grafana, and `more`, a link to the view with the detail) in a footer. On the Analytics page the "older than the stored history" note
// is shown once for the page (`reportPartial` in the context) rather than on every chart; elsewhere each chart
// shows it. An empty or not-applicable chart gets the `sb-an-frame--empty` class and a compact empty state.
//
// Empty states tell apart: analytics disabled (link to Settings), nothing recorded in this window, part of the
// window older than retention (`Partial`), not applicable to the filters, and a server without the analytics
// routes. Gaps (`SampleCount: 0`) are drawn by the charts themselves.

import { useContext, useEffect, useId, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { DataTable, EmptyState, ErrorBanner, Tooltip } from '../ui';
import { Table as TableIcon } from '../ui/Icons';
import { LegendSwatch } from './chartKit';
import ShareMenu from './ShareMenu';
import { AnalyticsContext } from './AnalyticsContext';
import { useGrafanaBase } from '../../hooks/useGrafanaBase';
import { useChartShare, useWindowFooter } from '../../hooks/useChartShare';
import { grafanaChartUrl } from '../../utils/grafana';

export { tableCsv } from '../../utils/chartShare';

export function AnalyticsEmpty({ kind, message = null }) {
  const { t } = useTranslation();
  if (kind === 'disabled') {
    return (
      <EmptyState
        message={t('analytics.empty.disabledTitle')}
        hint={t('analytics.empty.disabled')}
        action={
          <Link className="sb-an-link" to="/dashboard/settings" title={t('analytics.empty.openSettingsTip')}>
            {t('analytics.empty.openSettings')}
          </Link>
        }
      />
    );
  }
  if (kind === 'unavailable') return <EmptyState message={t('analytics.empty.unavailableTitle')} hint={t('analytics.empty.unavailable')} />;
  if (kind === 'notApplicable') {
    return <EmptyState message={t('analytics.empty.notApplicableTitle')} hint={message ?? t('analytics.empty.notApplicable')} />;
  }
  return <EmptyState message={t('analytics.empty.noDataTitle')} hint={message ?? t('analytics.empty.noData')} />;
}

/** The loading placeholder of a chart: a fixed-height box so the layout does not jump when data arrives. */
export function AnalyticsLoading({ height = 240 }) {
  const { t } = useTranslation();
  return (
    <div className="sb-an-loading" style={{ minHeight: height }} role="status" aria-live="polite" title={t('analytics.chart.loadingTip')}>
      <span className="sb-chart__spinner" aria-hidden="true" />
      <span>{t('common.loading')}</span>
    </div>
  );
}

export function PartialNote() {
  const { t } = useTranslation();
  return (
    <p className="sb-an-note" role="note">
      {t('analytics.empty.partial')}
    </p>
  );
}

export default function ChartFrame({
  title,
  help = null,
  legend = [],
  summary = '',
  state = {},
  table = null,
  actions = null,
  emptyMessage = null,
  notApplicable = false,
  notApplicableMessage = null,
  note = null,
  exportName = 'chart',
  historyHref = null,
  more = null,
  height = 240,
  className = '',
  share = true,
  children,
}) {
  const { t } = useTranslation();
  const [showTable, setShowTable] = useState(false);
  const analytics = useContext(AnalyticsContext);
  const grafanaBase = useGrafanaBase();
  const grafanaHref = analytics ? grafanaChartUrl(exportName, analytics.params, grafanaBase) : null;
  const tableId = useId();
  const titleId = useId();
  const frameRef = useRef(null);

  let body;
  if (notApplicable) body = <AnalyticsEmpty kind="notApplicable" message={notApplicableMessage} />;
  else if (state.unavailable) body = <AnalyticsEmpty kind="unavailable" />;
  else if (state.loading) body = <AnalyticsLoading height={height} />;
  else if (state.error) body = <ErrorBanner message={state.error.message} onRetry={state.onRetry || undefined} />;
  else if (state.disabled) body = <AnalyticsEmpty kind="disabled" />;
  else if (state.empty) body = <AnalyticsEmpty kind="empty" message={emptyMessage} />;
  else body = children;

  const showData = !notApplicable && !state.unavailable && !state.loading && !state.error && !state.empty && !state.disabled;
  const emptyKind = notApplicable || state.empty || state.disabled;
  const reportPartial = analytics?.reportPartial ?? null;
  const partial = Boolean(showData && state.partial);
  useEffect(() => {
    if (partial && reportPartial) reportPartial();
  }, [partial, reportPartial]);
  const footer = useWindowFooter(analytics?.window?.fromMs, analytics?.window?.toMs);
  const chartShare = useChartShare({ rootRef: frameRef, table, exportName, footer, stampMs: analytics?.window?.toMs });
  const shareItems = showData && share ? chartShare : [];
  const titleText = typeof title === 'string' ? title : '';

  return (
    <figure ref={frameRef} className={`sb-an-frame${emptyKind ? ' sb-an-frame--empty' : ''} ${className}`.trim()} aria-labelledby={titleId}>
      <div className="sb-an-frame__header">
        <div className="sb-an-frame__titles">
          <h3 className="sb-an-frame__title" id={titleId} title={typeof help === 'string' ? help : undefined}>
            {title}
          </h3>
          {help ? <p className="sb-an-frame__help">{help}</p> : null}
        </div>
        <div className="sb-an-frame__actions">
          {table && showData ? (
            <Tooltip tip={t('analytics.chart.tableTip')}>
              <button
                type="button"
                className="sb-an-icon-btn"
                aria-expanded={showTable}
                aria-controls={tableId}
                aria-label={showTable ? t('analytics.chart.hideTable') : t('analytics.chart.showTable')}
                onClick={() => setShowTable((value) => !value)}
              >
                <TableIcon size={16} aria-hidden="true" />
              </button>
            </Tooltip>
          ) : null}
          <ShareMenu
            items={shareItems}
            label={titleText ? t('analytics.share.chartLabel', { title: titleText }) : t('analytics.share.label')}
            tip={t('analytics.share.chartTip')}
          />
        </div>
      </div>

      {actions ? <div className="sb-an-frame__controls">{actions}</div> : null}

      {partial && !reportPartial ? <PartialNote /> : null}
      {note && showData ? (
        <p className="sb-an-note" role="note">
          {note}
        </p>
      ) : null}

      {showData && legend.length > 0 ? (
        <ul className="sb-an-legend" aria-label={t('analytics.chart.legend')}>
          {legend.map((item) => (
            <li key={item.key} className="sb-an-legend__item" title={item.tip}>
              <LegendSwatch color={item.color} dash={item.dash} area={item.area} />
              {item.label}
            </li>
          ))}
        </ul>
      ) : null}

      <div className="sb-an-frame__body">{body}</div>

      {showData && summary ? <figcaption className="sb-an-frame__caption">{summary}</figcaption> : null}

      {table && showData && showTable ? (
        <div id={tableId} className="sb-an-frame__table">
          <DataTable columns={table.columns} rows={table.rows} rowKey={table.rowKey ?? ((row) => row.id)} emptyMessage={t('analytics.empty.noData')} />
        </div>
      ) : null}

      {(historyHref && showData) || (grafanaHref && !notApplicable && !state.unavailable) || more ? (
        <div className="sb-an-frame__footer">
          {historyHref && showData ? (
            <Link className="sb-an-link" to={historyHref} title={t('analytics.chart.openHistoryTip')}>
              {t('analytics.chart.openHistory')}
            </Link>
          ) : null}
          {grafanaHref && !notApplicable && !state.unavailable ? (
            <a className="sb-an-link" href={grafanaHref} target="_blank" rel="noopener noreferrer" title={t('analytics.chart.openGrafanaTip')}>
              {t('analytics.chart.openGrafana')}
            </a>
          ) : null}
          {more ? (
            <Link className="sb-an-link sb-an-frame__more" to={more.href} title={more.tip} data-testid="analytics-more-link">
              {more.label}
            </Link>
          ) : null}
        </div>
      ) : null}
    </figure>
  );
}
