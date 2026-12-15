import { describe, it, expect, vi, beforeEach } from 'vitest';
import { ApiClient, ApiError, keysToCamelCase, keysToPascalCase, settingsKeysToPascalCase } from './api';

describe('ApiClient', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  const ENVELOPE =
    '{"Success":true,"MaxResults":25,"Skip":25,"ContinuationToken":null,"EndOfResults":false,"TotalRecords":80,"RecordsRemaining":30,"TotalMs":1.5,"Objects":[{"Identifier":"o1","GUID":"g1"}]}';

  it('enumerates with the shared query builder and returns the camelCased EnumerationResult', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => ENVELOPE });
    const c = new ApiClient('http://x:8000/', 'tok');
    const r = await c.enumerateOrigins({ page: 2, pageSize: 25, search: ' web ', ordering: 'NameAscending' });
    const url = new URL(global.fetch.mock.calls[0][0]);
    expect(url.origin + url.pathname).toBe('http://x:8000/_sb/v1.0/origins');
    expect(Object.fromEntries(url.searchParams)).toEqual({ maxResults: '25', skip: '25', ordering: 'NameAscending', search: 'web' });
    expect(r).toMatchObject({ success: true, maxResults: 25, skip: 25, totalRecords: 80, recordsRemaining: 30, endOfResults: false });
    expect(r.objects).toEqual([{ identifier: 'o1', guid: 'g1' }]);
  });

  it('drains an origin without a body by default and with the 7.2.0 options when given', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"Identifier":"o1","Draining":true,"DeadlineUtc":null,"WebSocketConnections":2}' });
    const c = new ApiClient('http://x:8000', 'tok');
    const plain = await c.drainOrigin('g1');
    expect(global.fetch.mock.calls[0][0]).toBe('http://x:8000/_sb/v1.0/origins/g1/drain');
    expect(global.fetch.mock.calls[0][1].method).toBe('POST');
    expect(global.fetch.mock.calls[0][1].body).toBeUndefined();
    expect(plain).toMatchObject({ draining: true, deadlineUtc: null, webSocketConnections: 2 });
    await c.drainOrigin('g1', { deadlineMs: 60000, closeWebSockets: true, webSocketCloseCode: 1001 });
    expect(JSON.parse(global.fetch.mock.calls[1][1].body)).toEqual({ DeadlineMs: 60000, CloseWebSockets: true, WebSocketCloseCode: 1001 });
  });

  it.each([
    ['enumerateOrigins', '/origins'],
    ['enumerateOriginsHealth', '/origins/health'],
    ['enumerateEndpoints', '/endpoints'],
    ['enumerateRoutes', '/routes'],
    ['enumerateMappings', '/mappings'],
    ['enumerateRewrites', '/rewrites'],
    ['enumerateBlockedHeaders', '/headers'],
    ['enumerateUsers', '/users'],
    ['enumerateCredentials', '/credentials'],
    ['enumerateHistory', '/history'],
    ['enumerateManagementHistory', '/management-history'],
    ['enumerateListeners', '/listeners'],
    ['enumerateTcpEndpoints', '/tcp-endpoints'],
    ['enumerateTcpEndpointStatus', '/tcp-endpoints/status'],
    ['enumerateTcpSessions', '/tcp-sessions'],
    ['enumerateActiveTcpSessions', '/tcp-sessions/active'],
  ])('%s calls GET %s with maxResults and skip', async (method, path) => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => ENVELOPE });
    const c = new ApiClient('http://x:8000', 'tok');
    await c[method]({});
    const url = new URL(global.fetch.mock.calls[0][0]);
    expect(url.pathname).toBe(`/_sb/v1.0${path}`);
    expect(url.searchParams.get('maxResults')).toBe('100');
    expect(url.searchParams.get('skip')).toBe('0');
    expect(global.fetch).toHaveBeenCalledTimes(1);
  });

  it('sends typed filters with their query-string names and never more than 1000 per page', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => ENVELOPE });
    const c = new ApiClient('http://x:8000', 'tok');
    await c.enumerateHistory({ pageSize: 5000, filters: { success: false, status: '4xx,!404', endpoint: 'ep-1', listener: 'web', method: '' } });
    const q = new URL(global.fetch.mock.calls[0][0]).searchParams;
    expect(q.get('maxResults')).toBe('1000');
    expect(q.get('success')).toBe('false');
    expect(q.get('status')).toBe('4xx,!404');
    expect(q.get('endpoint')).toBe('ep-1');
    expect(q.get('listener')).toBe('web');
    expect(q.has('method')).toBe(false);
    expect(q.has('take')).toBe(false);
  });

  it('treats a bare array from an older server as an empty page, not the whole collection', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '[{"Identifier":"o1"}]' });
    const c = new ApiClient('http://x:8000', 'tok');
    const r = await c.enumerateOrigins();
    expect(r.objects).toEqual([]);
    expect(r.totalRecords).toBe(0);
  });

  it('no longer offers the removed list helpers', () => {
    const c = new ApiClient('http://x:8000', 'tok');
    for (const name of ['getOrigins', 'getEndpoints', 'getRoutes', 'getMappings', 'getRewrites', 'getBlockedHeaders', 'getUsers', 'getCredentials', 'getHistory', 'getRecentHistory', 'getFailedHistory', 'getOriginsHealth']) {
      expect(c[name], name).toBeUndefined();
    }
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
    await expect(c.enumerateOrigins()).rejects.toMatchObject({ status: 400 });
    await expect(c.enumerateOrigins()).rejects.toBeInstanceOf(ApiError);
  });

  it('dispatches auth:unauthorized on 401', async () => {
    global.fetch.mockResolvedValue({ ok: false, status: 401, text: async () => '' });
    const spy = vi.fn();
    window.addEventListener('auth:unauthorized', spy);
    const c = new ApiClient('http://x:8000', 'tok');
    await c.enumerateOrigins().catch(() => {});
    expect(spy).toHaveBeenCalled();
    window.removeEventListener('auth:unauthorized', spy);
  });

  it('dispatches auth:passwordChangeRequired on 403 PasswordChangeRequired', async () => {
    global.fetch.mockResolvedValue({ ok: false, status: 403, text: async () => '{"Error":"PasswordChangeRequired","Description":"Change your password."}' });
    const spy = vi.fn();
    window.addEventListener('auth:passwordChangeRequired', spy);
    const c = new ApiClient('http://x:8000', 'tok');
    await expect(c.enumerateOrigins()).rejects.toMatchObject({ status: 403 });
    expect(spy).toHaveBeenCalledTimes(1);
    window.removeEventListener('auth:passwordChangeRequired', spy);
  });
});

