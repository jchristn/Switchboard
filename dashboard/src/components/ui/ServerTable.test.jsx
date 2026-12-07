import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import DataTable from './DataTable';
import TablePagination from './TablePagination';
import TableSearch from './TableSearch';
import { useServerTable } from '../../hooks/useServerTable';
import { page } from '../../test/enumeration';

const records = Array.from({ length: 57 }, (_, i) => ({ id: i + 1, name: `item-${String(i + 1).padStart(2, '0')}`, port: 100 - i }));

// A fake server: applies search, ordering, skip and maxResults the way the API does.
function fakeServer() {
  return vi.fn(async ({ page: p = 1, pageSize = 25, ordering, search }) => {
    let rows = records.filter((r) => !search || r.name.includes(search));
    if (ordering === 'NameDescending') rows = [...rows].reverse();
    const skip = (p - 1) * pageSize;
    return page(rows.slice(skip, skip + pageSize), { skip, maxResults: pageSize, totalRecords: rows.length });
  });
}

const columns = [
  { key: 'name', label: 'Name', tooltip: 'The name.', sortField: 'Name', render: (r) => r.name },
  { key: 'port', label: 'Port', tooltip: 'The port.', sortable: true, render: (r) => String(r.port) },
];

function Harness({ fetchPage, filters }) {
  const table = useServerTable({ tableKey: 'test-table', fetchPage, filters });
  return (
    <>
      <TablePagination {...table.paginationProps}>
        <TableSearch {...table.searchProps} />
      </TablePagination>
      <DataTable columns={columns} rows={table.rows} rowKey={(r) => r.id} {...table.tableProps} />
    </>
  );
}

const names = (container) => [...container.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('td').textContent);

beforeEach(() => localStorage.clear());

describe('server-paged DataTable', () => {
  it('shows one server page with the server total and range', async () => {
    const fetchPage = fakeServer();
    const { container } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    expect(names(container)[0]).toBe('item-01');
    expect(container.textContent).toMatch(/1.+25.+57/);
    expect(fetchPage).toHaveBeenCalledTimes(1);
    expect(fetchPage.mock.calls[0][0]).toMatchObject({ page: 1, pageSize: 25 });
  });

  it('pages with next, last, first, prev and jump, one request each', async () => {
    const fetchPage = fakeServer();
    const { container } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(names(container)[0]).toBe('item-26'));
    fireEvent.click(screen.getByRole('button', { name: 'Last page' }));
    await waitFor(() => expect(names(container)).toEqual(['item-51', 'item-52', 'item-53', 'item-54', 'item-55', 'item-56', 'item-57']));
    fireEvent.click(screen.getByRole('button', { name: 'Previous page' }));
    await waitFor(() => expect(names(container)[0]).toBe('item-26'));
    fireEvent.click(screen.getByRole('button', { name: 'First page' }));
    await waitFor(() => expect(names(container)[0]).toBe('item-01'));
    const jump = screen.getByRole('textbox', { name: 'Go to page' });
    fireEvent.change(jump, { target: { value: '3' } });
    fireEvent.submit(jump.closest('form'));
    await waitFor(() => expect(names(container)[0]).toBe('item-51'));
    expect(fetchPage.mock.calls.map(([q]) => q.page)).toEqual([1, 2, 3, 2, 1, 3]);
  });

  it('remembers the page size and goes back to page 1 when it changes', async () => {
    const fetchPage = fakeServer();
    const { container, unmount } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(names(container)[0]).toBe('item-26'));
    fireEvent.change(screen.getByRole('combobox', { name: 'Rows' }), { target: { value: '50' } });
    await waitFor(() => expect(fetchPage.mock.calls.at(-1)[0]).toMatchObject({ page: 1, pageSize: 50 }));
    unmount();
    const again = fakeServer();
    render(<Harness fetchPage={again} />);
    await waitFor(() => expect(again).toHaveBeenCalled());
    expect(again.mock.calls[0][0].pageSize).toBe(50);
  });

  it('sorts on the server only for Name/Created columns, cycling asc, desc, off', async () => {
    const fetchPage = fakeServer();
    const { container } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    expect(screen.getByRole('columnheader', { name: 'Port' }).querySelector('button')).toBeNull();
    const nameSort = screen.getByRole('button', { name: 'Name' });
    expect(nameSort.title).toContain('The name.');
    fireEvent.click(nameSort);
    await waitFor(() => expect(fetchPage.mock.calls.at(-1)[0].ordering).toBe('NameAscending'));
    fireEvent.click(nameSort);
    await waitFor(() => expect(names(container)[0]).toBe('item-57'));
    expect(fetchPage.mock.calls.at(-1)[0].ordering).toBe('NameDescending');
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute('aria-sort', 'descending');
    fireEvent.click(nameSort);
    await waitFor(() => expect(fetchPage.mock.calls.at(-1)[0].ordering).toBeUndefined());
  });

  it('debounces search, sends it to the server, and resets to page 1', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const fetchPage = fakeServer();
      const { container } = render(<Harness fetchPage={fetchPage} />);
      await waitFor(() => expect(names(container)).toHaveLength(25));
      fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
      await waitFor(() => expect(names(container)[0]).toBe('item-26'));
      const before = fetchPage.mock.calls.length;
      const box = screen.getByRole('searchbox');
      expect(box.title).toBeTruthy();
      fireEvent.change(box, { target: { value: 'item-5' } });
      fireEvent.change(box, { target: { value: 'item-57' } });
      expect(fetchPage.mock.calls.length).toBe(before);
      await act(async () => {
        vi.advanceTimersByTime(400);
      });
      await waitFor(() => expect(names(container)).toEqual(['item-57']));
      expect(fetchPage.mock.calls.length).toBe(before + 1);
      expect(fetchPage.mock.calls.at(-1)[0]).toMatchObject({ search: 'item-57', page: 1 });
    } finally {
      vi.useRealTimers();
    }
  });

  it('a filter change starts again at page 1 with that filter', async () => {
    const fetchPage = fakeServer();
    const { container, rerender } = render(<Harness fetchPage={fetchPage} filters={{ active: true }} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(names(container)[0]).toBe('item-26'));
    rerender(<Harness fetchPage={fetchPage} filters={{ active: false }} />);
    await waitFor(() => expect(fetchPage.mock.calls.at(-1)[0]).toMatchObject({ page: 1, filters: { active: false } }));
  });

  it('refresh re-requests the current page; an error keeps the page and offers retry', async () => {
    const fetchPage = fakeServer();
    const { container } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    fetchPage.mockRejectedValueOnce(new Error('boom'));
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(fetchPage).toHaveBeenCalledTimes(2));
    expect(names(container)).toHaveLength(25);
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(fetchPage).toHaveBeenCalledTimes(3));
    expect(fetchPage.mock.calls[2][0].page).toBe(1);
  });

  it('jumps to the last page when the current page empties under it', async () => {
    let total = 57;
    const fetchPage = vi.fn(async ({ page: p, pageSize }) => {
      const rows = records.slice(0, total);
      const skip = (p - 1) * pageSize;
      return page(rows.slice(skip, skip + pageSize), { skip, maxResults: pageSize, totalRecords: rows.length });
    });
    const { container } = render(<Harness fetchPage={fetchPage} />);
    await waitFor(() => expect(names(container)).toHaveLength(25));
    fireEvent.click(screen.getByRole('button', { name: 'Last page' }));
    await waitFor(() => expect(names(container)).toHaveLength(7));
    total = 30;
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(names(container)).toEqual(['item-26', 'item-27', 'item-28', 'item-29', 'item-30']));
  });
});
