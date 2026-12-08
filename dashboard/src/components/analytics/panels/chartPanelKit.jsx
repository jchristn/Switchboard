// Helpers shared by the HTTP chart panels (Traffic, Protocols, Errors, Latency, Throughput): data hooks bound to
// the toolbar, conversions from the camelCased responses to chart input, the data tables behind each chart, the
// summary sentences the charts carry for screen readers, and the click-through every chart uses (AN-14).
// Modeled on PepperX `views/analytics/panelKit.jsx`.

import { useCallback } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { isReading } from '../chartKit';
import { FILTER_KEYS, OTHER_GROUP, styleForSeries } from '../../../utils/analytics';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import StackedAreaChart from '../StackedAreaChart';
import StackedBarChart from '../StackedBarChart';

/**
 * Load one analytics request ([ApiClient method, query]) for the toolbar's window. A null request is not
 * applicable to the filters and is not sent.
 */
export function useAnalyticsRequest(request) {
  return useAnalyticsData((client) => client[request[0]](request[1]), request ?? ['none'], { enabled: Boolean(request) });
}

/** Bucket start times (ms) of a series response, the open bucket's index, and the bucket width. */
export function seriesTimes(data, fallbackStepMs = 60000) {
  const points = data?.series?.[0]?.points ?? [];
  const stepMs = data?.bucketSeconds ? data.bucketSeconds * 1000 : fallbackStepMs;
  return {
    times: points.map((point) => new Date(point.bucketStartUtc).getTime()),
    openIndex: points.findIndex((point) => point.open),
    stepMs,
  };
}

/** Whether a series response holds no requests (or no samples, for a latency or counter metric). */
export function noRecords(data) {
  const series = data?.series ?? [];
  return (
    !series.length ||
    series.every((entry) =>
      entry.points.every((point) => !point.count && !point.latency?.count && !point.counterValue)
    )
  );
}

/** Catalog lists that give a group a stable color slot, so a listener, endpoint, or origin keeps its color. */
const CATALOG_LISTS = { listener: 'listeners', endpoint: 'endpoints', tcpendpoint: 'tcpEndpoints', origin: 'origins' };

/**
 * The display name of a group, with the listener type or the protocol name where one applies. The function also
 * carries `slotOf(dimension, value)`: the group's position in the catalog's list (or -1), which `groupSeries` uses
 * for its color, so an entity keeps its color across charts and refreshes whatever their ranking.
 */
export function useGroupLabel() {
  const { t } = useTranslation();
  const { catalog } = useAnalytics();
  const label = useCallback(
    (dimension, value) => {
      if (value === null || value === undefined || value === OTHER_GROUP) return t('analytics.panel.other');
      const key = String(dimension || '').toLowerCase();
      if (key === 'protocol' || key === 'clienthttpversion' || key === 'originprotocol') {
        return t(`analytics.protocols.${value}`, { defaultValue: value });
      }
      if (key === 'statusclass') return t(`analytics.statusClasses.${value}`, { defaultValue: value });
      if (key === 'listener') {
        const entry = (catalog?.listeners ?? []).find((listener) => listener.value === value);
        return entry ? t('analytics.filters.listenerOption', { id: value, type: t(`analytics.listenerTypes.${entry.type}`) }) : value;
      }
      return value;
    },
    [t, catalog]
  );
  label.slotOf = (dimension, value) => {
    const list = catalog?.[CATALOG_LISTS[String(dimension || '').toLowerCase()]];
    return list ? list.findIndex((entry) => entry.value === value) : -1;
  };
  return label;
}

/** Chart series from a grouped series response: one per group, colored by entity or position. */
export function groupSeries(data, valueOf, labelOf) {
  const used = new Set();
  return (data?.series ?? []).map((entry, index) => {
    const key = entry.other ? OTHER_GROUP : entry.value ?? entry.name;
    const catalogSlot = labelOf.slotOf ? labelOf.slotOf(entry.dimension, key) : -1;
    // A catalog slot past the palette, or one already taken, falls back to the series' position.
    const slot = catalogSlot >= 0 && catalogSlot < 8 && !used.has(catalogSlot) ? catalogSlot : index;
    used.add(slot);
    return {
      key,
      label: labelOf(entry.dimension, entry.other ? OTHER_GROUP : entry.value ?? entry.name),
      ...styleForSeries(key, slot),
      values: entry.points.map((point) => valueOf(point)),
    };
  });
}

