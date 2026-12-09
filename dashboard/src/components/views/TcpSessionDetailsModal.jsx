import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useFormatters } from '../../hooks/useFormatters';
import { Modal, CopyButton, CopyableId, Badge } from '../ui';
import { timestampTip } from './RequestDetailsModal';
import './RequestDetailsModal.css';

// TCP close reasons, in the order of the contract (ANALYTICS.md, "TCP close reasons and outcomes"), and the
// outcome group each belongs to.
export const CLOSE_REASON_OUTCOME = Object.freeze({
  ClientFin: 'Clean',
  OriginFin: 'Clean',
  ClientRst: 'ResetOrTimeout',
  OriginRst: 'ResetOrTimeout',
  IdleTimeout: 'ResetOrTimeout',
  LifetimeExceeded: 'ResetOrTimeout',
  ConnectRefused: 'DialFailure',
  ConnectTimeout: 'DialFailure',
  DnsError: 'DialFailure',
  NoHealthyOrigin: 'DialFailure',
  RejectedLimit: 'Rejected',
  RejectedFilter: 'Rejected',
  NoEndpoint: 'Rejected',
  Drained: 'Drained',
  ShutDown: 'Drained',
  ProxyProtocolRejected: 'Rejected',
  HandlerClosed: 'Clean',
  HandlerError: 'ResetOrTimeout',
});

export const CLOSE_REASONS = Object.keys(CLOSE_REASON_OUTCOME);

export const OUTCOMES = ['Clean', 'DialFailure', 'ResetOrTimeout', 'Rejected', 'Drained'];

/** The outcomes counted as failed by /tcp-sessions/stats. */
export const FAILED_OUTCOMES = ['DialFailure', 'ResetOrTimeout', 'Rejected'];

const OUTCOME_TONES = {
  Clean: 'success',
  DialFailure: 'danger',
  ResetOrTimeout: 'warning',
  Rejected: 'accent',
  Drained: 'info',
};

/** Badge tone for an outcome. */
export function outcomeTone(outcome) {
  return OUTCOME_TONES[outcome] || 'neutral';
}

/** Translated label of a close reason or outcome; an unknown value is shown as sent. */
export function closeReasonLabel(t, reason) {
  return CLOSE_REASON_OUTCOME[reason] ? t(`tcpSessions.closeReasons.${reason}`) : String(reason || '-');
}

export function outcomeLabel(t, outcome) {
  return OUTCOME_TONES[outcome] ? t(`tcpSessions.outcomes.${outcome}`) : String(outcome || '-');
}

export function closeReasonTip(t, reason) {
  return CLOSE_REASON_OUTCOME[reason] ? t(`tcpSessions.closeReasonTips.${reason}`) : undefined;
}

/** "address:port" for an end point; IPv6 addresses are bracketed. Null when there is no address. */
export function endPoint(address, port) {
  if (!address) return null;
  const host = String(address).includes(':') ? `[${address}]` : String(address);
  return port != null && port !== 0 ? `${host}:${port}` : host;
}

/** Milliseconds with up to two decimals below one second (dial phases are often sub-millisecond). */
export function preciseMs(fmt, value) {
  if (value === null || value === undefined || Number.isNaN(Number(value))) return '-';
  const n = Number(value);
  if (n < 1000) return `${fmt.number(n, { maximumFractionDigits: 2 })} ms`;
  return fmt.duration(n);
}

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

// One labelled value in an identifier grid; a missing value reads "None".
function IdRow({ label, tip, value, copy = true, noneTip }) {
  const { t } = useTranslation();
  const missing = value === null || value === undefined || value === '';
  return (
    <div className="rd-idgrid__row">
      <span className="rd-idgrid__label" title={tip}>{label}</span>
      {missing ? (
        <span className="rd-idgrid__muted" title={noneTip || t('tcpSessions.noneValueTip')}>
          {t('common.none')}
        </span>
      ) : copy ? (
        <CopyableId value={String(value)} />
      ) : (
        <span className="rd-idgrid__muted" title={tip}>
          {value}
        </span>
      )}
    </div>
  );
}

