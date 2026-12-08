// The origin health timeline (AN-18): one band per origin across the window, each bucket colored by the most
// severe state sampled in it (healthy, draining, ejected, unhealthy), with health check failures marked under
// the band. A bucket with no sample is left empty (a gap), never drawn as healthy. Built on ChartCanvas, so
// every bucket is a focusable column with a tooltip listing each origin's state, Enter or a click opens the
// bucket in history, and a drag sets a custom window.

import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { ChartCanvas } from '../chartKit';
import { STATE_STYLE } from './originsData';

const LABEL_HEIGHT = 14;
const BAND_HEIGHT = 14;
const ROW_GAP = 8;
const ROW_HEIGHT = LABEL_HEIGHT + BAND_HEIGHT + ROW_GAP;

/** Chart height for a number of origin rows (the canvas pads 14 px above and 26 px below the plot). */
export function timelineHeight(rowCount) {
  return Math.max(1, rowCount) * ROW_HEIGHT + 14 + 26;
}

/**
 * @param {{times:number[], openIndex:number, rows:{origin:string, cells:({state:string, shares:object}|null)[]}[]}} timeline
 * @param {Record<string, number[]>} failures Health check failures per origin and bucket.
 */
export default function HealthTimelineChart({ timeline, failures = {}, onSelect = null, onWindow = null, ariaLabel }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { times, openIndex, rows } = timeline;
  const height = timelineHeight(rows.length);
  const stateLabel = (state) => t(`analyticsSurfaces.states.${state}`);

  const describe = (index) => ({
    title: `${fmt.dateTime(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: rows.map((row) => {
      const cell = row.cells[index];
      const failed = failures[row.origin]?.[index] ?? 0;
      if (!cell) return `${row.origin}: ${t('analytics.chart.gap')}`;
      const mixed = Object.entries(cell.shares).filter(([, share]) => share !== null && share > 0 && share < 1);
      const detail = mixed.length
        ? ` (${mixed.map(([state, share]) => `${stateLabel(state)} ${fmt.percent(share * 100, 0)}`).join(', ')})`
        : '';
      const failedText = failed ? `, ${t('analyticsSurfaces.timeline.failures', { count: failed })}` : '';
      return `${row.origin}: ${stateLabel(cell.state)}${detail}${failedText}`;
    }),
  });

  return (
    <ChartCanvas
      height={height}
      count={times.length}
      times={times}
      yTicks={[]}
      yCeiling={1}
      describe={describe}
      onSelect={onSelect}
      onWindow={onWindow}
      ariaLabel={ariaLabel}
    >
      {({ box, xOf, columnWidth, active }) => (
        <>
          {openIndex >= 0 ? (
            <rect className="sb-an-chart__open" x={xOf(openIndex)} y={box.top} width={Math.max(1, columnWidth)} height={box.height} />
          ) : null}
          {rows.map((row, rowIndex) => {
            const top = box.top + rowIndex * ROW_HEIGHT;
            const bandTop = top + LABEL_HEIGHT;
            return (
              <g key={row.origin}>
                <text className="sb-an-chart__label sb-an-timeline__name" x={box.left} y={top + 10}>
                  {row.origin}
                </text>
                <line className="sb-an-chart__gap" x1={box.left} x2={box.right} y1={bandTop + BAND_HEIGHT / 2} y2={bandTop + BAND_HEIGHT / 2} />
                {row.cells.map((cell, index) =>
                  cell ? (
                    <rect
                      key={times[index]}
                      x={xOf(index)}
                      y={bandTop}
                      width={Math.max(1, columnWidth - (columnWidth > 4 ? 1 : 0))}
                      height={BAND_HEIGHT}
                      fill={STATE_STYLE[cell.state].color}
                      opacity={index === openIndex ? 0.55 : active === index ? 1 : 0.85}
                    />
                  ) : null
                )}
                {(failures[row.origin] ?? []).map((failed, index) =>
                  failed > 0 ? (
                    <path
                      key={`f${times[index]}`}
                      className="sb-an-timeline__failure"
                      d={`M${(xOf(index) + columnWidth / 2).toFixed(1)},${bandTop + BAND_HEIGHT + 1} l-3,5 h6 z`}
                    />
                  ) : null
                )}
              </g>
            );
          })}
        </>
      )}
    </ChartCanvas>
  );
}
