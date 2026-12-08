// A latency or body size distribution on a logarithmic x axis. Percentiles hide bimodal shapes; this shows them.
// The server sends log-linear bins with runs of empty bins merged, so each bar is placed by its own bounds rather
// than by index. Modeled on PepperX `HistogramChart.jsx`.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import { ChartCanvas, niceTicks } from './chartKit';

/**
 * @param {{lowerBound:number,upperBound:number,count:number}[]} bins Camel-cased `Bins` of /analytics/histogram.
 * @param {(value:number) => string} formatBound Formats a bound in the response's unit.
 */
export default function HistogramChart({ bins, formatBound, ariaLabel, height = 300 }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const usable = (bins ?? []).filter((bin) => bin.upperBound > 0);
  const floor = Math.max(1e-6, Math.min(...usable.map((bin) => (bin.lowerBound > 0 ? bin.lowerBound : bin.upperBound / 2))));
  const top = Math.max(...usable.map((bin) => bin.upperBound), floor * 10);
  const logMin = Math.log10(floor);
  const logMax = Math.log10(top);
  const xIn = (box) => (value) =>
    box.left + ((Math.log10(Math.max(floor, value)) - logMin) / Math.max(1e-9, logMax - logMin)) * box.width;
  const { ceiling, ticks } = niceTicks(Math.max(0, ...usable.map((bin) => bin.count)), 4, { integer: true });
  const total = usable.reduce((sum, bin) => sum + bin.count, 0);
  const lowerOf = (bin) => (bin.lowerBound > 0 ? bin.lowerBound : floor);

  const describe = (index) => {
    const bin = usable[index];
    return {
      title: t('analytics.chart.binRange', { from: formatBound(bin.lowerBound), to: formatBound(bin.upperBound) }),
      rows: [
        `${t('analytics.chart.count')}: ${fmt.number(bin.count)}`,
        `${t('analytics.chart.share')}: ${fmt.percent(total ? (bin.count / total) * 100 : 0)}`,
      ],
    };
  };

  // Decade ticks under the bars (1 ms, 10 ms, 100 ms, ...), the conventional log-axis labels.
  const decades = [];
  for (let power = Math.ceil(logMin); power <= Math.floor(logMax); power += 1) decades.push(10 ** power);

  return (
    <ChartCanvas
      height={height}
      count={usable.length}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={(value) => fmt.number(value)}
      describe={describe}
      ariaLabel={ariaLabel}
      xLabels={usable.map(() => '')}
      columnX={(index, box) => xIn(box)(lowerOf(usable[index]))}
      columnWidthOf={(index, box) => xIn(box)(usable[index].upperBound) - xIn(box)(lowerOf(usable[index]))}
    >
      {({ box, y, active }) => {
        const xOfValue = xIn(box);
        return (
          <>
            {usable.map((bin, index) => {
              const x1 = xOfValue(lowerOf(bin));
              const x2 = xOfValue(bin.upperBound);
              return (
                <rect
                  key={`${bin.lowerBound}-${bin.upperBound}`}
                  x={x1 + 1}
                  y={y(bin.count)}
                  width={Math.max(1, x2 - x1 - 2)}
                  height={Math.max(0, y(0) - y(bin.count))}
                  fill="var(--color-chart-1)"
                  opacity={active === index ? 1 : 0.85}
                />
              );
            })}
            {decades.map((value) => (
              <text key={value} className="sb-an-chart__label" x={xOfValue(value)} y={height - 8} textAnchor="middle" aria-hidden="true">
                {formatBound(value)}
              </text>
            ))}
          </>
        );
      }}
    </ChartCanvas>
  );
}