describe('ApiClient management API history', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  it.each([
    ['getManagementHistoryDetail', ['42'], 'GET', '/management-history/42', {}],
    ['getManagementHistoryStats', [], 'GET', '/management-history/stats', {}],
    ['getManagementHistoryTimeseries', [{ start: 'a', end: 'b', intervalMinutes: 60 }], 'GET', '/management-history/timeseries', { start: 'a', end: 'b', intervalMinutes: '60' }],
    ['runManagementHistoryCleanup', [7], 'POST', '/management-history/cleanup', { days: '7' }],
  ])('%s calls %s %s', async (method, args, verb, path, query) => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"distinctPrincipals":3}' });
    const c = new ApiClient('http://x:8000', 'tok');
    await c[method](...args);
    const [url, init] = global.fetch.mock.calls[0];
    const u = new URL(url);
    expect(u.pathname).toBe('/_sb/v1.0' + path);
    expect(Object.fromEntries(u.searchParams)).toEqual(query);
    expect((init?.method || 'GET').toUpperCase()).toBe(verb);
  });
});

describe('ApiClient TCP sessions', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  const reply = (body) => global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => body });
  const url = (i = 0) => new URL(global.fetch.mock.calls[i][0]);

  it('sends the TCP session filters, joining lists with commas and leaving out empty values', async () => {
    reply('{"Success":true,"Objects":[{"Id":7,"ConnectionGUID":"c1","SniHostname":"db.example.com","BytesFromClient":5}],"TotalRecords":1}');
    const r = await new ApiClient('http://x:8000', 'tok').enumerateTcpSessions({
      page: 1,
      pageSize: 50,
      search: 'db',
      filters: {
        listener: 'resp',
        tcpEndpoint: 'redis',
        origin: '',
        clientIp: '192.0.2.10',
        closeReason: ['ClientRst', 'IdleTimeout'],
        outcome: [],
        minDurationMs: 0,
        minBytes: 1024,
      },
    });
    const q = Object.fromEntries(url().searchParams);
    expect(url().pathname).toBe('/_sb/v1.0/tcp-sessions');
    expect(q).toEqual({
      maxResults: '50',
      skip: '0',
      search: 'db',
      listener: 'resp',
      tcpEndpoint: 'redis',
      clientIp: '192.0.2.10',
      closeReason: 'ClientRst,IdleTimeout',
      minDurationMs: '0',
      minBytes: '1024',
    });
    expect(r.objects).toEqual([{ id: 7, connectionGuid: 'c1', sniHostname: 'db.example.com', bytesFromClient: 5 }]);
  });

  it('reads one session by GUID or numeric id', async () => {
    reply('{"Id":7,"ConnectionGUID":"c1","DnsMs":0.4}');
    const r = await new ApiClient('http://x:8000', 'tok').getTcpSessionDetail('c1');
    expect(url().pathname).toBe('/_sb/v1.0/tcp-sessions/c1');
    expect(r).toEqual({ id: 7, connectionGuid: 'c1', dnsMs: 0.4 });
    await new ApiClient('http://x:8000', 'tok').getTcpSessionDetail(7);
    expect(url(1).pathname).toBe('/_sb/v1.0/tcp-sessions/7');
  });

  it('cleans up with POST /tcp-sessions/cleanup?days=N', async () => {
    reply('{"deletedRecords":150}');
    const r = await new ApiClient('http://x:8000', 'tok').runTcpSessionCleanup(30);
    expect(global.fetch.mock.calls[0][1].method).toBe('POST');
    expect(url().pathname).toBe('/_sb/v1.0/tcp-sessions/cleanup');
    expect(url().searchParams.get('days')).toBe('30');
    expect(r).toEqual({ deletedRecords: 150 });
  });

  it('reads the stats and the time series', async () => {
    reply('{"totalSessions":10000,"failedSessions":50,"successRate":99.5,"activeSessions":412}');
    const c = new ApiClient('http://x:8000', 'tok');
    expect(await c.getTcpSessionStats()).toEqual({ totalSessions: 10000, failedSessions: 50, successRate: 99.5, activeSessions: 412 });
    expect(url().pathname).toBe('/_sb/v1.0/tcp-sessions/stats');
    reply('{"startUtc":"a","endUtc":"b","intervalMinutes":60,"buckets":[{"bucketStartUtc":"a","total":3,"clean":2,"dialFailure":1}]}');
    const ts = await c.getTcpSessionTimeseries({ start: '2026-12-06T11:00:00Z', end: '2026-12-07T11:00:00Z', intervalMinutes: 60 });
    expect(url(1).pathname).toBe('/_sb/v1.0/tcp-sessions/timeseries');
    expect(Object.fromEntries(url(1).searchParams)).toEqual({ start: '2026-12-06T11:00:00Z', end: '2026-12-07T11:00:00Z', intervalMinutes: '60' });
    expect(ts.buckets[0]).toEqual({ bucketStartUtc: 'a', total: 3, clean: 2, dialFailure: 1 });
  });

  it('pages the live sessions with the identity filters', async () => {
    reply('{"Success":true,"Objects":[{"ConnectionGUID":"c2","AgeMs":75012.3,"Draining":true}],"TotalRecords":1}');
    const r = await new ApiClient('http://x:8000', 'tok').enumerateActiveTcpSessions({ filters: { listener: 'resp', origin: 'redis-1' } });
    expect(url().pathname).toBe('/_sb/v1.0/tcp-sessions/active');
    expect(url().searchParams.get('listener')).toBe('resp');
    expect(url().searchParams.get('origin')).toBe('redis-1');
    expect(r.objects).toEqual([{ connectionGuid: 'c2', ageMs: 75012.3, draining: true }]);
  });
});

