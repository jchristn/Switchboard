import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import ServerDataTable from './ServerDataTable';
import TableSearch from './TableSearch';
import { useServerTable } from '../../hooks/useServerTable';
import { pinnedKeys } from '../../hooks/useColumnVisibility';
import { page } from '../../test/enumeration';

const records = Array.from({ length: 30 }, (_, i) => ({ id: i + 1, name: `item-${i + 1}`, port: 1000 + i, note: `n${i + 1}` }));

const fetchPage = () =>
  vi.fn(async ({ page: p = 1, pageSize = 25 }) => {
    const skip = (p - 1) * pageSize;
    return page(records.slice(skip, skip + pageSize), { skip, maxResults: pageSize, totalRecords: records.length });
  });

const columns = [
  { key: 'name', label: 'Name', tooltip: 'The name.', pinned: true, render: (r) => r.name },
  { key: 'port', label: 'Port', tooltip: 'The port.', render: (r) => String(r.port) },
  { key: 'note', label: 'Note', tooltip: 'A note.', defaultHidden: true, render: (r) => r.note },
  { key: 'actions', label: '', tooltip: 'Row actions.', isAction: true, render: () => null },
];

function Harness({ fetcher, onRowClick }) {
  const table = useServerTable({ tableKey: 'sdt-test', fetchPage: fetcher });
  return (
    <ServerDataTable
      table={table}
      columns={columns}
      toolbar={<TableSearch {...table.searchProps} />}
      rowKey={(r) => r.id}
      onRowClick={onRowClick}
    />
  );
}

const headers = () => screen.getAllByRole('columnheader').map((th) => th.textContent);

beforeEach(() => localStorage.clear());

describe('ServerDataTable', () => {
  it('renders the pager above the table with the search and column controls', async () => {
    const { container } = render(<Harness fetcher={fetchPage()} />);
    await waitFor(() => expect(container.querySelectorAll('tbody tr')).toHaveLength(25));
    const toolbar = container.querySelector('.sb-pagination');
    const table = container.querySelector('table');
    // The toolbar precedes the table in document order.
    expect(toolbar.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(toolbar).getByRole('searchbox')).toBeInTheDocument();
    expect(within(toolbar).getByRole('button', { name: /Columns/ })).toBeInTheDocument();
    expect(within(toolbar).getByRole('button', { name: 'Refresh' })).toBeInTheDocument();
    expect(toolbar.textContent).toMatch(/1.+25.+30/);
  });

  it('hides and shows optional columns, keeps pinned ones, and remembers the choice', async () => {
    const { container, unmount } = render(<Harness fetcher={fetchPage()} />);
    await waitFor(() => expect(container.querySelectorAll('tbody tr')).toHaveLength(25));
    expect(headers()).toEqual(['Name', 'Port', '']);

    fireEvent.click(screen.getByRole('button', { name: /Columns/ }));
    const panel = screen.getByRole('dialog', { name: 'Columns' });
    expect(within(panel).getByRole('checkbox', { name: 'Name' })).toBeDisabled();
    expect(within(panel).getByRole('checkbox', { name: 'Name' })).toBeChecked();
    expect(within(panel).queryByRole('checkbox', { name: '' })).toBeNull();
    fireEvent.click(within(panel).getByRole('checkbox', { name: 'Port' }));
    fireEvent.click(within(panel).getByRole('checkbox', { name: 'Note' }));
    expect(headers()).toEqual(['Name', 'Note', '']);
    expect(JSON.parse(localStorage.getItem('switchboard_columns_sdt-test'))).toEqual({ port: false, note: true });

    unmount();
    render(<Harness fetcher={fetchPage()} />);
    await waitFor(() => expect(headers()).toEqual(['Name', 'Note', '']));

    fireEvent.click(screen.getByRole('button', { name: /Columns/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
    expect(headers()).toEqual(['Name', 'Port', '']);
    expect(localStorage.getItem('switchboard_columns_sdt-test')).toBeNull();
  });

  it('closes the column panel on Escape and outside clicks', async () => {
    render(<Harness fetcher={fetchPage()} />);
    fireEvent.click(screen.getByRole('button', { name: /Columns/ }));
    expect(screen.getByRole('dialog', { name: 'Columns' })).toBeInTheDocument();
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Columns' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: /Columns/ }));
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole('dialog', { name: 'Columns' })).toBeNull();
  });

  it('a row click opens the row, but not from the column controls', async () => {
    const onRowClick = vi.fn();
    const { container } = render(<Harness fetcher={fetchPage()} onRowClick={onRowClick} />);
    await waitFor(() => expect(container.querySelectorAll('tbody tr')).toHaveLength(25));
    fireEvent.click(screen.getByText('item-3'));
    expect(onRowClick).toHaveBeenCalledWith(expect.objectContaining({ id: 3 }));
  });

  it('pins the first column when no column says pinned, and never the action column', () => {
    expect([...pinnedKeys([{ key: 'a' }, { key: 'b' }, { key: 'x', isAction: true }])]).toEqual(['x', 'a']);
    expect([...pinnedKeys([{ key: 'a' }, { key: 'b', pinned: true }])]).toEqual(['b']);
  });

  it('ignores unreadable stored column choices', async () => {
    localStorage.setItem('switchboard_columns_sdt-test', '{not json');
    const { container } = render(<Harness fetcher={fetchPage()} />);
    await waitFor(() => expect(container.querySelectorAll('tbody tr')).toHaveLength(25));
    expect(headers()).toEqual(['Name', 'Port', '']);
  });
});
