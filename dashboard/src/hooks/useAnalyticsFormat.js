// Locale-aware formatting for analytics values: counts, rates per second, bytes and bytes per second, shares,
// latencies with precision that suits their size, and days. Everything goes through useFormatters, so numbers
// follow the active locale.

import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useFormatters } from './useFormatters';
import { latencyParts } from '../utils/analytics';

/** What a tile or cell shows for a value that is missing: the Overview KPI tiles' placeholder. */
export const MISSING_VALUE = '\u2014';

// The unit of the raw value each formatter takes, for the header of a chart's CSV ("p99 (ms)"). A formatter
// carries its unit as `.unit`, and while `probeUnits` runs, every call records its unit, so a data table column
// whose cell renders through one of these formatters gets its unit without naming it (utils/chartShare.js).
let probe = null;

/** Run `fn` and return the units of every analytics formatter it called. */
export function probeUnits(fn) {
  const previous = probe;
  probe = new Set();
  try {
    fn();
    return probe;
  } finally {
    probe = previous;
  }
}

function withUnit(unit, format) {
  const tagged = (value) => {
    if (probe) probe.add(unit);
    return format(value);
  };
  tagged.unit = unit;
  return tagged;
}

export function useAnalyticsFormat() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  return useMemo(() => {
    const missing = (value) => value === null || value === undefined || Number.isNaN(value);
    const count = (value) => {
      if (missing(value)) return MISSING_VALUE;
      return Math.abs(value) >= 100000
        ? fmt.number(value, { notation: 'compact', maximumFractionDigits: 1 })
        : fmt.number(Math.round(value));
    };
    return {
      count: withUnit('count', count),
      exact: withUnit('count', (value) => (missing(value) ? MISSING_VALUE : fmt.number(Math.round(value)))),
      // A small level such as an average of open connections: two decimals below 10, one below 100.
      decimal: (value) =>
        missing(value) ? MISSING_VALUE : fmt.number(value, { maximumFractionDigits: Math.abs(value) < 10 ? 2 : Math.abs(value) < 100 ? 1 : 0 }),
      rate: withUnit('perSecond', (value) =>
        missing(value) ? MISSING_VALUE : t('analytics.units.perSecond', { value: fmt.number(value, { maximumFractionDigits: value < 10 ? 2 : 1 }) })
      ),
      bytes: withUnit('bytes', (value) => (missing(value) ? MISSING_VALUE : fmt.bytes(Math.max(0, value)))),
      bytesRate: withUnit('bytesPerSecond', (value) =>
        missing(value) ? MISSING_VALUE : t('analytics.units.perSecond', { value: fmt.bytes(Math.max(0, Math.round(value))) })
      ),
      share: withUnit('ratio', (fraction) => (missing(fraction) ? MISSING_VALUE : fmt.percent(fraction * 100, fraction > 0 && fraction < 0.01 ? 2 : 1))),
      latency: withUnit('ms', (ms) => {
        const parts = latencyParts(ms);
        if (!parts) return MISSING_VALUE;
        const value = fmt.number(parts.value, { maximumFractionDigits: parts.digits, minimumFractionDigits: 0 });
        return parts.unit === 's' ? t('analytics.units.seconds', { value }) : t('analytics.units.ms', { value });
      }),
      days: withUnit('days', (value) =>
        missing(value) ? MISSING_VALUE : t('analytics.units.days', { value: fmt.number(Math.round(value)), count: Math.round(value) })
      ),
      percentValue: withUnit('percent', (value) => (missing(value) ? MISSING_VALUE : fmt.percent(value, 1))),
    };
  }, [t, fmt]);
}

export default useAnalyticsFormat;
