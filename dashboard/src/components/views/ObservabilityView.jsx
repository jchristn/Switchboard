import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import {
  PageHeader,
  Metric,
  Badge,
  CopyableId,
  ErrorBanner,
  Icons,
} from '../ui';
import { GRAFANA_URL, GRAFANA_FOLDERS, grafanaDashboardUrl } from '../../utils/grafana';
import './ObservabilityView.css';

// External UI URLs are deployment-specific; the compose stack publishes Grafana on 3001 (utils/grafana.js) and
// Prometheus on 9090, while Loki and Tempo are only reachable inside the Docker network (Grafana
// queries them). Allow build-time overrides without requiring a backend endpoint.
const PROMETHEUS_URL = import.meta.env.VITE_PROMETHEUS_URL || 'http://localhost:9090';
const LOKI_URL = import.meta.env.VITE_LOKI_URL || 'http://loki:3100';
const TEMPO_URL = import.meta.env.VITE_TEMPO_URL || 'http://tempo:3200';

// Grafana Explore with a provisioned datasource (uids match Docker/telemetry/grafana/provisioning).
function grafanaExplore(uid, type, grafanaUrl = GRAFANA_URL) {
  const panes = {
    a: {
      datasource: uid,
      queries: [{ refId: 'A', datasource: { type, uid } }],
      range: { from: 'now-1h', to: 'now' },
    },
  };
  return `${grafanaUrl}/explore?schemaVersion=1&orgId=1&panes=${encodeURIComponent(JSON.stringify(panes))}`;
}

// The bundled observability stack. Credentials describe the compose defaults. Grafana's address is
// `Telemetry.GrafanaUrl` when the settings set one, else the build-time default.
const toolsFor = (grafanaUrl) => [
  {
    key: 'grafana',
    name: 'Grafana',
    url: grafanaUrl,
    href: grafanaUrl,
    credentialsKey: 'observability.grafanaCredentials',
    openKey: 'observability.open',
  },
  {
    key: 'prometheus',
    name: 'Prometheus',
    url: PROMETHEUS_URL,
    href: PROMETHEUS_URL,
    credentialsKey: 'observability.noCredentials',
    openKey: 'observability.open',
  },
  {
    key: 'loki',
    name: 'Loki',
    url: LOKI_URL,
    href: grafanaExplore('loki', 'loki', grafanaUrl),
    credentialsKey: 'observability.noCredentials',
    openKey: 'observability.exploreInGrafana',
    internal: true,
  },
  {
    key: 'tempo',
    name: 'Tempo',
    url: TEMPO_URL,
    href: grafanaExplore('tempo', 'tempo', grafanaUrl),
    credentialsKey: 'observability.noCredentials',
    openKey: 'observability.exploreInGrafana',
    internal: true,
  },
];

function signalTone(enabled) {
  return enabled ? 'success' : 'neutral';
}

