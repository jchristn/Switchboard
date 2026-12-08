// The Errors view's charts (../../../../../archive/V7_ANALYTICS_PLAN.md "HTTP listeners"): AN-07 error rate over time, client errors
// against server errors as counts or as a rate, optionally one line per listener, endpoint, or origin, with a 404
// toggle as PepperX has; and AN-06 status codes, the origin's responses split from the ones Switchboard
// generated, with the Switchboard responses by reason (response source). Modeled on PepperX
// `views/analytics/ErrorsPanel.jsx`.


import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../../hooks/useFormatters';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { HTTP_PROTOCOLS, NONE_GROUP, OTHER_GROUP, RESPONSE_SOURCES, STATUS_STYLE, analyticsQuery, scopedProtocols } from '../../../utils/analytics';
import { frameState, useAnalytics, usePanelSetting, usePanelToggle } from '../AnalyticsContext';
import ChartFrame from '../ChartFrame';
import {
  ChartCheck,
  ChartSelect,
  ChartToggle,
  SegmentBars,
  TimeSeriesFrame,
  groupSeries,
  noRecords,
  sentence,
  seriesTimes,
  useAnalyticsRequest,
  useGroupLabel,
  useWindowText,
} from './chartPanelKit';

/** Dimensions the error chart can split by. */
export const ERROR_SPLITS = ['none', 'listener', 'endpoint', 'origin', 'instance'];

/** Sources Switchboard answers itself: every source but the origin's own response. */
export const SWITCHBOARD_SOURCES = RESPONSE_SOURCES.filter((source) => source !== 'Origin');

/** The status filter for history from the toolbar's status classes and the 404 toggle (statusFilter grammar). */
export function errorStatusFilter(statusClass, exclude404) {
  const chosen = statusClass ? statusClass.split(',') : ['ClientError', 'ServerError'];
  const terms = [];
  if (chosen.includes('ClientError')) terms.push('4xx');
  if (chosen.includes('ServerError')) terms.push('5xx');
  if (!terms.length) return '';
  if (exclude404 && terms.includes('4xx')) terms.push('!404');
  return terms.join(',');
}

/** The AN-07 request: errors per bucket, HTTP protocols only, optionally grouped. */
export function errorRequest(params, split, exclude404) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return null;
  return [
    'getAnalyticsSeries',
    analyticsQuery(params, {
      metric: 'errors',
      protocol,
      groupBy: split,
      top: 8,
      excludeStatus: exclude404 ? '404' : undefined,
    }),
  ];
}

const rate = (part, whole) => (whole ? part / whole : null);

/** AN-07 Error rate over time. */
export function ErrorRateOverTime() {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const { params, catalog, window: timeWindow } = useAnalytics();
  const labelOf = useGroupLabel();
  const windowText = useWindowText();
  const [mode, setMode] = usePanelSetting('errorRate.mode', ['count', 'rate'], 'count');
  const [split, setSplit] = usePanelSetting('errorRate.split', ERROR_SPLITS, 'none');
  const [include404, setInclude404] = usePanelToggle('errorRate.404', true);
  const request = errorRequest(params, split, !include404);
  const result = useAnalyticsRequest(request);
  const data = result.data;
  const { times, openIndex, stepMs } = seriesTimes(data, timeWindow.stepMs);

  let series;
  let kind;
  if (split === 'none') {
    const points = data?.series?.[0]?.points ?? [];
    const classes = [
      { key: 'ClientError', field: 'clientErrorCount' },
      { key: 'ServerError', field: 'serverErrorCount' },
    ];
    series = classes.map(({ key, field }) => ({
      key,
      label: t(`analytics.statusClasses.${key}`),
      ...STATUS_STYLE[key],
      values: points.map((point) => (mode === 'count' ? point[field] : rate(point[field], point.count))),
    }));
    kind = mode === 'count' ? 'bar' : 'line';
  } else {
    series = groupSeries(
      data,
      (point) => (mode === 'count' ? point.clientErrorCount + point.serverErrorCount : rate(point.clientErrorCount + point.serverErrorCount, point.count)),
      labelOf
    );
    kind = mode === 'count' ? 'area' : 'line';
  }

  const totals = data?.totals;
  const errors = totals ? totals.clientErrorCount + totals.serverErrorCount : 0;
  const title = t('analytics.http.errorRate.title');
  const summary = sentence(title, windowText, [
    totals ? t('analytics.http.summary.errors', {
          client: t('analytics.http.summary.clientErrors', { value: f.count(totals.clientErrorCount), count: totals.clientErrorCount }),
          server: t('analytics.http.summary.serverErrors', { value: f.count(totals.serverErrorCount), count: totals.serverErrorCount }),
        }) : null,
    totals ? t('analytics.http.summary.errorRate', { value: f.share(totals.errorRate) }) : null,
    include404 ? null : t('analytics.http.errorRate.without404'),
  ]);

  const actions = (
    <>
      <ChartToggle
        label={t('analytics.http.errorRate.mode')}
        value={mode}
        onChange={setMode}
        options={[
          { value: 'count', label: t('analytics.http.errorRate.counts'), title: t('analytics.http.errorRate.countsTip') },
          { value: 'rate', label: t('analytics.http.errorRate.rate'), title: t('analytics.http.errorRate.rateTip') },
        ]}
      />
      <ChartSelect
        label={t('analytics.http.splitBy')}
        tip={t('analytics.http.splitByTip')}
        value={split}
        onChange={setSplit}
        options={ERROR_SPLITS.map((value) => ({ value, label: value === 'none' ? t('analytics.http.splitNone') : t(`analytics.filters.${value}`) }))}
      />
      <ChartCheck label={t('analytics.http.errorRate.include404')} tip={t('analytics.http.errorRate.include404Tip')} checked={include404} onChange={setInclude404} />
    </>
  );

  return (
    <TimeSeriesFrame
      id="an-07"
      title={title}
      help={t('analytics.http.errorRate.help')}
      kind={kind}
      state={frameState(result, catalog, (value) => noRecords(value) || !errors)}
      times={times}
      openIndex={openIndex}
      stepMs={stepMs}
      series={series}
      format={mode === 'count' ? f.count : f.share}
      summary={summary}
      selection={{ status: errorStatusFilter(params.statusClass, !include404) }}
      actions={actions}
      notApplicable={!request}
      notApplicableMessage={t('analytics.http.httpOnly')}
      emptyMessage={t('analytics.http.errorRate.none')}
      exportName="error-rate"
    />
  );
}

