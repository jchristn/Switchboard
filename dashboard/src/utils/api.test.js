import { describe, it, expect, vi, beforeEach } from 'vitest';
import { ApiClient, ApiError, keysToCamelCase, keysToPascalCase } from './api';

describe('ApiClient', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  it('builds the URL with basePath + query and drops empty params', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"FooBar":1}' });
    const c = new ApiClient('http://x:8000/', 'tok');
    const r = await c.getOrigins({ take: 5, skip: 0, search: '' });
    const url = global.fetch.mock.calls[0][0];
    expect(url).toBe('http://x:8000/_sb/v1.0/origins?take=5&skip=0');
    expect(r).toEqual({ fooBar: 1 }); // response keys camelCased
  });

  it('sends the bearer token and PascalCases request bodies', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{}' });
    const c = new ApiClient('http://x:8000', 'tok');
    await c.createOrigin({ hostName: 'h', portNumber: 1 });
    const [, opts] = global.fetch.mock.calls[0];
    expect(opts.headers.Authorization).toBe('Bearer tok');
    expect(JSON.parse(opts.body)).toEqual({ HostName: 'h', PortNumber: 1 });
  });

  it('returns null for 204', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 204, text: async () => '' });
    const c = new ApiClient('http://x:8000', 'tok');
    expect(await c.deleteOrigin('g')).toBeNull();
  });

  it('throws ApiError with status and body on non-2xx', async () => {
    global.fetch.mockResolvedValue({
      ok: false,
      status: 400,
      text: async () => '{"Description":"bad"}',
    });
    const c = new ApiClient('http://x:8000', 'tok');
    await expect(c.getOrigins()).rejects.toMatchObject({ status: 400 });
    await expect(c.getOrigins()).rejects.toBeInstanceOf(ApiError);
  });

  it('dispatches auth:unauthorized on 401', async () => {
    global.fetch.mockResolvedValue({ ok: false, status: 401, text: async () => '' });
    const spy = vi.fn();
    window.addEventListener('auth:unauthorized', spy);
    const c = new ApiClient('http://x:8000', 'tok');
    await c.getOrigins().catch(() => {});
    expect(spy).toHaveBeenCalled();
    window.removeEventListener('auth:unauthorized', spy);
  });
});

describe('key conversion for v6 policy payloads', () => {
  const serverEndpoint = {
    Identifier: 'ep',
    GUID: 'g',
    Authentication: {
      Jwt: {
        JwksUrl: 'https://issuer/jwks',
        RequiredClaims: { role: 'admin', 'X-Tenant': 'a', ID: 'keep' },
        ForwardClaims: { sub: 'x-user-id', Email: 'x-email' },
      },
      ApiKey: { Keys: [{ Name: 'k', KeySha256: 'abc' }] },
    },
    RateLimit: { KeySource: 'Header', KeyName: 'x-tenant' },
    PinningRules: [{ Origin: 'o1', Values: ['Tenant-A'] }],
  };
  const serverOrigin = {
    Identifier: 'o',
    HealthCheckRules: { ExpectedStatusCodes: '200-299', Headers: { 'x-probe': '1', Authorization: 'Bearer t' } },
    Connection: { MaxConnections: 4 },
  };

  it('camelCases property names but leaves claim and header dictionaries untouched', () => {
    const ep = keysToCamelCase(serverEndpoint);
    expect(ep.guid).toBe('g');
    expect(ep.authentication.jwt.jwksUrl).toBe('https://issuer/jwks');
    expect(ep.authentication.jwt.requiredClaims).toEqual({ role: 'admin', 'X-Tenant': 'a', ID: 'keep' });
    expect(ep.authentication.jwt.forwardClaims).toEqual({ sub: 'x-user-id', Email: 'x-email' });
    expect(ep.authentication.apiKey.keys[0]).toEqual({ name: 'k', keySha256: 'abc' });
    expect(ep.rateLimit).toEqual({ keySource: 'Header', keyName: 'x-tenant' });
    expect(ep.pinningRules[0].values).toEqual(['Tenant-A']);
    const o = keysToCamelCase(serverOrigin);
    expect(o.healthCheckRules.headers).toEqual({ 'x-probe': '1', Authorization: 'Bearer t' });
    expect(o.connection.maxConnections).toBe(4);
  });

  it('round-trips endpoint and origin payloads back to the server spelling exactly', () => {
    expect(keysToPascalCase(keysToCamelCase(serverEndpoint))).toEqual(serverEndpoint);
    expect(keysToPascalCase(keysToCamelCase(serverOrigin))).toEqual(serverOrigin);
  });

  it('spells Url members with a lowercase suffix (as the server does) and keeps GUID capitals', () => {
    expect(keysToPascalCase({ jwksUrl: 'x', guid: 'g', originGuid: 'o', healthCheckUrl: '/' })).toEqual({
      JwksUrl: 'x',
      GUID: 'g',
      OriginGUID: 'o',
      HealthCheckUrl: '/',
    });
  });

  it('only treats Headers as opaque under HealthCheckRules', () => {
    expect(keysToCamelCase({ Other: { Headers: { 'X-A': { Inner: 1 } } } })).toEqual({ other: { headers: { 'x-a': { inner: 1 } } } });
  });

  it('sends opaque dictionaries untouched in request bodies', async () => {
    global.fetch = vi.fn().mockResolvedValue({ ok: true, status: 200, text: async () => '{}' });
    const c = new ApiClient('http://x:8000', 'tok');
    await c.updateEndpoint('g', keysToCamelCase(serverEndpoint));
    const body = JSON.parse(global.fetch.mock.calls[0][1].body);
    expect(body.Authentication.Jwt.RequiredClaims).toEqual({ role: 'admin', 'X-Tenant': 'a', ID: 'keep' });
    expect(body.Authentication.Jwt.JwksUrl).toBe('https://issuer/jwks');
  });
});

describe('ApiError messages', () => {
  it('surfaces the server description of a 400', async () => {
    global.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 400,
      text: async () => '{"Error":"BadRequest","Description":"Invalid endpoint policies: Host \'a b\' is not valid"}',
    });
    const c = new ApiClient('http://x:8000', 'tok');
    await expect(c.updateEndpoint('g', {})).rejects.toThrow("Invalid endpoint policies: Host 'a b' is not valid");
  });
});
