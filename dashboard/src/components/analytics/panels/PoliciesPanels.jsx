// The Policies view's charts (../../../../../archive/V7_ANALYTICS_PLAN.md "HTTP listeners"): AN-21 rate limiting (requests allowed
// against requests the endpoint rate limit refused, and shared limits decided without the shared store, per
// endpoint and listener); AN-22 the response cache (hits, stale hits, revalidations, and misses with the share
// served from the cache, then stores, responses not stored, and keys purged); AN-30 authentication failures by
// scheme (API key, JWT, callback) per endpoint, and management API logins. Counters come from
// `series?metric=counter`. Modeled on PepperX `views/analytics/ErrorsPanel.jsx`.


import { useTranslation } from 'react-i18next';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, analyticsQuery, counterQuery, scopedProtocols, styleForSeries } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useCombined } from './LatencyPanels';
import { ChartToggle, TimeSeriesFrame, sentence, seriesTimes, useIgnoredFilterNote, useWindowText } from './chartPanelKit';
import { CounterBars, CounterChart, counterFilters, counterTotal, counterValues } from './counterPanelKit';
import { useCounterLabels } from './ResiliencePanels';

export const RATE_LIMIT_COUNTERS = ['RateLimited', 'RateLimitStoreFallbacks'];
export const CACHE_RESULT_COUNTERS = ['CacheHits', 'CacheStaleHits', 'CacheRevalidations', 'CacheMisses'];
export const CACHE_STORE_COUNTERS = ['CacheStores', 'CacheNotStored', 'CacheKeysPurged'];
export const AUTH_COUNTERS = ['AuthFailuresApiKey', 'AuthFailuresJwt', 'AuthFailuresCallback', 'AuthFailuresBasic', 'AuthFailuresForwardAuth'];
export const LOGIN_COUNTERS = ['ManagementLogins', 'ManagementLoginFailures'];

/** Cache results served without a full origin response. */
const SERVED_FROM_CACHE = ['CacheHits', 'CacheStaleHits', 'CacheRevalidations'];

/** The AN-21 requests: HTTP requests, those the endpoint rate limit refused, and store fallbacks. */
export function rateLimitRequests(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  return {
    requests: protocol ? ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', protocol })] : null,
    limited: ['getAnalyticsSeries', counterQuery(params, 'RateLimited')],
    fallbacks: ['getAnalyticsSeries', counterQuery(params, 'RateLimitStoreFallbacks')],
  };
}

/** AN-21: requests allowed against requests limited per bucket, with the shared store fallbacks. */
export function AllowedVsLimited() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const [mode, setMode] = usePanelSetting('rateLimit.mode', ['count', 'share'], 'count');
  const requests = rateLimitRequests(params);
  const { results, result } = useCombined(requests);
  const { times, openIndex, stepMs } = seriesTimes(results.limited.data, timeWindow.stepMs);
  const limited = counterValues(results.limited.data);
  const counts = (results.requests.data?.series?.[0]?.points ?? []).map((point) => point.count ?? 0);
  const counted = [
    { key: 'allowed', label: t('analytics.policies.rateLimit.allowed'), color: 'var(--color-success)', dash: '', values: limited.map((value, index) => Math.max(0, (counts[index] ?? 0) - value)) },
    { key: 'limited', label: t('analytics.policies.rateLimit.limited'), color: 'var(--color-warning)', dash: '6,3', values: limited },
    { key: 'fallbacks', label: t('analytics.counterNames.RateLimitStoreFallbacks'), color: 'var(--color-danger)', dash: '2,3', values: counterValues(results.fallbacks.data) },
  ];
  // Limited requests are often a sliver of the traffic: the rate draws them as a share of each bucket's requests.
  const series =
    mode === 'count'
      ? counted
      : [{ key: 'limited', label: t('analytics.policies.rateLimit.limited'), color: 'var(--color-warning)', dash: '', values: limited.map((value, index) => (counts[index] ? value / counts[index] : null)) }];
  const total = results.requests.data?.totals?.count ?? 0;
  const limitedTotal = counterTotal(results.limited.data);
  const fallbackTotal = counterTotal(results.fallbacks.data);
  const title = t('analytics.policies.rateLimit.title');
  const summary = sentence(title, windowText, [
    t('analytics.policies.rateLimit.summary', { allowed: f.count(Math.max(0, total - limitedTotal)), limited: f.count(limitedTotal), share: f.share(total ? limitedTotal / total : null) }),
    `${t('analytics.counterNames.RateLimitStoreFallbacks')} ${f.count(fallbackTotal)}`,
  ]);
  const ignored = useIgnoredFilterNote(counterFilters(RATE_LIMIT_COUNTERS));
  const note = [t('analytics.policies.rateLimit.allowedNote'), ignored].filter(Boolean).join(' ');
  return (
    <TimeSeriesFrame
      id="an-21-time"
      title={title}
      help={t('analytics.policies.rateLimit.help')}
      kind="line"
      state={frameState(result, catalog, () => limitedTotal + fallbackTotal === 0)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={mode === 'count' ? f.count : f.share}
      summary={summary}
      selection={{ status: '429' }}
      note={note}
      actions={
        <ChartToggle
          label={t('analytics.policies.rateLimit.mode')}
          value={mode}
          onChange={setMode}
          options={[
            { value: 'count', label: t('analytics.http.errorRate.counts'), title: t('analytics.policies.rateLimit.countsTip') },
            { value: 'share', label: t('analytics.http.errorRate.rate'), title: t('analytics.policies.rateLimit.shareTip') },
          ]}
        />
      }
      emptyMessage={t('analytics.policies.rateLimit.none')}
      exportName="rate-limiting"
    />
  );
}

