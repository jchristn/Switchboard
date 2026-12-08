// AN-52 Management API usage, on the Management API tab (../../../../../archive/V7_ANALYTICS_PLAN.md "Management listener"): the
// management API calls in the tab's window grouped by route group (`origins`, `endpoints`, `login`) or by user or
// credential, with their failures, from `GET /management-history/breakdown`; and the sign-ins and failed sign-ins
// in the same window, from the `ManagementLogins` and `ManagementLoginFailures` counters. A bar filters the table
// below it to that user or route group. It takes the tab's own range (the activity chart's), not the Analytics
// toolbar's, so it agrees with the KPI strip beside it.

import { useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../../context/AuthContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import ChartFrame from '../ChartFrame';
import { usePanelSetting } from '../AnalyticsContext';
import { ChartToggle, SegmentBars } from './chartPanelKit';

/** The groupings the panel offers. */
export const USAGE_GROUPS = ['routeGroup', 'principal'];

/** The keys the server uses for unauthenticated calls, unmatched paths, and the rows past `top`. */
export const NONE_KEY = '(none)';
export const UNMATCHED_KEY = '(unmatched)';
export const OTHER_KEY = '(other)';

/** Rows asked for before the rest fold into `(other)`. */
const TOP = 10;

/** The login counters, read for the window. */
export const LOGIN_COUNTERS = ['ManagementLogins', 'ManagementLoginFailures'];

/** A counter's total from a series answer; null when the answer is missing. */
function counterTotalOf(data) {
  const value = data?.totals?.counterValue;
  return typeof value === 'number' ? value : null;
}

/** The display name of a row key. */
export function usageLabel(t, groupBy, key) {
  if (key === OTHER_KEY) return t('analytics.panel.other');
  if (key === NONE_KEY) return groupBy === 'principal' ? t('analyticsOps.mgmt.anonymous') : t('analyticsOps.mgmt.basePath');
  if (key === UNMATCHED_KEY) return t('analyticsOps.mgmt.unmatched');
  return key;
}

/**
 * Load the breakdown and the login totals for a window. Returns { data, logins, loading, error, reload }; the
 * login totals are null when analytics is off or unavailable (the breakdown still shows).
 */
export function useManagementUsage(groupBy, start, end, reloadKey) {
  const { apiClient } = useAuth();
  const [state, setState] = useState({ data: null, logins: null, loading: true, error: null });
  const [tick, setTick] = useState(0);
  useEffect(() => {
    if (!apiClient || !start || !end) return undefined;
    let cancelled = false;
    setState((previous) => ({ ...previous, loading: true, error: null }));
    const loginTotals = Promise.all(
      LOGIN_COUNTERS.map((counter) =>
        apiClient
          .getAnalyticsSeries({ metric: 'counter', counter, fromUtc: start, toUtc: end })
          .then(counterTotalOf)
          .catch(() => null)
      )
    );
    Promise.all([apiClient.getManagementHistoryBreakdown({ groupBy, top: TOP, start, end }), loginTotals])
      .then(([data, totals]) => {
        if (cancelled) return;
        const logins = totals.every((value) => value === null) ? null : { success: totals[0] ?? 0, failure: totals[1] ?? 0 };
        setState({ data, logins, loading: false, error: null });
      })
      .catch((error) => {
        if (!cancelled) setState({ data: null, logins: null, loading: false, error });
      });
    return () => {
      cancelled = true;
    };
  }, [apiClient, groupBy, start, end, reloadKey, tick]);
  return { ...state, reload: () => setTick((value) => value + 1) };
}

/** AN-52 Management API usage. `onPick({ user })` or `onPick({ routeGroup })` filters the table below. */
export default function ManagementUsagePanel({ start, end, reloadKey = 0, onPick = null }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const [groupBy, setGroupBy] = usePanelSetting('managementUsage.by', USAGE_GROUPS, 'routeGroup');
  const { data, logins, loading, error, reload } = useManagementUsage(groupBy, start, end, reloadKey);

  const rows = Array.isArray(data?.rows) ? data.rows : [];
  const total = data?.totalRequests ?? 0;
  const segments = [
    { key: 'success', label: t('analyticsOps.mgmt.succeeded'), color: 'var(--color-success)' },
    { key: 'failure', label: t('analyticsOps.mgmt.failed'), color: 'var(--color-danger)' },
  ];
  const pickable = (key) => Boolean(onPick) && ![OTHER_KEY, UNMATCHED_KEY, NONE_KEY].includes(key);
  const bars = rows.map((row) => ({
    key: row.key,
    label: usageLabel(t, groupBy, row.key),
    href: null,
    onSelect: pickable(row.key) ? () => onPick(groupBy === 'principal' ? { user: row.key } : { routeGroup: row.key }) : null,
    tip: groupBy === 'principal' ? t('analyticsOps.mgmt.pickUserTip', { name: row.key }) : t('analyticsOps.mgmt.pickRouteTip', { name: row.key }),
    total: row.total,
    note: total ? `(${f.share(row.total / total)})` : null,
    segments: [
      { key: 'success', value: row.success ?? 0 },
      { key: 'failure', value: row.failure ?? 0 },
    ],
  }));

  const title = t('analyticsOps.mgmt.title');
  const parts = [
    t('analyticsOps.mgmt.summaryTotal', { total: fmt.number(total), count: total, failed: fmt.number(data?.failedRequests ?? 0) }),
    ...rows.slice(0, 3).map((row) => `${usageLabel(t, groupBy, row.key)} ${fmt.number(row.total)}`),
    ...(logins ? [t('analyticsOps.mgmt.summaryLogins', { logins: fmt.number(logins.success), failed: fmt.number(logins.failure) })] : []),
  ];
  const summary = `${title}: ${parts.join('; ')}.`;
  const groupLabel = t(`analyticsOps.mgmt.groupBy.${groupBy}`);
  const table = {
    columns: [
      { key: 'label', label: groupLabel },
      { key: 'total', label: t('analyticsOps.mgmt.calls'), align: 'right', render: (row) => fmt.number(row.total) },
      { key: 'failure', label: t('analyticsOps.mgmt.failed'), align: 'right', render: (row) => fmt.number(row.failure) },
      { key: 'avgDurationMs', label: t('analyticsOps.mgmt.avgDuration'), align: 'right', render: (row) => f.latency(row.avgDurationMs) },
      { key: 'lastUtc', label: t('analyticsOps.mgmt.last'), render: (row) => (row.lastUtc ? fmt.dateTime(row.lastUtc) : '-'), csv: (row) => row.lastUtc ?? '' },
    ],
    rows: rows.map((row) => ({ ...row, id: row.key, label: usageLabel(t, groupBy, row.key) })),
    rowKey: (row) => row.id,
  };

  return (
    <div id="an-52" className="sb-an-slot mh-usage" data-surface="management-usage">
      <ChartFrame
        title={title}
        help={t('analyticsOps.mgmt.help')}
        legend={segments.map((segment) => ({ key: segment.key, label: segment.label, color: segment.color, area: true }))}
        summary={summary}
        state={{ loading: loading && !data, error: error && !data ? error : null, onRetry: reload, empty: Boolean(data) && rows.length === 0 }}
        table={table}
        emptyMessage={t('analyticsOps.mgmt.none')}
        exportName="management-usage"
        height={180}
        actions={
          <ChartToggle
            label={t('analyticsOps.mgmt.groupByLabel')}
            value={groupBy}
            onChange={setGroupBy}
            options={USAGE_GROUPS.map((value) => ({ value, label: t(`analyticsOps.mgmt.groupBy.${value}`), title: t(`analyticsOps.mgmt.groupByTip.${value}`) }))}
          />
        }
      >
        {logins ? (
          <p className="sb-an-note mh-usage__logins" title={t('analyticsOps.mgmt.loginsTip')}>
            {t('analyticsOps.mgmt.logins', { logins: fmt.number(logins.success), failed: fmt.number(logins.failure) })}
          </p>
        ) : null}
        <SegmentBars rows={bars} segments={segments} label={title} formatValue={(value) => fmt.number(value)} linkTip={t('analyticsOps.mgmt.pickTip')} />
      </ChartFrame>
    </div>
  );
}

ManagementUsagePanel.propTypes = {
  start: PropTypes.string,
  end: PropTypes.string,
  reloadKey: PropTypes.number,
  onPick: PropTypes.func,
};
