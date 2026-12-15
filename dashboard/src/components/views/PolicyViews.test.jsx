import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import i18n from '../../i18n';
import { ApiError, keysToCamelCase, keysToPascalCase } from '../../utils/api';
import { formatBytes } from '../../i18n/formatters';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import EndpointsView from './EndpointsView';
import OriginsView from './OriginsView';
import SettingsView from './SettingsView';
import CredentialsView from './CredentialsView';
import { page, pagedFrom } from '../../test/enumeration';
import { tipOf } from '../../test/tooltip';

const type = (el, value) => fireEvent.change(el, { target: { value } });

function endpointRecord(overrides = {}) {
  return {
    guid: 'g-1',
    identifier: 'ep-one',
    name: 'Endpoint One',
    loadBalancingMode: 'RoundRobin',
    timeoutMs: 60000,
    maxRequestBodySize: 1024,
    maxRetries: 0,
    retryOn5xx: true,
    useGlobalBlockedHeaders: true,
    createdUtc: '2026-01-01T00:00:00Z',
    futureServerField: { keep: true },
    rateLimit: { enabled: true, permitLimit: 5, windowSeconds: 1, burst: 0, keySource: 'ClientIp', keyName: null, includeHeaders: true, effectiveBurst: 5 },
    authentication: { apiKey: { enabled: true, headerName: 'x-api-key', keys: [], useCredentialStore: true, stripFromRequest: true }, jwt: { enabled: false }, invokeCallback: false, anyBuiltInEnabled: true },
    pinningRules: [{ enabled: true, keySource: 'Header', keyName: 'x-tenant', values: ['a'], origin: 'o1', fallback: 'Pool' }],
    ...overrides,
  };
}

function makeEndpointClient(endpoint = endpointRecord()) {
  return {
    enumerateEndpoints: vi.fn(pagedFrom([endpoint])),
    enumerateRoutes: vi.fn().mockResolvedValue(page([{ id: 1, endpointIdentifier: endpoint.identifier, httpMethod: 'GET', urlPattern: '/a' }])),
    enumerateMappings: vi.fn().mockResolvedValue(page([{ id: 9, endpointIdentifier: endpoint.identifier, originIdentifier: 'o1' }])),
    enumerateOrigins: vi.fn(pagedFrom([{ guid: 'og', identifier: 'o1', hostname: 'h', port: 80 }])),
    updateEndpoint: vi.fn().mockImplementation(async (_guid, body) => body),
    createEndpoint: vi.fn().mockImplementation(async (body) => body),
  };
}

function renderEndpoints() {
  return render(
    <MemoryRouter>
      <EndpointsView />
    </MemoryRouter>
  );
}

beforeEach(() => {
  mocks.auth.isAdmin = true;
  mocks.app.showSuccess = vi.fn();
  mocks.app.showError = vi.fn();
});