/** AN-21 Rate limiting. */
export function RateLimitPanel() {
  const { t } = useTranslation();
  const counters = useCounterLabels(RATE_LIMIT_COUNTERS);
  return (
    <section id="an-21" className="sb-an-group" aria-labelledby="an-21-title">
      <h3 className="sb-an-group__title" id="an-21-title" title={t('analytics.policies.rateLimit.groupTip')}>
        {t('analytics.policies.rateLimit.group')}
      </h3>
      <div className="sb-an-grid">
        <AllowedVsLimited />
        <CounterBars
          id="an-21-groups"
          title={t('analytics.policies.rateLimit.barsTitle')}
          help={t('analytics.policies.rateLimit.barsHelp')}
          counters={counters}
          dimensions={['endpoint', 'listener']}
          selection={{ status: '429' }}
          emptyMessage={t('analytics.policies.rateLimit.none')}
          exportName="rate-limiting-by-group"
        />
      </div>
    </section>
  );
}

/** The share of cache lookups answered from the cache: (hits + stale hits + revalidations) / all lookups. */
export function servedShare(values) {
  const served = SERVED_FROM_CACHE.reduce((sum, name) => sum + (values[name] ?? 0), 0);
  const all = served + (values.CacheMisses ?? 0);
  return all ? served / all : null;
}

/** AN-22: cache lookups by result per bucket, or the share served from the cache. */
export function CacheResults() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const [mode, setMode] = usePanelSetting('cache.mode', ['count', 'ratio'], 'count');
  const names = [...CACHE_RESULT_COUNTERS, 'CacheBytesServed'];
  const requests = Object.fromEntries(names.map((name) => [name, ['getAnalyticsSeries', counterQuery(params, name)]]));
  const { results, result } = useCombined(requests);
  const { times, openIndex, stepMs } = seriesTimes(results.CacheHits.data, timeWindow.stepMs);
  const perBucket = Object.fromEntries(CACHE_RESULT_COUNTERS.map((name) => [name, counterValues(results[name].data)]));
  const series =
    mode === 'count'
      ? CACHE_RESULT_COUNTERS.map((name, index) => ({
          key: name,
          label: t(`analytics.counterNames.${name}`),
          ...(name === 'CacheMisses' ? { color: 'var(--color-warning)', dash: '6,3' } : styleForSeries(name, index)),
          values: perBucket[name],
        }))
      : [
          {
            key: 'ratio',
            label: t('analytics.policies.cache.ratio'),
            color: 'var(--color-success)',
            dash: '',
            values: times.map((_, index) => servedShare(Object.fromEntries(CACHE_RESULT_COUNTERS.map((name) => [name, perBucket[name][index]])))),
          },
        ];
  const totals = Object.fromEntries(names.map((name) => [name, counterTotal(results[name].data)]));
  const lookups = CACHE_RESULT_COUNTERS.reduce((sum, name) => sum + totals[name], 0);
  const title = t('analytics.policies.cache.title');
  const summary = sentence(title, windowText, [
    t('analytics.policies.cache.ratioSummary', { value: f.share(servedShare(totals)) }),
    ...CACHE_RESULT_COUNTERS.map((name) => `${t(`analytics.counterNames.${name}`)} ${f.count(totals[name])}`),
    t('analytics.policies.cache.bytesSummary', { value: f.bytes(totals.CacheBytesServed) }),
  ]);
  const note = useIgnoredFilterNote(counterFilters(names));
  return (
    <TimeSeriesFrame
      id="an-22-results"
      title={title}
      help={t('analytics.policies.cache.help')}
      kind={mode === 'count' ? 'bar' : 'line'}
      state={frameState(result, catalog, () => lookups === 0)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={mode === 'count' ? f.count : f.share}
      summary={summary}
      note={note}
      actions={
        <ChartToggle
          label={t('analytics.http.errorRate.mode')}
          value={mode}
          onChange={setMode}
          options={[
            { value: 'count', label: t('analytics.http.errorRate.counts'), title: t('analytics.policies.cache.countsTip') },
            { value: 'ratio', label: t('analytics.policies.cache.ratioShort'), title: t('analytics.policies.cache.ratioTip') },
          ]}
        />
      }
      emptyMessage={t('analytics.policies.cache.none')}
      exportName="cache-results"
    />
  );
}