/** Legend entries for chart series. */
export function legendOf(series, area = false) {
  return series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash, area }));
}

/**
 * The data table behind a time chart: one row per bucket, one column per series, values formatted for the
 * screen and raw for the CSV download. A gap shows as "no data" and is empty in the CSV.
 */
export function timeTable(times, series, format, t, fmt) {
  return {
    columns: [
      {
        key: 'time',
        label: t('analytics.panel.bucket'),
        render: (row) => fmt.dateTime(row.time),
        csv: (row) => new Date(row.time).toISOString(),
      },
      ...series.map((item) => ({
        key: item.key,
        label: item.label,
        align: 'right',
        unit: format.unit,
        render: (row) => (isReading(row.values[item.key]) ? format(row.values[item.key]) : t('analytics.chart.gap')),
        csv: (row) => (isReading(row.values[item.key]) ? row.values[item.key] : ''),
      })),
    ],
    rows: times.map((time, index) => ({
      id: time,
      time,
      values: Object.fromEntries(series.map((item) => [item.key, item.values[index]])),
    })),
    rowKey: (row) => row.id,
  };
}

/**
 * What a click on a bucket and a drag across buckets do (AN-14): a click (or Enter) opens the history tab for
 * the records the bucket counts, with its window, the toolbar's filters, and `selection` (a status filter, a
 * status class); a drag (or Space twice) zooms the whole view to a custom window. Also returns the link for the
 * whole window, which the frame shows as "Open in history".
 */
export function useBucketActions(times, stepMs, selection = {}) {
  const navigate = useNavigate();
  const { historyLinkFor, setWindow } = useAnalytics();
  const onSelect = useCallback(
    (index) => {
      const start = times[index];
      if (start === undefined) return;
      const href = historyLinkFor({ ...selection, fromMs: start, toMs: start + stepMs });
      if (href) navigate(href);
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [times, stepMs, historyLinkFor, navigate, JSON.stringify(selection)]
  );
  const onWindow = useCallback(
    (from, to) => {
      if (times[from] === undefined || times[to] === undefined) return;
      setWindow(times[from], times[to] + stepMs);
    },
    [times, stepMs, setWindow]
  );
  return { onSelect, onWindow, historyHref: historyLinkFor(selection) };
}

/** "the last day in 15-minute buckets" or "Dec 6 10:00 to Dec 6 11:00 in 1-minute buckets", for summaries. */
export function useWindowText() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { params, window: timeWindow } = useAnalytics();
  if (params.from && params.to) {
    return t('analytics.panel.windowCustom', {
      from: fmt.dateTime(timeWindow.fromMs),
      to: fmt.dateTime(timeWindow.toMs),
      minutes: timeWindow.bucketMinutes,
    });
  }
  return t('analytics.panel.windowPreset', { range: t(`analytics.panel.ranges.${params.range}`), minutes: timeWindow.bucketMinutes });
}

/** Summary sentence: "Title, window: part, part, part." */
export function sentence(title, windowText, parts) {
  const body = parts.filter(Boolean).join(', ');
  return body ? `${title}, ${windowText}: ${body}.` : `${title}, ${windowText}.`;
}

/**
 * The note for a chart when set toolbar filters do not apply to it (a connection setup kind has fewer
 * dimensions): "Not narrowed by Endpoint, Protocol."
 */
export function useIgnoredFilterNote(applies) {
  const { t } = useTranslation();
  const { params } = useAnalytics();
  const ignored = FILTER_KEYS.filter((key) => params[key] && !applies.includes(key)).map((key) => t(`analytics.filters.${key}`));
  return ignored.length ? t('analytics.panel.notNarrowed', { filters: ignored.join(', ') }) : null;
}

/** A segmented control in a chart frame's actions. */
export function ChartToggle({ label, options, value, onChange }) {
  return <Segmented size="sm" ariaLabel={label} title={label} options={options} value={value} onChange={onChange} />;
}

/** A compact select in a chart frame's actions ("Split by"). */
export function ChartSelect({ label, tip, options, value, onChange }) {
  return (
    <label className="sb-an-chart-select" title={tip}>
      <span className="sb-an-chart-select__label">{label}</span>
      <select className="sb-input" value={value} aria-label={label} onChange={(event) => onChange(event.target.value)}>
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </label>
  );
}