describe('ApiClient shares identical GETs in flight', () => {
  let release;
  beforeEach(() => {
    global.fetch = vi.fn(
      () =>
        new Promise((resolve) => {
          release = () => resolve({ ok: true, status: 200, text: async () => '{"Buckets":[{"Total":3}]}' });
        })
    );
  });

  it('sends one request for identical GETs and gives each caller its own copy', async () => {
    const c = new ApiClient('http://x:8000', 'tok');
    const a = c.get('/analytics/series', { metric: 'requests', range: 'day' });
    const b = c.get('/analytics/series', { metric: 'requests', range: 'day' });
    expect(global.fetch).toHaveBeenCalledTimes(1);
    release();
    const [ra, rb] = await Promise.all([a, b]);
    expect(ra).toEqual({ buckets: [{ total: 3 }] });
    expect(rb).toEqual(ra);
    ra.buckets[0].total = 99;
    expect(rb.buckets[0].total).toBe(3);
  });

  it('sends different GETs separately and asks again once the first answer arrived', async () => {
    global.fetch = vi.fn().mockResolvedValue({ ok: true, status: 200, text: async () => '{"Buckets":[]}' });
    const c = new ApiClient('http://x:8000', 'tok');
    await Promise.all([c.get('/analytics/series', { metric: 'requests' }), c.get('/analytics/series', { metric: 'bytesOut' })]);
    expect(global.fetch).toHaveBeenCalledTimes(2);
    await c.get('/analytics/series', { metric: 'requests' });
    expect(global.fetch).toHaveBeenCalledTimes(3);
  });

  it('never shares writes', async () => {
    const c = new ApiClient('http://x:8000', 'tok');
    c.post('/cache/purge', { all: true });
    c.post('/cache/purge', { all: true });
    expect(global.fetch).toHaveBeenCalledTimes(2);
  });

  it('gives every caller of a shared GET the same error', async () => {
    global.fetch = vi.fn().mockResolvedValue({ ok: false, status: 500, headers: { get: () => null }, text: async () => '{"Error":"Boom"}' });
    const c = new ApiClient('http://x:8000', 'tok');
    const results = await Promise.allSettled([c.get('/history/stats'), c.get('/history/stats')]);
    expect(global.fetch).toHaveBeenCalledTimes(1);
    expect(results.map((r) => r.status)).toEqual(['rejected', 'rejected']);
    expect(results[1].reason).toBeInstanceOf(ApiError);
  });
});

