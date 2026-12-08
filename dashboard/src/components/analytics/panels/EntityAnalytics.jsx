// The Analytics tab of the endpoint, origin, TCP endpoint, and listener detail views (AN-12, AN-13, AN-26, AN-27): the Analytics
// page's charts for one entity, inside its detail modal. The tab supplies its own AnalyticsContext (range,
// percentile, refresh, and a custom window kept in component state, the entity as a fixed filter), so the same
// panels the Analytics page uses run here unchanged; "Open in Analytics" carries the filter and range over to
// the full page.

import { useCallback, useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Metric, Segmented, Tooltip } from '../../ui';
import { Close, Refresh } from '../../ui/Icons';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import StackedBarChart from '../StackedBarChart';
import { AnalyticsContext, frameState, useAnalytics, useAsyncData } from '../AnalyticsContext';
import { MISSING_VALUE, useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useAuth } from '../../../context/AuthContext';
import { useFormatters } from '../../../hooks/useFormatters';
import {
  ANALYTICS_BASE,
  DEFAULT_PERCENTILE,
  HTTP_PROTOCOLS,
  PERCENTILES,
  RANGE_KEYS,
  RANGES,
  SERIES_COLORS,
  SERIES_DASHES,
  STATUS_CLASSES,
  STATUS_STYLE,
  TCP_OUTCOMES,
  TCP_PROTOCOLS,
  analyticsQuery,
  historyLink,
  parseAnalyticsParams,
  windowFor,
  windowQuery,
} from '../../../utils/analytics';
import { useBreakdown, useBucketActions, useCounter, useOriginHealth, useSeries } from './surfaceHooks';
import { countValues, currentState, errorCount, latencyValues, noLatency, noRecords, responseTimes } from './originsData';
import { OriginHealthTimelinePanel, OriginLatencyPanel, OriginLoadPanel, StateBadge, useGroupLabel } from './OriginsPanels';
import ShareBars from './ShareBars';
import ConcurrencyPanel from './ConcurrencyPanel';
import { ChurnPanel } from './ConnectionsPanels';
import './surfaces.css';

/** The filter, Analytics view, and record kind of each entity kind. */
export const ENTITY_KINDS = {
  endpoint: { filter: 'endpoint', view: 'traffic', protocols: HTTP_PROTOCOLS },
  tcpEndpoint: { filter: 'tcpEndpoint', view: 'tcp', protocols: TCP_PROTOCOLS },
  origin: { filter: 'origin', view: 'origins', protocols: null },
  listener: { filter: 'listener', view: 'traffic', protocols: HTTP_PROTOCOLS },
  tcpListener: { filter: 'listener', view: 'tcp', protocols: TCP_PROTOCOLS },
};

/** Whether an entity kind counts connections (TCP) rather than requests. */
const isTcpKind = (kind) => kind === 'tcpEndpoint' || kind === 'tcpListener';

const LATENCY_LINES = ['p50', 'p95', 'p99', 'p999', 'avg'];
const OUTCOME_STYLE = {
  Clean: { color: 'var(--color-success)' },
  DialFailure: { color: 'var(--color-danger)' },
  ResetOrTimeout: { color: 'var(--color-warning)' },
  Rejected: { color: 'var(--color-chart-4)' },
  Drained: { color: 'var(--color-info)' },
};

/**
 * The context the detail tab provides: the same shape as the Analytics page's (AnalyticsView), with the entity
 * as a fixed filter, no filter changes, and history links on both history tabs.
 */
