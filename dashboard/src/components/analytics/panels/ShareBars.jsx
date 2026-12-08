// Horizontal share bars: one row per group with its label, a bar as long as its share, and the value with the
// share as text, so the bar never carries the number alone. Used for the origin load distribution (AN-11).
// Modeled on PepperX `panelKit.jsx` ShareBars.

import { styleForSeries } from '../../../utils/analytics';

/**
 * @param {{key:string,label:string,value:number,share:number,text:string,badge?:import('react').ReactNode}[]} rows
 */
export default function ShareBars({ rows, label }) {
  return (
    <ul className="sb-an-sharebars" aria-label={label}>
      {rows.map((row, index) => (
        <li key={row.key} className="sb-an-sharebar">
          <span className="sb-an-sharebar__label" title={row.label}>
            {row.label}
            {row.badge ? <span className="sb-an-sharebar__badge">{row.badge}</span> : null}
          </span>
          <span className="sb-an-sharebar__track" aria-hidden="true">
            <span
              className="sb-an-sharebar__fill"
              style={{ width: `${Math.max(0.5, Math.min(100, row.share * 100))}%`, background: styleForSeries(row.key, index).color }}
            />
          </span>
          <span className="sb-an-sharebar__value">{row.text}</span>
        </li>
      ))}
    </ul>
  );
}
