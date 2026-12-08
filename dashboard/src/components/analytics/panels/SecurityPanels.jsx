// The Security view's panels (V7_ANALYTICS_PLAN.md "Security and certificates"): AN-39 certificates, as days until
// each certificate Switchboard holds expires (listener PFX files, the management listener's, and the ACME
// certificate), over the window and now; and automatic TLS (ACME): renewals and failures over time from the
// `AcmeRenewals` and `AcmeRenewalFailures` counters, with the order's names, the names HTTP-01 cannot validate, and
// the names left off by the 100-name cap from `GET /acme`.

import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, useAnalyticsData } from '../AnalyticsContext';
import { useAnalyticsRequests } from '../KpiRow';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { counterQuery } from '../../../utils/analytics';
import { noReadings, timeTable, useGauges } from './connectionKit';
import { bucketTimes, counterTotal, counterValues, gaugeLines, newest, seriesOfGauge } from './opsKit';
import './LivePanels.css';

/** Days at which a certificate's expiry is a warning and an error. */
export const EXPIRY_WARNING_DAYS = 30;
export const EXPIRY_DANGER_DAYS = 14;

/** Tone of a days-to-expiry reading. */
export function expiryTone(days) {
  if (days === null || days === undefined) return 'neutral';
  if (days < EXPIRY_DANGER_DAYS) return 'danger';
  if (days < EXPIRY_WARNING_DAYS) return 'warning';
  return 'success';
}

/** Certificates with their newest days to expiry, soonest first. */
export function certificateRows(response) {
  return seriesOfGauge(response, 'CertificateDaysToExpiry')
    .map((item) => ({ name: item.value ?? item.gauge, days: newest(item) }))
    .sort((a, b) => (a.days ?? Infinity) - (b.days ?? Infinity) || String(a.name).localeCompare(String(b.name)));
}

/** AN-39: days until each certificate expires, now and over the window. */
export function CertificatesPanel({ acme }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, setWindow } = useAnalytics();
  const result = useGauges(['CertificateDaysToExpiry'], { groupBy: 'certificate', top: 50 });
  const data = result.data;
  const rows = certificateRows(data);
  const { times, openIndex } = bucketTimes(data);
  const stepMs = data?.bucketSeconds ? data.bucketSeconds * 1000 : 60000;
  const series = gaugeLines(seriesOfGauge(data, 'CertificateDaysToExpiry'), 'average');
  const acmeNames = new Set((acme?.certificate?.dnsNames ?? []).map((name) => name.toLowerCase()));
  const scale = Math.max(90, ...rows.map((row) => row.days ?? 0));
  const title = t('analytics.acme.certificates.title');
  const onWindow = useCallback(
    (from, to) => {
      if (times[from] === undefined || times[to] === undefined) return;
      setWindow(times[from], times[to] + stepMs);
    },
    [times, stepMs, setWindow]
  );
  const soonest = rows.find((row) => row.days !== null);

  return (
    <ChartFrame
      title={title}
      help={t('analytics.acme.certificates.help', { warning: EXPIRY_WARNING_DAYS, danger: EXPIRY_DANGER_DAYS })}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={
        soonest
          ? t('analytics.acme.certificates.summary', { total: f.exact(rows.length), count: rows.length, name: soonest.name, days: f.days(soonest.days) })
          : ''
      }
      state={frameState(result, catalog, noReadings)}
      emptyMessage={t('analytics.acme.certificates.empty')}
      table={timeTable(times, series, f.days, t, fmt)}
      exportName="certificates"
    >
      <div className="sb-an-live">
        <ul className="sb-an-meter-list" aria-label={title}>
          {rows.map((row) => {
            const tone = expiryTone(row.days);
            const tip = t('analytics.acme.certificates.barTip', { name: row.name, days: f.days(row.days) });
            return (
              <li key={row.name} title={tip}>
                <div className="sb-an-meter__head">
                  <span className="sb-an-meter__name">
                    <span className="sb-an-live__mono">{row.name}</span>
                    {acmeNames.has(String(row.name).toLowerCase()) ? <Badge tone="info">{t('analytics.acme.certificates.sourceAcme')}</Badge> : null}
                  </span>
                  <span className="sb-an-meter__value">
                    <Badge tone={tone}>{f.days(row.days)}</Badge>
                  </span>
                </div>
                <div className="sb-an-meter__track" role="img" aria-label={tip}>
                  <span
                    className={`sb-an-meter__fill${tone === 'danger' ? ' sb-an-meter__fill--danger' : tone === 'warning' ? ' sb-an-meter__fill--warning' : ''}`}
                    style={{ width: `${Math.max(1, ((row.days ?? 0) / scale) * 100)}%` }}
                  />
                </div>
              </li>
            );
          })}
        </ul>
        {times.length && series.length ? (
          <>
            <h4 className="sb-an-live__subtitle">{t('analytics.acme.certificates.chartTitle')}</h4>
            <MultiLineChart times={times} series={series} formatValue={f.days} onWindow={onWindow} ariaLabel={t('analytics.acme.certificates.chartTitle')} openIndex={openIndex} height={200} />
          </>
        ) : null}
      </div>
    </ChartFrame>
  );
}