export function useEntityContext(kind, identifier, apiClient) {
  const [range, setRangeState] = useState('day');
  const [pct, setPct] = useState(DEFAULT_PERCENTILE);
  const [custom, setCustom] = useState(null);
  const [refreshKey, setRefreshKey] = useState(0);
  const pending = useRef(0);
  const [busy, setBusy] = useState(false);

  const params = useMemo(
    () => ({
      ...parseAnalyticsParams(''),
      range,
      pct,
      from: custom?.from ?? null,
      to: custom?.to ?? null,
      [ENTITY_KINDS[kind].filter]: identifier,
    }),
    [kind, identifier, range, pct, custom]
  );

  const track = useCallback((promise) => {
    pending.current += 1;
    setBusy(true);
    const settle = () => {
      pending.current = Math.max(0, pending.current - 1);
      if (pending.current === 0) setBusy(false);
    };
    promise.then(settle, settle);
    return promise;
  }, []);

  // eslint-disable-next-line react-hooks/exhaustive-deps
  const timeWindow = useMemo(() => windowFor(params), [params, refreshKey]);
  const catalogResult = useAsyncData(
    () => (apiClient ? apiClient.getAnalyticsCatalog(windowQuery(params)) : Promise.resolve(null)),
    ['catalog', windowQuery(params)],
    { refreshKey, track, enabled: Boolean(apiClient) }
  );

  const setRange = useCallback((value) => {
    setRangeState(value);
    setCustom(null);
  }, []);
  const setWindow = useCallback((fromMs, toMs) => {
    setCustom({ from: new Date(Math.min(fromMs, toMs)).toISOString(), to: new Date(Math.max(fromMs, toMs)).toISOString() });
  }, []);
  const historyLinkFor = useCallback((selection = {}) => historyLink(params, selection, ['requests', 'tcp-sessions']), [params]);
  const query = useCallback((overrides = {}) => analyticsQuery(params, overrides), [params]);

  const context = useMemo(
    () => ({
      view: ENTITY_KINDS[kind].view,
      params,
      query,
      window: timeWindow,
      refreshKey,
      track,
      catalog: catalogResult.data,
      setWindow,
      setFilter: null,
      setRange,
      historyLinkFor,
      embedded: true,
    }),
    [kind, params, query, timeWindow, refreshKey, track, catalogResult.data, setWindow, setRange, historyLinkFor]
  );

  return {
    context,
    busy,
    catalogError: catalogResult.error,
    custom,
    setPct,
    clearWindow: () => setCustom(null),
    refresh: () => {
      if (pending.current === 0) setRefreshKey((value) => value + 1);
    },
  };
}

/** The tab's own toolbar: range, the custom window chip, percentile, refresh, and the link to the full page. */
function EntityToolbar({ kind, identifier, state }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { params } = state.context;
  const query = new URLSearchParams({ [ENTITY_KINDS[kind].filter]: identifier });
  if (params.from && params.to) {
    query.set('from', params.from);
    query.set('to', params.to);
  } else query.set('range', params.range);
  if (params.pct !== DEFAULT_PERCENTILE) query.set('pct', params.pct);
  const href = `${ANALYTICS_BASE}/${ENTITY_KINDS[kind].view}?${query.toString()}`;

  return (
    <div className="sb-an-entity__toolbar" role="toolbar" aria-label={t('analytics.toolbar.label')}>
      <Segmented
        size="sm"
        ariaLabel={t('analytics.toolbar.range')}
        title={t('analytics.toolbar.rangeTip')}
        value={state.custom ? null : params.range}
        onChange={(value) => state.context.setRange(value)}
        options={RANGE_KEYS.map((key) => ({
          value: key,
          label: t(`chart.range${key.charAt(0).toUpperCase()}${key.slice(1)}`),
          title: t(`analytics.toolbar.range${key.charAt(0).toUpperCase()}${key.slice(1)}Tip`, { minutes: RANGES[key].bucketMinutes }),
        }))}
      />
      {state.custom ? (
        <span className="sb-an-chip sb-an-chip--window" title={t('analytics.toolbar.windowTip')}>
          <span>
            {t('analytics.toolbar.window', {
              from: fmt.dateTime(params.from, { dateStyle: 'short', timeStyle: 'short' }),
              to: fmt.dateTime(params.to, { dateStyle: 'short', timeStyle: 'short' }),
            })}
          </span>
          <Tooltip tip={t('analytics.toolbar.clearWindow')}>
            <button type="button" onClick={state.clearWindow} aria-label={t('analytics.toolbar.clearWindow')}>
              <Close size={12} />
            </button>
          </Tooltip>
        </span>
      ) : null}
      <label className="sb-an-entity__pct" title={t('analytics.toolbar.percentileTip')}>
        <span className="sb-an-field__label">{t('analytics.toolbar.percentile')}</span>
        <select className="sb-input" value={params.pct} onChange={(event) => state.setPct(event.target.value)}>
          {PERCENTILES.map((key) => (
            <option key={key} value={key}>
              {t(`analytics.percentiles.${key}`)}
            </option>
          ))}
        </select>
      </label>
      <span className="sb-an-toolbar__spacer" />
      <Tooltip tip={t('analytics.toolbar.refreshTip')}>
        <button
          type="button"
          className="sb-an-icon-btn"
          onClick={state.refresh}
          disabled={state.busy}
          aria-label={t('analytics.toolbar.refreshTip')}
        >
          <Refresh size={16} />
        </button>
      </Tooltip>
      <Link className="sb-an-link" to={href} title={t('analyticsSurfaces.entity.openPageTip')}>
        {t('analyticsSurfaces.entity.openPage')}
      </Link>
    </div>
  );
}

