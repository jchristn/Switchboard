import { useMemo } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import {
  Modal,
  Collapsible,
  CopyButton,
  CopyableId,
  MethodBadge,
  StatusBadge,
  Badge,
} from '../ui';
import { historyRedactionMarks } from '../../utils/policies';
import './RequestDetailsModal.css';

// Whether a captured value shows a redaction: a rule's mark for the target, or the literal the built-in secret
// redaction writes (Authorization, Cookie, and the like), which carries no mark.
function isRedacted(marks, targets, value) {
  if (marks.some((m) => targets.includes(m.target))) return true;
  const text = typeof value === 'string' ? value : value && typeof value === 'object' ? JSON.stringify(value) : '';
  return text.includes('[redacted]');
}

// The badge shown on a value that was redacted before it was stored.
function RedactedBadge({ t }) {
  return (
    <Badge tone="info" title={t('history.redactedTip')}>
      {t('history.redacted')}
    </Badge>
  );
}

RedactedBadge.propTypes = { t: PropTypes.func.isRequired };

// Pretty-prints a value that may be a JSON string, a plain string, or an object.
// Returns { text, isJson } so callers can style JSON differently if desired.
function prettify(value) {
  if (value == null || value === '') return { text: '', isJson: false };
  if (typeof value === 'object') {
    try {
      return { text: JSON.stringify(value, null, 2), isJson: true };
    } catch {
      return { text: String(value), isJson: false };
    }
  }
  const str = String(value);
  const trimmed = str.trim();
  if (
    (trimmed.startsWith('{') && trimmed.endsWith('}')) ||
    (trimmed.startsWith('[') && trimmed.endsWith(']'))
  ) {
    try {
      return { text: JSON.stringify(JSON.parse(str), null, 2), isJson: true };
    } catch {
      /* not valid JSON, fall through */
    }
  }
  return { text: str, isJson: false };
}

// Heuristic: a string with control characters (other than tab/newline/carriage
// return) is very likely binary content that should not be rendered inline.
function looksBinary(value) {
  if (typeof value !== 'string' || value.length === 0) return false;
  const sample = value.slice(0, 2048);
  for (let i = 0; i < sample.length; i += 1) {
    const c = sample.charCodeAt(i);
    if (c === 9 || c === 10 || c === 13) continue;
    if (c < 32) return true;
  }
  return false;
}

// Tooltip for a status code cell: the code plus what its class means for this gateway.
export function statusTip(t, code) {
  const n = Number(code);
  if (!code || Number.isNaN(n)) return t('history.statusNoneTip');
  const cls = Math.floor(n / 100);
  if (cls >= 1 && cls <= 5) return t(`history.status${cls}xxTip`, { code: n });
  return t('history.statusNoneTip');
}

// Tooltip for a timestamp: local time, UTC time, and how long ago, each on its own line.
export function timestampTip(t, fmt, value) {
  if (!value) return undefined;
  const ms = Date.parse(value);
  if (Number.isNaN(ms)) return undefined;
  return t('history.timestampCellTip', {
    local: fmt.dateTime(value, { dateStyle: 'full', timeStyle: 'long' }),
    utc: new Date(ms).toISOString().replace('T', ' ').replace('Z', ''),
    relative: fmt.relative(value),
  });
}

// A single stat tile for the hero row.
function StatTile({ label, value, tone = 'neutral', tip, valueTip }) {
  return (
    <div className={`rd-stat rd-stat--${tone}`} title={tip}>
      <span className="rd-stat__label" title={tip}>{label}</span>
      <span className="rd-stat__value" title={valueTip || tip}>{value}</span>
    </div>
  );
}

StatTile.propTypes = {
  label: PropTypes.node,
  value: PropTypes.node,
  tone: PropTypes.string,
  tip: PropTypes.string,
  valueTip: PropTypes.string,
};

// One header/body block with a copy affordance and optional truncated/binary pill.
function ContentBlock({ title, titleTip, value, declaredSize, copyTip, redacted = false, t }) {
  const binary = looksBinary(typeof value === 'string' ? value : '');
  const { text, isJson } = binary ? { text: '', isJson: false } : prettify(value);
  const truncated =
    typeof value === 'string' &&
    typeof declaredSize === 'number' &&
    declaredSize > 0 &&
    value.length < declaredSize;

  const right = (
    <span className="rd-block__pills">
      {redacted && <RedactedBadge t={t} />}
      {binary && (
        <Badge tone="warning" title={t('history.binaryTip')}>
          {t('history.binary')}
        </Badge>
      )}
      {truncated && (
        <Badge
          tone="info"
          title={t('history.truncatedTip', { captured: value.length, declared: declaredSize })}
        >
          {t('history.truncated')}
        </Badge>
      )}
      {!binary && text ? <CopyButton value={text} title={copyTip} /> : null}
    </span>
  );

  return (
    <Collapsible title={<span title={titleTip}>{title}</span>} right={right} defaultOpen>
      {binary ? (
        <div className="rd-block__empty" title={t('history.binaryTip')}>
          {t('history.binary')}
        </div>
      ) : text ? (
        <pre
          className={`rd-block__pre ${isJson ? 'rd-block__pre--json' : ''}`.trim()}
          title={titleTip}
        >
          {text}
        </pre>
      ) : (
        <div className="rd-block__empty" title={t('history.emptyBodyTip')}>
          {t('history.emptyBody')}
        </div>
      )}
    </Collapsible>
  );
}

