// AN-70 Storage, on the Instances view (V7_ANALYTICS_PLAN.md AD20): how much database Switchboard uses per table
// group (analytics rollups and the other analytics tables, request history, TCP session history, management
// history, and the rest), how fast it grows, where it settles at the configured retention, the free disk on the
// SQLite volume, the size over time from the `DatabaseBytes` gauge, the analytics tiers, and the tips with the
// saving of each and a link to the setting. `GET /analytics/storage` is not windowed: it covers every instance
// sharing the database and is measured in the background, so its age is shown.

import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { useScrollToHash } from '../../../hooks/useScrollToHash';
import { gaugeValue } from '../../../utils/analytics';
import {
  STORAGE_CATEGORIES,
  STORAGE_CATEGORY_COLORS,
  categoryTotals,
  orderedGroups,
  storageWarnings,
  tipHref,
} from '../../../utils/storage';
import ChartFrame from '../ChartFrame';
import { frameState, useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { SegmentBars, TimeSeriesFrame, sentence, seriesTimes, useWindowText } from './chartPanelKit';
import { noReadings } from './connectionKit';
import { useGauges } from './surfaceHooks';
import './LivePanels.css';
import './StoragePanel.css';

/** `GET /analytics/storage`, reloaded with the page's refresh. */
export function useStorage() {
  return useAnalyticsData((client) => client.getAnalyticsStorage(), ['storage']);
}

/** Whether a response holds nothing at all (no rows in any group). */
export function storageEmpty(storage) {
  return !orderedGroups(storage).some((group) => group.rows > 0 || group.bytes > 0);
}

/** The warning notes of a response, worded for an operator. */
export function StorageWarnings({ storage }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const warnings = storageWarnings(storage);
  if (!warnings.length) return null;
  const values = {
    growth: f.bytes(Math.max(0, (storage.projectedBytes ?? 0) - (storage.databaseBytes ?? 0))),
    free: f.bytes(storage.freeDiskBytes),
  };
  return (
    <ul className="sb-an-storage__warnings">
      {warnings.map((warning) => (
        <li key={warning} className="sb-an-storage__warning" role="alert">
          {t(`storage.warnings.${warning}`, values)}
        </li>
      ))}
    </ul>
  );
}

/** Size by table group: the totals, a bar per group in its category's color, warnings, and the data table. */
export function StorageSizeFrame({ result }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const storage = result.data;
  const groups = orderedGroups(storage);
  const label = (group) => t(`storage.groups.${group.group}`, { defaultValue: group.group });
  const segments = STORAGE_CATEGORIES.map((category) => ({ key: category, label: t(`storage.categories.${category}`), color: STORAGE_CATEGORY_COLORS[category] }));
  const projectedNote = (group) =>
    group.unbounded ? t('storage.projectedUnbounded', { value: f.bytes(group.projectedBytes) }) : t('storage.projectedNote', { value: f.bytes(group.projectedBytes) });
  const rows = groups.map((group) => ({
    key: group.group,
    label: label(group),
    tip: (group.tables ?? []).join(', '),
    segments: [{ key: STORAGE_CATEGORIES.includes(group.category) ? group.category : 'Other', value: group.bytes ?? 0 }],
    total: group.bytes ?? 0,
    note: projectedNote(group),
  }));
  const totals = categoryTotals(storage);
  const title = t('storage.size.title');
  const summary = storage
    ? t('storage.size.summary', {
        size: f.bytes(storage.databaseBytes),
        analytics: f.bytes(totals.Analytics),
        history: f.bytes(totals.History),
        growth: f.bytes(storage.growthBytesPerDay),
        projected: f.bytes(storage.projectedBytes),
      })
    : '';
  const table = {
    columns: [
      { key: 'group', label: t('storage.colGroup'), render: label, csv: (group) => group.group },
      { key: 'category', label: t('storage.colCategory'), render: (group) => t(`storage.categories.${group.category}`, { defaultValue: group.category }), csv: (group) => group.category },
      { key: 'rows', label: t('storage.colRows'), render: (group) => f.exact(group.rows), csv: (group) => group.rows },
      { key: 'bytes', label: t('storage.colBytes'), render: (group) => f.bytes(group.bytes), csv: (group) => group.bytes },
      { key: 'bytesPerRow', label: t('storage.colBytesPerRow'), render: (group) => f.bytes(group.bytesPerRow), csv: (group) => group.bytesPerRow },
      { key: 'growth', label: t('storage.colGrowth'), render: (group) => f.bytes(group.growthBytesPerDay), csv: (group) => group.growthBytesPerDay },
      { key: 'retention', label: t('storage.colRetention'), render: (group) => retentionText(t, f, group), csv: (group) => group.retentionDays ?? '' },
      { key: 'projected', label: t('storage.colProjected'), render: (group) => f.bytes(group.projectedBytes), csv: (group) => group.projectedBytes },
    ],
    rows: groups,
    rowKey: (group) => group.group,
  };
  const stats = storage
    ? [
        { key: 'database', label: t('storage.stats.database'), value: f.bytes(storage.databaseBytes), tip: t('storage.stats.databaseTip') },
        storage.unusedBytes !== null && storage.unusedBytes !== undefined
          ? { key: 'unused', label: t('storage.stats.unused'), value: f.bytes(storage.unusedBytes), tip: t('storage.stats.unusedTip') }
          : null,
        { key: 'rows', label: t('storage.stats.rows'), value: f.count(storage.rows), tip: t('storage.stats.rowsTip') },
        { key: 'growth', label: t('storage.stats.growth'), value: t('storage.perDay', { value: f.bytes(storage.growthBytesPerDay) }), tip: t('storage.stats.growthTip') },
        {
          key: 'projected',
          label: t('storage.stats.projected'),
          value: f.bytes(storage.projectedBytes),
          tip: storage.unbounded ? t('storage.stats.projectedUnboundedTip') : t('storage.stats.projectedTip'),
        },
        storage.freeDiskBytes !== null && storage.freeDiskBytes !== undefined
          ? {
              key: 'free',
              label: t('storage.stats.free'),
              value: storage.diskBytes ? t('storage.stats.freeOf', { free: f.bytes(storage.freeDiskBytes), disk: f.bytes(storage.diskBytes) }) : f.bytes(storage.freeDiskBytes),
              tip: t('storage.stats.freeTip'),
            }
          : null,
      ].filter(Boolean)
    : [];
  const measured = storage?.measuredUtc
    ? t('storage.measured', { time: fmt.relative(storage.measuredUtc), type: t(`storage.databaseTypes.${storage.databaseType}`, { defaultValue: storage.databaseType }) })
    : null;
  return (
    <div id="an-70-size" className="sb-an-slot" data-surface="storage-size">
      <ChartFrame
        title={title}
        help={t('storage.size.help')}
        legend={segments}
        summary={summary}
        state={frameState(result, null, storageEmpty)}
        table={table}
        emptyMessage={t('storage.none')}
        exportName="storage-by-group"
        note={storage?.estimated ? t('storage.estimated') : null}
      >
        <div className="sb-an-live">
          <dl className="sb-an-live__stats" aria-label={t('storage.stats.label')}>
            {stats.map((stat) => (
              <div key={stat.key} className="sb-an-live__stat" title={stat.tip}>
                <dt>{stat.label}</dt>
                <dd>{stat.value}</dd>
              </div>
            ))}
          </dl>
          <StorageWarnings storage={storage} />
          <SegmentBars rows={rows} segments={segments} label={t('storage.size.barsLabel')} formatValue={f.bytes} />
          {measured ? (
            <p className="sb-an-storage__measured" title={storage?.measuredUtc ? fmt.dateTime(storage.measuredUtc) : undefined}>
              {measured}
            </p>
          ) : null}
        </div>
      </ChartFrame>
    </div>
  );
}

/** A group's retention for the table: days, kept until deleted, or the tiers'. */
function retentionText(t, f, group) {
  if (group.retentionDays === null || group.retentionDays === undefined) return group.category === 'Analytics' ? t('storage.retentionTiers') : '-';
  if (group.retentionDays === 0) return group.maxRows ? t('storage.retentionCapped', { rows: f.exact(group.maxRows) }) : t('storage.retentionForever');
  const days = f.days(group.retentionDays);
  return group.maxRows ? t('storage.retentionDaysCapped', { days, rows: f.exact(group.maxRows) }) : days;
}

/** The database size over the window, from the `DatabaseBytes` gauge (highest and last reading per bucket). */
export function StorageGrowthPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const result = useGauges(['DatabaseBytes']);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const points = data?.series?.[0]?.points ?? [];
  const series = [
    { key: 'max', label: t('storage.growth.max'), color: 'var(--color-chart-2)', dash: '', values: points.map((point) => gaugeValue(point, 'max')) },
    { key: 'min', label: t('storage.growth.min'), color: 'var(--color-chart-5)', dash: '6,3', values: points.map((point) => gaugeValue(point, 'min')) },
  ];
  const readings = series[0].values.filter((value) => value !== null);
  const lows = series[1].values.filter((value) => value !== null);
  const change = readings.length && lows.length ? readings[readings.length - 1] - lows[0] : null;
  const title = t('storage.growth.title');
  const summary = sentence(title, windowText, [
    readings.length ? t('storage.growth.summary', { value: f.bytes(readings[readings.length - 1]) }) : null,
    change !== null ? t(change >= 0 ? 'storage.growth.grew' : 'storage.growth.shrank', { value: f.bytes(Math.abs(change)) }) : null,
  ]);
  return (
    <TimeSeriesFrame
      id="an-70-growth"
      title={title}
      help={t('storage.growth.help')}
      kind="line"
      state={frameState(result, catalog, noReadings)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.bytes}
      summary={summary}
      emptyMessage={t('storage.growth.none')}
      exportName="storage-database-bytes"
    />
  );
}