// ---------------------------------------------------------------------------------------------------------
// Charts shared by the tabs.

/** Requests (or connections) over time, stacked by status class, or by outcome for TCP endpoints. */
export function ActivityPanel({ protocols = null, byOutcome = false }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { catalog } = useAnalytics();
  const groupBy = byOutcome ? 'outcome' : 'statusClass';
  const result = useSeries({ metric: 'requests', groupBy, top: 8 }, { protocols });
  const { times, openIndex } = responseTimes(result.data);
  const { onSelect, onWindow } = useBucketActions(times);
  const order = byOutcome ? TCP_OUTCOMES : STATUS_CLASSES;
  const bySeries = Object.fromEntries((result.data?.series ?? []).map((entry) => [entry.value ?? entry.name, entry]));
  const series = order
    .filter((key) => bySeries[key])
    .map((key) => ({
      key,
      label: t(byOutcome ? `analyticsSurfaces.outcomes.${key}` : `analytics.statusClasses.${key}`),
      color: (byOutcome ? OUTCOME_STYLE[key] : STATUS_STYLE[key]).color,
      values: countValues(bySeries[key], 'count'),
    }));
  const title = t(byOutcome ? 'analyticsSurfaces.entity.connectionsTitle' : 'analyticsSurfaces.entity.requestsTitle');
  const total = result.data?.totals?.count;

  return (
    <ChartFrame
      title={title}
      state={frameState(result, catalog, noRecords)}
      notApplicable={result.notApplicable}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
      summary={total !== undefined ? t('analyticsSurfaces.entity.activitySummary', { count: f.count(total), errors: f.share(result.data?.totals?.errorRate) }) : ''}
      exportName={byOutcome ? 'connections-by-outcome' : 'requests-by-status'}
      table={{
        columns: [
          { key: 'time', label: t('analyticsSurfaces.columns.bucket'), render: (row) => fmt.dateTime(row.time), csv: (row) => new Date(row.time).toISOString() },
          ...series.map((item) => ({ key: `s-${item.key}`, label: item.label, render: (row) => f.count(row.values[item.key]), csv: (row) => row.values[item.key] })),
        ],
        rows: times.map((time, index) => ({ id: time, time, values: Object.fromEntries(series.map((item) => [item.key, item.values[index]])) })),
      }}
    >
      <StackedBarChart times={times} series={series} formatValue={f.count} onSelect={onSelect} onWindow={onWindow} openIndex={openIndex} ariaLabel={title} height={220} />
    </ChartFrame>
  );
}

