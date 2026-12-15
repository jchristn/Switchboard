import { describe, it, expect } from 'vitest';
import {
  SECRET_MASK,
  defaultRedactionRule,
  cleanRedactionRule,
  redactionActionsFor,
  validateRedactionRules,
  validateHistoryRedactionSettings,
  historyRedactionMarks,
  normalizeEndpointPolicies,
  buildEndpointPayload,
  normalizeOriginPolicies,
  buildOriginPayload,
  normalizeGlobalPolicies,
  buildSettingsPayload,
  validateEndpointPolicies,
  validateOriginPolicies,
  validateGlobalPolicies,
  isDnsName,
  isResolverEntry,
  LB_KEY_SOURCES,
  LB_FALLBACK_MODES,
  validateCors,
  activePolicyBadges,
  sectionSummary,
  secretState,
  generateSecret,
  isToken,
  isProtectedHeader,
  unknownTemplateVariable,
  isValidHostPattern,
  isValidCidr,
  isIpv4,
  isIpv6,
  isValidStatusCodeSet,
  isSha256Hex,
  signingKeyBytes,
  isHttpUrl,
  withDefaults,
  setIn,
  getIn,
  deepEqual,
  defaultCors,
  defaultRateLimit,
  ERROR_TEMPLATE_VARIABLES,
  DEFAULT_COMPRESSION_CONTENT_TYPES,
  validateResponseCacheSettings,
  validateAcmeSettings,
  validateAnalyticsSettings,
  isValidAnalyticsInstanceId,
  ACME_MAX_HOST_NAMES,
  isCertifiableHostName,
  validateAcmeDnsSettings,
  negotiateEncoding,
  isContentTypePattern,
  isBasicPasswordHash,
  shortPasswordHash,
  BASIC_MAX_USERS,
  FORWARD_AUTH_MAX_HEADERS,
  defaultCertificateSettings,
  normalizeCertificateSettings,
  buildCertificateSettingsPayload,
  validateCertificateSettings,
  isCertificateName,
  isCertificatePattern,
  isPermittedName,
  certificateIssuerFor,
  onDemandGateState,
} from './policies';

// Translation stub: returns "key" or "key|{json params}" so assertions can check both.
const t = (key, params) => (params ? `${key}|${JSON.stringify(params)}` : key);
const keysOf = (errors) => errors.map((e) => e.split('|')[0]);

const HEX64 = 'a'.repeat(64);
const LONG_KEY = 'k'.repeat(16);
const PW_HASH = 'pbkdf2-sha256$210000$c2FsdHNhbHRzYWx0c2FsdA==$aGFzaGhhc2hoYXNoaGFzaGhhc2hoYXNoaGFzaGhhc2g=';

describe('generic helpers', () => {
  it('withDefaults fills missing members, recurses into objects, and keeps unknown keys', () => {
    const out = withDefaults({ a: 1, nested: { x: 1, y: 2 }, list: [1] }, { nested: { y: 5, extra: true }, unknown: 'keep' });
    expect(out).toEqual({ a: 1, nested: { x: 1, y: 5, extra: true }, list: [1], unknown: 'keep' });
  });

  it('withDefaults replaces null for never-null object/array members but keeps null scalars', () => {
    const out = withDefaults({ list: [], obj: { a: 1 }, name: 'x' }, { list: null, obj: null, name: null });
    expect(out).toEqual({ list: [], obj: { a: 1 }, name: null });
  });

  it('withDefaults returns a copy of defaults for non-objects', () => {
    const d = { a: [1] };
    const out = withDefaults(d, null);
    expect(out).toEqual(d);
    expect(out.a).not.toBe(d.a);
  });

  it('setIn is immutable and creates intermediate objects', () => {
    const src = { a: { b: 1 }, c: [1, 2] };
    const out = setIn(src, 'a.d.e', 3);
    expect(out).toEqual({ a: { b: 1, d: { e: 3 } }, c: [1, 2] });
    expect(src).toEqual({ a: { b: 1 }, c: [1, 2] });
    expect(out.c).toBe(src.c);
    expect(setIn([1, 2], ['1'], 5)).toEqual([1, 5]);
  });

  it('getIn reads dotted and array paths', () => {
    expect(getIn({ a: { b: [5] } }, 'a.b.0')).toBe(5);
    expect(getIn({ a: null }, 'a.b')).toBeUndefined();
    expect(getIn({ a: 1 }, ['a'])).toBe(1);
  });

  it('deepEqual ignores key order and undefined members', () => {
    expect(deepEqual({ a: 1, b: [1, { c: 2 }] }, { b: [1, { c: 2 }], a: 1 })).toBe(true);
    expect(deepEqual({ a: 1, u: undefined }, { a: 1 })).toBe(true);
    expect(deepEqual({ a: 1 }, { a: 2 })).toBe(false);
    expect(deepEqual([1], { 0: 1 })).toBe(false);
    expect(deepEqual(null, undefined)).toBe(true);
    expect(deepEqual(null, 0)).toBe(false);
    expect(deepEqual([1, 2], [1])).toBe(false);
  });
});

describe('normalizeEndpointPolicies', () => {
  it('materializes every policy with its C# default', () => {
    const p = normalizeEndpointPolicies({ identifier: 'ep' });
    expect(p.hosts).toEqual([]);
    expect(p.matchConditions).toEqual([]);
    expect(p.headerRules).toEqual([]);
    expect(p.rateLimit).toEqual(defaultRateLimit());
    expect(p.cors).toBeNull();
    expect(p.affinity).toEqual({
      keySource: null,
      keyName: null,
      cookie: { enabled: false, name: 'sb-affinity', ttlSeconds: 0, path: '/', secure: false, httpOnly: true, sameSite: 'Lax' },
      learnFromResponseHeader: null,
      learnedTtlSeconds: 300,
      drainTimeoutMs: 30000,
      learnedOnStoreFailure: 'Balance',
      learnedOnOriginUnavailable: 'Forget',
      learnedRefreshIntervalSeconds: 0,
    });
    expect(p.authentication.apiKey).toEqual({
      enabled: false,
      headerName: 'x-api-key',
      queryParameter: null,
      keys: [],
      useCredentialStore: true,
      stripFromRequest: true,
    });
    expect(p.authentication.jwt.clockSkewSeconds).toBe(60);
    expect(p.authentication.jwt.identityClaim).toBe('sub');
    expect(p.authentication.jwt.jwksRefreshSeconds).toBe(3600);
    expect(p.authentication.invokeCallback).toBe(false);
    expect(p.ipFilter).toEqual({ enabled: false, mode: 'Allow', cidrs: [] });
    expect(p.maintenance).toEqual({ enabled: false, statusCode: 503, contentType: 'application/json', body: null, retryAfterSeconds: 0 });
    expect(p.retryPolicy.backoffMaxMs).toBe(2000);
    expect(p.retryPolicy.budgetMinRetries).toBe(3);
    expect(p.retryPolicy.budgetWindowSeconds).toBe(10);
    expect(p.retryPolicy.jitter).toBe(true);
    expect(p.timeouts).toEqual({ connectTimeoutMs: 0, responseHeadersTimeoutMs: 0, idleTimeoutMs: 0 });
    expect(p.pinningRules).toEqual([]);
  });

  it('preserves unknown fields at every level', () => {
    const p = normalizeEndpointPolicies({
      futureTopLevel: { x: 1 },
      rateLimit: { enabled: true, futureNested: 'keep' },
      authentication: { apiKey: { keys: [{ name: 'k', key: LONG_KEY, futureKeyField: 1 }] }, futureAuth: true },
      pinningRules: [{ origin: 'o', values: ['a'], futureRule: 'x' }],
    });
    expect(p.futureTopLevel).toEqual({ x: 1 });
    expect(p.rateLimit.futureNested).toBe('keep');
    expect(p.rateLimit.permitLimit).toBe(100);
    expect(p.authentication.futureAuth).toBe(true);
    expect(p.authentication.apiKey.keys[0]).toEqual({ name: 'k', key: LONG_KEY, keySha256: null, active: true, futureKeyField: 1 });
    expect(p.pinningRules[0]).toMatchObject({ origin: 'o', values: ['a'], futureRule: 'x', enabled: true, fallback: 'Pool', keySource: 'Header' });
  });

  it('fills CORS defaults only when the endpoint has its own policy', () => {
    expect(normalizeEndpointPolicies({ cors: null }).cors).toBeNull();
    expect(normalizeEndpointPolicies({ cors: { enabled: true } }).cors).toEqual({ ...defaultCors(), enabled: true });
  });

  it('does not mutate its input', () => {
    const src = { rateLimit: { enabled: true } };
    normalizeEndpointPolicies(src);
    expect(src).toEqual({ rateLimit: { enabled: true } });
  });
});

