// The Throughput view's body size charts (../../../../../archive/V7_ANALYTICS_PLAN.md AN-46 Request and response sizes, AN-59 Streamed
// large bodies). Sizes come from the power-of-two size histograms (`GET /analytics/histogram?measure=requestBytes`
// or `responseBytes`): the distribution, its p50 to p99.9 read from the bins (each an upper bound, within a factor
// of two, as the contract says) with the toolbar's percentile drawn heavier, and the exact average from the byte
// sums. A table per endpoint gives the average and p95 of both directions from the endpoint breakdown. WebSocket
// records are left out: their bytes are a whole tunnel's frames, not one body. Large bodies are the counters
// `LargeRequestBodies` and `LargeResponseBodies` (bodies of at least `Analytics.LargeBodyThresholdBytes`, which
// v6.0.1 streams instead of buffering), per bucket and per endpoint.


import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { DataTable } from '../../ui';
import ChartFrame from '../ChartFrame';
import HistogramChart from '../HistogramChart';
import { frameState, useAnalytics, useAnalyticsData, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, NONE_GROUP, OTHER_GROUP, analyticsQuery, scopedProtocols } from '../../../utils/analytics';
import { ChartToggle, sentence, useGroupLabel, useWindowText } from './chartPanelKit';
import { CounterBars, CounterChart } from './counterPanelKit';
import { useBreakdown } from './surfaceHooks';
import './LivePanels.css';
import './surfaces.css';

/** Protocols whose records carry one request body and one response body. */
export const BODY_PROTOCOLS = HTTP_PROTOCOLS.filter((protocol) => protocol !== 'WebSocket');

/** The size percentiles shown, in order (the toolbar's `max` reads the largest bin). */
export const SIZE_PERCENTILES = ['p50', 'p95', 'p99', 'p999'];

const QUANTILES = { p50: 0.5, p95: 0.95, p99: 0.99, p999: 0.999 };

export const LARGE_BODY_COUNTERS = ['LargeRequestBodies', 'LargeResponseBodies'];

/** The default `Analytics.LargeBodyThresholdBytes` (100 MiB), used when the catalog does not carry the setting. */
export const DEFAULT_LARGE_BODY_THRESHOLD = 104857600;

/**
 * A size percentile read from power-of-two bins: the upper bound of the bin that holds the q-th sample (so the
 * value is "at most"), `max` the upper bound of the last bin with samples. Null when there are no samples.
 */
export function binPercentile(bins, pct) {
  const filled = (bins ?? []).filter((bin) => bin.count > 0);
  const total = filled.reduce((sum, bin) => sum + bin.count, 0);
  if (!total) return null;
  if (pct === 'max') return filled[filled.length - 1].upperBound;
  const rank = Math.max(1, Math.ceil((QUANTILES[pct] ?? 0.5) * total));
  let seen = 0;
  for (const bin of filled) {
    seen += bin.count;
    if (seen >= rank) return bin.upperBound;
  }
  return filled[filled.length - 1].upperBound;
}

/** The size histogram query for `direction` (`requestBytes` or `responseBytes`), or null when not applicable. */
export function sizeHistogramQuery(params, direction) {
  const protocol = scopedProtocols(params, BODY_PROTOCOLS);
  return protocol ? analyticsQuery(params, { measure: direction, protocol }) : null;
}

/** The exact average body size over the window from an endpoint breakdown's byte sums. */
export function averageSize(breakdown, direction) {
  const rows = breakdown?.rows ?? [];
  const count = rows.reduce((sum, row) => sum + (row.count ?? 0), 0);
  const bytes = rows.reduce((sum, row) => sum + ((direction === 'requestBytes' ? row.bytesIn : row.bytesOut) ?? 0), 0);
  return count ? bytes / count : null;
}