/** The status class of a status code text ("404" is a client error). */
export function classOfCode(code) {
  const value = Number(code);
  if (!Number.isFinite(value)) return null;
  if (value >= 500) return 'ServerError';
  if (value >= 400) return 'ClientError';
  return 'Success';
}

/** The AN-06 requests: status codes the origin sent, status codes Switchboard sent, and Switchboard's reasons. */
export function statusRequests(params) {
  const protocol = scopedProtocols(params, HTTP_PROTOCOLS);
  if (!protocol) return null;
  const base = { protocol, groupBy: 'statusCode', top: 50, orderBy: 'value' };
  return {
    origin: ['getAnalyticsBreakdown', analyticsQuery(params, { ...base, source: 'Origin' })],
    switchboard: ['getAnalyticsBreakdown', analyticsQuery(params, { ...base, source: SWITCHBOARD_SOURCES.join(',') })],
    sources: ['getAnalyticsBreakdown', analyticsQuery(params, { protocol, groupBy: 'source', top: 20, source: SWITCHBOARD_SOURCES.join(',') })],
  };
}

/**
 * Merge the two status code breakdowns into one row per code (or per class with `byClass`), with the origin's
 * and Switchboard's counts side by side, sorted by code.
 */
export function statusRows(origin, switchboard, byClass) {
  const rows = new Map();
  const add = (data, side) => {
    for (const row of data?.rows ?? []) {
      if (!row.count) continue;
      const code = row.other ? OTHER_GROUP : row.value;
      if (code === NONE_GROUP) continue;
      const key = byClass && !row.other ? `${String(code).charAt(0)}xx` : code;
      const entry = rows.get(key) ?? { key, origin: 0, switchboard: 0 };
      entry[side] += row.count;
      rows.set(key, entry);
    }
  };
  add(origin, 'origin');
  add(switchboard, 'switchboard');
  return [...rows.values()]
    .map((entry) => ({ ...entry, total: entry.origin + entry.switchboard }))
    .sort((a, b) => (a.key === OTHER_GROUP ? 1 : b.key === OTHER_GROUP ? -1 : String(a.key).localeCompare(String(b.key))));
}

const ORIGIN_COLOR = 'var(--color-chart-1)';
const SWITCHBOARD_COLOR = 'var(--color-chart-5)';

