import { useEffect, useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  Modal,
  JsonViewerModal,
  TableSearch,
  Badge,
  Segmented,
} from '../ui';
import EntityAnalytics from '../analytics/panels/EntityAnalytics';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { withItemTips, isSettingsFileResource, ConfigFilePill } from './ResourceFormFields';

// Listener types the server reports (ListenerInfo.Type).
export const LISTENER_TYPES = ['Http', 'Tcp'];

// A TCP listener's inbound PROXY protocol modes (ListenerInfo.AcceptProxyProtocol); null for HTTP listeners.
export const ACCEPT_PROXY_MODES = ['None', 'V2', 'V2Optional'];

/** Translated name of a PROXY protocol mode, or null when the listener reads no header (None, null, unknown). */
export function acceptProxyLabel(t, mode) {
  return ACCEPT_PROXY_MODES.includes(mode) && mode !== 'None' ? t(`listeners.acceptProxyModes.${mode}`) : null;
}

/** Translated display name for a listener type; an unknown type is shown as the server sent it. */
export function listenerTypeLabel(t, type) {
  return LISTENER_TYPES.includes(type) ? t(`listeners.type${type}`) : String(type ?? '');
}

function DetailItem({ label, children, full = false, mono = false, title }) {
  return (
    <div className={`rv-detail-item ${full ? 'rv-detail-item--full' : ''}`.trim()}>
      <span className="rv-detail-label" title={title}>{label}</span>
      <span className={`rv-detail-value ${mono ? 'rv-detail-value--mono' : ''}`.trim()}>{children}</span>
    </div>
  );
}

DetailItem.propTypes = {
  label: PropTypes.node,
  children: PropTypes.node,
  full: PropTypes.bool,
  mono: PropTypes.bool,
  title: PropTypes.string,
};

