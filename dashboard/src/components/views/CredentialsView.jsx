import { useState, useMemo, createElement } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  Modal,
  ConfirmModal,
  JsonViewerModal,
  Badge,
  CopyableId,
  CopyButton,
  SecretField,
  TableSearch,
  EntityLookup,
  Icons,
} from '../ui';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useResolved } from '../../hooks/useResolved';
import { endpointLookup, userLookup } from '../../utils/lookups';
import { serverMessage } from '../../utils/password';
import ApiKeyEndpointsPicker from '../policies/ApiKeyEndpointsPicker';

const EMPTY_FORM = {
  userGuid: '',
  name: '',
  active: true,
  isReadOnly: false,
  apiKeyEndpoints: [],
};

// Badge text for a credential's API key scope, or null when it is not usable as an API key.
// Tooltip for the API key scope badge: which endpoints accept this credential's token as an API key.
function apiKeyScopeTip(t, apiKeyEndpoints) {
  const list = Array.isArray(apiKeyEndpoints) ? apiKeyEndpoints : [];
  if (list.includes('*')) return t('policies.credential.badgeAllTip');
  return t('policies.credential.badgeCountTip', { list: list.join(', ') });
}

export function apiKeyScopeLabel(t, apiKeyEndpoints) {
  const list = Array.isArray(apiKeyEndpoints) ? apiKeyEndpoints : [];
  if (list.length === 0) return null;
  if (list.includes('*')) return t('policies.credential.badgeAll');
  return t('policies.credential.badgeCount', { count: list.length });
}

// ActionMenu items carry no tooltip of their own, so wrap each label in a span with an explanatory title.
function withItemTips(items, tips) {
  return items.map((item) =>
    item.divider || !tips[item.key] ? item : { ...item, label: <span title={tips[item.key]}>{item.label}</span> }
  );
}

function maskToken(token) {
  if (!token) return '—';
  const str = String(token);
  if (str.length <= 4) return '••••';
  return `••••${str.slice(-4)}`;
}

