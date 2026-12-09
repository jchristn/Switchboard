import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useFormatters } from '../../hooks/useFormatters';
import {
  PageHeader,
  Metric,
  ActivityChart,
  rangeWindow,
  EmptyState,
  Icons,
} from '../ui';
import './OverviewView.css';
import { summarizeBuckets } from '../../utils/timeseries';
import ListenerKpiStrip from '../analytics/panels/ListenerKpiStrip';
import { storageWarnings } from '../../utils/storage';

const POLL_MS = 30000;

// Origin health is sampled from one bounded page; the tile says so when there are more origins than that.
const HEALTH_SAMPLE = 100;

// Counts come from TotalRecords of a one-record enumeration; nothing is loaded just to be counted.
const COUNT_QUERY = { maxResults: 1 };

// Pull the value out of a Promise.allSettled result, or null when it rejected.
function settled(result) {
  return result && result.status === 'fulfilled' ? result.value : null;
}

// Configuration check issues listed one by one; the rest are counted in one item.
const CONFIG_ISSUES_SHOWN = 5;

/**
 * Draining origins from one page of /origins/health: each draining origin, and each draining instance of an
 * expanded origin that is not itself draining (an instance drained by its own name). An expanded origin's drain
 * covers its instances, so they are not listed again.
 */
export function drainingOrigins(originHealth) {
  const list = [];
  for (const h of Array.isArray(originHealth?.objects) ? originHealth.objects : []) {
    if (h.draining) {
      list.push({ identifier: h.identifier, name: h.name || h.identifier });
      continue;
    }
    for (const instance of Array.isArray(h.instances) ? h.instances : []) {
      if (instance.draining) list.push({ identifier: instance.identifier, address: instance.address, parent: h.name || h.identifier });
    }
  }
  return list;
}

/** Errors, then warnings, of a /config/validate response, at most CONFIG_ISSUES_SHOWN. */
export function configIssues(validation) {
  const errors = (Array.isArray(validation?.errors) ? validation.errors : []).map((issue) => ({ ...issue, severity: 'error' }));
  const warnings = (Array.isArray(validation?.warnings) ? validation.warnings : []).map((issue) => ({ ...issue, severity: 'warning' }));
  return [...errors, ...warnings].slice(0, CONFIG_ISSUES_SHOWN);
}

/** Issues of a /config/validate response beyond the ones listed (the counts are the full counts). */
export function configHidden(validation) {
  if (!validation) return 0;
  const total = (validation.errorCount ?? validation.errors?.length ?? 0) + (validation.warningCount ?? validation.warnings?.length ?? 0);
  return Math.max(0, total - configIssues(validation).length);
}

// Codes worded by the dashboard; any other issue shows the server's message.
const CONFIG_CODES = ['EndpointListenersNotFound', 'EndpointListenerNotFound', 'ListenerWithoutEndpoints', 'HookHandlerNotRegistered'];

/** The attention item of one configuration issue: its words and the page where it is fixed. */
function configAlert(issue, t) {
  // HookHandlerNotRegistered for a TCP endpoint (hook TcpSession) has its own words and is fixed on TCP Endpoints;
  // for a WebSocket interceptor (hook WebSocket) it has its own words and is fixed on API Endpoints.
  const tcpHook = issue.code === 'HookHandlerNotRegistered' && issue.hook === 'TcpSession';
  const webSocketHook = issue.code === 'HookHandlerNotRegistered' && issue.hook === 'WebSocket';
  const to = tcpHook ? '/dashboard/tcp-endpoints'
    : issue.endpoint ? '/dashboard/endpoints' : issue.listener ? '/dashboard/listeners' : issue.origin ? '/dashboard/origins' : '/dashboard/settings';
  const key = tcpHook ? 'HookHandlerNotRegisteredTcp' : webSocketHook ? 'HookHandlerNotRegisteredWebSocket' : issue.code;
  const message = CONFIG_CODES.includes(issue.code)
    ? t(`overview.attnConfig.${key}`, { endpoint: issue.endpoint ?? '', listener: issue.listener ?? '', handler: issue.handler ?? '' })
    : t(issue.severity === 'error' ? 'overview.attnConfigError' : 'overview.attnConfigWarning', { message: issue.message ?? issue.code ?? '' });
  return { message, tip: t('overview.attnConfigTip'), to };
}

