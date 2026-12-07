import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import './Badge.css';

const TONES = ['neutral', 'success', 'warning', 'danger', 'info', 'accent'];

// Pill label. Background is the tone color at low opacity, text is the tone color.
// Always renders text so color is never the only signal.
export default function Badge({ tone = 'neutral', children, className = '', ...props }) {
  const safeTone = TONES.includes(tone) ? tone : 'neutral';
  return (
    <span className={`sb-badge sb-badge--${safeTone} ${className}`.trim()} {...props}>
      {children}
    </span>
  );
}

Badge.propTypes = {
  tone: PropTypes.oneOf(TONES),
  children: PropTypes.node,
  className: PropTypes.string,
};

// Maps a status to a tone. Numeric HTTP status codes color by class (2xx/3xx ok, 4xx warn, 5xx danger);
// free-form status strings map by keyword.
function statusToTone(status) {
  const num = typeof status === 'number' ? status : /^\d{3}$/.test(String(status)) ? Number(status) : NaN;
  if (!Number.isNaN(num)) {
    if (num >= 500) return 'danger';
    if (num >= 400) return 'warning';
    if (num >= 200 && num < 400) return 'success';
    return 'neutral';
  }
  const s = String(status || '').toLowerCase();
  if (['healthy', 'active', 'success', 'ok', 'up', 'enabled', 'online', 'ready', 'valid'].includes(s)) {
    return 'success';
  }
  if (['pending', 'warning', 'degraded', 'checking', 'partial', 'restarting'].includes(s)) {
    return 'warning';
  }
  if (['unhealthy', 'inactive', 'failure', 'failed', 'error', 'down', 'disabled', 'offline', 'invalid'].includes(s)) {
    return 'danger';
  }
  if (['info', 'new', 'draft'].includes(s)) {
    return 'info';
  }
  return 'neutral';
}

export function StatusBadge({ status, label, title, ...props }) {
  const { t } = useTranslation();
  const tone = statusToTone(status);
  const tip = title !== undefined ? title : statusTip(t, status, tone);
  return (
    <Badge tone={tone} title={tip} {...props}>
      {label != null ? label : status}
    </Badge>
  );
}

StatusBadge.propTypes = {
  status: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  label: PropTypes.node,
  title: PropTypes.string,
};

// Default StatusBadge tooltip: HTTP codes are explained by class, other statuses by the color meaning.
function statusTip(t, status, tone) {
  const num = typeof status === 'number' ? status : /^\d{3}$/.test(String(status)) ? Number(status) : NaN;
  if (!Number.isNaN(num)) {
    if (num >= 500) return t('badge.http5xxTip', { status: num });
    if (num >= 400) return t('badge.http4xxTip', { status: num });
    if (num >= 300) return t('badge.http3xxTip', { status: num });
    if (num >= 200) return t('badge.http2xxTip', { status: num });
    return t('badge.httpOtherTip', { status: num });
  }
  return t(`badge.tone${tone.charAt(0).toUpperCase()}${tone.slice(1)}Tip`, { status: String(status ?? '') });
}

const KNOWN_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];

// HTTP method pill. Each method gets its own muted hue (sb-badge--method-<m>) and a tooltip that says
// what the method does, unless the caller passes its own title.
export function MethodBadge({ method, title, ...props }) {
  const { t } = useTranslation();
  const m = String(method || '').toUpperCase();
  const known = KNOWN_METHODS.includes(m);
  const tip =
    title !== undefined
      ? title
      : known
        ? t(`badge.method${m.charAt(0)}${m.slice(1).toLowerCase()}Tip`)
        : m
          ? t('badge.methodOtherTip', { method: m })
          : t('badge.methodNoneTip');
  return (
    <span
      className={`sb-badge sb-badge--method ${known ? `sb-badge--method-${m.toLowerCase()}` : 'sb-badge--neutral'} ${props.className || ''}`.trim()}
      title={tip}
      {...omit(props, 'className')}
    >
      {m || '—'}
    </span>
  );
}

function omit(obj, key) {
  const rest = { ...obj };
  delete rest[key];
  return rest;
}

MethodBadge.propTypes = {
  method: PropTypes.string,
  title: PropTypes.string,
  className: PropTypes.string,
};

export function HealthBadge({ healthy, healthyLabel, unhealthyLabel, title, ...props }) {
  const { t } = useTranslation();
  const tip = title !== undefined ? title : healthy ? t('badge.healthyTip') : t('badge.unhealthyTip');
  const tone = healthy ? 'success' : 'danger';
  const text = healthy
    ? healthyLabel || t('status.healthy')
    : unhealthyLabel || t('status.unhealthy');
  return (
    <Badge tone={tone} title={tip} {...props}>
      <span className="sb-badge__dot" aria-hidden="true" />
      {text}
    </Badge>
  );
}

HealthBadge.propTypes = {
  healthy: PropTypes.bool,
  healthyLabel: PropTypes.string,
  unhealthyLabel: PropTypes.string,
  title: PropTypes.string,
};
