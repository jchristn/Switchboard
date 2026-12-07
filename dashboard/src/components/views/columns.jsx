// Column factories shared by the server-paged resource tables.

/** "Created" column, sortable on the server (CreatedAscending / CreatedDescending). */
export function createdColumn(t, fmt, key = 'createdUtc') {
  return {
    key,
    label: t('table.created'),
    tooltip: t('table.createdTip'),
    sortField: 'Created',
    render: (r) =>
      r[key] ? (
        <span title={t('table.createdCellTip', { when: fmt.dateTime(r[key]) })}>{fmt.relative(r[key])}</span>
      ) : (
        <span title={t('table.createdNoneTip')}>—</span>
      ),
  };
}