/** The analytics tiers: rows, bytes, one bucket at the current rate, and the steady state at the retention. */
export function StorageTiersFrame({ result }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const tiers = Array.isArray(result.data?.tiers) ? result.data.tiers : [];
  const retention = (tier) => (tier.bucketMinutes === 1 ? t('storage.hours', { value: f.exact(tier.retentionHours), count: tier.retentionHours }) : f.days(tier.retentionHours / 24));
  const table = {
    columns: [
      { key: 'tier', label: t('storage.colTier'), render: (tier) => t(`storage.tiers.${tier.resolution}`, { defaultValue: tier.resolution }), csv: (tier) => tier.resolution },
      { key: 'retention', label: t('storage.colRetention'), render: retention, csv: (tier) => tier.retentionHours },
      { key: 'rows', label: t('storage.colRows'), render: (tier) => f.exact(tier.rows), csv: (tier) => tier.rows },
      { key: 'bytes', label: t('storage.colBytes'), render: (tier) => f.bytes(tier.bytes), csv: (tier) => tier.bytes },
      { key: 'perBucket', label: t('storage.colPerBucket'), render: (tier) => f.bytes(tier.bytesPerBucket), csv: (tier) => tier.bytesPerBucket },
      { key: 'projected', label: t('storage.colProjected'), render: (tier) => f.bytes(tier.projectedBytes), csv: (tier) => tier.projectedBytes },
    ],
    rows: tiers,
    rowKey: (tier) => tier.bucketMinutes,
  };
  // Rows stay in the data table and the CSV; five columns fit the half-width card without scrolling.
  const shown = table.columns.filter((column) => column.key !== 'rows');
  const largest = tiers.reduce((best, tier) => (!best || tier.projectedBytes > best.projectedBytes ? tier : best), null);
  const title = t('storage.tiersTitle');
  return (
    <div id="an-70-tiers" className="sb-an-slot" data-surface="storage-tiers">
      <ChartFrame
        title={title}
        help={t('storage.tiersHelp')}
        summary={largest ? t('storage.tiersSummary', { tier: t(`storage.tiers.${largest.resolution}`, { defaultValue: largest.resolution }), value: f.bytes(largest.projectedBytes) }) : ''}
        state={frameState(result, null, () => !tiers.length)}
        table={table}
        emptyMessage={t('storage.none')}
        exportName="storage-tiers"
      >
        <div className="sb-an-table-scroll">
          <table className="sb-an-ops-table sb-an-storage__tiers">
            <caption className="sr-only">{title}</caption>
            <thead>
              <tr>
                {shown.map((column) => (
                  <th key={column.key} scope="col">
                    {column.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {tiers.map((tier) => (
                <tr key={tier.bucketMinutes}>
                  {shown.map((column) => (
                    <td key={column.key}>{column.render(tier)}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </ChartFrame>
    </div>
  );
}

/** Each tip's change in words: "Analytics.CaptureClients from true to false". */
function tipChange(t, tip) {
  if (tip.currentValue === null || tip.currentValue === undefined) return t('storage.tips.changeTo', { setting: tip.setting, to: tip.suggestedValue });
  return t('storage.tips.change', { setting: tip.setting, from: tip.currentValue, to: tip.suggestedValue });
}

/** Ways to use less database, largest saving first, each with a link to where its setting is edited. */
export function StorageTipsFrame({ result }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const tips = Array.isArray(result.data?.tips) ? result.data.tips : [];
  const table = {
    columns: [
      { key: 'tip', label: t('storage.colTip'), render: (tip) => t(`storage.tips.names.${tip.tip}`, { defaultValue: tip.tip }), csv: (tip) => tip.tip },
      { key: 'setting', label: t('storage.colSetting'), render: (tip) => tipChange(t, tip), csv: (tip) => tip.setting },
      { key: 'suggested', label: t('storage.colSuggested'), render: (tip) => tip.suggestedValue, csv: (tip) => tip.suggestedValue },
      { key: 'savings', label: t('storage.colSavings'), render: (tip) => f.bytes(tip.savingsBytes), csv: (tip) => tip.savingsBytes },
      { key: 'percent', label: t('storage.colSavingsPercent'), render: (tip) => f.percentValue(tip.savingsPercent), csv: (tip) => tip.savingsPercent },
    ],
    rows: tips,
    rowKey: (tip) => tip.tip,
  };
  const total = tips.length ? tips[0] : null;
  const title = t('storage.tips.title');
  return (
    <div id="an-70-tips" className="sb-an-slot" data-surface="storage-tips">
      <ChartFrame
        title={title}
        help={t('storage.tips.help')}
        summary={total ? t('storage.tips.summary', { count: tips.length, total: f.exact(tips.length), name: t(`storage.tips.names.${total.tip}`, { defaultValue: total.tip }), value: f.bytes(total.savingsBytes) }) : ''}
        state={frameState(result, null, () => !tips.length)}
        table={table}
        emptyMessage={t('storage.tips.none')}
        exportName="storage-tips"
      >
        <ol className="sb-an-storage__tips">
          {tips.map((tip) => {
            const name = t(`storage.tips.names.${tip.tip}`, { defaultValue: tip.tip });
            const href = tipHref(tip);
            return (
              <li key={tip.tip} className="sb-an-storage__tip">
                <div className="sb-an-storage__tip-head">
                  <span className="sb-an-storage__tip-name">{name}</span>
                  <span className="sb-an-storage__tip-savings" title={t('storage.tips.savingsTip')}>
                    {t('storage.tips.savings', { value: f.bytes(tip.savingsBytes), percent: f.percentValue(tip.savingsPercent) })}
                  </span>
                </div>
                <p className="sb-an-storage__tip-text">{t(`storage.tips.text.${tip.tip}`, { defaultValue: '' })}</p>
                <div className="sb-an-storage__tip-foot">
                  <code className="sb-an-live__mono">{tipChange(t, tip)}</code>
                  <Link
                    className="sb-an-link"
                    to={href}
                    title={href.startsWith('/dashboard/settings') ? t('storage.tips.openSettingTip', { setting: tip.setting }) : t('storage.tips.openEndpointsTip')}
                    aria-label={t('storage.tips.openLabel', { name })}
                  >
                    {href.startsWith('/dashboard/settings') ? t('storage.tips.openSetting') : t('storage.tips.openEndpoints')}
                  </Link>
                </div>
              </li>
            );
          })}
        </ol>
      </ChartFrame>
    </div>
  );
}

/** AN-70 Storage. */
export default function StoragePanel() {
  const { t } = useTranslation();
  const result = useStorage();
  // The Overview's Database tile and storage attention items link here (#an-70).
  useScrollToHash(Boolean(result.data));
  return (
    <section id="an-70" className="sb-an-group" aria-labelledby="an-70-title">
      <h3 className="sb-an-group__title" id="an-70-title" title={t('storage.groupTip')}>
        {t('storage.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <StorageSizeFrame result={result} />
        <StorageGrowthPanel />
        <StorageTiersFrame result={result} />
        <StorageTipsFrame result={result} />
      </div>
    </section>
  );
}