/** AN-06 Status code breakdown. */
export function StatusCodes() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const f = useAnalyticsFormat();
  const { params, catalog, historyLinkFor } = useAnalytics();
  const windowText = useWindowText();
  const [byClass, setByClass] = usePanelToggle('statusCodes.byClass', false);
  const requests = statusRequests(params);
  const origin = useAnalyticsRequest(requests?.origin ?? null);
  const switchboard = useAnalyticsRequest(requests?.switchboard ?? null);
  const sources = useAnalyticsRequest(requests?.sources ?? null);

  const loaded = origin.data && switchboard.data;
  const rows = loaded ? statusRows(origin.data, switchboard.data, byClass) : [];
  const total = rows.reduce((sum, row) => sum + row.total, 0);
  const segments = [
    { key: 'origin', label: t('analytics.http.status.origin'), color: ORIGIN_COLOR },
    { key: 'switchboard', label: t('analytics.http.status.switchboard'), color: SWITCHBOARD_COLOR },
  ];
  const codeLabel = (key) => {
    if (key === OTHER_GROUP) return t('analytics.panel.other');
    if (byClass) return key;
    return t('analytics.http.status.code', { code: key, statusClass: t(`analytics.statusClasses.${classOfCode(key)}`) });
  };
  const bars = rows.map((row) => ({
    key: row.key,
    label: codeLabel(row.key),
    href: row.key === OTHER_GROUP ? null : historyLinkFor({ status: row.key }),
    total: row.total,
    note: total ? `(${f.share(row.total / total)})` : null,
    segments: [
      { key: 'origin', value: row.origin },
      { key: 'switchboard', value: row.switchboard },
    ],
  }));
  const generated = rows.reduce((sum, row) => sum + row.switchboard, 0);

  const sourceRows = (sources.data?.rows ?? []).filter((row) => row.count > 0);
  const sourceBars = sourceRows.map((row) => {
    const name = row.other ? OTHER_GROUP : row.value;
    const status = [row.clientErrorCount ? '4xx' : null, row.serverErrorCount ? '5xx' : null].filter(Boolean).join(',');
    return {
      key: name,
      label: name === OTHER_GROUP ? t('analytics.panel.other') : t(`analytics.http.sources.${name}`, { defaultValue: name }),
      href: historyLinkFor(status ? { status } : {}),
      total: row.count,
      note: generated ? `(${f.share(row.count / generated)})` : null,
      segments: [{ key: 'switchboard', value: row.count }],
    };
  });

  const title = t('analytics.http.status.title');
  const state = frameState(
    { data: loaded ? { partial: origin.data.partial } : null, loading: origin.loading || switchboard.loading, error: origin.error ?? switchboard.error, reload: origin.reload },
    catalog,
    () => total === 0
  );
  const summary = sentence(title, windowText, [
    t('analytics.http.summary.total', { value: f.count(total) }),
    t('analytics.http.status.generatedSummary', { value: f.count(generated), share: f.share(total ? generated / total : 0) }),
    ...rows.slice(0, 5).map((row) => `${codeLabel(row.key)} ${fmt.number(row.total)}`),
  ]);
  const table = {
    columns: [
      { key: 'label', label: byClass ? t('analytics.http.status.class') : t('analytics.http.status.codeColumn') },
      { key: 'origin', label: t('analytics.http.status.origin'), align: 'right', render: (row) => fmt.number(row.origin) },
      { key: 'switchboard', label: t('analytics.http.status.switchboard'), align: 'right', render: (row) => fmt.number(row.switchboard) },
      { key: 'total', label: t('analytics.chart.total'), align: 'right', render: (row) => fmt.number(row.total) },
      { key: 'share', label: t('analytics.chart.share'), align: 'right', render: (row) => f.share(row.share), csv: (row) => row.share },
    ],
    rows: rows.map((row) => ({ id: row.key, label: row.key === OTHER_GROUP ? t('analytics.panel.other') : row.key, origin: row.origin, switchboard: row.switchboard, total: row.total, share: total ? row.total / total : 0 })),
    rowKey: (row) => row.id,
  };

  return (
    <div id="an-06" className="sb-an-slot" data-surface="status-codes">
      <ChartFrame
        title={title}
        help={t('analytics.http.status.help')}
        legend={segments.map((segment) => ({ key: segment.key, label: segment.label, color: segment.color, area: true }))}
        summary={summary}
        state={state}
        table={table}
        notApplicable={!requests}
        notApplicableMessage={t('analytics.http.httpOnly')}
        exportName="status-codes"
        historyHref={historyLinkFor({})}
        actions={
          <ChartToggle
            label={t('analytics.http.status.group')}
            value={byClass ? 'class' : 'code'}
            onChange={(value) => setByClass(value === 'class')}
            options={[
              { value: 'code', label: t('analytics.http.status.byCode'), title: t('analytics.http.status.byCodeTip') },
              { value: 'class', label: t('analytics.http.status.byClass'), title: t('analytics.http.status.byClassTip') },
            ]}
          />
        }
      >
        <div className="sb-an-status">
          <SegmentBars rows={bars} segments={segments} label={title} formatValue={f.count} linkTip={t('analytics.http.status.linkTip')} />
          {sourceBars.length ? (
            <div className="sb-an-status__sources">
              <h4 className="sb-an-status__heading" title={t('analytics.http.status.sourcesTip')}>
                {t('analytics.http.status.sources')}
              </h4>
              <SegmentBars
                rows={sourceBars}
                segments={[segments[1]]}
                label={t('analytics.http.status.sources')}
                formatValue={f.count}
                linkTip={t('analytics.http.status.linkTip')}
              />
            </div>
          ) : null}
        </div>
      </ChartFrame>
    </div>
  );
}

export default function ErrorsPanels() {
  return (
    <div className="sb-an-grid">
      <ErrorRateOverTime />
      <StatusCodes />
    </div>
  );
}
