import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  ApiClient,
  ApiError,
  ConnectionError,
  CONNECTION_ERROR_CODES as C,
  checkServerUrl,
  classifyConnectionError,
} from './api';

const json = (status, body) => ({
  ok: status >= 200 && status < 300,
  status,
  text: async () => (body == null ? '' : typeof body === 'string' ? body : JSON.stringify(body)),
});

describe('checkServerUrl', () => {
  it('accepts http and https URLs', () => {
    expect(checkServerUrl('http://localhost:8000', 'http:')).toBeNull();
    expect(checkServerUrl('https://sb.example.com', 'https:')).toBeNull();
  });

  it('rejects malformed URLs and other schemes', () => {
    expect(checkServerUrl('', 'http:')).toBe(C.INVALID_URL);
    expect(checkServerUrl('localhost:8000', 'http:')).toBe(C.INVALID_URL);
    expect(checkServerUrl('not a url', 'http:')).toBe(C.INVALID_URL);
    expect(checkServerUrl('ftp://host', 'http:')).toBe(C.INVALID_URL);
  });

  it('flags an http server from an https page, except loopback', () => {
    expect(checkServerUrl('http://sb.example.com', 'https:')).toBe(C.MIXED_CONTENT);
    expect(checkServerUrl('http://localhost:8000', 'https:')).toBeNull();
    expect(checkServerUrl('http://127.0.0.1:8000', 'https:')).toBeNull();
  });
});

describe('classifyConnectionError', () => {
  const code = (err, opts) => classifyConnectionError(err, opts).code;

  it('maps fetch TypeError (DNS, refused, CORS) to network', () => {
    expect(code(new TypeError('Failed to fetch'))).toBe(C.NETWORK);
    expect(code(new ApiError(0, null, 'Failed to fetch'))).toBe(C.NETWORK);
  });

  it('maps an abort to timeout', () => {
    const abort = new Error('aborted');
    abort.name = 'AbortError';
    expect(code(abort)).toBe(C.TIMEOUT);
    expect(code(new Error('x'), { timedOut: true })).toBe(C.TIMEOUT);
  });

  it('maps 401 AuthenticationFailed (wrong token, gateway-scoped key, inactive user) to unauthorized', () => {
    expect(code(new ApiError(401, { error: 'AuthenticationFailed' }))).toBe(C.UNAUTHORIZED);
    expect(code(new ApiError(401, null))).toBe(C.UNAUTHORIZED);
    expect(code(new ApiError(401, { error: 'TokenExpired' }))).toBe(C.UNAUTHORIZED);
  });

  it('maps 403 and 401 AuthorizationFailed to forbidden', () => {
    expect(code(new ApiError(403, { error: 'Forbidden' }))).toBe(C.FORBIDDEN);
    expect(code(new ApiError(401, { error: 'AuthorizationFailed' }))).toBe(C.FORBIDDEN);
  });

  it('maps 404 and a gateway 400 BadRequest to notFound (management API disabled or moved)', () => {
    expect(code(new ApiError(404, '<html>Not Found</html>'))).toBe(C.NOT_FOUND);
    expect(code(new ApiError(400, { error: 'BadRequest' }))).toBe(C.NOT_FOUND);
  });

  it('maps a non-Switchboard error body or redirect to notSwitchboard', () => {
    expect(code(new ApiError(400, '<html>bad</html>'))).toBe(C.NOT_SWITCHBOARD);
    expect(code(new ApiError(302, null))).toBe(C.NOT_SWITCHBOARD);
  });

  it('maps 429 and 5xx', () => {
    expect(code(new ApiError(429, { error: 'SlowDown' }))).toBe(C.RATE_LIMITED);
    expect(code(new ApiError(500, { error: 'InternalError' }))).toBe(C.SERVER_ERROR);
    expect(code(new ApiError(502, null))).toBe(C.SERVER_ERROR);
  });

  it('keeps status and the server description', () => {
    const e = classifyConnectionError(new ApiError(500, { error: 'InternalError', description: 'db down' }));
    expect(e).toBeInstanceOf(ConnectionError);
    expect(e.status).toBe(500);
    expect(e.detail).toBe('db down');
  });

  it('passes a ConnectionError through unchanged', () => {
    const e = new ConnectionError(C.TIMEOUT);
    expect(classifyConnectionError(e)).toBe(e);
  });
});

