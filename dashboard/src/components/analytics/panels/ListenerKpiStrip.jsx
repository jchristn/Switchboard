// The Overview's listener KPI strip (AN-03): one tile per HTTP and TCP listener with its requests or connections
// per second now, error rate, p99 total time (session duration for TCP) and open connections over the last hour,
// and a sparkline of the hour. A tile opens Analytics filtered to that listener (Traffic for HTTP, TCP for TCP).
// The tiles are the Overview's Metric tiles (AD15). Rates and open connections come from `/analytics/live`,
// the rest from one breakdown and one series grouped by listener; a server without the analytics routes shows
// no strip at all.

import { useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../../context/AuthContext';
import { Badge, Metric } from '../../ui';
import { useAsyncData } from '../AnalyticsContext';
import { MISSING_VALUE, useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { ANALYTICS_BASE, isAnalyticsUnavailable } from '../../../utils/analytics';
import './surfaces.css';

const POLL_MS = 30000;
const SPARK_WIDTH = 120;
const SPARK_HEIGHT = 28;

/** Sparkline points ("x,y x,y") for a list of counts, or '' with fewer than two. */
export function sparkPoints(values, width = SPARK_WIDTH, height = SPARK_HEIGHT) {
  if (!values || values.length < 2) return '';
  const max = Math.max(1, ...values);
  const step = width / (values.length - 1);
  return values.map((value, index) => `${(index * step).toFixed(1)},${(height - 1 - ((value ?? 0) / max) * (height - 2)).toFixed(1)}`).join(' ');
}

/**
 * One row per listener: the live listeners first (every listener of this instance, idle ones too), then any
 * listener that has traffic in the hour but is not live here (another instance's, or removed).
 */
export function listenerTiles(live, breakdown, series) {
  const rowsById = Object.fromEntries((breakdown?.rows ?? []).filter((row) => !row.other && row.value).map((row) => [row.value, row]));
  const seriesById = Object.fromEntries((series?.series ?? []).filter((entry) => !entry.other && entry.value).map((entry) => [entry.value, entry]));
  const liveListeners = live?.listeners ?? [];
  const ids = [...liveListeners.map((entry) => entry.listenerId), ...Object.keys(rowsById).filter((id) => !liveListeners.some((entry) => entry.listenerId === id))];
  return ids.map((id) => {
    const liveEntry = liveListeners.find((entry) => entry.listenerId === id) ?? null;
    const row = rowsById[id] ?? null;
    const entry = seriesById[id] ?? null;
    return {
      id,
      type: liveEntry?.type ?? null,
      bound: liveEntry ? liveEntry.bound !== false : null,
      rate: liveEntry?.requestsPerSecond ?? null,
      open: liveEntry?.openConnections ?? null,
      maxConnections: liveEntry?.maxConnections ?? null,
      count: row?.count ?? 0,
      errorRate: row ? row.errorRate ?? 0 : null,
      p99: row?.total?.p99 ?? null,
      spark: (entry?.points ?? []).map((point) => point.count ?? 0),
    };
  });
}

export default function ListenerKpiStrip() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const navigate = useNavigate();
  const { apiClient } = useAuth();
  const [tick, setTick] = useState(0);

  useEffect(() => {
    const id = setInterval(() => {
      if (typeof document !== 'undefined' && document.hidden) return;
      setTick((value) => value + 1);
    }, POLL_MS);
    return () => clearInterval(id);
  }, []);

  const result = useAsyncData(
    async () => {
      const [live, breakdown, series] = await Promise.all([
        apiClient.getAnalyticsLive(),
        apiClient.getAnalyticsBreakdown({ range: 'hour', groupBy: 'listener', top: 50 }),
        apiClient.getAnalyticsSeries({ range: 'hour', metric: 'requests', groupBy: 'listener', top: 50 }),
      ]);
      return { live, breakdown, series };
    },
    ['overviewListeners'],
    { refreshKey: tick, enabled: Boolean(apiClient) }
  );

  const tiles = useMemo(() => (result.data ? listenerTiles(result.data.live, result.data.breakdown, result.data.series) : []), [result.data]);

  if (isAnalyticsUnavailable(result.error)) return null;
  if (!result.data && !result.error) return null;
  if (result.error) {
    return (
      <p className="sb-an-note" role="note">
        {t('analyticsSurfaces.listeners.failed')}
      </p>
    );
  }
  if (!tiles.length) return null;

  return (
    <section className="sb-an-listeners" aria-label={t('analyticsSurfaces.listeners.title')}>
      <h2 className="sb-an-listeners__title" title={t('analyticsSurfaces.listeners.titleTip')}>
        {t('analyticsSurfaces.listeners.title')}
      </h2>
      <div className="sb-an-listeners__grid">
        {tiles.map((tile) => {
          const tcp = tile.type === 'Tcp';
          const view = tcp ? 'tcp' : 'traffic';
          const href = `${ANALYTICS_BASE}/${view}?range=hour&listener=${encodeURIComponent(tile.id)}`;
          const tone = tile.bound === false ? 'danger' : tile.errorRate > 0.05 ? 'danger' : tile.errorRate > 0.01 ? 'warning' : 'neutral';
          const points = sparkPoints(tile.spark);
          const open = tile.open === null ? MISSING_VALUE : tile.maxConnections ? t('analyticsSurfaces.listeners.openOfMax', { open: f.exact(tile.open), max: f.exact(tile.maxConnections) }) : f.exact(tile.open);
          return (
            <div key={tile.id} className="sb-an-listener" data-testid="listener-tile" data-listener={tile.id}>
              <Metric
                label={
                  <span className="sb-an-listener__label">
                    <span className="sb-an-mono">{tile.id}</span>
                    {tile.type ? <Badge tone={tcp ? 'info' : 'accent'}>{t(`analytics.listenerTypes.${tcp ? 'Tcp' : 'Http'}`)}</Badge> : null}
                    {tile.bound === false ? <Badge tone="danger">{t('analyticsSurfaces.listeners.notBound')}</Badge> : null}
                  </span>
                }
                value={tile.rate === null ? MISSING_VALUE : t(tcp ? 'analyticsSurfaces.listeners.connRate' : 'analyticsSurfaces.listeners.reqRate', { value: fmt.number(tile.rate, { maximumFractionDigits: tile.rate < 10 ? 2 : 1 }) })}
                tone={tone}
                tooltip={t('analyticsSurfaces.listeners.tileTip', { id: tile.id })}
                onClick={() => navigate(href)}
                note={
                  <span className="sb-an-listener__body">
                    <span className="sb-an-listener__stats">
                      <span title={t('analyticsSurfaces.listeners.errorRateTip')}>
                        {t('analyticsSurfaces.listeners.errorRate', { value: tile.errorRate === null ? MISSING_VALUE : f.share(tile.errorRate) })}
                      </span>
                      <span title={t(tcp ? 'analyticsSurfaces.listeners.p99DurationTip' : 'analyticsSurfaces.listeners.p99Tip')}>
                        {t(tcp ? 'analyticsSurfaces.listeners.p99Duration' : 'analyticsSurfaces.listeners.p99', { value: f.latency(tile.p99) })}
                      </span>
                      <span title={t('analyticsSurfaces.listeners.openTip')}>{t('analyticsSurfaces.listeners.open', { value: open })}</span>
                    </span>
                    {points ? (
                      <svg
                        className="sb-an-listener__spark"
                        viewBox={`0 0 ${SPARK_WIDTH} ${SPARK_HEIGHT}`}
                        preserveAspectRatio="none"
                        role="img"
                        aria-label={t('analyticsSurfaces.listeners.spark', { count: f.count(tile.count) })}
                      >
                        <polyline points={points} fill="none" stroke="var(--color-accent)" strokeWidth="1.5" vectorEffect="non-scaling-stroke" />
                      </svg>
                    ) : null}
                  </span>
                }
              />
            </div>
          );
        })}
      </div>
    </section>
  );
}
