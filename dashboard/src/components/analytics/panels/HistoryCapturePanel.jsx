// AN-48 History capture, on the Instances view (../../../../../archive/V7_ANALYTICS_PLAN.md "All listeners"): what became of the rows the
// three history writers were offered (request history, TCP session history, and management history), from the
// `HistoryWritten`, `HistorySampledOut`, `HistoryDropped`, and `HistoryDisabled` counters (management history counts
// under the listener `management`), per listener, HTTP endpoint, or TCP endpoint; and the rows waiting for the
// writers, from the `HistoryQueueDepth` gauge. Analytics itself is never sampled (AD2), so these charts tell how
// much of the traffic the history tabs can show. Modeled on PepperX `views/analytics/CapacityPanel.jsx`.

import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { TCP_PROTOCOLS, gaugeValue } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import { CounterBars, CounterChart } from './counterPanelKit';
import { TimeSeriesFrame, sentence, seriesTimes, useIgnoredFilterNote, useWindowText } from './chartPanelKit';
import { noReadings } from './connectionKit';
import { useGauges } from './surfaceHooks';

/** The history counters, in drawing order. */
export const HISTORY_COUNTERS = ['HistoryWritten', 'HistorySampledOut', 'HistoryDropped', 'HistoryDisabled'];

/** Status colors, so a written row reads as good and a dropped one as bad on every chart. */
export const HISTORY_COLORS = {
  HistoryWritten: 'var(--color-success)',
  HistorySampledOut: 'var(--color-info)',
  HistoryDropped: 'var(--color-danger)',
  HistoryDisabled: 'var(--color-text-subtle)',
};

/** The listener management history counts under (it has no request history to open). */
export const MANAGEMENT_LISTENER = 'management';

/** The splits and groupings the history counters share. */
const HISTORY_DIMENSIONS = ['listener', 'endpoint', 'tcpEndpoint'];

/** The history counters with their labels and colors. */
export function useHistoryCounters() {
  const { t } = useTranslation();
  return HISTORY_COUNTERS.map((name) => ({ name, label: t(`analyticsOps.history.counters.${name}`), color: HISTORY_COLORS[name] }));
}

/** The share of offered rows that were written (sampled out and dropped rows count against it; disabled do not). */
export function writtenShare(totals) {
  const offered = (totals.HistoryWritten ?? 0) + (totals.HistorySampledOut ?? 0) + (totals.HistoryDropped ?? 0);
  return offered ? (totals.HistoryWritten ?? 0) / offered : null;
}

/** Rows queued for the history writers, the highest and last reading per bucket (gaps where none was taken). */
export function HistoryQueuePanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const result = useGauges(['HistoryQueueDepth']);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const points = data?.series?.[0]?.points ?? [];
  const series = [
    { key: 'max', label: t('analyticsOps.history.queue.max'), color: 'var(--color-warning)', dash: '', values: points.map((point) => gaugeValue(point, 'max')) },
    { key: 'last', label: t('analyticsOps.history.queue.last'), color: 'var(--color-chart-1)', dash: '6,3', values: points.map((point) => gaugeValue(point, 'last')) },
  ];
  const peak = Math.max(0, ...series[0].values.filter((value) => value !== null));
  const title = t('analyticsOps.history.queue.title');
  const summary = sentence(title, windowText, [t('analyticsOps.history.queue.summary', { value: f.exact(peak) })]);
  const note = useIgnoredFilterNote(['instance']);
  return (
    <TimeSeriesFrame
      id="an-48-queue"
      title={title}
      help={t('analyticsOps.history.queue.help')}
      kind="line"
      state={frameState(result, catalog, noReadings)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.exact}
      summary={summary}
      note={note}
      emptyMessage={t('analyticsOps.history.queue.none')}
      exportName="history-queue-depth"
    />
  );
}

/** AN-48 History capture. */
export default function HistoryCapturePanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const counters = useHistoryCounters();
  const { catalog } = useAnalytics();
  // A TCP listener's rows are TCP sessions, so its bar opens the TCP Sessions tab.
  const tcpListeners = (catalog?.listeners ?? []).filter((listener) => listener.type === 'Tcp').map((listener) => listener.value);
  return (
    <section id="an-48" className="sb-an-group" aria-labelledby="an-48-title">
      <h3 className="sb-an-group__title" id="an-48-title" title={t('analyticsOps.history.groupTip')}>
        {t('analyticsOps.history.group')}
      </h3>
      <div className="sb-an-grid">
        <CounterChart
          id="an-48-time"
          title={t('analyticsOps.history.title')}
          help={t('analyticsOps.history.help')}
          counters={counters}
          colors={HISTORY_COLORS}
          kind="bar"
          splits={HISTORY_DIMENSIONS}
          emptyMessage={t('analyticsOps.history.none')}
          exportName="history-capture"
          extraSummary={(results, totals) => {
            const share = writtenShare(totals);
            return share === null ? [] : [t('analyticsOps.history.writtenShare', { value: f.share(share) })];
          }}
        />
        <CounterBars
          id="an-48-groups"
          title={t('analyticsOps.history.barsTitle')}
          help={t('analyticsOps.history.barsHelp')}
          counters={counters}
          dimensions={HISTORY_DIMENSIONS}
          unlinked={[MANAGEMENT_LISTENER]}
          selectionOf={(dimension, value) => (dimension === 'listener' && tcpListeners.includes(value) ? { protocol: TCP_PROTOCOLS.join(',') } : {})}
          emptyMessage={t('analyticsOps.history.none')}
          exportName="history-capture-by-group"
        />
      </div>
      <HistoryQueuePanel />
    </section>
  );
}
