// The frame every Analytics chart sits in: a <figure> with a title, a legend, the chart, and a <figcaption>
// holding a summary sentence built from the data; the loading, error, and empty states; a "Show data table"
// toggle that renders the same points in a DataTable, so color never carries meaning alone and every value is
// reachable without the chart; a share menu with "Download CSV"; an "Open in history" link (AN-14); and a Grafana
// link to the matching dashboard panel with the same window and filters (AN-44), shown when a Grafana URL is set.
// Modeled on PepperX `components/analytics/ChartFrame.jsx`.
//
// Empty states tell apart: analytics disabled (link to Settings), nothing recorded in this window, part of the
// window older than retention (`Partial`), not applicable to the filters, and a server without the analytics
// routes. Gaps (`SampleCount: 0`) are drawn by the charts themselves.

import { useContext, useId, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { DataTable, EmptyState, ErrorBanner } from '../ui';
import { LegendSwatch } from './chartKit';
import ShareMenu from './ShareMenu';
import { AnalyticsContext } from './AnalyticsContext';
import { useGrafanaBase } from '../../hooks/useGrafanaBase';
import { grafanaChartUrl } from '../../utils/grafana';

/** CSV text for a table ({ columns: [{ key, label, csv? }], rows }), RFC 4180 quoting. */
export function tableCsv(table) {
  const quote = (value) => {
    const text = value === null || value === undefined ? '' : String(value);
    return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
  };
  const header = table.columns.map((column) => quote(typeof column.label === 'string' ? column.label : column.key)).join(',');
  const lines = table.rows.map((row) => table.columns.map((column) => quote(column.csv ? column.csv(row) : row[column.key])).join(','));
  return [header, ...lines].join('\r\n') + '\r\n';
}

function downloadText(text, fileName) {
  const blob = new Blob([text], { type: 'text/csv;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = fileName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(url);
}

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
  height = 240,
  className = '',
  children,
}) {
  const { t } = useTranslation();
  const [showTable, setShowTable] = useState(false);
  const analytics = useContext(AnalyticsContext);
  const grafanaBase = useGrafanaBase();
  const grafanaHref = analytics ? grafanaChartUrl(exportName, analytics.params, grafanaBase) : null;
  const tableId = useId();
  const titleId = useId();

  let body;
  if (notApplicable) body = <AnalyticsEmpty kind="notApplicable" message={notApplicableMessage} />;
  else if (state.unavailable) body = <AnalyticsEmpty kind="unavailable" />;
  else if (state.loading) body = <AnalyticsLoading height={height} />;
  else if (state.error) body = <ErrorBanner message={state.error.message} onRetry={state.onRetry || undefined} />;
  else if (state.disabled) body = <AnalyticsEmpty kind="disabled" />;
  else if (state.empty) body = <AnalyticsEmpty kind="empty" message={emptyMessage} />;
  else body = children;

  const showData = !notApplicable && !state.unavailable && !state.loading && !state.error && !state.empty && !state.disabled;
  const shareItems = showData && table
    ? [{ key: 'csv', label: t('analytics.share.csv'), title: t('analytics.share.csvTip'), onSelect: () => downloadText(tableCsv(table), `${exportName}.csv`) }]
    : [];

  return (
    <figure className={`sb-an-frame ${className}`.trim()} aria-labelledby={titleId}>
      <div className="sb-an-frame__header">
        <div className="sb-an-frame__titles">
          <h3 className="sb-an-frame__title" id={titleId} title={typeof help === 'string' ? help : undefined}>
            {title}
          </h3>
          {help ? <p className="sb-an-frame__help">{help}</p> : null}
        </div>
        <div className="sb-an-frame__actions">
          {actions}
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
          {table && showData ? (
            <button
              type="button"
              className="sb-btn sb-btn--ghost sb-an-small-btn"
              aria-expanded={showTable}
              aria-controls={tableId}
              title={t('analytics.chart.tableTip')}
              onClick={() => setShowTable((value) => !value)}
            >
              {showTable ? t('analytics.chart.hideTable') : t('analytics.chart.showTable')}
            </button>
          ) : null}
          <ShareMenu items={shareItems} />
        </div>
      </div>

      {showData && state.partial ? <PartialNote /> : null}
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
    </figure>
  );
}
