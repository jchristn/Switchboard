// WebSocket tunnels on the Protocols view (../../../../../archive/V7_ANALYTICS_PLAN.md AN-24): tunnels open (sampled), tunnels opened
// per bucket, and the bytes relayed each way, per bucket, plus how long tunnels stay open (DurationPanel with the
// protocol narrowed to WebSocket). The tunnel gauges are per listener and endpoint; the bytes are the WebSocket
// records' request and response bytes, which for a tunnel are the frames relayed client to origin and back.

import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { scopedProtocols } from '../../../utils/analytics';
import { gaugeSeriesOf, mergeGauge, noReadings, noRecords, responseTimes, stepOf, sumOf, timeTable, useBucketLinks, useGauges, useSeries } from './connectionKit';
import { DurationPanel } from './SessionDurationPanel';
import './LivePanels.css';

export const WEBSOCKET = ['WebSocket'];

/** Tunnel lines from a gauge response: open (average and peak per bucket) and opened (sum per bucket). */
export function tunnelLines(response, t) {
  const count = response?.series?.[0]?.points?.length ?? 0;
  const open = gaugeSeriesOf(response, 'WebSocketTunnelsOpen');
  const opened = gaugeSeriesOf(response, 'WebSocketTunnelsOpened');
  return [
    { key: 'open', label: t('analytics.ws.open'), color: 'var(--color-chart-1)', dash: '', values: mergeGauge(open, count, 'average') },
    { key: 'peak', label: t('analytics.ws.peak'), color: 'var(--color-chart-1)', dash: '2,3', width: 1.25, values: mergeGauge(open, count, 'max') },
    { key: 'opened', label: t('analytics.ws.opened'), color: 'var(--color-chart-3)', dash: '6,3', values: mergeGauge(opened, count, 'sum') },
  ];
}

/** AN-24 WebSocket tunnels: open and opened, or bytes relayed each way. */
export function WebSocketTunnelsPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window } = useAnalytics();
  const [mode, setMode] = usePanelSetting('websocket.mode', ['tunnels', 'bytes'], 'tunnels');
  const protocols = scopedProtocols(params, WEBSOCKET);
  const gauges = useGauges(['WebSocketTunnelsOpen', 'WebSocketTunnelsOpened'], { groupBy: 'endpoint', top: 20 });
  const bytes = useSeries(protocols && mode === 'bytes' ? { metric: 'bytesOut', protocol: protocols } : null);
  const response = mode === 'bytes' ? bytes.data : gauges.data;
  const { times, openIndex } = responseTimes(response);
  const step = stepOf(response, window);
  const selection = useCallback(() => ({ protocol: 'WebSocket' }), []);
  const links = useBucketLinks(times, step, selection);
  const points = bytes.data?.series?.[0]?.points ?? [];
  const series =
    mode === 'bytes'
      ? [
          { key: 'in', label: t('analytics.ws.bytesIn'), color: 'var(--color-chart-2)', dash: '', values: points.map((point) => (point.count ? point.bytesInPerSecond : 0)) },
          { key: 'out', label: t('analytics.ws.bytesOut'), color: 'var(--color-chart-5)', dash: '6,3', values: points.map((point) => (point.count ? point.bytesOutPerSecond : 0)) },
        ]
      : tunnelLines(gauges.data, t);
  const format = mode === 'bytes' ? f.bytesRate : f.decimal;
  const opened = sumOf(series.find((item) => item.key === 'opened')?.values ?? []);
  const peak = Math.max(0, ...(tunnelLines(gauges.data, t)[1].values.filter((value) => value !== null)));
  const totals = bytes.data?.totals;
  const title = t('analytics.ws.title');
  const summary =
    mode === 'bytes'
      ? totals
        ? t('analytics.ws.bytesSummary', { in: f.bytes(totals.bytesIn), out: f.bytes(totals.bytesOut), total: f.count(totals.count), count: totals.count })
        : ''
      : gauges.data
        ? t('analytics.ws.summary', { opened: f.count(opened ?? 0), peak: f.exact(peak) })
        : '';
  const state = mode === 'bytes' ? frameState(bytes, catalog, noRecords) : frameState(gauges, catalog, noReadings);

  return (
    <div id="an-24" className="sb-an-slot" data-surface="websocket-tunnels">
      <ChartFrame
        title={title}
        help={t('analytics.ws.help')}
        legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
        summary={summary}
        state={state}
        table={timeTable(times, series, format, t, fmt)}
        notApplicable={!protocols}
        notApplicableMessage={t('analytics.ws.notApplicable')}
        note={mode === 'tunnels' ? t('analytics.ws.sampledNote') : null}
        exportName={`websocket-${mode}`}
        historyHref={links.hrefFor()}
        actions={
          <Segmented
            size="sm"
            ariaLabel={t('analytics.ws.modeLabel')}
            value={mode}
            onChange={setMode}
            options={[
              { value: 'tunnels', label: t('analytics.ws.modeTunnels'), title: t('analytics.ws.modeTunnelsTip') },
              { value: 'bytes', label: t('analytics.ws.modeBytes'), title: t('analytics.ws.modeBytesTip') },
            ]}
          />
        }
      >
        <MultiLineChart
          times={times}
          series={series}
          formatValue={format}
          onSelect={links.onSelect}
          onWindow={links.onWindow}
          ariaLabel={`${title}: ${t(mode === 'bytes' ? 'analytics.ws.modeBytes' : 'analytics.ws.modeTunnels')}`}
          openIndex={openIndex}
          height={260}
        />
      </ChartFrame>
    </div>
  );
}

/** AN-24 tunnel duration. */
export function WebSocketDurationPanel() {
  return <DurationPanel id="an-24-duration" allowed={WEBSOCKET} prefix="analytics.duration.ws" exportName="websocket-duration" />;
}