/** AN-46 the size distribution of request or response bodies. */
export function BodySizePanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const [direction, setDirection] = usePanelSetting('bodySizes.direction', ['requestBytes', 'responseBytes'], 'responseBytes');
  const query = sizeHistogramQuery(params, direction);
  const histogram = useAnalyticsData((client) => client.getAnalyticsHistogram(query), ['histogram', query], { enabled: Boolean(query) });
  const sums = useBreakdown({ groupBy: 'endpoint', orderBy: 'count', top: 50 }, { protocols: BODY_PROTOCOLS });
  const bins = histogram.data?.bins ?? [];
  const pct = params.pct;
  const average = averageSize(sums.data, direction);
  const lines = [
    ...SIZE_PERCENTILES.map((key) => ({ key, label: t(`analytics.percentiles.${key}`), value: binPercentile(bins, key) })),
    { key: 'avg', label: t('analytics.percentiles.avg'), value: average },
    ...(pct === 'max' ? [{ key: 'max', label: t('analytics.percentiles.max'), value: binPercentile(bins, 'max') }] : []),
  ];
  const chosen = lines.find((line) => line.key === pct) ?? lines[1];
  const title = t('analyticsBreakdowns.sizes.title');
  const directionLabel = t(`analyticsBreakdowns.sizes.${direction}`);
  const count = histogram.data?.count ?? 0;
  const summary = count
    ? sentence(title, windowText, [
        directionLabel,
        t('analyticsBreakdowns.sizes.summary', { pct: chosen.label, value: f.bytes(chosen.value), count: f.count(count) }),
        lines.map((line) => `${line.label} ${f.bytes(line.value)}`).join(', '),
      ])
    : '';
  const table = {
    columns: [
      { key: 'from', label: t('analytics.duration.colFrom'), render: (row) => f.bytes(row.lowerBound), csv: (row) => row.lowerBound },
      { key: 'to', label: t('analytics.duration.colTo'), render: (row) => f.bytes(row.upperBound), csv: (row) => row.upperBound },
      { key: 'count', label: t('analytics.duration.colCount'), align: 'right', render: (row) => f.exact(row.count), csv: (row) => row.count },
    ],
    rows: bins.filter((bin) => bin.count > 0),
    rowKey: (row) => `${row.lowerBound}-${row.upperBound}`,
  };

  return (
    <div id="an-46" className="sb-an-slot" data-surface="body-sizes">
      <ChartFrame
        title={title}
        help={t('analyticsBreakdowns.sizes.help')}
        summary={summary}
        state={frameState(histogram, catalog, (data) => !data.count && !(data.bins ?? []).some((bin) => bin.count > 0))}
        table={table}
        notApplicable={!query}
        notApplicableMessage={t('analyticsBreakdowns.sizes.notApplicable')}
        note={t('analyticsBreakdowns.sizes.note')}
        emptyMessage={t('analyticsBreakdowns.sizes.none')}
        exportName={`body-sizes-${direction}`}
        historyHref={historyLinkFor ? historyLinkFor({}) : null}
        actions={
          <ChartToggle
            label={t('analyticsBreakdowns.sizes.direction')}
            value={direction}
            onChange={setDirection}
            options={['requestBytes', 'responseBytes'].map((value) => ({
              value,
              label: t(`analyticsBreakdowns.sizes.${value}`),
              title: t(`analyticsBreakdowns.sizes.${value}Tip`),
            }))}
          />
        }
      >
        <div className="sb-an-live">
          <dl className="sb-an-live__stats" aria-label={t('analyticsBreakdowns.sizes.statsLabel')}>
            {lines.map((line) => (
              <div key={line.key} className="sb-an-live__stat" data-active={line.key === pct || undefined} title={t(line.key === 'avg' ? 'analyticsBreakdowns.sizes.avgTip' : 'analyticsBreakdowns.sizes.statTip', { pct: line.label })}>
                <dt>{line.label}</dt>
                <dd>{f.bytes(line.value)}</dd>
              </div>
            ))}
          </dl>
          <HistogramChart bins={bins} formatBound={f.bytes} ariaLabel={`${title}: ${directionLabel}`} height={240} />
        </div>
      </ChartFrame>
    </div>
  );
}

