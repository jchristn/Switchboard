import { useCallback, useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge, ConfirmModal, Icons } from '../ui';
import { useFormatters } from '../../hooks/useFormatters';
import '../policies/policies.css';

// Readiness states the server reports (InstanceStatus.State) and the badge tone for each.
export const INSTANCE_STATES = { Starting: 'info', Ready: 'success', Drained: 'warning', ShuttingDown: 'danger' };

// Window event sent after a drain or undrain from this panel, so the header's health badge reads the state again.
export const INSTANCE_STATE_EVENT = 'instance:stateChanged';

// Readiness of the instance serving this management API (GET /instance), with drain and undrain
// (POST /instance/drain, /instance/undrain) behind the app's confirm dialog. `canDrain` is false for
// read-only callers, who see the state only. A server without the route (404) shows the "not available" note.
export default function InstancePanel({ apiClient, canDrain = false }) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const [status, setStatus] = useState(null);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState(null);
  const [unavailable, setUnavailable] = useState(false);
  const [confirm, setConfirm] = useState(null); // 'drain' | 'undrain'
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState(null);

  const supported = typeof apiClient?.getInstanceStatus === 'function';

  const load = useCallback(async () => {
    if (!supported) {
      setUnavailable(true);
      return;
    }
    setLoading(true);
    setLoadError(null);
    try {
      setStatus(await apiClient.getInstanceStatus());
      setUnavailable(false);
    } catch (err) {
      if (err?.status === 404) setUnavailable(true);
      else setLoadError(err?.message || t('settings.instance.loadError'));
    } finally {
      setLoading(false);
    }
  }, [apiClient, supported, t]);

  useEffect(() => {
    load();
  }, [load]);

  const run = async () => {
    const drain = confirm === 'drain';
    setBusy(true);
    setActionError(null);
    try {
      const next = drain ? await apiClient.drainInstance() : await apiClient.undrainInstance();
      if (next && typeof next === 'object' && next.state) setStatus(next);
      else await load();
      // The header's health badge shows Draining while this instance is drained; tell it to look again now.
      window.dispatchEvent(new CustomEvent(INSTANCE_STATE_EVENT));
      setConfirm(null);
    } catch (err) {
      setActionError(`${t('settings.instance.actionError')}: ${err?.message || ''}`.trim());
      setConfirm(null);
      await load();
    } finally {
      setBusy(false);
    }
  };

  if (unavailable) {
    return (
      <p className="pol-muted" title={t('settings.instance.unavailableTip')}>
        {t('settings.instance.unavailable')}
      </p>
    );
  }

  const state = status?.state;
  const known = Object.prototype.hasOwnProperty.call(INSTANCE_STATES, state);
  const drained = Boolean(status?.drained);
  const shuttingDown = state === 'ShuttingDown';
  const ready = Boolean(status?.ready);
  const actionDisabled = !canDrain || busy || !status || shuttingDown;
  const disabledTip = !canDrain
    ? t('settings.instance.readOnlyTip')
    : shuttingDown
      ? t('settings.instance.shuttingDownTip')
      : null;

  return (
    <div className="pol-acme">
      <div className="pol-cache__header">
        <p className="pol-help">{t('settings.instance.help')}</p>
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          onClick={load}
          disabled={loading}
          title={t('settings.instance.refreshTip')}
        >
          <Icons.Refresh size={14} />
          {t('common.refresh')}
        </button>
      </div>
      {loadError && (
        <p className="pol-warning" role="alert">
          {loadError}
        </p>
      )}
      {status && (
        <dl className="pol-cache__stats pol-acme__stats">
          <div className="pol-cache__stat" title={t('settings.instance.stateTip')}>
            <dt>{t('settings.instance.state')}</dt>
            <dd className="pol-acme__value">
              {known ? (
                <Badge tone={INSTANCE_STATES[state]} title={t(`settings.instance.state${state}Tip`)}>
                  {t(`settings.instance.state${state}`)}
                </Badge>
              ) : (
                <Badge tone="neutral" title={t('settings.instance.stateUnknownTip')}>
                  {String(state ?? '')}
                </Badge>
              )}
            </dd>
          </div>
          <div className="pol-cache__stat" title={t('settings.instance.readinessTip')}>
            <dt>{t('settings.instance.readiness')}</dt>
            <dd className="pol-acme__value">
              {ready ? t('settings.instance.readinessOk') : t('settings.instance.readinessNotOk')}
            </dd>
          </div>
          <div
            className="pol-cache__stat"
            title={status.changedUtc ? t('settings.instance.changedTip', { when: fmt.dateTime(status.changedUtc) }) : undefined}
          >
            <dt>{t('settings.instance.changed')}</dt>
            <dd className="pol-acme__value">{status.changedUtc ? fmt.relative(status.changedUtc) : t('common.none')}</dd>
          </div>
        </dl>
      )}
      {status && (
        <div>
          {drained ? (
            <button
              type="button"
              className="btn btn-primary btn-sm"
              disabled={actionDisabled}
              onClick={() => setConfirm('undrain')}
              title={disabledTip || t('settings.instance.undrainTip')}
            >
              <Icons.Power size={14} />
              {t('settings.instance.undrain')}
            </button>
          ) : (
            <button
              type="button"
              className="btn btn-danger btn-sm"
              disabled={actionDisabled}
              onClick={() => setConfirm('drain')}
              title={disabledTip || t('settings.instance.drainTip')}
            >
              <Icons.Power size={14} />
              {t('settings.instance.drain')}
            </button>
          )}
        </div>
      )}
      {status && !canDrain && <p className="pol-muted">{t('settings.instance.readOnlyTip')}</p>}
      {actionError && (
        <p className="pol-warning" role="alert">
          {actionError}
        </p>
      )}

      <ConfirmModal
        open={confirm != null}
        onCancel={() => setConfirm(null)}
        onConfirm={run}
        busy={busy}
        variant={confirm === 'drain' ? 'danger' : 'warning'}
        title={confirm === 'drain' ? t('settings.instance.drainConfirmTitle') : t('settings.instance.undrainConfirmTitle')}
        message={confirm === 'drain' ? t('settings.instance.drainConfirmBody') : t('settings.instance.undrainConfirmBody')}
        confirmLabel={confirm === 'drain' ? t('settings.instance.drain') : t('settings.instance.undrain')}
      />
    </div>
  );
}

InstancePanel.propTypes = {
  apiClient: PropTypes.shape({
    getInstanceStatus: PropTypes.func,
    drainInstance: PropTypes.func,
    undrainInstance: PropTypes.func,
  }).isRequired,
  canDrain: PropTypes.bool,
};