describe('buildEndpointPayload', () => {
  const server = {
    guid: 'g-1',
    identifier: 'ep',
    name: 'Endpoint',
    timeoutMs: 1000,
    createdUtc: '2026-01-01T00:00:00Z',
    unknownServerField: { nested: [1, 2] },
    hosts: ['api.example.com'],
    rateLimit: { enabled: true, permitLimit: 10, windowSeconds: 1, burst: 0, keySource: 'Header', keyName: 'x-tenant', includeHeaders: false, effectiveBurst: 10 },
    authentication: {
      apiKey: { enabled: true, headerName: 'x-api-key', keys: [{ name: 'a', key: LONG_KEY, keySha256: null, active: true }] },
      jwt: { enabled: false, requiredClaims: { role: 'admin' }, forwardClaims: { sub: 'x-user-id' } },
      invokeCallback: true,
      anyBuiltInEnabled: true,
    },
  };

  it('round-trips the whole object, including unknown fields', () => {
    const payload = buildEndpointPayload({ ...normalizeEndpointPolicies(server), routes: [{ id: 1 }] });
    expect(payload.guid).toBe('g-1');
    expect(payload.createdUtc).toBe('2026-01-01T00:00:00Z');
    expect(payload.unknownServerField).toEqual({ nested: [1, 2] });
    expect(payload.hosts).toEqual(['api.example.com']);
    expect(payload.rateLimit).toMatchObject({ enabled: true, permitLimit: 10, keyName: 'x-tenant', includeHeaders: false });
    expect(payload.authentication.jwt.requiredClaims).toEqual({ role: 'admin' });
    expect(payload.authentication.jwt.forwardClaims).toEqual({ sub: 'x-user-id' });
    expect(payload.authentication.invokeCallback).toBe(true);
  });

  it('drops client-only and server-computed members', () => {
    const payload = buildEndpointPayload({ ...server, routes: [{ id: 1 }] });
    expect(payload.routes).toBeUndefined();
    expect(payload.rateLimit.effectiveBurst).toBeUndefined();
    expect(payload.authentication.anyBuiltInEnabled).toBeUndefined();
  });

  it('coerces blank or invalid numbers to the defaults', () => {
    const payload = buildEndpointPayload({
      rateLimit: { permitLimit: '', windowSeconds: 'abc', burst: 7.9 },
      cors: { enabled: true, maxAgeSeconds: '' },
      retryPolicy: { backoffMaxMs: '' },
      timeouts: { idleTimeoutMs: '' },
      affinity: { cookie: { ttlSeconds: '' } },
      maintenance: { statusCode: '' },
      authentication: { jwt: { clockSkewSeconds: '' } },
    });
    expect(payload.rateLimit.permitLimit).toBe(100);
    expect(payload.rateLimit.windowSeconds).toBe(60);
    expect(payload.rateLimit.burst).toBe(7);
    expect(payload.cors.maxAgeSeconds).toBe(600);
    expect(payload.retryPolicy.backoffMaxMs).toBe(2000);
    expect(payload.timeouts.idleTimeoutMs).toBe(0);
    expect(payload.affinity.cookie.ttlSeconds).toBe(0);
    expect(payload.maintenance.statusCode).toBe(503);
    expect(payload.authentication.jwt.clockSkewSeconds).toBe(60);
  });

  it('keeps CORS null (inherit) when the endpoint has no policy', () => {
    expect(buildEndpointPayload({ cors: null }).cors).toBeNull();
    expect(buildEndpointPayload({}).cors).toBeNull();
  });

  it('turns blank optional strings into null', () => {
    const payload = buildEndpointPayload({
      rateLimit: { keyName: '  ' },
      affinity: { keySource: '', keyName: '' },
      authentication: {
        apiKey: { queryParameter: '', keys: [{ name: '', key: '', keySha256: '' }] },
        jwt: { jwksUrl: ' ', signingKey: '', identityClaim: '' },
      },
      maintenance: { body: '' },
      pinningRules: [{ name: '', keyName: '', origin: 'o', values: ['v'] }],
    });
    expect(payload.rateLimit.keyName).toBeNull();
    expect(payload.affinity.keySource).toBeNull();
    expect(payload.affinity.keyName).toBeNull();
    expect(payload.authentication.apiKey.queryParameter).toBeNull();
    expect(payload.authentication.apiKey.keys[0]).toEqual({ name: 'api-key', key: null, keySha256: null, active: true });
    expect(payload.authentication.jwt.jwksUrl).toBeNull();
    expect(payload.authentication.jwt.signingKey).toBeNull();
    expect(payload.authentication.jwt.identityClaim).toBe('sub');
    expect(payload.maintenance.body).toBeNull();
    expect(payload.pinningRules[0].name).toBeNull();
    expect(payload.pinningRules[0].keyName).toBeNull();
  });

  it('trims hosts and drops empty ones; normalizes retry codes to numbers', () => {
    const payload = buildEndpointPayload({ hosts: [' a.example.com ', '', '  '], retryPolicy: { retryOnStatusCodes: ['502', 503, 'x'] } });
    expect(payload.hosts).toEqual(['a.example.com']);
    expect(payload.retryPolicy.retryOnStatusCodes).toEqual([502, 503]);
  });

  it('sends null values for valueless operators and Remove actions', () => {
    const payload = buildEndpointPayload({
      matchConditions: [
        { source: 'Header', name: ' x-a ', operator: 'Present', value: '' },
        { source: 'Query', name: 'q', operator: 'Equals', value: null },
      ],
      headerRules: [
        { phase: 'Response', action: 'Remove', name: 'x-sb-origin-id', value: '' },
        { phase: 'Request', action: 'Set', name: 'x-b', value: null },
      ],
    });
    expect(payload.matchConditions[0]).toMatchObject({ name: 'x-a', value: null });
    expect(payload.matchConditions[1].value).toBe('');
    expect(payload.headerRules[0].value).toBeNull();
    expect(payload.headerRules[1].value).toBe('');
  });

  it('preserves maintenance body whitespace', () => {
    expect(buildEndpointPayload({ maintenance: { body: '  {"a":1}\n' } }).maintenance.body).toBe('  {"a":1}\n');
  });
});

describe('Basic and forward authentication normalization', () => {
  it('fills defaults', () => {
    const a = normalizeEndpointPolicies({}).authentication;
    expect(a.basic).toEqual({ enabled: false, realm: 'Switchboard', users: [], stripFromRequest: true });
    expect(a.forwardAuth).toMatchObject({
      enabled: false,
      method: 'GET',
      requestHeaders: ['Authorization', 'Cookie'],
      responseHeaders: [],
      timeoutMs: 5000,
      cacheTtlSeconds: 0,
      cacheMaxEntries: 10000,
      tls: { validateCertificate: true },
    });
    const users = normalizeEndpointPolicies({ authentication: { basic: { users: [{ username: 'a' }] } } }).authentication.basic.users;
    expect(users).toEqual([{ username: 'a', passwordHash: '', active: true }]);
  });

  it('builds the payload: trims, uppercases the method, nulls blanks, defaults the realm', () => {
    const payload = buildEndpointPayload({
      identifier: 'ep',
      authentication: {
        basic: { enabled: true, realm: '  ', users: [{ username: ' alice ', passwordHash: ` ${PW_HASH} `, active: false }] },
        forwardAuth: {
          enabled: true,
          url: ' https://auth.internal/verify ',
          method: 'post',
          requestHeaders: [' Authorization ', ''],
          responseHeaders: ['Remote-User'],
          identityHeader: '',
          cacheKeyHeader: ' ',
          cacheKeyCookie: 'session',
          timeoutMs: '',
          cacheTtlSeconds: '30',
          tls: { serverName: '', clientCertificateFile: '/c.pem' },
        },
      },
    });
    expect(payload.authentication.basic).toEqual({ enabled: true, realm: 'Switchboard', users: [{ username: 'alice', passwordHash: PW_HASH, active: false }], stripFromRequest: true });
    expect(payload.authentication.forwardAuth).toMatchObject({
      enabled: true,
      url: 'https://auth.internal/verify',
      method: 'POST',
      requestHeaders: ['Authorization'],
      responseHeaders: ['Remote-User'],
      identityHeader: null,
      cacheKeyHeader: null,
      cacheKeyCookie: 'session',
      timeoutMs: 5000,
      cacheTtlSeconds: 30,
      cacheMaxEntries: 10000,
      tls: { validateCertificate: true, trustedCaCertificateFile: null, serverName: null, clientCertificateFile: '/c.pem', clientKeyFile: null },
    });
  });
});

describe('validation primitives', () => {
  it('isToken mirrors RFC 7230 token rules', () => {
    expect(isToken('x-api-key')).toBe(true);
    expect(isToken("!#$%&'*+-.^_`|~")).toBe(true);
    ['', null, 'a b', 'a:b', 'a/b', 'a{b', 'é', 'a\tb', '(x)'].forEach((v) => expect(isToken(v)).toBe(false));
  });

  it('isProtectedHeader flags hop-by-hop/framing headers case-insensitively', () => {
    expect(isProtectedHeader('Connection')).toBe(true);
    expect(isProtectedHeader(' content-length ')).toBe(true);
    expect(isProtectedHeader('Transfer-Encoding')).toBe(true);
    expect(isProtectedHeader('')).toBe(true);
    expect(isProtectedHeader('x-custom')).toBe(false);
  });

  it('unknownTemplateVariable accepts known and prefixed variables', () => {
    expect(unknownTemplateVariable('{client_ip} {CLIENT_IP} {timestamp} {header:X-A} {query:q} {cookie:c} {route:id} {route.id}')).toBeNull();
    expect(unknownTemplateVariable(null)).toBeNull();
    expect(unknownTemplateVariable('{} plain {unclosed')).toBeNull();
    expect(unknownTemplateVariable('{nope}')).toBe('nope');
    expect(unknownTemplateVariable('{header:}')).toBe('header:');
    expect(unknownTemplateVariable('{bogus:x}')).toBe('bogus:x');
    expect(unknownTemplateVariable('{ "a": 1 }')).toBeNull();
    expect(unknownTemplateVariable('{"a":{"b":"{path}"}}')).toBeNull();
  });

  it('unknownTemplateVariable honors an explicit variable set', () => {
    expect(unknownTemplateVariable('{status} {Message}', ERROR_TEMPLATE_VARIABLES)).toBeNull();
    expect(unknownTemplateVariable('{client_ip}', ERROR_TEMPLATE_VARIABLES)).toBe('client_ip');
  });

  it('isValidHostPattern accepts exact, wildcard, IP, and port forms', () => {
    ['*', 'api.example.com', '*.example.com', 'localhost', 'api.example.com:8443', '10.0.0.1', '[::1]', 'API.Example.COM'].forEach((h) =>
      expect(isValidHostPattern(h)).toBe(true)
    );
    ['', ' ', null, '*.', 'a*.example.com', 'api.example.com/x', 'a b', '*.*.example.com', '-bad.example.com', '[zz]'].forEach((h) =>
      expect(isValidHostPattern(h)).toBe(false)
    );
  });

  it('isIpv4 / isIpv6', () => {
    expect(isIpv4('192.168.1.1')).toBe(true);
    expect(isIpv4('256.1.1.1')).toBe(false);
    expect(isIpv4('1.2.3')).toBe(false);
    expect(isIpv6('::1')).toBe(true);
    expect(isIpv6('2001:db8::')).toBe(true);
    expect(isIpv6('2001:0db8:0000:0000:0000:0000:0000:0001')).toBe(true);
    expect(isIpv6('::ffff:192.168.0.1')).toBe(true);
    expect(isIpv6('1::2::3')).toBe(false);
    expect(isIpv6('12345::')).toBe(false);
    expect(isIpv6('1:2:3')).toBe(false);
    expect(isIpv6('abc')).toBe(false);
  });

  it('isValidCidr accepts addresses and ranges within the prefix bounds', () => {
    ['10.0.0.0/8', '192.168.1.10', '0.0.0.0/0', '10.0.0.0/32', '::1', '2001:db8::/32', '::/0', 'fe80::/128'].forEach((c) =>
      expect(isValidCidr(c)).toBe(true)
    );
    ['', null, '10.0.0.0/33', '::/129', '10.0.0.0/', '10.0.0.0/x', 'example.com', '10.0.0/8'].forEach((c) => expect(isValidCidr(c)).toBe(false));
  });

  it('isValidStatusCodeSet mirrors StatusCodeSet.TryParse', () => {
    ['200', '200-299', '200-299,301', ' 200 , 204 ', '100-599'].forEach((v) => expect(isValidStatusCodeSet(v)).toBe(true));
    ['', ' ', ',', '99', '600', '200-', '299-200', 'abc', '2xx'].forEach((v) => expect(isValidStatusCodeSet(v)).toBe(false));
  });

  it('isSha256Hex requires 64 hex characters', () => {
    expect(isSha256Hex(HEX64)).toBe(true);
    expect(isSha256Hex('A'.repeat(64))).toBe(true);
    expect(isSha256Hex('a'.repeat(63))).toBe(false);
    expect(isSha256Hex('g'.repeat(64))).toBe(false);
    expect(isSha256Hex(null)).toBe(false);
  });

  it('signingKeyBytes counts UTF-8 bytes or decoded base64', () => {
    expect(signingKeyBytes('a'.repeat(32))).toBe(32);
    expect(signingKeyBytes('é')).toBe(2);
    expect(signingKeyBytes(`base64:${btoa('x'.repeat(32))}`)).toBe(32);
    expect(signingKeyBytes('BASE64:AAAA')).toBe(3);
    expect(signingKeyBytes('base64:not base64!')).toBeNull();
    expect(signingKeyBytes('')).toBeNull();
  });

  it('isHttpUrl', () => {
    expect(isHttpUrl('https://x.example.com/jwks')).toBe(true);
    expect(isHttpUrl('http://localhost:8080')).toBe(true);
    expect(isHttpUrl('ftp://x')).toBe(false);
    expect(isHttpUrl('/relative')).toBe(false);
  });
});

