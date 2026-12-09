import { describe, it, expect } from 'vitest';
import i18n from '../i18n';
import {
  CODES,
  SECRET_MASK,
  addressesOverlap,
  validateListeners,
  issuesFromError,
  issueMessage,
  issuesByField,
  issueSummaries,
  listenerIds,
  listenerRenames,
  keepAliveOn,
  newHttpListener,
  parseTrustedProxies,
  acceptProxyProtocolOf,
} from './listeners';

const t = i18n.getFixedT('en');
const http = (id, hostname, port, ssl = { enable: false }) => ({ id, hostname, port, ssl });
const tcp = (id, ipAddress, port) => ({ id, ipAddress, port });
const mgmt = { enable: true, port: 9000 };
const codes = (issues) => issues.map((i) => `${i.code}@${i.field}`);

describe('listener validation (mirrors ListenerValidator)', () => {
  it('accepts a valid set', () => {
    const listeners = { http: [http('rest', '*', 8000), http('s3', '10.0.0.1', 8001)], tcp: [tcp('resp', '0.0.0.0', 6379)] };
    expect(validateListeners(listeners, mgmt)).toEqual([]);
  });

  it('requires a valid, unique ID across HTTP and TCP, compared without case', () => {
    const listeners = {
      http: [http('', '*', 8000), http('bad id', '*', 8001), http('rest', '*', 8002)],
      tcp: [tcp('REST', '0.0.0.0', 6379), tcp('x'.repeat(65), '0.0.0.0', 6380)],
    };
    expect(codes(validateListeners(listeners, mgmt))).toEqual([
      `${CODES.ID_REQUIRED}@Listeners.Http[0].Id`,
      `${CODES.ID_INVALID}@Listeners.Http[1].Id`,
      `${CODES.ID_DUPLICATE}@Listeners.Tcp[0].Id`,
      `${CODES.ID_INVALID}@Listeners.Tcp[1].Id`,
    ]);
  });

  it('requires ports from 1 to 65535', () => {
    const listeners = { http: [http('a', '*', 0), http('b', '*', 70000), http('c', '*', '')], tcp: [tcp('d', '0.0.0.0', 1.5)] };
    expect(codes(validateListeners(listeners, mgmt))).toEqual([
      `${CODES.PORT_INVALID}@Listeners.Http[0].Port`,
      `${CODES.PORT_INVALID}@Listeners.Http[1].Port`,
      `${CODES.PORT_INVALID}@Listeners.Http[2].Port`,
      `${CODES.PORT_INVALID}@Listeners.Tcp[0].Port`,
    ]);
  });

  it('reports two listeners on one address and port at the later one', () => {
    const listeners = { http: [http('rest', '*', 8000)], tcp: [tcp('raw', '10.0.0.1', 8000)] };
    const issues = validateListeners(listeners, mgmt);
    expect(codes(issues)).toEqual([`${CODES.ADDRESS_CONFLICT}@Listeners.Tcp[0].Port`]);
    expect(issueMessage(issues[0], t)).toBe('10.0.0.1:8000 is already used by listener rest.');
  });

  it('compares addresses like the server', () => {
    expect(addressesOverlap('localhost', '127.0.0.1')).toBe(true);
    expect(addressesOverlap('[::1]', '::1')).toBe(true);
    expect(addressesOverlap('', '10.0.0.1')).toBe(true);
    expect(addressesOverlap('+', '10.0.0.1')).toBe(true);
    expect(addressesOverlap('10.0.0.1', '10.0.0.2')).toBe(false);
  });

  it('rejects a listener on the management port only while management is enabled', () => {
    const listeners = { http: [http('rest', '*', 9000)], tcp: [] };
    expect(codes(validateListeners(listeners, mgmt))).toEqual([`${CODES.MANAGEMENT_PORT_CONFLICT}@Listeners.Http[0].Port`]);
    expect(validateListeners(listeners, { enable: false, port: 9000 })).toEqual([]);
  });

  it('accepts a masked certificate password only on a listener whose ID had one stored', () => {
    const original = { http: [http('tls', '*', 8443, { enable: true, pfxCertificatePassword: SECRET_MASK })], tcp: [] };
    const kept = { http: [http('TLS', '*', 8443, { enable: true, pfxCertificatePassword: SECRET_MASK })], tcp: [] };
    expect(validateListeners(kept, mgmt, original)).toEqual([]);
    const renamed = { http: [http('tls2', '*', 8443, { enable: true, pfxCertificatePassword: SECRET_MASK })], tcp: [] };
    expect(codes(validateListeners(renamed, mgmt, original))).toEqual([
      `${CODES.PASSWORD_UNKNOWN}@Listeners.Http[0].Ssl.PfxCertificatePassword`,
    ]);
  });
});

