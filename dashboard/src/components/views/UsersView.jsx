import { useState, createElement } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  DataTable,
  TablePagination,
  ActionMenu,
  entityActions,
  Modal,
  ConfirmModal,
  JsonViewerModal,
  Badge,
  CopyableId,
  TableSearch,
  Icons,
} from '../ui';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { SetPasswordModal, ResetPasswordFlow } from './UserPasswordModals';
import { createdColumn } from './columns';

const EMPTY_FORM = {
  username: '',
  email: '',
  firstName: '',
  lastName: '',
  isAdmin: false,
  active: true,
};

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

// ActionMenu items carry no tooltip of their own, so wrap each label in a span with an explanatory title.
function withItemTips(items, tips) {
  return items.map((item) =>
    item.divider || !tips[item.key] ? item : { ...item, label: <span title={tips[item.key]}>{item.label}</span> }
  );
}

function fullName(row) {
  const parts = [row.firstName, row.lastName].filter(Boolean);
  return parts.length ? parts.join(' ') : '';
}

// Password column: whether a password is set, plus a badge while the user must change it.
function PasswordState({ row, t }) {
  return (
    <span className="rv-badge-row">
      <Badge
        tone={row.hasPassword ? 'success' : 'neutral'}
        title={row.hasPassword ? t('users.hasPasswordTip') : t('users.noPasswordTip')}
      >
        {row.hasPassword ? t('users.hasPassword') : t('users.noPassword')}
      </Badge>
      {row.mustChangePassword && (
        <Badge tone="warning" title={t('users.mustChangeTip')}>
          {t('users.mustChange')}
        </Badge>
      )}
    </span>
  );
}

PasswordState.propTypes = {
  row: PropTypes.object.isRequired,
  t: PropTypes.func.isRequired,
};

