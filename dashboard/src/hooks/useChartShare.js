// The items of a chart's share menu: "Copy CSV", "Copy PNG", "Download CSV", and "Download PNG" (the CSV items
// only when the chart has a data table), with a toast saying the result of a copy. Used by ChartFrame (every
// Analytics chart) and ActivityChart (Request History, TCP Sessions, Management API, Overview). See
// utils/chartShare.js for what is copied and how.

import { useTranslation } from 'react-i18next';
import { useApp } from '../context/AppContext';
import { formatDateTime } from '../i18n/formatters';
import { copyCsv, copyPng, downloadBlob, fileNameFor, renderPng, tableCsv } from '../utils/chartShare';

/** Parts of a chart left out of its image: the header's controls, menus, tooltips, and the data table. */
export const PNG_EXCLUDE = [
  '[role="tooltip"]',
  '[role="menu"]',
  '.sb-an-frame__actions',
  '.sb-an-frame__controls',
  '.sb-an-frame__footer',
  '.sb-an-frame__table',
  '.sb-chart__controls',
  '.sb-chart__tooltip',
  '.sr-only',
].join(',');

/** The app's toasts, or null outside the app shell (a chart rendered on its own, as in tests). */
function useOptionalApp() {
  try {
    return useApp();
  } catch {
    return null;
  }
}

/**
 * @param {{rootRef:{current:Element|null}, table?:object|null, exportName?:string, footer?:string, stampMs?:number}} options
 *   `rootRef` is the element painted for the PNG; `table` the data table behind the chart (no CSV items without
 *   one); `footer` the time window written under the image; `stampMs` the window's end, which dates the file name
 *   ("live-now-2026-12-08T0745Z.png").
 * @returns {object[]} ShareMenu items.
 */
export function useChartShare({ rootRef, table = null, exportName = 'chart', footer = '', stampMs = null }) {
  const { t } = useTranslation();
  const app = useOptionalApp();
  const notify = (ok, message) => {
    if (!app) return;
    if (ok) app.showSuccess(message);
    else app.showError(message);
  };

  const unitLabel = (unit) => t(`analytics.share.units.${unit}`);
  const fileName = (extension) => fileNameFor(exportName, extension, Math.min(Number.isFinite(stampMs) ? stampMs : Date.now(), Date.now()));
  const csvText = () => tableCsv(table, unitLabel);
  const png = () => {
    const footerColor = getComputedStyle(document.documentElement).getPropertyValue('--color-text-muted').trim() || undefined;
    return renderPng(rootRef.current, { exclude: PNG_EXCLUDE, footer, footerColor });
  };

  const onCopyCsv = async () => {
    const name = fileName('csv');
    try {
      const result = await copyCsv(csvText(), name);
      notify(true, result === 'copied' ? t('analytics.share.copiedCsv') : t('analytics.share.downloaded', { file: name }));
    } catch {
      notify(false, t('analytics.share.csvFailed'));
    }
  };

  const onCopyPng = async () => {
    if (!rootRef.current) return;
    const name = fileName('png');
    try {
      const result = await copyPng(png, name);
      notify(true, result === 'copied' ? t('analytics.share.copiedPng') : t('analytics.share.downloaded', { file: name }));
    } catch {
      notify(false, t('analytics.share.pngFailed'));
    }
  };

  const onDownloadCsv = () => {
    try {
      downloadBlob(new Blob([csvText()], { type: 'text/csv;charset=utf-8' }), fileName('csv'));
    } catch {
      notify(false, t('analytics.share.csvFailed'));
    }
  };

  const onDownloadPng = async () => {
    if (!rootRef.current) return;
    try {
      downloadBlob(await png(), fileName('png'));
    } catch {
      notify(false, t('analytics.share.pngFailed'));
    }
  };

  return [
    table ? { key: 'copy-csv', label: t('analytics.share.copyCsv'), title: t('analytics.share.copyCsvTip'), onSelect: onCopyCsv } : null,
    { key: 'copy-png', label: t('analytics.share.copyPng'), title: t('analytics.share.copyPngTip'), onSelect: onCopyPng },
    table ? { key: 'download-csv', label: t('analytics.share.downloadCsv'), title: t('analytics.share.downloadCsvTip'), onSelect: onDownloadCsv } : null,
    { key: 'download-png', label: t('analytics.share.downloadPng'), title: t('analytics.share.downloadPngTip'), onSelect: onDownloadPng },
  ].filter(Boolean);
}

/** The footer of a chart image: "Dec 8, 2026, 10:00 GMT+1 to Dec 8, 2026, 11:00 GMT+1". */
export function useWindowFooter(fromMs, toMs) {
  const { t, i18n } = useTranslation();
  if (!Number.isFinite(fromMs) || !Number.isFinite(toMs)) return '';
  const format = (value) =>
    formatDateTime(value, i18n.language, { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', timeZoneName: 'short' });
  return t('analytics.share.window', { from: format(fromMs), to: format(toMs) });
}

export default useChartShare;