IdRow.propTypes = {
  label: PropTypes.node,
  tip: PropTypes.string,
  value: PropTypes.node,
  copy: PropTypes.bool,
  noneTip: PropTypes.string,
};

export default function TcpSessionDetailsModal({ open, onClose, record, onViewJson }) {
  const { t } = useTranslation();
  const fmt = useFormatters();

  if (!open || !record) return null;

  const client = endPoint(record.clientAddress, record.clientPort);
  const origin = endPoint(record.originAddress, record.originPort);
  const route = `${client || '-'} > ${origin || '-'}`;
  const failed = FAILED_OUTCOMES.includes(record.outcome);
  const totalBytes = (Number(record.bytesFromClient) || 0) + (Number(record.bytesToClient) || 0);
  const when = (value) => (value ? fmt.dateTime(value) : null);

  const footer = (
    <button type="button" className="sb-btn sb-btn--ghost" title={t('tcpSessions.viewJsonTip')} onClick={onViewJson}>
      {t('common.viewJson')}
    </button>
  );

  return (
    <Modal open={open} onClose={onClose} size="full" title={t('tcpSessions.detailTitle')} footer={footer}>
      <div className="rd">
        {/* Hero */}
        <div className="rd-hero">
          <div className="rd-hero__line">
            <Badge tone={outcomeTone(record.outcome)} title={t('tcpSessions.outcomeTip')}>
              {outcomeLabel(t, record.outcome)}
            </Badge>
            <Badge tone={outcomeTone(record.outcome)} title={closeReasonTip(t, record.closeReason)}>
              {closeReasonLabel(t, record.closeReason)}
            </Badge>
            <span className="rd-hero__url" title={t('tcpSessions.routeTip', { route })}>
              {route}
            </span>
            <CopyButton value={route} title={t('tcpSessions.copyRouteTip')} />
          </div>
        </div>

        {/* Stat tiles */}
        <div className="rd-stats">
          <StatTile
            label={t('tcpSessions.duration')}
            tip={t('tcpSessions.durationTip')}
            value={preciseMs(fmt, record.durationMs)}
            tone={failed ? 'danger' : 'neutral'}
          />
          <StatTile
            label={t('tcpSessions.bytesFromClient')}
            tip={t('tcpSessions.bytesFromClientTip')}
            valueTip={`${fmt.number(record.bytesFromClient || 0)} B`}
            value={fmt.bytes(record.bytesFromClient || 0)}
          />
          <StatTile
            label={t('tcpSessions.bytesToClient')}
            tip={t('tcpSessions.bytesToClientTip')}
            valueTip={`${fmt.number(record.bytesToClient || 0)} B`}
            value={fmt.bytes(record.bytesToClient || 0)}
          />
          <StatTile
            label={t('tcpSessions.bytesTotal')}
            tip={t('tcpSessions.bytesTotalTip')}
            valueTip={`${fmt.number(totalBytes)} B`}
            value={fmt.bytes(totalBytes)}
          />
          <StatTile
            label={t('tcpSessions.closed')}
            tip={t('tcpSessions.closedTip')}
            valueTip={timestampTip(t, fmt, record.closedUtc)}
            value={when(record.closedUtc) || '-'}
          />
        </div>

        {/* Dial phases */}
        <section className="rd-section">
          <h3 className="rd-section__title" title={t('tcpSessions.dialTip')}>
            {t('tcpSessions.dial')}
          </h3>
          <div className="rd-stats">
            <StatTile
              label={t('tcpSessions.connectLatency')}
              tip={t('tcpSessions.connectLatencyTip')}
              value={preciseMs(fmt, record.connectLatencyMs)}
            />
            <StatTile label={t('tcpSessions.dnsMs')} tip={t('tcpSessions.dnsMsTip')} value={preciseMs(fmt, record.dnsMs)} />
            <StatTile
              label={t('tcpSessions.tcpConnectMs')}
              tip={t('tcpSessions.tcpConnectMsTip')}
              value={preciseMs(fmt, record.tcpConnectMs)}
            />
            <StatTile
              label={t('tcpSessions.proxyHeaderMs')}
              tip={t('tcpSessions.proxyHeaderMsTip')}
              value={preciseMs(fmt, record.proxyHeaderMs)}
            />
            <StatTile
              label={t('tcpSessions.connectAttempts')}
              tip={t('tcpSessions.connectAttemptsTip')}
              value={record.connectAttempts != null ? fmt.number(record.connectAttempts) : '-'}
              tone={record.connectAttempts > 1 ? 'danger' : 'neutral'}
            />
          </div>
        </section>

        {/* Identifiers */}
        <section className="rd-section">
          <h3 className="rd-section__title" title={t('tcpSessions.identifiersTip')}>
            {t('tcpSessions.identifiers')}
          </h3>
          <div className="rd-idgrid">
            <IdRow label={t('tcpSessions.connectionGuid')} tip={t('tcpSessions.connectionGuidTip')} value={record.connectionGuid} />
            <IdRow label={t('tcpSessions.recordId')} tip={t('tcpSessions.recordIdTip')} value={record.id} />
            <IdRow label={t('tcpSessions.instance')} tip={t('tcpSessions.instanceTip')} value={record.instanceId} />
            <IdRow label={t('tcpSessions.listener')} tip={t('tcpSessions.listenerTip')} value={record.listenerId} />
            <IdRow label={t('tcpSessions.tcpEndpoint')} tip={t('tcpSessions.tcpEndpointTip')} value={record.tcpEndpointIdentifier} />
            <IdRow label={t('tcpSessions.origin')} tip={t('tcpSessions.originTip')} value={record.originIdentifier} />
            <IdRow label={t('tcpSessions.client')} tip={t('tcpSessions.clientTip')} value={client} />
            <IdRow
              label={t('tcpSessions.peerAddress')}
              tip={t('tcpSessions.peerAddressTip')}
              value={record.peerAddress}
              noneTip={t('tcpSessions.peerAddressNoneTip')}
            />
            <IdRow label={t('tcpSessions.originAddress')} tip={t('tcpSessions.originAddressTip')} value={origin} />
            <IdRow
              label={t('tcpSessions.sni')}
              tip={t('tcpSessions.sniTip')}
              value={record.sniHostname}
              noneTip={t('tcpSessions.sniNoneTip')}
            />
            <IdRow
              label={t('tcpSessions.proxyProtocol')}
              tip={t('tcpSessions.proxyProtocolTip')}
              value={record.proxyProtocol ? t('common.yes') : t('common.no')}
              copy={false}
            />
            <IdRow
              label={t('tcpSessions.proxyProtocolReceived')}
              tip={t('tcpSessions.proxyProtocolReceivedTip')}
              value={record.proxyProtocolReceived ? t('common.yes') : t('common.no')}
              copy={false}
            />
            <IdRow
              label={t('tcpSessions.connected')}
              tip={t('tcpSessions.connectedTip')}
              value={when(record.connectedUtc)}
              copy={false}
            />
            <IdRow
              label={t('tcpSessions.originConnected')}
              tip={t('tcpSessions.originConnectedTip')}
              value={when(record.originConnectedUtc)}
              copy={false}
            />
            <IdRow label={t('tcpSessions.closed')} tip={t('tcpSessions.closedTip')} value={when(record.closedUtc)} copy={false} />
          </div>
        </section>
      </div>
    </Modal>
  );
}

TcpSessionDetailsModal.propTypes = {
  open: PropTypes.bool,
  onClose: PropTypes.func,
  record: PropTypes.object,
  onViewJson: PropTypes.func,
};
