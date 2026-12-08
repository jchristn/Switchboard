// Stacked areas over time: requests by listener, traffic by protocol, bytes by group. A bucket where any series
// has no reading breaks every band, so a gap stays a gap; a single reading between gaps is drawn as a narrow bar
// so it is visible. Modeled on PepperX `StackedAreaChart.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import { ChartCanvas, allIntegers, isReading, niceTicks, runs } from './chartKit';

/** Cumulative tops per bucket (bottom series first), null where the bucket is a gap. */
export function stackValues(series, count) {
  return Array.from({ length: count }, (_, index) => {
    if (!series.length || !series.every((item) => isReading(item.values[index]))) return null;
    let sum = 0;
    return series.map((item) => {
      sum += item.values[index];
      return sum;
    });
  });
}

export default function StackedAreaChart({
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
  const stacked = stackValues(series, count);
  const { ceiling, ticks } = niceTicks(Math.max(0, ...stacked.map((row) => (row ? row[row.length - 1] ?? 0 : 0))), 4, {
    integer: integer ?? allIntegers(series.flatMap((item) => item.values)),
  });

  const describe = (index) => ({
    title: `${fmt.dateTime(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: [
      ...series.map(
        (item) => `${item.label}: ${isReading(item.values[index]) ? formatValue(item.values[index]) : t('analytics.chart.gap')}`
      ),
      ...(stacked[index] ? [`${t('analytics.chart.total')}: ${formatValue(stacked[index][stacked[index].length - 1] ?? 0)}`] : []),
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
      {({ box, y, xOf, columnWidth }) => {
        const cx = (index) => xOf(index) + columnWidth / 2;
        const segments = runs(count, (index) => stacked[index] !== null);
        return (
          <>
            {openIndex >= 0 ? (
              <rect className="sb-an-chart__open" x={xOf(openIndex)} y={box.top} width={Math.max(1, columnWidth)} height={box.height} />
            ) : null}
            {series.map((item, seriesIndex) =>
              segments.map(([from, to]) => {
                const below = (index) => (seriesIndex === 0 ? 0 : stacked[index][seriesIndex - 1]);
                if (from === to) {
                  return (
                    <rect
                      key={`${item.key}-${from}`}
                      x={cx(from) - 2}
                      y={y(stacked[from][seriesIndex])}
                      width="4"
                      height={Math.max(0.5, y(below(from)) - y(stacked[from][seriesIndex]))}
                      fill={item.color}
                      opacity="0.75"
                    />
                  );
                }
                const top = [];
                const bottom = [];
                for (let index = from; index <= to; index += 1) {
                  top.push(`${cx(index).toFixed(1)},${y(stacked[index][seriesIndex]).toFixed(1)}`);
                  bottom.unshift(`${cx(index).toFixed(1)},${y(below(index)).toFixed(1)}`);
                }
                return (
                  <g key={`${item.key}-${from}`}>
                    <polygon points={[...top, ...bottom].join(' ')} fill={item.color} opacity="0.55" />
                    <polyline points={top.join(' ')} fill="none" stroke={item.color} strokeWidth="2" strokeDasharray={item.dash || 'none'} />
                  </g>
                );
              })
            )}
          </>
        );
      }}
    </ChartCanvas>
  );
}