describe('listener issues for the form', () => {
  it('reads the server error context and moves a management port conflict to the listener port', () => {
    const err = {
      body: {
        context: [
          { code: CODES.MANAGEMENT_PORT_CONFLICT, message: 'Management.Port 9000 is also used by listener s3.', listener: 's3', field: 'Management.Port' },
          { code: CODES.HTTP_REQUIRED, message: 'needs a listener', listener: null, field: 'Listeners.Http' },
        ],
      },
    };
    const listeners = { http: [http('rest', '*', 8000), http('s3', '*', 9000)], tcp: [] };
    const issues = issuesFromError(err, listeners);
    expect(codes(issues)).toEqual([`${CODES.MANAGEMENT_PORT_CONFLICT}@Listeners.Http[1].Port`, `${CODES.HTTP_REQUIRED}@Listeners.Http`]);
    // The context has no port to fill in the translation, so the server's text is kept.
    expect(issueMessage(issues[0], t)).toBe('Management.Port 9000 is also used by listener s3.');
    expect(issueMessage(issues[1], t)).toBe('Endpoints are configured, so at least one HTTP listener is needed.');
    expect(issuesFromError(new Error('network'), listeners)).toEqual([]);
  });

  it('groups issues by field and names unnamed listeners by kind and position in the summary', () => {
    const listeners = { http: [http('rest', '*', 8000), http('', '*', 8000)], tcp: [] };
    const issues = validateListeners(listeners, mgmt);
    expect(Object.keys(issuesByField(issues))).toEqual(['Listeners.Http[1].Id', 'Listeners.Http[1].Port']);
    expect(issueSummaries(issues, t)).toEqual([
      'HTTP listener 2: An ID is required.',
      'HTTP listener 2: *:8000 is already used by listener rest.',
    ]);
  });
});