/** p50, p95, p99, p99.9, and average of one latency kind over time (AD10). */
export function PercentilesPanel({ kind = 'total', helpKind = null, protocols = null, titleKey = 'analyticsSurfaces.entity.latencyTitle' }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { catalog, params } = useAnalytics();
  const result = useSeries({ metric: 'latency', latency: kind, percentiles: LATENCY_LINES.join(',') }, { protocols });
  const { times, openIndex } = responseTimes(result.data);
  const { onSelect, onWindow } = useBucketActions(times);
  const entry = result.data?.series?.[0];
  const series = LATENCY_LINES.map((key, index) => ({
    key,
    label: t(`analytics.percentiles.${key}`),
    color: SERIES_COLORS[index],
    dash: key === 'avg' ? '6,3' : SERIES_DASHES[index],
    values: latencyValues(entry, key),
  }));
  const title = t(titleKey);
  const totals = result.data?.totals?.latency;

  return (
    <ChartFrame
      title={title}
      help={t(`analyticsSurfaces.kinds.${helpKind ?? kind}`)}
      state={frameState(result, catalog, noLatency)}
      notApplicable={result.notApplicable}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={totals ? t('analyticsSurfaces.entity.latencySummary', { pct: t(`analytics.percentiles.${params.pct}`), value: f.latency(totals[params.pct]) }) : ''}
      exportName={`latency-${kind}`}
      table={{
        columns: [
          { key: 'time', label: t('analyticsSurfaces.columns.bucket'), render: (row) => fmt.dateTime(row.time), csv: (row) => new Date(row.time).toISOString() },
          ...series.map((item) => ({ key: `s-${item.key}`, label: item.label, render: (row) => f.latency(row.values[item.key]), csv: (row) => row.values[item.key] ?? '' })),
        ],
        rows: times.map((time, index) => ({ id: time, time, values: Object.fromEntries(series.map((item) => [item.key, item.values[index]])) })),
      }}
    >
      <MultiLineChart times={times} series={series} formatValue={f.latency} onSelect={onSelect} onWindow={onWindow} openIndex={openIndex} ariaLabel={title} height={220} />
    </ChartFrame>
  );
}

/** A share-bar breakdown (status codes, close reasons, endpoints serving an origin). */
export function SharePanel({ groupBy, titleKey, protocols = null, labelFor = null }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const groupLabel = useGroupLabel();
  const { catalog } = useAnalytics();
  const result = useBreakdown({ groupBy, top: 10 }, { protocols });
  const rows = (result.data?.rows ?? []).map((row) => {
    const key = row.other ? '(other)' : row.value ?? '(none)';
    return { key, label: labelFor && !row.other && row.value ? labelFor(row.value) : groupLabel(key), value: row.count ?? 0, share: (row.sharePercent ?? 0) / 100, errors: errorCount(row) };
  });
  const title = t(titleKey);
  return (
    <ChartFrame
      title={title}
      state={frameState(result, catalog, (data) => !(data.rows ?? []).some((row) => row.count > 0))}
      notApplicable={result.notApplicable}
      exportName={groupBy}
      table={{
        columns: [
          { key: 'label', label: t('analyticsSurfaces.columns.value') },
          { key: 'value', label: t('analyticsSurfaces.columns.count') },
          { key: 'share', label: t('analyticsSurfaces.columns.share'), render: (row) => f.share(row.share) },
        ],
        rows,
        rowKey: (row) => row.key,
      }}
    >
      <ShareBars label={title} rows={rows.map((row) => ({ ...row, text: `${f.count(row.value)} (${f.share(row.share)})` }))} />
    </ChartFrame>
  );
}

// ---------------------------------------------------------------------------------------------------------
// KPI tiles.

function Tile({ label, value, note = null, tone = 'neutral', tip }) {
  return (
    <div className="sb-an-kpi" title={tip}>
      <Metric label={label} value={value} note={note} tone={tone} />
    </div>
  );
}