// Listeners come from the settings file (Listeners.Http, Listeners.Tcp) and change only with a restart, so
// this view is read-only: View and View JSON, no Add, Edit, Duplicate, or Delete.
export default function ListenersView() {
  const { t } = useTranslation();
  const { apiClient } = useAuth();
  const fmt = useFormatters();

  const table = useServerTable({
    tableKey: 'listeners',
    errorMessage: t('listeners.loadError'),
    fetchPage: (query) => apiClient.enumerateListeners(query),
    defaultSort: { key: 'id', field: 'Name', dir: 'asc' },
  });

  const [viewRow, setViewRow] = useState(null);
  const [jsonRow, setJsonRow] = useState(null);
  const [viewTab, setViewTab] = useState('details');
  useEffect(() => setViewTab('details'), [viewRow?.id]);

  const yesNo = (v) => (v ? t('common.yes') : t('common.no'));

  const boundBadge = (r) =>
    r.bound ? (
      <Badge tone="success" title={t('listeners.boundTip', { id: r.id })}>{t('listeners.bound')}</Badge>
    ) : (
      <Badge tone="warning" title={t('listeners.notBoundTip', { id: r.id })}>{t('listeners.notBound')}</Badge>
    );

  // A listener renamed since startup is the same running listener under its new ID until the restart (RenamedFrom).
  const renamedNote = (r) =>
    r.renamedFrom ? (
      <span className="rv-listener-renamed" title={t('listeners.renamedNoteTip', { from: r.renamedFrom, id: r.id })}>
        {t('listeners.renamedNote', { from: r.renamedFrom })}
      </span>
    ) : null;

  const statusCell = (r) => (
    <span className="rv-listener-status">
      {boundBadge(r)}
      {renamedNote(r)}
    </span>
  );

  const tlsBadge = (r) =>
    r.tls ? (
      <Badge tone="success" title={t('listeners.tlsYesTip')}>{t('common.yes')}</Badge>
    ) : (
      <Badge tone="neutral" title={t('listeners.tlsNoTip')}>{t('common.no')}</Badge>
    );

  // A TCP listener that reads an inbound PROXY header from its trusted proxies.
  const proxyBadge = (r) => {
    const mode = acceptProxyLabel(t, r.acceptProxyProtocol);
    return mode ? (
      <Badge tone="neutral" title={t('listeners.acceptProxyBadgeTip', { mode })}>
        {mode}
      </Badge>
    ) : null;
  };

  const inFlightTip = (r) =>
    r.type === 'Tcp'
      ? t('listeners.inFlightTcpTip', { count: fmt.number(r.inFlight ?? 0) })
      : t('listeners.inFlightHttpTip', { count: fmt.number(r.inFlight ?? 0) });

  const columns = [
    {
      key: 'id',
      label: t('listeners.colId'),
      tooltip: t('listeners.colIdTip'),
      sortField: 'Name',
      mono: true,
      render: (r) => <span title={t('listeners.idCellTip', { id: r.id })}>{r.id}</span>,
    },
    {
      key: 'type',
      label: t('listeners.colType'),
      tooltip: t('listeners.colTypeTip'),
      render: (r) => (
        <span className="rv-listener-type">
          <Badge tone={r.type === 'Tcp' ? 'info' : 'accent'} title={t('listeners.typeCellTip', { type: listenerTypeLabel(t, r.type) })}>
            {listenerTypeLabel(t, r.type)}
          </Badge>
          {proxyBadge(r)}
        </span>
      ),
    },
    {
      key: 'address',
      label: t('listeners.colAddress'),
      tooltip: t('listeners.colAddressTip'),
      mono: true,
      render: (r) => <span title={t('listeners.addressCellTip', { address: r.address, port: r.port })}>{r.address}</span>,
    },
    {
      key: 'port',
      label: t('listeners.colPort'),
      tooltip: t('listeners.colPortTip'),
      align: 'end',
      render: (r) => <span title={t('listeners.portCellTip', { port: r.port })}>{r.port}</span>,
    },
    {
      key: 'tls',
      label: t('listeners.colTls'),
      tooltip: t('listeners.colTlsTip'),
      align: 'center',
      render: tlsBadge,
    },
    {
      key: 'bound',
      label: t('listeners.colBound'),
      tooltip: t('listeners.colBoundTip'),
      render: statusCell,
    },
    {
      key: 'endpointCount',
      label: t('listeners.colEndpoints'),
      tooltip: t('listeners.colEndpointsTip'),
      align: 'end',
      render: (r) => (
        <span title={t('listeners.endpointsCellTip', { count: fmt.number(r.endpointCount ?? 0) })}>
          {fmt.number(r.endpointCount ?? 0)}
        </span>
      ),
    },
    {
      key: 'inFlight',
      label: t('listeners.colInFlight'),
      tooltip: t('listeners.colInFlightTip'),
      align: 'end',
      render: (r) => <span title={inFlightTip(r)}>{fmt.number(r.inFlight ?? 0)}</span>,
    },
    {
      key: 'actions',
      label: '',
      tooltip: t('listeners.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('listeners.actionsFor', { id: row.id })}
          items={withItemTips(
            entityActions(t, {
              onView: () => setViewRow(row),
              onViewJson: () => setJsonRow(row),
              entity: t('listeners.entity'),
            }),
            { view: t('listeners.menuViewTip'), viewJson: t('listeners.menuJsonTip') }
          )}
        />
      ),
    },
  ];

  const endpoints = Array.isArray(viewRow?.endpoints) ? viewRow.endpoints : [];
  const endpointCount = viewRow?.endpointCount ?? endpoints.length;
  const history = viewRow?.history || null;

  return (
    <div className="rv-view">
      <PageHeader
        title={<span title={t('listeners.pageTip')}>{t('listeners.title')}</span>}
        subtitle={t('listeners.subtitle')}
      />

      <p className="rv-listeners-notice" role="note" title={t('listeners.readOnlyNoticeTip')}>
        {t('listeners.readOnlyNotice')}
      </p>

      <ServerDataTable
        table={table}
        toolbar={<TableSearch {...table.searchProps} title={t('listeners.searchTip')} />}
        columns={columns}
        rowKey={(r) => r.id}
        onRowClick={(r) => setViewRow(r)}
        emptyMessage={t('listeners.empty')}
        emptyHint={t('listeners.emptyHint')}
      />

      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size={viewTab === 'analytics' ? 'xl' : 'medium'} title={t('listeners.viewTitle')}>
        {viewRow && (
          <Segmented
            className="sb-an-entity-tabs"
            ariaLabel={t('listeners.viewTitle')}
            value={viewTab}
            onChange={setViewTab}
            options={[
              { value: 'details', label: t('analyticsSurfaces.entity.details'), title: t('analyticsSurfaces.entity.detailsTip') },
              {
                value: 'analytics',
                label: t('analyticsSurfaces.entity.tab'),
                title: t(viewRow.type === 'Tcp' ? 'analyticsSurfaces.entity.tabTcpListenerTip' : 'analyticsSurfaces.entity.tabListenerTip'),
              },
            ]}
          />
        )}
        {viewRow && viewTab === 'analytics' && <EntityAnalytics kind={viewRow.type === 'Tcp' ? 'tcpListener' : 'listener'} identifier={viewRow.id} />}
        {viewRow && viewTab === 'details' && (
          <div className="rv-detail-grid">
            <DetailItem label={t('listeners.colId')} title={t('listeners.colIdTip')} mono>{viewRow.id}</DetailItem>
            <DetailItem label={t('listeners.colType')} title={t('listeners.colTypeTip')}>
              {listenerTypeLabel(t, viewRow.type)}
            </DetailItem>
            <DetailItem label={t('listeners.colAddress')} title={t('listeners.colAddressTip')} mono>{viewRow.address}</DetailItem>
            <DetailItem label={t('listeners.colPort')} title={t('listeners.colPortTip')}>{viewRow.port}</DetailItem>
            <DetailItem label={t('listeners.colTls')} title={t('listeners.colTlsTip')}>{tlsBadge(viewRow)}</DetailItem>
            <DetailItem label={t('listeners.colBound')} title={t('listeners.colBoundTip')}>{statusCell(viewRow)}</DetailItem>
            <DetailItem label={t('listeners.keepAlive')} title={t('listeners.keepAliveTip')}>
              {yesNo(viewRow.keepAlive ?? true)}
            </DetailItem>
            {viewRow.type === 'Tcp' && (
              <DetailItem label={t('listeners.acceptProxy')} title={t('listeners.acceptProxyTip')}>
                {acceptProxyLabel(t, viewRow.acceptProxyProtocol) || t('listeners.acceptProxyModes.None')}
              </DetailItem>
            )}
            <DetailItem label={t('listeners.colInFlight')} title={inFlightTip(viewRow)}>{fmt.number(viewRow.inFlight ?? 0)}</DetailItem>
            <DetailItem label={t('listeners.source')} title={t('listeners.sourceTip')}>
              {isSettingsFileResource(viewRow) ? <ConfigFilePill tip={t('listeners.configPillTip')} /> : String(viewRow.source ?? '')}
            </DetailItem>
            <DetailItem label={t('listeners.historyEnabled')} title={t('listeners.historyEnabledTip')}>
              {history ? yesNo(history.enabled) : t('listeners.historyNone')}
            </DetailItem>
            {history && (
              <>
                <DetailItem label={t('listeners.historySampleRate')} title={t('listeners.historySampleRateTip')}>
                  {history.sampleRate ?? '-'}
                </DetailItem>
                <DetailItem label={t('listeners.historyAlwaysRecordErrors')} title={t('listeners.historyAlwaysRecordErrorsTip')}>
                  {yesNo(history.alwaysRecordErrors)}
                </DetailItem>
              </>
            )}
            <DetailItem
              label={t('listeners.endpointsServed', { count: fmt.number(endpointCount) })}
              title={t('listeners.endpointsServedTip')}
              full
              mono
            >
              {endpoints.length > 0 ? (
                <ul className="rv-listener-endpoints">
                  {endpoints.map((id) => (
                    <li key={id}>{id}</li>
                  ))}
                </ul>
              ) : (
                <span title={t('listeners.endpointsNoneTip')}>{t('listeners.endpointsNone')}</span>
              )}
            </DetailItem>
            {endpointCount > endpoints.length && (
              <p className="form-hint rv-detail-item--full" role="note" title={t('listeners.endpointsTruncatedTip')}>
                {t('listeners.endpointsTruncated', { shown: fmt.number(endpoints.length), total: fmt.number(endpointCount) })}
              </p>
            )}
          </div>
        )}
      </Modal>

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.id}
        title={t('listeners.viewTitle')}
      />
    </div>
  );
}
