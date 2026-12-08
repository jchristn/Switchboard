import PropTypes from 'prop-types';
import DataTable from './DataTable';
import TablePagination from './TablePagination';
import ColumnSelector from './ColumnSelector';
import { useColumnVisibility } from '../../hooks/useColumnVisibility';

// The one list-view table: a server-paged DataTable with its operated toolbar above it.
//
//   const table = useServerTable({ tableKey: 'origins', fetchPage: (q) => apiClient.enumerateOrigins(q) });
//   <ServerDataTable
//     table={table}
//     columns={columns}                 // { pinned, defaultHidden } choose what the column selector offers
//     toolbar={<TableSearch {...table.searchProps} />}
//     rowKey={(r) => r.guid}
//     onRowClick={openEdit}             // the row body opens Edit (or View where the user cannot edit)
//   />
//
// The toolbar holds the caller's controls (search, filters), the column selector, "Showing 1-25 of N",
// page size, first/previous/jump/next/last, and refresh. Column choices persist per table in localStorage
// (`tableKey`, which defaults to the useServerTable key). Row actions are an `isAction` column whose
// ActionMenu is built with entityActions (View, Edit, View JSON, Duplicate, Delete); deletes confirm in a
// ConfirmModal owned by the view.
export default function ServerDataTable({
  table,
  tableKey,
  columns,
  toolbar,
  onRefresh,
  rowKey,
  onRowClick,
  emptyMessage,
  emptyHint,
  className,
  pageSizeOptions,
  showColumnSelector = true,
}) {
  const key = tableKey || table.tableKey;
  const cols = useColumnVisibility(key, columns);

  return (
    <>
      <TablePagination
        {...table.paginationProps}
        {...(onRefresh ? { onRefresh } : {})}
        {...(pageSizeOptions ? { pageSizeOptions } : {})}
      >
        {toolbar}
        {showColumnSelector && <ColumnSelector options={cols.options} onChange={cols.setVisible} onReset={cols.reset} />}
      </TablePagination>
      <DataTable
        columns={cols.visibleColumns}
        rows={table.rows}
        rowKey={rowKey}
        {...table.tableProps}
        onRowClick={onRowClick}
        emptyMessage={emptyMessage}
        emptyHint={emptyHint}
        className={className}
      />
    </>
  );
}

ServerDataTable.propTypes = {
  table: PropTypes.shape({
    tableKey: PropTypes.string,
    rows: PropTypes.array.isRequired,
    paginationProps: PropTypes.object.isRequired,
    tableProps: PropTypes.object.isRequired,
  }).isRequired,
  tableKey: PropTypes.string,
  columns: PropTypes.arrayOf(PropTypes.object).isRequired,
  toolbar: PropTypes.node,
  onRefresh: PropTypes.func,
  rowKey: PropTypes.func,
  onRowClick: PropTypes.func,
  emptyMessage: PropTypes.string,
  emptyHint: PropTypes.string,
  className: PropTypes.string,
  pageSizeOptions: PropTypes.arrayOf(PropTypes.number),
  showColumnSelector: PropTypes.bool,
};