function EntityKpis({ kind, identifier }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params } = useAnalytics();
  const pctLabel = t(`analytics.percentiles.${params.pct}`);
  const protocols = ENTITY_KINDS[kind].protocols;
  const latencyKind = kind === 'origin' ? 'origin' : 'total';
  const requests = useSeries({ metric: 'requests' }, { protocols });
  const latency = useSeries({ metric: 'latency', latency: latencyKind, percentiles: params.pct }, { protocols: kind === 'origin' ? HTTP_PROTOCOLS : protocols });
  const ejections = useCounter('Ejections', { groupBy: 'none' }, { enabled: kind === 'origin' });
  const checkFailures = useCounter('HealthCheckFailures', { groupBy: 'none' }, { enabled: kind === 'origin' });
  const health = useOriginHealth({ enabled: kind === 'origin' });
  const totals = requests.data?.totals;
  const rate = totals?.errorRate;
  const show = (result, read) => (result.error ? MISSING_VALUE : result.data ? read(result.data) : MISSING_VALUE);
  const own = health.data?.byIdentifier?.[identifier];
  const unit = isTcpKind(kind) ? 'connections' : 'requests';

  return (
    <div className="sb-an-kpis" data-testid="entity-kpis">
      <Tile
        label={t(`analyticsSurfaces.entity.kpi.${unit}`)}
        tip={t(`analyticsSurfaces.entity.kpi.${unit}Tip`)}
        value={show(requests, (data) => f.count(data.totals?.count))}
        note={totals?.peakRequestsPerSecond ? t('analytics.kpiNotes.peak', { value: f.rate(totals.peakRequestsPerSecond) }) : null}
      />
      <Tile
        label={t('analyticsSurfaces.entity.kpi.errorRate')}
        tip={t('analyticsSurfaces.entity.kpi.errorRateTip')}
        value={show(requests, () => f.share(rate))}
        tone={rate > 0.05 ? 'danger' : rate > 0.01 ? 'warning' : 'neutral'}
        note={totals ? t('analytics.kpiNotes.errors', { value: f.count(errorCount(totals)), count: errorCount(totals) }) : null}
      />
      <Tile
        label={t(`analyticsSurfaces.entity.kpi.latency.${latencyKind === 'origin' ? 'origin' : isTcpKind(kind) ? 'duration' : 'total'}`, { pct: pctLabel })}
        tip={t(`analyticsSurfaces.kinds.${isTcpKind(kind) ? 'duration' : latencyKind}`)}
        value={latency.notApplicable ? MISSING_VALUE : show(latency, (data) => f.latency(data.totals?.latency?.[params.pct]))}
      />
      <Tile label={t('analyticsSurfaces.columns.bytesIn')} tip={t('analyticsSurfaces.entity.kpi.bytesInTip')} value={show(requests, (data) => f.bytes(data.totals?.bytesIn))} />
      <Tile label={t('analyticsSurfaces.columns.bytesOut')} tip={t('analyticsSurfaces.entity.kpi.bytesOutTip')} value={show(requests, (data) => f.bytes(data.totals?.bytesOut))} />
      {kind === 'origin' ? (
        <>
          <Tile
            label={t('analyticsSurfaces.columns.state')}
            tip={t('analyticsSurfaces.columns.stateTip')}
            value={health.data ? <StateBadge state={currentState(own)} /> : MISSING_VALUE}
            note={t('analytics.kpiNotes.live')}
          />
          <Tile label={t('analyticsSurfaces.columns.ewma')} tip={t('analyticsSurfaces.columns.ewmaTip')} value={f.latency(own?.latencyEwmaMs)} note={t('analytics.kpiNotes.live')} />
          <Tile
            label={t('analyticsSurfaces.entity.kpi.ejections')}
            tip={t('analyticsSurfaces.entity.kpi.ejectionsTip')}
            value={show(ejections, (data) => f.count(data.totals?.counterValue ?? 0))}
            tone={ejections.data?.totals?.counterValue ? 'warning' : 'neutral'}
          />
          <Tile
            label={t('analyticsSurfaces.entity.kpi.checkFailures')}
            tip={t('analyticsSurfaces.entity.kpi.checkFailuresTip')}
            value={show(checkFailures, (data) => f.count(data.totals?.counterValue ?? 0))}
            tone={checkFailures.data?.totals?.counterValue ? 'warning' : 'neutral'}
          />
        </>
      ) : null}
    </div>
  );
}

// ---------------------------------------------------------------------------------------------------------

