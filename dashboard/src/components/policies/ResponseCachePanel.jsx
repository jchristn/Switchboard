import { useCallback, useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { ConfirmModal, Icons } from '../ui';
import { formatBytes, formatNumber, formatPercent } from '../../i18n/formatters';
import { SelectField, TextField, FieldHint } from './PolicyControls';
import './policies.css';

const PURGE_SCOPES = ['all', 'path', 'prefix'];

// Response cache statistics (GET /cache) and purging (POST /cache/purge). `apiClient` is the management
// client; `canPurge` is false for read-only callers, who see the statistics only. A client without the cache
// methods, or a server without the routes (404), shows the "not available" note.
export default function ResponseCachePanel({ apiClient, canPurge = false }) {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const [stats, setStats] = useState(null);
  const [loadError, setLoadError] = useState(null);
  const [unavailable, setUnavailable] = useState(false);
  const [loading, setLoading] = useState(false);

  const [endpoint, setEndpoint] = useState('');
  const [scope, setScope] = useState('all');
  const [value, setValue] = useState('');
  const [confirming, setConfirming] = useState(false);
  const [purging, setPurging] = useState(false);
  const [result, setResult] = useState(null);
  const [purgeError, setPurgeError] = useState(null);

  const supported =
    typeof apiClient?.getCacheStats === 'function' && typeof apiClient?.purgeCache === 'function';

  const load = useCallback(async () => {
    if (!supported) {
      setUnavailable(true);
      return;
    }
    setLoading(true);
    setLoadError(null);
    try {
      setStats(await apiClient.getCacheStats());
      setUnavailable(false);
    } catch (err) {
      if (err?.status === 404) setUnavailable(true);
      else setLoadError(err?.message || t('policies.cachePanel.loadError'));
    } finally {
      setLoading(false);
    }
  }, [apiClient, supported, t]);

  useEffect(() => {
    load();
  }, [load]);

  const needsValue = scope !== 'all';
  const trimmed = value.trim();
  const canSubmit = canPurge && !purging && (!needsValue || trimmed !== '');

  const doPurge = async () => {
    setPurging(true);
    setPurgeError(null);
    setResult(null);
    const body = {};
    if (endpoint) body.endpointIdentifier = endpoint;
    if (scope === 'path') body.path = trimmed;
    if (scope === 'prefix') body.prefix = trimmed;
    try {
      const res = await apiClient.purgeCache(body);
      setResult(Number(res?.deletedKeys) || 0);
      await load();
    } catch (err) {
      setPurgeError(err?.message || t('policies.cachePanel.purgeError'));
    } finally {
      setPurging(false);
      setConfirming(false);
    }
  };

  if (unavailable) {
    return <p className="pol-muted">{t('policies.cachePanel.unavailable')}</p>;
  }

  const total = stats
    ? (stats.hits || 0) + (stats.misses || 0) + (stats.revalidations || 0) + (stats.stale || 0) + (stats.bypasses || 0)
    : 0;
  const served = stats ? (stats.hits || 0) + (stats.revalidations || 0) + (stats.stale || 0) : 0;
  const endpoints = Array.isArray(stats?.endpoints) ? stats.endpoints : [];

  const rows = stats
    ? [
        [
          'store',
          stats.store === 'pepperx'
            ? t('policies.settings.cacheStorePepperX')
            : stats.store === 'redis'
              ? t('policies.settings.cacheStoreRedis')
              : t('policies.settings.cacheStoreMemory'),
        ],
        [
          'entries',
          stats.entries == null
            ? t('policies.cachePanel.notReported')
            : formatNumber(stats.entries, locale),
        ],
        [
          'bytes',
          stats.bytes == null
            ? t('policies.cachePanel.notReported')
            : formatBytes(stats.bytes, locale),
        ],
        ['hitRatio', total > 0 ? formatPercent((served / total) * 100, locale) : '—'],
        ['hits', formatNumber(stats.hits || 0, locale)],
        ['misses', formatNumber(stats.misses || 0, locale)],
        ['revalidations', formatNumber(stats.revalidations || 0, locale)],
        ['stale', formatNumber(stats.stale || 0, locale)],
        ['bypasses', formatNumber(stats.bypasses || 0, locale)],
        ['stores', formatNumber(stats.stores || 0, locale)],
      ]
    : [];

  const scopeDescription =
    scope === 'all'
      ? endpoint
        ? t('policies.cachePanel.confirmEndpoint', { endpoint })
        : t('policies.cachePanel.confirmAll')
      : t(
          scope === 'path'
            ? 'policies.cachePanel.confirmPath'
            : 'policies.cachePanel.confirmPrefix',
          {
            value: trimmed,
            endpoint: endpoint || t('policies.cachePanel.allEndpoints'),
          }
        );

  return (
    <div className="pol-cache">
      <div className="pol-cache__header">
        <p className="pol-help">{t('policies.cachePanel.help')}</p>
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          onClick={load}
          disabled={loading}
          title={t('policies.cachePanel.refreshTip')}
        >
          <Icons.Refresh size={14} />
          {t('policies.cachePanel.refresh')}
        </button>
      </div>
      {loadError && (
        <p className="pol-warning" role="alert">
          {loadError}
        </p>
      )}
      {stats && (
        <dl className="pol-cache__stats">
          {rows.map(([key, display]) => (
            <div
              key={key}
              className="pol-cache__stat"
              title={t(`policies.cachePanel.stats.${key}Tip`)}
            >
              <dt>{t(`policies.cachePanel.stats.${key}`)}</dt>
              <dd>{display}</dd>
            </div>
          ))}
        </dl>
      )}
      {stats && (
        <p className="pol-muted" title={t('policies.cachePanel.endpointsTip')}>
          {endpoints.length > 0
            ? t('policies.cachePanel.endpoints', { list: endpoints.join(', ') })
            : t('policies.cachePanel.noEndpoints')}
        </p>
      )}

      <fieldset className="pol-fieldset">
        <legend className="pol-subhead" title={t('policies.cachePanel.purgeTip')}>
          {t('policies.cachePanel.purge')}
        </legend>
        <div className="pol-grid">
          <SelectField
            label={t('policies.cachePanel.endpoint')}
            tip={t('policies.cachePanel.endpointTip')}
            value={endpoint}
            readOnly={!canPurge}
            options={[
              {
                value: '',
                label: t('policies.cachePanel.allEndpoints'),
                tip: t('policies.cachePanel.allEndpointsTip'),
              },
              ...endpoints.map((e) => ({ value: e, label: e, tip: e })),
            ]}
            onChange={setEndpoint}
          />
          <SelectField
            label={t('policies.cachePanel.scope')}
            tip={t('policies.cachePanel.scopeTip')}
            value={scope}
            readOnly={!canPurge}
            options={PURGE_SCOPES.map((s) => ({
              value: s,
              label: t(`policies.cachePanel.scopes.${s}`),
              tip: t(`policies.cachePanel.scopeTips.${s}`),
            }))}
            onChange={setScope}
          />
          {needsValue && (
            <TextField
              label={t(
                scope === 'path' ? 'policies.cachePanel.path' : 'policies.cachePanel.prefix'
              )}
              tip={t(
                scope === 'path' ? 'policies.cachePanel.pathTip' : 'policies.cachePanel.prefixTip'
              )}
              hint={t(
                scope === 'path' ? 'policies.cachePanel.pathHint' : 'policies.cachePanel.prefixHint'
              )}
              value={value}
              mono
              placeholder={scope === 'path' ? '/api/items?page=2' : '/api/items/'}
              readOnly={!canPurge}
              onChange={setValue}
            />
          )}
        </div>
        {!canPurge && <FieldHint>{t('policies.cachePanel.readOnly')}</FieldHint>}
        <div>
          <button
            type="button"
            className="btn btn-danger btn-sm"
            disabled={!canSubmit}
            onClick={() => setConfirming(true)}
            title={t('policies.cachePanel.purgeButtonTip')}
          >
            <Icons.Trash size={14} />
            {t('policies.cachePanel.purgeButton')}
          </button>
        </div>
        {result != null && (
          <p className="pol-muted" role="status">
            {t('policies.cachePanel.purged', { count: result })}
          </p>
        )}
        {purgeError && (
          <p className="pol-warning" role="alert">
            {purgeError}
          </p>
        )}
      </fieldset>

      <ConfirmModal
        open={confirming}
        onCancel={() => setConfirming(false)}
        onConfirm={doPurge}
        busy={purging}
        title={t('policies.cachePanel.confirmTitle')}
        message={scopeDescription}
        variant="danger"
        confirmLabel={t('policies.cachePanel.purgeButton')}
      />
    </div>
  );
}

ResponseCachePanel.propTypes = {
  apiClient: PropTypes.shape({
    getCacheStats: PropTypes.func,
    purgeCache: PropTypes.func,
  }).isRequired,
  canPurge: PropTypes.bool,
};
