import { createElement, useCallback, useEffect, useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  ConfirmModal,
  JsonViewerModal,
  TableSearch,
  Badge,
  Metric,
  CopyButton,
  ErrorBanner,
  Icons,
} from '../ui';
import './ResourceViews.css';
import './CertificatesView.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { createdColumn } from './columns';
import { downloadBlob } from '../../utils/chartShare';
import { CERTIFICATE_ISSUERS, CERTIFICATE_SOURCES } from '../../utils/policies';

const DAY_MS = 24 * 60 * 60 * 1000;
// A certificate that ends within this many days is shown as expiring soon.
export const EXPIRING_SOON_DAYS = 14;
// The most pending names listed on the page; the count is the full number.
const PENDING_SHOWN = 20;

/** 'expired', 'soon', 'ok', or null (no date) for a certificate's NotAfterUtc. */
export function expiryState(notAfterUtc, now = Date.now()) {
  if (!notAfterUtc) return null;
  const end = new Date(notAfterUtc).getTime();
  if (!Number.isFinite(end)) return null;
  if (end <= now) return 'expired';
  if (end - now <= EXPIRING_SOON_DAYS * DAY_MS) return 'soon';
  return 'ok';
}

const ISSUER_LABEL_KEYS = { Acme: 'certificates.issuerAcme', Internal: 'certificates.issuerInternal' };
const SOURCE_LABEL_KEYS = { Configured: 'certificates.sourceConfigured', OnDemand: 'certificates.sourceOnDemand' };

