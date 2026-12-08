// The origin side's protocols on the Protocols view (../../../../../archive/V7_ANALYTICS_PLAN.md AN-40): requests per bucket by the HTTP
// version the origin answered with (`groupBy=originProtocol`), and the requests that got less than asked for:
// HTTP/3 downgrades (an HTTP/3 attempt retried on HTTP/2 or HTTP/1.1) and protocol fallbacks (an HTTP/2 or HTTP/3
// request answered on a lower major version), per bucket and per origin, from the `Http3Downgrades` and
// `ProtocolFallbacks` counters.

import { useCallback } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsRequests } from '../KpiRow';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { analyticsQuery, counterQuery, styleForSeries } from '../../../utils/analytics';
import { TimeSeriesFrame, noRecords, sentence, seriesTimes, useAnalyticsRequest, useWindowText } from './chartPanelKit';
import { responseTimes, stepOf, timeTable, useBucketLinks } from './connectionKit';
import './LivePanels.css';

/** Origin protocol values in display order; `(none)` is a request that never reached an origin. */
export const ORIGIN_PROTOCOLS = ['Http11', 'Http2', 'Http3'];

/** The AN-40 mix request: requests per bucket by the protocol the origin answered with. */
export function originProtocolRequest(params) {
  return ['getAnalyticsSeries', analyticsQuery(params, { metric: 'requests', groupBy: 'originProtocol', top: 5 })];
}

/** Lines per origin protocol, in display order, with requests that reached no origin last. */
export function originProtocolLines(data, t) {
  const order = (key) => (ORIGIN_PROTOCOLS.includes(key) ? ORIGIN_PROTOCOLS.indexOf(key) : ORIGIN_PROTOCOLS.length);
  return (data?.series ?? [])
    .map((item, index) => {
      const key = item.other ? '(other)' : item.value ?? '(none)';
      const label = ORIGIN_PROTOCOLS.includes(key) ? t(`analytics.originProtocol.values.${key}`) : key === '(none)' ? t('analytics.originProtocol.none') : t('analytics.conn.other');
      return { key, label, ...styleForSeries(key, index), values: (item.points ?? []).map((point) => point.count ?? 0) };
    })
    .filter((item) => item.values.some((value) => value > 0))
    .sort((a, b) => order(a.key) - order(b.key));
}

/** AN-40 Origin protocol mix. */
export function OriginProtocolMixPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const windowText = useWindowText();
  const result = useAnalyticsRequest(originProtocolRequest(params));
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);
  const series = originProtocolLines(data, t);
  const total = data?.totals?.count ?? 0;
  const shares = series.map((item) =>
    t('analytics.http.summary.share', { name: item.label, value: f.share(total ? item.values.reduce((sum, value) => sum + value, 0) / total : 0) })
  );
  const title = t('analytics.originProtocol.title');
  return (
    <TimeSeriesFrame
      id="an-40"
      title={title}
      help={t('analytics.originProtocol.help')}
      kind="area"
      state={frameState(result, catalog, noRecords)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={f.count}
      summary={sentence(title, windowText, shares)}
      exportName="origin-protocol-mix"
    />
  );
}

/** The downgrade and fallback counters, in total and per origin. */
export function downgradeRequests(params) {
  return {
    downgrades: ['getAnalyticsSeries', counterQuery(params, 'Http3Downgrades')],
    fallbacks: ['getAnalyticsSeries', counterQuery(params, 'ProtocolFallbacks')],
    downgradesByOrigin: ['getAnalyticsSeries', counterQuery(params, 'Http3Downgrades', { groupBy: 'origin', top: 10 })],
    fallbacksByOrigin: ['getAnalyticsSeries', counterQuery(params, 'ProtocolFallbacks', { groupBy: 'origin', top: 10 })],
  };
}

/** Per origin totals of the two counters, most first. */
export function downgradeRows(downgrades, fallbacks) {
  const rows = new Map();
  const add = (response, field) => {
    for (const item of response?.series ?? []) {
      if (item.other) continue;
      const name = item.value ?? '';
      const value = (item.points ?? []).reduce((sum, point) => sum + (point.counterValue ?? 0), 0);
      if (!value) continue;
      const row = rows.get(name) ?? { origin: name, downgrades: 0, fallbacks: 0 };
      row[field] = value;
      rows.set(name, row);
    }
  };
  add(downgrades, 'downgrades');
  add(fallbacks, 'fallbacks');
  return [...rows.values()].sort((a, b) => b.downgrades + b.fallbacks - (a.downgrades + a.fallbacks) || a.origin.localeCompare(b.origin));
}

