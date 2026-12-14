import { useCallback, useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, ConfirmModal, Icons } from '../ui';
import { formatDateTime, formatList, formatNumber } from '../../i18n/formatters';
import { ACME_MAX_HOST_NAMES } from '../../utils/policies';
import './policies.css';

// GET /acme NextRenewalReason (7.4.0) to its label.
const RENEWAL_REASON_KEYS = {
  NoCertificate: 'policies.acmePanel.reasonNoCertificate',
  RenewBeforeDays: 'policies.acmePanel.reasonRenewBeforeDays',
  RenewalInfo: 'policies.acmePanel.reasonRenewalInfo',
  RenewalInfoImmediate: 'policies.acmePanel.reasonRenewalInfoImmediate',
  HostNamesChanged: 'policies.acmePanel.reasonHostNamesChanged',
};

// Automatic TLS status (GET /acme) and renewing on demand (POST /acme/renew). `apiClient` is the management
// client; `canRenew` is false for read-only callers, who see the status only. A client without the ACME
// methods, or a server without the routes (404), shows the "not available" note.
export default function AcmePanel({ apiClient, canRenew = false }) {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const [status, setStatus] = useState(null);
  const [loadError, setLoadError] = useState(null);
  const [unavailable, setUnavailable] = useState(false);
  const [loading, setLoading] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const [renewing, setRenewing] = useState(false);
  const [renewResult, setRenewResult] = useState(null);
  const [renewError, setRenewError] = useState(null);

  const supported =
    typeof apiClient?.getAcmeStatus === 'function' && typeof apiClient?.renewAcmeCertificate === 'function';

  const load = useCallback(async () => {
    if (!supported) {
      setUnavailable(true);
      return;
    }
    setLoading(true);
    setLoadError(null);
    try {
      setStatus(await apiClient.getAcmeStatus());
      setUnavailable(false);
    } catch (err) {
      if (err?.status === 404) setUnavailable(true);
      else setLoadError(err?.message || t('policies.acmePanel.loadError'));
    } finally {
      setLoading(false);
    }
  }, [apiClient, supported, t]);

  useEffect(() => {
    load();
  }, [load]);

  const doRenew = async () => {
    setRenewing(true);
    setRenewError(null);
    setRenewResult(null);
    try {
      const next = await apiClient.renewAcmeCertificate();
      setStatus(next);
      setRenewResult(next?.certificate?.notAfterUtc ?? null);
    } catch (err) {
      setRenewError(err?.message || t('policies.acmePanel.renewError'));
      await load();
    } finally {
      setRenewing(false);
      setConfirming(false);
    }
  };

  if (unavailable) {
    return <p className="pol-muted">{t('policies.acmePanel.unavailable')}</p>;
  }

  const when = (value) => (value ? formatDateTime(value, locale) : t('policies.acmePanel.never'));
  const cert = status?.certificate ?? null;
  const hostNames = Array.isArray(status?.hostNames) ? status.hostNames : [];
  const skipped = Array.isArray(status?.skippedHostNames) ? status.skippedHostNames : [];
  // Names past the 100 one order takes (C2.7). The server lists at most 100 of them; the count is the full number.
  const excluded = Array.isArray(status?.excludedHostNames) ? status.excludedHostNames : [];
  const excludedCount = Math.max(Number(status?.excludedHostNameCount) || 0, excluded.length);
  const excludedList =
    excludedCount > excluded.length
      ? formatList([...excluded, t('policies.acmePanel.excludedMore', { count: formatNumber(excludedCount - excluded.length, locale) })], locale)
      : formatList(excluded, locale);

  // DNS-01 and renewal information (7.4.0); a server before 7.4 sends neither, and the rows are left out.
  const dns01 = status?.challengeType === 'Dns01';
  const challenge = status?.challengeType
    ? [
        [
          'challengeType',
          dns01
            ? t('policies.acmePanel.challengeDns01', { provider: status.dnsProvider || t('policies.acmePanel.noDnsProvider') })
            : t('policies.settings.acmeChallengeHttp01'),
        ],
      ]
    : [];
  const ariWindow = status?.renewalInfo?.windowStartUtc && status?.renewalInfo?.windowEndUtc ? status.renewalInfo : null;
  const ari = ariWindow
    ? [
        [
          'renewalWindow',
          t('policies.acmePanel.renewalWindowValue', {
            start: formatDateTime(ariWindow.windowStartUtc, locale),
            end: formatDateTime(ariWindow.windowEndUtc, locale),
          }),
        ],
      ]
    : [];
  const reasonKey = RENEWAL_REASON_KEYS[status?.nextRenewalReason];
  const reason = reasonKey ? [['renewalReason', t(reasonKey)]] : [];
  const ariError = status?.renewalInfo?.lastError || null;

  const rows = status?.enabled
    ? [
        ['directory', status.directoryUrl || '—'],
        ...challenge,
        ['hostNames', hostNames.length > 0 ? formatList(hostNames, locale) : t('policies.acmePanel.noHostNames')],
        ['issuer', cert ? (cert.placeholder ? t('policies.acmePanel.placeholder') : cert.issuer) : '—'],
        ['validUntil', cert ? when(cert.notAfterUtc) : '—'],
        ['renewalDue', status.renewalDueUtc ? when(status.renewalDueUtc) : '—'],
        ...reason,
        ...ari,
        ['lastSuccess', when(status.lastSuccessUtc)],
        ['nextCheck', when(status.nextCheckUtc)],
        ['renewals', `${formatNumber(status.renewals || 0, locale)} / ${formatNumber(status.failures || 0, locale)}`],
      ]
    : [];

  return (
    <div className="pol-acme">
      <div className="pol-cache__header">
        <p className="pol-help">{t('policies.acmePanel.help')}</p>
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          onClick={load}
          disabled={loading}
          title={t('policies.acmePanel.refreshTip')}
        >
          <Icons.Refresh size={14} />
          {t('policies.acmePanel.refresh')}
        </button>
      </div>
      {loadError && (
        <p className="pol-warning" role="alert">
          {loadError}
        </p>
      )}
      {status && !status.enabled && <p className="pol-muted">{t('policies.acmePanel.disabled')}</p>}
      {status?.enabled && (
        <>
          <div>
            {cert && cert.placeholder ? (
              <Badge tone="warning" title={t('policies.acmePanel.placeholderTip')}>
                {t('policies.acmePanel.statePlaceholder')}
              </Badge>
            ) : cert ? (
              <Badge tone="success" title={t('policies.acmePanel.stateIssuedTip')}>
                {t('policies.acmePanel.stateIssued')}
              </Badge>
            ) : null}
            {status.renewing && (
              <Badge tone="info" title={t('policies.acmePanel.stateRenewingTip')}>
                {t('policies.acmePanel.stateRenewing')}
              </Badge>
            )}
          </div>
          <dl className="pol-cache__stats pol-acme__stats">
            {rows.map(([key, display]) => (
              <div key={key} className="pol-cache__stat" title={t(`policies.acmePanel.stats.${key}Tip`)}>
                <dt>{t(`policies.acmePanel.stats.${key}`)}</dt>
                <dd className="pol-acme__value">{display}</dd>
              </div>
            ))}
          </dl>
          {ariError && (
            <p className="pol-warning" title={t('policies.acmePanel.renewalInfoErrorTip')}>
              {t('policies.acmePanel.renewalInfoError', { error: ariError })}
            </p>
          )}
          {skipped.length > 0 && (
            <p className="pol-warning" title={t('policies.acmePanel.skippedTip')}>
              {t('policies.acmePanel.skipped', { list: formatList(skipped, locale) })}
            </p>
          )}
          {excludedCount > 0 && (
            <p className="pol-warning" title={t('policies.acmePanel.excludedTip', { max: formatNumber(ACME_MAX_HOST_NAMES, locale) })}>
              {t('policies.acmePanel.excluded', {
                count: formatNumber(excludedCount, locale),
                max: formatNumber(ACME_MAX_HOST_NAMES, locale),
                list: excludedList,
              })}
            </p>
          )}
          {status.lastError && (
            <p className="pol-warning" role="alert" title={t('policies.acmePanel.lastErrorTip')}>
              {t('policies.acmePanel.lastError', { error: status.lastError })}
            </p>
          )}
          <div>
            <button
              type="button"
              className="btn btn-primary btn-sm"
              disabled={!canRenew || renewing}
              onClick={() => setConfirming(true)}
              title={t('policies.acmePanel.renewTip')}
            >
              <Icons.Lock size={14} />
              {t('policies.acmePanel.renew')}
            </button>
          </div>
          {!canRenew && <p className="pol-muted">{t('policies.acmePanel.readOnly')}</p>}
          {renewResult != null && (
            <p className="pol-muted" role="status">
              {t('policies.acmePanel.renewed', { date: formatDateTime(renewResult, locale) })}
            </p>
          )}
          {renewError && (
            <p className="pol-warning" role="alert">
              {renewError}
            </p>
          )}
        </>
      )}

      <ConfirmModal
        open={confirming}
        onCancel={() => setConfirming(false)}
        onConfirm={doRenew}
        busy={renewing}
        title={t('policies.acmePanel.confirmTitle')}
        message={t('policies.acmePanel.confirmMessage', { list: formatList(hostNames, locale) })}
        confirmLabel={t('policies.acmePanel.renew')}
      />
    </div>
  );
}

AcmePanel.propTypes = {
  apiClient: PropTypes.shape({
    getAcmeStatus: PropTypes.func,
    renewAcmeCertificate: PropTypes.func,
  }).isRequired,
  canRenew: PropTypes.bool,
};
