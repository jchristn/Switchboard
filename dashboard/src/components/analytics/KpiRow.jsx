// A view's KPI tile row: the Overview's Metric tiles (AD15) wired to the analytics routes. Every request the
// tiles need is loaded once per toolbar change and refresh; each tile reads its answers and shows a dash while
// loading, "not applicable" when its request cannot apply to the filters, and an error note when its request
// failed, so one failing route never blanks the whole row.

import { useTranslation } from 'react-i18next';
import { Metric } from '../ui';
import { MISSING_VALUE, useAnalyticsFormat } from '../../hooks/useAnalyticsFormat';
import { isAnalyticsUnavailable } from '../../utils/analytics';
import { useAnalytics, useAnalyticsData } from './AnalyticsContext';
import { viewRequests, viewTiles, windowSeconds } from './kpis';

/** Load every request in a map of id to [method, params] (null entries are skipped). */
export function useAnalyticsRequests(requests) {
  return useAnalyticsData(async (client) => {
    const entries = Object.entries(requests);
    const settled = await Promise.allSettled(
      entries.map(([, request]) => (request ? Promise.resolve().then(() => client[request[0]](request[1])) : Promise.resolve(null)))
    );
    const out = {};
    entries.forEach(([id, request], index) => {
      if (!request) out[id] = { skipped: true };
      else if (settled[index].status === 'fulfilled') out[id] = { data: settled[index].value };
      else out[id] = { error: settled[index].reason };
    });
    return out;
  }, requests);
}

/**
 * Column counts that fill every row of the tile grid: one row of up to six on a wide screen (two even rows past
 * six), and rows of three or four on a medium one, so no lone tile sits beside an empty row.
 */
export function kpiColumns(count) {
  const wide = count <= 6 ? count : Math.ceil(count / 2);
  const medium = count <= 4 ? count : count <= 6 ? 3 : 4;
  return { '--sb-an-kpi-cols-wide': Math.max(1, wide), '--sb-an-kpi-cols-medium': Math.max(1, medium) };
}

export default function KpiRow({ view }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params } = useAnalytics();
  const requests = viewRequests(view, params);
  const result = useAnalyticsRequests(requests);
  const answers = result.data;
  const tiles = viewTiles(view);
  const pctLabel = t(`analytics.percentiles.${params.pct}`);

  const x = {
    t,
    f,
    pct: params.pct,
    peak: (data) =>
      data?.totals?.peakRequestsPerSecond ? t('analytics.kpiNotes.peak', { value: f.rate(data.totals.peakRequestsPerSecond) }) : null,
    errors: (totals) => (totals ? t('analytics.kpiNotes.errors', { value: f.count((totals.clientErrorCount ?? 0) + (totals.serverErrorCount ?? 0)), count: (totals.clientErrorCount ?? 0) + (totals.serverErrorCount ?? 0) }) : null),
    bandwidth: (data, field) => {
      const total = data?.totals?.[field];
      const seconds = windowSeconds(data);
      return {
        value: f.bytes(total),
        note: total !== undefined && seconds ? t('analytics.kpiNotes.averageRate', { value: f.bytesRate(total / seconds) }) : null,
      };
    },
  };

  const unavailable = answers && Object.values(answers).some((answer) => isAnalyticsUnavailable(answer.error));
  if (unavailable) return null;

  return (
    <div className="sb-an-kpis" data-testid="analytics-kpis" style={kpiColumns(tiles.length)}>
      {tiles.map((tile) => {
        const label = t(`analytics.kpi.${tile.key}.label`, { pct: pctLabel });
        const tip = t(`analytics.kpi.${tile.key}.tip`, { pct: pctLabel });
        let shown = { value: MISSING_VALUE, note: null, tone: 'neutral' };
        if (answers) {
          const needed = tile.requests.map((id) => answers[id] ?? {});
          if (needed.some((answer) => answer.skipped)) {
            shown = { value: MISSING_VALUE, note: t('analytics.kpiNotes.notApplicable') };
          } else if (needed.some((answer) => answer.error)) {
            shown = { value: MISSING_VALUE, note: t('analytics.kpiNotes.failed'), tone: 'neutral' };
          } else {
            // `optional` answers (a note's request) are passed when they arrived and never fail the tile.
            const data = Object.fromEntries([
              ...(tile.optional ?? []).map((id) => [id, answers[id]?.data ?? null]),
              ...tile.requests.map((id) => [id, answers[id].data]),
            ]);
            shown = { note: null, tone: 'neutral', ...tile.read(data, x) };
          }
        }
        return (
          <div key={tile.key} className={`sb-an-kpi${shown.mono ? ' sb-an-kpi--mono' : ''}`} title={tip} data-kpi={tile.key}>
            <Metric label={label} value={shown.value} note={shown.note} tone={shown.tone} />
          </div>
        );
      })}
    </div>
  );
}