export default function UsersView() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();

  const [activeFilter, setActiveFilter] = useState('');
  const table = useServerTable({
    tableKey: 'users',
    errorMessage: t('users.loadError'),
    fetchPage: (query) => apiClient.enumerateUsers(query),
    filters: { active: activeFilter },
  });
  const load = table.reload;

  const [passwordRow, setPasswordRow] = useState(null);
  const [resetRow, setResetRow] = useState(null);

  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState(null);
  const [form, setForm] = useState(EMPTY_FORM);
  const [saving, setSaving] = useState(false);

  const [viewRow, setViewRow] = useState(null);
  const [jsonRow, setJsonRow] = useState(null);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);

  const openCreate = () => {
    setEditing(null);
    setForm(EMPTY_FORM);
    setFormOpen(true);
  };

  const openEdit = (row) => {
    setEditing(row);
    setForm({
      username: row.username || '',
      email: row.email || '',
      firstName: row.firstName || '',
      lastName: row.lastName || '',
      isAdmin: row.isAdmin || false,
      active: row.active !== false,
    });
    setFormOpen(true);
  };

  const setField = (key, value) => setForm((prev) => ({ ...prev, [key]: value }));

  const submit = async (e) => {
    e.preventDefault();
    setSaving(true);
    try {
      if (editing) {
        await apiClient.updateUser(editing.guid, form);
        showSuccess(t('users.updated'));
      } else {
        await apiClient.createUser(form);
        showSuccess(t('users.created'));
      }
      setFormOpen(false);
      load();
    } catch (err) {
      showError(`${t('users.saveError')}: ${err.message}`);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteUser(deleteRow.guid);
      showSuccess(t('users.deleted'));
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('users.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const columns = [
    {
      key: 'username',
      label: t('users.username'),
      tooltip: t('users.usernameColTip'),
      sortField: 'Name',
      mono: true,
      render: (r) => <span title={t('users.usernameCellTip', { name: r.username })}>{r.username}</span>,
    },
    {
      key: 'email',
      label: t('users.email'),
      tooltip: t('users.emailColTip'),
      render: (r) =>
        r.email ? (
          <span title={t('users.emailCellTip', { email: r.email })}>{r.email}</span>
        ) : (
          <span title={t('users.emailEmptyTip')}>—</span>
        ),
    },
    {
      key: 'fullName',
      label: t('users.fullName'),
      tooltip: t('users.fullNameColTip'),
      render: (r) =>
        fullName(r) ? <span title={t('users.fullNameColTip')}>{fullName(r)}</span> : <span title={t('users.fullNameEmptyTip')}>—</span>,
    },
    {
      key: 'isAdmin',
      label: t('users.role'),
      tooltip: t('users.roleTip'),
      render: (r) => (
        <Badge tone={r.isAdmin ? 'accent' : 'neutral'} title={r.isAdmin ? t('users.adminBadgeTip') : t('users.readOnlyBadgeTip')}>
          {r.isAdmin ? t('users.admin') : t('topbar.roleReadOnly')}
        </Badge>
      ),
    },
    {
      key: 'active',
      label: t('users.status'),
      tooltip: t('users.statusTip'),
      render: (r) => (
        <Badge
          tone={r.active !== false ? 'success' : 'danger'}
          title={r.active !== false ? t('users.activeBadgeTip') : t('users.inactiveBadgeTip')}
        >
          {r.active !== false ? t('status.active') : t('status.inactive')}
        </Badge>
      ),
    },
    {
      key: 'password',
      label: t('users.password'),
      tooltip: t('users.passwordColTip'),
      render: (r) => <PasswordState row={r} t={t} />,
    },
    createdColumn(t, fmt),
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
                      key: 'setPassword',
                      label: t('users.setPassword'),
                      icon: createElement(Icons.Lock, { size: 16 }),
                      onClick: () => setPasswordRow(row),
                    },
                    {
                      key: 'resetPassword',
                      label: t('users.resetPassword'),
                      icon: createElement(Icons.Refresh, { size: 16 }),
                      onClick: () => setResetRow(row),
                    },
                  ]
                : [],
            }),
            {
              view: t('users.viewTip'),
              viewJson: t('users.viewJsonTip'),
              edit: t('users.editTip'),
              delete: t('users.deleteTip'),
              setPassword: t('users.setPasswordTip'),
              resetPassword: t('users.resetPasswordTip'),
            }
          )}
        />
      ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader
        title={t('users.title')}
        subtitle={t('users.subtitle')}
        actions={
          isAdmin ? (
            <button type="button" className="btn btn-primary" title={t('users.addTip')} onClick={openCreate}>
              <Icons.Plus size={16} />
              <span>{t('users.add')}</span>
            </button>
          ) : null
        }
      />

      <TablePagination {...table.paginationProps}>
        <TableSearch {...table.searchProps} title={t('users.searchTip')} />
        <select
          className="form-input rv-toolbar-select"
          value={activeFilter}
          onChange={(e) => setActiveFilter(e.target.value)}
          aria-label={t('users.filterActive')}
          title={t('users.filterActiveTip')}
        >
          <option value="">{t('users.filterAll')}</option>
          <option value="true">{t('users.filterActiveOnly')}</option>
          <option value="false">{t('users.filterInactiveOnly')}</option>
        </select>
      </TablePagination>

      <DataTable
        columns={columns}
        rows={table.rows}
        rowKey={(r) => r.guid}
        {...table.tableProps}
        onRowClick={(r) => (isAdmin ? openEdit(r) : setViewRow(r))}
        emptyMessage={t('users.empty')}
        emptyHint={t('users.emptyHint')}
      />

      {/* Create / Edit form */}
      <Modal
        open={formOpen}
        onClose={() => setFormOpen(false)}
        size="medium"
        title={editing ? t('users.editTitle') : t('users.createTitle')}
        footer={
          <>
            <button type="button" className="btn btn-secondary" title={t('users.cancelTip')} onClick={() => setFormOpen(false)}>
              {t('common.cancel')}
            </button>
            <button
              type="submit"
              form="user-form"
              className="btn btn-primary"
              title={editing ? t('users.updateTip') : t('users.createTip')}
              disabled={saving}
            >
              {saving ? t('common.saving') : editing ? t('common.update') : t('common.create')}
            </button>
          </>
        }
      >
        <form id="user-form" onSubmit={submit}>
          <div className="form-group">
            <label className="form-label" htmlFor="u-username" title={t('users.usernameTip')}>{t('users.username')}</label>
            <input
              id="u-username"
              className="form-input"
              title={t('users.usernameTip')}
              value={form.username}
              onChange={(e) => setField('username', e.target.value)}
              required
              disabled={!!editing}
            />
          </div>
          <div className="form-group">
            <label className="form-label" htmlFor="u-email" title={t('users.emailTip')}>{t('users.email')}</label>
            <input
              id="u-email"
              type="email"
              className="form-input"
              title={t('users.emailTip')}
              value={form.email}
              onChange={(e) => setField('email', e.target.value)}
            />
          </div>
          <div className="rv-form-grid">
            <div className="form-group">
              <label className="form-label" htmlFor="u-first" title={t('users.firstNameTip')}>{t('users.firstName')}</label>
              <input
                id="u-first"
                className="form-input"
                title={t('users.firstNameTip')}
                value={form.firstName}
                onChange={(e) => setField('firstName', e.target.value)}
              />
            </div>
            <div className="form-group">
              <label className="form-label" htmlFor="u-last" title={t('users.lastNameTip')}>{t('users.lastName')}</label>
              <input
                id="u-last"
                className="form-input"
                title={t('users.lastNameTip')}
                value={form.lastName}
                onChange={(e) => setField('lastName', e.target.value)}
              />
            </div>
          </div>
          <div className="form-group">
            <label className="rv-check" title={t('users.administratorTip')}>
              <input type="checkbox" title={t('users.administratorTip')} checked={form.isAdmin} onChange={(e) => setField('isAdmin', e.target.checked)} />
              <span>{t('users.administrator')}</span>
            </label>
          </div>
          <div className="form-group">
            <label className="rv-check" title={t('users.activeTip')}>
              <input type="checkbox" title={t('users.activeTip')} checked={form.active} onChange={(e) => setField('active', e.target.checked)} />
              <span>{t('users.active')}</span>
            </label>
          </div>
        </form>
      </Modal>

      {/* View detail */}
      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size="medium" title={t('users.viewTitle')}>
        {viewRow && (
          <div className="rv-detail-grid">
            <DetailItem label={t('users.guid')} full mono title={t('users.guidTip')}>
              <CopyableId value={viewRow.guid} />
            </DetailItem>
            <DetailItem label={t('users.username')} mono title={t('users.usernameTip')}>{viewRow.username}</DetailItem>
            <DetailItem label={t('users.email')} title={t('users.emailTip')}>{viewRow.email || '—'}</DetailItem>
            <DetailItem label={t('users.firstName')} title={t('users.firstNameTip')}>{viewRow.firstName || '—'}</DetailItem>
            <DetailItem label={t('users.lastName')} title={t('users.lastNameTip')}>{viewRow.lastName || '—'}</DetailItem>
            <DetailItem label={t('users.role')} title={t('users.roleTip')}>
              <Badge tone={viewRow.isAdmin ? 'accent' : 'neutral'} title={viewRow.isAdmin ? t('users.adminBadgeTip') : t('users.readOnlyBadgeTip')}>
                {viewRow.isAdmin ? t('users.admin') : t('topbar.roleReadOnly')}
              </Badge>
            </DetailItem>
            <DetailItem label={t('users.status')} title={t('users.statusTip')}>
              <Badge
                tone={viewRow.active !== false ? 'success' : 'danger'}
                title={viewRow.active !== false ? t('users.activeBadgeTip') : t('users.inactiveBadgeTip')}
              >
                {viewRow.active !== false ? t('status.active') : t('status.inactive')}
              </Badge>
            </DetailItem>
            <DetailItem label={t('users.password')} title={t('users.passwordColTip')}>
              <PasswordState row={viewRow} t={t} />
            </DetailItem>
            <DetailItem label={t('users.passwordChanged')} title={t('users.passwordChangedTip')}>
              {viewRow.passwordChangedUtc ? fmt.dateTime(viewRow.passwordChangedUtc) : '—'}
            </DetailItem>
          </div>
        )}
      </Modal>

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.guid}
        title={t('users.viewTitle')}
      />

      <SetPasswordModal
        user={passwordRow}
        apiClient={apiClient}
        onClose={() => setPasswordRow(null)}
        onDone={() => {
          showSuccess(t('users.passwordSet', { name: passwordRow?.username || '' }));
          setPasswordRow(null);
          load();
        }}
      />

      <ResetPasswordFlow
        user={resetRow}
        apiClient={apiClient}
        onClose={() => setResetRow(null)}
        onDone={load}
        onError={(message) => showError(`${t('users.resetPasswordError')}: ${message}`)}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('users.deleteTitle')}
        message={t('users.deleteMessage', { name: deleteRow?.username })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}
