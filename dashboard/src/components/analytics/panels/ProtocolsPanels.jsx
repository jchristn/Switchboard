// The Protocols view's charts (V7_ANALYTICS_PLAN.md "HTTP listeners"): AN-02 requests by client protocol, a
// stacked area over HTTP/1.1, HTTP/2, HTTP/3, WebSocket, server-sent events, gRPC, TCP, and TCP with PROXY v2.
// Each protocol keeps its color on every chart, and the bands stack in the catalog's protocol order so a
// protocol does not jump between refreshes. Modeled on PepperX `views/analytics/ProtocolsPanel.jsx`.

import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { PROTOCOLS, analyticsQuery } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import {
  TimeSeriesFrame,
  groupSeries,
  noRecords,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useWindowText,
} from './chartPanelKit';
import { OriginProtocolMixPanel, ProtocolDowngradesPanel } from './OriginProtocolPanels';
import { WebSocketDurationPanel, WebSocketTunnelsPanel } from './WebSocketPanels';

/** The AN-02 request: requests and connections per bucket, one group per protocol (all eight fit in `top`). */
export function protocolRequest(params) {
  return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', groupBy: 'protocol', top: PROTOCOLS.length })];
}

const order = (key) => {
  const index = PROTOCOLS.indexOf(key);
  return index < 0 ? PROTOCOLS.length : index;
};

/** AN-02 Requests by protocol. */
export function RequestsByProtocol() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const result = useAnalyticsRequest(protocolRequest(params));
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = groupSeries(data, (point) => point.count, labelOf)
    .filter((item) => item.values.some((value) => value > 0))
    .sort((a, b) => order(a.key) - order(b.key));
  const total = data?.totals?.count ?? 0;
  const shares = series
    .map((item) => ({ label: item.label, value: item.values.reduce((sum, value) => sum + (value ?? 0), 0) }))
    .sort((a, b) => b.value - a.value)
    .map((item) => t('analytics.http.summary.share', { name: item.label, value: f.share(total ? item.value / total : 0) }));
  const title = t('analytics.http.byProtocol.title');
  return (
    <TimeSeriesFrame
      id="an-02"
      title={title}
      help={t('analytics.http.byProtocol.help')}
      kind="area"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={sentence(title, windowText, [t('analytics.http.summary.total', { value: f.count(total) }), ...shares])}
      exportName="requests-by-protocol"
    />
  );
}

/** The protocol mix full width, then pairs: origin protocol and its downgrades, WebSocket tunnels and their duration. */
export default function ProtocolsPanels() {
  return (
    <div className="sb-an-grid">
      <RequestsByProtocol />
      <div className="sb-an-grid sb-an-grid--two">
        <OriginProtocolMixPanel />
        <ProtocolDowngradesPanel />
      </div>
      <div className="sb-an-grid sb-an-grid--two">
        <WebSocketTunnelsPanel />
        <WebSocketDurationPanel />
      </div>
    </div>
  );
}