/** AN-40 HTTP/3 downgrades and protocol fallbacks. */
export function ProtocolDowngradesPanel() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params, window, historyLinkFor } = useAnalytics();
  const [mode, setMode] = usePanelSetting('protocolDowngrades.mode', ['time', 'origin'], 'time');
  const result = useAnalyticsRequests(downgradeRequests(params));
  const answers = result.data;
  const pick = (id) => answers?.[id]?.data ?? null;
  const failed = answers ? Object.values(answers).find((answer) => answer.error) : null;
  const downgrades = pick('downgrades');
  const fallbacks = pick('fallbacks');
  const { times, openIndex } = responseTimes(downgrades);
  const step = stepOf(downgrades, window);
  const selection = useCallback(() => ({}), []);
  const links = useBucketLinks(times, step, selection);
  const values = (response) => (response?.series?.[0]?.points ?? []).map((point) => point.counterValue ?? 0);
  const series = [
    { key: 'downgrades', label: t('analytics.originProtocol.downgrades'), color: 'var(--color-warning)', dash: '', values: values(downgrades) },
    { key: 'fallbacks', label: t('analytics.originProtocol.fallbacks'), color: 'var(--color-chart-4)', dash: '6,3', values: values(fallbacks) },
  ];
  const rows = downgradeRows(pick('downgradesByOrigin'), pick('fallbacksByOrigin'));
  const totalDowngrades = downgrades?.totals?.counterValue ?? 0;
  const totalFallbacks = fallbacks?.totals?.counterValue ?? 0;
  const title = t('analytics.originProtocol.downgradeTitle');
  const state = answers
    ? frameState({ data: failed ? null : answers, error: failed?.error ?? null, loading: false, reload: result.reload }, catalog)
    : frameState(result, catalog);
  const originTable = {
    columns: [
      { key: 'origin', label: t('analytics.originProtocol.colOrigin') },
      { key: 'downgrades', label: t('analytics.originProtocol.downgrades'), align: 'right', render: (row) => f.count(row.downgrades), csv: (row) => row.downgrades },
      { key: 'fallbacks', label: t('analytics.originProtocol.fallbacks'), align: 'right', render: (row) => f.count(row.fallbacks), csv: (row) => row.fallbacks },
    ],
    rows,
    rowKey: (row) => row.origin,
  };

  return (
    <div id="an-40-downgrades" className="sb-an-slot" data-surface="protocol-downgrades">
      <ChartFrame
        title={title}
        help={t('analytics.originProtocol.downgradeHelp')}
        legend={mode === 'time' ? series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })) : []}
        summary={answers ? t('analytics.originProtocol.downgradeSummary', { downgrades: f.count(totalDowngrades), fallbacks: f.count(totalFallbacks) }) : ''}
        state={state}
        table={mode === 'time' ? timeTable(times, series, f.count, t, fmt) : originTable}
        emptyMessage={t('analytics.originProtocol.noDowngrades')}
        exportName={`protocol-downgrades-${mode}`}
        historyHref={links.hrefFor()}
        actions={
          <Segmented
            size="sm"
            ariaLabel={t('analytics.originProtocol.modeLabel')}
            value={mode}
            onChange={setMode}
            options={[
              { value: 'time', label: t('analytics.originProtocol.modeTime'), title: t('analytics.originProtocol.modeTimeTip') },
              { value: 'origin', label: t('analytics.originProtocol.modeOrigin'), title: t('analytics.originProtocol.modeOriginTip') },
            ]}
          />
        }
      >
        {mode === 'time' ? (
          <MultiLineChart
            times={times}
            series={series}
            formatValue={f.count}
            onSelect={links.onSelect}
            onWindow={links.onWindow}
            ariaLabel={title}
            openIndex={openIndex}
            height={240}
          />
        ) : rows.length ? (
          <div className="sb-an-table-scroll">
            <table className="sb-an-ops-table">
              <caption className="sb-an-live__caption">{t('analytics.originProtocol.byOriginCaption')}</caption>
              <thead>
                <tr>
                  {originTable.columns.map((column) => (
                    <th key={column.key} scope="col" style={{ textAlign: column.align || undefined }}>
                      {column.label}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => {
                  const href = historyLinkFor({ origin: row.origin });
                  return (
                    <tr key={row.origin}>
                      <td>
                        {href ? (
                          <Link className="sb-an-link sb-an-live__mono" to={href} title={t('analytics.originProtocol.openTip', { id: row.origin })}>
                            {row.origin}
                          </Link>
                        ) : (
                          row.origin
                        )}
                      </td>
                      <td style={{ textAlign: 'right' }}>{f.count(row.downgrades)}</td>
                      <td style={{ textAlign: 'right' }}>{f.count(row.fallbacks)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : (
          <p className="sb-an-drain__none" role="status">
            {t('analytics.originProtocol.noDowngrades')}
          </p>
        )}
      </ChartFrame>
    </div>
  );
}