describe('validateEndpointPolicies', () => {
  it('returns no errors for the defaults', () => {
    expect(validateEndpointPolicies({ identifier: 'ep' }, t)).toEqual([]);
  });

  it('flags invalid hosts', () => {
    expect(keysOf(validateEndpointPolicies({ hosts: ['ok.example.com', 'bad host'] }, t))).toEqual(['policies.v.invalidHost']);
  });

  it('match conditions: name, header token, required value', () => {
    const errors = validateEndpointPolicies(
      {
        matchConditions: [
          { source: 'Header', name: '', operator: 'Equals', value: 'x' },
          { source: 'Header', name: 'bad name', operator: 'Equals', value: 'x' },
          { source: 'Query', name: 'bad name', operator: 'Equals', value: 'x' },
          { source: 'Cookie', name: 'c', operator: 'Prefix', value: '' },
          { source: 'Header', name: 'x-a', operator: 'Present', value: null },
          { source: 'Header', name: 'x-a', operator: 'Absent' },
          { source: 'Header', name: 'x-a', operator: 'Regex', value: '(?i)^abc$' },
        ],
      },
      t
    );
    expect(keysOf(errors)).toEqual(['policies.v.matchName', 'policies.v.matchHeaderName', 'policies.v.matchValue']);
    expect(errors[2]).toContain('"op":"Prefix"');
    expect(errors[2]).toContain('"n":4');
  });

  it('header rules: token, protected, template variables, line breaks', () => {
    const errors = validateEndpointPolicies(
      {
        headerRules: [
          { phase: 'Request', action: 'Set', name: 'x-ok', value: '{client_ip} {header:x-a}' },
          { phase: 'Request', action: 'Set', name: 'bad name', value: '' },
          { phase: 'Request', action: 'Add', name: 'Content-Length', value: '1' },
          { phase: 'Response', action: 'Set', name: 'x-a', value: '{bogus}' },
          { phase: 'Response', action: 'Remove', name: 'x-b', value: '{bogus}' },
          { phase: 'Request', action: 'Set', name: 'x-c', value: 'a\nb' },
        ],
      },
      t
    );
    expect(keysOf(errors)).toEqual([
      'policies.v.headerName',
      'policies.v.headerProtected',
      'policies.v.headerTemplate',
      'policies.v.headerLineBreak',
    ]);
    expect(errors[2]).toContain('"variable":"bogus"');
  });

  it('rate limit: key names required for named sources, token for header/cookie, ranges', () => {
    expect(keysOf(validateEndpointPolicies({ rateLimit: { keySource: 'Header', keyName: '' } }, t))).toEqual(['policies.v.keyNameRequired']);
    expect(keysOf(validateEndpointPolicies({ rateLimit: { keySource: 'Cookie', keyName: 'bad name' } }, t))).toEqual(['policies.v.keyNameInvalid']);
    expect(validateEndpointPolicies({ rateLimit: { keySource: 'Query', keyName: 'any name ok' } }, t)).toEqual([]);
    expect(validateEndpointPolicies({ rateLimit: { keySource: 'RouteParameter', keyName: 'id' } }, t)).toEqual([]);
    ['ClientIp', 'AuthIdentity', 'Global'].forEach((s) => expect(validateEndpointPolicies({ rateLimit: { keySource: s } }, t)).toEqual([]));
    const ranges = validateEndpointPolicies({ rateLimit: { permitLimit: 0, windowSeconds: 86401, burst: -1 } }, t);
    expect(keysOf(ranges)).toEqual(['policies.v.range', 'policies.v.range', 'policies.v.range']);
    expect(validateEndpointPolicies({ rateLimit: { permitLimit: 1000000, windowSeconds: 86400, burst: 0 } }, t)).toEqual([]);
    expect(validateEndpointPolicies({ rateLimit: { permitLimit: '' } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ rateLimit: { permitLimit: 1.5 } }, t))).toEqual(['policies.v.range']);
  });

  it('CORS: credentials with star, scheme, wildcard', () => {
    const errors = validateEndpointPolicies(
      { cors: { enabled: true, allowCredentials: true, allowedOrigins: ['*', 'app.example.com', 'https://*.*.example.com', 'https://a*b.example.com', 'https://*.example.com'] } },
      t
    );
    expect(keysOf(errors)).toEqual([
      'policies.v.corsCredentialsStar',
      'policies.v.corsOriginScheme',
      'policies.v.corsOriginWildcard',
      'policies.v.corsOriginWildcard',
    ]);
    expect(validateCors(null, t)).toEqual([]);
    expect(keysOf(validateCors({ maxAgeSeconds: 86401 }, t))).toEqual(['policies.v.range']);
  });

  it('affinity: key source name and cookie name', () => {
    expect(keysOf(validateEndpointPolicies({ affinity: { keySource: 'Header', keyName: null } }, t))).toEqual(['policies.v.keyNameRequired']);
    expect(validateEndpointPolicies({ affinity: { keySource: null, keyName: null } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ affinity: { cookie: { enabled: true, name: 'bad name' } } }, t))).toEqual(['policies.v.cookieName']);
    expect(validateEndpointPolicies({ affinity: { cookie: { enabled: false, name: 'bad name' } } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ affinity: { cookie: { ttlSeconds: 31536001 } } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ affinity: { learnFromResponseHeader: 'bad header' } }, t))).toEqual(['policies.v.learnHeader']);
    expect(keysOf(validateEndpointPolicies({ affinity: { learnFromResponseHeader: 'Mcp-Session-Id', learnedTtlSeconds: 0 } }, t))).toEqual(['policies.v.range']);
    expect(validateEndpointPolicies({ affinity: { learnFromResponseHeader: 'Mcp-Session-Id' } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ affinity: { drainTimeoutMs: 3600001 } }, t))).toEqual(['policies.v.range']);
    expect(validateEndpointPolicies({ affinity: { drainTimeoutMs: 0 } }, t)).toEqual([]);
  });

  it('affinity: learned refresh interval must stay under half the learned entry lifetime (7.2.0)', () => {
    const ok = { learnFromResponseHeader: 'Mcp-Session-Id', learnedTtlSeconds: 300 };
    expect(validateEndpointPolicies({ affinity: { ...ok, learnedRefreshIntervalSeconds: 149 } }, t)).toEqual([]);
    expect(validateEndpointPolicies({ affinity: { ...ok, learnedRefreshIntervalSeconds: 0 } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ affinity: { ...ok, learnedRefreshIntervalSeconds: 150 } }, t))).toEqual(['policies.v.learnedRefreshInterval']);
    expect(keysOf(validateEndpointPolicies({ affinity: { ...ok, learnedRefreshIntervalSeconds: 302401 } }, t))).toEqual([
      'policies.v.range',
      'policies.v.learnedRefreshInterval',
    ]);
    expect(validateEndpointPolicies({ affinity: { learnedOnStoreFailure: 'Reject503', learnedOnOriginUnavailable: 'Keep' } }, t)).toEqual([]);
  });

  it('API key authentication rules', () => {
    const errors = validateEndpointPolicies(
      {
        authentication: {
          apiKey: {
            enabled: true,
            headerName: 'bad header',
            keys: [
              { name: 'none' },
              { name: 'badhash', keySha256: 'xyz' },
              { name: 'short', key: 'short' },
              { name: 'ok', key: LONG_KEY },
              { name: 'okhash', keySha256: HEX64 },
            ],
          },
        },
      },
      t
    );
    expect(keysOf(errors)).toEqual(['policies.v.apiKeyHeader', 'policies.v.apiKeyMissing', 'policies.v.apiKeyHash', 'policies.v.apiKeyShort']);
    expect(keysOf(validateEndpointPolicies({ authentication: { apiKey: { enabled: true, keys: [], useCredentialStore: false } } }, t))).toEqual([
      'policies.v.apiKeyNoSource',
    ]);
    expect(validateEndpointPolicies({ authentication: { apiKey: { enabled: true, keys: [], useCredentialStore: true } } }, t)).toEqual([]);
    // Disabled API key auth is not validated.
    expect(validateEndpointPolicies({ authentication: { apiKey: { enabled: false, headerName: 'bad header' } } }, t)).toEqual([]);
  });

  it('JWT authentication rules', () => {
    const jwt = (j) => validateEndpointPolicies({ authentication: { jwt: { enabled: true, ...j } } }, t);
    expect(keysOf(jwt({}))).toEqual(['policies.v.jwtKeyMissing']);
    expect(keysOf(jwt({ jwksUrl: 'not a url' }))).toEqual(['policies.v.jwtJwksUrl']);
    expect(jwt({ jwksUrl: 'https://issuer.example.com/jwks' })).toEqual([]);
    expect(keysOf(jwt({ signingKey: 'short' }))).toEqual(['policies.v.jwtSigningKeyShort']);
    expect(keysOf(jwt({ signingKey: 'base64:%%%' }))).toEqual(['policies.v.jwtSigningKeyBase64']);
    expect(jwt({ signingKey: 'x'.repeat(32) })).toEqual([]);
    expect(keysOf(jwt({ signingKey: 'x'.repeat(32), allowedAlgorithms: ['HS256', 'None'] }))).toEqual(['policies.v.jwtAlgNone']);
    expect(keysOf(jwt({ signingKey: 'x'.repeat(32), forwardClaims: { sub: 'x-user', role: 'bad header', a: 'connection' } }))).toEqual([
      'policies.v.jwtForwardHeader',
      'policies.v.jwtForwardHeader',
    ]);
    expect(keysOf(jwt({ signingKey: 'x'.repeat(32), clockSkewSeconds: 3601, jwksRefreshSeconds: 29 }))).toEqual(['policies.v.range', 'policies.v.range']);
    expect(validateEndpointPolicies({ authentication: { jwt: { enabled: false } } }, t)).toEqual([]);
  });

  it('HTTP Basic authentication rules', () => {
    const basic = (b) => validateEndpointPolicies({ authentication: { basic: { enabled: true, ...b } } }, t);
    const user = (u) => ({ username: 'alice', passwordHash: PW_HASH, active: true, ...u });
    expect(keysOf(basic({}))).toEqual(['policies.v.basicNoUsers']);
    expect(basic({ users: [user()] })).toEqual([]);
    expect(keysOf(basic({ users: [user()], realm: 'r'.repeat(129) }))).toEqual(['policies.v.basicRealmLong']);
    expect(keysOf(basic({ users: [user()], realm: 'say "hi"' }))).toEqual(['policies.v.basicRealmChars']);
    expect(keysOf(basic({ users: [user()], realm: 'back\\slash' }))).toEqual(['policies.v.basicRealmChars']);
    expect(keysOf(basic({ users: [user({ username: ' ' })] }))).toEqual(['policies.v.basicUsername']);
    expect(keysOf(basic({ users: [user({ username: 'a:b' })] }))).toEqual(['policies.v.basicUsernameChars']);
    expect(keysOf(basic({ users: [user({ username: 'x'.repeat(257) })] }))).toEqual(['policies.v.basicUsernameChars']);
    expect(basic({ users: [user(), user()] })).toEqual(['policies.v.basicUsernameDuplicate|{"n":2,"name":"alice"}']);
    // Usernames are case-sensitive, as on the server.
    expect(basic({ users: [user(), user({ username: 'Alice' })] })).toEqual([]);
    expect(basic({ users: [user({ passwordHash: '' })] })).toEqual(['policies.v.basicHashMissing|{"n":1}']);
    expect(basic({ users: [user({ passwordHash: 'hunter2hunter2' })] })).toEqual(['policies.v.basicHashFormat|{"n":1}']);
    const many = Array.from({ length: BASIC_MAX_USERS + 1 }, (_, i) => user({ username: `u${i}` }));
    expect(keysOf(basic({ users: many }))).toEqual(['policies.v.basicTooMany']);
    // Disabled Basic auth is not validated.
    expect(validateEndpointPolicies({ authentication: { basic: { enabled: false, users: [user({ passwordHash: '' })] } } }, t)).toEqual([]);
  });

  it('forward authentication rules', () => {
    const fa = (f) => validateEndpointPolicies({ authentication: { forwardAuth: { enabled: true, url: 'http://auth.internal/verify', ...f } } }, t);
    expect(fa({})).toEqual([]);
    expect(keysOf(fa({ url: '' }))).toEqual(['policies.v.forwardAuthUrlMissing']);
    expect(keysOf(fa({ url: 'auth.internal/verify' }))).toEqual(['policies.v.forwardAuthUrl']);
    expect(keysOf(fa({ url: 'ftp://auth.internal/' }))).toEqual(['policies.v.forwardAuthUrl']);
    expect(keysOf(fa({ url: 'https://user:pw@auth.internal/' }))).toEqual(['policies.v.forwardAuthUrl']);
    expect(fa({ method: 'head' })).toEqual([]);
    expect(keysOf(fa({ method: 'PUT' }))).toEqual(['policies.v.forwardAuthMethod']);
    expect(keysOf(fa({ requestHeaders: ['Authorization', 'bad header'] }))).toEqual(['policies.v.forwardAuthRequestHeader']);
    expect(keysOf(fa({ responseHeaders: ['Remote-User', 'bad header', 'Connection', 'Host', 'Content-Length'] }))).toEqual([
      'policies.v.forwardAuthResponseHeader',
      'policies.v.forwardAuthResponseProtected',
      'policies.v.forwardAuthResponseProtected',
      'policies.v.forwardAuthResponseProtected',
    ]);
    const tooMany = Array.from({ length: FORWARD_AUTH_MAX_HEADERS + 1 }, (_, i) => `x-h${i}`);
    expect(keysOf(fa({ requestHeaders: tooMany }))).toEqual(['policies.v.forwardAuthTooManyHeaders']);
    expect(keysOf(fa({ identityHeader: 'bad header', cacheKeyHeader: 'a b', cacheKeyCookie: 'c;d', cacheTtlSeconds: 10 }))).toEqual([
      'policies.v.forwardAuthIdentityHeader',
      'policies.v.forwardAuthCacheKeyHeader',
      'policies.v.forwardAuthCacheKeyCookie',
    ]);
    // A cache lifetime needs something to key the cache on.
    expect(keysOf(fa({ cacheTtlSeconds: 30 }))).toEqual(['policies.v.forwardAuthCacheKey']);
    expect(fa({ cacheTtlSeconds: 30, cacheKeyCookie: 'session' })).toEqual([]);
    expect(keysOf(fa({ timeoutMs: 99, cacheTtlSeconds: 3601, cacheKeyHeader: 'Authorization', cacheMaxEntries: 0 }))).toEqual([
      'policies.v.range',
      'policies.v.range',
      'policies.v.range',
    ]);
    expect(keysOf(fa({ tls: { serverName: 'bad name' } }))).toEqual(['policies.v.forwardAuthTlsServerName']);
    expect(keysOf(fa({ tls: { clientKeyFile: '/k.pem' } }))).toEqual(['policies.v.forwardAuthTlsClientKey']);
    expect(fa({ tls: { clientKeyFile: '/k.pem', clientCertificateFile: '/c.pem', serverName: 'auth.example.com' } })).toEqual([]);
    expect(validateEndpointPolicies({ authentication: { forwardAuth: { enabled: false, url: '' } } }, t)).toEqual([]);
  });

  it('password hash helpers', () => {
    expect(isBasicPasswordHash(PW_HASH)).toBe(true);
    expect(isBasicPasswordHash('pbkdf2-sha1$210000$c2FsdA==$aGFzaA==')).toBe(false);
    expect(isBasicPasswordHash('pbkdf2-sha256$abc$c2FsdA==$aGFzaA==')).toBe(false);
    expect(isBasicPasswordHash('pbkdf2-sha256$0$c2FsdA==$aGFzaA==')).toBe(false);
    expect(isBasicPasswordHash('pbkdf2-sha256$1000$c2Fsd$aGFzaA==')).toBe(false);
    expect(isBasicPasswordHash('pbkdf2-sha256$1000$$aGFzaA==')).toBe(false);
    expect(isBasicPasswordHash(null)).toBe(false);
    expect(shortPasswordHash(PW_HASH)).toBe('pbkdf2-sha256$210000$…aGFzaGhh');
    expect(shortPasswordHash('nope')).toBe('');
  });

  it('IP filter entries', () => {
    expect(keysOf(validateEndpointPolicies({ ipFilter: { cidrs: ['10.0.0.0/8', '::1', 'nope'] } }, t))).toEqual(['policies.v.cidr']);
  });

  it('maintenance template and ranges', () => {
    // JSON structure braces are literal; only {name} spans without quotes/whitespace are variables.
    expect(validateEndpointPolicies({ maintenance: { body: '{"id":"{request_id}","at":"{timestamp}"}' } }, t)).toEqual([]);
    expect(validateEndpointPolicies({ maintenance: { body: '{"id":"{nope}"}' } }, t)).toEqual(['policies.v.maintenanceTemplate|{"variable":"nope"}']);
    expect(validateEndpointPolicies({ maintenance: { body: 'down for {path}' } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ maintenance: { body: 'x {nope}' } }, t))).toEqual(['policies.v.maintenanceTemplate']);
    expect(keysOf(validateEndpointPolicies({ maintenance: { statusCode: 199, retryAfterSeconds: 86401 } }, t))).toEqual(['policies.v.range', 'policies.v.range']);
  });

  it('retry codes, backoff ordering, and ranges', () => {
    expect(keysOf(validateEndpointPolicies({ retryPolicy: { retryOnStatusCodes: [502, 99, 600] } }, t))).toEqual(['policies.v.retryCode', 'policies.v.retryCode']);
    expect(keysOf(validateEndpointPolicies({ retryPolicy: { backoffBaseMs: 500, backoffMaxMs: 100 } }, t))).toEqual(['policies.v.retryBackoff']);
    expect(validateEndpointPolicies({ retryPolicy: { backoffBaseMs: 500, backoffMaxMs: 0 } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ retryPolicy: { budgetPercent: 101, budgetWindowSeconds: 0 } }, t))).toEqual(['policies.v.range', 'policies.v.range']);
  });

  it('timeout ranges', () => {
    expect(keysOf(validateEndpointPolicies({ timeouts: { connectTimeoutMs: 600001, responseHeadersTimeoutMs: -1, idleTimeoutMs: 3600000 } }, t))).toEqual([
      'policies.v.range',
      'policies.v.range',
    ]);
  });

  it('pinning rules: key source, values, origin, and bound origins', () => {
    const rules = [
      { keySource: 'Global', values: ['a'], origin: 'o1' },
      { keySource: 'Header', keyName: '', values: ['a'], origin: 'o1' },
      { keySource: 'Header', keyName: 'x-tenant', values: [], origin: 'o1' },
      { keySource: 'Header', keyName: 'x-tenant', values: ['a', ''], origin: 'o1' },
      { keySource: 'AuthIdentity', values: ['a'], origin: '' },
      { keySource: 'AuthIdentity', values: ['a'], origin: 'o2' },
    ];
    expect(keysOf(validateEndpointPolicies({ pinningRules: rules }, t, ['o1']))).toEqual([
      'policies.v.keyNameInvalid',
      'policies.v.keyNameRequired',
      'policies.v.pinningValues',
      'policies.v.pinningValues',
      'policies.v.pinningOrigin',
      'policies.v.pinningNotBound',
    ]);
    // With unknown bindings (create), any origin is accepted.
    expect(validateEndpointPolicies({ pinningRules: [{ keySource: 'ClientIp', values: ['a'], origin: 'anything' }] }, t, null)).toEqual([]);
  });
});

