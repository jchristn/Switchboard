// AN-53 PROXY v2 usage, on the TCP view (../../../../../archive/V7_ANALYTICS_PLAN.md "TCP listeners"): TCP connections whose origin was
// sent a PROXY protocol v2 header (protocol `TcpProxyV2` in the rollups) per TCP endpoint or origin, their share of
// all TCP connections, and the bytes those headers cost (the `ProxyV2HeaderBytes` counter, by TCP endpoint or
// origin). Bars and buckets open the TCP Sessions tab with the PROXY v2 connections.


import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { TCP_PROTOCOLS } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { ChartToggle, TimeSeriesFrame, groupSeries, sentence, seriesTimes, useGroupLabel, useWindowText } from './chartPanelKit';
import { CounterChart } from './counterPanelKit';
import { noRecords } from './connectionKit';
import { useSeries } from './surfaceHooks';

/** The protocol of connections sent a PROXY v2 header. */
export const PROXY_V2 = 'TcpProxyV2';

/** The dimensions the PROXY v2 charts split by. */
const PROXY_DIMENSIONS = ['tcpEndpoint', 'origin'];

/** The PROXY v2 header bytes counter. */
export const HEADER_BYTES = 'ProxyV2HeaderBytes';

/** Connections sent with PROXY v2 over time, per TCP endpoint or origin. */
export function ProxyV2ConnectionsPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const [dimension, setDimension] = usePanelSetting('proxyV2.by', PROXY_DIMENSIONS, 'tcpEndpoint');
  const proxied = useSeries({ metric: 'requests', groupBy: dimension, top: 8 }, { protocols: [PROXY_V2] });
  const allTcp = useSeries({ metric: 'requests' }, { protocols: TCP_PROTOCOLS, enabled: !proxied.notApplicable });
  const data = proxied.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = groupSeries(data, (point) => point.count ?? 0, labelOf);
  const total = data?.totals?.count ?? 0;
  const tcpTotal = allTcp.data?.totals?.count ?? 0;
  const title = t('analyticsOps.proxy.title');
  const summary = sentence(title, windowText, [
    t('analyticsOps.proxy.summary', { total: f.count(total), count: total }),
    ...(tcpTotal ? [t('analyticsOps.proxy.share', { value: f.share(total / tcpTotal) })] : []),
  ]);
  return (
    <TimeSeriesFrame
      id="an-53-time"
      title={title}
      help={t('analyticsOps.proxy.help')}
      kind="area"
      state={frameState(proxied, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={summary}
      selection={{ protocol: PROXY_V2 }}
      notApplicable={proxied.notApplicable}
      notApplicableMessage={t('analyticsOps.proxy.notApplicable')}
      emptyMessage={t('analyticsOps.proxy.none')}
      exportName="proxy-v2-connections"
      actions={
        <ChartToggle
          label={t('analytics.counters.groupBy')}
          value={dimension}
          onChange={setDimension}
          options={PROXY_DIMENSIONS.map((value) => ({ value, label: t(`analytics.filters.${value}`) }))}
        />
      }
    />
  );
}

/** The bytes PROXY v2 headers cost, over time, with the average per connection. */
export function ProxyV2BytesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const proxied = useSeries({ metric: 'requests' }, { protocols: [PROXY_V2] });
  const connections = proxied.data?.totals?.count ?? 0;
  return (
    <CounterChart
      id="an-53-bytes"
      title={t('analyticsOps.proxy.bytesTitle')}
      help={t('analyticsOps.proxy.bytesHelp')}
      counters={[{ name: HEADER_BYTES, label: t('analyticsOps.proxy.headerBytes') }]}
      colors={{ [HEADER_BYTES]: 'var(--color-chart-2)' }}
      kind="bar"
      splits={PROXY_DIMENSIONS}
      format={f.bytes}
      selection={{ protocol: PROXY_V2 }}
      emptyMessage={t('analyticsOps.proxy.none')}
      exportName="proxy-v2-header-bytes"
      extraSummary={(results, totals) =>
        connections && totals[HEADER_BYTES] ? [t('analyticsOps.proxy.average', { value: f.bytes(totals[HEADER_BYTES] / connections) })] : []
      }
    />
  );
}

/** AN-53 PROXY v2 usage. */
export default function ProxyV2Panel() {
  const { t } = useTranslation();
  return (
    <section id="an-53" className="sb-an-group" aria-labelledby="an-53-title">
      <h3 className="sb-an-group__title" id="an-53-title" title={t('analyticsOps.proxy.groupTip')}>
        {t('analyticsOps.proxy.group')}
      </h3>
      <div className="sb-an-grid">
        <ProxyV2ConnectionsPanel />
        <ProxyV2BytesPanel />
      </div>
    </section>
  );
}