/** A list of names with its full count ("3 of 140"). */
function NameList({ label, names, count, tone = 'neutral', empty }) {
  const { t } = useTranslation();
  return (
    <div>
      <h4 className="sb-an-live__subtitle">
        {label} <Badge tone={count ? tone : 'neutral'}>{count ?? 0}</Badge>
      </h4>
      {names?.length ? (
        <p className="sb-an-ops-metric">
          <span className="sb-an-live__mono">{names.join(', ')}</span>
          {count > names.length ? <span>{t('analytics.acme.moreNames', { count: count - names.length })}</span> : null}
        </p>
      ) : (
        <p className="sb-an-drain__none">{empty}</p>
      )}
    </div>
  );
}

/** AN-39: automatic TLS: renewals and failures over time, and the order's names, including those left off. */
export function AcmePanel({ acmeResult }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, params } = useAnalytics();
  const counters = useAnalyticsRequests({
    renewals: ['getAnalyticsSeries', counterQuery(params, 'AcmeRenewals')],
    failures: ['getAnalyticsSeries', counterQuery(params, 'AcmeRenewalFailures')],
  });
  const acme = acmeResult.data;
  const renewalsData = counters.data?.renewals?.data ?? null;
  const failuresData = counters.data?.failures?.data ?? null;
  const failed = counters.data ? Object.values(counters.data).find((answer) => answer.error) : null;
  const { times, openIndex } = bucketTimes(renewalsData);
  const series = [
    { key: 'renewals', label: t('analytics.acme.renewals'), color: 'var(--color-chart-1)', dash: '', values: counterValues(renewalsData) },
    { key: 'failures', label: t('analytics.acme.failures'), color: 'var(--color-danger)', dash: '6,3', values: counterValues(failuresData) },
  ];
  const renewals = counterTotal(renewalsData) ?? 0;
  const failures = counterTotal(failuresData) ?? 0;
  const enabled = Boolean(acme?.enabled);
  const title = t('analytics.acme.title');
  const state = counters.data
    ? frameState({ data: failed ? null : counters.data, error: failed?.error ?? null, loading: false, reload: counters.reload }, catalog)
    : frameState(counters, catalog);

  return (
    <ChartFrame
      title={title}
      help={t('analytics.acme.help')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
      summary={t('analytics.acme.summary', { renewals: f.count(renewals), failures: f.count(failures) })}
      state={state}
      table={timeTable(times, series, f.count, t, fmt)}
      exportName="acme-renewals"
    >
      <div className="sb-an-live">
        {acmeResult.error ? (
          <p className="sb-an-note">{t('analytics.acme.statusFailed')}</p>
        ) : acme && !enabled ? (
          <p className="sb-an-note">{t('analytics.acme.disabled')}</p>
        ) : acme ? (
          <>
            <p className="sb-an-ops-metric">
              <span>
                {t('analytics.acme.expires')} <strong>{acme.certificate?.notAfterUtc ? fmt.dateTime(acme.certificate.notAfterUtc) : '-'}</strong>
              </span>
              <span>
                {t('analytics.acme.renewalDue')} <strong>{acme.renewalDueUtc ? fmt.dateTime(acme.renewalDueUtc) : '-'}</strong>
              </span>
              <span>
                {t('analytics.acme.lastSuccess')} <strong>{acme.lastSuccessUtc ? fmt.relative(acme.lastSuccessUtc) : '-'}</strong>
              </span>
              {acme.renewing ? <Badge tone="info">{t('analytics.acme.renewing')}</Badge> : null}
              {acme.certificate?.placeholder ? <Badge tone="warning">{t('analytics.acme.placeholder')}</Badge> : null}
            </p>
            {acme.lastError ? (
              <p className="sb-an-note" role="note">
                {t('analytics.acme.lastError', { error: acme.lastError })}
              </p>
            ) : null}
            <div className="sb-an-ops-subgrid">
              <NameList label={t('analytics.acme.hostNames')} names={acme.hostNames} count={acme.hostNameCount} empty={t('analytics.acme.noNames')} />
              <NameList
                label={t('analytics.acme.excludedNames')}
                names={acme.excludedHostNames}
                count={acme.excludedHostNameCount}
                tone="danger"
                empty={t('analytics.acme.noExcluded')}
              />
              <NameList
                label={t('analytics.acme.skippedNames')}
                names={acme.skippedHostNames}
                count={acme.skippedHostNameCount}
                tone="warning"
                empty={t('analytics.acme.noSkipped')}
              />
            </div>
          </>
        ) : null}
        {enabled || renewals || failures ? (
          <MultiLineChart times={times} series={series} formatValue={f.count} ariaLabel={title} openIndex={openIndex} height={200} />
        ) : null}
        <p className="sb-an-note">{t('analytics.acme.counterNote')}</p>
      </div>
    </ChartFrame>
  );
}

/** The Security view below its KPI row. */
export default function SecurityPanels() {
  const acme = useAnalyticsData((client) => client.getAcmeStatus(), ['acme']);
  return (
    <div className="sb-an-conn-grid" data-testid="analytics-security-panels">
      <div className="sb-an-conn-grid__wide">
        <CertificatesPanel acme={acme.data} />
      </div>
      <div className="sb-an-conn-grid__wide">
        <AcmePanel acmeResult={acme} />
      </div>
    </div>
  );
}
