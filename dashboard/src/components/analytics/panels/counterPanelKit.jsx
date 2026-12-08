// Charts over the named event counters (ANALYTICS.md "Counters", `series?metric=counter`), shared by the
// Resilience, Policies, and Errors views (wave B: AN-20, AN-21, AN-22, AN-23, AN-28, AN-30, AN-31, AN-34). A
// counter chart draws several counters over time, or the sum of them split by one of their dimensions; a counter
// bar list totals them per endpoint, origin, or listener. Each counter keeps only the toolbar filters on its own
// dimensions (others would be 400), and the chart says which filters it ignored. Modeled on the PepperX panel kit.


import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { COUNTER_DIMENSIONS, OTHER_GROUP, counterQuery, styleForSeries } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import { useCombined } from './LatencyPanels';
import {
  ChartSelect,
  ChartToggle,
  SegmentBars,
  TimeSeriesFrame,
  groupSeries,
  sentence,
  seriesTimes,
  useGroupLabel,
  useIgnoredFilterNote,
  useWindowText,
} from './chartPanelKit';

/** Dimensions a counter chart can be split by, in menu order. */
export const COUNTER_SPLITS = ['listener', 'endpoint', 'origin'];

/** The dimensions every listed counter has (the splits and bars they can share). */
export function sharedDimensions(counters) {
  return COUNTER_SPLITS.filter((dimension) => counters.every((name) => (COUNTER_DIMENSIONS[name] ?? []).includes(dimension)));
}

/** Toolbar filters a set of counters honors: the instance and the dimensions every one of them has. */
export function counterFilters(counters) {
  return ['instance', ...sharedDimensions(counters)];
}

/**
 * One counter series request per counter, by name: ungrouped, or grouped by `split` (top 8, the rest in
 * `(other)`). A counter without the split dimension is left out (null).
 */
export function counterRequests(params, counters, split = 'none', overrides = {}) {
  return Object.fromEntries(
    counters.map((name) => {
      if (split !== 'none' && !(COUNTER_DIMENSIONS[name] ?? []).includes(split)) return [name, null];
      const extra = split === 'none' ? overrides : { groupBy: split, top: 8, ...overrides };
      return [name, ['getAnalyticsSeries', counterQuery(params, name, extra)]];
    })
  );
}

/** A counter's value per bucket (0 for a bucket with no events; counters have no gaps). */
export function counterValues(data) {
  return (data?.series?.[0]?.points ?? []).map((point) => point.counterValue ?? 0);
}

/** A counter's total over the window. */
export function counterTotal(data) {
  return data?.totals?.counterValue ?? 0;
}

/**
 * Sum grouped counter answers into one series response shape: one group per value, its points the sum of every
 * counter's points for that value, ranked by total. Used to split several counters (timeouts of every kind) by
 * one dimension.
 */
export function sumGroups(answers) {
  const groups = new Map();
  let template = null;
  for (const data of answers) {
    for (const entry of data?.series ?? []) {
      if (!template) template = entry;
      const key = entry.other ? OTHER_GROUP : entry.value ?? entry.name;
      const group = groups.get(key) ?? { ...entry, value: entry.other ? null : entry.value, points: entry.points.map((point) => ({ ...point, counterValue: 0 })) };
      entry.points.forEach((point, index) => {
        if (group.points[index]) group.points[index].counterValue += point.counterValue ?? 0;
      });
      groups.set(key, group);
    }
  }
  const total = (group) => group.points.reduce((sum, point) => sum + point.counterValue, 0);
  const series = [...groups.values()]
    .filter((group) => total(group) > 0)
    .sort((a, b) => (a.other ? 1 : b.other ? -1 : total(b) - total(a)));
  return template ? { ...answers.find(Boolean), series } : null;
}

/**
 * Counter totals per group: one row per value of `dimension` across the counters' grouped answers, with each
 * counter's total as a segment, largest first and `(other)` last.
 */
