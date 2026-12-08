import { useState, useMemo } from 'react';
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
  MethodBadge,
  CopyableId,
  TableSearch,
  EntityLookup,
  Icons,
} from '../ui';
import { routePatternError, routePatternTip } from '../../utils/routePattern';
import { withItemTips, isSettingsFileResource, SettingsFileBadge } from './ResourceFormFields';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useResolved } from '../../hooks/useResolved';
import { useFormatters } from '../../hooks/useFormatters';
import { endpointLookup } from '../../utils/lookups';
import { createdColumn } from './columns';

const METHODS = ['', 'GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];

const EMPTY_FORM = {
  endpointIdentifier: '',
  httpMethod: '',
  sourcePattern: '',
  targetPattern: '',
  sortOrder: 0,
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

export default function RewritesView() {
  const { t } = useTranslation();
  const { apiClient } = useAuth();
  const { showSuccess, showError } = useApp();
  const fmt = useFormatters();
  const endpoints = useMemo(() => endpointLookup(apiClient), [apiClient]);

  const [endpointFilter, setEndpointFilter] = useState('');
  const [methodFilter, setMethodFilter] = useState('');
  const table = useServerTable({
    tableKey: 'rewrites',
    errorMessage: t('rewrites.loadError'),
    fetchPage: (query) => apiClient.enumerateRewrites(query),
    filters: { endpoint: endpointFilter, method: methodFilter },
  });
  const load = table.reload;
  const endpointMap = useResolved(table.rows.map((r) => r.endpointIdentifier), endpoints.resolve);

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
    setForm({ ...EMPTY_FORM, endpointIdentifier: endpointFilter || '' });
    setFormOpen(true);
  };

  // Edit an existing rewrite, or (asNew) open the create form filled from it: Duplicate.
  const openEdit = (row, asNew = false) => {
    setEditing(asNew ? null : row);
    setForm({
      endpointIdentifier: row.endpointIdentifier || '',
      httpMethod: row.httpMethod || '',
      sourcePattern: row.sourcePattern || '',
      targetPattern: row.targetPattern || '',
      sortOrder: row.sortOrder ?? 0,
    });
    setFormOpen(true);
  };

  const setField = (key, value) => setForm((prev) => ({ ...prev, [key]: value }));

  const submit = async (e) => {
    e.preventDefault();
    if (!form.endpointIdentifier) {
      showError(t('rewrites.endpointRequired'));
      return;
    }
    const patternError = routePatternError(t, form.sourcePattern);
    if (patternError) {
      showError(patternError);
      return;
    }
    setSaving(true);
    try {
      if (editing) {
        await apiClient.updateRewrite(editing.id, form);
        showSuccess(t('rewrites.updated'));
      } else {
        await apiClient.createRewrite(form);
        showSuccess(t('rewrites.created'));
      }
      setFormOpen(false);
      load();
    } catch (err) {
      showError(`${t('rewrites.saveError')}: ${err.message}`);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteRewrite(deleteRow.id);
      showSuccess(t('rewrites.deleted'));
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('rewrites.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const endpointLabel = (identifier) => {
    const ep = endpointMap[identifier];
    return ep?.name ? `${ep.name} (${identifier})` : identifier;
  };

  const columns = [
    {
      key: 'endpointIdentifier',
      label: t('rewrites.endpoint'),
      tooltip: t('rewrites.colEndpointTip'),
      mono: true,
      render: (r) =>
        r.endpointIdentifier ? (
          <span title={t('rewrites.endpointCellTip', { endpoint: endpointLabel(r.endpointIdentifier) })}>
            {r.endpointIdentifier}
          </span>
        ) : (
          <span title={t('rewrites.endpointNoneTip')}>—</span>
        ),
    },
    {
      key: 'httpMethod',
      label: t('rewrites.method'),
      tooltip: t('rewrites.colMethodTip'),
      render: (r) =>
        r.httpMethod ? (
          <MethodBadge method={r.httpMethod} title={t('rewrites.methodCellTip', { method: r.httpMethod })} />
        ) : (
          <span title={t('rewrites.anyMethodTip')}>{t('rewrites.anyMethod')}</span>
        ),
    },
    {
      key: 'sourcePattern',
      label: t('rewrites.sourcePattern'),
      tooltip: t('rewrites.colSourceTip'),
      sortField: 'Name',
      mono: true,
      pinned: true,
      render: (r) => (
        <span className="rv-identifier-cell">
          <span title={routePatternTip(t, r.sourcePattern)}>{r.sourcePattern}</span>
          {isSettingsFileResource(r) && <SettingsFileBadge label={t('rewrites.sourceSettingsFile')} tip={t('rewrites.sourceSettingsFileTip')} />}
        </span>
      ),
    },
    {
      key: 'targetPattern',
      label: t('rewrites.targetPattern'),
      tooltip: t('rewrites.colTargetTip'),
      mono: true,
      render: (r) => (
        <span title={t('rewrites.targetCellTip', { source: r.sourcePattern, target: r.targetPattern })}>{r.targetPattern}</span>
      ),
    },
    {
      key: 'sortOrder',
      label: t('rewrites.sortOrder'),
      tooltip: t('rewrites.sortOrderTip'),
      align: 'end',
      render: (r) => <span title={t('rewrites.sortOrderTip')}>{r.sortOrder ?? 0}</span>,
    },
    createdColumn(t, fmt),
    {
      key: 'actions',
      label: '',
      tooltip: t('rewrites.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('rewrites.actionsFor', { source: row.sourcePattern })}
          items={withItemTips(
            entityActions(t, {
              onView: () => setViewRow(row),
              onViewJson: () => setJsonRow(row),
              // A rewrite of a configuration-file endpoint offers View instead of Edit and no Delete; Duplicate
              // still makes an editable copy (for another endpoint).
              onEdit: isSettingsFileResource(row) ? null : () => openEdit(row),
              onDuplicate: () => openEdit(row, true),
              onDelete: isSettingsFileResource(row) ? null : () => setDeleteRow(row),
            }),
            {
              view: t('rewrites.menuViewTip'),
              viewJson: t('rewrites.menuJsonTip'),
              edit: t('rewrites.menuEditTip'),
              duplicate: t('rewrites.menuDuplicateTip'),
              delete: t('rewrites.menuDeleteTip'),
            }
          )}
        />
      ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader
        title={<span title={t('rewrites.pageTip')}>{t('rewrites.title')}</span>}
        subtitle={t('rewrites.subtitle')}
        actions={
          <button type="button" className="btn btn-primary" onClick={openCreate} title={t('rewrites.addTip')}>
            <Icons.Plus size={16} />
            <span>{t('rewrites.add')}</span>
          </button>
        }
      />

      <ServerDataTable
        table={table}
        toolbar={
          <>
            <TableSearch {...table.searchProps} title={t('rewrites.searchTip')} />
            <EntityLookup
              className="rv-toolbar-lookup"
              value={endpointFilter}
              onChange={(identifier) => setEndpointFilter(identifier)}
              fetchPage={endpoints.fetchPage}
              resolve={endpoints.resolve}
              getValue={endpoints.getValue}
              getLabel={endpoints.getLabel}
              placeholder={t('rewrites.filterEndpoint')}
              ariaLabel={t('rewrites.filterEndpoint')}
              title={t('rewrites.filterEndpointTip')}
            />
            <select
              className="form-input rv-toolbar-select"
              value={methodFilter}
              onChange={(e) => setMethodFilter(e.target.value)}
              aria-label={t('rewrites.filterMethod')}
              title={t('rewrites.filterMethodTip')}
            >
              <option value="">{t('rewrites.filterMethodAny')}</option>
              {METHODS.filter(Boolean).map((m) => (
                <option key={m} value={m}>
                  {m}
                </option>
              ))}
            </select>
          </>
        }
        columns={columns}
        rowKey={(r) => r.id}
        onRowClick={(r) => (isSettingsFileResource(r) ? setViewRow(r) : openEdit(r))}
        emptyMessage={t('rewrites.empty')}
        emptyHint={t('rewrites.emptyHint')}
      />

      {/* Create / Edit form */}
      <Modal
        open={formOpen}
        onClose={() => setFormOpen(false)}
        size="medium"
        title={editing ? t('rewrites.editTitle') : t('rewrites.createTitle')}
        footer={
          <>
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setFormOpen(false)}
              title={t('rewrites.cancelFormTip')}
            >
              {t('common.cancel')}
            </button>
            <button
              type="submit"
              form="rewrite-form"
              className="btn btn-primary"
              disabled={saving}
              title={editing ? t('rewrites.updateTip') : t('rewrites.createTip')}
            >
              {saving ? t('common.saving') : editing ? t('common.update') : t('common.create')}
            </button>
          </>
        }
      >
        <form id="rewrite-form" onSubmit={submit}>
          <div className="rv-form-grid">
            <div className="form-group">
              <label className="form-label" htmlFor="rw-endpoint" title={t('rewrites.endpointTip')}>{t('rewrites.endpoint')}</label>
              <EntityLookup
                id="rw-endpoint"
                value={form.endpointIdentifier}
                onChange={(identifier) => setField('endpointIdentifier', identifier)}
                fetchPage={endpoints.fetchPage}
                resolve={endpoints.resolve}
                getValue={endpoints.getValue}
                getLabel={endpoints.getLabel}
                placeholder={t('rewrites.endpointPick')}
                ariaLabel={t('rewrites.endpoint')}
                title={t('rewrites.endpointTip')}
                required
              />
            </div>
            <div className="form-group">
              <label className="form-label" htmlFor="rw-method" title={t('rewrites.methodTip')}>{t('rewrites.method')}</label>
              <select
                id="rw-method"
                className="form-input"
                title={t('rewrites.methodTip')}
                value={form.httpMethod}
                onChange={(e) => setField('httpMethod', e.target.value)}
              >
                {METHODS.map((m) => (
                  <option key={m || 'any'} value={m} title={m ? t('rewrites.methodCellTip', { method: m }) : t('rewrites.anyMethodTip')}>
                    {m || t('rewrites.anyMethod')}
                  </option>
                ))}
              </select>
            </div>
          </div>

          <div className="form-group">
            <label className="form-label" htmlFor="rw-source" title={t('rewrites.sourcePatternTip')}>{t('rewrites.sourcePattern')}</label>
            <input
              id="rw-source"
              className="form-input"
              title={t('rewrites.sourcePatternTip')}
              value={form.sourcePattern}
              onChange={(e) => setField('sourcePattern', e.target.value)}
              required
              placeholder="/api/v1/{path}"
            />
          </div>
          <div className="form-group">
            <label className="form-label" htmlFor="rw-target" title={t('rewrites.targetPatternTip')}>{t('rewrites.targetPattern')}</label>
            <input
              id="rw-target"
              className="form-input"
              title={t('rewrites.targetPatternTip')}
              value={form.targetPattern}
              onChange={(e) => setField('targetPattern', e.target.value)}
              required
              placeholder="/v1/{path}"
            />
          </div>
          <div className="form-group">
            <label className="form-label" htmlFor="rw-sort" title={t('rewrites.sortOrderTip')}>{t('rewrites.sortOrder')}</label>
            <input
              id="rw-sort"
              type="number"
              className="form-input"
              title={t('rewrites.sortOrderTip')}
              value={form.sortOrder}
              onChange={(e) => setField('sortOrder', parseInt(e.target.value, 10) || 0)}
            />
            <span className="form-hint">{t('rewrites.sortOrderHint')}</span>
          </div>
        </form>
      </Modal>

      {/* View detail */}
      <Modal open={!!viewRow} onClose={() => setViewRow(null)} size="medium" title={t('rewrites.viewTitle')}>
        {viewRow && isSettingsFileResource(viewRow) && (
          <p className="form-hint" role="note" title={t('rewrites.sourceSettingsFileTip')}>
            {t('rewrites.settingsFileNotice')}
          </p>
        )}
        {viewRow && (
          <div className="rv-detail-grid">
            <DetailItem label={t('rewrites.id')} full mono title={t('rewrites.idTip')}>
              <CopyableId value={viewRow.id} />
            </DetailItem>
            <DetailItem label={t('rewrites.endpoint')} mono title={t('rewrites.endpointTip')}>{viewRow.endpointIdentifier || '—'}</DetailItem>
            <DetailItem label={t('rewrites.method')} title={t('rewrites.methodTip')}>
              {viewRow.httpMethod ? (
                <MethodBadge method={viewRow.httpMethod} title={t('rewrites.methodCellTip', { method: viewRow.httpMethod })} />
              ) : (
                <span title={t('rewrites.anyMethodTip')}>{t('rewrites.anyMethod')}</span>
              )}
            </DetailItem>
            <DetailItem label={t('rewrites.sourcePattern')} full mono title={t('rewrites.sourcePatternTip')}>{viewRow.sourcePattern}</DetailItem>
            <DetailItem label={t('rewrites.targetPattern')} full mono title={t('rewrites.targetPatternTip')}>{viewRow.targetPattern}</DetailItem>
            <DetailItem label={t('rewrites.sortOrder')} title={t('rewrites.sortOrderTip')}>{viewRow.sortOrder ?? 0}</DetailItem>
          </div>
        )}
      </Modal>

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.id}
        title={t('rewrites.viewTitle')}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('rewrites.deleteTitle')}
        message={t('rewrites.deleteMessage')}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}
