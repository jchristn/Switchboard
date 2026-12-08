import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import Modal from './Modal';
import Badge, { HealthBadge } from './Badge';
import { cappedListTotal } from '../../utils/enumeration';
import './HealthHistogram.css';

// Format a duration in milliseconds as a compact "Nh Nm" / "Nm" string.
export function formatDuration(ms) {
  const hours = Math.floor(ms / 3600000);
  const minutes = Math.floor((ms % 3600000) / 60000);
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${minutes}m`;
}

const BAR_GAP = 2;

// A compact bar histogram of recent health checks. One bar per check attempt — green for success,
// red for failure — rendered as a fixed-size FIFO window of `slots` cells: oldest on the left, newest
// on the right. The window always renders exactly `slots` cells so every origin shows the same number
// of bars; when there are fewer samples than slots, the oldest cells render empty. Bars flex to fill
// the container (or the optional `width`).
export function HealthHistogram({ history, slots = 10, width, height = 24 }) {
  const { t } = useTranslation();

  const sorted = history ? [...history].sort((a, b) => new Date(a.timestampUtc) - new Date(b.timestampUtc)) : [];
  const recent = sorted.slice(-slots);
  const emptyCount = Math.max(0, slots - recent.length);

  const cells = [];
  for (let i = 0; i < emptyCount; i += 1) cells.push(null);
  for (let i = 0; i < recent.length; i += 1) cells.push(recent[i]);

  const style = { height: `${height}px`, gap: `${BAR_GAP}px` };
  if (width) style.width = `${width}px`;

  const okCount = recent.filter((r) => r.success).length;
  const failCount = recent.length - okCount;
  const summary = t('health.histogramTip', {
    slots,
    count: recent.length,
    ok: okCount,
    fail: failCount,
  });

  return (
    <div className="sb-hh" style={style} role="img" aria-label={summary} title={summary}>
      {cells.map((r, i) => {
        const tone = r == null ? 'empty' : r.success ? 'ok' : 'fail';
        // Position counted from the newest check (1 = most recent).
        const age = cells.length - i;
        const title =
          r == null
            ? t('health.slotEmptyTip', { position: age, slots })
            : t(r.success ? 'health.slotOkTip' : 'health.slotFailTip', {
                time: fmtTime(r.timestampUtc) || '—',
                position: age,
              });
        return <span key={i} className={`sb-hh-bar sb-hh-bar--${tone}`} title={title} data-testid="hh-slot" />;
      })}
    </div>
  );
}

HealthHistogram.propTypes = {
  history: PropTypes.arrayOf(
    PropTypes.shape({ timestampUtc: PropTypes.string, success: PropTypes.bool })
  ),
  slots: PropTypes.number,
  width: PropTypes.number,
  height: PropTypes.number,
};

function fmtTime(value) {
  if (!value) return null;
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? null : d.toLocaleString();
}

// Detail modal: stat-card row, optional last-error box, wide histogram, the DNS instances of an expanded origin
// (each with its health, HealthFrom partner, and drain state), and a timestamp grid.
export function HealthDetailModal({ open, onClose, health }) {
  const { t } = useTranslation();
  if (!open || !health) return null;

  const uptimePct = health.uptimePercentage != null ? `${health.uptimePercentage.toFixed(2)}%` : t('health.notAvailable');
  const history = health.history || [];
  // The server lists at most 100 instances; instanceCount is the full count.
  const instanceTotal = cappedListTotal(health.instances, health.instanceCount);
  // An origin expanded from DNS runs no check itself: the server summarizes its instances and sends no
  // consecutive counters, so show the healthy instance count instead.
  const expanded = Array.isArray(health.instances);
  const healthyInstances = health.healthyInstanceCount ?? (health.instances || []).filter((i) => i.isHealthy && !i.draining).length;
  let spanStr = t('health.noData');
  if (history.length > 0) {
    const oldest = [...history].sort((a, b) => new Date(a.timestampUtc) - new Date(b.timestampUtc))[0];
    const spanMs = new Date() - new Date(oldest.timestampUtc);
    if (spanMs > 0) spanStr = formatDuration(spanMs);
  }

  const timestamps = [
    { label: t('health.firstCheck'), tip: t('health.firstCheckTip'), value: fmtTime(health.firstCheckUtc) },
    { label: t('health.lastCheck'), tip: t('health.lastCheckTip'), value: fmtTime(health.lastCheckUtc) },
    { label: t('health.lastHealthy'), tip: t('health.lastHealthyTip'), value: fmtTime(health.lastHealthyUtc) },
    { label: t('health.lastUnhealthy'), tip: t('health.lastUnhealthyTip'), value: fmtTime(health.lastUnhealthyUtc) },
  ];

  return (
    <Modal open={open} onClose={onClose} size="large" title={t('health.titleFor', { name: health.name || health.identifier })}>
      <div className="sb-health-modal">
        {health.healthFrom && (
          <div className="sb-health-section__label" title={t('origins.healthFromCellTip', { id: health.healthFrom })}>
            {t('origins.healthFromNote', { id: health.healthFrom })}
          </div>
        )}
        <div className="sb-health-stats">
          <div className="sb-health-stat" title={t('health.statusTip')}>
            <div className="sb-health-stat__label">{t('health.status')}</div>
            <div className="sb-health-stat__value">
              <HealthBadge healthy={!!health.isHealthy} />
            </div>
          </div>
          <div className="sb-health-stat" title={t('health.uptimeTip')}>
            <div className="sb-health-stat__label">{t('health.uptime')}</div>
            <div className="sb-health-stat__value">{uptimePct}</div>
          </div>
          <div className="sb-health-stat" title={t('health.historySpanTip')}>
            <div className="sb-health-stat__label">{t('health.historySpan')}</div>
            <div className="sb-health-stat__value">{spanStr}</div>
          </div>
          {expanded ? (
            <div className="sb-health-stat" title={t('health.healthyInstancesTip')} data-testid="health-healthy-instances">
              <div className="sb-health-stat__label">{t('health.healthyInstances')}</div>
              <div className="sb-health-stat__value sb-health-stat__value--ok">
                {t('health.healthyInstancesValue', { healthy: healthyInstances, total: instanceTotal })}
              </div>
            </div>
          ) : (
            <>
              <div className="sb-health-stat" title={t('health.consecutiveOkTip')}>
                <div className="sb-health-stat__label">{t('health.consecutiveOk')}</div>
                <div className="sb-health-stat__value sb-health-stat__value--ok">{health.consecutiveSuccesses ?? 0}</div>
              </div>
              <div className="sb-health-stat" title={t('health.consecutiveFailTip')}>
                <div className="sb-health-stat__label">{t('health.consecutiveFail')}</div>
                <div className="sb-health-stat__value sb-health-stat__value--fail">{health.consecutiveFailures ?? 0}</div>
              </div>
            </>
          )}
        </div>

        {expanded && (
          <div className="sb-health-section__label" data-testid="health-expanded-summary" title={t('health.instancesTip')}>
            {t('health.expandedSummary')}
          </div>
        )}

        {health.lastError && (
          <div className="sb-health-error" title={t('health.lastErrorTip')}>
            <div className="sb-health-error__label">{t('health.lastError')}</div>
            <div className="sb-health-error__message">{health.lastError}</div>
          </div>
        )}

        <div className="sb-health-section">
          <div className="sb-health-section__label" title={t('health.healthHistorySectionTip')}>
            {t('health.healthHistory')}
          </div>
          <div className="sb-health-histogram-box">
            <HealthHistogram history={history} slots={40} height={36} />
          </div>
        </div>

        {expanded && (
          <div className="sb-health-section">
            <div className="sb-health-section__label" title={t('health.instancesTip')}>
              {t('health.instances', { count: instanceTotal })}
            </div>
            {health.instances.length === 0 ? (
              <div className="sb-health-instances__empty" title={t('health.instancesTip')}>
                {t('health.instancesEmpty')}
              </div>
            ) : (
              <ul className="sb-health-instances">
                {health.instances.map((i) => (
                  <li key={i.identifier} className="sb-health-instance" data-testid="health-instance">
                    <HealthBadge healthy={!!i.isHealthy} />
                    <span className="sb-health-instance__id" title={i.identifier}>
                      {i.identifier}
                    </span>
                    {i.healthFrom && (
                      <span className="sb-health-instance__note" title={t('origins.healthFromCellTip', { id: i.healthFrom })}>
                        {t('origins.healthFromNote', { id: i.healthFrom })}
                      </span>
                    )}
                    {i.draining && (
                      <Badge tone="warning" title={t('origins.drainingTip')}>
                        {t('origins.draining')}
                      </Badge>
                    )}
                  </li>
                ))}
                {instanceTotal > health.instances.length && (
                  <li className="sb-health-instances__empty" data-testid="health-instances-more" title={t('health.instancesTip')}>
                    {t('health.instancesMore', { extra: instanceTotal - health.instances.length })}
                  </li>
                )}
              </ul>
            )}
          </div>
        )}

        <div className="sb-health-timestamps">
          {timestamps.map((ts) => (
            <div key={ts.label} className="sb-health-timestamp" title={ts.tip}>
              <span className="sb-health-timestamp__label">{ts.label}</span>
              <span className="sb-health-timestamp__value">{ts.value || t('health.notAvailable')}</span>
            </div>
          ))}
        </div>
      </div>
    </Modal>
  );
}

HealthDetailModal.propTypes = {
  open: PropTypes.bool,
  onClose: PropTypes.func,
  health: PropTypes.object,
};