describe('ApiClient passwords, sign-in, and token reveal', () => {
  beforeEach(() => {
    global.fetch = vi.fn().mockResolvedValue({ ok: true, status: 204, text: async () => '' });
  });

  const call = (i = 0) => {
    const [url, opts] = global.fetch.mock.calls[i];
    return { url, method: opts.method, body: opts.body ? JSON.parse(opts.body) : undefined, headers: opts.headers };
  };

  it('sets a user password with PUT /users/{guid}/password', async () => {
    await new ApiClient('http://x:8000', 'tok').setUserPassword('u1', { password: 'longenough', mustChangePassword: true });
    expect(call()).toMatchObject({
      url: 'http://x:8000/_sb/v1.0/users/u1/password',
      method: 'PUT',
      body: { Password: 'longenough', MustChangePassword: true },
    });
  });

  it('sends settings in the server spelling: listener Id, IO, Analytics.InstanceId, and ListenerRenames', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"Listeners":{"Http":[{"Id":"edge"}]}}' });
    const r = await new ApiClient('http://x:8000', 'tok').updateSettings({
      listeners: { http: [{ id: 'edge', port: 8000, io: { enableKeepAlive: false } }], tcp: [{ id: 'resp' }] },
      analytics: { instanceId: 'node-1' },
      listenerRenames: [{ from: 'public', to: 'edge' }],
    });
    expect(call()).toMatchObject({ url: 'http://x:8000/_sb/v1.0/settings', method: 'PUT' });
    expect(call().body).toEqual({
      Listeners: { Http: [{ Id: 'edge', Port: 8000, IO: { EnableKeepAlive: false } }], Tcp: [{ Id: 'resp' }] },
      Analytics: { InstanceId: 'node-1' },
      ListenerRenames: [{ From: 'public', To: 'edge' }],
    });
    expect(r.listeners.http[0].id).toBe('edge');
  });

  it('reads the stored references to a listener', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"ListenerId":"public","Endpoints":["a"],"TcpEndpoints":[],"SettingsFileEndpoints":[],"SettingsFileTcpEndpoints":[]}' });
    const r = await new ApiClient('http://x:8000', 'tok').getListenerReferences('public');
    expect(call()).toMatchObject({ url: 'http://x:8000/_sb/v1.0/listeners/public/references', method: 'GET' });
    expect(r.endpoints).toEqual(['a']);
  });

  it('previews a rename to a new listener ID with ?to=', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"ListenerId":"public","RenameConflicts":["X: y"]}' });
    const r = await new ApiClient('http://x:8000', 'tok').getListenerReferences('public', 'edge');
    expect(call()).toMatchObject({ url: 'http://x:8000/_sb/v1.0/listeners/public/references?to=edge', method: 'GET' });
    expect(r.renameConflicts).toEqual(['X: y']);
  });

  it('resets a user password with POST /users/{guid}/password/reset', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"UserGUID":"u1","TemporaryPassword":"Tmp-1234567890ab","MustChangePassword":true}' });
    const r = await new ApiClient('http://x:8000', 'tok').resetUserPassword('u1');
    expect(call()).toMatchObject({ url: 'http://x:8000/_sb/v1.0/users/u1/password/reset', method: 'POST' });
    expect(r).toEqual({ userGuid: 'u1', temporaryPassword: 'Tmp-1234567890ab', mustChangePassword: true });
  });

  it('reveals a credential token with POST /credentials/{guid}/reveal', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 200, text: async () => '{"CredentialGUID":"c1","BearerToken":"secret","RevealedUtc":"2026-01-01T00:00:00Z"}' });
    const r = await new ApiClient('http://x:8000', 'tok').revealCredential('c1');
    expect(call()).toMatchObject({ url: 'http://x:8000/_sb/v1.0/credentials/c1/reveal', method: 'POST' });
    expect(r.bearerToken).toBe('secret');
    expect(r.credentialGuid).toBe('c1');
  });

  it('signs in without an Authorization header and keeps any stored session on a 401', async () => {
    global.fetch.mockResolvedValue({ ok: false, status: 401, text: async () => '{"Error":"AuthenticationFailed","Description":"The username or password is incorrect."}' });
    const spy = vi.fn();
    window.addEventListener('auth:unauthorized', spy);
    const c = new ApiClient('http://x:8000', null);
    await expect(c.login('ada', 'wrong-password')).rejects.toMatchObject({ status: 401 });
    const { url, method, body, headers } = call();
    expect(url).toBe('http://x:8000/_sb/v1.0/login');
    expect(method).toBe('POST');
    expect(body).toEqual({ Username: 'ada', Password: 'wrong-password' });
    expect(headers.Authorization).toBeUndefined();
    expect(spy).not.toHaveBeenCalled();
    window.removeEventListener('auth:unauthorized', spy);
  });

  it('keeps the Retry-After of a throttled sign-in', async () => {
    global.fetch.mockResolvedValue({ ok: false, status: 429, headers: new Headers({ 'Retry-After': '30' }), text: async () => '' });
    await expect(new ApiClient('http://x:8000', null).login('a', 'b')).rejects.toMatchObject({ status: 429, retryAfter: '30' });
  });

  it('changes the own password with PUT /me/password and signs out with POST /logout', async () => {
    const c = new ApiClient('http://x:8000', 'sess');
    await c.changeMyPassword('old-password', 'new-password');
    await c.logout();
    expect(call(0)).toMatchObject({
      url: 'http://x:8000/_sb/v1.0/me/password',
      method: 'PUT',
      body: { CurrentPassword: 'old-password', NewPassword: 'new-password' },
    });
    expect(call(1)).toMatchObject({ url: 'http://x:8000/_sb/v1.0/logout', method: 'POST' });
    expect(call(1).headers.Authorization).toBe('Bearer sess');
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

  it('round-trips a listener IO section (EnableKeepAlive) with its capitals', () => {
    const listener = { Id: 'default', Port: 8000, IO: { EnableKeepAlive: false, StreamBufferSize: 65536 } };
    const camel = keysToCamelCase(listener);
    expect(camel.io.enableKeepAlive).toBe(false);
    expect(settingsKeysToPascalCase(camel)).toEqual(listener);
  });

  it('spells Url members with a lowercase suffix (as the server does) and keeps GUID capitals', () => {
    expect(keysToPascalCase({ jwksUrl: 'x', guid: 'g', originGuid: 'o', healthCheckUrl: '/' })).toEqual({
      JwksUrl: 'x',
      GUID: 'g',
      OriginGUID: 'o',
      HealthCheckUrl: '/',
    });
  });

  it('keeps origin label keys untouched in both directions', () => {
    const server = { Identifier: 'o1', Type: 'Tcp', HealthFrom: 'src', Labels: { node_id: 'n1', zone: 'a' } };
    const camel = keysToCamelCase(server);
    expect(camel).toEqual({ identifier: 'o1', type: 'Tcp', healthFrom: 'src', labels: { node_id: 'n1', zone: 'a' } });
    expect(keysToPascalCase(camel)).toEqual(server);
  });

  it('keeps the method keys of Hooks.DecisionBodyRoutes untouched in both directions (E3)', () => {
    const server = { Identifier: 'ep', Hooks: { DecisionHandler: 'auth', DecisionBodyRoutes: { POST: ['/rpc'], GET: ['/q'] } } };
    const camel = keysToCamelCase(server);
    expect(camel.hooks).toEqual({ decisionHandler: 'auth', decisionBodyRoutes: { POST: ['/rpc'], GET: ['/q'] } });
    expect(keysToPascalCase(camel)).toEqual(server);
  });

  it('keeps the method keys of Hooks.RequestBodyFilterRoutes untouched in both directions (SB-12)', () => {
    const server = { Hooks: { RequestBodyFilter: true, RequestBodyFilterRoutes: { PUT: ['/v1/{bucket}/{*key}'], POST: ['/upload'] } } };
    const camel = keysToCamelCase(server);
    expect(camel.hooks).toEqual({ requestBodyFilter: true, requestBodyFilterRoutes: { PUT: ['/v1/{bucket}/{*key}'], POST: ['/upload'] } });
    expect(keysToPascalCase(camel)).toEqual(server);
  });

  it('round-trips Hooks.ResponseModeRules with the spelling the server deserializes (SB-2)', () => {
    const server = { Hooks: { ResponseModeRules: [{ ContentType: 'text/event-stream', Mode: 'EventStream' }, { ContentType: '*/*', Mode: 'Buffered' }] } };
    const camel = keysToCamelCase(server);
    expect(camel.hooks.responseModeRules).toEqual([{ contentType: 'text/event-stream', mode: 'EventStream' }, { contentType: '*/*', mode: 'Buffered' }]);
    expect(keysToPascalCase(camel)).toEqual(server);
  });

  it('keeps request history tag keys untouched in records and in the enumeration filter (E3)', () => {
    const page = { Objects: [{ RequestId: 'r1', Tags: { Tenant: 'acme', 'plan.tier': 'pro', ID: 'x' } }] };
    expect(keysToCamelCase(page).objects[0].tags).toEqual({ Tenant: 'acme', 'plan.tier': 'pro', ID: 'x' });
    expect(keysToCamelCase({ RequestId: 'r1', Tags: { Tenant: 'acme' } }).tags).toEqual({ Tenant: 'acme' });
    expect(keysToPascalCase({ tags: { tenant: 'acme', plan: null } })).toEqual({ Tags: { tenant: 'acme', plan: null } });
  });

  it('keeps OpenApi.SecuritySchemes names and listener DefaultHeaders names untouched in a settings round trip', () => {
    const server = {
      OpenApi: { Enable: true, SecuritySchemes: { bearerAuth: { Type: 'http', Scheme: 'bearer' } } },
      Listeners: { Http: [{ Id: 'default', Port: 8000, Headers: { DefaultHeaders: { 'x-frame-options': 'DENY' } } }], Tcp: [] },
    };
    const camel = keysToCamelCase(server);
    expect(camel.openApi.securitySchemes).toEqual({ bearerAuth: { Type: 'http', Scheme: 'bearer' } });
    expect(camel.listeners.http[0].headers.defaultHeaders).toEqual({ 'x-frame-options': 'DENY' });
    expect(settingsKeysToPascalCase(camel)).toEqual(server);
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

describe('ApiClient certificates (7.4.0)', () => {
  beforeEach(() => {
    global.fetch = vi.fn();
  });

  const reply = (body, status = 200, headers = {}) =>
    global.fetch.mockResolvedValue({
      ok: status >= 200 && status < 300,
      status,
      text: async () => body,
      blob: async () => new Blob([body], { type: 'application/x-pem-file' }),
      headers: { get: (name) => headers[name.toLowerCase()] ?? null },
    });
  const call = (i = 0) => ({ url: new URL(global.fetch.mock.calls[i][0]), init: global.fetch.mock.calls[i][1] || {} });

  it('getScripts reads the scripts and their interpreters in camelCase', async () => {
    reply(
      JSON.stringify({
        Available: true,
        Languages: [{ Language: 'Python', Version: '3.12.3', WorkerCount: 4 }],
        Scripts: [{ Name: 'tenant', Language: 'Python', File: 'tenant.py', State: 'Ready', Invocations: 3 }],
      })
    );
    const s = await new ApiClient('http://x:8000', 'tok').getScripts();
    expect(call().url.pathname).toBe('/_sb/v1.0/scripts');
    expect(s.available).toBe(true);
    expect(s.languages[0]).toMatchObject({ language: 'Python', version: '3.12.3', workerCount: 4 });
    expect(s.scripts[0]).toMatchObject({ name: 'tenant', state: 'Ready', invocations: 3 });
  });

  it('reads the TLS status camelCased', async () => {
    reply('{"Active":true,"PendingHostNames":["a.example.com"],"OnDemand":{"Enabled":true,"HasGate":false},"InternalCa":{"Enabled":true,"RootSha256":"AB","RootNotAfterUtc":"2036-01-01T00:00:00Z"}}');
    const s = await new ApiClient('http://x:8000', 'tok').getTlsStatus();
    expect(call().url.pathname).toBe('/_sb/v1.0/tls');
    expect(call().init.headers.Authorization).toBe('Bearer tok');
    expect(s).toEqual({
      active: true,
      pendingHostNames: ['a.example.com'],
      onDemand: { enabled: true, hasGate: false },
      internalCa: { enabled: true, rootSha256: 'AB', rootNotAfterUtc: '2036-01-01T00:00:00Z' },
    });
  });

  it('pages the stored certificates with search, issuer, source, and ordering in the query', async () => {
    reply('{"Success":true,"MaxResults":50,"Skip":50,"TotalRecords":4000,"EndOfResults":false,"Objects":[{"Name":"*.example.com","HostNames":["*.example.com"],"Issuer":"Acme","Source":"Configured","NotAfterUtc":"2027-01-01T00:00:00Z","LastUsedUtc":null}]}');
    const r = await new ApiClient('http://x:8000', 'tok').enumerateTlsCertificates({
      page: 2,
      pageSize: 50,
      ordering: 'NameAscending',
      search: ' shop ',
      filters: { issuer: 'Internal', source: 'OnDemand' },
    });
    expect(call().url.pathname).toBe('/_sb/v1.0/tls/certificates');
    expect(Object.fromEntries(call().url.searchParams)).toEqual({
      maxResults: '50',
      skip: '50',
      ordering: 'NameAscending',
      search: 'shop',
      issuer: 'Internal',
      source: 'OnDemand',
    });
    expect(r.totalRecords).toBe(4000);
    expect(r.endOfResults).toBe(false);
    expect(r.objects[0]).toMatchObject({ name: '*.example.com', hostNames: ['*.example.com'], issuer: 'Acme', source: 'Configured', lastUsedUtc: null });
  });

  it('leaves out empty filters', async () => {
    reply('{"Success":true,"Objects":[],"TotalRecords":0}');
    await new ApiClient('http://x:8000', 'tok').enumerateTlsCertificates({ filters: { issuer: '', source: '' } });
    expect(Object.fromEntries(call().url.searchParams)).toEqual({ maxResults: '100', skip: '0' });
  });

  it('enumerates through POST /tls/certificates/enumerate with the query in a PascalCase body', async () => {
    reply('{"Success":true,"Objects":[{"Name":"a.example.com"}],"TotalRecords":1}');
    const r = await new ApiClient('http://x:8000', 'tok').enumerateTlsCertificatesByPost({
      maxResults: 10,
      continuationToken: 'tok-2',
      search: 'a',
      filters: { issuer: 'Acme', source: 'Configured' },
    });
    expect(call().url.pathname).toBe('/_sb/v1.0/tls/certificates/enumerate');
    expect(call().init.method).toBe('POST');
    expect(JSON.parse(call().init.body)).toEqual({ MaxResults: 10, ContinuationToken: 'tok-2', Search: 'a', Issuer: 'Acme', Source: 'Configured' });
    expect(r.objects).toEqual([{ name: 'a.example.com' }]);
  });

  it('URL-encodes the name to read, renew, and delete a certificate', async () => {
    reply('{"Name":"*.example.com","NotAfterUtc":"2027-01-01T00:00:00Z"}');
    const c = new ApiClient('http://x:8000', 'tok');
    expect(await c.getTlsCertificate('*.example.com')).toEqual({ name: '*.example.com', notAfterUtc: '2027-01-01T00:00:00Z' });
    await c.renewTlsCertificate('*.example.com');
    reply('', 204);
    expect(await c.deleteTlsCertificate('*.example.com')).toBeNull();
    const raw = global.fetch.mock.calls.map((args) => args[0]);
    expect(raw[0]).toBe('http://x:8000/_sb/v1.0/tls/certificates/*.example.com');
    expect(raw[1]).toBe('http://x:8000/_sb/v1.0/tls/certificates/*.example.com/renew');
    expect(global.fetch.mock.calls[1][1].method).toBe('POST');
    expect(global.fetch.mock.calls[2][1].method).toBe('DELETE');
    await c.getTlsCertificate('a b/c');
    expect(global.fetch.mock.calls[3][0]).toBe('http://x:8000/_sb/v1.0/tls/certificates/a%20b%2Fc');
  });

  it('rejects a failed renewal with the issuer reason', async () => {
    reply('{"Error":"BadGateway","Description":"The ACME order failed"}', 502);
    const err = await new ApiClient('http://x:8000', 'tok').renewTlsCertificate('a.example.com').catch((e) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect(err.status).toBe(502);
    expect(err.message).toBe('The ACME order failed');
  });

  it('downloads the root CA with the bearer token and the file name from the response', async () => {
    reply('-----BEGIN CERTIFICATE-----\n', 200, { 'content-disposition': 'attachment; filename="switchboard-root-ca.pem"' });
    const { blob, fileName } = await new ApiClient('http://x:8000', 'tok').downloadTlsRootCa();
    expect(call().url.pathname).toBe('/_sb/v1.0/tls/root-ca');
    expect(call().init.headers).toEqual({ Authorization: 'Bearer tok' });
    expect(fileName).toBe('switchboard-root-ca.pem');
    expect(blob).toBeInstanceOf(Blob);
  });

  it('rejects the root CA download with 409 when the internal CA is off', async () => {
    reply('{"Error":"Conflict","Description":"The internal CA is not enabled."}', 409);
    const err = await new ApiClient('http://x:8000', 'tok').downloadTlsRootCa().catch((e) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect(err.status).toBe(409);
    expect(err.message).toBe('The internal CA is not enabled.');
  });
});