describe('ApiClient.validateConnection', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  it('resolves with the health body for a Switchboard server', async () => {
    global.fetch.mockResolvedValue(json(200, { status: 'healthy', version: '6.0.0' }));
    const body = await new ApiClient('http://x:8000', 'tok').validateConnection();
    expect(body.status).toBe('healthy');
    expect(global.fetch.mock.calls[0][0]).toBe('http://x:8000/_sb/v1.0/health');
  });

  it('rejects with unauthorized on 401 without firing auth:unauthorized', async () => {
    global.fetch.mockResolvedValue(json(401, { Error: 'AuthenticationFailed' }));
    const spy = vi.fn();
    window.addEventListener('auth:unauthorized', spy);
    await expect(new ApiClient('http://x:8000', 'bad').validateConnection()).rejects.toMatchObject({
      code: C.UNAUTHORIZED,
      status: 401,
    });
    expect(spy).not.toHaveBeenCalled();
    window.removeEventListener('auth:unauthorized', spy);
  });

  it('rejects with notSwitchboard when a 200 is not the health payload', async () => {
    global.fetch.mockResolvedValue(json(200, '<!doctype html><title>nginx</title>'));
    await expect(new ApiClient('http://x:8000', 'tok').validateConnection()).rejects.toMatchObject({
      code: C.NOT_SWITCHBOARD,
    });
  });

  it('rejects with network when fetch throws a TypeError', async () => {
    global.fetch.mockRejectedValue(new TypeError('Failed to fetch'));
    await expect(new ApiClient('http://x:8000', 'tok').validateConnection()).rejects.toMatchObject({
      code: C.NETWORK,
    });
  });

  it('rejects with invalidUrl without calling fetch', async () => {
    await expect(new ApiClient('nope', 'tok').validateConnection()).rejects.toMatchObject({
      code: C.INVALID_URL,
    });
    expect(global.fetch).not.toHaveBeenCalled();
  });

  it('rejects with timeout when the server does not answer in time', async () => {
    global.fetch.mockImplementation(
      (url, { signal }) =>
        new Promise((resolve, reject) => {
          signal.addEventListener('abort', () => {
            const e = new Error('aborted');
            e.name = 'AbortError';
            reject(e);
          });
        })
    );
    await expect(
      new ApiClient('http://x:8000', 'tok').validateConnection({ timeoutMs: 10 })
    ).rejects.toMatchObject({ code: C.TIMEOUT });
  });
});

describe('getOpenApiSpec', () => {
  const realFetch = globalThis.fetch;
  afterEach(() => {
    globalThis.fetch = realFetch;
  });

  it('loads the management document from the base path', async () => {
    const calls = [];
    globalThis.fetch = async (url) => {
      calls.push(url);
      return { ok: true, status: 200, json: async () => ({ openapi: '3.0.1', paths: {} }) };
    };
    const doc = await new ApiClient('http://sb.test:8000', 'tok').getOpenApiSpec();
    expect(doc.openapi).toBe('3.0.1');
    expect(calls).toEqual(['http://sb.test:8000/_sb/v1.0/openapi.json']);
  });

  it('falls back to /openapi.json when the base path returns 404 (older servers)', async () => {
    const calls = [];
    globalThis.fetch = async (url) => {
      calls.push(url);
      if (url.endsWith('/_sb/v1.0/openapi.json')) return { ok: false, status: 404 };
      return { ok: true, status: 200, json: async () => ({ openapi: '3.0.1', paths: {} }) };
    };
    await new ApiClient('http://sb.test:8000', 'tok').getOpenApiSpec();
    expect(calls).toEqual(['http://sb.test:8000/_sb/v1.0/openapi.json', 'http://sb.test:8000/openapi.json']);
  });

  it('throws the status when neither path serves the document', async () => {
    globalThis.fetch = async () => ({ ok: false, status: 404 });
    await expect(new ApiClient('http://sb.test:8000', 'tok').getOpenApiSpec()).rejects.toMatchObject({ status: 404 });
  });
});