describe('EndpointsView with policies', () => {
  it('shows policy badges in the list', async () => {
    mocks.auth.apiClient = makeEndpointClient();
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    expect(within(row).getByText('Rate limit')).toBeInTheDocument();
    expect(within(row).getByText('API key')).toBeInTheDocument();
    expect(within(row).getByText('Pinning')).toBeInTheDocument();
  });

  it('edits a policy and saves the whole record (unknown fields kept, client-only fields dropped)', async () => {
    const client = makeEndpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    fireEvent.click(await screen.findByRole('radio', { name: 'Policies' }));
    // Bound origins load for the pinning picker.
    fireEvent.click(screen.getByRole('tab', { name: /^Pinning rules/ }));
    await waitFor(() => expect(within(screen.getByTestId('pinning-row-0')).getByLabelText('Origin').tagName).toBe('SELECT'));
    fireEvent.click(screen.getByRole('tab', { name: /^Maintenance/ }));
    fireEvent.click(screen.getByLabelText('Maintenance mode'));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    const [guid, body] = client.updateEndpoint.mock.calls[0];
    expect(guid).toBe('g-1');
    expect(body.futureServerField).toEqual({ keep: true });
    expect(body.createdUtc).toBe('2026-01-01T00:00:00Z');
    expect(body.maintenance).toMatchObject({ enabled: true, statusCode: 503 });
    expect(body.rateLimit).toMatchObject({ enabled: true, permitLimit: 5 });
    expect(body.rateLimit.effectiveBurst).toBeUndefined();
    expect(body.authentication.anyBuiltInEnabled).toBeUndefined();
    expect(body.routes).toBeUndefined();
    expect(body.pinningRules[0].origin).toBe('o1');
  });

  it('edits the API documentation of a route, refuses invalid JSON, and saves it with the endpoint (7.4.1)', async () => {
    const documentation = { Routes: { GET: { '/a': { Summary: 'Old', RequestBody: { Content: { 'application/json': { Schema: { type: 'object' } } } } } } } };
    const client = makeEndpointClient(endpointRecord({ openApiDocumentation: documentation }));
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    fireEvent.click(await screen.findByRole('radio', { name: 'API documentation' }));
    const editor = within(screen.getByTestId('endpoint-documentation'));
    await editor.findByText('Documented');
    fireEvent.click(editor.getByRole('button', { name: /\/a/ }));
    type(editor.getByLabelText('Summary'), 'New');
    fireEvent.click(editor.getByRole('button', { name: 'Request body (1)' }));
    fireEvent.click(editor.getByRole('button', { name: 'application/json' }));
    type(editor.getByLabelText('JSON schema'), '{');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByText('GET /a: the schema of RequestBody application/json is not a valid JSON object.')).toBeInTheDocument();
    expect(client.updateEndpoint).not.toHaveBeenCalled();
    type(editor.getByLabelText('JSON schema'), '{ "$ref": "#/components/schemas/A" }');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(client.updateEndpoint.mock.calls[0][1].openApiDocumentation.Routes.GET['/a']).toEqual({
      Summary: 'New',
      RequestBody: { Content: { 'application/json': { Schema: { $ref: '#/components/schemas/A' } } } },
    });
  });

  it('shows the Hooks policy read-only and saves it back exactly as loaded (E3)', async () => {
    // The record as the API client hands it over: camelCased, with the method keys of DecisionBodyRoutes intact.
    const server = {
      Hooks: {
        DecisionHandler: 'tenant-auth',
        DecisionTimeoutMs: null,
        DecisionBodyLimitBytes: 4096,
        DecisionBodyRoutes: { POST: ['/rpc'] },
        WebSocketInterceptor: null,
        WebSocketMaxMessageBytes: 1048576,
      },
    };
    const { hooks } = keysToCamelCase(server);
    expect(hooks.decisionBodyRoutes).toEqual({ POST: ['/rpc'] });
    const client = makeEndpointClient(endpointRecord({ hooks }));
    mocks.auth.apiClient = client;
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    expect(within(row).getByText('Hooks')).toBeInTheDocument();
    fireEvent.click(row.querySelector('td'));
    fireEvent.click(await screen.findByRole('radio', { name: 'Policies' }));
    fireEvent.click(screen.getByRole('tab', { name: /^Hooks/ }));
    const panel = screen.getByRole('tabpanel');
    expect(panel).toHaveTextContent('Scripts are chosen here. Other hooks are set by the application that embeds Switchboard.');
    expect(panel).toHaveTextContent('tenant-auth');
    expect(panel.querySelectorAll('input, select, textarea')).toHaveLength(0);
    fireEvent.click(screen.getByRole('tab', { name: /^Maintenance/ }));
    fireEvent.click(screen.getByLabelText('Maintenance mode'));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    const body = client.updateEndpoint.mock.calls[0][1];
    expect(body.hooks).toEqual(hooks);
    // On the wire the policy is PascalCase again, method names untouched.
    expect(keysToPascalCase(body).Hooks).toEqual(server.Hooks);
  });

  it('shows the request body filter and its routes read-only and saves them back as loaded (SB-12)', async () => {
    const server = {
      Hooks: {
        DecisionHandler: 'object-store',
        RequestBodyFilter: true,
        RequestBodyFilterRoutes: { PUT: ['/v1/{bucket}/{*key}'] },
      },
    };
    const { hooks } = keysToCamelCase(server);
    const client = makeEndpointClient(endpointRecord({ hooks }));
    mocks.auth.apiClient = client;
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    fireEvent.click(row.querySelector('td'));
    fireEvent.click(await screen.findByRole('radio', { name: 'Policies' }));
    fireEvent.click(screen.getByRole('tab', { name: /^Hooks/ }));
    const panel = screen.getByRole('tabpanel');
    expect(within(panel).getByText('Request body filter')).toBeInTheDocument();
    expect(within(panel).getByText('Allowed')).toBeInTheDocument();
    expect(within(panel).getByText('Filter routes')).toBeInTheDocument();
    expect(within(panel).getByText('/v1/{bucket}/{*key}')).toBeInTheDocument();
    expect(panel.querySelectorAll('input, select, textarea')).toHaveLength(0);
    fireEvent.click(screen.getByRole('tab', { name: /^Maintenance/ }));
    fireEvent.click(screen.getByLabelText('Maintenance mode'));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(keysToPascalCase(client.updateEndpoint.mock.calls[0][1]).Hooks).toEqual(server.Hooks);
  });

  it('blocks saving on client validation errors and shows them', async () => {
    const client = makeEndpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    fireEvent.click(await screen.findByRole('radio', { name: 'Policies' }));
    const hosts = within(screen.getByRole('tabpanel')).getByLabelText('Hosts');
    type(hosts, 'bad/host');
    fireEvent.keyDown(hosts, { key: 'Enter' });
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Fix these problems before saving:');
    expect(alert).toHaveTextContent("Host 'bad/host' is not valid");
    expect(client.updateEndpoint).not.toHaveBeenCalled();
  });

  it('flags a pinning rule whose origin is not bound', async () => {
    const client = makeEndpointClient(endpointRecord({ pinningRules: [{ keySource: 'ClientIp', values: ['a'], origin: 'other' }] }));
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    await waitFor(() => expect(client.enumerateMappings).toHaveBeenCalled());
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("targets origin 'other', which is not bound");
    expect(client.updateEndpoint).not.toHaveBeenCalled();
  });

  it("surfaces the server's 400 message inline and as a toast", async () => {
    const client = makeEndpointClient();
    client.updateEndpoint.mockRejectedValue(new ApiError(400, { description: 'Invalid endpoint policies: JWT authentication requires JwksUrl or SigningKey.' }));
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The server rejected the change:');
    expect(alert).toHaveTextContent('JWT authentication requires JwksUrl or SigningKey.');
    expect(mocks.app.showError).toHaveBeenCalledWith(expect.stringContaining('JWT authentication requires JwksUrl'));
  });

  it('creates an endpoint with policies and requires an identifier', async () => {
    const client = makeEndpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    await screen.findByText('Endpoint One');
    fireEvent.click(screen.getByRole('button', { name: /Add Endpoint|Add/ }));
    fireEvent.click(await screen.findByRole('radio', { name: 'Policies' }));
    fireEvent.click(screen.getByRole('tab', { name: /^Rate limit/ }));
    fireEvent.click(screen.getByLabelText('Enforce rate limit'));
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('is required');
    expect(client.createEndpoint).not.toHaveBeenCalled();
    // The identifier check switched back to the General tab.
    type(screen.getByPlaceholderText('my-api'), 'new-ep');
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(client.createEndpoint).toHaveBeenCalledTimes(1));
    const body = client.createEndpoint.mock.calls[0][0];
    expect(body.identifier).toBe('new-ep');
    expect(body.rateLimit.enabled).toBe(true);
    expect(body.cors).toBeNull();
  });

  it('detail modal: policies tab is read-only for non-admins and shows badges', async () => {
    mocks.auth.isAdmin = false;
    mocks.auth.apiClient = makeEndpointClient();
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getAllByText('Rate limit').length).toBeGreaterThan(0);
    fireEvent.click(within(dialog).getByRole('radio', { name: 'Policies' }));
    fireEvent.click(within(dialog).getByRole('tab', { name: /^Rate limit/ }));
    expect(within(dialog).getByLabelText('Enforce rate limit')).toBeDisabled();
    expect(within(dialog).queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('detail modal: admin edits policies, sees unsaved state, and saves with bound-origin validation', async () => {
    const client = makeEndpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    await screen.findByText('Endpoint One');
    // Open the detail view via the row action menu.
    fireEvent.click(within(screen.getByText('Endpoint One').closest('tr')).getByRole('button', { name: /^Actions/ }));
    fireEvent.click(await screen.findByRole('menuitem', { name: /Edit Routes|View Routes/ }));
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(client.enumerateMappings).toHaveBeenCalled());
    fireEvent.click(within(dialog).getByRole('radio', { name: 'Policies' }));
    fireEvent.click(within(dialog).getByRole('tab', { name: /^Timeouts/ }));
    type(within(dialog).getByLabelText('Connect timeout (ms)'), '1500');
    expect(within(dialog).getByText('Unsaved changes')).toBeInTheDocument();
    // Save, Reset, and the unsaved notice live in the always-visible footer, not the scrolling body.
    const footer = dialog.querySelector('.sb-modal__footer');
    expect(within(footer).getByText('Unsaved changes')).toBeInTheDocument();
    expect(within(footer).getByRole('button', { name: 'Reset' })).toBeEnabled();
    expect(within(dialog.querySelector('.sb-modal__body')).queryByRole('button', { name: 'Save' })).toBeNull();
    // The pending edit stays saveable from another tab.
    fireEvent.click(within(dialog).getAllByRole('radio')[0]);
    expect(within(footer).getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(within(footer).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    const body = client.updateEndpoint.mock.calls[0][1];
    expect(body.timeouts.connectTimeoutMs).toBe(1500);
    expect(body.futureServerField).toEqual({ keep: true });
    await waitFor(() => expect(within(dialog).queryByText('Unsaved changes')).toBeNull());
  });
});

describe('OriginsView with policies', () => {
  const origin = {
    guid: 'og',
    identifier: 'o1',
    name: 'Origin',
    hostname: 'h',
    port: 80,
    healthCheckUrl: '/health',
    futureOriginField: 3,
    healthCheckRules: { expectedStatusCodes: '200', headers: { 'X-Probe': '1' }, timeoutMs: 1000, port: 0 },
    connection: { dnsRefreshSeconds: 300, idleConnectionSeconds: 90, maxConnections: 0 },
  };

  function client() {
    return {
      enumerateOrigins: vi.fn().mockResolvedValue(page([origin])),
      enumerateOriginsHealth: vi.fn().mockResolvedValue(page([])),
      getOriginHealth: vi.fn().mockRejectedValue(new Error('not found')),
      updateOrigin: vi.fn().mockResolvedValue(origin),
      createOrigin: vi.fn().mockResolvedValue(origin),
    };
  }

  it('edits health check rules and connection settings and saves the whole record', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    // The origin form shows one section at a time: open the health section.
    fireEvent.click(screen.getByTestId('origin-nav-health'));
    type(screen.getByLabelText('Expected status codes'), '200-299,301');
    fireEvent.click(screen.getByTestId('origin-nav-connection'));
    type(screen.getByLabelText('Max connections'), '50');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
    const body = c.updateOrigin.mock.calls[0][1];
    expect(body.futureOriginField).toBe(3);
    expect(body.healthCheckRules).toEqual({ expectedStatusCodes: '200-299,301', bodyContains: null, headers: { 'X-Probe': '1' }, hostHeader: null, port: 0, timeoutMs: 1000 });
    expect(body.connection.maxConnections).toBe(50);
  });

  it('blocks invalid health rules and surfaces server errors', async () => {
    const c = client();
    c.updateOrigin.mockRejectedValue(new ApiError(400, { description: 'Invalid origin policies: Health check HostHeader is not valid.' }));
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    // The origin form shows one section at a time: open the health section.
    fireEvent.click(screen.getByTestId('origin-nav-health'));
    type(screen.getByLabelText('Expected status codes'), '2xx');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("Expected status codes '2xx' are not valid");
    expect(c.updateOrigin).not.toHaveBeenCalled();
    type(screen.getByLabelText('Expected status codes'), '');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByText(/Health check HostHeader is not valid/)).toBeInTheDocument();
  });
});

