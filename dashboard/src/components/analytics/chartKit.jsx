// Shared pieces of the Analytics charts: geometry, axis ticks, and the keyboard, pointer, and tooltip layer.
// Modeled on PepperX `components/analytics/chartKit.jsx`.
//
// Every chart is hand-rolled SVG like ActivityChart (FRONTEND_ARCHITECTURE.md: no chart library), with colors
// only from theme tokens. The coordinate space is the chart's measured width in pixels (a ResizeObserver), so
// labels keep their size on a phone and the chart never scrolls sideways; before the first measurement (and in
// tests) it is WIDTH wide and scales.
//
// ChartCanvas makes each bucket a focusable column with a roving tabIndex: Left/Right/Home/End move between
// buckets, Enter opens the bucket (click-through, AN-14), Space marks the start and then the end of a custom
// window, and an HTML tooltip with role="tooltip" describes the bucket. With a mouse, a click opens the bucket
// and a drag across buckets selects a custom window. Nothing depends on a mouse or on color alone.

import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';

export const WIDTH = 1000;
export const PAD = { top: 14, right: 16, bottom: 26, left: 64 };

export function plotBox(height, width = WIDTH) {
  return {
    left: PAD.left,
    right: width - PAD.right,
    top: PAD.top,
    bottom: height - PAD.bottom,
    width: width - PAD.left - PAD.right,
    height: height - PAD.top - PAD.bottom,
  };
}

/**
 * A "nice" axis ceiling with four or five ticks (1, 2, 2.5, or 5 times a power of ten). With `integer` (a count
 * series) the step is a whole number of at least 1, so a chart that peaks at 1 reads 0 and 1 instead of repeating
 * rounded labels (0, 0, 1, 1, 1).
 */
export function niceTicks(maximum, count = 4, { integer = false } = {}) {
  const max = Number.isFinite(maximum) && maximum > 0 ? maximum : 1;
  const raw = max / count;
  const power = 10 ** Math.floor(Math.log10(raw));
  const fits = (candidate) => candidate >= raw && (!integer || (candidate >= 1 && Number.isInteger(Number(candidate.toPrecision(12)))));
  const fallback = integer ? Math.max(1, Math.ceil(raw)) : raw;
  const step = Number(([1, 2, 2.5, 5, 10].map((factor) => factor * power).find(fits) ?? fallback).toPrecision(12));
  const ceiling = Math.ceil(max / step - 1e-9) * step;
  const ticks = [];
  for (let value = 0; value <= ceiling + step / 2; value += step) ticks.push(Number(value.toPrecision(12)));
  return { ceiling: ceiling || step, ticks };
}

/** Axis label for a bucket time: time of day for windows up to two days, date and time past that. */
export function useTimeLabel(times) {
  const fmt = useFormatters();
  const span = times.length > 1 ? times[times.length - 1] - times[0] : 0;
  const compound = span > 48 * 3600000;
  return (time) =>
    compound
      ? fmt.dateTime(time, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })
      : fmt.dateTime(time, { hour: '2-digit', minute: '2-digit' });
}

/**
 * Which bucket indexes get an axis label. Thinned from the width of a real label rather than a guess, because
 * label width varies a lot across locales (ActivityChart does the same).
 */
export function labelInterval(count, sampleLabel, plotWidth) {
  const estimatedPx = String(sampleLabel).length * 6.2 + 18;
  return Math.max(1, Math.ceil(count / Math.max(1, Math.floor(plotWidth / estimatedPx))));
}

/** A path through points, broken at nulls so a gap is drawn as a gap rather than a line to zero. */
export function linePath(values, x, y) {
  let path = '';
  let pen = false;
  values.forEach((value, index) => {
    if (value === null || value === undefined || !Number.isFinite(value)) {
      pen = false;
      return;
    }
    path += `${pen ? 'L' : 'M'}${x(index).toFixed(1)},${y(value).toFixed(1)} `;
    pen = true;
  });
  return path.trim();
}

/** Contiguous runs of indexes where `present(index)` holds, as [first, last] pairs. */
export function runs(count, present) {
  const out = [];
  let start = null;
  for (let index = 0; index <= count; index += 1) {
    const here = index < count && present(index);
    if (here && start === null) start = index;
    if (!here && start !== null) {
      out.push([start, index - 1]);
      start = null;
    }
  }
  return out;
}

/** Whether every reading is a whole number (a count series), which asks for integer axis ticks. */
export function allIntegers(values) {
  return values.every((value) => !isReading(value) || Number.isInteger(value));
}