export function groupRows(results, counters) {
  const rows = new Map();
  for (const name of counters) {
    for (const entry of results[name]?.data?.series ?? []) {
      const key = entry.other ? OTHER_GROUP : entry.value ?? entry.name;
      const value = entry.points.reduce((sum, point) => sum + (point.counterValue ?? 0), 0);
      if (!value) continue;
      const row = rows.get(key) ?? { key, dimension: entry.dimension, values: {}, total: 0 };
      row.values[name] = (row.values[name] ?? 0) + value;
      row.total += value;
      rows.set(key, row);
    }
  }
  return [...rows.values()].sort((a, b) => (a.key === OTHER_GROUP ? 1 : b.key === OTHER_GROUP ? -1 : b.total - a.total));
}

/**
 * A counter chart. `counters` lists { name, label, color? }; unsplit, it draws one series per counter (`kind`
 * `line` or `bar`); split, it draws the sum of the counters per group as stacked areas. `selection` narrows the
 * click-through to history (a status, say). `extraSummary(results)` adds parts to the summary sentence. `format`
 * formats values (counts by default; bytes for a byte counter).
 */
export function CounterChart({
  id,
  title,
  help,
  counters,
  kind = 'line',
  selection = {},
  emptyMessage,
  exportName,
  extraSummary = null,
  extraActions = null,
  splits = null,
  colors = null,
  format = null,
}) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const formatValue = format ?? f.count;
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const names = counters.map((counter) => counter.name);
  const available = splits ?? COUNTER_SPLITS.filter((dimension) => names.some((name) => (COUNTER_DIMENSIONS[name] ?? []).includes(dimension)));
  const [split, setSplit] = usePanelSetting(`${id}.split`, available, 'none');
  const { results, result } = useCombined(counterRequests(params, names, split));
  const answered = names.map((name) => results[name].data).filter(Boolean);
  const { times, openIndex, stepMs } = seriesTimes(answered[0], timeWindow.stepMs);
  const splitNames = names.filter((name) => split === 'none' || (COUNTER_DIMENSIONS[name] ?? []).includes(split));

  let series;
  if (split === 'none') {
    series = counters.map((counter, index) => ({
      key: counter.name,
      label: counter.label,
      ...(colors?.[counter.name] ? { color: colors[counter.name], dash: '' } : styleForSeries(counter.name, index)),
      values: counterValues(results[counter.name].data),
    }));
  } else {
    series = groupSeries(sumGroups(answered), (point) => point.counterValue ?? 0, labelOf);
  }
  const totals = Object.fromEntries(names.map((name) => [name, counterTotal(results[name].data)]));
  const sum = splitNames.reduce((total, name) => total + totals[name], 0);
  const ignored = useIgnoredFilterNote(counterFilters(splitNames));
  const leftOut = split === 'none' ? [] : counters.filter((counter) => !splitNames.includes(counter.name));
  const leftOutNote = leftOut.length ? t('analytics.counters.leftOut', { counters: leftOut.map((counter) => counter.label).join(', '), split: t(`analytics.filters.${split}`) }) : null;
  const note = [leftOutNote, ignored].filter(Boolean).join(' ') || null;

  const summary = sentence(title, windowText, [
    ...counters.map((counter) => `${counter.label} ${formatValue(totals[counter.name])}`),
    ...(extraSummary ? extraSummary(results, totals) : []),
  ]);

  const actions = (
    <>
      {extraActions}
      {available.length ? (
        <ChartSelect
          label={t('analytics.http.splitBy')}
          tip={t('analytics.counters.splitTip')}
          value={split}
          onChange={setSplit}
          options={['none', ...available].map((value) => ({ value, label: value === 'none' ? t('analytics.counters.byCounter') : t(`analytics.filters.${value}`) }))}
        />
      ) : null}
    </>
  );

  return (
    <TimeSeriesFrame
      id={id}
      title={title}
      help={help}
      kind={split === 'none' ? kind : 'area'}
      state={frameState(result, catalog, () => sum === 0)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={formatValue}
      summary={summary}
      selection={selection}
      actions={actions}
      note={note}
      emptyMessage={emptyMessage}
      exportName={exportName}
    />
  );
}

