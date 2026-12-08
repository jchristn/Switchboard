import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  ServerDataTable,
  ActionMenu,
  entityActions,
  ConfirmModal,
  JsonViewerModal,
  TableSearch,
  Icons,
} from '../ui';
import './ResourceViews.css';
import { useServerTable } from '../../hooks/useServerTable';
import { useFormatters } from '../../hooks/useFormatters';
import { withItemTips, isSettingsFileResource, SettingsFileBadge } from './ResourceFormFields';
import { createdColumn } from './columns';

export default function BlockedHeadersView() {
  const { t } = useTranslation();
  const { apiClient } = useAuth();
  const { showSuccess, showError } = useApp();
  const fmt = useFormatters();

  const table = useServerTable({
    tableKey: 'blockedHeaders',
    errorMessage: t('blockedHeaders.loadError'),
    fetchPage: (query) => apiClient.enumerateBlockedHeaders(query),
  });
  const load = table.reload;

  const [headerName, setHeaderName] = useState('');
  const [adding, setAdding] = useState(false);

  const [jsonRow, setJsonRow] = useState(null);
  const [deleteRow, setDeleteRow] = useState(null);
  const [deleting, setDeleting] = useState(false);

  const addHeader = async (e) => {
    e.preventDefault();
    const name = headerName.trim();
    if (!name) return;
    setAdding(true);
    try {
      await apiClient.createBlockedHeader({ headerName: name });
      showSuccess(t('blockedHeaders.added'));
      setHeaderName('');
      load();
    } catch (err) {
      showError(`${t('blockedHeaders.addError')}: ${err.message}`);
    } finally {
      setAdding(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteRow) return;
    setDeleting(true);
    try {
      await apiClient.deleteBlockedHeader(deleteRow.id);
      showSuccess(t('blockedHeaders.deleted'));
      setDeleteRow(null);
      load();
    } catch (err) {
      showError(`${t('blockedHeaders.deleteError')}: ${err.message}`);
    } finally {
      setDeleting(false);
    }
  };

  const columns = [
    {
      key: 'headerName',
      label: t('blockedHeaders.headerName'),
      tooltip: t('blockedHeaders.colHeaderNameTip'),
      sortField: 'Name',
      mono: true,
      pinned: true,
      render: (row) => (
        <span className="rv-identifier-cell">
          <span title={t('blockedHeaders.headerCellTip', { name: row.headerName })}>{row.headerName}</span>
          {isSettingsFileResource(row) && <SettingsFileBadge label={t('blockedHeaders.sourceSettingsFile')} tip={t('blockedHeaders.sourceSettingsFileTip')} />}
        </span>
      ),
    },
    createdColumn(t, fmt),
    {
      key: 'actions',
      label: '',
      tooltip: t('blockedHeaders.colActionsTip'),
      isAction: true,
      align: 'end',
      width: '56px',
      render: (row) => (
        <ActionMenu
          label={t('blockedHeaders.actionsFor', { name: row.headerName })}
          items={withItemTips(
            entityActions(t, {
              onViewJson: () => setJsonRow(row),
              // A header blocked by the configuration file cannot be deleted here.
              onDelete: isSettingsFileResource(row) ? null : () => setDeleteRow(row),
            }),
            { viewJson: t('blockedHeaders.menuJsonTip'), delete: t('blockedHeaders.menuDeleteTip') }
          )}
        />
      ),
    },
  ];

  return (
    <div className="rv-view">
      <PageHeader title={<span title={t('blockedHeaders.pageTip')}>{t('blockedHeaders.title')}</span>} subtitle={t('blockedHeaders.subtitle')} />

      <form className="rv-inline-form" onSubmit={addHeader}>
        <div className="form-group">
          <label className="form-label" htmlFor="bh-name" title={t('blockedHeaders.headerNameTip')}>{t('blockedHeaders.headerName')}</label>
          <input
            id="bh-name"
            className="form-input"
            title={t('blockedHeaders.headerNameTip')}
            value={headerName}
            onChange={(e) => setHeaderName(e.target.value)}
            placeholder={t('blockedHeaders.headerPlaceholder')}
          />
        </div>
        <button
          type="submit"
          className="btn btn-primary"
          disabled={adding || !headerName.trim()}
          title={headerName.trim() ? t('blockedHeaders.addTip', { name: headerName.trim() }) : t('blockedHeaders.addDisabledTip')}
        >
          <Icons.Plus size={16} />
          <span>{t('blockedHeaders.add')}</span>
        </button>
      </form>

      <ServerDataTable
        table={table}
        toolbar={<TableSearch {...table.searchProps} title={t('blockedHeaders.searchTip')} />}
        columns={columns}
        rowKey={(r) => r.id}
        onRowClick={(r) => setJsonRow(r)}
        emptyMessage={t('blockedHeaders.empty')}
        emptyHint={t('blockedHeaders.emptyHint')}
      />

      <JsonViewerModal
        open={!!jsonRow}
        onClose={() => setJsonRow(null)}
        data={jsonRow}
        id={jsonRow?.id}
        title={t('blockedHeaders.viewTitle')}
      />

      <ConfirmModal
        open={!!deleteRow}
        onCancel={() => setDeleteRow(null)}
        onConfirm={confirmDelete}
        variant="danger"
        title={t('blockedHeaders.deleteTitle')}
        message={t('blockedHeaders.deleteMessage', { name: deleteRow?.headerName })}
        confirmLabel={t('common.delete')}
        busy={deleting}
      />
    </div>
  );
}