ContentBlock.propTypes = {
  title: PropTypes.node,
  titleTip: PropTypes.string,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.object]),
  declaredSize: PropTypes.number,
  copyTip: PropTypes.string,
  redacted: PropTypes.bool,
  t: PropTypes.func.isRequired,
};

export default function RequestDetailsModal({ open, onClose, record, onViewJson }) {
  const { t } = useTranslation();
  const fmt = useFormatters();

  const url = useMemo(() => {
    if (!record) return '';
    return `${record.requestPath || ''}${record.queryString || ''}`;
  }, [record]);

  if (!open || !record) return null;

  // Redaction rules that changed this record (7.4.0); empty for older records and when no rule applied.
  const marks = historyRedactionMarks(record);

  // Tags set by the embedding application's decision hook, sorted by key.
  const tags =
    record.tags && typeof record.tags === 'object' && !Array.isArray(record.tags)
      ? Object.entries(record.tags).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
      : [];

  const statusTone =
    record.statusCode >= 200 && record.statusCode < 400 ? 'success' : 'danger';

  const footer = (
    <>
      <button
        type="button"
        className="sb-btn sb-btn--ghost"
        title={t('history.viewJsonTip')}
        onClick={onViewJson}
      >
        {t('common.viewJson')}
      </button>
      <button type="button" className="sb-btn sb-btn--primary" disabled title={t('history.replayTip')}>
        {t('history.replayInExplorer')}
      </button>
    </>
  );

  return (
    <Modal
      open={open}
      onClose={onClose}
      size="full"
      title={t('history.detailTitle')}
      footer={footer}
    >
      <div className="rd">
        {/* Hero */}
        <div className="rd-hero">
          <div className="rd-hero__line">
            <MethodBadge
              method={record.httpMethod}
              title={t('history.methodCellTip', {
                method: String(record.httpMethod || '').toUpperCase() || '—',
              })}
            />
            <StatusBadge status={record.statusCode} title={statusTip(t, record.statusCode)} />
            <span className="rd-hero__url" title={t('history.urlTip', { url })}>
              {url}
            </span>
            <CopyButton value={url} title={t('history.copyUrlTip')} />
            {marks.some((m) => m.target === 'Path' || m.target === 'QueryParameter') && <RedactedBadge t={t} />}
          </div>
          {record.errorMessage && (
            <div className="rd-hero__error" title={t('history.errorMessageTip')}>
              {record.errorMessage}
            </div>
          )}
        </div>

        {/* Stat tiles */}
        <div className="rd-stats">
          <StatTile
            label={t('history.duration')}
            tip={t('history.durationTip')}
            valueTip={
              record.durationMs != null
                ? t('history.durationCellTip', {
                    duration: fmt.duration(record.durationMs),
                    ms: fmt.number(record.durationMs),
                  })
                : undefined
            }
            value={fmt.duration(record.durationMs)}
          />
          <StatTile
            label={t('history.status')}
            tip={t('history.statusTip')}
            valueTip={statusTip(t, record.statusCode)}
            value={record.statusCode ?? '—'}
            tone={statusTone}
          />
          <StatTile
            label={t('history.requestSize')}
            tip={t('history.requestSizeTip')}
            valueTip={`${fmt.number(record.requestBodySize || 0)} B`}
            value={fmt.bytes(record.requestBodySize || 0)}
          />
          <StatTile
            label={t('history.responseSize')}
            tip={t('history.responseSizeTip')}
            valueTip={`${fmt.number(record.responseBodySize || 0)} B`}
            value={fmt.bytes(record.responseBodySize || 0)}
          />
          <StatTile
            label={t('history.when')}
            tip={t('history.whenTip')}
            valueTip={timestampTip(t, fmt, record.timestampUtc)}
            value={fmt.dateTime(record.timestampUtc)}
          />
        </div>

        {/* Identifiers */}
        <section className="rd-section">
          <h3 className="rd-section__title" title={t('history.identifiersTip')}>
            {t('history.identifiers')}
          </h3>
          <div className="rd-idgrid">
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.requestIdTip')}>{t('history.requestId')}</span>
              <CopyableId value={record.requestId} />
            </div>
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.endpointTip')}>{t('history.endpoint')}</span>
              {record.endpointIdentifier ? (
                <CopyableId value={record.endpointIdentifier} />
              ) : (
                <span className="rd-idgrid__muted" title={t('history.noneValueTip')}>
                  {t('common.none')}
                </span>
              )}
            </div>
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.originTip')}>{t('history.origin')}</span>
              {record.originIdentifier ? (
                <CopyableId value={record.originIdentifier} />
              ) : (
                <span className="rd-idgrid__muted" title={t('history.noneValueTip')}>
                  {t('common.none')}
                </span>
              )}
            </div>
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.listenerTip')}>{t('history.listener')}</span>
              {record.listenerId ? (
                <CopyableId value={record.listenerId} />
              ) : (
                <span className="rd-idgrid__muted" title={t('history.listenerNoneTip')}>
                  {t('common.none')}
                </span>
              )}
            </div>
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.clientIpTip')}>{t('history.clientIp')}</span>
              {record.clientIp ? (
                <CopyableId value={record.clientIp} />
              ) : (
                <span className="rd-idgrid__muted" title={t('history.noneValueTip')}>
                  {t('common.none')}
                </span>
              )}
              {marks.some((m) => m.target === 'ClientIp') && <RedactedBadge t={t} />}
            </div>
            <div className="rd-idgrid__row">
              <span className="rd-idgrid__label" title={t('history.authenticatedTip')}>{t('history.authenticated')}</span>
              <span className="rd-idgrid__muted" title={t('history.authenticatedValueTip')}>
                {record.wasAuthenticated ? t('common.yes') : t('common.no')}
              </span>
            </div>
          </div>
        </section>

        {/* Tags (only when the decision hook set some) */}
        {tags.length > 0 && (
          <section className="rd-section" data-testid="rd-tags">
            <h3 className="rd-section__title" title={t('history.tagsTip')}>
              {t('history.tags')}
            </h3>
            <div className="rd-idgrid">
              {tags.map(([key, value]) => (
                <div key={key} className="rd-idgrid__row">
                  <span className="rd-idgrid__label rd-tag__key" title={t('history.tagKeyTip', { key })}>
                    {key}
                  </span>
                  {value == null || value === '' ? (
                    <span className="rd-idgrid__muted" title={t('history.tagEmptyTip')}>
                      {t('history.tagEmpty')}
                    </span>
                  ) : (
                    <CopyableId value={String(value)} />
                  )}
                </div>
              ))}
            </div>
          </section>
        )}

        {/* Redaction rules that changed this record before it was stored */}
        {marks.length > 0 && (
          <section className="rd-section" data-testid="rd-redactions">
            <h3 className="rd-section__title" title={t('history.redactionsTip')}>
              {t('history.redactions')}
            </h3>
            <div className="rd-idgrid">
              {marks.map((m, i) => (
                <div key={i} className="rd-idgrid__row">
                  <span className="rd-idgrid__label" title={t(`policies.redaction.targetTips.${m.target}`, { defaultValue: m.target })}>
                    {t(`policies.redaction.targets.${m.target}`, { defaultValue: m.target })}
                  </span>
                  <span className="rd-idgrid__muted" title={t(`policies.redaction.actionTips.${m.action}`, { defaultValue: m.action })}>
                    {m.name ? `${m.name}: ` : ''}
                    {t(`policies.redaction.actions.${m.action}`, { defaultValue: m.action })}
                  </span>
                </div>
              ))}
            </div>
          </section>
        )}

        {/* Request / Response panels */}
        <div className="rd-panels">
          <section className="rd-panel">
            <h3 className="rd-panel__title" title={t('history.requestPanelTip')}>
              {t('history.request')}
            </h3>
            <ContentBlock
              title={t('history.requestHeaders')}
              titleTip={t('history.requestHeadersTip')}
              copyTip={t('history.copyHeadersTip')}
              value={record.requestHeaders}
              redacted={isRedacted(marks, ['RequestHeader'], record.requestHeaders)}
              t={t}
            />
            <ContentBlock
              title={t('history.requestBody')}
              titleTip={t('history.requestBodyTip')}
              copyTip={t('history.copyBodyTip')}
              value={record.requestBody}
              redacted={isRedacted(marks, ['RequestBody'], record.requestBody)}
              declaredSize={record.requestBodySize}
              t={t}
            />
          </section>

          <section className="rd-panel">
            <h3 className="rd-panel__title" title={t('history.responsePanelTip')}>
              {t('history.response')}
            </h3>
            <ContentBlock
              title={t('history.responseHeaders')}
              titleTip={t('history.responseHeadersTip')}
              copyTip={t('history.copyHeadersTip')}
              value={record.responseHeaders}
              redacted={isRedacted(marks, ['ResponseHeader'], record.responseHeaders)}
              t={t}
            />
            <ContentBlock
              title={t('history.responseBody')}
              titleTip={t('history.responseBodyTip')}
              copyTip={t('history.copyBodyTip')}
              value={record.responseBody}
              redacted={isRedacted(marks, ['ResponseBody'], record.responseBody)}
              declaredSize={record.responseBodySize}
              t={t}
            />
          </section>
        </div>
      </div>
    </Modal>
  );
}

RequestDetailsModal.propTypes = {
  open: PropTypes.bool,
  onClose: PropTypes.func,
  record: PropTypes.object,
  onViewJson: PropTypes.func,
};
