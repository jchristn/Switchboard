// Test helper: an EnumerationResult (camelCased, as ApiClient returns it) around a list of records.
export function page(objects = [], { skip = 0, maxResults = 100, totalRecords, continuationToken = null } = {}) {
  const total = totalRecords ?? skip + objects.length;
  return {
    success: true,
    maxResults,
    skip,
    continuationToken,
    endOfResults: skip + objects.length >= total,
    totalRecords: total,
    recordsRemaining: Math.max(0, total - skip - objects.length),
    totalMs: 1,
    objects,
  };
}

// vi.fn-compatible implementation that serves `records` filtered by search and paged by skip/maxResults,
// so a test can exercise paging without a server.
export function pagedFrom(records, matches = (r, search) => JSON.stringify(r).toLowerCase().includes(search.toLowerCase())) {
  return async (query = {}) => {
    const search = query.search || '';
    const list = search ? records.filter((r) => matches(r, search)) : records;
    const size = query.maxResults ?? query.pageSize ?? 100;
    const skip = query.skip ?? ((query.page || 1) - 1) * size;
    return page(list.slice(skip, skip + size), { skip, maxResults: size, totalRecords: list.length });
  };
}