/** Whether a value is a reading (not a gap). */
export function isReading(value) {
  return value !== null && value !== undefined && Number.isFinite(value);
}

/**
 * The SVG frame with axes, focusable bucket columns, drag selection, and the tooltip.
 *
 * @param {number} count Number of buckets.
 * @param {(index:number) => {title:string, rows:string[]}} describe Text for a bucket's tooltip and label.
 * @param {(index:number) => void} [onSelect] Enter or click on a bucket (click-through).
 * @param {(from:number, to:number) => void} [onWindow] A drag, or Space twice, across buckets (inclusive indexes).
 */
export function ChartCanvas({
  height,
  count,
  times = [],
  yTicks = [],
  yCeiling = 1,
  formatY = String,
  describe,
  onSelect = null,
  onWindow = null,
  ariaLabel,
  children,
  xLabels = null,
  columnX = null,
  columnWidthOf = null,
}) {
  const { t } = useTranslation();
  const svgRef = useRef(null);
  const [measured, setMeasured] = useState(null);
  useLayoutEffect(() => {
    const element = svgRef.current;
    if (!element || typeof ResizeObserver === 'undefined') return undefined;
    const update = () => {
      const width = Math.round(element.getBoundingClientRect().width);
      if (width > 0) setMeasured((previous) => (previous === width ? previous : width));
    };
    update();
    const observer = new ResizeObserver(update);
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  const viewWidth = measured ? Math.max(240, measured) : WIDTH;
  const box = plotBox(height, viewWidth);
  const [cursor, setCursor] = useState(Math.max(0, count - 1));
  const [hover, setHover] = useState(null);
  const [focused, setFocused] = useState(false);
  const [anchor, setAnchor] = useState(null);
  const [drag, setDrag] = useState(null);
  const columns = useRef([]);
  const pendingFocus = useRef(false);
  const tooltipId = useId();
  const helpId = useId();
  const timeLabel = useTimeLabel(times);

  useEffect(() => {
    if (cursor > count - 1) setCursor(Math.max(0, count - 1));
  }, [count, cursor]);

  useEffect(() => {
    if (pendingFocus.current) {
      pendingFocus.current = false;
      columns.current[cursor]?.focus();
    }
  }, [cursor]);

  const columnWidth = box.width / Math.max(1, count);
  const xOf = columnX ? (index) => columnX(index, box) : (index) => box.left + index * columnWidth;
  const widthOf = columnWidthOf ? (index) => columnWidthOf(index, box) : () => columnWidth;
  const y = (value) => box.bottom - (Math.max(0, value) / yCeiling) * box.height;

  const onKeyDown = (event) => {
    let next = cursor;
    if (event.key === 'ArrowRight') next = Math.min(count - 1, cursor + 1);
    else if (event.key === 'ArrowLeft') next = Math.max(0, cursor - 1);
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = count - 1;
    else if (event.key === 'Enter' && onSelect) {
      event.preventDefault();
      onSelect(cursor);
      return;
    } else if (event.key === ' ' && onWindow) {
      event.preventDefault();
      if (anchor === null) setAnchor(cursor);
      else {
        onWindow(Math.min(anchor, cursor), Math.max(anchor, cursor));
        setAnchor(null);
      }
      return;
    } else if (event.key === 'Escape') {
      setAnchor(null);
      setFocused(false);
      return;
    } else return;
    event.preventDefault();
    pendingFocus.current = true;
    setFocused(true);
    setCursor(next);
  };

  const pointerDown = (index) => (event) => {
    if (event.button !== undefined && event.button !== 0) return;
    setDrag({ from: index, to: index });
  };
  const pointerEnter = (index) => {
    setHover(index);
    setDrag((previous) => (previous ? { ...previous, to: index } : previous));
  };
  const pointerUp = (index) => {
    const current = drag;
    setDrag(null);
    if (!current) return;
    if (current.from !== index && onWindow) onWindow(Math.min(current.from, index), Math.max(current.from, index));
    else if (current.from === index && onSelect) onSelect(index);
  };

  const shown = hover ?? (focused ? cursor : null);
  const info = shown !== null && shown < count ? describe(shown) : null;
  const sampleLabel = xLabels ? xLabels[0] ?? '' : times.length ? timeLabel(times[0]) : '';
  const interval = labelInterval(count, sampleLabel, box.width);
  const selection = drag && drag.from !== drag.to ? [Math.min(drag.from, drag.to), Math.max(drag.from, drag.to)] : anchor !== null ? [Math.min(anchor, cursor), Math.max(anchor, cursor)] : null;
  const help = [onSelect ? t('analytics.chart.helpSelect') : null, onWindow ? t('analytics.chart.helpWindow') : null, t('analytics.chart.helpMove')].filter(Boolean).join(' ');
  const interactive = Boolean(onSelect || onWindow);

  return (
    <div className="sb-an-canvas" onPointerLeave={() => setDrag(null)}>
      <p id={helpId} className="sr-only">
        {help}
      </p>
      <svg
        ref={svgRef}
        className="sb-an-chart"
        width="100%"
        viewBox={`0 0 ${viewWidth} ${height}`}
        preserveAspectRatio="xMidYMid meet"
        role="group"
        aria-label={ariaLabel}
        aria-describedby={helpId}
      >
        {yTicks.map((tick) => (
          <g key={`y${tick}`}>
            <line className="sb-an-chart__grid" x1={box.left} x2={box.right} y1={y(tick)} y2={y(tick)} strokeDasharray={tick === 0 ? 'none' : '4,4'} />
            <text className="sb-an-chart__label" x={box.left - 6} y={y(tick) + 3} textAnchor="end">
              {formatY(tick)}
            </text>
          </g>
        ))}

        {children({ box, y, xOf, columnWidth, active: shown })}

        {selection ? (
          <rect
            className="sb-an-chart__selection"
            x={xOf(selection[0])}
            y={box.top}
            width={xOf(selection[1]) + widthOf(selection[1]) - xOf(selection[0])}
            height={box.height}
          />
        ) : null}

        {Array.from({ length: count }, (_, index) => {
          const label = xLabels ? xLabels[index] : times[index] !== undefined ? timeLabel(times[index]) : '';
          const description = shown === index || cursor === index ? describe(index) : null;
          return (
            <g key={index}>
              <rect
                ref={(element) => {
                  columns.current[index] = element;
                }}
                className={`sb-an-chart__column${shown === index ? ' is-active' : ''}`}
                data-testid="analytics-bucket"
                x={xOf(index)}
                y={box.top}
                width={Math.max(1, widthOf(index))}
                height={box.height}
                tabIndex={index === cursor ? 0 : -1}
                role="img"
                aria-label={description ? [description.title, ...description.rows].join(', ') : undefined}
                aria-describedby={shown === index ? tooltipId : undefined}
                onMouseEnter={() => pointerEnter(index)}
                onMouseLeave={() => setHover(null)}
                onMouseDown={interactive ? pointerDown(index) : undefined}
                onMouseUp={interactive ? () => pointerUp(index) : undefined}
                onFocus={() => {
                  setCursor(index);
                  setFocused(true);
                }}
                onBlur={() => setFocused(false)}
                onKeyDown={onKeyDown}
                style={{ cursor: interactive ? 'pointer' : 'default' }}
              />
              {index % interval === 0 && label ? (
                <text className="sb-an-chart__label" x={xOf(index) + widthOf(index) / 2} y={height - 8} textAnchor="middle" aria-hidden="true">
                  {label}
                </text>
              ) : null}
            </g>
          );
        })}
      </svg>
      {info ? (
        <div
          id={tooltipId}
          role="tooltip"
          className="sb-an-tooltip"
          style={{ insetInlineStart: `${Math.min(88, Math.max(12, ((xOf(shown) + widthOf(shown) / 2) / viewWidth) * 100))}%` }}
        >
          <div className="sb-an-tooltip__title">{info.title}</div>
          {info.rows.map((row) => (
            <div key={row}>{row}</div>
          ))}
          {interactive ? <div className="sb-an-tooltip__hint">{help}</div> : null}
        </div>
      ) : null}
    </div>
  );
}

/** A legend entry's swatch: a short line in the series' color and dash pattern, or a filled block for areas. */
export function LegendSwatch({ color, dash = '', area = false }) {
  return (
    <svg className="sb-an-legend__swatch" width="22" height="10" aria-hidden="true" focusable="false">
      {area ? (
        <rect x="1" y="1" width="20" height="8" rx="2" fill={color} opacity="0.75" />
      ) : (
        <line x1="1" y1="5" x2="21" y2="5" stroke={color} strokeWidth="3" strokeDasharray={dash || 'none'} />
      )}
    </svg>
  );
}