/** AN-22 Response cache. */
export function CachePanel() {
  const { t } = useTranslation();
  const storeCounters = useCounterLabels(CACHE_STORE_COUNTERS);
  return (
    <section id="an-22" className="sb-an-group" aria-labelledby="an-22-title">
      <h3 className="sb-an-group__title" id="an-22-title" title={t('analytics.policies.cache.groupTip')}>
        {t('analytics.policies.cache.group')}
      </h3>
      <div className="sb-an-grid">
        <CacheResults />
        <CounterChart
          id="an-22-stores"
          title={t('analytics.policies.cache.storesTitle')}
          help={t('analytics.policies.cache.storesHelp')}
          counters={storeCounters}
          kind="line"
          emptyMessage={t('analytics.policies.cache.storesNone')}
          exportName="cache-stores"
        />
      </div>
    </section>
  );
}

/** AN-30 Authentication failures. */
export function AuthFailuresPanel() {
  const { t } = useTranslation();
  const counters = useCounterLabels(AUTH_COUNTERS);
  return (
    <section id="an-30" className="sb-an-group" aria-labelledby="an-30-title">
      <h3 className="sb-an-group__title" id="an-30-title" title={t('analytics.policies.auth.groupTip')}>
        {t('analytics.policies.auth.group')}
      </h3>
      <div className="sb-an-grid">
        <CounterChart
          id="an-30-time"
          title={t('analytics.policies.auth.title')}
          help={t('analytics.policies.auth.help')}
          counters={counters}
          kind="bar"
          selection={{ status: '401' }}
          emptyMessage={t('analytics.policies.auth.none')}
          exportName="auth-failures"
        />
        <CounterBars
          id="an-30-groups"
          title={t('analytics.policies.auth.barsTitle')}
          help={t('analytics.policies.auth.barsHelp')}
          counters={counters}
          dimensions={['endpoint', 'listener']}
          selection={{ status: '401' }}
          emptyMessage={t('analytics.policies.auth.none')}
          exportName="auth-failures-by-group"
        />
      </div>
    </section>
  );
}

/**
 * AN-30 management sign-ins: logins and failed logins to the management API and dashboard. Shown on the Security
 * view, beside the certificates, since it is about the gateway's own management plane rather than proxied traffic.
 */
export function ManagementLoginsPanel() {
  const { t } = useTranslation();
  const logins = useCounterLabels(LOGIN_COUNTERS);
  return (
    <CounterChart
      id="an-30-logins"
      title={t('analytics.policies.auth.loginsTitle')}
      help={t('analytics.policies.auth.loginsHelp')}
      counters={logins}
      colors={{ ManagementLogins: 'var(--color-success)', ManagementLoginFailures: 'var(--color-danger)' }}
      kind="bar"
      splits={[]}
      emptyMessage={t('analytics.policies.auth.loginsNone')}
      exportName="management-logins"
    />
  );
}

export default function PoliciesPanels() {
  return (
    <div className="sb-an-grid">
      <RateLimitPanel />
      <CachePanel />
      <AuthFailuresPanel />
    </div>
  );
}
