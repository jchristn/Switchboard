// N series stacked per bucket on the zero-filled bucket grid: requests by status class, TCP connections by
// outcome, opened and closed connections. Generalizes ActivityChart's success and failure stack (AD15) to any
// number of series, with a 2px surface gap between segments. A bucket with no reading in any series is a gap (no
// bar and a dotted baseline), not a zero. One axis only. Modeled on PepperX `StackedBarChart.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import { ChartCanvas, allIntegers, isReading, niceTicks } from './chartKit';

/**
 * @param {number[]} times Bucket start times in milliseconds.
 * @param {{key:string,label:string,color:string,values:(number|null)[]}[]} series Bottom first.
 * @param {number} [openIndex] The bucket still filling, drawn lighter.
 * @param {boolean} [integer] Whole-number axis ticks; by default when every reading is a whole number (counts).
 */
export default function StackedBarChart({
  times,
  series,
  formatValue,
  onSelect = null,
  onWindow = null,
  ariaLabel,
  height = 320,
  openIndex = -1,
  integer = null,
}) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const count = times.length;
  const gap = (index) => series.length > 0 && series.every((item) => !isReading(item.values[index]));
  const totals = times.map((_, index) =>
    series.reduce((sum, item) => sum + (isReading(item.values[index]) ? item.values[index] : 0), 0)
  );
  const { ceiling, ticks } = niceTicks(Math.max(0, ...totals), 4, { integer: integer ?? allIntegers(series.flatMap((item) => item.values)) });

  const describe = (index) => ({
    title: `${fmt.dateTime(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: gap(index)
      ? [t('analytics.chart.gap')]
      : [
          ...series.map((item) => `${item.label}: ${formatValue(item.values[index] ?? 0)}`),
          `${t('analytics.chart.total')}: ${formatValue(totals[index])}`,
        ],
  });

  return (
    <ChartCanvas
      height={height}
      count={count}
      times={times}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={formatValue}
      describe={describe}
      onSelect={onSelect}
      onWindow={onWindow}
      ariaLabel={ariaLabel}
    >
      {({ box, y, xOf, columnWidth, active }) => {
        const barWidth = Math.min(40, Math.max(1.5, columnWidth * 0.72));
        return (
          <>
            {times.map((time, index) => {
              const x = xOf(index) + (columnWidth - barWidth) / 2;
              if (gap(index)) {
                return (
                  <line key={time} className="sb-an-chart__gap" x1={x} x2={x + barWidth} y1={box.bottom - 0.5} y2={box.bottom - 0.5} />
                );
              }
              let base = 0;
              return (
                <g key={time} opacity={index === openIndex ? 0.55 : active === index ? 1 : 0.9}>
                  {series.map((item) => {
                    const value = item.values[index] ?? 0;
                    if (value <= 0) return null;
                    const top = y(base + value);
                    const bottom = y(base);
                    base += value;
                    // A 2px surface gap between stacked segments, unless the segment is too thin to keep one.
                    const segment = Math.max(0.5, bottom - top - (bottom - top > 4 ? 2 : 0));
                    return <rect key={item.key} x={x} y={top} width={barWidth} height={segment} fill={item.color} rx={Math.min(2, barWidth / 4)} />;
                  })}
                </g>
              );
            })}
          </>
        );
      }}
    </ChartCanvas>
  );
}
