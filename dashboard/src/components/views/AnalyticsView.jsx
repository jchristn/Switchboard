// Analytics (../../../../archive/V7_ANALYTICS_PLAN.md F6): Request History as the first tab (AD6), plus pre-aggregated rollups of
// every request and TCP connection on every listener, and sampled gauges, over the last hour, day, week, or
// month. Modeled on PepperX `views/AnalyticsView.jsx`.
//
// Layout, top to bottom: the page header (its title names the current view, its share menu copies a link), the
// toolbar (the view selector, one range control, and the filters, outside every chart), and the active view's
// panel. The view is in the route (`/dashboard/analytics/:view`); range, window, filters, auto refresh, and
// percentile live in the query string (useAnalyticsParams), so switching views keeps them and one link pins all
// of it (AN-38).

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link, Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import { Badge, PageHeader } from '../ui';
import { copyText } from '../ui/CopyButton';
import HistoryView from './HistoryView';
import ManagementHistoryView from './ManagementHistoryView';
import TcpSessionsView from './TcpSessionsView';
import AnalyticsToolbar from '../analytics/AnalyticsToolbar';
import AnalyticsViewSelect from '../analytics/AnalyticsViewSelect';
import ShareMenu from '../analytics/ShareMenu';
import KpiRow from '../analytics/KpiRow';
import { AnalyticsEmpty } from '../analytics/ChartFrame';
import { AnalyticsContext, useAsyncData } from '../analytics/AnalyticsContext';
import { viewUsesPercentile } from '../analytics/kpis';
import { VIEW_PANELS } from '../analytics/panels';
import { useAnalyticsParams } from '../../hooks/useAnalyticsParams';
import { analyticsMockScenario } from '../../utils/api';
import {
  ANALYTICS_BASE,
  CHART_VIEWS,
  DEFAULT_VIEW,
  VIEW_HIDDEN_CONTROLS,
  VIEW_SURFACES,
  historyLink,
  isAnalyticsUnavailable,
  windowFor,
  windowQuery,
  writeAnalyticsParams,
} from '../../utils/analytics';
import '../analytics/Analytics.css';

/**
 * History tabs with a panel. `adminOnly` tabs are left out of the view selector for other users; opening one
 * anyway shows the panel's own administrators-only notice. Each tab's old standalone address redirects here
 * (App.jsx). TCP Sessions (F11.6) is also where the click-through from TCP charts (`historyLink`) lands.
 */
export const HISTORY_PANELS = {
  requests: {
    adminOnly: false,
    Panel: function RequestsPanel() {
      return <HistoryView embedded />;
    },
  },
  'tcp-sessions': {
    adminOnly: false,
    Panel: function TcpSessionsPanel() {
      return <TcpSessionsView embedded />;
    },
  },
  management: {
    adminOnly: true,
    Panel: function ManagementPanel() {
      return <ManagementHistoryView embedded />;
    },
  },
};

const HISTORY_TAB_KEYS = Object.keys(HISTORY_PANELS);

/** Every view with a route, in selector order. */
export const ROUTED_VIEWS = [...HISTORY_TAB_KEYS, ...CHART_VIEWS];

/** The views the selector offers this user. */
export function availableViews(isAdmin) {
  return ROUTED_VIEWS.filter((key) => isAdmin || !HISTORY_PANELS[key]?.adminOnly);
}

/** History tabs a chart's click-through may open (HTTP buckets open `requests`, TCP buckets `tcp-sessions`). */
const CLICK_THROUGH_TABS = HISTORY_TAB_KEYS.filter((key) => !HISTORY_PANELS[key].adminOnly);

export default function AnalyticsView() {
  const { view } = useParams();
  const location = useLocation();
  if (!ROUTED_VIEWS.includes(view)) {
    return <Navigate to={`${ANALYTICS_BASE}/${DEFAULT_VIEW}${location.search}`} replace />;
  }
  return <AnalyticsPage view={view} />;
}

/** The placeholder panel of a chart view: the surfaces that will fill it, and the click-through to history. */
function ViewPlaceholder({ view, historyHref }) {
  const { t } = useTranslation();
  return (
    <section className="sb-an-placeholder" aria-labelledby={`analytics-placeholder-${view}`}>
      <h2 className="sb-an-placeholder__title" id={`analytics-placeholder-${view}`}>
        {t('analytics.placeholder.title')}
      </h2>
      <p className="sb-an-placeholder__body">{t(`analytics.views.${view}.about`)}</p>
      <p className="sb-an-placeholder__surfaces" title={t('analytics.placeholder.surfacesTip')}>
        {t('analytics.placeholder.surfaces', { surfaces: VIEW_SURFACES[view].join(', ') })}
      </p>
      {historyHref ? (
        <Link className="sb-an-link" to={historyHref} title={t('analytics.chart.openHistoryTip')}>
          {t('analytics.placeholder.openHistory')}
        </Link>
      ) : null}
    </section>
  );
}

