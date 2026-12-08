import { describe, it, expect } from 'vitest';
import {
  buildEnumerationParams,
  orderingFor,
  clampMaxResults,
  normalizeEnumerationResult,
  emptyEnumerationResult,
  cappedListTotal,
  MAX_RESULTS_CEILING,
  ORDERING,
} from './enumeration';
import { page } from '../test/enumeration';

describe('buildEnumerationParams', () => {
  it('maps page and page size to skip = (page - 1) * maxResults', () => {
    expect(buildEnumerationParams({ page: 1, pageSize: 25 })).toEqual({ maxResults: 25, skip: 0 });
    expect(buildEnumerationParams({ page: 3, pageSize: 25 })).toEqual({ maxResults: 25, skip: 50 });
    expect(buildEnumerationParams({ page: 2, pageSize: 1000 })).toEqual({ maxResults: 1000, skip: 1000 });
  });

  it('defaults to the server page size and the first page', () => {
    expect(buildEnumerationParams()).toEqual({ maxResults: 100, skip: 0 });
    expect(buildEnumerationParams({ page: 0 })).toEqual({ maxResults: 100, skip: 0 });
  });

  it('never asks for more than 1000 records', () => {
    expect(buildEnumerationParams({ pageSize: 5000 }).maxResults).toBe(MAX_RESULTS_CEILING);
    expect(buildEnumerationParams({ maxResults: 1001 }).maxResults).toBe(1000);
    expect(clampMaxResults(0)).toBe(100);
    expect(clampMaxResults('abc')).toBe(100);
    expect(clampMaxResults(-4)).toBe(100);
  });

  it('accepts explicit maxResults and skip', () => {
    expect(buildEnumerationParams({ maxResults: 1, skip: 7 })).toEqual({ maxResults: 1, skip: 7 });
  });

  it('uses a continuation token instead of skip', () => {
    expect(buildEnumerationParams({ page: 4, pageSize: 10, continuationToken: 'abc' })).toEqual({ maxResults: 10, continuationToken: 'abc' });
  });

  it('maps sort to the ordering enum, or passes ordering through', () => {
    expect(buildEnumerationParams({ sort: { field: 'Name', dir: 'asc' } }).ordering).toBe('NameAscending');
    expect(buildEnumerationParams({ sort: { field: 'Name', dir: 'desc' } }).ordering).toBe('NameDescending');
    expect(buildEnumerationParams({ sort: { field: 'Created', dir: 'asc' } }).ordering).toBe('CreatedAscending');
    expect(buildEnumerationParams({ sort: { field: 'Created', dir: 'desc' } }).ordering).toBe('CreatedDescending');
    expect(buildEnumerationParams({ sort: { field: 'Port', dir: 'asc' } }).ordering).toBeUndefined();
    expect(buildEnumerationParams({ ordering: ORDERING.NAME_DESC }).ordering).toBe('NameDescending');
    expect(orderingFor('Created')).toBe('CreatedDescending');
  });

  it('trims search and omits blanks', () => {
    expect(buildEnumerationParams({ search: '  web  ' }).search).toBe('web');
    expect(buildEnumerationParams({ search: '   ' })).not.toHaveProperty('search');
    expect(buildEnumerationParams({ search: null })).not.toHaveProperty('search');
  });

  it('sends typed filters as strings and drops empty ones', () => {
    expect(
      buildEnumerationParams({ filters: { endpoint: 'ep-1', success: false, active: true, method: '', origin: null, status: ' 4xx ' } })
    ).toEqual({ maxResults: 100, skip: 0, endpoint: 'ep-1', success: 'false', active: 'true', status: '4xx' });
  });

  it('formats the created range as ISO 8601', () => {
    const params = buildEnumerationParams({
      createdAfterUtc: new Date('2026-01-02T03:04:05Z'),
      createdBeforeUtc: '2026-02-01T00:00:00.000Z',
    });
    expect(params.createdAfterUtc).toBe('2026-01-02T03:04:05.000Z');
    expect(params.createdBeforeUtc).toBe('2026-02-01T00:00:00.000Z');
    expect(buildEnumerationParams({ createdAfterUtc: new Date('nope') })).not.toHaveProperty('createdAfterUtc');
  });
});

describe('normalizeEnumerationResult', () => {
  it('keeps an EnumerationResult as is', () => {
    const r = page([{ id: 1 }], { skip: 10, maxResults: 10, totalRecords: 11 });
    expect(normalizeEnumerationResult(r)).toEqual(r);
  });

  it('fills missing counters from the page', () => {
    const r = normalizeEnumerationResult({ objects: [1, 2], skip: 4 });
    expect(r).toMatchObject({ totalRecords: 6, recordsRemaining: 0, endOfResults: true, maxResults: 2 });
  });

  it('turns anything else into an empty page', () => {
    expect(normalizeEnumerationResult([1, 2, 3])).toEqual(emptyEnumerationResult());
    expect(normalizeEnumerationResult('oops')).toEqual(emptyEnumerationResult());
    expect(normalizeEnumerationResult(null).objects).toEqual([]);
  });
});

describe('cappedListTotal', () => {
  it('prefers the server count, falling back to the list length', () => {
    expect(cappedListTotal(new Array(100).fill('x'), 130)).toBe(130);
    expect(cappedListTotal(['a', 'b'], undefined)).toBe(2);
    expect(cappedListTotal(['a', 'b'], 1)).toBe(2);
    expect(cappedListTotal(null, null)).toBe(0);
  });
});