describe('origin policies', () => {
  it('normalizes defaults and preserves unknown fields', () => {
    const p = normalizeOriginPolicies({ identifier: 'o', extra: 1, healthCheckRules: { bodyContains: 'ok', future: true } });
    expect(p.extra).toBe(1);
    expect(p.healthCheckRules).toEqual({ expectedStatusCodes: null, bodyContains: 'ok', headers: {}, hostHeader: null, port: 0, timeoutMs: 1000, future: true });
    expect(p.connection).toEqual({ dnsRefreshSeconds: 300, idleConnectionSeconds: 90, maxConnections: 0, protocol: 'Http11', protocolFallback: true, tls: { validateCertificate: true, trustedCaCertificateFile: null, serverName: null, clientCertificateFile: null, clientKeyFile: null } });
  });

  it('builds a payload with blank strings nulled and numbers coerced', () => {
    const p = buildOriginPayload({
      healthCheckRules: { expectedStatusCodes: '', bodyContains: '', hostHeader: ' ', port: '', timeoutMs: 'x', headers: { 'X-Probe': '1' } },
      connection: { dnsRefreshSeconds: '', idleConnectionSeconds: 5, maxConnections: '' },
    });
    expect(p.healthCheckRules).toEqual({ expectedStatusCodes: null, bodyContains: null, headers: { 'X-Probe': '1' }, hostHeader: null, port: 0, timeoutMs: 1000 });
    expect(p.connection).toEqual({ dnsRefreshSeconds: 300, idleConnectionSeconds: 5, maxConnections: 0, protocol: 'Http11', protocolFallback: true, tls: { validateCertificate: true, trustedCaCertificateFile: null, serverName: null, clientCertificateFile: null, clientKeyFile: null } });
  });

  it('builds origin TLS settings with blank file names nulled and validation on unless turned off', () => {
    const tls = buildOriginPayload({
      ssl: true,
      connection: { tls: { validateCertificate: undefined, trustedCaCertificateFile: ' /certs/ca.pem ', serverName: '', clientCertificateFile: '/c.pem', clientKeyFile: ' ' } },
    }).connection.tls;
    expect(tls).toEqual({ validateCertificate: true, trustedCaCertificateFile: '/certs/ca.pem', serverName: null, clientCertificateFile: '/c.pem', clientKeyFile: null });
    expect(buildOriginPayload({ connection: { tls: { validateCertificate: false } } }).connection.tls.validateCertificate).toBe(false);
    expect(normalizeOriginPolicies({ connection: { tls: null } }).connection.tls).toEqual({ validateCertificate: true, trustedCaCertificateFile: null, serverName: null, clientCertificateFile: null, clientKeyFile: null });
  });

  it('validates the origin TLS server name and a key without a certificate', () => {
    expect(validateOriginPolicies({ ssl: true, connection: { tls: { serverName: 'api.internal', clientCertificateFile: '/c.pem', clientKeyFile: '/c.key' } } }, t)).toEqual([]);
    expect(keysOf(validateOriginPolicies({ ssl: true, connection: { tls: { serverName: 'https://api' } } }, t))).toEqual(['policies.v.tlsServerName']);
    expect(keysOf(validateOriginPolicies({ ssl: true, connection: { tls: { serverName: 'a b' } } }, t))).toEqual(['policies.v.tlsServerName']);
    expect(keysOf(validateOriginPolicies({ ssl: true, connection: { tls: { clientKeyFile: '/c.key' } } }, t))).toEqual(['policies.v.tlsKeyWithoutCert']);
  });

  it('validates status codes, probe headers, host header, and ranges', () => {
    expect(validateOriginPolicies({}, t)).toEqual([]);
    expect(keysOf(validateOriginPolicies({ ssl: false, connection: { protocol: 'Http3' } }, t))).toEqual(['policies.v.http3NeedsSsl']);
    expect(validateOriginPolicies({ ssl: true, connection: { protocol: 'Http3' } }, t)).toEqual([]);
    expect(validateOriginPolicies({ ssl: false, connection: { protocol: 'Http2' } }, t)).toEqual([]);
    expect(buildOriginPayload({ connection: { protocol: 'Bogus', protocolFallback: 0 } }).connection).toMatchObject({ protocol: 'Http11', protocolFallback: true });
    expect(buildOriginPayload({ connection: { protocol: 'MatchClient', protocolFallback: false } }).connection).toMatchObject({ protocol: 'MatchClient', protocolFallback: false });
    expect(validateOriginPolicies({ healthCheckRules: { expectedStatusCodes: '200-299,301' } }, t)).toEqual([]);
    expect(
      keysOf(
        validateOriginPolicies(
          {
            healthCheckRules: { expectedStatusCodes: '2xx', headers: { 'bad name': 'x', 'X-Ok': 'y' }, hostHeader: 'a b', port: 65536, timeoutMs: 99 },
            connection: { dnsRefreshSeconds: 86401, idleConnectionSeconds: 0, maxConnections: 100001 },
          },
          t
        )
      )
    ).toEqual([
      'policies.v.statusCodes',
      'policies.v.probeHeader',
      'policies.v.hostHeader',
      'policies.v.range',
      'policies.v.range',
      'policies.v.range',
      'policies.v.range',
      'policies.v.range',
    ]);
  });
});