function DetailItem({ label, children, full = false, mono = false, title }) {
  return (
    <div className={`rv-detail-item ${full ? 'rv-detail-item--full' : ''}`.trim()}>
      <span className="rv-detail-label" title={title}>{label}</span>
      <span className={`rv-detail-value ${mono ? 'rv-detail-value--mono' : ''}`.trim()}>
        {children}
      </span>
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

// Reveal-token outcome: the token, or why it could not be recovered (409: stored before reveal support or the
// key changed; 403: not an administrator or a read-only credential).
function RevealBody({ state, t }) {
  if (state.token) {
    return (
      <>
        <p className="rv-modal-intro">{t('credentials.revealIntro', { name: state.name })}</p>
        <SecretField
          id="revealed-token"
          value={state.token}
          title={t('credentials.revealedTokenTip')}
          ariaLabel={t('credentials.token')}
          copyTip={t('credentials.copyTokenTip')}
        />
      </>
    );
  }
  if (state.status === 409) {
    return (
      <div className="rv-form-errors" role="alert">
        <p>{state.message || t('credentials.revealConflict')}</p>
        <p>{t('credentials.revealConflictHint')}</p>
      </div>
    );
  }
  if (state.status === 403) {
    return (
      <div className="rv-form-errors" role="alert">
        <p>{t('credentials.revealForbidden')}</p>
      </div>
    );
  }
  return (
    <div className="rv-form-errors" role="alert">
      <p>{t('credentials.revealError', { message: state.message || '' })}</p>
    </div>
  );
}

RevealBody.propTypes = {
  state: PropTypes.object.isRequired,
  t: PropTypes.func.isRequired,
};

export default function CredentialsView() {
  const { t } = useTranslation();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();

  const users = useMemo(() => userLookup(apiClient), [apiClient]);
  const endpoints = useMemo(() => endpointLookup(apiClient), [apiClient]);

  const [userFilter, setUserFilter] = useState('');
  const [activeFilter, setActiveFilter] = useState('');
  const table = useServerTable({
    tableKey: 'credentials',
    errorMessage: t('credentials.loadError'),
    fetchPage: (query) => apiClient.enumerateCredentials(query),
    filters: { user: userFilter, active: activeFilter },
  });
  const load = table.reload;
  const userMap = useResolved(table.rows.map((r) => r.userGuid), users.resolve);

  const [revealRow, setRevealRow] = useState(null);
  const [revealing, setRevealing] = useState(false);
  const [revealState, setRevealState] = useState(null);

  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState(null);
  const [form, setForm] = useState(EMPTY_FORM);
  const [saving, setSaving] = useState(false);

  const [viewRow, setViewRow] = useState(null);
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);
  const [regenRow, setRegenRow] = useState(null);
  const [regenerating, setRegenerating] = useState(false);
  const [newToken, setNewToken] = useState(null);

  const userName = (guid) => {
    const u = userMap[guid];
    return u ? u.username : guid || '—';
  };

  const openCreate = () => {
    setEditing(null);
    setForm({ ...EMPTY_FORM, userGuid: userFilter || '' });
    setFormOpen(true);
  };

  const confirmReveal = async () => {
    if (!revealRow) return;
    const name = revealRow.name || t('credentials.unnamed');
    setRevealing(true);
    try {
      const result = await apiClient.revealCredential(revealRow.guid);
      setRevealState({ row: revealRow, name, token: result?.bearerToken || '' });
    } catch (err) {
      setRevealState({ row: revealRow, name, status: err?.status || 0, message: serverMessage(err) });
    } finally {
      setRevealing(false);
      setRevealRow(null);
    }
  };

  const openEdit = (row) => {
    setEditing(row);
    setForm({
      userGuid: row.userGuid || '',
      name: row.name || '',
      active: row.active !== false,
      isReadOnly: row.isReadOnly || false,
      apiKeyEndpoints: Array.isArray(row.apiKeyEndpoints) ? [...row.apiKeyEndpoints] : [],
    });
    setFormOpen(true);
  };

  const setField = (key, value) => setForm((prev) => ({ ...prev, [key]: value }));

  const submit = async (e) => {
    e.preventDefault();
    if (!form.userGuid) {
      showError(t('credentials.userRequired'));
      return;
    }
    setSaving(true);
    try {
      if (editing) {
        // Send the whole record so fields not edited here (description, expiry, token) round-trip.
        const { isExpired: _isExpired, isValid: _isValid, ...rest } = editing;
        await apiClient.updateCredential(editing.guid, { ...rest, ...form });
        showSuccess(t('credentials.updated'));
      } else {
        const created = await apiClient.createCredential(form);
        showSuccess(t('credentials.created'));
        if (created?.bearerToken) setNewToken(created.bearerToken);
      }
      setFormOpen(false);
      load();
    } catch (err) {
      showError(`${t('credentials.saveError')}: ${err.message}`);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteCredential(deleteRow.guid);
      showSuccess(t('credentials.deleted'));
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('credentials.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const confirmRegenerate = async () => {
    if (!regenRow) return;
    setRegenerating(true);
    try {
      const updated = await apiClient.regenerateCredential(regenRow.guid);
      showSuccess(t('credentials.regenerated'));
      setRegenRow(null);
      if (updated?.bearerToken) setNewToken(updated.bearerToken);
      load();
    } catch (err) {
      showError(`${t('credentials.regenerateError')}: ${err.message}`);
    } finally {
      setRegenerating(false);
    }
  };

  const columns = [
    {
      key: 'name',
      label: t('credentials.name'),
      tooltip: t('credentials.nameColTip'),
      sortField: 'Name',
      render: (r) =>
        r.name ? <span title={t('credentials.nameColTip')}>{r.name}</span> : <span title={t('credentials.unnamedTip')}>{t('credentials.unnamed')}</span>,
    },
    {
      key: 'userGuid',
      label: t('credentials.user'),
      tooltip: t('credentials.userColTip'),
      render: (r) => <span title={t('credentials.userCellTip', { guid: r.userGuid || '—' })}>{userName(r.userGuid)}</span>,
    },
    {
      key: 'bearerToken',
      label: t('credentials.token'),
      tooltip: t('credentials.tokenColTip'),
      mono: true,
      render: (r) =>
        r.bearerToken ? (
          <span title={t('credentials.tokenMaskedTip')}>{maskToken(r.bearerToken)}</span>
        ) : (
          <span className="rv-muted" title={t('credentials.tokenHiddenTip')}>
            {t('credentials.tokenHidden')}
          </span>
        ),
    },
    {
      key: 'status',
      label: t('credentials.status'),
      tooltip: t('credentials.statusColTip'),
      render: (r) => (
        <span className="rv-badge-row">
          <Badge
            tone={r.active !== false ? 'success' : 'danger'}
            title={r.active !== false ? t('credentials.activeBadgeTip') : t('credentials.inactiveBadgeTip')}
          >
            {r.active !== false ? t('status.active') : t('status.inactive')}
          </Badge>
          {r.isReadOnly && (
            <Badge tone="info" title={t('credentials.readOnlyBadgeTip')}>
              {t('credentials.readOnly')}
            </Badge>
          )}
          {apiKeyScopeLabel(t, r.apiKeyEndpoints) && (
            <Badge tone="accent" title={apiKeyScopeTip(t, r.apiKeyEndpoints)}>
              {apiKeyScopeLabel(t, r.apiKeyEndpoints)}
            </Badge>
          )}
        </span>
      ),
    },
    {
      key: 'actions',
      label: '',
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          items={withItemTips(
            entityActions(t, {
              onView: () => setViewRow(row),
              onViewJson: () => setJsonRow(row),
              onEdit: () => openEdit(row),
              onDelete: () => setDeleteRow(row),
              canEdit: isAdmin,
              canDelete: isAdmin,
              extra: isAdmin
                ? [
                    {
                      key: 'reveal',
                      label: t('credentials.reveal'),
                      icon: createElement(Icons.Eye, { size: 16 }),
                      onClick: () => setRevealRow(row),
                    },
                    {
                      key: 'regenerate',
                      label: t('credentials.regenerate'),
                      icon: createElement(Icons.Refresh, { size: 16 }),
                      onClick: () => setRegenRow(row),
                    },
                  ]
                : [],
            }),
            {
              view: t('credentials.viewTip'),
              viewJson: t('credentials.viewJsonTip'),
              edit: t('credentials.editTip'),
              delete: t('credentials.deleteTip'),
              regenerate: t('credentials.regenerateTip'),
              reveal: t('credentials.revealTip'),
            }
          )}
        />
      ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader
        title={t('credentials.title')}
        subtitle={t('credentials.subtitle')}
        actions={
          isAdmin ? (
            <button type="button" className="btn btn-primary" title={t('credentials.addTip')} onClick={openCreate}>
              <Icons.Plus size={16} />
              <span>{t('credentials.add')}</span>
            </button>
          ) : null
        }
      />

      <ServerDataTable
        table={table}
        toolbar={
          <>
            <TableSearch {...table.searchProps} title={t('credentials.searchTip')} />
            <EntityLookup
              className="rv-toolbar-lookup"
              value={userFilter}
              onChange={(guid) => setUserFilter(guid)}
              fetchPage={users.fetchPage}
              resolve={users.resolve}
              getValue={users.getValue}
              getLabel={users.getLabel}
              getDetail={users.getDetail}
              placeholder={t('credentials.filterUser')}
              ariaLabel={t('credentials.filterUser')}
              title={t('credentials.filterUserTip')}
            />
            <select
              className="form-input rv-toolbar-select"
              value={activeFilter}
              onChange={(e) => setActiveFilter(e.target.value)}
              aria-label={t('credentials.filterActive')}
              title={t('credentials.filterActiveTip')}
            >
              <option value="">{t('credentials.filterAll')}</option>
              <option value="true">{t('credentials.filterActiveOnly')}</option>
              <option value="false">{t('credentials.filterInactiveOnly')}</option>
            </select>
          </>
        }
        columns={columns}
        rowKey={(r) => r.guid}
        onRowClick={(r) => (isAdmin ? openEdit(r) : setViewRow(r))}
        emptyMessage={t('credentials.empty')}
        emptyHint={t('credentials.emptyHint')}
      />

      {/* Create / Edit form */}
      <Modal
        open={formOpen}
        onClose={() => setFormOpen(false)}
        size="medium"
        title={editing ? t('credentials.editTitle') : t('credentials.createTitle')}
        footer={
          <>
            <button type="button" className="btn btn-secondary" title={t('credentials.cancelTip')} onClick={() => setFormOpen(false)}>
              {t('common.cancel')}
            </button>
            <button
              type="submit"
              form="credential-form"
              className="btn btn-primary"
              title={editing ? t('credentials.updateTip') : t('credentials.createTip')}
              disabled={saving}
            >
              {saving ? t('common.saving') : editing ? t('common.update') : t('common.create')}
            </button>
          </>
        }
      >
        <form id="credential-form" onSubmit={submit}>
          <div className="form-group">
            <label className="form-label" htmlFor="c-user" title={t('credentials.userTip')}>{t('credentials.user')}</label>
            <EntityLookup
              id="c-user"
              value={form.userGuid}
              onChange={(guid) => setField('userGuid', guid)}
              fetchPage={users.fetchPage}
              resolve={users.resolve}
              getValue={users.getValue}
              getLabel={users.getLabel}
              getDetail={users.getDetail}
              getOptionTip={(u) => (u.isAdmin ? t('credentials.userOptionAdminTip') : t('credentials.userOptionReadOnlyTip'))}
              placeholder={t('credentials.selectUser')}
              ariaLabel={t('credentials.user')}
              title={t('credentials.userTip')}
              required
              disabled={!!editing}
              clearable={!editing}
            />
          </div>
          <div className="form-group">
            <label className="form-label" htmlFor="c-name" title={t('credentials.nameTip')}>{t('credentials.name')}</label>
            <input
              id="c-name"
              className="form-input"
              title={t('credentials.nameTip')}
              value={form.name}
              onChange={(e) => setField('name', e.target.value)}
            />
          </div>
          <div className="form-group">
            <label className="rv-check" title={t('credentials.activeTip')}>
              <input type="checkbox" title={t('credentials.activeTip')} checked={form.active} onChange={(e) => setField('active', e.target.checked)} />
              <span>{t('credentials.active')}</span>
            </label>
          </div>
          <div className="form-group">
            <label className="rv-check" title={t('credentials.readOnlyAccessTip')}>
              <input
                type="checkbox"
                title={t('credentials.readOnlyAccessTip')}
                checked={form.isReadOnly}
                onChange={(e) => setField('isReadOnly', e.target.checked)}
              />
              <span>{t('credentials.readOnlyAccess')}</span>
            </label>
          </div>
          <ApiKeyEndpointsPicker
            value={form.apiKeyEndpoints}
            lookup={endpoints}
            onChange={(v) => setField('apiKeyEndpoints', v)}
          />
        </form>
      </Modal>

      {/* View detail */}
      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size="medium" title={t('credentials.viewTitle')}>
        {viewRow && (
          <div className="rv-detail-grid">
            <DetailItem label={t('credentials.guid')} full mono title={t('credentials.guidTip')}>
              <CopyableId value={viewRow.guid} />
            </DetailItem>
            <DetailItem label={t('credentials.name')} title={t('credentials.nameTip')}>{viewRow.name || t('credentials.unnamed')}</DetailItem>
            <DetailItem label={t('credentials.user')} title={t('credentials.userTip')}>{userName(viewRow.userGuid)}</DetailItem>
            <DetailItem label={t('credentials.token')} full mono title={t('credentials.tokenTip')}>
              {viewRow.bearerToken ? (
                <SecretField
                  id="view-token"
                  value={viewRow.bearerToken}
                  title={t('credentials.tokenTip')}
                  ariaLabel={t('credentials.token')}
                  copyTip={t('credentials.copyTokenTip')}
                />
              ) : isAdmin ? (
                <button
                  type="button"
                  className="btn btn-secondary btn-sm"
                  onClick={() => {
                    setRevealRow(viewRow);
                    setViewRow(null);
                  }}
                  title={t('credentials.revealTip')}
                >
                  <Icons.Eye size={14} />
                  <span>{t('credentials.reveal')}</span>
                </button>
              ) : (
                <span title={t('credentials.tokenHiddenTip')}>{t('credentials.tokenHidden')}</span>
              )}
            </DetailItem>
            <DetailItem label={t('credentials.status')} title={t('credentials.statusTip')}>
              <Badge
                tone={viewRow.active !== false ? 'success' : 'danger'}
                title={viewRow.active !== false ? t('credentials.activeBadgeTip') : t('credentials.inactiveBadgeTip')}
              >
                {viewRow.active !== false ? t('status.active') : t('status.inactive')}
              </Badge>
            </DetailItem>
            <DetailItem label={t('credentials.readOnly')} title={t('credentials.readOnlyTip')}>
              {viewRow.isReadOnly ? t('common.yes') : t('common.no')}
            </DetailItem>
            <DetailItem label={t('policies.credential.apiKeyEndpoints')} full mono title={t('policies.credential.apiKeyEndpointsTip')}>
              {(viewRow.apiKeyEndpoints || []).length > 0 ? (
                <span title={apiKeyScopeTip(t, viewRow.apiKeyEndpoints)}>{viewRow.apiKeyEndpoints.join(', ')}</span>
              ) : (
                <span title={t('policies.credential.noScopeTip')}>—</span>
              )}
            </DetailItem>
          </div>
        )}
      </Modal>

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.guid}
        title={t('credentials.viewTitle')}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('credentials.deleteTitle')}
        message={t('credentials.deleteMessage', { name: deleteRow?.name || t('credentials.unnamed') })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />

      <ConfirmModal
        open={!!regenRow}
        onCancel={() => setRegenRow(null)}
        onConfirm={confirmRegenerate}
        variant="warning"
        title={t('credentials.regenerateTitle')}
        message={t('credentials.regenerateMessage', { name: regenRow?.name || t('credentials.unnamed') })}
        confirmLabel={t('common.regenerate')}
        busy={regenerating}
      />

      <ConfirmModal
        open={!!revealRow}
        onCancel={() => setRevealRow(null)}
        onConfirm={confirmReveal}
        variant="warning"
        title={t('credentials.revealTitle')}
        message={t('credentials.revealConfirm', { name: revealRow?.name || t('credentials.unnamed') })}
        confirmLabel={t('credentials.reveal')}
        confirmTip={t('credentials.revealConfirmTip')}
        busy={revealing}
      />

      <Modal
        open={!!revealState}
        onClose={() => setRevealState(null)}
        size="medium"
        title={t('credentials.revealTitle')}
        footer={
          <>
            {revealState?.status === 409 && isAdmin && (
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => {
                  setRegenRow(revealState.row);
                  setRevealState(null);
                }}
                title={t('credentials.regenerateTip')}
              >
                {t('credentials.regenerate')}
              </button>
            )}
            <button type="button" className="btn btn-primary" onClick={() => setRevealState(null)} title={t('credentials.revealCloseTip')}>
              {t('common.close')}
            </button>
          </>
        }
      >
        {revealState && <RevealBody state={revealState} t={t} />}
      </Modal>

      {/* Show-once token */}
      <Modal
        open={!!newToken}
        onClose={() => setNewToken(null)}
        size="medium"
        title={t('credentials.tokenTitle')}
        footer={
          <button type="button" className="btn btn-primary" title={t('credentials.closeTokenTip')} onClick={() => setNewToken(null)}>
            {t('common.close')}
          </button>
        }
      >
        <p className="rv-token-note">{t('credentials.tokenOnce')}</p>
        <div className="rv-token-box">
          <input className="form-input" title={t('credentials.tokenTip')} readOnly value={newToken || ''} onFocus={(e) => e.target.select()} />
          <CopyButton value={newToken || ''} title={t('credentials.copyTokenTip')} />
        </div>
      </Modal>
    </div>
  );
}