function ObservabilityView() {
  const { apiClient } = useAuth();
  const { t } = useTranslation();

  const [telemetry, setTelemetry] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await apiClient.getSettings();
      if (mounted.current) setTelemetry(data?.telemetry ?? null);
    } catch (err) {
      if (mounted.current) setError(err.message || t('observability.loadError'));
    } finally {
      if (mounted.current) setLoading(false);
    }
  }, [apiClient, t]);

  useEffect(() => {
    load();
  }, [load]);

  if (loading) {
    return (
      <div className="obs">
        <PageHeader title={t('observability.title')} subtitle={t('observability.subtitle')} />
        <div className="obs-loading" role="status" aria-live="polite">
          <span className="obs-spinner" aria-hidden="true" />
          <span>{t('common.loading')}</span>
        </div>
      </div>
    );
  }

  const enabled = Boolean(telemetry?.enable);
  const metrics = telemetry?.metrics ?? {};
  const prometheus = metrics.prometheus ?? {};
  const traces = telemetry?.traces ?? {};
  const logs = telemetry?.logs ?? {};
  const otlp = telemetry?.otlp ?? {};
  const grafanaUrl = String(telemetry?.grafanaUrl || '').replace(/\/+$/, '') || GRAFANA_URL;

  return (
    <div className="obs">
      <PageHeader title={t('observability.title')} subtitle={t('observability.subtitle')} />

      {error && <ErrorBanner message={error} onRetry={load} />}

      <section className="obs-tools" aria-label={t('observability.toolsTitle')}>
        {toolsFor(grafanaUrl).map((tool) => (
          <article className="obs-tool" key={tool.key} title={t(`observability.${tool.key}Tip`)}>
            <div className="obs-tool__head">
              <h2 className="obs-tool__name" title={t(`observability.${tool.key}Tip`)}>
                {tool.name}
              </h2>
              {tool.internal && (
                <Badge tone="neutral" title={t('observability.internalOnlyTip')}>
                  {t('observability.internalOnly')}
                </Badge>
              )}
            </div>
            <p className="obs-tool__desc">{t(`observability.${tool.key}Desc`)}</p>
            <dl className="obs-tool__facts">
              <div className="obs-tool__fact">
                <dt title={t('observability.urlTip')}>{t('observability.url')}</dt>
                <dd>
                  <CopyableId value={tool.url} />
                </dd>
              </div>
              <div className="obs-tool__fact">
                <dt title={t('observability.credentialsTip')}>{t('observability.credentials')}</dt>
                <dd title={t('observability.credentialsTip')}>{t(tool.credentialsKey)}</dd>
              </div>
            </dl>
            <a
              className="sb-btn sb-btn--ghost obs-tool__open"
              href={tool.href}
              target="_blank"
              rel="noreferrer noopener"
              title={
                tool.internal
                  ? t('observability.openGrafanaExploreTip', { name: tool.name })
                  : t('observability.openTip', { name: tool.name })
              }
            >
              <Icons.ExternalLink aria-hidden="true" />
              <span>{t(tool.openKey)}</span>
            </a>
          </article>
        ))}
      </section>

      <section className="obs-panel" aria-label={t('observability.dashboardsTitle')}>
        <h2 className="obs-panel__title" title={t('observability.dashboardsTip')}>
          {t('observability.dashboardsTitle')}
        </h2>
        <div className="obs-folders">
          {GRAFANA_FOLDERS.map((folder) => (
            <div className="obs-folder" key={folder.key}>
              <h3 className="obs-folder__title">{folder.title}</h3>
              <ul className="obs-folder__list">
                {folder.dashboards.map((dashboard) => (
                  <li key={dashboard.uid}>
                    <a
                      className="obs-folder__link"
                      href={grafanaDashboardUrl(dashboard.uid, { baseUrl: grafanaUrl })}
                      target="_blank"
                      rel="noreferrer noopener"
                      title={t('observability.openDashboardTip', { name: dashboard.title })}
                    >
                      {dashboard.title}
                    </a>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      </section>

      <div className="obs-kpis">
        <div className="obs-kpi" title={t('observability.statusTip')}>
          <Metric
            label={t('observability.status')}
            value={
              <Badge tone={enabled ? 'success' : 'neutral'}>
                {enabled ? t('observability.enabled') : t('observability.disabled')}
              </Badge>
            }
            tone={enabled ? 'success' : 'neutral'}
          />
        </div>
        <div className="obs-kpi" title={t('observability.signalsTip')}>
          <Metric
            label={t('observability.signals')}
            value={
              <span className="obs-signals">
                <Badge tone={signalTone(enabled && metrics.enable)} title={t('observability.metricsSignalTip')}>
                  {t('observability.metrics')}
                </Badge>
                <Badge tone={signalTone(enabled && traces.enable)} title={t('observability.tracesSignalTip')}>
                  {t('observability.traces')}
                </Badge>
                <Badge tone={signalTone(enabled && logs.enable)} title={t('observability.logsSignalTip')}>
                  {t('observability.logs')}
                </Badge>
              </span>
            }
          />
        </div>
        <div className="obs-kpi" title={t('observability.samplingRatioTip')}>
          <Metric
            label={t('observability.samplingRatio')}
            value={traces.samplingRatio != null ? Number(traces.samplingRatio).toFixed(2) : '—'}
          />
        </div>
        <div className="obs-kpi" title={t('observability.exportIntervalTip')}>
          <Metric
            label={t('observability.exportInterval')}
            value={metrics.exportIntervalMs != null ? `${metrics.exportIntervalMs} ms` : '—'}
          />
        </div>
      </div>

      <section className="obs-panel" aria-label={t('observability.exportConfig')}>
        <h2 className="obs-panel__title" title={t('observability.exportConfigTip')}>
          {t('observability.exportConfig')}
        </h2>
        <dl className="obs-detail">
          <div className="obs-detail__row">
            <dt title={t('observability.serviceNameTip')}>{t('observability.serviceName')}</dt>
            <dd title={t('observability.serviceNameTip')}>
              <CopyableId value={telemetry?.serviceName || 'switchboard'} />
            </dd>
          </div>
          <div className="obs-detail__row">
            <dt title={t('observability.otlpEndpointTip')}>{t('observability.otlpEndpoint')}</dt>
            <dd title={t('observability.otlpEndpointTip')}>
              <CopyableId value={otlp.endpoint || '—'} />
            </dd>
          </div>
          <div className="obs-detail__row">
            <dt title={t('observability.otlpProtocolTip')}>{t('observability.otlpProtocol')}</dt>
            <dd>
              <Badge tone="info" title={t('observability.protocolValueTip')}>
                {otlp.protocol || 'grpc'}
              </Badge>
            </dd>
          </div>
          <div className="obs-detail__row" data-testid="obs-prometheus">
            <dt title={t('observability.prometheusScrapeTip')}>{t('observability.prometheusScrape')}</dt>
            <dd title={t('observability.prometheusScrapeTip')}>
              {prometheus.enable ? (
                <>
                  <CopyableId value={prometheus.path || '/metrics'} />{' '}
                  <Badge tone={prometheus.requireAuthentication === false ? 'warning' : 'success'}>
                    {prometheus.requireAuthentication === false
                      ? t('observability.prometheusNoToken')
                      : t('observability.prometheusTokenRequired')}
                  </Badge>
                </>
              ) : (
                <Badge tone="neutral">{t('observability.off')}</Badge>
              )}
            </dd>
          </div>
          <div className="obs-detail__row">
            <dt title={t('observability.propagateTip')}>{t('observability.propagate')}</dt>
            <dd>
              <Badge
                tone={traces.propagateToOrigin ? 'success' : 'neutral'}
                title={t('observability.propagateValueTip')}
              >
                {traces.propagateToOrigin ? t('observability.on') : t('observability.off')}
              </Badge>
            </dd>
          </div>
        </dl>
        <p className="obs-note">{t('observability.note')}</p>
      </section>

      {!enabled && (
        <div className="obs-hint" role="note">
          {t('observability.disabledHint')}
        </div>
      )}
    </div>
  );
}

export default ObservabilityView;