function EntityCharts({ kind, identifier }) {
  if (kind === 'endpoint') {
    return (
      <>
        <EntityKpis kind={kind} identifier={identifier} />
        <ActivityPanel protocols={HTTP_PROTOCOLS} />
        <PercentilesPanel kind="total" protocols={HTTP_PROTOCOLS} />
        <div className="sb-an-grid">
          <SharePanel groupBy="statusCode" titleKey="analyticsSurfaces.entity.statusCodesTitle" protocols={HTTP_PROTOCOLS} />
          <SharePanel groupBy="protocol" titleKey="analyticsSurfaces.entity.protocolsTitle" protocols={HTTP_PROTOCOLS} />
        </div>
        <OriginLoadPanel kind="http" />
      </>
    );
  }
  if (kind === 'listener') {
    return (
      <>
        <EntityKpis kind={kind} identifier={identifier} />
        <ActivityPanel protocols={HTTP_PROTOCOLS} />
        <PercentilesPanel kind="total" protocols={HTTP_PROTOCOLS} />
        <div className="sb-an-grid">
          <SharePanel groupBy="protocol" titleKey="analyticsSurfaces.entity.protocolsTitle" protocols={HTTP_PROTOCOLS} />
          <SharePanel groupBy="statusCode" titleKey="analyticsSurfaces.entity.statusCodesTitle" protocols={HTTP_PROTOCOLS} />
        </div>
        <SharePanel groupBy="endpoint" titleKey="analyticsSurfaces.entity.endpointsTitle" protocols={HTTP_PROTOCOLS} />
        <div className="sb-an-grid">
          <ConcurrencyPanel scope="all" />
          <ChurnPanel />
        </div>
      </>
    );
  }
  if (kind === 'tcpListener') {
    return (
      <>
        <EntityKpis kind={kind} identifier={identifier} />
        <ActivityPanel protocols={TCP_PROTOCOLS} byOutcome />
        <PercentilesPanel kind="total" helpKind="duration" protocols={TCP_PROTOCOLS} titleKey="analyticsSurfaces.entity.durationTitle" />
        <div className="sb-an-grid">
          <SharePanel groupBy="closeReason" titleKey="analyticsSurfaces.entity.closeReasonsTitle" protocols={TCP_PROTOCOLS} />
          <PercentilesPanel kind="tcpOriginConnect" titleKey="analyticsSurfaces.entity.dialTitle" />
        </div>
        <OriginLoadPanel kind="tcp" />
        <div className="sb-an-grid">
          <ConcurrencyPanel scope="tcp" />
          <ChurnPanel />
        </div>
      </>
    );
  }
  if (kind === 'tcpEndpoint') {
    return (
      <>
        <EntityKpis kind={kind} identifier={identifier} />
        <ActivityPanel protocols={TCP_PROTOCOLS} byOutcome />
        <PercentilesPanel kind="total" helpKind="duration" protocols={TCP_PROTOCOLS} titleKey="analyticsSurfaces.entity.durationTitle" />
        <div className="sb-an-grid">
          <SharePanel groupBy="closeReason" titleKey="analyticsSurfaces.entity.closeReasonsTitle" protocols={TCP_PROTOCOLS} />
          <PercentilesPanel kind="tcpOriginConnect" titleKey="analyticsSurfaces.entity.dialTitle" />
        </div>
        <OriginLoadPanel kind="tcp" />
      </>
    );
  }
  return (
    <>
      <EntityKpis kind={kind} identifier={identifier} />
      <OriginHealthTimelinePanel />
      <ActivityPanel />
      <OriginLatencyPanel />
      <div className="sb-an-grid">
        <SharePanel groupBy="endpoint" titleKey="analyticsSurfaces.entity.endpointsTitle" protocols={HTTP_PROTOCOLS} />
        <SharePanel groupBy="tcpEndpoint" titleKey="analyticsSurfaces.entity.tcpEndpointsTitle" protocols={TCP_PROTOCOLS} />
      </div>
    </>
  );
}

/**
 * The Analytics tab of a detail view.
 * @param {'endpoint'|'tcpEndpoint'|'origin'|'listener'|'tcpListener'} kind `listener` is an HTTP listener.
 * @param {string} identifier The endpoint, TCP endpoint, or origin identifier, or the listener Id.
 */
export default function EntityAnalytics({ kind, identifier }) {
  const { apiClient } = useAuth();
  const state = useEntityContext(kind, identifier, apiClient);
  return (
    <AnalyticsContext.Provider value={state.context}>
      <div className="sb-an-entity" data-testid={`entity-analytics-${kind}`}>
        <EntityToolbar kind={kind} identifier={identifier} state={state} />
        <EntityCharts kind={kind} identifier={identifier} />
      </div>
    </AnalyticsContext.Provider>
  );
}