function AnalyticsPage({ view }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const { params, search, setRange, setWindow, clearWindow, setFilter, clearFilters, setRefresh, setPercentile, setPanelSetting, query } =
    useAnalyticsParams();
  const history = Boolean(HISTORY_PANELS[view]);

  const [refreshKey, setRefreshKey] = useState(0);
  const pending = useRef(0);
  const [busy, setBusy] = useState(false);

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

  const refresh = useCallback(() => {
    if (pending.current > 0) return;
    setRefreshKey((value) => value + 1);
  }, []);

  // Auto refresh: a tick is skipped while a load is still running or the tab is hidden.
  useEffect(() => {
    if (!params.refresh || history) return undefined;
    const id = setInterval(() => {
      if (typeof document !== 'undefined' && document.hidden) return;
      refresh();
    }, params.refresh * 1000);
    return () => clearInterval(id);
  }, [params.refresh, history, refresh]);

  // `now` moves on every refresh, so a preset range slides forward with auto refresh.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const timeWindow = useMemo(() => windowFor(params), [params, refreshKey]);

  const catalogResult = useAsyncData(
    () => (apiClient ? apiClient.getAnalyticsCatalog(windowQuery(params)) : Promise.resolve(null)),
    ['catalog', windowQuery(params)],
    { refreshKey, track, enabled: !history && Boolean(apiClient) }
  );
  const catalog = catalogResult.data;
  const unavailable = isAnalyticsUnavailable(catalogResult.error);

  const historyLinkFor = useCallback((selection = {}) => historyLink(params, selection, CLICK_THROUGH_TABS), [params]);

  // "Part of this window is older than the stored history" is said once for the page, above the KPI row, when any
  // chart's answer is partial (ChartFrame reports it), instead of on every chart. It is keyed to the view and the
  // window, so it clears when either changes.
  const partialKey = `${view}|${JSON.stringify(windowQuery(params))}`;
  const partialKeyRef = useRef(partialKey);
  partialKeyRef.current = partialKey;
  const [partialFor, setPartialFor] = useState(null);
  const reportPartial = useCallback(() => setPartialFor(partialKeyRef.current), []);

  const context = useMemo(
    () => ({ view, params, query, search, setPanelSetting, window: timeWindow, refreshKey, refresh, track, catalog, setWindow, setFilter, setRange, historyLinkFor, reportPartial }),
    [view, params, query, search, setPanelSetting, timeWindow, refreshKey, refresh, track, catalog, setWindow, setFilter, setRange, historyLinkFor, reportPartial]
  );

  const mock = analyticsMockScenario();

  // Share links (AN-38): this view as it is (a preset range keeps sliding), or pinned to the exact window shown.
  const copyLink = async (pinned) => {
    let target = `${window.location.origin}${ANALYTICS_BASE}/${view}`;
    let queryString = search;
    if (pinned && !history) {
      queryString = writeAnalyticsParams(search, {
        from: new Date(timeWindow.fromMs).toISOString(),
        to: new Date(Math.min(timeWindow.toMs, Date.now())).toISOString(),
        refresh: 0,
      }).toString();
    }
    if (queryString) target += `?${queryString}`;
    if (await copyText(target)) showSuccess(t('analytics.share.copied'));
    else showError(t('analytics.share.copyFailed'));
  };
  const shareItems = [
    { key: 'link', label: t('analytics.share.copyLink'), title: t('analytics.share.copyLinkTip'), onSelect: () => copyLink(false) },
    history ? null : { key: 'pinned', label: t('analytics.share.copyPinned'), title: t('analytics.share.copyPinnedTip'), onSelect: () => copyLink(true) },
  ];

  const HistoryPanel = HISTORY_PANELS[view]?.Panel;
  const ViewPanels = VIEW_PANELS[view];
  const viewTitle = t(`analytics.views.${view}.title`);

  return (
    <div className="view sb-an-page">
      <PageHeader
        title={t('analytics.pageTitle', { view: viewTitle })}
        subtitle={t(`analytics.views.${view}.subtitle`)}
        tooltip={t('analytics.subtitle')}
        actions={
          <>
            {mock ? (
              <Badge tone="warning" title={t('analytics.mockTip')}>
                {t('analytics.mock', { scenario: mock })}
              </Badge>
            ) : null}
            <ShareMenu items={shareItems} label={t('analytics.share.pageLabel')} />
          </>
        }
      />

      <AnalyticsContext.Provider value={context}>
        <div className="sb-an-layout">
          <AnalyticsToolbar
            view={
              <AnalyticsViewSelect
                value={view}
                available={availableViews(isAdmin)}
                onChange={(key) => navigate(`${ANALYTICS_BASE}/${key}${search ? `?${search}` : ''}`)}
              />
            }
            history={history}
            hidden={VIEW_HIDDEN_CONTROLS[view] ?? []}
            showPercentile={viewUsesPercentile(view)}
            params={params}
            catalog={catalog}
            busy={busy}
            onRange={setRange}
            onClearWindow={clearWindow}
            onFilter={setFilter}
            onClearFilters={clearFilters}
            onRefresh={refresh}
            onAutoRefresh={setRefresh}
            onPercentile={setPercentile}
          />

          {!history && catalog && catalog.enable === false ? (
            <div className="sb-an-banner" role="status">
              {t('analytics.empty.disabledBanner')}{' '}
              <Link className="sb-an-link" to="/dashboard/settings" title={t('analytics.empty.openSettingsTip')}>
                {t('analytics.empty.openSettings')}
              </Link>
            </div>
          ) : null}

          <section className="sb-an-panel" aria-label={viewTitle}>
            {history ? (
              <HistoryPanel />
            ) : unavailable ? (
              <div className="sb-an-frame">
                <AnalyticsEmpty kind="unavailable" />
              </div>
            ) : (
              <div key={view} className="sb-an-view">
                {partialFor === partialKey ? (
                  <p className="sb-an-banner sb-an-banner--note" role="note" data-testid="analytics-partial">
                    {t('analytics.empty.partial')}
                  </p>
                ) : null}
                <KpiRow view={view} />
                {ViewPanels ? <ViewPanels /> : <ViewPlaceholder view={view} historyHref={historyLinkFor()} />}
              </div>
            )}
          </section>
        </div>
      </AnalyticsContext.Provider>
    </div>
  );
}
