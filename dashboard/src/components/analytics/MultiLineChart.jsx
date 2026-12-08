// Several lines over time: percentile lines (p50, p95, p99, p99.9, and a dashed average), gauges such as open
// connections per listener, or one line per group. A null value breaks the line, so a missing reading is never
// drawn as a zero; an isolated reading between gaps is drawn as a dot. An optional reference line marks a limit
// (MaxConnections). Modeled on PepperX `MultiLineChart.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import { ChartCanvas, allIntegers, isReading, linePath, niceTicks } from './chartKit';

/**
 * @param {number[]} times Bucket start times in milliseconds.
 * @param {{key:string,label:string,color:string,dash?:string,width?:number,values:(number|null)[]}[]} series
 *   `width` (default 2) draws one line heavier, such as the percentile the toolbar selects.
 * @param {{value:number,label:string}} [reference]
 * @param {{value:number,label:string}[]} [references] More reference lines (limits), each with its label.
 * @param {number} [openIndex] The bucket still filling, shaded.
 * @param {boolean} [integer] Whole-number axis ticks; by default when every reading is a whole number (counts).
 */
export default function MultiLineChart({
  times,
  series,
  formatValue,
  reference = null,
  references = [],
  onSelect = null,
  onWindow = null,
  ariaLabel,
  height = 320,
  openIndex = -1,
  integer = null,
}) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const values = series.flatMap((item) => item.values.filter(isReading));
  const lines = [reference, ...references].filter((item) => item && isReading(item.value));
  const { ceiling, ticks } = niceTicks(Math.max(0, ...values, ...lines.map((item) => item.value)), 4, { integer: integer ?? allIntegers(values) });

  const describe = (index) => ({
    title: `${fmt.dateTime(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: series.map(
      (item) => `${item.label}: ${isReading(item.values[index]) ? formatValue(item.values[index]) : t('analytics.chart.gap')}`
    ),
  });

  return (
    <ChartCanvas
      height={height}
      count={times.length}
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
        const cx = (index) => xOf(index) + columnWidth / 2;
        return (
          <>
            {openIndex >= 0 ? (
              <rect className="sb-an-chart__open" x={xOf(openIndex)} y={box.top} width={Math.max(1, columnWidth)} height={box.height} />
            ) : null}
            {lines.map((line, index) => (
              <g key={`ref-${index}`}>
                <line className="sb-an-chart__reference" x1={box.left} x2={box.right} y1={y(line.value)} y2={y(line.value)} />
                <text className="sb-an-chart__label" x={box.right - 4} y={y(line.value) - 4} textAnchor="end">
                  {line.label}
                </text>
              </g>
            ))}
            {series.map((item) => {
              const isolated = item.values
                .map((value, index) => ({ value, index }))
                .filter(
                  ({ value, index }) => isReading(value) && !isReading(item.values[index - 1]) && !isReading(item.values[index + 1])
                );
              return (
                <g key={item.key}>
                  <path
                    d={linePath(item.values, cx, y)}
                    fill="none"
                    stroke={item.color}
                    strokeWidth={item.width ?? 2}
                    strokeDasharray={item.dash || 'none'}
                    strokeLinejoin="round"
                    strokeLinecap="round"
                  />
                  {isolated.map(({ value, index }) => (
                    <circle key={index} cx={cx(index)} cy={y(value)} r="3" fill={item.color} />
                  ))}
                  {active !== null && isReading(item.values[active]) ? (
                    <circle className="sb-an-chart__marker" cx={cx(active)} cy={y(item.values[active])} r="4" fill={item.color} />
                  ) : null}
                </g>
              );
            })}
          </>
        );
      }}
    </ChartCanvas>
  );
}