/**
 * Counter totals per endpoint, origin, or listener as horizontal bars, one segment per counter, each row a link
 * to the matching history (AN-14). `dimensions` lists the groupings offered; `format` formats values (counts by
 * default); `unlinked` lists values with no history to open (the management listener); `selectionOf(dimension,
 * value)` adds filters to one row's link (the TCP protocols for a TCP listener, so it opens TCP Sessions).
 */
export function CounterBars({ id, title, help, counters, dimensions, selection = {}, emptyMessage, exportName, format = null, unlinked = [], selectionOf = null }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const formatValue = format ?? ((value) => fmt.number(value));
  const { params, catalog, historyLinkFor } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const [dimension, setDimension] = usePanelSetting(`${id}.by`, dimensions, dimensions[0]);
  const names = counters.map((counter) => counter.name).filter((name) => (COUNTER_DIMENSIONS[name] ?? []).includes(dimension));
  const requests = Object.fromEntries(
    names.map((name) => [name, ['getAnalyticsSeries', counterQuery(params, name, { groupBy: dimension, top: 20 })]])
  );
  const { results, result } = useCombined(requests);
  const rows = groupRows(results, names);
  const shown = counters.filter((counter) => names.includes(counter.name));
  const segments = shown.map((counter, index) => ({ key: counter.name, label: counter.label, color: counter.color ?? styleForSeries(counter.name, index).color }));
  const total = rows.reduce((sum, row) => sum + row.total, 0);
  const nameOf = (row) => (row.key === OTHER_GROUP ? t('analytics.panel.other') : labelOf(dimension, row.key));
  const bars = rows.map((row) => ({
    key: row.key,
    label: nameOf(row),
    href: row.key === OTHER_GROUP || row.key === '(none)' || unlinked.includes(row.key) ? null : historyLinkFor({ ...selection, ...(selectionOf ? selectionOf(dimension, row.key) : {}), [dimension]: row.key }),
    total: row.total,
    note: total ? `(${f.share(row.total / total)})` : null,
    segments: shown.map((counter) => ({ key: counter.name, value: row.values[counter.name] ?? 0 })),
  }));
  const ignored = useIgnoredFilterNote(counterFilters(names));
  const summary = sentence(title, windowText, rows.slice(0, 5).map((row) => `${nameOf(row)} ${formatValue(row.total)}`));
  const table = {
    columns: [
      { key: 'label', label: t(`analytics.filters.${dimension}`) },
      ...shown.map((counter) => ({ key: counter.name, label: counter.label, align: 'right', render: (row) => formatValue(row.values[counter.name] ?? 0), csv: (row) => row.values[counter.name] ?? 0 })),
      { key: 'total', label: t('analytics.chart.total'), align: 'right', render: (row) => formatValue(row.total) },
    ],
    rows: rows.map((row) => ({ id: row.key, label: nameOf(row), values: row.values, total: row.total })),
    rowKey: (row) => row.id,
  };

  return (
    <div id={id} className="sb-an-slot" data-surface={exportName}>
      <ChartFrame
        title={title}
        help={help}
        legend={segments.map((segment) => ({ key: segment.key, label: segment.label, color: segment.color, area: true }))}
        summary={summary}
        state={frameState(result, catalog, () => total === 0)}
        table={table}
        note={ignored}
        emptyMessage={emptyMessage}
        exportName={exportName}
        historyHref={historyLinkFor(selection)}
        actions={
          dimensions.length > 1 ? (
            <ChartToggle
              label={t('analytics.counters.groupBy')}
              value={dimension}
              onChange={setDimension}
              options={dimensions.map((value) => ({ value, label: t(`analytics.filters.${value}`), title: t('analytics.counters.groupByTip', { dimension: t(`analytics.filters.${value}`) }) }))}
            />
          ) : null
        }
      >
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={format ?? f.count} linkTip={t('analytics.counters.linkTip')} />
      </ChartFrame>
    </div>
  );
}