// Success-rate → tone. successRate is a 0-100 percentage.
function rateTone(rate) {
  if (rate == null) return 'neutral';
  if (rate >= 99) return 'success';
  if (rate >= 90) return 'warning';
  return 'danger';
}

function OverviewView() {
  const { apiClient } = useAuth();
  const { t } = useTranslation();
  const fmt = useFormatters();
  const navigate = useNavigate();

  const [rangeId, setRangeId] = useState('hour');
  const [loading, setLoading] = useState(true);
  const [chartLoading, setChartLoading] = useState(false);
  const [lastLoaded, setLastLoaded] = useState(null);
  const [timeseries, setTimeseries] = useState([]);
  const [seriesNowMs, setSeriesNowMs] = useState(null);
  const [data, setData] = useState({
    origins: null,
    endpoints: null,
    stats: null,
    credentials: null,
    blockedHeaders: null,
    originHealth: null,
    storage: null,
    instance: null,
    validation: null,
  });

  // Keep a mounted flag so async completions after unmount don't set state.
  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const loadData = useCallback(
    async (range, background = false) => {
      // Explicit loads (first load, range change, refresh) show the chart's loading overlay; the
      // 30-second background poll refreshes quietly so the chart does not flash.
      if (!background) setChartLoading(true);
      // Aligned to the chart's bucket grid (same window as Request History); an unaligned
      // "now minus the window" start made server buckets straddle chart buckets.
      const win = rangeWindow(range);
      const timeseriesArgs = { start: win.start, end: win.end, intervalMinutes: win.intervalMinutes };

      const results = await Promise.allSettled([
        apiClient.enumerateOrigins(COUNT_QUERY),
        apiClient.enumerateEndpoints(COUNT_QUERY),
        apiClient.getHistoryStats(),
        apiClient.enumerateCredentials(COUNT_QUERY),
        apiClient.enumerateBlockedHeaders(COUNT_QUERY),
        apiClient.getHistoryTimeseries(timeseriesArgs),
        apiClient.enumerateOriginsHealth({ maxResults: HEALTH_SAMPLE, ordering: 'NameAscending' }),
        // AN-70: database size and free disk; a server without the route leaves the Database tile out.
        Promise.resolve().then(() => apiClient.getAnalyticsStorage()),
        // UT-04: this instance's readiness (a drained instance answers 503 on /_sb/ready) and the configuration
        // check of the stored configuration (an empty body validates what is stored).
        Promise.resolve().then(() => apiClient.getInstanceStatus()),
        Promise.resolve().then(() => apiClient.validateConfig()),
      ]);

      if (!mountedRef.current) return;

      const [origins, endpoints, stats, credentials, blockedHeaders, series, originHealth, storage, instance, validation] = results;

      setData((prev) => ({
        origins: settled(origins) ?? prev.origins,
        endpoints: settled(endpoints) ?? prev.endpoints,
        stats: settled(stats) ?? prev.stats,
        credentials: settled(credentials) ?? prev.credentials,
        blockedHeaders: settled(blockedHeaders) ?? prev.blockedHeaders,
        originHealth: settled(originHealth) ?? prev.originHealth,
        storage: settled(storage) ?? prev.storage,
        instance: settled(instance) ?? prev.instance,
        validation: settled(validation) ?? prev.validation,
      }));

      // Timeseries endpoint is new; if it 404s (rejected) show the chart empty
      // rather than surfacing an error on the page.
      // The endpoint returns { startUtc, endUtc, intervalMinutes, buckets: [...] }; the chart wants the buckets.
      const seriesValue = settled(series);
      setSeriesNowMs(win.endMs);
      setTimeseries(
        Array.isArray(seriesValue?.buckets)
          ? seriesValue.buckets
          : Array.isArray(seriesValue)
            ? seriesValue
            : []
      );

      setLastLoaded(new Date());
      setLoading(false);
      setChartLoading(false);
    },
    [apiClient]
  );

  // Load on mount and whenever the range changes; poll every 30s. Changing the
  // range resets the interval and triggers an immediate reload for that window.
  useEffect(() => {
    loadData(rangeId);
    const interval = setInterval(() => loadData(rangeId, true), POLL_MS);
    return () => clearInterval(interval);
  }, [rangeId, loadData]);

  const {
    origins,
    endpoints,
    stats,
    credentials,
    blockedHeaders,
    originHealth,
    storage,
    instance,
    validation,
  } = data;

  const countOf = (result) => (result && Number.isFinite(result.totalRecords) ? result.totalRecords : null);
  const originCount = countOf(origins);
  // Health comes from /origins/health (one bounded page); /origins returns configuration only.
  const healthList = Array.isArray(originHealth?.objects) ? originHealth.objects : [];
  const healthSampled = (originHealth?.totalRecords ?? 0) > healthList.length;
  const healthyOrigins = healthList.filter((h) => h.isHealthy === true).length;
  const unhealthyOrigins = useMemo(
    () => (Array.isArray(originHealth?.objects) ? originHealth.objects.filter((h) => h.isHealthy === false) : []),
    [originHealth]
  );
  const endpointCount = countOf(endpoints);
  // Request tiles describe the chart's selected range so the numbers and the bars agree; all-time
  // totals from /history/stats appear as notes.
  const rangeSummary = useMemo(() => summarizeBuckets(timeseries), [timeseries]);
  const totalRequests = rangeSummary.total;
  const failedRequests = rangeSummary.failure;
  const successRate = rangeSummary.successRate;
  const credentialCount = countOf(credentials);
  const blockedHeaderCount = countOf(blockedHeaders);

  const num = (v) => (v == null ? '—' : fmt.number(v));

  // Attention alerts: a drained instance, draining origins and instances, configuration check issues (UT-04),
  // known-unhealthy origins, non-zero failures, and storage warnings (AN-70).
  const alerts = useMemo(() => {
    const list = [];
    if (instance?.state === 'Drained') {
      list.push({
        id: 'instance-drained',
        message: t('overview.attnInstanceDrained'),
        tip: t('overview.attnInstanceDrainedTip'),
        to: '/dashboard/settings#settings-section-instancePanel',
      });
    }
    drainingOrigins(originHealth).forEach((d) => {
      list.push({
        id: `draining-${d.identifier}`,
        message: d.parent
          ? t('overview.attnInstanceDraining', { name: d.address || d.identifier, origin: d.parent })
          : t('overview.attnOriginDraining', { name: d.name }),
        tip: t('overview.attnOriginDrainingTip'),
        to: '/dashboard/origins',
      });
    });
    configIssues(validation).forEach((issue, index) => {
      list.push({ id: `config-${index}`, ...configAlert(issue, t) });
    });
    const hidden = configHidden(validation);
    if (hidden > 0) {
      list.push({
        id: 'config-more',
        message: t('overview.attnConfigMore', { number: fmt.number(hidden) }),
        tip: t('overview.attnConfigTip'),
        to: '/dashboard/endpoints',
      });
    }
    unhealthyOrigins.forEach((o) => {
      list.push({
        id: `origin-${o.identifier}`,
        message: t('overview.attnUnhealthyOrigin', { name: o.name || o.identifier }),
        tip: t('overview.attnUnhealthyOriginTip'),
        to: '/dashboard/origins',
      });
    });
    if (failedRequests > 0) {
      list.push({
        id: 'failures',
        message: t('overview.attnFailures', { count: failedRequests }),
        tip: t('overview.attnFailuresTip'),
        to: '/dashboard/analytics/requests?failed=1',
      });
    }
    storageWarnings(storage).forEach((warning) => {
      list.push({
        id: `storage-${warning}`,
        message: t(`storage.attention.${warning}`, { free: fmt.bytes(storage.freeDiskBytes ?? 0) }),
        tip: t('storage.attention.tip'),
        to: '/dashboard/analytics/instances#an-70',
      });
    });
    return list;
  }, [instance, originHealth, validation, unhealthyOrigins, failedRequests, storage, fmt, t]);

  const quickActions = [
    {
      id: 'add-origin',
      icon: <Icons.Server size={20} />,
      title: t('overview.qaAddOrigin'),
      hint: t('overview.qaAddOriginHint'),
      tip: t('overview.qaAddOriginTip'),
      to: '/dashboard/origins',
    },
    {
      id: 'add-endpoint',
      icon: <Icons.Route size={20} />,
      title: t('overview.qaAddEndpoint'),
      hint: t('overview.qaAddEndpointHint'),
      tip: t('overview.qaAddEndpointTip'),
      to: '/dashboard/endpoints',
    },
    {
      id: 'api-explorer',
      icon: <Icons.Terminal size={20} />,
      title: t('overview.qaApiExplorer'),
      hint: t('overview.qaApiExplorerHint'),
      tip: t('overview.qaApiExplorerTip'),
      to: '/dashboard/api-explorer',
    },
    {
      id: 'view-failures',
      icon: <Icons.Warning size={20} />,
      title: t('overview.qaViewFailures'),
      hint: t('overview.qaViewFailuresHint'),
      tip: t('overview.qaViewFailuresTip'),
      to: '/dashboard/analytics/requests?failed=1',
    },
  ];

  if (loading) {
    return (
      <div className="ov">
        <PageHeader title={t('overview.title')} subtitle={t('overview.subtitle')} />
        <div className="ov-loading" role="status" aria-live="polite">
          <span className="ov-spinner" aria-hidden="true" />
          <span>{t('common.loading')}</span>
        </div>
      </div>
    );
  }

  return (
    <div className="ov">
      <PageHeader title={t('overview.title')} subtitle={t('overview.subtitle')} />

      {/* KPI tiles */}
      <div className="ov-kpis">
        <div className="ov-kpi" title={t('overview.kpiOriginsTip')}>
          <Metric
            label={t('overview.kpiOrigins')}
            value={num(originCount)}
            note={
              originCount == null
                ? null
                : healthSampled
                  ? t('overview.kpiOriginsNoteSampled', { healthy: healthyOrigins, checked: healthList.length, total: originCount })
                  : t('overview.kpiOriginsNote', { healthy: healthyOrigins, total: originCount })
            }
            tone={unhealthyOrigins.length > 0 ? 'danger' : 'neutral'}
            icon={<Icons.Server size={18} />}
            onClick={() => navigate('/dashboard/origins')}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiEndpointsTip')}>
          <Metric
            label={t('overview.kpiEndpoints')}
            value={num(endpointCount)}
            icon={<Icons.Route size={18} />}
            onClick={() => navigate('/dashboard/endpoints')}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiRequestsTip')}>
          <Metric
            label={t('overview.kpiRequests')}
            value={num(totalRequests)}
            note={stats ? t('kpi.allTimeCount', { count: num(stats.totalRequests ?? 0) }) : null}
            icon={<Icons.History size={18} />}
            onClick={() => navigate('/dashboard/analytics/requests')}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiFailuresTip')}>
          <Metric
            label={t('overview.kpiFailures')}
            value={num(failedRequests)}
            note={stats ? t('kpi.allTimeCount', { count: num(stats.failedRequests ?? 0) }) : null}
            tone={failedRequests > 0 ? 'danger' : 'neutral'}
            icon={<Icons.Warning size={18} />}
            onClick={() => navigate('/dashboard/analytics/requests?failed=1')}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiSuccessRateTip')}>
          <Metric
            label={t('overview.kpiSuccessRate')}
            // UT-14: no requests in the range is one empty state, not a dash over a 0% of nothing; the all-time
            // rate is a note only when something was ever recorded.
            value={successRate != null ? fmt.percent(successRate) : t('overview.kpiSuccessRateNone')}
            className={successRate != null ? '' : 'ov-metric--empty'}
            note={stats?.successRate != null && (stats.totalRequests ?? 0) > 0 ? t('kpi.allTimeRate', { rate: fmt.percent(stats.successRate) }) : null}
            tone={rateTone(successRate)}
            icon={<Icons.Gauge size={18} />}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiCredentialsTip')}>
          <Metric
            label={t('overview.kpiCredentials')}
            value={num(credentialCount)}
            icon={<Icons.Key size={18} />}
            onClick={() => navigate('/dashboard/credentials')}
          />
        </div>
        <div className="ov-kpi" title={t('overview.kpiBlockedHeadersTip')}>
          <Metric
            label={t('overview.kpiBlockedHeaders')}
            value={num(blockedHeaderCount)}
            icon={<Icons.Shield size={18} />}
            onClick={() => navigate('/dashboard/blocked-headers')}
          />
        </div>
        {storage ? (
          <div className="ov-kpi" title={t('storage.kpi.tip')}>
            <Metric
              label={t('storage.kpi.label')}
              value={fmt.bytes(storage.databaseBytes)}
              note={storage.freeDiskBytes != null ? t('storage.kpi.note', { free: fmt.bytes(storage.freeDiskBytes) }) : null}
              tone={storageWarnings(storage).includes('LowFreeDisk') ? 'danger' : storageWarnings(storage).length ? 'warning' : 'neutral'}
              icon={<Icons.Analytics size={18} />}
              onClick={() => navigate('/dashboard/analytics/instances#an-70')}
            />
          </div>
        ) : null}
      </div>

      {/* One tile per HTTP and TCP listener (AN-03); absent on a server without the analytics routes. */}
      <ListenerKpiStrip />

      <div className="ov-columns">
        {/* Quick actions */}
        <section className="ov-panel" aria-label={t('overview.quickActions')}>
          <h2 className="ov-panel__title" title={t('overview.quickActionsTip')}>
            {t('overview.quickActions')}
          </h2>
          <div className="ov-actions">
            {quickActions.map((qa) => (
              <button
                key={qa.id}
                type="button"
                className="ov-action"
                title={qa.tip}
                onClick={() => navigate(qa.to)}
              >
                <span className="ov-action__icon" aria-hidden="true">{qa.icon}</span>
                <span className="ov-action__body">
                  <span className="ov-action__title">{qa.title}</span>
                  <span className="ov-action__hint">{qa.hint}</span>
                </span>
                <span className="ov-action__arrow" aria-hidden="true">
                  <Icons.ArrowRight size={16} />
                </span>
              </button>
            ))}
          </div>
        </section>

        {/* Attention */}
        <section
          className={`ov-panel ${alerts.length === 0 ? 'ov-panel--attention-empty' : ''}`.trim()}
          aria-label={t('overview.attention')}
        >
          <h2 className="ov-panel__title" title={t('overview.attentionTip')}>
            {t('overview.attention')}
          </h2>
          {alerts.length === 0 ? (
            <div className="ov-attention-empty" title={t('overview.attentionNoneTip')}>
              <EmptyState
                icon={<Icons.Check size={28} />}
                message={t('overview.attentionNone')}
              />
            </div>
          ) : (
            <ul className="ov-alerts">
              {alerts.map((alert) => (
                <li key={alert.id}>
                  <button
                    type="button"
                    className="ov-alert"
                    title={alert.tip}
                    onClick={() => navigate(alert.to)}
                  >
                    <span className="ov-alert__icon" aria-hidden="true">
                      <Icons.Warning size={18} />
                    </span>
                    <span className="ov-alert__message">{alert.message}</span>
                    <span className="ov-alert__arrow" aria-hidden="true">
                      <Icons.ArrowRight size={16} />
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>

      {/* Request activity chart */}
      <section className="ov-panel" aria-label={t('chart.title')} title={t('overview.chartTip')}>
        <ActivityChart
          exportName="overview-activity"
          data={timeseries}
          rangeId={rangeId}
          onRangeChange={setRangeId}
          onBucketClick={() => navigate('/dashboard/analytics/requests')}
          onRefresh={() => loadData(rangeId)}
          loading={chartLoading}
          nowMs={seriesNowMs || undefined}
          title={t('chart.title')}
        />
        {lastLoaded && (
          <div
            className="ov-updated"
            title={t('overview.lastUpdatedTip', {
              time: fmt.dateTime(lastLoaded, { dateStyle: 'full', timeStyle: 'long' }),
            })}
          >
            {t('overview.lastUpdated', { time: fmt.relative(lastLoaded) })}
          </div>
        )}
      </section>
    </div>
  );
}

export default OverviewView;
