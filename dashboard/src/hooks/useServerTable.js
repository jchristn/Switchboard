import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePersistentPageSize } from './usePersistentPageSize';
import { emptyEnumerationResult, orderingFor } from '../utils/enumeration';

const SEARCH_DEBOUNCE_MS = 300;

/**
 * State and loading for one server-paged table. The table only ever holds the current page: every page,
 * page-size, sort, search, or filter change asks the server for exactly one bounded page.
 *
 *   const table = useServerTable({
 *     tableKey: 'origins',                       // page size is remembered per table
 *     fetchPage: (query) => apiClient.enumerateOrigins(query),
 *     filters: { active: true },                 // typed filters; a change resets to page 1
 *   });
 *   <TablePagination {...table.paginationProps}><TableSearch {...table.searchProps} /></TablePagination>
 *   <DataTable rows={table.rows} {...table.tableProps} ... />
 *
 * `errorMessage` is shown when a failed request carries no message of its own.
 *
 * `fetchPage(query)` receives { page, pageSize, ordering, search, filters } (the input of
 * buildEnumerationParams) and resolves to an EnumerationResult.
 */
export function useServerTable({
  tableKey,
  fetchPage,
  defaultPageSize = 25,
  filters,
  defaultSort = null,
  enabled = true,
  searchDebounceMs = SEARCH_DEBOUNCE_MS,
  errorMessage,
}) {
  const [pageSize, setStoredPageSize] = usePersistentPageSize(tableKey, defaultPageSize);
  const [page, setPage] = useState(1);
  const [sort, setSortState] = useState(defaultSort);
  const [searchInput, setSearchInputState] = useState('');
  const [search, setSearch] = useState('');
  const [result, setResult] = useState(() => emptyEnumerationResult(pageSize));
  const [loading, setLoading] = useState(enabled);
  const [error, setError] = useState(null);

  // The fetcher is usually an inline arrow; keep the latest without re-running the effect for it.
  const fetchRef = useRef(fetchPage);
  fetchRef.current = fetchPage;
  const errorMessageRef = useRef(errorMessage);
  errorMessageRef.current = errorMessage;
  const requestRef = useRef(0);
  const [reloadTick, setReloadTick] = useState(0);

  const filtersKey = JSON.stringify(filters || {});
  const firstFilters = useRef(true);
  useEffect(() => {
    if (firstFilters.current) {
      firstFilters.current = false;
      return;
    }
    // A different filter is a different record set: drop the old rows instead of showing them under it.
    setResult((prev) => emptyEnumerationResult(prev.maxResults));
    setPage(1);
  }, [filtersKey]);

  // Debounce the search box; a new term starts again at page 1.
  useEffect(() => {
    if (searchInput === search) return undefined;
    const id = setTimeout(() => {
      setSearch(searchInput);
      setPage(1);
    }, searchDebounceMs);
    return () => clearTimeout(id);
  }, [searchInput, search, searchDebounceMs]);

  const ordering = sort ? orderingFor(sort.field, sort.dir) : undefined;

  useEffect(() => {
    if (!enabled) return undefined;
    const requestId = ++requestRef.current;
    setLoading(true);
    setError(null);
    (async () => {
      try {
        const data = await fetchRef.current({
          page,
          pageSize,
          ordering,
          search: search.trim() || undefined,
          filters: JSON.parse(filtersKey),
        });
        if (requestId !== requestRef.current) return;
        const next = data || emptyEnumerationResult(pageSize);
        // The page emptied under us (rows deleted elsewhere, or a smaller total): go to the last page.
        if (page > 1 && next.objects.length === 0 && next.totalRecords > 0) {
          setPage(Math.max(1, Math.ceil(next.totalRecords / pageSize)));
          return;
        }
        setResult(next);
      } catch (err) {
        if (requestId !== requestRef.current) return;
        // Keep the previous page and inputs so the user can retry without re-entering filters.
        setError(err?.message || errorMessageRef.current || String(err));
      } finally {
        if (requestId === requestRef.current) setLoading(false);
      }
    })();
    return undefined;
  }, [enabled, page, pageSize, ordering, search, filtersKey, reloadTick]);

  const reload = useCallback(() => setReloadTick((n) => n + 1), []);

  const setPageSize = useCallback(
    (size) => {
      setStoredPageSize(size);
      setPage(1);
    },
    [setStoredPageSize]
  );

  const setSort = useCallback((next) => {
    setSortState(next);
    setPage(1);
  }, []);

  const setSearchInput = useCallback((value) => setSearchInputState(value ?? ''), []);

  const total = result.totalRecords || 0;

  const paginationProps = useMemo(
    () => ({
      total,
      pageNumber: page,
      pageSize,
      onPageChange: setPage,
      onPageSizeChange: setPageSize,
      onRefresh: reload,
      loading,
    }),
    [total, page, pageSize, setPageSize, reload, loading]
  );

  const tableProps = useMemo(
    () => ({ sort, onSortChange: setSort, loading: loading && result.objects.length === 0, error, onRetry: reload }),
    [sort, setSort, loading, result.objects.length, error, reload]
  );

  const searchProps = useMemo(
    () => ({ value: searchInput, onChange: setSearchInput }),
    [searchInput, setSearchInput]
  );

  return {
    tableKey,
    rows: result.objects,
    result,
    total,
    loading,
    error,
    reload,
    page,
    setPage,
    pageSize,
    setPageSize,
    sort,
    setSort,
    search,
    searchInput,
    setSearchInput,
    paginationProps,
    tableProps,
    searchProps,
  };
}

export default useServerTable;
