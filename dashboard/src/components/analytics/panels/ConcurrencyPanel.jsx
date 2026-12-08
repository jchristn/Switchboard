// AN-68: concurrent connections over time. Per bucket, the peak open at any instant (counted on connect and
// disconnect, `PeakConcurrent`) and the average (connection-seconds or request-seconds divided by the bucket
// length, `AverageConcurrent`), from `metric=concurrency`. Ten 1-second connections and ten 1-hour connections
// look alike in a count chart; this separates them and shows leaks and pool exhaustion. On the Connections view it
// covers every listener; on the TCP view (`scope="tcp"`) the TCP protocols only. Split by a dimension, it draws one
// line per group for the peak or the average.

import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { OTHER_GROUP, styleForSeries } from '../../../utils/analytics';
import { listenerSelection, responseTimes, stepOf, tcpSelection, timeTable, useBucketLinks, useSeries, useTcpProtocols } from './connectionKit';

/** The dimensions each scope can split by, in selector order. */
export const CONCURRENCY_SPLITS = {
  all: ['none', 'listener', 'protocol', 'endpoint', 'tcpEndpoint', 'origin', 'instance'],
  tcp: ['none', 'listener', 'tcpEndpoint', 'origin', 'instance'],
};

/** Whether the peak may be a lower bound: several endpoints (or TCP endpoints) fold into each point. */
function peakIsLowerBound(params, split) {
  if (split === 'endpoint' || split === 'tcpEndpoint') return false;
  const single = (value) => String(value || '').split(',').filter(Boolean).length === 1;
  return !single(params.endpoint) && !single(params.tcpEndpoint);
}

export default function ConcurrencyPanel({ scope = 'all' }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, window, params } = useAnalytics();
  const tcpProtocols = useTcpProtocols();
  const tcp = scope === 'tcp';
  const [split, setSplit] = usePanelSetting(`concurrency-${scope}.split`, CONCURRENCY_SPLITS[scope === 'tcp' ? 'tcp' : 'all'], 'none');
  const [measure, setMeasure] = usePanelSetting(`concurrency-${scope}.measure`, ['peak', 'average'], 'peak');
  const applicable = !tcp || Boolean(tcpProtocols);
  const result = useSeries(
    applicable
      ? { metric: 'concurrency', ...(tcp ? { protocol: tcpProtocols } : {}), ...(split !== 'none' ? { groupBy: split, top: 8 } : {}) }
      : null
  );
  const data = result.data;
  const { times, openIndex } = responseTimes(data);
  const step = stepOf(data, window);
  const selection = useCallback(() => (tcp ? tcpSelection(tcpProtocols) : listenerSelection(params, catalog)), [tcp, tcpProtocols, params, catalog]);
  const links = useBucketLinks(times, step, selection);

  const valuesOf = (item, field) => (item?.points ?? []).map((point) => point[field] ?? null);
  const field = measure === 'peak' ? 'peakConcurrent' : 'averageConcurrent';
  const series =
    split === 'none'
      ? [
          { key: 'peak', label: t('analytics.conn.concurrency.peak'), color: 'var(--color-chart-1)', dash: '', width: 2.5, values: valuesOf(data?.series?.[0], 'peakConcurrent'), format: f.exact },
          { key: 'average', label: t('analytics.conn.concurrency.average'), color: 'var(--color-chart-3)', dash: '6,3', values: valuesOf(data?.series?.[0], 'averageConcurrent'), format: f.decimal },
        ]
      : (data?.series ?? []).map((item, index) => {
          const name = item.other ? OTHER_GROUP : item.value ?? item.name;
          const label = item.other ? t('analytics.conn.other') : split === 'protocol' ? t(`analytics.protocols.${name}`, { defaultValue: name }) : name;
          return { key: name, label, ...styleForSeries(name, index), values: valuesOf(item, field) };
        });
  const formatValue = f.decimal;
  const peak = data?.totals?.peakConcurrent;
  const average = data?.totals?.averageConcurrent;
  const title = t(tcp ? 'analytics.conn.concurrency.titleTcp' : 'analytics.conn.concurrency.title');
  const summary =
    data && peak !== null && peak !== undefined
      ? t('analytics.conn.concurrency.summary', { peak: f.exact(peak), average: f.decimal(average ?? 0) })
      : '';
  const empty = (response) => !response?.totals?.peakConcurrent && !response?.totals?.averageConcurrent;
  const lowerBound = peakIsLowerBound(params, split) && (split === 'none' || measure === 'peak');

  return (
    <ChartFrame
      title={title}
      help={t('analytics.conn.concurrency.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={summary}
      note={lowerBound ? t('analytics.conn.concurrency.lowerBound') : null}
      state={frameState(result, catalog, empty)}
      table={timeTable(times, series, formatValue, t, fmt)}
      notApplicable={!applicable}
      notApplicableMessage={t('analytics.conn.notTcp')}
      exportName={tcp ? 'tcp-concurrency' : 'concurrency'}
      historyHref={links.hrefFor()}
      actions={
        <>
          <label className="sb-an-conn-split" title={t('analytics.conn.splitTip')}>
            <span>{t('analytics.conn.split')}</span>
            <select className="sb-input" value={split} onChange={(event) => setSplit(event.target.value)}>
              {CONCURRENCY_SPLITS[tcp ? 'tcp' : 'all'].map((value) => (
                <option key={value} value={value}>
                  {t(`analytics.conn.splits.${value}`)}
                </option>
              ))}
            </select>
          </label>
          {split !== 'none' ? (
            <Segmented
              size="sm"
              ariaLabel={t('analytics.conn.concurrency.measureLabel')}
              value={measure}
              onChange={setMeasure}
              options={[
                { value: 'peak', label: t('analytics.conn.concurrency.peak'), title: t('analytics.conn.concurrency.peakTip') },
                { value: 'average', label: t('analytics.conn.concurrency.average'), title: t('analytics.conn.concurrency.averageTip') },
              ]}
            />
          ) : null}
        </>
      }
    >
      <MultiLineChart
        times={times}
        series={series}
        formatValue={formatValue}
        onSelect={links.onSelect}
        onWindow={links.onWindow}
        ariaLabel={title}
        openIndex={openIndex}
        height={260}
      />
    </ChartFrame>
  );
}