/** AN-46 average and p95 body sizes per endpoint. */
export function BodySizeByEndpointPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const labelOf = useGroupLabel();
  const { catalog, setFilter, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const breakdown = useBreakdown({ groupBy: 'endpoint', orderBy: 'bytes', top: 20 }, { protocols: BODY_PROTOCOLS });
  const rows = (breakdown.data?.rows ?? [])
    .filter((row) => row.count > 0)
    .map((row) => {
      const key = row.other ? OTHER_GROUP : row.value ?? NONE_GROUP;
      return {
        key,
        named: !row.other && Boolean(row.value) && row.value !== NONE_GROUP,
        count: row.count,
        requestAvg: row.requestBytesAvg,
        requestP95: row.requestBytesP95,
        responseAvg: row.responseBytesAvg,
        responseP95: row.responseBytesP95,
      };
    });
  const title = t('analyticsBreakdowns.sizes.byEndpointTitle');
  const largest = rows.filter((row) => row.named).sort((a, b) => (b.responseAvg ?? 0) - (a.responseAvg ?? 0))[0];
  const summary = largest
    ? sentence(title, windowText, [t('analyticsBreakdowns.sizes.byEndpointSummary', { endpoint: largest.key, value: f.bytes(largest.responseAvg) })])
    : '';
  const valueColumns = [
    { key: 'requestAvg', label: t('analyticsBreakdowns.sizes.requestAvg') },
    { key: 'requestP95', label: t('analyticsBreakdowns.sizes.requestP95') },
    { key: 'responseAvg', label: t('analyticsBreakdowns.sizes.responseAvg') },
    { key: 'responseP95', label: t('analyticsBreakdowns.sizes.responseP95') },
  ];
  const endpointLabel = t('analyticsSurfaces.columns.endpoint');
  const columns = [
    {
      key: 'endpoint',
      label: endpointLabel,
      render: (row) =>
        row.named && setFilter ? (
          <button type="button" className="sb-an-cell-link" onClick={() => setFilter('endpoint', row.key)} title={t('analyticsSurfaces.filterTo', { value: row.key })}>
            {row.key}
          </button>
        ) : (
          <span>{labelOf('endpoint', row.key)}</span>
        ),
    },
    { key: 'count', label: t('analyticsSurfaces.columns.requests'), align: 'right', render: (row) => f.count(row.count) },
    ...valueColumns.map((column) => ({ ...column, align: 'right', render: (row) => f.bytes(row[column.key]) })),
    {
      key: 'records',
      label: t('analyticsSurfaces.columns.records'),
      isAction: true,
      render: (row) => {
        const href = row.named && historyLinkFor ? historyLinkFor({ endpoint: row.key }) : null;
        return href ? (
          <Link className="sb-an-link" to={href} title={t('analytics.chart.openHistoryTip')}>
            {t('analyticsSurfaces.openRecords')}
          </Link>
        ) : null;
      },
    },
  ];
  return (
    <div id="an-46-endpoints" className="sb-an-slot" data-surface="body-sizes-by-endpoint">
      <ChartFrame
        title={title}
        help={t('analyticsBreakdowns.sizes.byEndpointHelp')}
        summary={summary}
        state={frameState(breakdown, catalog, (data) => !(data.rows ?? []).some((row) => row.count > 0))}
        notApplicable={breakdown.notApplicable}
        notApplicableMessage={t('analyticsBreakdowns.sizes.notApplicable')}
        exportName="body-sizes-by-endpoint"
        table={{
          columns: [
            { key: 'key', label: endpointLabel },
            { key: 'count', label: t('analyticsSurfaces.columns.requests') },
            ...valueColumns.map((column) => ({ ...column, render: (row) => f.bytes(row[column.key]), csv: (row) => row[column.key] ?? '' })),
          ],
          rows,
          rowKey: (row) => row.key,
        }}
      >
        <DataTable columns={columns} rows={rows} rowKey={(row) => row.key} emptyMessage={t('analytics.empty.noData')} />
      </ChartFrame>
    </div>
  );
}

/** AN-59 Streamed large bodies: requests and responses over the threshold, per bucket and per endpoint. */
export function LargeBodiesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog } = useAnalytics();
  const threshold = f.bytes(catalog?.settings?.largeBodyThresholdBytes ?? DEFAULT_LARGE_BODY_THRESHOLD);
  const counters = LARGE_BODY_COUNTERS.map((name) => ({ name, label: t(`analyticsBreakdowns.large.${name}`) }));
  const colors = { LargeRequestBodies: 'var(--color-chart-2)', LargeResponseBodies: 'var(--color-chart-5)' };
  return (
    <section id="an-59" className="sb-an-group" aria-labelledby="an-59-title">
      <h3 className="sb-an-group__title" id="an-59-title" title={t('analyticsBreakdowns.large.groupTip', { threshold })}>
        {t('analyticsBreakdowns.large.group')}
      </h3>
      <div className="sb-an-grid">
        <CounterChart
          id="an-59-time"
          title={t('analyticsBreakdowns.large.title')}
          help={t('analyticsBreakdowns.large.help', { threshold })}
          counters={counters}
          colors={colors}
          kind="bar"
          extraSummary={() => [t('analyticsBreakdowns.large.threshold', { threshold })]}
          emptyMessage={t('analyticsBreakdowns.large.none', { threshold })}
          exportName="large-bodies"
        />
        <CounterBars
          id="an-59-groups"
          title={t('analyticsBreakdowns.large.barsTitle')}
          help={t('analyticsBreakdowns.large.barsHelp', { threshold })}
          counters={counters.map((counter) => ({ ...counter, color: colors[counter.name] }))}
          dimensions={['endpoint', 'listener']}
          emptyMessage={t('analyticsBreakdowns.large.none', { threshold })}
          exportName="large-bodies-by-group"
        />
      </div>
    </section>
  );
}

/** The wave C Throughput panels, after AN-09. */
export default function BodySizePanels() {
  return (
    <div className="sb-an-grid">
      <BodySizePanel />
      <BodySizeByEndpointPanel />
      <LargeBodiesPanel />
    </div>
  );
}