/** A checkbox in a chart frame's actions ("Include 404"). */
export function ChartCheck({ label, tip, checked, onChange }) {
  return (
    <label className="sb-an-chart-check" title={tip}>
      <input type="checkbox" checked={checked} onChange={(event) => onChange(event.target.checked)} />
      <span>{label}</span>
    </label>
  );
}

/**
 * Horizontal bars, one row per category, each split into up to a few segments (origin against Switchboard
 * responses). Every row is a link to its records in history (AN-14), so a bar is reachable and opens with the
 * keyboard; the values are printed beside each bar, so color never carries meaning alone.
 *
 * @param {{key:string,label:string,href:string|null,segments:{key:string,value:number}[],total:number,note?:string}[]} rows
 * @param {{key:string,label:string,color:string}[]} segments Segment definitions, in drawing order.
 */
export function SegmentBars({ rows, segments, label, formatValue, linkTip }) {
  const max = Math.max(1, ...rows.map((row) => row.total));
  return (
    <ul className="sb-an-bars" aria-label={label}>
      {rows.map((row) => {
        const text = segments
          .map((segment) => {
            const value = row.segments.find((entry) => entry.key === segment.key)?.value ?? 0;
            return value ? `${segment.label} ${formatValue(value)}` : null;
          })
          .filter(Boolean)
          .join(', ');
        const name = row.onSelect ? (
          <button type="button" className="sb-an-link sb-an-bars__name sb-an-bars__button" title={row.tip ?? linkTip} onClick={row.onSelect}>
            {row.label}
          </button>
        ) : row.href ? (
          <Link className="sb-an-link sb-an-bars__name" to={row.href} title={linkTip} data-testid="analytics-bar-link">
            {row.label}
          </Link>
        ) : (
          <span className="sb-an-bars__name">{row.label}</span>
        );
        return (
          <li key={row.key} className="sb-an-bars__row">
            {name}
            <span className="sb-an-bars__track" aria-hidden="true">
              {segments.map((segment) => {
                const value = row.segments.find((entry) => entry.key === segment.key)?.value ?? 0;
                if (!value) return null;
                return (
                  <span
                    key={segment.key}
                    className="sb-an-bars__fill"
                    style={{ width: `${Math.max(0.5, (value / max) * 100)}%`, background: segment.color }}
                  />
                );
              })}
            </span>
            <span className="sb-an-bars__value" title={text}>
              {formatValue(row.total)}
              {row.note ? <span className="sb-an-bars__note"> {row.note}</span> : null}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

const CHARTS = { area: StackedAreaChart, line: MultiLineChart, bar: StackedBarChart };

/**
 * A time chart in its frame, from already-built series: the loading, error, empty, and not-applicable states,
 * the legend, the data table and CSV, the summary sentence, the click-through on buckets and the frame's "Open in
 * history" link (AN-14), and drag to zoom. `kind` is `area` (stacked areas), `line` (lines with gaps), or `bar`
 * (stacked bars on the bucket grid). `more` ({ href, label, tip }) adds a footer link to the view with the detail.
 */
export function TimeSeriesFrame({
  id,
  title,
  help,
  kind,
  state,
  times,
  openIndex = -1,
  stepMs,
  series,
  format,
  summary,
  selection = {},
  actions = null,
  note = null,
  notApplicable = false,
  notApplicableMessage = null,
  emptyMessage = null,
  exportName,
  more = null,
  height = 280,
}) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { onSelect, onWindow, historyHref } = useBucketActions(times, stepMs, selection);
  const Chart = CHARTS[kind];
  return (
    <div id={id} className="sb-an-slot" data-surface={exportName}>
      <ChartFrame
        title={title}
        help={help}
        legend={legendOf(series, kind !== 'line')}
        summary={summary}
        state={state}
        table={timeTable(times, series, format, t, fmt)}
        actions={actions}
        note={note}
        notApplicable={notApplicable}
        notApplicableMessage={notApplicableMessage}
        emptyMessage={emptyMessage}
        exportName={exportName}
        historyHref={historyHref}
        more={more}
        height={height}
      >
        <Chart
          times={times}
          series={series}
          formatValue={format}
          onSelect={onSelect}
          onWindow={onWindow}
          ariaLabel={title}
          height={height}
          openIndex={openIndex}
        />
      </ChartFrame>
    </div>
  );
}
