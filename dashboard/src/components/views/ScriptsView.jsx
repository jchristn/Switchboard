import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { PageHeader, DataTable, JsonViewerModal, Badge, ErrorBanner, Icons } from '../ui';
import { useFormatters } from '../../hooks/useFormatters';
import './ResourceViews.css';
import './ScriptsView.css';

const STATE_TONES = { Ready: 'success', Failed: 'danger', NotLoaded: 'neutral' };

// Scripts (7.5.0): the Python, JavaScript, and C# scripts of this server and their interpreters (GET /scripts), read-only.
// Scripts come from the server's settings file, never from the management API, because they run on the server.
export default function ScriptsView() {
  const { t } = useTranslation();
  const { apiClient } = useAuth();
  const fmt = useFormatters();
  const [status, setStatus] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [jsonRow, setJsonRow] = useState(null);

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await apiClient.getScripts();
      if (mounted.current) setStatus(data ?? null);
    } catch (err) {
      if (mounted.current) setError(err?.message || t('scripts.loadError'));
    } finally {
      if (mounted.current) setLoading(false);
    }
  }, [apiClient, t]);

  useEffect(() => {
    load();
  }, [load]);

  const languages = Array.isArray(status?.languages) ? status.languages : [];
  const scripts = Array.isArray(status?.scripts) ? status.scripts : [];

  const columns = [
    { key: 'name', label: t('scripts.colName'), tooltip: t('scripts.colNameTip'), sortable: true, mono: true },
    { key: 'language', label: t('scripts.colLanguage'), tooltip: t('scripts.colLanguageTip'), sortable: true },
    { key: 'file', label: t('scripts.colFile'), tooltip: t('scripts.colFileTip'), sortable: true, mono: true },
    {
      key: 'runs',
      label: t('scripts.colRuns'),
      tooltip: t('scripts.colRunsTip'),
      render: (r) => (
        <span className="scripts-runs">
          {r.onRequest && (
            <Badge tone="info" title={t('scripts.onRequestTip')}>
              {t('scripts.onRequest')}
            </Badge>
          )}
          {(r.onResponse === 'HeadersOnly' || r.onResponse === 'Buffered') && (
            <Badge tone="accent" title={t(r.onResponse === 'Buffered' ? 'scripts.onResponseBodyTip' : 'scripts.onResponseTip')}>
              {t(r.onResponse === 'Buffered' ? 'scripts.onResponseBody' : 'scripts.onResponse')}
            </Badge>
          )}
        </span>
      ),
    },
    {
      key: 'onFailure',
      label: t('scripts.colOnFailure'),
      tooltip: t('scripts.colOnFailureTip'),
      render: (r) => t(r.onFailure === 'Continue' ? 'scripts.failureContinue' : 'scripts.failureReject'),
    },
    {
      key: 'state',
      label: t('scripts.colState'),
      tooltip: t('scripts.colStateTip'),
      sortable: true,
      render: (r) => (
        <Badge tone={STATE_TONES[r.state] || 'neutral'} title={t(`scripts.stateTips.${STATE_TONES[r.state] ? r.state : 'NotLoaded'}`)}>
          {STATE_TONES[r.state] ? t(`scripts.states.${r.state}`) : r.state || '—'}
        </Badge>
      ),
    },
    {
      key: 'invocations',
      label: t('scripts.colCalls'),
      tooltip: t('scripts.colCallsTip'),
      sortable: true,
      align: 'end',
      render: (r) => fmt.number(Number(r.invocations) || 0),
    },
    {
      key: 'failures',
      label: t('scripts.colFailures'),
      tooltip: t('scripts.colFailuresTip'),
      sortable: true,
      align: 'end',
      render: (r) => fmt.number(Number(r.failures) || 0),
    },
    {
      key: 'lastError',
      label: t('scripts.colLastError'),
      tooltip: t('scripts.colLastErrorTip'),
      render: (r) =>
        r.lastError ? (
          <span className="scripts-error" title={r.lastErrorUtc ? fmt.dateTime(r.lastErrorUtc) : r.lastError}>
            {r.lastError}
          </span>
        ) : (
          '—'
        ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader
        title={<span title={t('nav.scriptsTip')}>{t('scripts.title')}</span>}
        subtitle={t('scripts.subtitle')}
        actions={
          <button type="button" className="btn btn-secondary" onClick={load} disabled={loading} title={t('scripts.refreshTip')}>
            <Icons.Refresh size={16} />
            <span>{t('common.refresh')}</span>
          </button>
        }
      />
      {error && <ErrorBanner message={error} onRetry={load} />}
      {languages.length > 0 && (
        <section className="scripts-languages" aria-label={t('scripts.interpreters')}>
          {languages.map((l) => (
            <div key={l.language} className="scripts-language" title={t('scripts.interpreterTip')} data-testid={`script-language-${l.language}`}>
              <h2 className="scripts-language__name">{[l.language, l.version].filter(Boolean).join(' ')}</h2>
              {l.error ? <p className="scripts-error">{l.error}</p> : <p className="rv-muted">{t('scripts.workers', { n: fmt.number(Number(l.workerCount) || 0) })}</p>}
            </div>
          ))}
        </section>
      )}
      <DataTable
        columns={columns}
        rows={scripts}
        rowKey={(r) => r.name}
        loading={loading && !status}
        onRowClick={(r) => setJsonRow(r)}
        emptyMessage={t('scripts.empty')}
        emptyHint={t('scripts.emptyHint')}
      />
      <JsonViewerModal open={!!jsonRow} onClose={() => setJsonRow(null)} data={jsonRow} id={jsonRow?.name} title={t('scripts.viewTitle')} />
    </div>
  );
}