// Certificates (7.4.0): the TLS certificate store (GET /tls), the stored certificates one server page at a time
// (GET /tls/certificates, search and filters on the server), renew and delete for administrators, and the internal
// CA root for download.
export default function CertificatesView() {
  const { t } = useTranslation();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const fmt = useFormatters();

  const [status, setStatus] = useState(null);
  const [statusError, setStatusError] = useState(null);
  const [statusLoading, setStatusLoading] = useState(true);
  const [unavailable, setUnavailable] = useState(false);
  const [downloading, setDownloading] = useState(false);

  const [issuerFilter, setIssuerFilter] = useState('');
  const [sourceFilter, setSourceFilter] = useState('');

  const [jsonRow, setJsonRow] = useState(null);
  const [renewRow, setRenewRow] = useState(null);
  const [renewing, setRenewing] = useState(false);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const table = useServerTable({
    tableKey: 'tlsCertificates',
    errorMessage: t('certificates.loadError'),
    fetchPage: (query) => apiClient.enumerateTlsCertificates(query),
    filters: { issuer: issuerFilter, source: sourceFilter },
    defaultSort: { key: 'name', field: 'Name', dir: 'asc' },
  });
  const reloadTable = table.reload;

  const loadStatus = useCallback(async () => {
    setStatusLoading(true);
    setStatusError(null);
    try {
      const data = await apiClient.getTlsStatus();
      if (!mounted.current) return;
      setStatus(data ?? null);
      setUnavailable(false);
    } catch (err) {
      if (!mounted.current) return;
      if (err?.status === 404) setUnavailable(true);
      else setStatusError(err?.message || t('certificates.statusError'));
    } finally {
      if (mounted.current) setStatusLoading(false);
    }
  }, [apiClient, t]);

  useEffect(() => {
    loadStatus();
  }, [loadStatus]);

  const refreshAll = () => {
    loadStatus();
    reloadTable();
  };

  const downloadRootCa = async () => {
    setDownloading(true);
    try {
      const { blob, fileName } = await apiClient.downloadTlsRootCa();
      downloadBlob(blob, fileName || 'switchboard-root-ca.pem');
    } catch (err) {
      showError(`${t('certificates.downloadError')}: ${err?.message || ''}`);
    } finally {
      if (mounted.current) setDownloading(false);
    }
  };

  const confirmRenew = async () => {
    if (!renewRow) return;
    setRenewing(true);
    try {
      const next = await apiClient.renewTlsCertificate(renewRow.name);
      showSuccess(
        next?.notAfterUtc
          ? t('certificates.renewed', { name: renewRow.name, date: fmt.dateTime(next.notAfterUtc) })
          : t('certificates.renewedNoDate', { name: renewRow.name })
      );
      setRenewRow(null);
      refreshAll();
    } catch (err) {
      showError(`${t('certificates.renewError', { name: renewRow.name })}: ${err?.message || ''}`);
    } finally {
      if (mounted.current) setRenewing(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteTlsCertificate(deleteRow.name);
      showSuccess(t('certificates.deleted', { name: deleteRow.name }));
      setDeleteRow(null);
      refreshAll();
    } catch (err) {
      showError(`${t('certificates.deleteError', { name: deleteRow.name })}: ${err?.message || ''}`);
    } finally {
      if (mounted.current) setDeleting(false);
    }
  };

  const when = (value) => (value ? fmt.dateTime(value) : null);

  const columns = [
    {
      key: 'name',
      label: t('certificates.colName'),
      tooltip: t('certificates.colNameTip'),
      sortField: 'Name',
      mono: true,
      pinned: true,
      render: (r) => {
        const others = (Array.isArray(r.hostNames) ? r.hostNames : []).filter((h) => h !== r.name);
        return (
          <span className="cert-name">
            <span title={t('certificates.nameCellTip', { name: r.name })}>{r.name}</span>
            {others.length > 0 && (
              <span className="cert-name__hosts" title={t('certificates.hostNamesTip', { list: fmt.list(r.hostNames) })}>
                {fmt.list(others)}
              </span>
            )}
          </span>
        );
      },
    },
    {
      key: 'issuer',
      label: t('certificates.colIssuer'),
      tooltip: t('certificates.colIssuerTip'),
      render: (r) => (
        <Badge tone={r.issuer === 'Internal' ? 'accent' : 'info'} title={t(r.issuer === 'Internal' ? 'certificates.issuerInternalTip' : 'certificates.issuerAcmeTip')}>
          {ISSUER_LABEL_KEYS[r.issuer] ? t(ISSUER_LABEL_KEYS[r.issuer]) : r.issuer || '—'}
        </Badge>
      ),
    },
    {
      key: 'source',
      label: t('certificates.colSource'),
      tooltip: t('certificates.colSourceTip'),
      render: (r) => (
        <Badge tone="neutral" title={t(r.source === 'OnDemand' ? 'certificates.sourceOnDemandTip' : 'certificates.sourceConfiguredTip')}>
          {SOURCE_LABEL_KEYS[r.source] ? t(SOURCE_LABEL_KEYS[r.source]) : r.source || '—'}
        </Badge>
      ),
    },
    {
      key: 'notAfterUtc',
      label: t('certificates.colExpires'),
      tooltip: t('certificates.colExpiresTip'),
      render: (r) => {
        const state = expiryState(r.notAfterUtc);
        if (!state) return <span title={t('certificates.noDateTip')}>—</span>;
        const date = fmt.dateTime(r.notAfterUtc);
        if (state === 'expired') {
          return (
            <Badge tone="danger" title={t('certificates.expiredTip', { date })}>
              {t('certificates.expired', { date: fmt.date(r.notAfterUtc) })}
            </Badge>
          );
        }
        if (state === 'soon') {
          return (
            <Badge tone="warning" title={t('certificates.expiresSoonTip', { date, days: EXPIRING_SOON_DAYS })}>
              {fmt.relative(r.notAfterUtc)}
            </Badge>
          );
        }
        return <span title={t('certificates.expiresTip', { date })}>{fmt.date(r.notAfterUtc)}</span>;
      },
    },
    {
      key: 'renewalDueUtc',
      label: t('certificates.colRenewAt'),
      tooltip: t('certificates.colRenewAtTip'),
      render: (r) =>
        r.renewalDueUtc ? (
          <span title={t('certificates.renewAtTip', { date: when(r.renewalDueUtc) })}>{fmt.relative(r.renewalDueUtc)}</span>
        ) : (
          <span title={t('certificates.noDateTip')}>—</span>
        ),
    },
    {
      key: 'lastUsedUtc',
      label: t('certificates.colLastUsed'),
      tooltip: t('certificates.colLastUsedTip'),
      render: (r) =>
        r.lastUsedUtc ? (
          <span title={t('certificates.lastUsedTip', { date: when(r.lastUsedUtc) })}>{fmt.relative(r.lastUsedUtc)}</span>
        ) : (
          <span className="rv-muted" title={t('certificates.neverUsedTip')}>
            {t('certificates.never')}
          </span>
        ),
    },
    {
      key: 'lastError',
      label: t('certificates.colLastError'),
      tooltip: t('certificates.colLastErrorTip'),
      render: (r) =>
        r.lastError ? (
          <span
            className="cert-error"
            title={r.lastAttemptUtc ? t('certificates.lastErrorAtTip', { date: when(r.lastAttemptUtc), error: r.lastError }) : r.lastError}
          >
            {r.lastError}
          </span>
        ) : (
          <span title={t('certificates.noErrorTip')}>—</span>
        ),
    },
    {
      key: 'thumbprint',
      label: t('certificates.colThumbprint'),
      tooltip: t('certificates.colThumbprintTip'),
      mono: true,
      defaultHidden: true,
      render: (r) => <span title={r.thumbprint || ''}>{r.thumbprint ? `${String(r.thumbprint).slice(0, 16)}…` : '—'}</span>,
    },
    { ...createdColumn(t, fmt), defaultHidden: true },
    {
      key: 'actions',
      label: '',
      tooltip: t('certificates.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('certificates.actionsFor', { name: row.name })}
          items={entityActions(t, {
            onViewJson: () => setJsonRow(row),
            onDelete: () => setDeleteRow(row),
            canDelete: isAdmin,
            entity: t('certificates.entity'),
            extra: isAdmin
              ? [
                  {
                    key: 'renew',
                    label: t('certificates.renew'),
                    tooltip: t('certificates.renewTip'),
                    icon: createElement(Icons.Refresh, { size: 16 }),
                    onClick: () => setRenewRow(row),
                  },
                ]
              : [],
          })}
        />
      ),
    },
  ];

  const caEnabled = !!status?.internalCa?.enabled;

  return (
    <div className="rv-view cert-view">
      <PageHeader
        title={<span title={t('certificates.pageTip')}>{t('certificates.title')}</span>}
        subtitle={t('certificates.subtitle')}
        actions={
          <div className="cert-header-actions">
            {caEnabled && (
              <button
                type="button"
                className="btn btn-secondary"
                onClick={downloadRootCa}
                disabled={downloading}
                title={t('certificates.downloadRootCaTip')}
              >
                <Icons.Lock size={16} />
                <span>{t('certificates.downloadRootCa')}</span>
              </button>
            )}
            <button type="button" className="btn btn-secondary" onClick={refreshAll} disabled={statusLoading} title={t('certificates.refreshTip')}>
              <Icons.Refresh size={16} />
              <span>{t('common.refresh')}</span>
            </button>
          </div>
        }
      />

      {unavailable ? (
        <p className="cert-unavailable" role="note" title={t('certificates.unavailableTip')}>
          {t('certificates.unavailable')}
        </p>
      ) : (
        <>
          {statusError && <ErrorBanner message={statusError} onRetry={loadStatus} />}
          {status && <TlsStatusSummary status={status} t={t} fmt={fmt} />}

          <section className="cert-section" aria-labelledby="cert-table-title">
            <h2 id="cert-table-title" className="cert-section__title" title={t('certificates.storedTip')}>
              {t('certificates.stored', { total: fmt.number(table.total) })}
            </h2>
            <ServerDataTable
              table={table}
              toolbar={
                <>
                  <TableSearch {...table.searchProps} title={t('certificates.searchTip')} placeholder={t('certificates.searchPlaceholder')} />
                  <select
                    className="form-input rv-toolbar-select"
                    value={issuerFilter}
                    onChange={(e) => setIssuerFilter(e.target.value)}
                    aria-label={t('certificates.filterIssuer')}
                    title={t('certificates.filterIssuerTip')}
                  >
                    <option value="">{t('certificates.filterAnyIssuer')}</option>
                    {CERTIFICATE_ISSUERS.map((issuer) => (
                      <option key={issuer} value={issuer}>
                        {t(ISSUER_LABEL_KEYS[issuer])}
                      </option>
                    ))}
                  </select>
                  <select
                    className="form-input rv-toolbar-select"
                    value={sourceFilter}
                    onChange={(e) => setSourceFilter(e.target.value)}
                    aria-label={t('certificates.filterSource')}
                    title={t('certificates.filterSourceTip')}
                  >
                    <option value="">{t('certificates.filterAnySource')}</option>
                    {CERTIFICATE_SOURCES.map((source) => (
                      <option key={source} value={source}>
                        {t(SOURCE_LABEL_KEYS[source])}
                      </option>
                    ))}
                  </select>
                </>
              }
              columns={columns}
              rowKey={(r) => r.name}
              onRowClick={(r) => setJsonRow(r)}
              emptyMessage={
                table.search || issuerFilter || sourceFilter ? t('certificates.emptyFiltered') : t('certificates.empty')
              }
              emptyHint={table.search || issuerFilter || sourceFilter ? t('certificates.emptyFilteredHint') : t('certificates.emptyHint')}
            />
          </section>
        </>
      )}

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.name}
        title={t('certificates.viewTitle')}
      />

      <ConfirmModal
        open={!!renewRow}
        onCancel={() => setRenewRow(null)}
        onConfirm={confirmRenew}
        variant="warning"
        title={t('certificates.renewTitle')}
        message={t('certificates.renewMessage', { name: renewRow?.name ?? '' })}
        confirmLabel={t('certificates.renew')}
        busy={renewing}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('certificates.deleteTitle')}
        message={t('certificates.deleteMessage', { name: deleteRow?.name ?? '' })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}

// The store's state: counters, selections, on-demand TLS, the internal CA, pending names, and the last error.
function TlsStatusSummary({ status, t, fmt }) {
  const n = (v) => fmt.number(Number(v) || 0);
  const onDemand = status.onDemand || {};
  const ca = status.internalCa || {};
  const pending = Array.isArray(status.pendingHostNames) ? status.pendingHostNames : [];
  const permitted = Array.isArray(ca.permittedNames) ? ca.permittedNames : [];

  const selections = [
    ['exactSelections', status.exactSelections],
    ['wildcardSelections', status.wildcardSelections],
    ['onDemandSelections', status.onDemandSelections],
    ['defaultSelections', status.defaultSelections],
  ];
  const onDemandStats = [
    ['issued', onDemand.issued],
    ['refused', onDemand.refused],
    ['failed', onDemand.failed],
    ['timedOut', onDemand.timedOut],
    ['rateLimited', onDemand.rateLimited],
    ['limitReached', onDemand.limitReached],
    ['negativeCacheHits', onDemand.negativeCacheHits],
    ['negativeCacheEntries', onDemand.negativeCacheEntries],
    ['inFlight', onDemand.inFlight],
  ];

  return (
    <div className="cert-status">
      {!status.active && (
        <p className="cert-warning" role="note" title={t('certificates.inactiveTip')}>
          {t('certificates.inactive')}
        </p>
      )}
      <div className="cert-kpis">
        <div className="cert-kpi" title={t('certificates.kpiCertificatesTip')}>
          <Metric label={t('certificates.kpiCertificates')} value={n(status.certificates)} tone="info" />
        </div>
        <div className="cert-kpi" title={t('certificates.kpiConfiguredTip')}>
          <Metric label={t('certificates.kpiConfigured')} value={n(status.configuredHostNames)} />
        </div>
        <div className="cert-kpi" title={t('certificates.kpiPendingTip')}>
          <Metric label={t('certificates.kpiPending')} value={n(pending.length)} tone={pending.length > 0 ? 'warning' : 'neutral'} />
        </div>
        <div className="cert-kpi" title={t('certificates.kpiListenersTip')}>
          <Metric label={t('certificates.kpiListeners')} value={n(status.listeners)} />
        </div>
      </div>

      <div className="cert-panels">
        <section className="cert-panel" aria-labelledby="cert-selections-title">
          <h3 id="cert-selections-title" className="cert-panel__title" title={t('certificates.selectionsTip')}>
            {t('certificates.selections')}
          </h3>
          <dl className="cert-dl">
            {selections.map(([key, value]) => (
              <div key={key} className="cert-dl__row" title={t(`certificates.stats.${key}Tip`)}>
                <dt>{t(`certificates.stats.${key}`)}</dt>
                <dd>{n(value)}</dd>
              </div>
            ))}
            <div className="cert-dl__row" title={t('certificates.stats.lastCheckTip')}>
              <dt>{t('certificates.stats.lastCheck')}</dt>
              <dd>{status.lastCheckUtc ? fmt.dateTime(status.lastCheckUtc) : t('certificates.never')}</dd>
            </div>
          </dl>
        </section>

        <section className="cert-panel" aria-labelledby="cert-ondemand-title">
          <h3 id="cert-ondemand-title" className="cert-panel__title" title={t('certificates.onDemandTip')}>
            {t('certificates.onDemand')}{' '}
            <Badge tone={onDemand.enabled ? 'success' : 'neutral'} title={t(onDemand.enabled ? 'certificates.enabledTip' : 'certificates.disabledTip')}>
              {onDemand.enabled ? t('certificates.enabled') : t('certificates.disabled')}
            </Badge>
          </h3>
          {onDemand.enabled && !onDemand.hasGate && (
            <p className="cert-warning" role="note" title={t('certificates.noGateTip')}>
              {t('certificates.noGate')}
            </p>
          )}
          <dl className="cert-dl">
            {onDemandStats.map(([key, value]) => (
              <div key={key} className="cert-dl__row" title={t(`certificates.stats.${key}Tip`)}>
                <dt>{t(`certificates.stats.${key}`)}</dt>
                <dd>{n(value)}</dd>
              </div>
            ))}
          </dl>
        </section>

        <section className="cert-panel" aria-labelledby="cert-ca-title">
          <h3 id="cert-ca-title" className="cert-panel__title" title={t('certificates.internalCaTip')}>
            {t('certificates.internalCa')}{' '}
            <Badge tone={ca.enabled ? 'success' : 'neutral'} title={t(ca.enabled ? 'certificates.enabledTip' : 'certificates.disabledTip')}>
              {ca.enabled ? t('certificates.enabled') : t('certificates.disabled')}
            </Badge>
          </h3>
          {ca.enabled ? (
            <dl className="cert-dl">
              <div className="cert-dl__row" title={t('certificates.stats.rootSubjectTip')}>
                <dt>{t('certificates.stats.rootSubject')}</dt>
                <dd className="cert-dl__wrap">{ca.rootSubject || '—'}</dd>
              </div>
              <div className="cert-dl__row" title={t('certificates.stats.rootSha256Tip')}>
                <dt>{t('certificates.stats.rootSha256')}</dt>
                <dd className="cert-dl__wrap cert-mono">
                  {ca.rootSha256 || '—'}
                  {ca.rootSha256 && <CopyButton value={ca.rootSha256} size={14} title={t('certificates.copySha256Tip')} />}
                </dd>
              </div>
              <div className="cert-dl__row" title={t('certificates.stats.rootNotAfterTip')}>
                <dt>{t('certificates.stats.rootNotAfter')}</dt>
                <dd>{ca.rootNotAfterUtc ? fmt.dateTime(ca.rootNotAfterUtc) : '—'}</dd>
              </div>
              <div className="cert-dl__row" title={t('certificates.stats.intermediateSubjectTip')}>
                <dt>{t('certificates.stats.intermediateSubject')}</dt>
                <dd className="cert-dl__wrap">{ca.intermediateSubject || '—'}</dd>
              </div>
              <div className="cert-dl__row" title={t('certificates.stats.intermediateValidityTip')}>
                <dt>{t('certificates.stats.intermediateValidity')}</dt>
                <dd>
                  {ca.intermediateNotBeforeUtc && ca.intermediateNotAfterUtc
                    ? t('certificates.validityRange', {
                        start: fmt.date(ca.intermediateNotBeforeUtc),
                        end: fmt.date(ca.intermediateNotAfterUtc),
                      })
                    : '—'}
                </dd>
              </div>
              <div className="cert-dl__row" title={t('certificates.stats.permittedNamesTip')}>
                <dt>{t('certificates.stats.permittedNames')}</dt>
                <dd className="cert-dl__wrap">{permitted.length > 0 ? fmt.list(permitted) : t('certificates.anyName')}</dd>
              </div>
            </dl>
          ) : (
            <p className="rv-muted">{t('certificates.internalCaOff')}</p>
          )}
        </section>
      </div>

      {pending.length > 0 && (
        <p className="cert-warning" title={t('certificates.pendingTip')}>
          {pending.length > PENDING_SHOWN
            ? t('certificates.pendingMore', {
                list: fmt.list(pending.slice(0, PENDING_SHOWN)),
                more: fmt.number(pending.length - PENDING_SHOWN),
              })
            : t('certificates.pending', { list: fmt.list(pending) })}
        </p>
      )}
      {status.lastError && (
        <p className="cert-warning" role="alert" title={t('certificates.lastErrorTip')}>
          {t('certificates.lastError', { error: status.lastError })}
        </p>
      )}
    </div>
  );
}

TlsStatusSummary.propTypes = {
  status: PropTypes.object.isRequired,
  t: PropTypes.func.isRequired,
  fmt: PropTypes.object.isRequired,
};
