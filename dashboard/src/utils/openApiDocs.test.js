import { describe, it, expect, vi, beforeEach } from 'vitest';
import { parseExact, parseServerJson, stringifyExact, readJsonText, unfinishedText } from './exactJson';
import { documentationRows, withRouteEntry, validateDocumentation, RESPONSE_CODE } from './openApiDocs';
import { ApiClient } from './api';

const t = (key, values) => `${key} ${values?.route ?? ''} ${values?.name ?? ''}`.trim();
const media = (extra) => ({ RequestBody: { Content: { 'application/json': extra } } });

describe('exactJson', () => {
  it('keeps numbers a JavaScript number would change', () => {
    const text = '{"maximum":9223372036854775807,"multipleOf":1.0,"minimum":-1,"big":1e400,"list":[12345678901234567890]}';
    expect(stringifyExact(parseExact(text))).toBe(text);
    expect(parseExact('{"a":1.5}')).toEqual({ a: 1.5 });
  });

  it('parses a response exactly only inside documentation and schemas', () => {
    const body = parseServerJson('{"MaxRequestBodySize":9223372036854775807,"OpenApiDocumentation":{"x":9223372036854775807},"OpenApi":{"Schemas":{"A":{"maximum":1.0}}}}');
    expect(typeof body.MaxRequestBodySize).toBe('number');
    expect(stringifyExact(body.OpenApiDocumentation)).toBe('{"x":9223372036854775807}');
    expect(stringifyExact(body.OpenApi.Schemas)).toBe('{"A":{"maximum":1.0}}');
  });

  it('keeps text that is not valid yet', () => {
    expect(readJsonText('  ')).toBeNull();
    expect(unfinishedText(readJsonText('{"a":'))).toBe('{"a":');
    expect(unfinishedText(readJsonText('[1]', true))).toBe('[1]');
    expect(readJsonText('[1]')).toEqual([1]);
    expect(unfinishedText(readJsonText('{}', true))).toBeNull();
  });
});

describe('openApiDocs', () => {
  const doc = { Routes: { get: { '/a': { Summary: 'A' } }, POST: { '/gone': {} } } };

  it('lists routes first, matches the method without regard to case, and marks entries without a route', () => {
    const rows = documentationRows(doc, [{ httpMethod: 'GET', urlPattern: '/a' }, { httpMethod: 'PUT', urlPattern: '/b' }]);
    expect(rows.map((r) => [r.label, r.orphan, r.entry?.Summary ?? null, r.method])).toEqual([
      ['GET /a', false, 'A', 'get'],
      ['PUT /b', false, null, 'PUT'],
      ['POST /gone', true, null, 'POST'],
    ]);
    expect(documentationRows(doc, null).some((r) => r.orphan)).toBe(false);
  });

  it('replaces and removes entries without changing the original', () => {
    const next = withRouteEntry(doc, 'POST', '/gone', null);
    expect(next).toEqual({ Routes: { get: { '/a': { Summary: 'A' } } } });
    expect(withRouteEntry(next, 'get', '/a', null)).toBeNull();
    expect(doc.Routes.POST).toEqual({ '/gone': {} });
    expect(withRouteEntry(null, 'GET', '/x', { Summary: 'X' })).toEqual({ Routes: { GET: { '/x': { Summary: 'X' } } } });
  });

  it('reports parameters without a name and invalid JSON', () => {
    const bad = { Routes: { GET: { '/a': { Parameters: [{ Name: ' ' }], ...media({ Schema: readJsonText('[', true), Example: readJsonText('x') }) } } } };
    expect(validateDocumentation(bad, t)).toEqual([
      'apiDocs.v.parameterName GET /a',
      'apiDocs.v.schema GET /a RequestBody application/json',
      'apiDocs.v.example GET /a RequestBody application/json',
    ]);
    expect(validateDocumentation(doc, t)).toEqual([]);
    expect(validateDocumentation(null, t)).toEqual([]);
  });

  it('accepts status codes, ranges, and default', () => {
    ['200', '4XX', 'default'].forEach((c) => expect(RESPONSE_CODE.test(c)).toBe(true));
    ['20', '600', '2xx', ''].forEach((c) => expect(RESPONSE_CODE.test(c)).toBe(false));
  });
});

describe('ApiClient and OpenAPI documentation', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  it('sends back exactly the documentation it read', async () => {
    const documentation =
      '{"Routes":{"GET":{"/users/{userId}":{"Summary":"Get","Responses":{"200":{"Content":{"application/json":{"Schema":{"type":"object","properties":{"userId":{"type":"integer","format":"int64","maximum":9223372036854775807},"HTTPUrl":{"$ref":"#/components/schemas/url_id"}}}}}}}}}}}';
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => `{"Identifier":"e","OpenApiDocumentation":${documentation}}` });
    const client = new ApiClient('http://x:8000', 'token');
    const record = await client.get('/endpoints/g1');
    expect(record.openApiDocumentation.Routes.GET['/users/{userId}'].Summary).toBe('Get');
    await client.updateEndpoint('g1', record);
    expect(global.fetch.mock.calls[1][1].body).toBe(`{"Identifier":"e","OpenApiDocumentation":${documentation}}`);
  });
});