describe('global settings policies', () => {
  it('normalizes forwarding/cors/errorResponses and keeps other settings', () => {
    const s = normalizeGlobalPolicies({ logging: { x: 1 }, forwarding: { trustedProxies: ['10.0.0.0/8'] } });
    expect(s.logging).toEqual({ x: 1 });
    expect(s.forwarding).toMatchObject({ trustedProxies: ['10.0.0.0/8'], trustXForwardedHeaders: true, sendXForwardedPort: true });
    expect(s.cors).toEqual(defaultCors());
    expect(s.errorResponses).toEqual([]);
  });

  it('validates trusted proxies, CORS, and error templates', () => {
    expect(validateGlobalPolicies({}, t)).toEqual([]);
    const errors = validateGlobalPolicies(
      {
        forwarding: { trustedProxies: ['10.0.0.0/8', 'proxy.local'] },
        cors: { allowedOrigins: ['example.com'] },
        errorResponses: [
          { statusCode: 503, body: '{"status":{status}}' },
          { statusCode: 503, body: '' },
          { statusCode: 404, body: '{client_ip}' },
          { statusCode: 302, body: '' },
        ],
      },
      t
    );
    expect(keysOf(errors)).toEqual([
      'policies.v.cidr',
      'policies.v.corsOriginScheme',
      'policies.v.templateDuplicate',
      'policies.v.templateVariable',
      'policies.v.range',
    ]);
  });

  it('buildSettingsPayload strips metadata and coerces template fields', () => {
    const draft = {
      restartRequiredSettings: ['x'],
      runtimeEditableSettings: ['y'],
      cors: { maxAgeSeconds: '' },
      errorResponses: [{ statusCode: '', contentType: 'text/plain', body: null }],
      affinityCookieSecret: SECRET_MASK,
    };
    const p = buildSettingsPayload(draft, ['restartRequiredSettings', 'runtimeEditableSettings']);
    expect(p.restartRequiredSettings).toBeUndefined();
    expect(p.runtimeEditableSettings).toBeUndefined();
    expect(p.cors.maxAgeSeconds).toBe(600);
    expect(p.errorResponses).toEqual([{ statusCode: 500, contentType: 'text/plain', body: '' }]);
    expect(p.affinityCookieSecret).toBe(SECRET_MASK);
    expect(draft.restartRequiredSettings).toEqual(['x']);
  });
});

describe('secrets', () => {
  it('secretState classifies the masked contract', () => {
    expect(secretState(SECRET_MASK)).toBe('stored');
    expect(secretState('')).toBe('cleared');
    expect(secretState(null)).toBe('unset');
    expect(secretState(undefined)).toBe('unset');
    expect(secretState('new-secret')).toBe('changed');
  });

  it('generateSecret returns base64 of the requested length and varies', () => {
    const a = generateSecret();
    const b = generateSecret();
    expect(atob(a)).toHaveLength(32);
    expect(atob(generateSecret(48))).toHaveLength(48);
    expect(a).not.toBe(b);
  });
});

describe('activePolicyBadges / sectionSummary', () => {
  it('returns nothing for a plain endpoint', () => {
    expect(activePolicyBadges({ identifier: 'e' })).toEqual([]);
    expect(activePolicyBadges(null)).toEqual([]);
  });

  it('reports each active policy', () => {
    const badges = activePolicyBadges({
      hosts: ['a.example.com'],
      headerRules: [{ name: 'x' }],
      rateLimit: { enabled: true },
      maintenance: { enabled: true },
      cors: { enabled: true },
      pinningRules: [{ enabled: true, origin: 'o', values: ['a'] }],
      ipFilter: { enabled: true },
      affinity: { cookie: { enabled: true } },
      authentication: { apiKey: { enabled: true }, jwt: { enabled: true } },
      compression: { enabled: true },
    }).map((b) => b.key);
    expect(badges).toEqual(['auth', 'rateLimit', 'compression', 'maintenance', 'cors', 'pinning', 'ipFilter', 'affinity', 'hosts', 'headerRules']);
  });

  it('distinguishes API key and JWT, and skips disabled CORS/pinning', () => {
    expect(activePolicyBadges({ authentication: { apiKey: { enabled: true } } }).map((b) => b.key)).toEqual(['apiKey']);
    expect(activePolicyBadges({ authentication: { jwt: { enabled: true } } }).map((b) => b.key)).toEqual(['jwt']);
    expect(activePolicyBadges({ authentication: { basic: { enabled: true } } }).map((b) => b.key)).toEqual(['basicAuth']);
    expect(activePolicyBadges({ authentication: { forwardAuth: { enabled: true } } }).map((b) => b.key)).toEqual(['forwardAuth']);
    expect(activePolicyBadges({ authentication: { apiKey: { enabled: true }, basic: { enabled: true }, forwardAuth: { enabled: true } } }).map((b) => b.key)).toEqual([
      'apiKey',
      'basicAuth',
      'forwardAuth',
    ]);
    expect(sectionSummary({ authentication: { basic: { enabled: true } } }).auth).toBe(true);
    expect(sectionSummary({ authentication: { forwardAuth: { enabled: true } } }).auth).toBe(true);
    expect(activePolicyBadges({ cors: { enabled: false }, pinningRules: [{ enabled: false }] })).toEqual([]);
    expect(activePolicyBadges({ maintenance: { enabled: true } })[0].tone).toBe('warning');
  });

  it('sectionSummary counts rows and flags configured sections', () => {
    const s = sectionSummary({
      hosts: ['a', 'b'],
      matchConditions: [{}],
      retryPolicy: { budgetPercent: 10 },
      cors: { enabled: false },
    });
    expect(s).toMatchObject({ hosts: 2, match: 1, headers: 0, rateLimit: false, cors: false, retry: true, timeouts: false, pinning: 0 });
    expect(sectionSummary({}).cors).toBeNull();
    expect(sectionSummary({ timeouts: { idleTimeoutMs: 5 } }).timeouts).toBe(true);
  });
});

describe('compression', () => {
  it('normalizes to the server defaults and drops unknown or duplicate encodings', () => {
    const c = normalizeEndpointPolicies({}).compression;
    expect(c).toEqual({
      enabled: false,
      encodings: ['Brotli', 'Gzip'],
      level: 'Fastest',
      minSizeBytes: 1024,
      contentTypes: DEFAULT_COMPRESSION_CONTENT_TYPES,
      compressStreaming: true,
      decompressRequests: false,
      maxDecompressedRequestBytes: 104857600,
    });
    expect(normalizeEndpointPolicies({ compression: { encodings: ['Gzip', 'Zstd', 'Gzip', 'Deflate'] } }).compression.encodings).toEqual(['Gzip', 'Deflate']);
  });

  it('builds a payload with trimmed, lower-cased types and a coerced size', () => {
    const payload = buildEndpointPayload({ compression: { enabled: true, encodings: [], minSizeBytes: '', contentTypes: [' Application/JSON ', ''] } });
    expect(payload.compression).toMatchObject({ enabled: true, encodings: ['Brotli', 'Gzip'], minSizeBytes: 1024, contentTypes: ['application/json'] });
  });

  it('negotiates like the server', () => {
    const both = ['Brotli', 'Gzip'];
    expect(negotiateEncoding('gzip, deflate, br, zstd', both)).toBe('Brotli');
    expect(negotiateEncoding('gzip, deflate, br', ['Gzip', 'Brotli'])).toBe('Gzip');
    expect(negotiateEncoding('br;q=0.5, gzip', both)).toBe('Gzip');
    expect(negotiateEncoding('x-gzip', both)).toBe('Gzip');
    expect(negotiateEncoding('*', both)).toBe('Brotli');
    expect(negotiateEncoding('*;q=0, gzip', both)).toBe('Gzip');
    expect(negotiateEncoding('br;q=0, gzip;q=0', both)).toBeNull();
    expect(negotiateEncoding('identity', both)).toBeNull();
    expect(negotiateEncoding('', both)).toBeNull();
    expect(negotiateEncoding(null, both)).toBeNull();
    expect(negotiateEncoding('gzip', [])).toBeNull();
  });

  it('recognizes content type patterns', () => {
    ['text/*', 'application/json', 'application/*+json', 'image/svg+xml', '*/*'].forEach((v) => expect(isContentTypePattern(v), v).toBe(true));
    ['json', '*/json', 'text/', '/json', 'a/b/c', 'application/*+', 'application/x*y', 'text/plain; charset=utf-8', ''].forEach((v) =>
      expect(isContentTypePattern(v), v).toBe(false)
    );
  });

  it('validates types, an empty list while enabled, the list size, and the minimum size', () => {
    expect(validateEndpointPolicies({ compression: { enabled: true } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ compression: { contentTypes: ['json'] } }, t))).toEqual(['policies.v.compressionType']);
    expect(keysOf(validateEndpointPolicies({ compression: { enabled: true, contentTypes: [] } }, t))).toEqual(['policies.v.compressionTypesEmpty']);
    expect(validateEndpointPolicies({ compression: { enabled: false, contentTypes: [] } }, t)).toEqual([]);
    const many = Array.from({ length: 65 }, (_, i) => `application/x-${i}`);
    expect(keysOf(validateEndpointPolicies({ compression: { contentTypes: many } }, t))).toEqual(['policies.v.compressionTypesTooMany']);
    expect(keysOf(validateEndpointPolicies({ compression: { minSizeBytes: -1 } }, t))).toEqual(['policies.v.range']);
  });

  it('validates the decompressed request body limit', () => {
    expect(validateEndpointPolicies({ compression: { decompressRequests: true, maxDecompressedRequestBytes: 0 } }, t)).toEqual([]);
    expect(validateEndpointPolicies({ compression: { maxDecompressedRequestBytes: 2147483647 } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ compression: { maxDecompressedRequestBytes: -1 } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ compression: { maxDecompressedRequestBytes: 2147483648 } }, t))).toEqual(['policies.v.range']);
    const payload = buildEndpointPayload({ compression: { decompressRequests: true, maxDecompressedRequestBytes: '' } });
    expect(payload.compression).toMatchObject({ decompressRequests: true, maxDecompressedRequestBytes: 104857600 });
  });

  it('flags the section and the badge for request decompression alone', () => {
    expect(sectionSummary({ compression: { decompressRequests: true } }).compression).toBe(true);
    expect(activePolicyBadges({ compression: { decompressRequests: true } })).toEqual([{ key: 'compression', tone: 'info' }]);
  });

  it('flags the section and the badge only when enabled', () => {
    expect(sectionSummary({}).compression).toBe(false);
    expect(sectionSummary({ compression: { enabled: true } }).compression).toBe(true);
    expect(activePolicyBadges({ compression: { enabled: true } })).toEqual([{ key: 'compression', tone: 'info' }]);
  });
});

