// Compression on the Policies view (../../../../../archive/V7_ANALYTICS_PLAN.md AN-47): responses the gateway compressed and requests it
// decompressed (endpoint `Compression`), the bytes compression saved, and the same per endpoint or listener. The
// counters are `ResponsesCompressed`, `RequestsDecompressed`, and `CompressionBytesSaved` (body bytes before less
// bytes after, for each compressed response). The share of responses compressed is against the window's HTTP
// requests, and the bytes saved against the window's response bytes (`bytesOut` counts the body as the origin sent it,
// before the gateway compressed it).

import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, analyticsQuery, counterQuery, scopedProtocols } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import { useCombined } from './LatencyPanels';
import { TimeSeriesFrame, sentence, seriesTimes, useIgnoredFilterNote, useWindowText } from './chartPanelKit';
import { CounterBars, CounterChart, counterFilters, counterTotal, counterValues } from './counterPanelKit';

export const COMPRESSION_COUNTERS = ['ResponsesCompressed', 'RequestsDecompressed'];

const COLORS = { ResponsesCompressed: 'var(--color-chart-1)', RequestsDecompressed: 'var(--color-chart-3)' };

/** The bytes saved request and the HTTP traffic it is compared against. */
export function bytesSavedRequests(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  return {
    saved: ['getAnalyticsSeries', counterQuery(params, 'CompressionBytesSaved')],
    traffic: protocol ? ['getAnalyticsSeries', analyticsQuery(params, { metric: 'bytesOut', protocol })] : null,
  };
}

/** Saved bytes as a share of the response bytes from origins (before compression). */
export function savedShare(saved, responseBytes) {
  return responseBytes > 0 ? Math.min(1, (saved ?? 0) / responseBytes) : null;
}

function useLabels() {
  const { t } = useTranslation();
  return COMPRESSION_COUNTERS.map((name) => ({ name, label: t(`analyticsBreakdowns.compression.${name}`), color: COLORS[name] }));
}

/** AN-47 bytes saved per bucket. */
export function BytesSavedChart() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const { results, result } = useCombined(bytesSavedRequests(params));
  const { times, openIndex, stepMs } = seriesTimes(results.saved.data, timeWindow.stepMs);
  const total = counterTotal(results.saved.data);
  const sent = results.traffic.data?.totals?.bytesOut ?? null;
  const series = [{ key: 'saved', label: t('analyticsBreakdowns.compression.saved'), color: 'var(--color-success)', dash: '', values: counterValues(results.saved.data) }];
  const title = t('analyticsBreakdowns.compression.savedTitle');
  const summary = sentence(title, windowText, [
    t('analyticsBreakdowns.compression.savedSummary', { value: f.bytes(total), share: f.share(savedShare(total, sent)) }),
  ]);
  const ignored = useIgnoredFilterNote(counterFilters(['CompressionBytesSaved']));
  return (
    <TimeSeriesFrame
      id="an-47-saved"
      title={title}
      help={t('analyticsBreakdowns.compression.savedHelp')}
      kind="bar"
      state={frameState(result, catalog, () => total === 0)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.bytes}
      summary={summary}
      note={ignored}
      emptyMessage={t('analyticsBreakdowns.compression.none')}
      exportName="compression-bytes-saved"
    />
  );
}

/** AN-47 Compression. */
export function CompressionPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params } = useAnalytics();
  const counters = useLabels();
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  const requests = { requests: protocol ? ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', protocol })] : null };
  const { results } = useCombined(requests);
  const requestTotal = results.requests.data?.totals?.count ?? 0;
  return (
    <section id="an-47" className="sb-an-group" aria-labelledby="an-47-title">
      <h3 className="sb-an-group__title" id="an-47-title" title={t('analyticsBreakdowns.compression.groupTip')}>
        {t('analyticsBreakdowns.compression.group')}
      </h3>
      <div className="sb-an-grid">
        <CounterChart
          id="an-47-time"
          title={t('analyticsBreakdowns.compression.title')}
          help={t('analyticsBreakdowns.compression.help')}
          counters={counters}
          colors={COLORS}
          kind="bar"
          extraSummary={(_, totals) =>
            requestTotal ? [t('analyticsBreakdowns.compression.share', { share: f.share(totals.ResponsesCompressed / requestTotal) })] : []
          }
          emptyMessage={t('analyticsBreakdowns.compression.none')}
          exportName="compression"
        />
        <BytesSavedChart />
      </div>
      <CounterBars
        id="an-47-groups"
        title={t('analyticsBreakdowns.compression.barsTitle')}
        help={t('analyticsBreakdowns.compression.barsHelp')}
        counters={counters}
        dimensions={['endpoint', 'listener']}
        emptyMessage={t('analyticsBreakdowns.compression.none')}
        exportName="compression-by-group"
      />
    </section>
  );
}

export default function CompressionPanels() {
  return (
    <div className="sb-an-grid">
      <CompressionPanel />
    </div>
  );
}
