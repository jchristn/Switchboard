import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { ApiError } from '../../utils/api';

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
    getEndpoints: vi.fn().mockResolvedValue([endpoint]),
    getRoutes: vi.fn().mockResolvedValue([{ id: 1, endpointIdentifier: endpoint.identifier, httpMethod: 'GET', urlPattern: '/a' }]),
    getMappings: vi.fn().mockResolvedValue([{ id: 9, endpointIdentifier: endpoint.identifier, originIdentifier: 'o1' }]),
    getOrigins: vi.fn().mockResolvedValue([{ guid: 'og', identifier: 'o1', hostname: 'h', port: 80 }]),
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
    await waitFor(() => expect(client.getMappings).toHaveBeenCalled());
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
    fireEvent.click(within(screen.getByText('Endpoint One').closest('tr')).getByRole('button', { name: 'Actions' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: /Edit routes|View routes/ }));
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(client.getMappings).toHaveBeenCalled());
    fireEvent.click(within(dialog).getByRole('radio', { name: 'Policies' }));
    fireEvent.click(within(dialog).getByRole('tab', { name: /^Timeouts/ }));
    type(within(dialog).getByLabelText('Connect timeout (ms)'), '1500');
    expect(within(dialog).getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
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
      getOrigins: vi.fn().mockResolvedValue([origin]),
      getOriginsHealth: vi.fn().mockResolvedValue([]),
      updateOrigin: vi.fn().mockResolvedValue(origin),
      createOrigin: vi.fn().mockResolvedValue(origin),
    };
  }

  it('edits health check rules and connection settings and saves the whole record', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    fireEvent.click(screen.getByRole('button', { name: 'Health check rules' }));
    type(screen.getByLabelText('Expected status codes'), '200-299,301');
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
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
    fireEvent.click(screen.getByRole('button', { name: 'Health check rules' }));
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
      webserver: { hostname: 'localhost', port: 8000, ssl: { enable: false, mutuallyAuthenticate: false }, protocols: { enableHttp2: false, enableHttp3: false, enableHttp2Cleartext: false } },
      logging: { minimumSeverity: 0 },
      database: { type: 'Sqlite', password: SECRET },
      management: { adminToken: SECRET },
      requestHistory: {},
      openApi: {},
      telemetry: { otlp: {} },
      blockedHeaders: ['host'],
      forwarding: { trustedProxies: [], trustXForwardedHeaders: true, trustForwardedHeader: true, sendXForwardedFor: true, sendXForwardedProto: true, sendXForwardedHost: true, sendXForwardedPort: true },
      cors: { enabled: false, allowedOrigins: [], allowedMethods: ['GET'], allowedHeaders: ['*'], exposedHeaders: [], allowCredentials: false, maxAgeSeconds: 600 },
      errorResponses: [],
      affinityCookieSecret: SECRET,
      futureSetting: { a: 1 },
      restartRequiredSettings: ['Webserver.Hostname', 'Webserver.Port', 'Webserver.Ssl'],
      runtimeEditableSettings: ['Forwarding', 'Cors', 'ErrorResponses', 'AffinityCookieSecret'],
    };
  }
  const SECRET = '********';

  function client() {
    return {
      getSettings: vi.fn().mockImplementation(async () => settings()),
      updateSettings: vi.fn().mockResolvedValue({}),
    };
  }

  it('renders webserver protocol/TLS toggles as restart-required', async () => {
    mocks.auth.apiClient = client();
    render(<SettingsView />);
    for (const label of ['Enable HTTP/2', 'Enable HTTP/3', 'Enable HTTP/2 cleartext (h2c)', 'Require client certificates (mutual TLS)']) {
      const toggle = await screen.findByLabelText(label);
      expect(toggle.closest('.settings-field')).toHaveTextContent('Restart required');
    }
  });

  it('saves forwarding, CORS, error templates, and keeps the masked secret', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<SettingsView />);
    fireEvent.click(await screen.findByLabelText('Enable HTTP/2'));
    fireEvent.click(screen.getByRole('button', { name: 'Forwarding' }));
    type(screen.getByLabelText('Trusted proxies'), '10.0.0.0/8');
    fireEvent.keyDown(screen.getByLabelText('Trusted proxies'), { key: 'Enter' });
    fireEvent.click(screen.getByLabelText('Send X-Forwarded-Port'));
    fireEvent.click(screen.getByRole('button', { name: 'CORS (global default)' }));
    fireEvent.click(screen.getByLabelText('Emit CORS headers'));
    fireEvent.click(screen.getByRole('button', { name: 'Error responses' }));
    fireEvent.click(screen.getByRole('button', { name: /Add template/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Session affinity' }));
    expect(screen.getByText(/A secret is stored/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    const body = c.updateSettings.mock.calls[0][0];
    expect(body.restartRequiredSettings).toBeUndefined();
    expect(body.runtimeEditableSettings).toBeUndefined();
    expect(body.futureSetting).toEqual({ a: 1 });
    expect(body.affinityCookieSecret).toBe(SECRET);
    expect(body.database.password).toBe(SECRET);
    expect(body.webserver.protocols.enableHttp2).toBe(true);
    expect(body.forwarding).toMatchObject({ trustedProxies: ['10.0.0.0/8'], sendXForwardedPort: false });
    expect(body.cors.enabled).toBe(true);
    expect(body.errorResponses).toEqual([{ statusCode: 500, contentType: 'application/json', body: '' }]);
    // A restart-required field changed.
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringMatching(/restart/i));
  });

  it('sends a changed affinity secret', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<SettingsView />);
    fireEvent.click(await screen.findByRole('button', { name: 'Session affinity' }));
    type(screen.getByLabelText('Affinity cookie secret'), 'shared-secret-value');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(c.updateSettings).toHaveBeenCalledTimes(1));
    expect(c.updateSettings.mock.calls[0][0].affinityCookieSecret).toBe('shared-secret-value');
  });

  it('validates before saving and surfaces server errors', async () => {
    const c = client();
    c.updateSettings.mockRejectedValue(new ApiError(400, { description: 'Invalid settings: CORS origin must include a scheme.' }));
    mocks.auth.apiClient = c;
    render(<SettingsView />);
    fireEvent.click(await screen.findByRole('button', { name: 'Forwarding' }));
    type(screen.getByLabelText('Trusted proxies'), 'proxy.local');
    fireEvent.keyDown(screen.getByLabelText('Trusted proxies'), { key: 'Enter' });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("'proxy.local' is not a valid address or CIDR range.");
    expect(c.updateSettings).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Remove proxy.local' }));
    fireEvent.click(screen.getByLabelText('Send X-Forwarded-Host'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/CORS origin must include a scheme/)).toBeInTheDocument();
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
      getCredentials: vi.fn().mockResolvedValue([credential, { ...credential, guid: 'c2', name: 'scoped', apiKeyEndpoints: ['ep-one', 'ep-two'] }]),
      getUsers: vi.fn().mockResolvedValue([{ guid: 'u1', username: 'admin' }]),
      getEndpoints: vi.fn().mockResolvedValue([{ identifier: 'ep-one' }, { identifier: 'ep-two' }]),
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
    fireEvent.click(within(picker).getByLabelText('ep-two'));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateCredential).toHaveBeenCalledTimes(1));
    const [guid, body] = c.updateCredential.mock.calls[0];
    expect(guid).toBe('c1');
    expect(body.apiKeyEndpoints).toEqual(['ep-two']);
    expect(body.description).toBe('keep me');
    expect(body.isExpired).toBeUndefined();
    expect(body.isValid).toBeUndefined();
  });

  it('still loads when the endpoint list is unavailable', async () => {
    const c = client();
    c.getEndpoints.mockRejectedValue(new ApiError(403, null));
    mocks.auth.apiClient = c;
    render(<CredentialsView />);
    fireEvent.click(await screen.findByText('scoped'));
    expect(screen.getByLabelText('ep-one (not found)')).toBeChecked();
  });
});