describe('cache', () => {
  it('normalizes to the server defaults', () => {
    expect(normalizeEndpointPolicies({}).cache).toEqual({
      enabled: false,
      maxEntryBytes: 1048576,
      defaultTtlSeconds: 0,
      varyHeaders: [],
      cacheAuthenticated: false,
      staleRetentionSeconds: 3600,
      coalesceMisses: true,
      staleWhileRevalidateSeconds: 0,
      staleIfErrorSeconds: 0,
    });
    expect(normalizeEndpointPolicies({ cache: { varyHeaders: null, enabled: true } }).cache).toMatchObject({ enabled: true, varyHeaders: [] });
  });

  it('builds a payload with trimmed vary headers and coerced numbers', () => {
    const payload = buildEndpointPayload({ cache: { enabled: true, varyHeaders: [' X-Tenant ', ''], maxEntryBytes: '', defaultTtlSeconds: '30', staleRetentionSeconds: '', staleWhileRevalidateSeconds: '60', staleIfErrorSeconds: '' } });
    expect(payload.cache).toEqual({
      enabled: true,
      maxEntryBytes: 1048576,
      defaultTtlSeconds: 30,
      varyHeaders: ['X-Tenant'],
      cacheAuthenticated: false,
      staleRetentionSeconds: 3600,
      coalesceMisses: true,
      staleWhileRevalidateSeconds: 60,
      staleIfErrorSeconds: 0,
    });
  });

  it('validates vary header names, their count, and the ranges', () => {
    expect(validateEndpointPolicies({ cache: { enabled: true, varyHeaders: ['X-Tenant'] } }, t)).toEqual([]);
    expect(keysOf(validateEndpointPolicies({ cache: { varyHeaders: ['bad header'] } }, t))).toEqual(['policies.v.cacheVaryHeader']);
    const many = Array.from({ length: 17 }, (_, i) => `X-H${i}`);
    expect(keysOf(validateEndpointPolicies({ cache: { varyHeaders: many } }, t))).toEqual(['policies.v.cacheVaryTooMany']);
    expect(keysOf(validateEndpointPolicies({ cache: { maxEntryBytes: 0 } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ cache: { defaultTtlSeconds: -1 } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ cache: { staleRetentionSeconds: 604801 } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ cache: { staleWhileRevalidateSeconds: -1 } }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateEndpointPolicies({ cache: { staleIfErrorSeconds: 604801 } }, t))).toEqual(['policies.v.range']);
  });

  it('flags the section and the badge only when enabled', () => {
    expect(sectionSummary({}).cache).toBe(false);
    expect(sectionSummary({ cache: { enabled: true } }).cache).toBe(true);
    expect(activePolicyBadges({ cache: { enabled: true } })).toEqual([{ key: 'cache', tone: 'info' }]);
  });

  it('accepts only host names HTTP-01 can certify', () => {
    for (const ok of ['example.com', 'WWW.Example.com', 'a-b.example.co.uk', 'example.com.']) expect(isCertifiableHostName(ok)).toBe(true);
    for (const bad of ['', '*.example.com', '10.0.0.1', '::1', 'bad_name.example', '-a.example.com', 'a..example.com', 'x'.repeat(64) + '.com', 'localhost', 'intranet.'])
      expect(isCertifiableHostName(bad)).toBe(false);
  });

  it('validates automatic TLS settings', () => {
    expect(validateAcmeSettings(undefined, t)).toEqual([]);
    expect(validateAcmeSettings({ enable: false, directoryUrl: '' }, t)).toEqual([]);
    expect(validateAcmeSettings({ enable: true, directoryUrl: 'https://acme-v02.api.letsencrypt.org/directory', acceptTermsOfService: true, hostNames: ['example.com'] }, t)).toEqual([]);
    expect(keysOf(validateAcmeSettings({ enable: true, directoryUrl: 'http://x/dir', acceptTermsOfService: false }, t))).toEqual(['policies.v.acmeDirectoryUrl', 'policies.v.acmeTerms']);
    expect(keysOf(validateAcmeSettings({ hostNames: ['*.example.com'] }, t))).toEqual(['policies.v.acmeHostName']);
    expect(keysOf(validateAcmeSettings({ externalAccountKeyId: 'kid' }, t))).toEqual(['policies.v.acmeEab']);
    expect(validateAcmeSettings({ externalAccountKeyId: 'kid', externalAccountHmacKey: '********' }, t)).toEqual([]);
    expect(keysOf(validateAcmeSettings({ keyType: 'Dsa' }, t))).toEqual(['policies.v.acmeKeyType']);
    expect(keysOf(validateAcmeSettings({ renewBeforeDays: 90, httpChallengePort: 0 }, t))).toEqual(['policies.v.range', 'policies.v.range']);
    expect(validateAcmeSettings({ httpsRedirectPort: 0 }, t)).toEqual([]);
    expect(keysOf(validateAcmeSettings({ httpsRedirectPort: 70000 }, t))).toEqual(['policies.v.range']);
  });

  it('accepts wildcard host names only with DNS-01', () => {
    expect(isCertifiableHostName('*.example.com', true)).toBe(true);
    for (const bad of ['*.*.example.com', '*.single', '*example.com', 'a.*.example.com']) expect(isCertifiableHostName(bad, true)).toBe(false);
    expect(validateAcmeSettings({ challengeType: 'Dns01', hostNames: ['*.example.com', 'example.com'] }, t)).toEqual([]);
    expect(keysOf(validateAcmeSettings({ challengeType: 'Http01', hostNames: ['*.example.com'] }, t))).toEqual(['policies.v.acmeHostName']);
    expect(keysOf(validateAcmeSettings({ challengeType: 'Tls01' }, t))).toEqual(['policies.v.acmeChallengeType']);
  });

  it('validates DNS-01 settings like the server', () => {
    const on = { enable: true, directoryUrl: 'https://acme.example/dir', acceptTermsOfService: true, challengeType: 'Dns01' };
    expect(keysOf(validateAcmeSettings({ ...on, dns: { provider: 'None' } }, t))).toEqual(['policies.v.acmeDnsProvider']);
    expect(keysOf(validateAcmeSettings({ ...on }, t))).toEqual(['policies.v.acmeDnsProvider']);
    // Nothing is required while ACME is off or HTTP-01 is used.
    expect(validateAcmeSettings({ ...on, enable: false, dns: { provider: 'None' } }, t)).toEqual([]);
    expect(validateAcmeSettings({ ...on, challengeType: 'Http01', dns: { provider: 'None' } }, t)).toEqual([]);
    expect(keysOf(validateAcmeDnsSettings({ provider: 'Cloudflare', cloudflare: { apiToken: '' } }, true, t))).toEqual(['policies.v.acmeDnsRequired']);
    expect(validateAcmeDnsSettings({ provider: 'Cloudflare', cloudflare: { apiToken: '********' } }, true, t)).toEqual([]);
    expect(validateAcmeDnsSettings({ provider: 'Route53', route53: {} }, true, t)).toEqual([]);
    expect(keysOf(validateAcmeDnsSettings({ provider: 'Route53', route53: { accessKeyId: 'AKID' } }, true, t))).toEqual(['policies.v.acmeDnsRequired']);
    expect(keysOf(validateAcmeDnsSettings({ provider: 'Rfc2136', rfc2136: {} }, true, t))).toEqual(['policies.v.acmeDnsRequired']);
    expect(keysOf(validateAcmeDnsSettings({ provider: 'Rfc2136', rfc2136: { server: 'ns1.example.com', tsigKeyName: 'k' } }, true, t))).toEqual(['policies.v.acmeDnsTsigPair']);
    expect(keysOf(validateAcmeDnsSettings({ rfc2136: { tsigAlgorithm: 'hmac-md5' } }, false, t))).toEqual(['policies.v.acmeDnsTsigAlgorithm']);
    expect(keysOf(validateAcmeDnsSettings({ provider: 'Webhook', webhook: { url: 'ftp://x' } }, true, t))).toEqual(['policies.v.acmeDnsWebhookUrl']);
    expect(validateAcmeDnsSettings({ provider: 'Webhook', webhook: { url: 'https://hook.example/acme' } }, true, t)).toEqual([]);
    expect(validateAcmeDnsSettings({ resolvers: ['1.1.1.1', '8.8.8.8:53', '[::1]:5353', '2606:4700::1111', 'ns.example.com'] }, false, t)).toEqual([]);
    expect(keysOf(validateAcmeDnsSettings({ resolvers: ['bad host'] }, false, t))).toEqual(['policies.v.acmeDnsResolver']);
    expect(keysOf(validateAcmeDnsSettings({ resolvers: Array.from({ length: 11 }, (_, i) => `10.0.0.${i}`) }, false, t))).toEqual(['policies.v.acmeDnsResolversMax']);
    expect(keysOf(validateAcmeDnsSettings({ propagationTimeoutSeconds: 3601, propagationPollSeconds: 0, recordTtlSeconds: 86400 }, false, t))).toEqual(['policies.v.range', 'policies.v.range']);
  });

  it('validates analytics and TCP session history settings against the server ranges', () => {
    expect(validateAnalyticsSettings(undefined, t)).toEqual([]);
    expect(validateAnalyticsSettings({ analytics: { flushIntervalSeconds: 15, maxSeries: 2000, recorderStripes: 0, instanceId: null } }, t)).toEqual([]);
    expect(validateAnalyticsSettings({ analytics: { instanceId: '' } }, t)).toEqual([]);
    expect(keysOf(validateAnalyticsSettings({ analytics: { instanceId: 'bad id' } }, t))).toEqual(['policies.v.analyticsInstanceId']);
    expect(keysOf(validateAnalyticsSettings({ analytics: { flushIntervalSeconds: 4, maxSeries: 99, recorderStripes: 65, largeBodyThresholdBytes: 1048575 } }, t))).toEqual([
      'policies.v.range', 'policies.v.range', 'policies.v.range', 'policies.v.range',
    ]);
    expect(validateAnalyticsSettings({ analytics: { slowRequestMaxPerMinute: 0, largeBodyThresholdBytes: 1099511627776 } }, t)).toEqual([]);
    const paths = Array.from({ length: 65 }, (_, i) => `/p${i}`);
    expect(validateAnalyticsSettings({ analytics: { excludePaths: paths } }, t)).toEqual([
      `policies.v.analyticsExcludePathsMax|${JSON.stringify({ count: 65, max: 64 })}`,
    ]);
    expect(keysOf(validateAnalyticsSettings({ tcpSessionHistory: { retentionDays: 3651 } }, t))).toEqual(['policies.v.range']);
    expect(validateAnalyticsSettings({ tcpSessionHistory: { retentionDays: 0 } }, t)).toEqual([]);
    for (const ok of ['host-a:9000', 'a', 'sb_1.prod', 'x'.repeat(64)]) expect(isValidAnalyticsInstanceId(ok)).toBe(true);
    for (const bad of ['', 'a b', 'x'.repeat(65), 'h/1', null]) expect(isValidAnalyticsInstanceId(bad)).toBe(false);
  });

  it('checks the 100-name limit of one ACME order before saving', () => {
    const names = (n) => Array.from({ length: n }, (_, i) => `h${i}.example.com`);
    expect(ACME_MAX_HOST_NAMES).toBe(100);
    expect(validateAcmeSettings({ hostNames: names(100) }, t)).toEqual([]);
    expect(validateAcmeSettings({ hostNames: names(103) }, t)).toEqual([
      `policies.v.acmeHostNamesMax|${JSON.stringify({ count: 103, max: 100, over: 3 })}`,
    ]);
  });

  it('validates the global store settings', () => {
    expect(validateResponseCacheSettings(undefined, t)).toEqual([]);
    expect(validateResponseCacheSettings({ store: 'Memory', memoryMaxBytes: 67108864 }, t)).toEqual([]);
    expect(validateResponseCacheSettings({ store: 'PepperX', pepperX: { url: 'http://pepperx:8000', container: 'c', timeoutMs: 2000 } }, t)).toEqual([]);
    expect(keysOf(validateResponseCacheSettings({ store: 'Valkey' }, t))).toEqual(['policies.v.cacheStore']);
    expect(validateResponseCacheSettings({ store: 'Redis', redis: { endpoint: 'redis:6379', database: 0, keyPrefix: 'sb:', timeoutMs: 2000 } }, t)).toEqual([]);
    expect(keysOf(validateResponseCacheSettings({ store: 'Redis', redis: { endpoint: '  ' } }, t))).toEqual(['policies.v.cacheRedisEndpoint']);
    expect(keysOf(validateResponseCacheSettings({ store: 'Redis', redis: { endpoint: 'r:6379', database: 256, timeoutMs: 99 } }, t))).toEqual([
      'policies.v.range',
      'policies.v.range',
    ]);
    // A Redis endpoint is not required while another store is selected.
    expect(validateResponseCacheSettings({ store: 'PepperX', pepperX: { url: 'http://p:8000', container: 'c' }, redis: { endpoint: '' } }, t)).toEqual([]);
    expect(keysOf(validateResponseCacheSettings({ store: 'Memory', memoryMaxBytes: 10 }, t))).toEqual(['policies.v.range']);
    expect(keysOf(validateResponseCacheSettings({ store: 'PepperX', pepperX: { url: 'pepperx:8000', container: '' } }, t))).toEqual([
      'policies.v.cachePepperXUrl',
      'policies.v.cachePepperXContainer',
    ]);
    expect(keysOf(validateResponseCacheSettings({ store: 'Memory', pepperX: { timeoutMs: 50 } }, t))).toEqual(['policies.v.range']);
    // A PepperX URL is not required while the memory store is selected.
    expect(validateResponseCacheSettings({ store: 'Memory', pepperX: { url: '' } }, t)).toEqual([]);
    expect(keysOf(validateGlobalPolicies({ responseCache: { store: 'Valkey' } }, t))).toEqual(['policies.v.cacheStore']);
    expect(keysOf(validateGlobalPolicies({ responseCache: { store: 'Redis', redis: { endpoint: '' } } }, t))).toEqual(['policies.v.cacheRedisEndpoint']);
  });
});

describe('request history redaction (7.4.0)', () => {
  it('offers only the actions a target accepts', () => {
    expect(redactionActionsFor('RequestHeader')).toEqual(['Delete', 'Hash', 'Mask', 'Replace']);
    expect(redactionActionsFor('ClientIp')).toEqual(['Delete', 'Hash', 'Mask', 'Replace']);
    expect(redactionActionsFor('Path')).toEqual(['Hash', 'Replace']);
    expect(redactionActionsFor('RequestBody')).toEqual(['Delete', 'Hash', 'Replace']);
  });

  it('clears the members a rule does not use before it is sent', () => {
    const header = cleanRedactionRule({ ...defaultRedactionRule(), name: ' X-Token ', pattern: 'x', replacement: 'y' });
    expect(header.name).toBe('X-Token');
    expect(header.pattern).toBeNull();
    expect(header.replacement).toBeNull();
    const path = cleanRedactionRule({ target: 'Path', name: 'ignored', action: 'Replace', pattern: '\\d+', replacement: '{id}' });
    expect(path.name).toBeNull();
    expect(path.pattern).toBe('\\d+');
    expect(path.replacement).toBe('{id}');
    expect(path.iPv4PrefixLength).toBe(24);
  });

  it('validates rules as the server does', () => {
    expect(validateRedactionRules([], t)).toEqual([]);
    expect(validateRedactionRules([{ target: 'QueryParameter', name: 'token', action: 'Hash' }], t)).toEqual([]);
    const errors = validateRedactionRules(
      [
        { target: 'RequestHeader', action: 'Delete' },
        { target: 'Path', action: 'Delete' },
        { target: 'ResponseHeader', name: 'Bad Header', action: 'Delete' },
        { target: 'RequestBody', action: 'Replace', pattern: '(' },
        { target: 'ClientIp', action: 'Mask', iPv4PrefixLength: 40 },
      ],
      t
    );
    expect(errors.some((e) => e.startsWith('policies.redaction.v.name|') && e.includes('"n":1'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.redaction.v.action|') && e.includes('"n":2'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.redaction.v.headerName|') && e.includes('"n":3'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.redaction.v.regex|') && e.includes('"n":4'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.v.range|'))).toBe(true);
    const many = Array.from({ length: 33 }, () => ({ target: 'ClientIp', action: 'Mask' }));
    expect(validateRedactionRules(many, t)[0]).toMatch(/^policies\.redaction\.v\.tooMany\|/);
  });

  it('checks the hash key length but accepts the stored mask', () => {
    expect(validateHistoryRedactionSettings({ rules: [], hashKey: 'short' }, t)[0]).toMatch(/^policies\.redaction\.v\.hashKey\|/);
    expect(validateHistoryRedactionSettings({ rules: [], hashKey: SECRET_MASK }, t)).toEqual([]);
    expect(validateHistoryRedactionSettings({ rules: [], hashKey: null }, t)).toEqual([]);
    expect(validateGlobalPolicies({ requestHistory: { redaction: { rules: [{ target: 'Path', action: 'Delete' }] } } }, t).length).toBe(1);
  });

  it('keeps an endpoint without History.Redaction unchanged and sends cleaned rules', () => {
    const plain = normalizeEndpointPolicies({ history: { enabled: true, sampleRate: 1, alwaysRecordErrors: true } });
    expect(plain.history.redaction).toBeUndefined();
    expect(buildEndpointPayload({ history: { enabled: true } }).history).not.toHaveProperty('redaction');
    const payload = buildEndpointPayload({
      history: { redaction: { rules: [{ target: 'ClientIp', action: 'Mask', name: 'x' }], replaceGlobalRules: true } },
    });
    expect(payload.history.redaction.replaceGlobalRules).toBe(true);
    expect(payload.history.redaction.rules[0].name).toBeNull();
    expect(validateEndpointPolicies({ history: { redaction: { rules: [{ target: 'Path', action: 'Mask' }] } } }, t).length).toBe(1);
  });

  it('sends global rules cleaned and an empty hash key as null', () => {
    const p = buildSettingsPayload({ requestHistory: { enable: true, redaction: { rules: [{ target: 'Path', action: 'Hash', name: 'n' }], hashKey: '' } } });
    expect(p.requestHistory.redaction.rules[0].name).toBeNull();
    expect(p.requestHistory.redaction.hashKey).toBeNull();
    expect(p.requestHistory.enable).toBe(true);
  });

  it('reads the marks of a history record', () => {
    expect(historyRedactionMarks({})).toEqual([]);
    expect(historyRedactionMarks({ redactions: [{ target: 'Path', action: 'Hash' }, null] })).toEqual([{ target: 'Path', action: 'Hash' }]);
  });
});

describe('hash load balancing key (7.4.0)', () => {
  const t = (k, o) => (o ? `${k} ${JSON.stringify(o)}` : k);

  it('defaults, normalizes, and builds the payload', () => {
    expect(normalizeEndpointPolicies({}).loadBalancingKey).toEqual({ keySource: 'ClientIp', keyName: null, fallback: 'RoundRobin' });
    expect(LB_KEY_SOURCES).not.toContain('Global');
    expect(LB_KEY_SOURCES).toContain('Path');
    expect(LB_FALLBACK_MODES).not.toContain('Hash');
    const p = buildEndpointPayload({ loadBalancingMode: 'Hash', loadBalancingKey: { keySource: 'Header', keyName: ' x-tenant ', fallback: 'Random' } });
    expect(p.loadBalancingKey).toEqual({ keySource: 'Header', keyName: 'x-tenant', fallback: 'Random' });
    expect(buildEndpointPayload({ loadBalancingKey: { keySource: 'Path', keyName: 'stale' } }).loadBalancingKey.keyName).toBeNull();
    expect(buildEndpointPayload({ loadBalancingKey: { keySource: 'Global', fallback: 'Hash' } }).loadBalancingKey).toMatchObject({ keySource: 'ClientIp', fallback: 'RoundRobin' });
  });

  it('requires a key name for named sources only when the mode is Hash', () => {
    const form = { loadBalancingMode: 'Hash', loadBalancingKey: { keySource: 'Cookie', keyName: '' } };
    expect(validateEndpointPolicies(form, t).some((e) => e.startsWith('policies.v.keyNameRequired'))).toBe(true);
    expect(validateEndpointPolicies({ ...form, loadBalancingMode: 'RoundRobin' }, t).some((e) => e.startsWith('policies.v.keyNameRequired'))).toBe(false);
    expect(validateEndpointPolicies({ ...form, loadBalancingKey: { keySource: 'Cookie', keyName: 'sid' } }, t)).toEqual([]);
  });

  it('keeps the wait for an origin in range', () => {
    expect(normalizeEndpointPolicies({}).retryPolicy).toMatchObject({ waitForOriginMs: 0, waitForOriginPollMs: 250 });
    expect(buildEndpointPayload({ retryPolicy: { waitForOriginMs: '', waitForOriginPollMs: '' } }).retryPolicy).toMatchObject({ waitForOriginMs: 0, waitForOriginPollMs: 250 });
    expect(validateEndpointPolicies({ retryPolicy: { waitForOriginMs: 400000 } }, t).some((e) => e.includes('policies.retry.waitForOriginMs'))).toBe(true);
    expect(validateEndpointPolicies({ retryPolicy: { waitForOriginPollMs: 5 } }, t).some((e) => e.includes('policies.retry.waitForOriginPollMs'))).toBe(true);
  });
});

describe('origin SRV discovery (7.4.0)', () => {
  const t = (k, o) => (o ? `${k} ${JSON.stringify(o)}` : k);

  it('leaves srv out unless it is an object', () => {
    expect('srv' in normalizeOriginPolicies({}).connection).toBe(false);
    expect('srv' in normalizeOriginPolicies({ connection: { srv: null } }).connection).toBe(false);
    expect(normalizeOriginPolicies({ connection: { srv: { name: 'x' } } }).connection.srv).toEqual({
      name: 'x',
      resolvers: [],
      minRefreshSeconds: 5,
      maxRefreshSeconds: 300,
      timeoutMs: 2000,
    });
  });

  it('validates the name, resolvers, bounds, and conflicts', () => {
    const errs = (srv, extra = {}) => validateOriginPolicies({ connection: { srv, ...extra } }, t);
    expect(errs({ name: '_http._tcp.api.example.com', resolvers: ['10.0.0.53', '[fd00::53]:53'] })).toEqual([]);
    expect(errs({ name: '' })).toContain('policies.v.srvName');
    expect(errs({ name: 'bad name' }).some((e) => e.startsWith('policies.v.srvNameInvalid'))).toBe(true);
    expect(errs({ name: 'a.test' }, { expandAddresses: true })).toContain('policies.v.srvWithExpand');
    expect(errs({ name: 'a.test' }, { protocol: 'Http3' })).toContain('policies.v.srvWithHttp3');
    expect(errs({ name: 'a.test', minRefreshSeconds: 60, maxRefreshSeconds: 30 })).toContain('policies.v.srvRefreshOrder');
    expect(errs({ name: 'a.test', resolvers: ['dns.google'] }).some((e) => e.startsWith('policies.v.srvResolver '))).toBe(true);
    expect(errs({ name: 'a.test', resolvers: Array.from({ length: 9 }, (_, i) => `10.0.0.${i + 1}`) }).some((e) => e.startsWith('policies.v.srvResolverCount'))).toBe(true);
  });

  it('recognizes DNS names and resolver entries', () => {
    expect(isDnsName('_http._tcp.api.example.com.')).toBe(true);
    expect(isDnsName('a..b')).toBe(false);
    expect(isDnsName(`${'a'.repeat(64)}.test`)).toBe(false);
    for (const ok of ['10.0.0.1', '10.0.0.1:5353', 'fd00::1', '[fd00::1]', '[fd00::1]:53']) expect(isResolverEntry(ok)).toBe(true);
    for (const bad of ['', 'dns.google', '10.0.0.1:0', '10.0.0.1:70000', '300.0.0.1', '[fd00::1', '10.0.0.1:x']) expect(isResolverEntry(bad)).toBe(false);
  });
});

describe('certificate settings (7.4.0)', () => {
  it('fills every member, keeps unknown ones, and completes each rule', () => {
    const c = normalizeCertificateSettings({
      hostNames: ['a.example.com'],
      issuerRules: [{ pattern: '*.internal' }, null],
      onDemand: { enable: true },
      future: 1,
    });
    expect(c.hostNames).toEqual(['a.example.com']);
    expect(c.issuerRules).toEqual([{ pattern: '*.internal', issuer: 'Internal' }]);
    expect(c.onDemand).toMatchObject({ enable: true, askUrl: null, askTimeoutMs: 5000, allowedNames: [], maxConcurrentIssuances: 2 });
    expect(c.internalCa).toEqual(defaultCertificateSettings().internalCa);
    expect(c.future).toBe(1);
    expect(normalizeCertificateSettings(null)).toEqual(defaultCertificateSettings());
  });

  it('builds the payload: trimmed lists, blank rules dropped, blank ask URL null, numbers whole', () => {
    const p = buildCertificateSettingsPayload({
      hostNames: [' a.example.com ', '', '10.0.0.5'],
      issuerRules: [{ pattern: ' IP ', issuer: 'Internal' }, { pattern: '  ', issuer: 'Acme' }],
      maxCertificates: '',
      checkIntervalSeconds: '600',
      onDemand: { askUrl: '  ', allowedNames: ['*.example.com', ' '], handshakeTimeoutMs: 2500.7 },
      internalCa: { name: '  ', permittedNames: [' internal '] },
    });
    expect(p.hostNames).toEqual(['a.example.com', '10.0.0.5']);
    expect(p.issuerRules).toEqual([{ pattern: 'IP', issuer: 'Internal' }]);
    expect(p.maxCertificates).toBe(0);
    expect(p.checkIntervalSeconds).toBe(600);
    expect(p.onDemand.askUrl).toBeNull();
    expect(p.onDemand.allowedNames).toEqual(['*.example.com']);
    expect(p.onDemand.handshakeTimeoutMs).toBe(2500);
    expect(p.internalCa.name).toBe('Switchboard Internal CA');
    expect(p.internalCa.permittedNames).toEqual(['internal']);
  });

  it('buildSettingsPayload shapes Certificates only when the server sent it', () => {
    expect(buildSettingsPayload({ logging: {} }).certificates).toBeUndefined();
    const p = buildSettingsPayload({ certificates: { hostNames: [' x.example.com '] } });
    expect(p.certificates.hostNames).toEqual(['x.example.com']);
    expect(p.certificates.onDemand.enable).toBe(false);
  });

  it('recognizes names, patterns, and permitted names', () => {
    for (const ok of ['shop.example.com', 'localhost', '*.example.com', '10.0.0.5', '2001:db8::1', '[2001:db8::1]', 'Example.COM.']) {
      expect(isCertificateName(ok)).toBe(true);
    }
    for (const bad of ['', '*', '*.', 'a..b', '-a.example.com', 'a.*.example.com', 'http://x']) {
      expect(isCertificateName(bad)).toBe(false);
    }
    for (const ok of ['IP', 'ip', '10.0.0.0/8', '2001:db8::/32', '*.internal', 'db.local', '192.0.2.1']) {
      expect(isCertificatePattern(ok)).toBe(true);
    }
    for (const bad of ['', '10.0.0.0/33', 'a b', '**.x']) {
      expect(isCertificatePattern(bad)).toBe(false);
    }
    for (const ok of ['internal', '.corp.example.com', '*.corp.example.com', '10.0.0.0/8', '192.0.2.1']) {
      expect(isPermittedName(ok)).toBe(true);
    }
    for (const bad of ['', 'a..b', '10.0.0.0/40', 'a b']) {
      expect(isPermittedName(bad)).toBe(false);
    }
  });

  it('sends a name to the first matching rule, else the default issuer', () => {
    const settings = {
      issuer: 'Acme',
      issuerRules: [
        { pattern: 'IP', issuer: 'Internal' },
        { pattern: '*.internal', issuer: 'Internal' },
        { pattern: 'public.internal', issuer: 'Acme' },
      ],
    };
    expect(certificateIssuerFor('10.0.0.5', settings)).toBe('Internal');
    expect(certificateIssuerFor('a.b.internal', settings)).toBe('Internal');
    expect(certificateIssuerFor('public.internal', settings)).toBe('Internal');
    expect(certificateIssuerFor('internal', settings)).toBe('Acme');
    expect(certificateIssuerFor('shop.example.com', settings)).toBe('Acme');
    expect(certificateIssuerFor('shop.example.com', { issuer: 'Internal' })).toBe('Internal');
  });

  it('says when on-demand TLS has no gate', () => {
    expect(onDemandGateState(undefined)).toBeNull();
    expect(onDemandGateState({ onDemand: { enable: false } })).toBeNull();
    expect(onDemandGateState({ onDemand: { enable: true } })).toBe('ungatedNothing');
    expect(onDemandGateState({ onDemand: { enable: true }, issuerRules: [{ pattern: 'IP', issuer: 'Internal' }] })).toBe('ungated');
    expect(onDemandGateState({ onDemand: { enable: true, allowedNames: ['*.example.com'] } })).toBeNull();
    expect(onDemandGateState({ onDemand: { enable: true, askUrl: 'https://ask.example.com' } })).toBeNull();
  });

  it('validates names, rules, the ask URL, the CA name, permitted names, the internal CA, and ranges', () => {
    expect(validateCertificateSettings(undefined, t)).toEqual([]);
    expect(validateCertificateSettings(defaultCertificateSettings(), t)).toEqual([]);
    const errors = validateCertificateSettings(
      {
        hostNames: ['ok.example.com', 'bad name', '10.0.0.5'],
        issuer: 'Acme',
        issuerRules: [{ pattern: 'IP', issuer: 'Internal' }, { pattern: '10.0.0.0/99', issuer: 'Internal' }, { pattern: '*.x', issuer: 'Other' }],
        checkIntervalSeconds: 5,
        onDemand: { askUrl: 'ftp://ask', allowedNames: ['*.example.com', 'no way'], maxConcurrentIssuances: 65 },
        internalCa: { enable: false, name: 'n'.repeat(61), permittedNames: ['internal', 'a..b'], leafValidityDays: 398 },
      },
      t
    );
    expect(keysOf(errors)).toEqual([
      'policies.v.certHostName',
      'policies.v.certRulePattern',
      'policies.v.certIssuer',
      'policies.v.certAllowedName',
      'policies.v.certAskUrl',
      'policies.v.certCaName',
      'policies.v.certPermittedName',
      'policies.v.certInternalCaDisabled',
      'policies.v.range',
      'policies.v.range',
      'policies.v.range',
    ]);
    expect(errors[7]).toContain('10.0.0.5');
    expect(errors.slice(8).map((e) => JSON.parse(e.split('|')[1]).field)).toEqual([
      'policies.settings.certCheckInterval',
      'policies.settings.certMaxConcurrentIssuances',
      'policies.settings.certLeafValidity',
    ]);
  });

  it('limits the configured names to the server maximum and is part of the global validation', () => {
    const hostNames = Array.from({ length: 4 }, (_, i) => `h${i}.example.com`);
    expect(keysOf(validateCertificateSettings({ hostNames, maxConfiguredHostNames: 3 }, t))).toEqual(['policies.v.certHostNamesMax']);
    expect(keysOf(validateGlobalPolicies({ certificates: { hostNames: ['bad name'] } }, t))).toEqual(['policies.v.certHostName']);
    expect(validateGlobalPolicies({}, t)).toEqual([]);
  });
});
