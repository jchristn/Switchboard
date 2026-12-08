import { useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import Segmented from './Segmented';
import { Refresh } from './Icons';
import ShareMenu from '../analytics/ShareMenu';
import { useChartShare, useWindowFooter } from '../../hooks/useChartShare';
import { formatNumber, formatDateTime, formatPercent } from '../../i18n/formatters';
import './ActivityChart.css';
import Tooltip from './Tooltip';

export const TIME_RANGES = {
  hour: { labelKey: 'chart.rangeHour', windowMs: 3600000, bucketMs: 60000, buckets: 60 },
  day: { labelKey: 'chart.rangeDay', windowMs: 86400000, bucketMs: 900000, buckets: 96 },
  week: { labelKey: 'chart.rangeWeek', windowMs: 604800000, bucketMs: 7200000, buckets: 84 },
  month: { labelKey: 'chart.rangeMonth', windowMs: 2592000000, bucketMs: 21600000, buckets: 120 },
};

// The exact /history/timeseries window for a range, aligned to the chart's bucket grid so every server
// bucket maps 1:1 onto a chart bucket. Every view that shows the activity chart (or numbers that must
// agree with it) must query with this window and pass the same nowMs to the chart.
export function rangeWindow(rangeId, nowMs = Date.now()) {
  const range = TIME_RANGES[rangeId] || TIME_RANGES.hour;
  const endStart = Math.floor(nowMs / range.bucketMs) * range.bucketMs;
  const startMs = endStart - (range.buckets - 1) * range.bucketMs;
  return {
    startMs,
    endMs: nowMs,
    start: new Date(startMs).toISOString(),
    end: new Date(nowMs).toISOString(),
    intervalMinutes: Math.max(1, Math.round(range.bucketMs / 60000)),
  };
}

// A zero-filled skeleton of buckets aligned to the range's grid, ending at nowMs.
export function generateBuckets(rangeId, nowMs = Date.now()) {
  const range = TIME_RANGES[rangeId] || TIME_RANGES.hour;
  const { bucketMs, buckets } = range;
  const endStart = Math.floor(nowMs / bucketMs) * bucketMs;
  const startStart = endStart - (buckets - 1) * bucketMs;
  const out = [];
  for (let i = 0; i < buckets; i += 1) {
    const startMs = startStart + i * bucketMs;
    out.push({
      bucketStartUtc: new Date(startMs).toISOString(),
      startMs,
      total: 0,
      success: 0,
      failure: 0,
    });
  }
  return out;
}

// Overlay server buckets onto a skeleton by flooring each server bucket's start to
// the skeleton's grid and accumulating counts. `keys` names extra per-bucket counts (the chart's
// `series`) that are accumulated the same way.
export function mergeBuckets(skeleton, serverBuckets, keys = []) {
  if (!Array.isArray(skeleton) || skeleton.length === 0) return skeleton || [];
  const list = Array.isArray(serverBuckets) ? serverBuckets : [];
  const firstMs = Date.parse(skeleton[0].bucketStartUtc);
  const bucketMs =
    skeleton.length >= 2 ? Date.parse(skeleton[1].bucketStartUtc) - firstMs : 60000;

  const merged = skeleton.map((b) => ({
    ...b,
    startMs: b.startMs != null ? b.startMs : Date.parse(b.bucketStartUtc),
    total: b.total || 0,
    success: b.success || 0,
    failure: b.failure || 0,
    ...Object.fromEntries(keys.map((k) => [k, b[k] || 0])),
  }));

  const indexByMs = new Map();
  merged.forEach((b, i) => indexByMs.set(b.startMs, i));

  for (const sb of list) {
    if (!sb || sb.bucketStartUtc == null) continue;
    const raw = Date.parse(sb.bucketStartUtc);
    if (Number.isNaN(raw)) continue;
    const floored = Math.floor(raw / bucketMs) * bucketMs;
    const idx = indexByMs.get(floored);
    if (idx == null) continue;
    const success = sb.success != null ? sb.success : (sb.total || 0) - (sb.failure || 0);
    const failure = sb.failure != null ? sb.failure : 0;
    const total = sb.total != null ? sb.total : success + failure;
    merged[idx].success += Math.max(0, success);
    merged[idx].failure += Math.max(0, failure);
    merged[idx].total += Math.max(0, total);
    for (const k of keys) merged[idx][k] += Math.max(0, Number(sb[k]) || 0);
  }

  return merged;
}

// The plot area is 360 viewBox units tall (twice the original 180); the SVG keeps width 100% and
// height auto, so the chart scales with its container at a fixed aspect ratio.
const VIEW_W = 1000;
const VIEW_H = 400;
const PAD_LEFT = 44;
const PAD_RIGHT = 12;
const PAD_TOP = 12;
const PAD_BOTTOM = 28;
const PLOT_W = VIEW_W - PAD_LEFT - PAD_RIGHT;
const PLOT_H = VIEW_H - PAD_TOP - PAD_BOTTOM;
const Y_GRID_LINES = 4;

// Everything the hover tooltip says about one bucket. Pure so it can be unit tested.
export function describeBucket(bucket, rangeId, nowMs = Date.now()) {
  const range = TIME_RANGES[rangeId] || TIME_RANGES.hour;
  const startMs = bucket.startMs != null ? bucket.startMs : Date.parse(bucket.bucketStartUtc);
  const endMs = startMs + range.bucketMs;
  const total = bucket.total || 0;
  const success = bucket.success || 0;
  const failure = bucket.failure || 0;
  return {
    startMs,
    endMs,
    inProgress: endMs > nowMs,
    total,
    success,
    failure,
    successRate: total > 0 ? (success / total) * 100 : null,
    failureRate: total > 0 ? (failure / total) * 100 : null,
    perMinute: total / Math.max(1, range.bucketMs / 60000),
  };
}

// Keep the hover card on screen: flip it to the left / above the cursor near the viewport edges.
function tooltipPosition(x, y) {
  const w = typeof window !== 'undefined' ? window.innerWidth : 1024;
  const h = typeof window !== 'undefined' ? window.innerHeight : 768;
  const style = {};
  if (x + 14 + 300 > w) style.right = Math.max(8, w - x + 14);
  else style.left = x + 14;
  if (y + 14 + 180 > h) style.bottom = Math.max(8, h - y + 14);
  else style.top = y + 14;
  return style;
}

/**
 * The data table behind the chart, for its CSV: one row per bucket with its start time (UTC) and either each
 * series' count or the success and failure counts, then the total.
 */
export function activityTable(buckets, series, t) {
  const counts = series
    ? series.map((s) => ({ key: s.key, label: typeof s.label === 'string' ? s.label : s.key }))
    : [
        { key: 'success', label: t('chart.success') },
        { key: 'failure', label: t('chart.failure') },
      ];
  return {
    columns: [
      { key: 'time', label: t('analytics.panel.bucket'), unit: 'utc', csv: (row) => new Date(row.startMs).toISOString() },
      ...counts.map((column) => ({ ...column, unit: 'count', csv: (row) => Number(row[column.key]) || 0 })),
      { key: 'total', label: t('analytics.chart.total'), unit: 'count', csv: (row) => row.total || 0 },
    ],
    rows: buckets,
  };
}

function bucketMinutes(rangeId) {
  return Math.round((TIME_RANGES[rangeId] || TIME_RANGES.hour).bucketMs / 60000);
}

function labelFormatFor(rangeId) {
  if (rangeId === 'hour') return { hour: '2-digit', minute: '2-digit' };
  if (rangeId === 'day') return { hour: '2-digit', minute: '2-digit' };
  return { month: 'short', day: 'numeric' };
}

// Hand-rolled stacked success/failure bar chart (no charting library). With `series` (a list of
// { key, label, color, tip }), each bar stacks those per-bucket counts instead, first entry at the bottom,
// and the legend and hover card list them; without it the chart is the success/failure chart.
export default function ActivityChart({
  data,
  rangeId = 'hour',
  onRangeChange,
  onBucketClick,
  onRefresh,
  loading = false,
  autoRefresh = false,
  onToggleAutoRefresh,
  title,
  nowMs,
  series,
  exportName = 'activity',
}) {
  const { t } = useTranslation();
  const seriesList = Array.isArray(series) && series.length > 0 ? series : null;
  const seriesKeys = useMemo(() => (seriesList ? seriesList.map((s) => s.key) : []), [seriesList]);
  const [tooltip, setTooltip] = useState(null);
  const svgRef = useRef(null);
  const rootRef = useRef(null);

  const buckets = useMemo(() => {
    const serverBuckets = Array.isArray(data)
      ? data
      : (data && (data.buckets || data.series)) || [];
    const skeleton = generateBuckets(rangeId, nowMs || Date.now());
    return mergeBuckets(skeleton, serverBuckets, seriesKeys);
  }, [data, rangeId, nowMs, seriesKeys]);

  const maxTotal = useMemo(
    () => Math.max(1, ...buckets.map((b) => b.total || 0)),
    [buckets]
  );

  // Whole-number, evenly spaced Y-axis ticks. A "nice" integer step is chosen from the data max,
  // then the axis maximum is rounded up to a whole multiple of that step so every tick — including
  // the topmost — sits on the same even grid (0, step, 2*step, ... axisMax). Bars are scaled against
  // axisMax so their heights match the gridlines.
  const { axisMax, yTicks } = useMemo(() => {
    const raw = maxTotal / Math.max(1, Y_GRID_LINES);
    let step;
    if (raw <= 1) {
      step = 1;
    } else {
      const pow = Math.pow(10, Math.floor(Math.log10(raw)));
      const norm = raw / pow;
      const nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
      step = Math.max(1, Math.round(nice * pow));
    }
    const max = Math.max(step, Math.ceil(maxTotal / step) * step);
    const ticks = [];
    for (let v = 0; v <= max + 1e-9; v += step) ticks.push(Math.round(v));
    return { axisMax: max, yTicks: ticks };
  }, [maxTotal]);

  const allZero = useMemo(() => buckets.every((b) => (b.total || 0) === 0), [buckets]);

  const rangeOptions = Object.entries(TIME_RANGES).map(([id, cfg]) => ({
    value: id,
    label: t(cfg.labelKey),
    title: t(`${cfg.labelKey}Tip`, { buckets: cfg.buckets, minutes: Math.round(cfg.bucketMs / 60000) }),
  }));
  const chartTitle = title || t('chart.title');
  const totals = buckets.reduce(
    (acc, b) => {
      acc.total += b.total || 0;
      acc.success += b.success || 0;
      acc.failure += b.failure || 0;
      for (const k of seriesKeys) acc[k] = (acc[k] || 0) + (b[k] || 0);
      return acc;
    },
    { total: 0, success: 0, failure: 0 }
  );

  const barSlot = PLOT_W / buckets.length;
  const barWidth = Math.max(1, barSlot * 0.7);
  const labelEvery = Math.max(1, Math.ceil(buckets.length / 8));

  const yFor = (value) => PAD_TOP + PLOT_H - (value / axisMax) * PLOT_H;

  const effectiveNow = nowMs || Date.now();
  const showTooltip = (e, bucket) => {
    setTooltip({
      x: e.clientX,
      y: e.clientY,
      bucket,
    });
  };

  const labelFmt = labelFormatFor(rangeId);

  const span = rangeWindow(rangeId, effectiveNow);
  const footer = useWindowFooter(span.startMs, span.endMs);
  const shareItems = useChartShare({
    rootRef,
    table: activityTable(buckets, seriesList, t),
    exportName,
    footer,
    stampMs: span.endMs,
  });
  const shareName = typeof chartTitle === 'string' ? t('analytics.share.chartLabel', { title: chartTitle }) : t('analytics.share.label');

  return (
    <div className="sb-chart" ref={rootRef}>
      <div className="sb-chart__header">
        <div
          className="sb-chart__title"
          title={
            seriesList
              ? t('chart.seriesTitleTip', {
                  minutes: bucketMinutes(rangeId),
                  buckets: buckets.length,
                  total: formatNumber(totals.total),
                })
              : t('chart.titleTip', {
                  minutes: bucketMinutes(rangeId),
                  buckets: buckets.length,
                  total: formatNumber(totals.total),
                  success: formatNumber(totals.success),
                  failure: formatNumber(totals.failure),
                })
          }
        >
          {chartTitle}
        </div>
        <div className="sb-chart__controls">
          <Segmented
            size="sm"
            options={rangeOptions}
            value={rangeId}
            onChange={onRangeChange}
            ariaLabel={t('chart.rangeLabel')}
            title={t('chart.rangeTip')}
          />
          {onToggleAutoRefresh && (
            <button
              type="button"
              className={`sb-chart__toggle ${autoRefresh ? 'sb-chart__toggle--on' : ''}`.trim()}
              role="switch"
              aria-checked={autoRefresh}
              onClick={() => onToggleAutoRefresh(!autoRefresh)}
              title={autoRefresh ? t('chart.autoRefreshOnTip') : t('chart.autoRefreshOffTip')}
            >
              <span className="sb-chart__toggle-track" aria-hidden="true">
                <span className="sb-chart__toggle-thumb" />
              </span>
              <span className="sb-chart__toggle-label">{t('chart.autoRefresh')}</span>
            </button>
          )}
          {onRefresh && (
            <Tooltip tip={loading ? t('chart.refreshingTip') : t('chart.refreshTip')}>
              <button
                type="button"
                className={`sb-chart__refresh ${loading ? 'sb-chart__refresh--spin' : ''}`.trim()}
                onClick={onRefresh}
                aria-label={t('common.refresh')}
                disabled={loading}
              >
                <Refresh size={16} />
              </button>
            </Tooltip>
          )}
          {!loading ? (
            <ShareMenu items={shareItems} label={shareName} tip={t('analytics.share.chartTip')} buttonClassName="sb-chart__refresh sb-chart__share" />
          ) : null}
        </div>
      </div>

      <div className="sb-chart__plot" aria-busy={loading}>
        <svg
          ref={svgRef}
          viewBox={`0 0 ${VIEW_W} ${VIEW_H}`}
          width="100%"
          className="sb-chart__svg"
          role="img"
          aria-label={typeof chartTitle === 'string' ? chartTitle : t('chart.title')}
        >
          {/* y axis caption: hover explains the scale */}
          <g className="sb-chart__axis" data-testid="chart-y-axis">
            <title>
              {t(seriesList ? 'chart.seriesYAxisTip' : 'chart.yAxisTip', { minutes: bucketMinutes(rangeId), max: formatNumber(axisMax) })}
            </title>
            <rect x={0} y={PAD_TOP} width={PAD_LEFT - 2} height={PLOT_H} fill="transparent" />
          </g>
          {/* y grid lines + labels */}
          {yTicks.map((value) => {
            const y = yFor(value);
            return (
              <g key={`grid-${value}`}>
                <line
                  x1={PAD_LEFT}
                  x2={VIEW_W - PAD_RIGHT}
                  y1={y}
                  y2={y}
                  stroke="var(--color-chart-grid)"
                  strokeWidth="1"
                />
                <text
                  x={PAD_LEFT - 6}
                  y={y + 3}
                  textAnchor="end"
                  className="sb-chart__axis-text"
                >
                  <title>
                    {t(seriesList ? 'chart.seriesYTickTip' : 'chart.yTickTip', {
                      value: formatNumber(Math.round(value)),
                      minutes: bucketMinutes(rangeId),
                    })}
                  </title>
                  {formatNumber(Math.round(value))}
                </text>
              </g>
            );
          })}

          {/* bars */}
          {buckets.map((b, i) => {
            const x = PAD_LEFT + i * barSlot + (barSlot - barWidth) / 2;
            const failure = b.failure || 0;
            const success = b.success || 0;
            const failH = (failure / axisMax) * PLOT_H;
            const succH = (success / axisMax) * PLOT_H;
            const baseY = PAD_TOP + PLOT_H;
            const failY = baseY - failH;
            const succY = failY - succH;
            const total = b.total || 0;
            return (
              <g
                key={b.bucketStartUtc}
                className="sb-chart__bar-group"
                data-testid="chart-bucket"
                aria-label={
                  seriesList
                    ? t('chart.seriesBucketAria', { time: formatDateTime(b.bucketStartUtc), total: formatNumber(total) })
                    : t('chart.bucketAria', {
                        time: formatDateTime(b.bucketStartUtc),
                        total: formatNumber(total),
                        failure: formatNumber(failure),
                      })
                }
                onMouseEnter={(e) => showTooltip(e, b)}
                onMouseMove={(e) => showTooltip(e, b)}
                onMouseLeave={() => setTooltip(null)}
                onClick={() => onBucketClick?.(b)}
                style={{ cursor: onBucketClick ? 'pointer' : 'default' }}
              >
                {/* invisible hit area covering the full column height */}
                <rect
                  x={PAD_LEFT + i * barSlot}
                  y={PAD_TOP}
                  width={barSlot}
                  height={PLOT_H}
                  fill="transparent"
                />
                {seriesList &&
                  stackSeries(seriesList, b).map((seg) => (
                    <rect
                      key={seg.key}
                      className="sb-chart__segment"
                      x={x}
                      y={baseY - ((seg.offset + seg.value) / axisMax) * PLOT_H}
                      width={barWidth}
                      height={Math.max(0, (seg.value / axisMax) * PLOT_H)}
                      fill={seg.color}
                      rx="1"
                    />
                  ))}
                {!seriesList && failure > 0 && (
                  <rect
                    x={x}
                    y={failY}
                    width={barWidth}
                    height={Math.max(0, failH)}
                    fill="var(--color-danger)"
                    rx="1"
                  />
                )}
                {!seriesList && success > 0 && (
                  <rect
                    x={x}
                    y={succY}
                    width={barWidth}
                    height={Math.max(0, succH)}
                    fill="var(--color-success)"
                    rx="1"
                  />
                )}
                {total === 0 && (
                  <rect
                    x={x}
                    y={baseY - 1}
                    width={barWidth}
                    height={1}
                    fill="var(--color-chart-grid)"
                  />
                )}
              </g>
            );
          })}

          {/* x axis labels (thinned) */}
          {buckets.map((b, i) => {
            if (i % labelEvery !== 0) return null;
            const x = PAD_LEFT + i * barSlot + barSlot / 2;
            return (
              <text
                key={`xlabel-${b.bucketStartUtc}`}
                x={x}
                y={VIEW_H - 8}
                textAnchor="middle"
                className="sb-chart__axis-text"
              >
                <title>{t('chart.xTickTip', { time: formatDateTime(b.bucketStartUtc), minutes: bucketMinutes(rangeId) })}</title>
                {formatDateTime(b.bucketStartUtc, undefined, labelFmt)}
              </text>
            );
          })}
        </svg>

        {allZero && !loading && (
          <div className="sb-chart__nodata" title={t(seriesList ? 'chart.seriesNoDataTip' : 'chart.noDataTip')}>
            {t('chart.noData')}
          </div>
        )}

        {loading && (
          <div
            className="sb-chart__loading"
            role="status"
            aria-live="polite"
            title={t(seriesList ? 'chart.seriesLoadingTip' : 'chart.loadingTip')}
          >
            <span className="sb-chart__spinner" aria-hidden="true" />
            <span>{t('common.loading')}</span>
          </div>
        )}
      </div>

      <div className="sb-chart__legend">
        {seriesList &&
          seriesList.map((s) => (
            <span
              key={s.key}
              className="sb-chart__legend-item"
              title={t('chart.seriesLegendTip', {
                description: s.tip || s.label,
                count: formatNumber(totals[s.key] || 0),
                rate: formatPercent(totals.total ? ((totals[s.key] || 0) / totals.total) * 100 : null),
              })}
            >
              <span className="sb-chart__swatch" style={{ background: s.color }} aria-hidden="true" />
              {s.label}
            </span>
          ))}
        {!seriesList && (
          <>
            <span
              className="sb-chart__legend-item"
              title={t('chart.successLegendTip', {
                count: formatNumber(totals.success),
                rate: formatPercent(totals.total ? (totals.success / totals.total) * 100 : null),
              })}
            >
              <span className="sb-chart__swatch" style={{ background: 'var(--color-success)' }} aria-hidden="true" />
              {t('chart.success')}
            </span>
            <span
              className="sb-chart__legend-item"
              title={t('chart.failureLegendTip', {
                count: formatNumber(totals.failure),
                rate: formatPercent(totals.total ? (totals.failure / totals.total) * 100 : null),
              })}
            >
              <span className="sb-chart__swatch" style={{ background: 'var(--color-danger)' }} aria-hidden="true" />
              {t('chart.failure')}
            </span>
          </>
        )}
      </div>

      {tooltip &&
        createPortal(
          <div
            className="sb-chart__tooltip"
            style={tooltipPosition(tooltip.x, tooltip.y)}
            role="tooltip"
          >
            {seriesList ? (
              <SeriesTooltip
                info={describeBucket(tooltip.bucket, rangeId, effectiveNow)}
                bucket={tooltip.bucket}
                series={seriesList}
                clickable={!!onBucketClick}
              />
            ) : (
              <BucketTooltip
                info={describeBucket(tooltip.bucket, rangeId, effectiveNow)}
                clickable={!!onBucketClick}
              />
            )}
          </div>,
          document.body
        )}
    </div>
  );
}

// The stacked segments of one bar in series mode: each series' count and the count stacked below it.
export function stackSeries(series, bucket) {
  let offset = 0;
  const out = [];
  for (const s of series) {
    const value = Math.max(0, Number(bucket?.[s.key]) || 0);
    if (value > 0) out.push({ key: s.key, color: s.color, value, offset });
    offset += value;
  }
  return out;
}

function SeriesTooltip({ info, bucket, series, clickable }) {
  const { t } = useTranslation();
  return (
    <div className="sb-chart__tip">
      <div className="sb-chart__tip-time">
        {t('chart.tipRange', { start: formatDateTime(info.startMs), end: formatDateTime(info.endMs) })}
        {info.inProgress && <span className="sb-chart__tip-note"> {t('chart.tipInProgress')}</span>}
      </div>
      <div className="sb-chart__tip-row">
        <span>{t('chart.seriesTipTotal')}</span>
        <strong>{formatNumber(info.total)}</strong>
      </div>
      {series.map((s) => {
        const value = Number(bucket?.[s.key]) || 0;
        return (
          <div className="sb-chart__tip-row" key={s.key}>
            <span>
              <span className="sb-chart__swatch sb-chart__swatch--sm" style={{ background: s.color }} aria-hidden="true" />
              {s.label}
            </span>
            <strong>
              {formatNumber(value)} ({formatPercent(info.total > 0 ? (value / info.total) * 100 : null)})
            </strong>
          </div>
        );
      })}
      <div className="sb-chart__tip-row">
        <span>{t('chart.seriesTipPerMinute')}</span>
        <strong>{formatNumber(info.perMinute, undefined, { maximumFractionDigits: 1 })}</strong>
      </div>
      {clickable && <div className="sb-chart__tip-hint">{t('chart.seriesTipClick')}</div>}
    </div>
  );
}

SeriesTooltip.propTypes = {
  info: PropTypes.object.isRequired,
  bucket: PropTypes.object.isRequired,
  series: PropTypes.array.isRequired,
  clickable: PropTypes.bool,
};

function BucketTooltip({ info, clickable }) {
  const { t } = useTranslation();
  return (
    <div className="sb-chart__tip">
      <div className="sb-chart__tip-time">
        {t('chart.tipRange', { start: formatDateTime(info.startMs), end: formatDateTime(info.endMs) })}
        {info.inProgress && <span className="sb-chart__tip-note"> {t('chart.tipInProgress')}</span>}
      </div>
      <div className="sb-chart__tip-row">
        <span>{t('chart.tipTotal')}</span>
        <strong>{formatNumber(info.total)}</strong>
      </div>
      <div className="sb-chart__tip-row">
        <span>
          <span className="sb-chart__swatch sb-chart__swatch--sm" style={{ background: 'var(--color-success)' }} aria-hidden="true" />
          {t('chart.tipSuccess')}
        </span>
        <strong>
          {formatNumber(info.success)} ({formatPercent(info.successRate)})
        </strong>
      </div>
      <div className="sb-chart__tip-row">
        <span>
          <span className="sb-chart__swatch sb-chart__swatch--sm" style={{ background: 'var(--color-danger)' }} aria-hidden="true" />
          {t('chart.tipFailure')}
        </span>
        <strong>
          {formatNumber(info.failure)} ({formatPercent(info.failureRate)})
        </strong>
      </div>
      <div className="sb-chart__tip-row">
        <span>{t('chart.tipPerMinute')}</span>
        <strong>{formatNumber(info.perMinute, undefined, { maximumFractionDigits: 1 })}</strong>
      </div>
      <div className="sb-chart__tip-hint">{t('chart.tipColors')}</div>
      {clickable && <div className="sb-chart__tip-hint">{t('chart.tipClick')}</div>}
    </div>
  );
}

BucketTooltip.propTypes = {
  info: PropTypes.object.isRequired,
  clickable: PropTypes.bool,
};

ActivityChart.propTypes = {
  data: PropTypes.oneOfType([PropTypes.array, PropTypes.object]),
  rangeId: PropTypes.oneOf(Object.keys(TIME_RANGES)),
  onRangeChange: PropTypes.func,
  onBucketClick: PropTypes.func,
  onRefresh: PropTypes.func,
  loading: PropTypes.bool,
  autoRefresh: PropTypes.bool,
  onToggleAutoRefresh: PropTypes.func,
  title: PropTypes.node,
  nowMs: PropTypes.number,
  exportName: PropTypes.string,
  series: PropTypes.arrayOf(
    PropTypes.shape({
      key: PropTypes.string.isRequired,
      label: PropTypes.node.isRequired,
      color: PropTypes.string.isRequired,
      tip: PropTypes.string,
    })
  ),
};
