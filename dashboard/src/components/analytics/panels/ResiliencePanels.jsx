// The Resilience view's charts (V7_ANALYTICS_PLAN.md "HTTP listeners" and "Origins"): AN-20 retries, failovers,
// Retry-After honored, and the retry budget exhausted, over time and per endpoint or origin; AN-31 passive
// ejections with early returns and backoff doublings, over time and per origin; AN-34 affinity: learned and
// cookie pins that held (hits) or moved (misses), new cookie pins, pins moved by drains, and the learned sessions
// (MCP-Session-Id) each origin holds. Counters come from `series?metric=counter`, the sessions from the
// `AffinitySessions` gauge. Modeled on PepperX `views/analytics/CapacityPanel.jsx`.

import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { gaugeQuery, gaugeValue } from '../../../utils/analytics';
import { frameState, useAnalytics } from '../AnalyticsContext';
import { TimeSeriesFrame, groupSeries, sentence, seriesTimes, useAnalyticsRequest, useGroupLabel, useIgnoredFilterNote, useWindowText } from './chartPanelKit';
import { CounterBars, CounterChart, counterTotal } from './counterPanelKit';

/** The counters of each Resilience chart, in drawing order. */
export const RETRY_COUNTERS = ['Retries', 'Failovers', 'RetryAfterHonored', 'RetryBudgetExhausted'];
export const EJECTION_COUNTERS = ['Ejections', 'EarlyReturns', 'BackoffDoublings'];
export const AFFINITY_COUNTERS = ['AffinityHits', 'AffinityMisses', 'AffinityCookiePins', 'AffinityPinsMovedByDrain'];

/** Fixed colors where a counter means good or bad (status tokens), so color follows meaning across charts. */
const EJECTION_COLORS = { Ejections: 'var(--color-danger)', EarlyReturns: 'var(--color-success)', BackoffDoublings: 'var(--color-warning)' };

/** Counter definitions with their translated labels. */
export function useCounterLabels(names) {
  const { t } = useTranslation();
  return names.map((name) => ({ name, label: t(`analytics.counterNames.${name}`) }));
}

/** AN-20 Retries, failovers, and retry budget. */
export function RetriesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const counters = useCounterLabels(RETRY_COUNTERS);
  return (
    <section id="an-20" className="sb-an-group" aria-labelledby="an-20-title">
      <h3 className="sb-an-group__title" id="an-20-title" title={t('analytics.resilience.retries.groupTip')}>
        {t('analytics.resilience.retries.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <CounterChart
          id="an-20-time"
          title={t('analytics.resilience.retries.title')}
          help={t('analytics.resilience.retries.help')}
          counters={counters}
          kind="line"
          emptyMessage={t('analytics.resilience.retries.none')}
          exportName="retries"
          extraSummary={(results, totals) =>
            totals.Retries + totals.RetryBudgetExhausted
              ? [t('analytics.resilience.retries.refusedShare', { value: f.share(totals.RetryBudgetExhausted / (totals.Retries + totals.RetryBudgetExhausted)) })]
              : []
          }
        />
        <CounterBars
          id="an-20-groups"
          title={t('analytics.resilience.retries.barsTitle')}
          help={t('analytics.resilience.retries.barsHelp')}
          counters={counters}
          dimensions={['endpoint', 'origin']}
          emptyMessage={t('analytics.resilience.retries.none')}
          exportName="retries-by-group"
        />
      </div>
    </section>
  );
}

/** AN-31 Ejections, early returns, and backoffs. */
export function EjectionsPanel() {
  const { t } = useTranslation();
  const counters = useCounterLabels(EJECTION_COUNTERS).map((counter) => ({ ...counter, color: EJECTION_COLORS[counter.name] }));
  return (
    <section id="an-31" className="sb-an-group" aria-labelledby="an-31-title">
      <h3 className="sb-an-group__title" id="an-31-title" title={t('analytics.resilience.ejections.groupTip')}>
        {t('analytics.resilience.ejections.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <CounterChart
          id="an-31-time"
          title={t('analytics.resilience.ejections.title')}
          help={t('analytics.resilience.ejections.help')}
          counters={counters}
          colors={EJECTION_COLORS}
          kind="bar"
          selection={{ status: '5xx' }}
          emptyMessage={t('analytics.resilience.ejections.none')}
          exportName="ejections"
        />
        <CounterBars
          id="an-31-origins"
          title={t('analytics.resilience.ejections.barsTitle')}
          help={t('analytics.resilience.ejections.barsHelp')}
          counters={counters}
          dimensions={['origin']}
          selection={{ status: '5xx' }}
          emptyMessage={t('analytics.resilience.ejections.none')}
          exportName="ejections-by-origin"
        />
      </div>
    </section>
  );
}

/** The learned sessions request: the `AffinitySessions` gauge per origin. */
export function sessionsRequest(params) {
  return ['getAnalyticsGauges', gaugeQuery(params, { metric: 'AffinitySessions', groupBy: 'origin', top: 8 })];
}

/** Learned affinity sessions held per origin (AN-34), from the gauge; a bucket with no sample is a gap. */
export function LearnedSessions() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const result = useAnalyticsRequest(sessionsRequest(params));
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = groupSeries(data, (point) => gaugeValue(point, 'last'), labelOf);
  const sampled = (data?.series ?? []).some((entry) => entry.points.some((point) => point.sampleCount > 0));
  const latest = (data?.series ?? []).map((entry) => {
    const points = entry.points.filter((point) => point.sampleCount > 0);
    return points.length ? points[points.length - 1].last : 0;
  });
  const title = t('analytics.resilience.affinity.sessionsTitle');
  const summary = sentence(title, windowText, [t('analytics.resilience.affinity.sessionsSummary', { value: f.exact(latest.reduce((sum, value) => sum + (value ?? 0), 0)), count: latest.reduce((sum, value) => sum + (value ?? 0), 0) })]);
  const note = useIgnoredFilterNote(['instance', 'origin']);
  return (
    <TimeSeriesFrame
      id="an-34-sessions"
      title={title}
      help={t('analytics.resilience.affinity.sessionsHelp')}
      kind="line"
      state={frameState(result, catalog, () => !sampled)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.exact}
      summary={summary}
      note={note}
      emptyMessage={t('analytics.resilience.affinity.sessionsNone')}
      exportName="affinity-sessions"
    />
  );
}

/** AN-34 Affinity and sessions. */
export function AffinityPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const counters = useCounterLabels(AFFINITY_COUNTERS);
  return (
    <section id="an-34" className="sb-an-group" aria-labelledby="an-34-title">
      <h3 className="sb-an-group__title" id="an-34-title" title={t('analytics.resilience.affinity.groupTip')}>
        {t('analytics.resilience.affinity.group')}
      </h3>
      <div className="sb-an-grid sb-an-grid--two">
        <CounterChart
          id="an-34-pins"
          title={t('analytics.resilience.affinity.title')}
          help={t('analytics.resilience.affinity.help')}
          counters={counters}
          kind="line"
          emptyMessage={t('analytics.resilience.affinity.none')}
          exportName="affinity"
          extraSummary={(results) => {
            const hits = counterTotal(results.AffinityHits.data);
            const misses = counterTotal(results.AffinityMisses.data);
            return hits + misses ? [t('analytics.resilience.affinity.hitRate', { value: f.share(hits / (hits + misses)) })] : [];
          }}
        />
        <LearnedSessions />
      </div>
    </section>
  );
}

export default function ResiliencePanels() {
  return (
    <div className="sb-an-grid">
      <RetriesPanel />
      <EjectionsPanel />
      <AffinityPanel />
    </div>
  );
}