describe('SettingsView with v6 settings', () => {
  function settings() {
    return {
      webserver: null,
      listeners: { http: [{ id: 'rest', hostname: '*', port: 8000, ssl: { enable: false } }, { id: 's3', hostname: '*', port: 8001, ssl: { enable: true } }], tcp: [{ id: 'resp', ipAddress: '0.0.0.0', port: 6379 }] },
      logging: { minimumSeverity: 0 },
      database: { type: 'Sqlite', password: SECRET },
      management: { adminToken: SECRET, hostname: '*', port: 9000, ssl: { enable: false, mutuallyAuthenticate: false } },
      requestHistory: {},
      openApi: {},
      telemetry: { otlp: {} },
      forwarding: { trustedProxies: [], trustXForwardedHeaders: true, trustForwardedHeader: true, sendXForwardedFor: true, sendXForwardedProto: true, sendXForwardedHost: true, sendXForwardedPort: true },
      cors: { enabled: false, allowedOrigins: [], allowedMethods: ['GET'], allowedHeaders: ['*'], exposedHeaders: [], allowCredentials: false, maxAgeSeconds: 600 },
      errorResponses: [],
      affinityCookieSecret: SECRET,
      scripting: { scripts: [{ name: 'tenant', language: 'Python', file: 'tenant.py' }], python: { environmentVariables: { SB_KEY: SECRET } } },
      futureSetting: { a: 1 },
      restartRequiredSettings: ['Management.Hostname', 'Management.Port', 'Management.Ssl', 'Listeners'],
      runtimeEditableSettings: ['Forwarding', 'Cors', 'ErrorResponses', 'AffinityCookieSecret'],
    };
  }
  const SECRET = '********';
  const ACME_SECTION = 'Automatic TLS (ACME)';

  function client() {
    return {
      getSettings: vi.fn().mockImplementation(async () => settings()),
      updateSettings: vi.fn().mockResolvedValue({}),
    };
  }

  // The management listener's section; listener cards have controls with the same labels.
  const managementSection = async () => within(await screen.findByRole('region', { name: 'Management listener' }));
  const listenerCard = (name) => within(screen.getByRole('group', { name: new RegExp(`^${name}`) }));

  it('edits the reusable OpenAPI schemas and refuses invalid JSON (7.4.1)', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), openApi: { schemas: { User: { type: 'object' } } } }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const schemas = await screen.findByLabelText('Reusable schemas');
    expect(JSON.parse(schemas.value)).toEqual({ User: { type: 'object' } });
    type(schemas, '{ "User": ');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Reusable schemas: This must be a valid JSON object.')).toBeInTheDocument();
    expect(c.updateSettings).not.toHaveBeenCalled();
    type(schemas, '{ "User": { "type": "string" } }');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].openApi.schemas).toEqual({ User: { type: 'string' } });
  });

  it('renders the management listener bind settings as restart-required', async () => {
    mocks.auth.apiClient = client();
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const mgmt = await managementSection();
    for (const label of ['Management hostname', 'Management port', 'Require client certificates (mutual TLS)']) {
      const field = mgmt.getByLabelText(label);
      expect(field.closest('.settings-field')).toHaveTextContent('Restart required');
    }
    expect(screen.getByLabelText('Management port')).toHaveValue(9000);
  });

  it('shows the DNS-01 provider fields only for DNS-01 and the chosen provider, and keeps masked secrets on save', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({
      ...settings(),
      acme: {
        enable: false,
        challengeType: 'Http01',
        dns: { provider: 'Cloudflare', cloudflare: { apiToken: SECRET }, route53: {}, rfc2136: {}, webhook: {}, resolvers: [] },
      },
    }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const acme = within(await screen.findByRole('region', { name: ACME_SECTION }));
    const challenge = acme.getByLabelText('Challenge type');
    expect(acme.queryByLabelText('DNS provider')).not.toBeInTheDocument();
    expect(acme.queryByLabelText('Cloudflare API token')).not.toBeInTheDocument();
    fireEvent.change(challenge, { target: { value: 'Dns01' } });
    expect(acme.getByLabelText('DNS provider')).toHaveValue('Cloudflare');
    expect(acme.getByLabelText('Cloudflare API token')).toHaveAttribute('placeholder', 'Set; leave blank to keep');
    expect(acme.queryByLabelText('TSIG secret')).not.toBeInTheDocument();
    fireEvent.change(acme.getByLabelText('DNS provider'), { target: { value: 'Rfc2136' } });
    expect(acme.getByLabelText('TSIG secret')).toBeInTheDocument();
    expect(acme.queryByLabelText('Cloudflare API token')).not.toBeInTheDocument();
    type(acme.getByLabelText('Name server'), 'ns1.example.com:53');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.acme.challengeType).toBe('Dns01');
    expect(body.acme.dns.provider).toBe('Rfc2136');
    expect(body.acme.dns.rfc2136.server).toBe('ns1.example.com:53');
    expect(body.acme.dns.cloudflare.apiToken).toBe(SECRET);
  }, 20000);

  it('edits the HTTP and TCP listeners in a form and saves them as restart-required', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Gateway listeners' }));
    expect(section.getByText('Restart required')).toBeInTheDocument();
    const s3 = listenerCard('s3');
    expect(s3.getByText('HTTPS')).toBeInTheDocument();
    expect(s3.getByLabelText('Port')).toHaveValue(8001);
    expect(listenerCard('resp').getByLabelText('IP address')).toHaveValue('0.0.0.0');

    type(s3.getByLabelText('Port'), '8443');
    fireEvent.click(section.getByRole('button', { name: /Add TCP listener/ }));
    const added = listenerCard('TCP listener 2');
    type(added.getByLabelText('ID'), 'mcp');
    type(added.getByLabelText('Port'), '7000');
    type(added.getByLabelText('Max connections'), '50');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.listeners.http[1]).toEqual({ id: 's3', hostname: '*', port: 8443, ssl: { enable: true } });
    expect(body.listeners.tcp[1]).toEqual({ id: 'mcp', ipAddress: '0.0.0.0', port: 7000, maxConnections: 50 });
    expect(await screen.findByText('Changes pending restart')).toBeInTheDocument();
  });

  it('shows listener problems at their fields and in the summary, and does not save', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Gateway listeners' }));
    fireEvent.click(section.getByRole('button', { name: /Add HTTP listener/ }));
    const added = listenerCard('HTTP listener 3');
    type(added.getByLabelText('Port'), '9000');
    type(listenerCard('resp').getByLabelText('ID'), 'REST');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(added.getByLabelText('ID')).toHaveAttribute('aria-invalid', 'true');
    expect(added.getByText('An ID is required.')).toBeInTheDocument();
    expect(added.getByText('Port 9000 is the management port; use another port.')).toBeInTheDocument();
    expect(listenerCard('REST').getByText('ID REST is already used by another listener.')).toBeInTheDocument();
    expect(screen.getByText('HTTP listener 3: An ID is required.')).toBeInTheDocument();
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('turns keep-alive off for one listener and adds new listeners with it on', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Gateway listeners' }));
    const rest = listenerCard('rest');
    expect(rest.getByLabelText('Keep-alive')).toBeChecked();
    fireEvent.click(rest.getByLabelText('Keep-alive'));
    fireEvent.click(section.getByRole('button', { name: /Add HTTP listener/ }));
    const added = listenerCard('HTTP listener 3');
    expect(added.getByLabelText('Keep-alive')).toBeChecked();
    type(added.getByLabelText('ID'), 'admin');
    type(added.getByLabelText('Port'), '8100');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.listeners.http[0].io).toEqual({ enableKeepAlive: false });
    expect(body.listeners.http[2].io).toEqual({ enableKeepAlive: true });
    expect(body.listenerRenames).toBeUndefined();
  });

  it('renames a listener after showing how many endpoints follow (settings-file ones too), and sends the rename', async () => {
    const c = client();
    c.getListenerReferences = vi.fn().mockResolvedValue({
      listenerId: 'rest',
      endpoints: ['orders', 'shop'],
      tcpEndpoints: [],
      settingsFileEndpoints: ['legacy'],
      settingsFileTcpEndpoints: [],
      renameConflicts: [],
    });
    c.updateSettings.mockResolvedValue({ listenerRenames: [{ from: 'rest', to: 'api', endpointsUpdated: 3, tcpEndpointsUpdated: 0 }] });
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByRole('region', { name: 'Gateway listeners' });
    type(listenerCard('rest').getByLabelText('ID'), 'api');
    expect(listenerCard('api').getByText('Renamed from rest. Endpoints that name rest are updated when you save.')).toBeInTheDocument();
    // The hint then says what the save updates, from the server's preview of this rename.
    expect(
      await listenerCard('api').findByText(
        'Renamed from rest. 3 endpoint(s) and 0 TCP endpoint(s) that name rest are updated when you save.'
      )
    ).toBeInTheDocument();
    expect(c.getListenerReferences).toHaveBeenCalledWith('rest', 'api');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByText('Rename listeners?')).toBeInTheDocument();
    expect(dialog.getByText('rest to api: 3 endpoint(s) and 0 TCP endpoint(s) will be updated.')).toBeInTheDocument();
    expect(c.updateSettings).not.toHaveBeenCalled();
    fireEvent.click(dialog.getByRole('button', { name: 'Save and rename' }));

    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.listeners.http[0].id).toBe('api');
    expect(body.listenerRenames).toEqual([{ from: 'rest', to: 'api' }]);
  });

  it('says in the hint why the server would refuse a rename, and does not save it', async () => {
    const reason =
      "Listener 'resp' cannot be renamed to 'redis': TCP endpoint(s) cache name 'resp' and TCP endpoint(s) stale already name 'redis'; a TCP listener has at most one TCP endpoint.";
    const c = client();
    c.getListenerReferences = vi.fn().mockResolvedValue({
      listenerId: 'resp',
      endpoints: [],
      tcpEndpoints: ['cache'],
      settingsFileEndpoints: [],
      settingsFileTcpEndpoints: [],
      renameConflicts: [`ListenerRenameTcpEndpointConflict: ${reason}`],
    });
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByRole('region', { name: 'Gateway listeners' });
    type(listenerCard('resp').getByLabelText('ID'), 'redis');
    expect(
      await listenerCard('redis').findByText(`Renamed from resp, but the save would refuse this rename: ${reason}`)
    ).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(`Listener resp cannot be renamed to redis: ${reason}`)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('removes a listener only after the in-app confirmation', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByRole('region', { name: 'Gateway listeners' });
    fireEvent.click(screen.getByRole('button', { name: 'Remove listener resp' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByText('Remove listener resp?')).toBeInTheDocument();
    fireEvent.click(dialog.getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(screen.queryByRole('group', { name: /^resp/ })).toBeNull());
    expect(screen.getByText('No TCP listeners.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].listeners.tcp).toEqual([]);
  });

  it('keeps a stored certificate password masked and shows a server rejection at its field', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => {
      const base = settings();
      base.listeners.http[1].ssl = { enable: true, pfxCertificateFile: '/certs/s3.pfx', pfxCertificatePassword: SECRET };
      return base;
    });
    c.updateSettings.mockRejectedValue(
      new ApiError(400, {
        error: 'BadRequest',
        description: 'Invalid settings: HttpListenersRequired: 1 endpoint(s) are configured but Listeners.Http is empty.',
        context: [{ code: 'HttpListenersRequired', message: 'endpoints need a listener', listener: null, field: 'Listeners.Http' }],
      })
    );
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByRole('region', { name: 'Gateway listeners' });
    const password = listenerCard('s3').getByLabelText('Certificate password');
    expect(password).toHaveValue('');
    expect(password).toHaveAttribute('placeholder', 'Stored (leave empty to keep)');
    type(listenerCard('s3').getByLabelText('Port'), '8002');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].listeners.http[1].ssl.pfxCertificatePassword).toBe(SECRET);
    expect(await screen.findByText('Endpoints are configured, so at least one HTTP listener is needed.')).toBeInTheDocument();
  });

  it('explains a save refused because the instance has no settings file', async () => {
    const c = client();
    c.updateSettings.mockRejectedValue(
      new ApiError(409, {
        error: 'SettingsFileDisabled',
        description: 'This instance runs embedded with no settings file (server text).',
      })
    );
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.click((await managementSection()).getByLabelText('Require client certificates (mutual TLS)'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const explained = 'This instance runs inside another application without a settings file, so settings cannot be saved here. The application sets them in its own code.';
    expect(await screen.findByText(explained)).toBeInTheDocument();
    expect(screen.queryByText(/server text/)).not.toBeInTheDocument();
    expect(mocks.app.showError).toHaveBeenCalledWith('Failed to save settings: ' + explained);
  });

  it('reports a shared state store supplied by the host application and does not send it back (7.2.0)', async () => {
    const c = client();
    c.getSettings = vi.fn().mockImplementation(async () => ({
      ...settings(),
      sharedState: { store: 'Memory' },
      sharedStateStoreInUse: 'host:kv-main',
      learnedAffinityStoreInUse: 'host:kv-main',
      restartRequiredNote: 'SharedState is stored and takes effect after a restart only on an instance without a host store.',
    }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Shared state store' }));
    const note = section.getByTestId('host-store-note');
    expect(note).toHaveTextContent('This instance uses the shared state store supplied by the host application: host:kv-main.');
    expect(note).toHaveTextContent('SharedState is stored and takes effect after a restart only on an instance without a host store.');
    expect(note).not.toHaveTextContent('Learned affinity on this instance');
    fireEvent.click((await managementSection()).getByLabelText('Require client certificates (mutual TLS)'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.sharedStateStoreInUse).toBeUndefined();
    expect(body.learnedAffinityStoreInUse).toBeUndefined();
    expect(body.restartRequiredNote).toBeUndefined();
  });

  it('names only the learned affinity store when the host supplies just that one, and shows nothing without a host store', async () => {
    const c = client();
    c.getSettings = vi.fn().mockImplementation(async () => ({ ...settings(), learnedAffinityStoreInUse: 'host:sessions' }));
    mocks.auth.apiClient = c;
    const { unmount } = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Shared state store' }));
    expect(section.getByTestId('host-store-note')).toHaveTextContent('Learned affinity on this instance uses the store supplied by the host application: host:sessions.');
    unmount();
    mocks.auth.apiClient = client();
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const plain = within(await screen.findByRole('region', { name: 'Shared state store' }));
    expect(plain.queryByTestId('host-store-note')).toBeNull();
  });

  it('saves forwarding, CORS, error templates, and keeps the masked secret', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.click((await managementSection()).getByLabelText('Require client certificates (mutual TLS)'));
    type(screen.getByLabelText('Trusted proxies'), '10.0.0.0/8');
    fireEvent.keyDown(screen.getByLabelText('Trusted proxies'), { key: 'Enter' });
    fireEvent.click(screen.getByLabelText('Send X-Forwarded-Port'));
    fireEvent.click(screen.getByLabelText('Emit CORS headers'));
    fireEvent.click(screen.getByRole('button', { name: /Add template/ }));
    expect(screen.getByText(/A secret is stored/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.restartRequiredSettings).toBeUndefined();
    expect(body.runtimeEditableSettings).toBeUndefined();
    expect(body.futureSetting).toEqual({ a: 1 });
    expect(body.affinityCookieSecret).toBe(SECRET);
    expect(body.database.password).toBe(SECRET);
    expect(body.management.ssl.mutuallyAuthenticate).toBe(true);
    expect(body.listeners.http).toHaveLength(2);
    expect(body.forwarding).toMatchObject({ trustedProxies: ['10.0.0.0/8'], sendXForwardedPort: false });
    expect(body.cors.enabled).toBe(true);
    expect(body.errorResponses).toEqual([{ statusCode: 500, contentType: 'application/json', body: '' }]);
    // A restart-required field changed.
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringMatching(/restart/i));
  });

  it('edits the shutdown timings live and shows the stop period guidance once a grace period is set', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const grace = await screen.findByLabelText('Readiness grace (ms)');
    expect(grace.closest('.settings-field')).not.toHaveTextContent('Restart required');
    expect(screen.queryByText(/stop_grace_period/)).toBeNull();
    type(grace, '5000');
    type(screen.getByLabelText('Drain timeout (ms)'), '20000');
    expect(screen.getByText(/stop_grace_period to at least 25s/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].shutdown).toEqual({ readinessGraceMs: 5000, drainTimeoutMs: 20000 });
  });

  it('turns on closing WebSockets at the drain timeout and saves it with the shutdown settings', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const box = await screen.findByLabelText('Close WebSockets at the drain timeout');
    expect(box).not.toBeChecked();
    expect(box).toHaveAttribute('title', i18n.t('settings.fieldCloseWebSocketsAtDrainTimeoutTip'));
    fireEvent.click(box);
    expect(box).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].shutdown.closeWebSocketsAtDrainTimeout).toBe(true);
  });

  it('edits the hook buffer budget as a restart-required setting (7.2.0)', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const section = within(await screen.findByRole('region', { name: 'Hook buffers' }));
    const total = section.getByLabelText('Total hook buffer limit (bytes)');
    expect(total.closest('.settings-field')).toHaveTextContent('Restart required');
    expect(total).toHaveAttribute('max', '68719476736');
    type(total, '1073741824');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].hookBuffers).toEqual({ maxTotalBytes: 1073741824 });
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringMatching(/restart/i));
  });

  it('edits the Prometheus scrape endpoint settings (7.4.0)', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const enable = await screen.findByLabelText('Prometheus scrape endpoint');
    expect(enable).toHaveAttribute('title', i18n.t('settings.fieldTelemetryPrometheusEnableTip'));
    expect(enable.closest('.settings-field')).toHaveTextContent('Restart required');
    expect(enable).not.toBeChecked();
    fireEvent.click(enable);
    const path = screen.getByLabelText('Prometheus path');
    expect(path.closest('.settings-field')).toHaveTextContent('Restart required');
    type(path, '/ops/metrics');
    const auth = screen.getByLabelText('Require a token to scrape');
    expect(auth.closest('.settings-field')).not.toHaveTextContent('Restart required');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].telemetry.metrics.prometheus).toEqual(expect.objectContaining({ enable: true, path: '/ops/metrics' }));
  }, 20000);

  it('shows the instance readiness panel', async () => {
    const c = client();
    c.getInstanceStatus = vi.fn().mockResolvedValue({ state: 'Drained', ready: false, drained: true, changedUtc: '2026-12-07T10:00:00Z' });
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByRole('heading', { name: 'Instance readiness' })).toBeInTheDocument();
    expect(await screen.findByText('Drained')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Undrain instance' })).toBeEnabled();
  });

  it('sends a changed affinity secret', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    type(await screen.findByLabelText('Affinity cookie secret'), 'shared-secret-value');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].affinityCookieSecret).toBe('shared-secret-value');
    // Scripts come only from the settings file (7.5.0); the server refuses a changed section.
    expect(c.updateSettings.mock.calls[0][0]).not.toHaveProperty('scripting');
  });

  it('shows every section expanded with a titled heading and no collapse toggles', async () => {
    mocks.auth.apiClient = client();
    const { container } = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByLabelText('Management port');
    const headings = screen.getAllByRole('heading', { level: 2 });
    const names = headings.map((h) => h.textContent);
    for (const name of ['Management listener', 'Gateway listeners', 'Logging', 'Database', 'Forwarding', 'CORS (global default)', 'Error responses', 'Session affinity', 'Blocked Headers']) {
      expect(names).toContain(name);
    }
    headings.forEach((h) => expect(h.getAttribute('title')).toBeTruthy());
    expect(container.querySelector('[aria-expanded]')).toBeNull();
    // Fields from formerly collapsed sections render without any clicks.
    expect(screen.getByLabelText('Trusted proxies')).toBeInTheDocument();
    expect(screen.getByLabelText('Affinity cookie secret')).toBeInTheDocument();
    // Global blocked headers are a paged collection of their own; the section links to that page.
    expect(screen.getByRole('button', { name: /Open Blocked Headers/ }).getAttribute('title')).toMatch(/Blocked Headers page/);
  });

  it('round-trips a blocked-header list the server still sends without editing it', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), blockedHeaders: ['host'] }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    type(await screen.findByLabelText('Affinity cookie secret'), 'shared-secret-value');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].blockedHeaders).toEqual(['host']);
  });

  it('gives every settings control and label a tooltip', async () => {
    mocks.auth.apiClient = client();
    const { container } = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByLabelText('Management port');
    const untitled = [...container.querySelectorAll('.settings-sections input, .settings-sections select, .settings-sections textarea, .settings-sections button, .settings-sections label, .settings-view .sb-page-header button, .settings-footer button')]
      .filter((el) => !tipOf(el))
      .map((el) => el.outerHTML.slice(0, 100));
    expect(untitled).toEqual([]);
    expect((await managementSection()).getByLabelText('Require client certificates (mutual TLS)').getAttribute('title')).toMatch(/client certificate/i);
  });

  it('edits the response cache store as restart-required and saves it', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({
      ...settings(),
      responseCache: { store: 'Memory', memoryMaxBytes: 67108864, pepperX: { url: 'http://localhost:8100', container: 'switchboard-cache', timeoutMs: 2000 } },
    }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const store = await screen.findByLabelText('Store');
    expect(store.closest('.settings-field')).toHaveTextContent('Restart required');
    fireEvent.change(store, { target: { value: 'PepperX' } });
    type(screen.getByLabelText('PepperX URL'), 'http://pepperx:8000');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].responseCache).toEqual({
      store: 'PepperX',
      memoryMaxBytes: 67108864,
      pepperX: { url: 'http://pepperx:8000', container: 'switchboard-cache', timeoutMs: 2000 },
    });
  });

  it('switches the response cache to Redis, keeps a masked password, and saves', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({
      ...settings(),
      responseCache: {
        store: 'Memory',
        memoryMaxBytes: 67108864,
        pepperX: { url: 'http://localhost:8100', container: 'switchboard-cache', timeoutMs: 2000 },
        redis: { endpoint: 'localhost:6379', password: '********', database: 0, keyPrefix: 'switchboard-cache:', timeoutMs: 2000 },
      },
    }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const store = await screen.findByLabelText('Store');
    fireEvent.change(store, { target: { value: 'Redis' } });
    type(screen.getByLabelText('Redis endpoint'), 'redis:6379');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].responseCache).toMatchObject({
      store: 'Redis',
      redis: { endpoint: 'redis:6379', password: '********', database: 0, keyPrefix: 'switchboard-cache:', timeoutMs: 2000 },
    });
  });

  it('blocks saving Redis without an endpoint', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), responseCache: { store: 'Memory', redis: { endpoint: '' } } }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.change(await screen.findByLabelText('Store'), { target: { value: 'Redis' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Redis endpoint is required.');
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('blocks saving an unreachable PepperX URL', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), responseCache: { store: 'Memory', pepperX: { url: '', container: 'c' } } }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.change(await screen.findByLabelText('Store'), { target: { value: 'PepperX' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('PepperX URL must be an absolute http or https URL.');
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('shows cache statistics and purges one path after confirmation', async () => {
    const c = client();
    c.getCacheStats = vi.fn().mockResolvedValue({ store: 'memory', entries: 4, bytes: 2048, hits: 28, misses: 8, revalidations: 2, stale: 2, bypasses: 0, stores: 9, endpoints: ['catalog'] });
    c.purgeCache = vi.fn().mockResolvedValue({ deletedKeys: 2 });
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const hitRatio = (await screen.findByText('Hit ratio')).closest('.pol-cache__stat');
    expect(hitRatio).toHaveTextContent('80');
    expect((await screen.findByText('Stale')).closest('.pol-cache__stat')).toHaveTextContent('2');
    expect(screen.getByText(/Endpoints with caching on: catalog/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Endpoint'), { target: { value: 'catalog' } });
    fireEvent.change(screen.getByLabelText('What to delete'), { target: { value: 'path' } });
    const purge = screen.getByRole('button', { name: 'Purge' });
    expect(purge).toBeDisabled();
    type(screen.getByLabelText('Path and query'), '/api/items?page=2');
    fireEvent.click(purge);
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('/api/items?page=2');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Purge' }));
    await waitFor(() => expect(c.purgeCache).toHaveBeenCalledWith({ endpointIdentifier: 'catalog', path: '/api/items?page=2' }));
    expect(await screen.findByText(/Keys deleted: 2/)).toBeInTheDocument();
    expect(c.getCacheStats).toHaveBeenCalledTimes(2);
  });

  it('shows cache statistics read-only to non-admins', async () => {
    const c = client();
    c.getCacheStats = vi.fn().mockResolvedValue({ store: 'pepperx', hits: 0, misses: 0, revalidations: 0, bypasses: 0, stores: 0, endpoints: [] });
    c.purgeCache = vi.fn();
    mocks.auth.apiClient = c;
    mocks.auth.isAdmin = false;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect((await screen.findByText('Keys')).closest('.pol-cache__stat')).toHaveTextContent('Not reported');
    expect(screen.getByText('Read-only credentials cannot purge the cache.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Purge' })).toBeDisabled();
  });

  it('says so when the server has no response cache', async () => {
    const c = client();
    c.getCacheStats = vi.fn().mockRejectedValue(new ApiError(404, { description: 'The response cache is not available' }));
    c.purgeCache = vi.fn();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('This server does not report a response cache.')).toBeInTheDocument();
  });

  const acmeSettings = () => ({
    enable: false,
    directoryUrl: 'https://acme-v02.api.letsencrypt.org/directory',
    email: null,
    acceptTermsOfService: false,
    hostNames: [],
    includeEndpointHosts: true,
    renewBeforeDays: 30,
    httpChallengePort: 80,
    redirectHttpToHttps: true,
    externalAccountKeyId: 'kid-1',
    externalAccountHmacKey: SECRET,
    trustedCaCertificateFile: null,
    keyType: 'EcdsaP256',
  });

  it('edits automatic TLS as restart-required and saves the host list, keeping the masked HMAC key', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), acme: acmeSettings() }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const enable = await screen.findByLabelText('Obtain certificates automatically');
    expect(enable.closest('.settings-field')).toHaveTextContent('Restart required');
    fireEvent.click(enable);
    fireEvent.click(screen.getByLabelText("I accept the ACME service's terms of service"));
    const hosts = screen.getByLabelText('Host names');
    type(hosts, 'Example.com, www.example.com ');
    expect(hosts).toHaveValue('Example.com, www.example.com ');
    fireEvent.change(screen.getByLabelText('Certificate key'), { target: { value: 'Rsa2048' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].acme).toMatchObject({
      enable: true,
      acceptTermsOfService: true,
      hostNames: ['Example.com', 'www.example.com'],
      keyType: 'Rsa2048',
      externalAccountKeyId: 'kid-1',
      externalAccountHmacKey: SECRET,
    });
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringMatching(/restart/i));
  });

  it('blocks enabling automatic TLS without the terms, with a wildcard host, or with half an account binding', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), acme: { ...acmeSettings(), externalAccountKeyId: '', directoryUrl: 'http://acme.local/dir' } }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.click(await screen.findByLabelText('Obtain certificates automatically'));
    type(screen.getByLabelText('Host names'), '*.example.com 10.0.0.1');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('the ACME directory URL must be an https:// URL');
    expect(alert).toHaveTextContent("accept the ACME service's terms of service");
    expect(alert).toHaveTextContent('"*.example.com" cannot be certified');
    expect(alert).toHaveTextContent('"10.0.0.1" cannot be certified');
    expect(alert).toHaveTextContent('give both the external account key ID and the HMAC key, or neither');
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('blocks saving more host names than one certificate order takes, with a clear message', async () => {
    const c = client();
    c.getSettings.mockImplementation(async () => ({ ...settings(), acme: acmeSettings() }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const names = Array.from({ length: 101 }, (_, i) => `h${i}.example.com`).join(' ');
    type(await screen.findByLabelText('Host names'), names);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('one certificate order takes at most 100 host names, and 101 are listed. Remove 1 of them.');
    expect(c.updateSettings).not.toHaveBeenCalled();

    type(screen.getByLabelText('Host names'), Array.from({ length: 100 }, (_, i) => `h${i}.example.com`).join(' '));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].acme.hostNames).toHaveLength(100);
  });

  it('shows the host names left out of the certificate past the order limit, with the full count', async () => {
    const c = client();
    c.getAcmeStatus = vi.fn().mockResolvedValue(
      acmeStatus({ skippedHostNames: [], excludedHostNames: ['z1.example.com', 'z2.example.com'], excludedHostNameCount: 5 })
    );
    c.renewAcmeCertificate = vi.fn();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const note = await screen.findByText(/Left out of the certificate/);
    expect(note).toHaveTextContent('one order takes at most 100 names (5 left out): z1.example.com, z2.example.com, and 3 more');
    expect(note.getAttribute('title')).toMatch(/at most 100 names/);
  });

  it('shows no left-out note when every name fits', async () => {
    const c = client();
    c.getAcmeStatus = vi.fn().mockResolvedValue(acmeStatus({ excludedHostNames: [], excludedHostNameCount: 0 }));
    c.renewAcmeCertificate = vi.fn();
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('Certificate issued')).toBeInTheDocument();
    expect(screen.queryByText(/Left out of the certificate/)).toBeNull();
  });

  const acmeStatus = (over = {}) => ({
    enabled: true,
    directoryUrl: 'https://acme-staging-v02.api.letsencrypt.org/directory',
    hostNames: ['example.com', 'www.example.com'],
    skippedHostNames: ['*.example.com'],
    renewBeforeDays: 30,
    certificate: {
      subject: 'CN=example.com',
      issuer: 'CN=(STAGING) Ersatz Edamame E1',
      dnsNames: ['example.com', 'www.example.com'],
      notBeforeUtc: '2026-12-01T00:00:00Z',
      notAfterUtc: '2027-03-01T00:00:00Z',
      thumbprint: 'AB',
      serialNumber: '01',
      placeholder: false,
    },
    renewalDueUtc: '2027-01-30T00:00:00Z',
    lastAttemptUtc: '2026-12-01T00:00:00Z',
    lastSuccessUtc: '2026-12-01T00:00:00Z',
    nextCheckUtc: '2026-12-05T12:00:00Z',
    lastError: null,
    renewing: false,
    renewals: 1,
    failures: 0,
    ...over,
  });

  it('shows the certificate status and renews after confirmation', async () => {
    const c = client();
    c.getAcmeStatus = vi.fn().mockResolvedValue(acmeStatus());
    c.renewAcmeCertificate = vi.fn().mockResolvedValue(acmeStatus({ renewals: 2, certificate: { ...acmeStatus().certificate, notAfterUtc: '2027-03-05T00:00:00Z' } }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('Certificate issued')).toBeInTheDocument();
    expect(screen.getByText('Issuer').closest('.pol-cache__stat')).toHaveTextContent('Ersatz Edamame');
    expect(screen.getByText(/Not certified .*\*\.example\.com/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Renew now' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('example.com and www.example.com');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Renew now' }));
    await waitFor(() => expect(c.renewAcmeCertificate).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/Renewed\. The new certificate is valid until/)).toBeInTheDocument();
    expect(screen.getByText('Issued / failed').closest('.pol-cache__stat')).toHaveTextContent('2 / 0');
  });

  it('shows a failed renewal and the placeholder state, read-only for non-admins', async () => {
    const c = client();
    c.getAcmeStatus = vi.fn().mockResolvedValue(acmeStatus({
      certificate: { ...acmeStatus().certificate, issuer: 'CN=example.com', placeholder: true },
      renewalDueUtc: null,
      lastSuccessUtc: null,
      lastError: 'Validation of example.com failed: connection refused',
    }));
    c.renewAcmeCertificate = vi.fn();
    mocks.auth.apiClient = c;
    mocks.auth.isAdmin = false;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('Waiting for a certificate')).toBeInTheDocument();
    expect(screen.getByText('Issuer').closest('.pol-cache__stat')).toHaveTextContent('Temporary self-signed certificate');
    expect(screen.getByText('Last issued').closest('.pol-cache__stat')).toHaveTextContent('Never');
    expect(screen.getByText(/Last attempt failed: Validation of example.com failed/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Renew now' })).toBeDisabled();
    expect(screen.getByText('Read-only access: you can see the status but not renew.')).toBeInTheDocument();
  });

  it('reports a failed renew, automatic TLS off, and a server without it', async () => {
    const c = client();
    c.getAcmeStatus = vi.fn().mockResolvedValue(acmeStatus());
    c.renewAcmeCertificate = vi.fn().mockRejectedValue(new ApiError(502, { description: 'The certificate was not renewed: rateLimited' }));
    mocks.auth.apiClient = c;
    const { unmount } = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    fireEvent.click(await screen.findByRole('button', { name: 'Renew now' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Renew now' }));
    expect(await screen.findByText(/not renewed: rateLimited/)).toBeInTheDocument();
    expect(c.getAcmeStatus).toHaveBeenCalledTimes(2);
    unmount();

    c.getAcmeStatus = vi.fn().mockResolvedValue({ enabled: false, directoryUrl: 'https://acme-v02.api.letsencrypt.org/directory', renewBeforeDays: 30 });
    const second = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('Automatic TLS is off. Turn it on above, save, and restart.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Renew now' })).toBeNull();
    second.unmount();

    c.getAcmeStatus = vi.fn().mockRejectedValue(new ApiError(404, { description: 'Not found' }));
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    expect(await screen.findByText('This server does not report automatic TLS.')).toBeInTheDocument();
  });

  it('validates before saving and surfaces server errors', async () => {
    const c = client();
    c.updateSettings.mockRejectedValue(new ApiError(400, { description: 'Invalid settings: CORS origin must include a scheme.' }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    type(await screen.findByLabelText('Trusted proxies'), 'proxy.local');
    fireEvent.keyDown(screen.getByLabelText('Trusted proxies'), { key: 'Enter' });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("'proxy.local' is not a valid address or CIDR range.");
    expect(c.updateSettings).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Remove proxy.local' }));
    fireEvent.click(screen.getByLabelText('Send X-Forwarded-Host'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/CORS origin must include a scheme/)).toBeInTheDocument();
  });

  it('edits the analytics and TCP session history settings, marking InstanceId and RecorderStripes restart-required', async () => {
    const c = client();
    const base = settings();
    c.getSettings.mockImplementation(async () => ({
      ...base,
      analytics: { enable: true, instanceId: null, flushIntervalSeconds: 15, sampleIntervalSeconds: 60, minuteRetentionHours: 26, quarterHourRetentionDays: 8, hourRetentionDays: 35, sixHourRetentionDays: 90, maxSeries: 2000, recorderStripes: 0, excludePaths: [], slowRequestThresholdMs: 1000, slowRequestMaxPerMinute: 60, slowRequestRetentionDays: 7, captureClients: true, largeBodyThresholdBytes: 104857600 },
      tcpSessionHistory: { enable: true, retentionDays: 7 },
      restartRequiredSettings: [...base.restartRequiredSettings, 'Analytics.InstanceId', 'Analytics.RecorderStripes'],
    }));
    mocks.auth.apiClient = c;
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const analytics = within(await screen.findByRole('region', { name: 'Analytics' }));
    expect(analytics.getByLabelText('Instance ID').closest('.settings-field')).toHaveTextContent('Restart required');
    expect(analytics.getByLabelText('Recorder stripes').closest('.settings-field')).toHaveTextContent('Restart required');
    expect(analytics.getByLabelText('Flush interval (seconds)').closest('.settings-field')).toHaveTextContent('Applies live');
    expect(analytics.getByLabelText('Most series')).toHaveValue(2000);

    type(analytics.getByLabelText('Flush interval (seconds)'), '90');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Flush interval (seconds) must be between 5 and 60.');
    expect(c.updateSettings).not.toHaveBeenCalled();

    type(analytics.getByLabelText('Flush interval (seconds)'), '30');
    type(analytics.getByLabelText('Instance ID'), 'sb-a:9000');
    const tcp = within(screen.getByRole('region', { name: 'TCP session history' }));
    type(tcp.getByLabelText('Retention (days)'), '14');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.analytics.flushIntervalSeconds).toBe(30);
    expect(body.analytics.instanceId).toBe('sb-a:9000');
    expect(body.tcpSessionHistory.retentionDays).toBe(14);
    expect(await screen.findByText('Changes pending restart')).toBeInTheDocument();
  });

  it('shows the storage size under a retention field (AN-70) without a forecast (UT-15), and nothing when storage fails', async () => {
    const storage = keysToCamelCase(JSON.parse(readFileSync(resolve(process.cwd(), 'src/test/fixtures/analytics/storage/storage-sqlite.json'), 'utf8')));
    const minute = storage.tiers.find((tier) => tier.bucketMinutes === 1);
    const c = client();
    const base = settings();
    c.getSettings.mockImplementation(async () => ({
      ...base,
      analytics: { enable: true, minuteRetentionHours: 26, quarterHourRetentionDays: 8, hourRetentionDays: 35, sixHourRetentionDays: 90, maxSeries: 2000, captureClients: true },
      tcpSessionHistory: { enable: true, retentionDays: 0 },
    }));
    c.getAnalyticsStorage = vi.fn().mockResolvedValue(storage);
    mocks.auth.apiClient = c;
    const { unmount } = render(<MemoryRouter><SettingsView /></MemoryRouter>);
    const analytics = within(await screen.findByRole('region', { name: 'Analytics' }));
    const field = analytics.getByLabelText('One-minute tier retention (hours)').closest('.settings-field');
    expect(field).toHaveAttribute('id', 'setting-analytics-minuteRetentionHours');
    const note = await within(field).findByTestId('storage-effect-analytics.minuteRetentionHours');
    expect(note).toHaveTextContent(i18n.t('storage.settings.now', { current: formatBytes(minute.bytes, 'en') }));

    // Editing the value changes no figure: there is no forecast of the size at the new value.
    type(analytics.getByLabelText('One-minute tier retention (hours)'), '13');
    expect(note.textContent).toBe(i18n.t('storage.settings.now', { current: formatBytes(minute.bytes, 'en') }));

    const tcp = within(screen.getByRole('region', { name: 'TCP session history' }));
    expect(tcp.getByTestId('storage-effect-tcpSessionHistory.retentionDays')).toHaveTextContent(i18n.t('storage.settings.unbounded'));
    unmount();

    c.getAnalyticsStorage = vi.fn().mockRejectedValue(new ApiError(404, { description: 'Not found' }));
    render(<MemoryRouter><SettingsView /></MemoryRouter>);
    await screen.findByRole('region', { name: 'Analytics' });
    await waitFor(() => expect(c.getAnalyticsStorage).toHaveBeenCalled());
    expect(screen.queryByTestId('storage-effect-analytics.minuteRetentionHours')).toBeNull();
  });
});

describe('CredentialsView API key endpoints', () => {
  const credential = {
    guid: 'c1',
    userGuid: 'u1',
    name: 'ci',
    description: 'keep me',
    active: true,
    isReadOnly: false,
    bearerToken: 'tok-123456',
    apiKeyEndpoints: ['*'],
    isExpired: false,
    isValid: true,
  };

  function client() {
    return {
      enumerateCredentials: vi.fn().mockResolvedValue(page([credential, { ...credential, guid: 'c2', name: 'scoped', apiKeyEndpoints: ['ep-one', 'ep-two'] }])),
      enumerateUsers: vi.fn(pagedFrom([{ guid: 'u1', username: 'admin' }])),
      getUser: vi.fn(async (guid) => (guid === 'u1' ? { guid: 'u1', username: 'admin' } : null)),
      enumerateEndpoints: vi.fn(pagedFrom([{ identifier: 'ep-one' }, { identifier: 'ep-two' }])),
      updateCredential: vi.fn().mockResolvedValue(credential),
      createCredential: vi.fn().mockResolvedValue({ ...credential, bearerToken: 'new' }),
    };
  }

  it('shows the API key scope badge', async () => {
    mocks.auth.apiClient = client();
    render(<CredentialsView />);
    expect(await screen.findByText('API key: all')).toBeInTheDocument();
    expect(screen.getByText('API key: 2')).toBeInTheDocument();
  });

  it('edits ApiKeyEndpoints and preserves other fields', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    fireEvent.click(await screen.findByText('ci'));
    const picker = screen.getByRole('group', { name: 'API key endpoints' });
    fireEvent.click(within(picker).getByLabelText('All endpoints (*)'));
    const box = within(picker).getByRole('combobox', { name: 'Add an endpoint…' });
    fireEvent.focus(box);
    type(box, 'two');
    fireEvent.click(await screen.findByRole('option', { name: 'ep-two' }));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateCredential).toHaveBeenCalledTimes(1));
    const [guid, body] = c.updateCredential.mock.calls[0];
    expect(guid).toBe('c1');
    expect(body.apiKeyEndpoints).toEqual(['ep-two']);
    expect(body.description).toBe('keep me');
    expect(body.isExpired).toBeUndefined();
    expect(body.isValid).toBeUndefined();
  });

  it('titles column headers, cell badges, and form fields', async () => {
    mocks.auth.apiClient = client();
    render(<CredentialsView />);
    await screen.findByText('API key: all');
    for (const name of ['Name', 'User', 'Bearer Token', 'Status']) {
      const header = screen.getByRole('columnheader', { name: new RegExp(name) });
      expect(header.getAttribute('title')).toBeTruthy();
      expect(header.getAttribute('title')).not.toBe(name);
    }
    expect(screen.getByText('API key: 2').getAttribute('title')).toMatch(/ep-one, ep-two/);
    expect(screen.getAllByText('Active')[0].getAttribute('title')).toMatch(/accepted/);
    expect(screen.getAllByText('••••3456')[0].getAttribute('title')).toMatch(/last 4/);
    expect(screen.getByRole('button', { name: /Add Credential/ }).getAttribute('title')).toMatch(/shown only once/);
    fireEvent.click(screen.getByText('scoped'));
    const picker = screen.getByRole('group', { name: 'API key endpoints' });
    expect((await within(picker).findByLabelText('ep-one')).getAttribute('title')).toMatch(/Accept this token as an API key on endpoint ep-one/);
    expect(screen.getByRole('button', { name: 'Update' }).getAttribute('title')).toMatch(/token stays the same/);
  });

  it('still loads when the endpoint list is unavailable', async () => {
    const c = client();
    c.enumerateEndpoints.mockRejectedValue(new ApiError(403, null));
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    fireEvent.click(await screen.findByText('scoped'));
    expect(await screen.findByLabelText('ep-one (not found)')).toBeChecked();
  });
});