describe('inbound PROXY protocol on TCP listeners (E9)', () => {
  const proxied = (mode, trustedProxies) => ({ ...tcp('lb', '0.0.0.0', 6380), acceptProxyProtocol: mode, trustedProxies });

  it('reads the mode, None when absent or unknown', () => {
    expect(acceptProxyProtocolOf({})).toBe('None');
    expect(acceptProxyProtocolOf({ acceptProxyProtocol: 'V2Optional' })).toBe('V2Optional');
    expect(acceptProxyProtocolOf({ acceptProxyProtocol: 'V1' })).toBe('None');
  });

  it('splits trusted proxies on commas and new lines, trimmed, blanks dropped', () => {
    expect(parseTrustedProxies(' 10.0.0.0/8, ,192.0.2.1\n\r\n2001:db8::/32,')).toEqual(['10.0.0.0/8', '192.0.2.1', '2001:db8::/32']);
    expect(parseTrustedProxies('')).toEqual([]);
  });

  it('requires trusted proxies while a header is accepted and checks every entry, as the server does', () => {
    expect(validateListeners({ http: [], tcp: [proxied('None', [])] }, mgmt)).toEqual([]);
    expect(validateListeners({ http: [], tcp: [proxied('V2', ['10.0.0.0/8', '::1'])] }, mgmt)).toEqual([]);
    expect(codes(validateListeners({ http: [], tcp: [proxied('V2Optional', [])] }, mgmt))).toEqual([
      `${CODES.TRUSTED_PROXIES_REQUIRED}@Listeners.Tcp[0].TrustedProxies`,
    ]);
    const invalid = validateListeners({ http: [], tcp: [proxied('V2', ['10.0.0.0/8', '10.0.0.0/33'])] }, mgmt);
    expect(codes(invalid)).toEqual([`${CODES.TRUSTED_PROXY_INVALID}@Listeners.Tcp[0].TrustedProxies[1]`]);
    expect(issueMessage(invalid[0], t)).toBe('10.0.0.0/33 is not a valid IP address or CIDR range.');
    const many = Array.from({ length: 257 }, (_, i) => `10.0.${Math.floor(i / 256)}.${i % 256}`);
    const tooMany = validateListeners({ http: [], tcp: [proxied('V2', many)] }, mgmt);
    expect(codes(tooMany)).toEqual([`${CODES.TRUSTED_PROXY_INVALID}@Listeners.Tcp[0].TrustedProxies`]);
    expect(issueMessage(tooMany[0], t)).toBe('257 trusted proxies are listed; at most 256 are allowed.');
  });

  it('reads trusted proxy issues from the server, naming an invalid entry from the draft', () => {
    const listeners = { http: [], tcp: [proxied('V2', ['10.0.0.1', 'nope'])] };
    const err = {
      body: {
        context: [
          { code: CODES.TRUSTED_PROXIES_REQUIRED, message: 'server required', listener: 'lb', field: 'Listeners.Tcp[0].TrustedProxies' },
          { code: CODES.TRUSTED_PROXY_INVALID, message: 'server invalid', listener: 'lb', field: 'Listeners.Tcp[0].TrustedProxies[1]' },
          { code: CODES.TRUSTED_PROXY_INVALID, message: 'server too many', listener: 'lb', field: 'Listeners.Tcp[0].TrustedProxies' },
        ],
      },
    };
    const issues = issuesFromError(err, listeners);
    expect(issues.map((i) => issueMessage(i, t))).toEqual([
      'Enter at least one trusted proxy: the PROXY header is read only from these addresses.',
      'nope is not a valid IP address or CIDR range.',
      'server too many',
    ]);
  });
});

describe('listener renames and keep-alive', () => {
  it('records the loaded IDs and finds the changed ones, ignoring new and unchanged listeners', () => {
    const loaded = { http: [http('rest', '*', 8000), http('s3', '*', 8001)], tcp: [tcp('resp', '0.0.0.0', 6379)] };
    const ids = listenerIds(loaded);
    expect(ids).toEqual({ http: ['rest', 's3'], tcp: ['resp'] });
    const edited = {
      http: [http(' api ', '*', 8000), http('s3', '*', 8001), http('new', '*', 8002)],
      tcp: [tcp('redis', '0.0.0.0', 6379)],
    };
    const withNew = { http: [...ids.http, ''], tcp: ids.tcp };
    expect(listenerRenames(edited, withNew)).toEqual([
      { from: 'rest', to: 'api' },
      { from: 'resp', to: 'redis' },
    ]);
    expect(listenerRenames(loaded, ids)).toEqual([]);
    expect(listenerRenames({ http: [http('', '*', 8000)], tcp: [] }, { http: ['rest'], tcp: [] })).toEqual([]);
  });

  it('lets a renamed listener keep its stored certificate password', () => {
    const original = { http: [http('tls', '*', 8443, { enable: true, pfxCertificatePassword: SECRET_MASK })], tcp: [] };
    const renamed = { http: [http('edge', '*', 8443, { enable: true, pfxCertificatePassword: SECRET_MASK })], tcp: [] };
    expect(codes(validateListeners(renamed, mgmt, original))).toEqual([
      `${CODES.PASSWORD_UNKNOWN}@Listeners.Http[0].Ssl.PfxCertificatePassword`,
    ]);
    expect(validateListeners(renamed, mgmt, original, listenerIds(original))).toEqual([]);
  });

  it('treats keep-alive as on unless IO.EnableKeepAlive is false, and adds listeners with it on', () => {
    expect(keepAliveOn({})).toBe(true);
    expect(keepAliveOn({ io: { enableKeepAlive: true } })).toBe(true);
    expect(keepAliveOn({ io: { enableKeepAlive: false } })).toBe(false);
    expect(newHttpListener().io).toEqual({ enableKeepAlive: true });
  });
});