describe('SettingsView certificates (7.4.0)', () => {
  const certificates = () => ({
    hostNames: ['shop.example.com'],
    maxConfiguredHostNames: 1000,
    issuer: 'Acme',
    issuerRules: [{ pattern: '*.internal', issuer: 'Internal' }],
    maxCertificates: 0,
    checkIntervalSeconds: 300,
    onDemand: { enable: false, askUrl: null, askTimeoutMs: 5000, allowedNames: [], handshakeTimeoutMs: 10000, maxIssuancesPerMinute: 10, maxConcurrentIssuances: 2, refusedCacheSeconds: 300, failureCacheSeconds: 600 },
    internalCa: { enable: true, name: 'Switchboard Internal CA', rootValidityDays: 3650, intermediateValidityDays: 365, leafValidityDays: 30, permittedNames: [] },
  });
  const settings = (extra = {}) => ({
    listeners: { http: [], tcp: [] },
    logging: {},
    forwarding: { trustedProxies: [] },
    cors: { enabled: false, allowedOrigins: [], allowedMethods: ['GET'], allowedHeaders: ['*'], exposedHeaders: [], allowCredentials: false, maxAgeSeconds: 600 },
    errorResponses: [],
    restartRequiredSettings: ['Certificates'],
    ...extra,
  });
  const client = (data) => ({
    getSettings: vi.fn().mockImplementation(async () => data),
    updateSettings: vi.fn().mockResolvedValue({}),
  });
  const renderSettings = () => render(<MemoryRouter><SettingsView /></MemoryRouter>);

  it('leaves the certificate sections out when the server sends no Certificates section', async () => {
    mocks.auth.apiClient = client(settings());
    renderSettings();
    await screen.findByRole('region', { name: 'Logging' });
    expect(screen.queryByRole('region', { name: 'Certificates' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'On-demand TLS' })).toBeNull();
  });

  it('edits names, the default issuer, and the issuer rules as restart-required and saves the section', async () => {
    const c = client(settings({ certificates: certificates() }));
    mocks.auth.apiClient = c;
    renderSettings();
    const section = within(await screen.findByRole('region', { name: 'Certificates' }));
    const hosts = section.getByLabelText('Host names');
    expect(hosts.closest('.settings-field')).toHaveTextContent('Restart required');
    expect(hosts.closest('.settings-fields')).toHaveClass('settings-fields--two');
    type(hosts, 'shop.example.com, 10.0.0.5');
    fireEvent.change(section.getByLabelText('Default issuer'), { target: { value: 'Internal' } });
    expect(section.getByLabelText('Pattern of rule 1')).toHaveValue('*.internal');
    fireEvent.click(section.getByRole('button', { name: 'Add rule' }));
    type(section.getByLabelText('Pattern of rule 2'), 'IP');
    fireEvent.change(section.getByLabelText('Issuer of rule 2'), { target: { value: 'Internal' } });
    fireEvent.click(section.getByRole('button', { name: 'Move rule 2 up' }));
    expect(section.getByLabelText('Pattern of rule 1')).toHaveValue('IP');
    fireEvent.click(section.getByRole('button', { name: 'Add rule' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const sent = c.updateSettings.mock.calls[0][0].certificates;
    expect(sent.hostNames).toEqual(['shop.example.com', '10.0.0.5']);
    expect(sent.issuer).toBe('Internal');
    // The blank rule added last is not sent.
    expect(sent.issuerRules).toEqual([{ pattern: 'IP', issuer: 'Internal' }, { pattern: '*.internal', issuer: 'Internal' }]);
    expect(sent.onDemand.askUrl).toBeNull();
    expect(keysToPascalCase(c.updateSettings.mock.calls[0][0]).Certificates.InternalCa.LeafValidityDays).toBe(30);
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringMatching(/restart/i));
  });

  it('warns when on-demand TLS has no allowed names or ask URL', async () => {
    mocks.auth.apiClient = client(settings({ certificates: certificates() }));
    renderSettings();
    const section = within(await screen.findByRole('region', { name: 'On-demand TLS' }));
    expect(section.queryByRole('note')).toBeNull();
    fireEvent.click(section.getByLabelText('Issue certificates on demand'));
    expect(section.getByRole('note')).toHaveTextContent('only names an issuer rule sends to the internal CA are issued on demand');
    type(section.getByLabelText('Allowed names'), '*.example.com');
    expect(section.queryByRole('note')).toBeNull();
  });

  it('blocks saving a name for the internal CA while the internal CA is off', async () => {
    const c = client(settings({ certificates: { ...certificates(), internalCa: { ...certificates().internalCa, enable: false } } }));
    mocks.auth.apiClient = c;
    renderSettings();
    const section = within(await screen.findByRole('region', { name: 'Certificates' }));
    type(section.getByLabelText('Host names'), 'db.internal');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent("'db.internal' is issued by the internal CA, but the internal CA is not enabled.");
    expect(c.updateSettings).not.toHaveBeenCalled();
  });

  it('shows the fields read-only for a read-only user, without rule buttons', async () => {
    mocks.auth.isAdmin = false;
    mocks.auth.apiClient = client(settings({ certificates: certificates() }));
    renderSettings();
    const section = within(await screen.findByRole('region', { name: 'Certificates' }));
    expect(section.getByLabelText('Host names')).toBeDisabled();
    expect(section.getByLabelText('Pattern of rule 1')).toBeDisabled();
    expect(section.queryByRole('button', { name: 'Add rule' })).toBeNull();
  });
});
