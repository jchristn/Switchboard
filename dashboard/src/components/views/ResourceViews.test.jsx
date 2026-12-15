import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import en from '../../i18n/locales/en/translation.json';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import EndpointsView, { endpointToForm, validateEndpointGeneral, buildEndpointSavePayload } from './EndpointsView';
import OriginsView, { originToForm, validateOriginGeneral, applyOriginType, healthTimeoutExceedsInterval, MIN_HEALTH_CHECK_INTERVAL_MS } from './OriginsView';
import RewritesView from './RewritesView';
import BlockedHeadersView from './BlockedHeadersView';
import { page, pagedFrom } from '../../test/enumeration';

const type = (el, value) => fireEvent.change(el, { target: { value } });
const t = (key, opts) => `${key}${opts ? JSON.stringify(opts) : ''}`;

// Asserts that a form control and its label both carry the expected tooltip.
function expectFieldTip(labelText, tip) {
  const input = screen.getByLabelText(labelText);
  expect(input).toHaveAttribute('title', tip);
  const label = document.querySelector(`label[for="${input.id}"]`);
  if (label) expect(label).toHaveAttribute('title', tip);
}

// Every column header (not the filter row under it) carries a tooltip.
function expectHeaderTips() {
  const headers = document.querySelectorAll('th[scope="col"]');
  expect(headers.length).toBeGreaterThan(0);
  headers.forEach((th) => expect(th.getAttribute('title')).toBeTruthy());
}

function endpointRecord(overrides = {}) {
  return {
    guid: 'g-1',
    identifier: 'ep-one',
    name: 'Endpoint One',
    loadBalancingMode: 'Weighted',
    timeoutMs: 30000,
    maxRequestBodySize: 1024,
    maxRetries: 2,
    retryOn5xx: false,
    includeAuthContextHeader: false,
    authContextHeader: 'x-sb-auth-context',
    logRequestFull: true,
    logRequestBody: true,
    logResponseBody: false,
    captureRequestHeaders: false,
    captureResponseHeaders: true,
    captureRequestBody: true,
    captureResponseBody: false,
    maxCaptureRequestBodySize: 1234,
    maxCaptureResponseBodySize: 5678,
    createdUtc: '2026-01-01T00:00:00Z',
    futureServerField: { keep: true },
    ...overrides,
  };
}

function endpointClient(endpoint = endpointRecord()) {
  const routes = [
    { id: 1, endpointIdentifier: endpoint.identifier, httpMethod: 'GET', urlPattern: '/api/{*rest}', requiresAuthentication: true },
  ];
  return {
    enumerateEndpoints: vi.fn(pagedFrom([endpoint])),
    enumerateRoutes: vi.fn(async (q = {}) => page(routes.filter((r) => !q.filters?.endpoint || r.endpointIdentifier === q.filters.endpoint))),
    enumerateMappings: vi.fn().mockResolvedValue(page([])),
    enumerateOrigins: vi.fn().mockResolvedValue(page([])),
    updateEndpoint: vi.fn().mockImplementation(async (_guid, body) => body),
    createEndpoint: vi.fn().mockImplementation(async (body) => body),
  };
}

const renderEndpoints = () =>
  render(
    <MemoryRouter>
      <EndpointsView />
    </MemoryRouter>
  );

beforeEach(() => {
  mocks.auth.isAdmin = true;
  mocks.app.showSuccess = vi.fn();
  mocks.app.showError = vi.fn();
});

describe('endpoint form model', () => {
  it('defaults new endpoints to the server defaults, including logging and capture', () => {
    const f = endpointToForm(null);
    expect(f).toMatchObject({
      timeoutMs: 60000,
      maxRequestBodySize: 536870912,
      includeAuthContextHeader: true,
      authContextHeader: 'x-sb-auth-context',
      logRequestFull: false,
      captureRequestHeaders: true,
      captureResponseHeaders: true,
      captureRequestBody: false,
      maxCaptureRequestBodySize: 65536,
      maxCaptureResponseBodySize: 65536,
    });
  });

  it('keeps stored booleans (false stays false, true stays true)', () => {
    const f = endpointToForm(endpointRecord());
    expect(f.includeAuthContextHeader).toBe(false);
    expect(f.captureRequestHeaders).toBe(false);
    expect(f.logRequestFull).toBe(true);
    expect(f.retryOn5xx).toBe(false);
  });

  it('validates ranges and required numbers', () => {
    const f = { ...endpointToForm(endpointRecord()), maxRetries: 11, maxRequestBodySize: -1, maxCaptureRequestBodySize: '' };
    const errors = validateEndpointGeneral(f, t);
    expect(errors.some((e) => e.startsWith('policies.v.range') && e.includes('endpoints.maxRetries'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.v.range') && e.includes('endpoints.maxRequestBodySize'))).toBe(true);
    expect(errors.some((e) => e.startsWith('policies.v.required') && e.includes('endpoints.maxCaptureRequestBodySize'))).toBe(true);
    expect(validateEndpointGeneral(endpointToForm(endpointRecord()), t)).toEqual([]);
  });

  it('accepts 0 (no limit) and values past 2 GiB for maxRequestBodySize', () => {
    for (const value of [0, 5368709120]) {
      const f = { ...endpointToForm(endpointRecord()), maxRequestBodySize: value };
      expect(validateEndpointGeneral(f, t)).toEqual([]);
    }
  });

  it('builds a payload with numbers coerced and blank optional headers nulled', () => {
    const p = buildEndpointSavePayload({ ...endpointToForm(endpointRecord()), timeoutMs: '1500', stickySessionHeader: '  ' });
    expect(p.timeoutMs).toBe(1500);
    expect(p.stickySessionHeader).toBeNull();
    expect(p.futureServerField).toEqual({ keep: true });
  });
});

describe('EndpointsView', () => {
  it('has tooltips on column headers, cells and the add button', async () => {
    mocks.auth.apiClient = endpointClient();
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    expectHeaderTips();
    expect(await within(row).findByText('GET')).toHaveAttribute('title', 'This route matches GET requests only.');
    expect(within(row).getByText('/api/{*rest}').getAttribute('title')).toMatch(/catch-all/);
    expect(within(row).getByText('Weighted')).toHaveAttribute('title', en.endpoints.lbTip.weighted);
    expect(within(row).getByRole('img', { name: 'Authenticated' })).toHaveAttribute('title', en.endpoints.authRequiredTip);
    expect(screen.getByRole('button', { name: /Add Endpoint/ })).toHaveAttribute('title', en.endpoints.addTip);
  });

  it('edit form exposes logging/capture fields with tooltips and round-trips unedited fields', async () => {
    const client = endpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    await screen.findByRole('dialog');

    expectFieldTip('Timeout (ms)', en.endpoints.timeoutMsTip);
    expect(screen.getByLabelText('Load Balancing')).toHaveAttribute(
      'title',
      `${en.endpoints.loadBalancingTip}\n\n${en.endpoints.lbTip.weighted}`
    );
    expectFieldTip('Max Captured Request Body (bytes)', en.endpoints.maxCaptureRequestBodySizeTip);
    expect(screen.getByLabelText('Log full incoming request')).toHaveAttribute('title', en.endpoints.logRequestFullTip);
    expect(screen.getByLabelText('Log full incoming request')).toBeChecked();
    expect(screen.getByLabelText('Capture request bodies')).toBeChecked();
    expect(screen.getByLabelText('Max Captured Request Body (bytes)')).toHaveValue(1234);
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveAttribute('title', en.endpoints.cancelFormTip);
    expect(screen.getByRole('button', { name: 'Update' })).toHaveAttribute('title', en.endpoints.updateTip);

    fireEvent.click(screen.getByLabelText('Capture response bodies'));
    type(screen.getByLabelText('Max Captured Response Body (bytes)'), '9000');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    const body = client.updateEndpoint.mock.calls[0][1];
    expect(body).toMatchObject({
      captureResponseBody: true,
      maxCaptureResponseBodySize: 9000,
      maxCaptureRequestBodySize: 1234,
      logRequestFull: true,
      logRequestBody: true,
      captureRequestHeaders: false,
      includeAuthContextHeader: false,
      retryOn5xx: false,
      maxRetries: 2,
      loadBalancingMode: 'Weighted',
      futureServerField: { keep: true },
      createdUtc: '2026-01-01T00:00:00Z',
    });
  });

  it('shows the hash key fields for the Hash mode and saves LoadBalancingKey (7.4.0)', async () => {
    const client = endpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    await screen.findByRole('dialog');
    expect(screen.queryByLabelText(en.endpoints.lbKeySource)).toBeNull();
    const modes = within(screen.getByLabelText('Load Balancing')).getAllByRole('option').map((o) => o.value);
    expect(modes).toEqual(expect.arrayContaining(['Hash', 'FirstAvailable']));
    fireEvent.change(screen.getByLabelText('Load Balancing'), { target: { value: 'Hash' } });
    const source = screen.getByLabelText(en.endpoints.lbKeySource);
    expect(source).toHaveAttribute('title', en.endpoints.lbKeySourceTip);
    expect(within(source).getAllByRole('option').map((o) => o.value)).not.toContain('Global');
    expect(screen.getByLabelText(en.endpoints.lbKeyName)).toBeDisabled();
    fireEvent.change(source, { target: { value: 'Header' } });
    type(screen.getByLabelText(en.endpoints.lbKeyName), 'x-tenant');
    const fallback = screen.getByLabelText(en.endpoints.lbFallback);
    expect(within(fallback).getAllByRole('option').map((o) => o.value)).not.toContain('Hash');
    fireEvent.change(fallback, { target: { value: 'FirstAvailable' } });
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(client.updateEndpoint.mock.calls[0][1]).toMatchObject({
      loadBalancingMode: 'Hash',
      loadBalancingKey: { keySource: 'Header', keyName: 'x-tenant', fallback: 'FirstAvailable' },
      futureServerField: { keep: true },
    });
  });

  it('edits PreservePathDotSegments with its tooltip and shows the security note while it is on', async () => {
    expect(endpointToForm(null).preservePathDotSegments).toBe(false);
    expect(endpointToForm({ ...endpointRecord(), preservePathDotSegments: true }).preservePathDotSegments).toBe(true);
    const client = endpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    await screen.findByRole('dialog');
    const box = screen.getByLabelText(en.endpoints.preservePathDotSegments);
    expect(box).toHaveAttribute('title', en.endpoints.preservePathDotSegmentsTip);
    expect(box).not.toBeChecked();
    expect(screen.queryByText(en.endpoints.preservePathDotSegmentsWarning)).toBeNull();
    fireEvent.click(box);
    expect(screen.getByText(en.endpoints.preservePathDotSegmentsWarning)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(client.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(client.updateEndpoint.mock.calls[0][1]).toMatchObject({ preservePathDotSegments: true, futureServerField: { keep: true } });
  });

  it('offers the HTTP listeners from GET /listeners in the endpoint form', async () => {
    const client = {
      ...endpointClient(),
      enumerateListeners: vi.fn().mockResolvedValue(
        page([
          { id: 'rest', type: 'Http', address: '*', port: 8000, tls: false },
          { id: 'resp', type: 'Tcp', address: '0.0.0.0', port: 6379, tls: false },
        ])
      ),
    };
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('rest (*:8000)')).toBeInTheDocument();
    expect(within(dialog).queryByText('resp (0.0.0.0:6379)')).not.toBeInTheDocument();
    expect(client.enumerateListeners).toHaveBeenCalledWith({ maxResults: 1000 });
  });

  it('origin mappings have a row menu with View JSON, and Detach only for admins', async () => {
    const client = endpointClient();
    client.enumerateMappings = vi.fn().mockResolvedValue(
      page([{ id: 7, endpointIdentifier: 'ep-one', originIdentifier: 'web-1', weight: 100, priority: 0 }])
    );
    client.deleteMapping = vi.fn().mockResolvedValue(null);
    mocks.auth.apiClient = client;
    mocks.auth.isAdmin = false;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(await within(dialog).findByRole('radio', { name: /Origin Servers/ }));
    const menu = await within(dialog).findByRole('button', { name: 'Actions for the mapping to web-1' });
    fireEvent.click(menu);
    expect(screen.getByRole('menuitem', { name: 'View JSON' })).toBeInTheDocument();
    // A read-only user cannot detach.
    expect(screen.queryByRole('menuitem', { name: 'Detach' })).toBeNull();
    fireEvent.click(screen.getByRole('menuitem', { name: 'View JSON' }));
    expect(await screen.findByText('Origin mapping JSON')).toBeInTheDocument();
    expect(client.deleteMapping).not.toHaveBeenCalled();
  });

  it('labels the Weight, Priority, and canary inputs of the attach form visibly (UT-12)', async () => {
    const client = endpointClient();
    client.enumerateMappings = vi.fn().mockResolvedValue(page([]));
    mocks.auth.apiClient = client;
    mocks.auth.isAdmin = true;
    renderEndpoints();
    fireEvent.click(await screen.findByRole('button', { name: en.endpoints.actionsFor.replace('{{name}}', 'Endpoint One') }));
    fireEvent.click(screen.getByRole('menuitem', { name: en.endpoints.editRoutes }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(await within(dialog).findByRole('radio', { name: /Origin Servers/ }));
    const weight = await within(dialog).findByRole('spinbutton', { name: en.endpoints.weight });
    expect(weight).toHaveValue(100);
    expect(weight.closest('label')).toHaveTextContent(en.endpoints.weight);
    expect(weight.closest('label')).toHaveAttribute('title', en.endpoints.weightTip);
    const priority = within(dialog).getByRole('spinbutton', { name: en.endpoints.priority });
    expect(priority).toHaveValue(0);
    expect(within(dialog).getByText(en.endpoints.priority, { selector: '.ep-attach__label' })).toBeVisible();
    expect(within(dialog).getByRole('textbox', { name: en.endpoints.canaryHeader })).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: en.endpoints.canaryValue })).toBeInTheDocument();
  });

  it('falls back to typed listener IDs when the listeners cannot be read', async () => {
    const client = { ...endpointClient(), enumerateListeners: vi.fn().mockRejectedValue(new Error('nope')) };
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText(en.endpoints.listenersNoneKnown)).toBeInTheDocument();
    expect(within(dialog).getByLabelText(en.endpoints.listenerAdd)).toBeInTheDocument();
  });

  it('blocks saving an out-of-range general field and returns to the General tab', async () => {
    const client = endpointClient();
    mocks.auth.apiClient = client;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    await screen.findByRole('dialog');
    type(screen.getByLabelText('Max Retries'), '25');
    fireEvent.click(screen.getByRole('radio', { name: 'Policies' }));
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Max Retries must be between 0 and 10.');
    expect(screen.getByLabelText('Max Retries')).toBeInTheDocument();
    expect(client.updateEndpoint).not.toHaveBeenCalled();
  });

  it('shows a configuration-file endpoint read-only with a badge, View instead of Edit, and no Delete', async () => {
    const client = endpointClient(endpointRecord({ source: 'SettingsFile' }));
    client.deleteEndpoint = vi.fn();
    mocks.auth.apiClient = client;
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    expect(within(row).getByText(en.common.configPill)).toHaveAttribute('title', en.endpoints.configPillTip);

    fireEvent.click(within(row).getByRole('button', { name: 'Actions for endpoint Endpoint One' }));
    expect(screen.getByRole('menuitem', { name: 'View' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Duplicate' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Edit' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'Delete' })).toBeNull();
    fireEvent.click(screen.getByRole('menuitem', { name: 'View' }));

    // The detail view is read-only: a notice, disabled fields, and no Save.
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.endpoints.settingsFileNotice)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('radio', { name: en.endpoints.tabSettings }));
    expect(within(dialog).getByLabelText('Timeout (ms)')).toBeDisabled();
    expect(within(dialog).queryByRole('button', { name: 'Save' })).toBeNull();
    expect(client.updateEndpoint).not.toHaveBeenCalled();
    expect(client.deleteEndpoint).not.toHaveBeenCalled();
  });

  it('opens a configuration-file endpoint in the read-only detail view on row click', async () => {
    mocks.auth.apiClient = endpointClient(endpointRecord({ source: 'SettingsFile' }));
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.endpoints.settingsFileNotice)).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Update' })).toBeNull();
  });

  it('keeps Edit and Delete for a database endpoint, without the badge', async () => {
    mocks.auth.apiClient = endpointClient(endpointRecord({ source: 'Database' }));
    renderEndpoints();
    const row = (await screen.findByText('Endpoint One')).closest('tr');
    expect(within(row).queryByText(en.common.configPill)).toBeNull();
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for endpoint Endpoint One' }));
    expect(screen.getByRole('menuitem', { name: 'Edit' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
  });
});

describe('OriginsView', () => {
  const origin = {
    guid: 'og',
    identifier: 'o1',
    name: 'Origin',
    hostname: 'h',
    port: 8443,
    ssl: true,
    healthCheckUrl: '/health',
    healthCheckMethod: 'GET',
    logRequest: true,
    logResponseBody: true,
    captureRequestBody: true,
    captureRequestHeaders: false,
    maxCaptureResponseBodySize: 4096,
    futureOriginField: 3,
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

  it('model keeps stored values and validates server ranges', () => {
    const f = originToForm(origin);
    expect(f).toMatchObject({ logRequest: true, captureRequestHeaders: false, captureResponseHeaders: true, maxCaptureResponseBodySize: 4096 });
    expect(validateOriginGeneral(f, t)).toEqual([]);
    const bad = validateOriginGeneral({ ...f, hostname: 'http://h', healthCheckIntervalMs: 249, ejectionDurationMs: 0, port: 70000 }, t);
    expect(bad.some((e) => e.startsWith('origins.v.hostname'))).toBe(true);
    expect(bad.filter((e) => e.startsWith('policies.v.range'))).toHaveLength(3);
  });

  it('accepts a 250 ms health check interval and flags a timeout longer than the interval', () => {
    expect(MIN_HEALTH_CHECK_INTERVAL_MS).toBe(250);
    const f = originToForm(origin);
    expect(validateOriginGeneral({ ...f, healthCheckIntervalMs: 250 }, t)).toEqual([]);
    expect(validateOriginGeneral({ ...f, healthCheckIntervalMs: 999 }, t)).toEqual([]);
    expect(healthTimeoutExceedsInterval({ ...f, healthCheckIntervalMs: 10000 })).toBeNull();
    expect(healthTimeoutExceedsInterval({ ...f, healthCheckIntervalMs: 1000 })).toBeNull();
    expect(healthTimeoutExceedsInterval({ ...f, healthCheckIntervalMs: 250 })).toEqual({ timeoutMs: 1000, intervalMs: 250 });
    expect(healthTimeoutExceedsInterval({ ...f, healthCheckIntervalMs: '' })).toBeNull();
    expect(en.origins.healthTimeoutExceedsInterval).toContain('HealthCheckTimeoutExceedsInterval');
  });

  it('edits the ejection backoff settings with their defaults and ranges', () => {
    expect(originToForm(origin)).toMatchObject({ maxEjectionDurationMs: 300000, ejectionBackoffWindowMs: 60000 });
    const f = originToForm({ ...origin, maxEjectionDurationMs: 120000, ejectionBackoffWindowMs: 0 });
    expect(f).toMatchObject({ maxEjectionDurationMs: 120000, ejectionBackoffWindowMs: 0 });
    expect(validateOriginGeneral(f, t)).toEqual([]);
    const bad = validateOriginGeneral({ ...f, maxEjectionDurationMs: 500, ejectionBackoffWindowMs: 3600001 }, t);
    expect(bad.filter((e) => e.startsWith('policies.v.range'))).toHaveLength(2);
  });

  it('has tooltips on headers, cells and buttons', async () => {
    mocks.auth.apiClient = client();
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    expectHeaderTips();
    expect(within(row).getByText('Yes')).toHaveAttribute('title', en.origins.sslOnTip);
    expect(within(row).getByText('h')).toHaveAttribute('title', 'Traffic is sent to https://h:8443.');
    expect(within(row).getByText('Unknown')).toHaveAttribute('title', en.origins.healthUnknownTip);
    expect(screen.getByRole('button', { name: /Add Origin/ })).toHaveAttribute('title', en.origins.addTip);
  });

  it('edits new logging/capture fields and round-trips the rest', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    expectFieldTip('Port', en.origins.portTip);
    expectFieldTip('Health Check Method', en.origins.healthCheckMethodTip);
    expect(screen.getByLabelText('Log requests')).toBeChecked();
    expect(screen.getByLabelText('Capture request headers')).not.toBeChecked();
    expect(screen.getByLabelText('Capture request headers')).toHaveAttribute('title', en.origins.captureRequestHeadersTip);
    fireEvent.click(screen.getByLabelText('Capture response bodies'));
    type(screen.getByLabelText('Max Captured Request Body (bytes)'), '2048');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
    const body = c.updateOrigin.mock.calls[0][1];
    expect(body).toMatchObject({
      captureResponseBody: true,
      maxCaptureRequestBodySize: 2048,
      maxCaptureResponseBodySize: 4096,
      logRequest: true,
      logResponseBody: true,
      captureRequestBody: true,
      captureRequestHeaders: false,
      healthCheckMethod: 'GET',
      port: 8443,
      ssl: true,
      futureOriginField: 3,
    });
  });

  it('blocks out-of-range values (native constraint plus our own validation)', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    const interval = screen.getByLabelText('Health Check Interval (ms)');
    expect(interval).toHaveAttribute('min', '250');
    expect(screen.queryByText(/HealthCheckTimeoutExceedsInterval/)).toBeNull();
    type(interval, '250');
    expect(interval.validity.rangeUnderflow).toBe(false);
    // The default probe timeout (1000 ms) is longer than 250 ms: the server's warning shows under the field.
    expect(screen.getByText(/HealthCheckTimeoutExceedsInterval/)).toHaveTextContent('(1000 ms)');
    type(interval, '200');
    expect(interval.validity.rangeUnderflow).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    // A blank field passes the native check but is caught by our validation.
    type(interval, '');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Health Check Interval (ms) is required.');
    expect(c.updateOrigin).not.toHaveBeenCalled();
  });

  it('models type, health from, and labels, and validates labels like the server', () => {
    const f = originToForm({ ...origin, type: 'Tcp', healthFrom: 'src', labels: { node_id: 'n1' } });
    expect(f).toMatchObject({ type: 'Tcp', healthFrom: 'src', labels: [{ key: 'node_id', value: 'n1' }] });
    expect(originToForm({ ...origin, type: 'Bogus' }).type).toBe('Http');
    expect(originToForm(null)).toMatchObject({ type: 'Http', healthFrom: '', labels: [] });
    expect(validateOriginGeneral(f, t)).toEqual([]);
    const tooMany = [1, 2, 3, 4, 5].map((i) => ({ key: `k${i}`, value: 'v' }));
    expect(validateOriginGeneral({ ...f, labels: tooMany }, t).some((e) => e.startsWith('origins.vLabelsMax'))).toBe(true);
    const bad = validateOriginGeneral(
      {
        ...f,
        healthFrom: 'o1',
        labels: [
          { key: 'Node', value: 'x' },
          { key: 'origin', value: 'x' },
          { key: 'zone', value: 'x'.repeat(65) },
          { key: 'zone', value: 'y' },
        ],
      },
      t
    );
    expect(bad.some((e) => e.startsWith('origins.vHealthFromSelf'))).toBe(true);
    expect(bad.some((e) => e.startsWith('origins.vLabelKey{'))).toBe(true);
    expect(bad.some((e) => e.startsWith('origins.vLabelKeyReserved'))).toBe(true);
    expect(bad.some((e) => e.startsWith('origins.vLabelValue'))).toBe(true);
    expect(bad.some((e) => e.startsWith('origins.vLabelKeyDuplicate'))).toBe(true);
  });

  it('edits type, health from, and labels and sends them on save', async () => {
    const c = client();
    const source = { guid: 'sg', identifier: 'src', name: 'Source', hostname: 's', port: 80 };
    const follower = { guid: 'fg', identifier: 'f1', name: 'Follower', hostname: 'f', port: 80, healthFrom: 'src' };
    c.enumerateOrigins = vi.fn(async (q = {}) =>
      q.search !== undefined || q.maxResults ? page([{ ...origin, labels: { zone: 'a' } }, source, follower]) : page([{ ...origin, labels: { zone: 'a' } }])
    );
    c.enumerateOriginsHealth = vi.fn().mockResolvedValue(
      page([{ guid: 'og', identifier: 'o1', isHealthy: true, healthFrom: 'src', history: [] }])
    );
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    expect(await within(row).findByText('health from src')).toHaveAttribute('title', 'Health, ejection, and drain state come from origin src.');
    expect(within(row).getByText('HTTP')).toHaveAttribute('title', en.origins.typeHttpTip);
    fireEvent.click(screen.getByText('Origin'));
    expectFieldTip('Type', en.origins.typeTip);
    expectFieldTip('Health from', en.origins.healthFromTip);
    type(screen.getByLabelText('Type'), 'Tcp');
    fireEvent.click(screen.getByTestId('origin-nav-health'));
    // The picker offers existing origins, without the origin itself or origins that follow another one.
    const picker = screen.getByRole('combobox', { name: 'Health from' });
    fireEvent.focus(picker);
    const option = await screen.findByRole('option', { name: /Source \(src\)/ });
    expect(screen.queryByRole('option', { name: /Origin \(o1\)/ })).toBeNull();
    expect(screen.queryByRole('option', { name: /Follower/ })).toBeNull();
    fireEvent.mouseDown(option);
    fireEvent.click(option);
    fireEvent.click(screen.getByTestId('origin-nav-labels'));
    fireEvent.click(screen.getByRole('button', { name: /Add label/ }));
    const keys = screen.getAllByLabelText('Label key');
    const values = screen.getAllByLabelText('Label value');
    expect(keys).toHaveLength(2);
    type(keys[1], 'node_id');
    type(values[1], 'n1');
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
    expect(c.updateOrigin.mock.calls[0][1]).toMatchObject({
      type: 'Tcp',
      healthFrom: 'src',
      labels: { zone: 'a', node_id: 'n1' },
      futureOriginField: 3,
    });
  });

  it('shows open TCP connections for TCP origins from origin health', async () => {
    const c = client();
    c.enumerateOrigins = vi.fn().mockResolvedValue(
      page([origin, { ...origin, guid: 'og-tcp', identifier: 'redis-a', name: 'Redis A', type: 'Tcp' }])
    );
    c.enumerateOriginsHealth = vi.fn().mockResolvedValue(
      page([
        { guid: 'og', identifier: 'o1', isHealthy: true, history: [], tcpConnections: 0 },
        { guid: 'og-tcp', identifier: 'redis-a', isHealthy: true, history: [], tcpConnections: 12 },
      ])
    );
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const tcpRow = (await screen.findByText('Redis A')).closest('tr');
    expect(await within(tcpRow).findByText('12')).toHaveAttribute(
      'title',
      '12 open TCP connections relayed to this origin on this instance.'
    );
    const httpRow = screen.getByText('Origin').closest('tr');
    expect(httpRow.querySelector(`span[title="${en.origins.tcpConnectionsNaTip}"]`)).toBeTruthy();
  });

  it('drains an origin after confirmation and offers undrain with a Draining badge while it drains', async () => {
    const c = client();
    c.drainOrigin = vi.fn().mockResolvedValue({ draining: true });
    c.undrainOrigin = vi.fn().mockResolvedValue({ draining: false });
    mocks.auth.apiClient = c;
    const { unmount } = render(<OriginsView />);
    let row = (await screen.findByText('Origin')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Drain' }));
    expect(c.drainOrigin).not.toHaveBeenCalled();
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('Drain origin')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Drain' }));
    await waitFor(() => expect(c.drainOrigin).toHaveBeenCalledWith('og'));
    expect(c.drainOrigin.mock.calls[0]).toHaveLength(1);
    unmount();

    c.enumerateOriginsHealth = vi.fn().mockResolvedValue(page([{ guid: 'og', identifier: 'o1', isHealthy: true, draining: true, history: [] }]));
    render(<OriginsView />);
    row = (await screen.findByText('Origin')).closest('tr');
    expect(await within(row).findByText('Draining')).toHaveAttribute('title', en.origins.drainingTip);
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    expect(screen.queryByRole('menuitem', { name: 'Drain' })).toBeNull();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Undrain' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Undrain' }));
    await waitFor(() => expect(c.undrainOrigin).toHaveBeenCalledWith('og'));
  });

  it('drains with a deadline and WebSocket close options only when they are set, and validates them', async () => {
    const c = client();
    c.drainOrigin = vi.fn().mockResolvedValue({ draining: true });
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Drain' }));
    const dialog = screen.getByRole('dialog');
    const deadline = within(dialog).getByLabelText(en.origins.drainDeadlineMs);
    const code = within(dialog).getByLabelText(en.origins.drainCloseCode);
    const confirm = within(dialog).getByRole('button', { name: 'Drain' });
    expect(deadline).toHaveAttribute('title', en.origins.drainDeadlineMsTip);
    expect(code).toBeDisabled();

    fireEvent.change(deadline, { target: { value: '3600001' } });
    expect(within(dialog).getByRole('alert')).toBeInTheDocument();
    expect(confirm).toBeDisabled();
    fireEvent.change(deadline, { target: { value: '60000' } });
    expect(confirm).toBeEnabled();

    fireEvent.click(within(dialog).getByLabelText(en.origins.drainCloseWebSockets));
    expect(code).toBeEnabled();
    expect(code).toHaveValue(1001);
    fireEvent.change(code, { target: { value: '1005' } });
    expect(within(dialog).getByText(en.origins.drainCloseCodeInvalid)).toBeInTheDocument();
    expect(confirm).toBeDisabled();
    fireEvent.change(code, { target: { value: '4000' } });
    expect(confirm).toBeEnabled();

    fireEvent.click(confirm);
    await waitFor(() =>
      expect(c.drainOrigin).toHaveBeenCalledWith('og', { deadlineMs: 60000, closeWebSockets: true, webSocketCloseCode: 4000 })
    );
  });

  it('hides drain actions from non-admins', async () => {
    mocks.auth.apiClient = client();
    mocks.auth.isAdmin = false;
    try {
      render(<OriginsView />);
      const row = (await screen.findByText('Origin')).closest('tr');
      fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
      expect(screen.queryByRole('menuitem', { name: 'Drain' })).toBeNull();
      expect(screen.queryByRole('menuitem', { name: 'Undrain' })).toBeNull();
    } finally {
      mocks.auth.isAdmin = true;
    }
  });

  it('duplicates an origin into the create form without its identity', async () => {
    const c = client();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Duplicate' }));
    expect(screen.getByLabelText('Identifier')).toHaveValue('');
    type(screen.getByLabelText('Identifier'), 'o2');
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(c.createOrigin).toHaveBeenCalledTimes(1));
    const body = c.createOrigin.mock.calls[0][0];
    expect(body).toMatchObject({ identifier: 'o2', hostname: 'h', port: 8443, logRequest: true, futureOriginField: 3 });
    expect(body.guid).toBeUndefined();
    expect(c.updateOrigin).not.toHaveBeenCalled();
  });

  describe('type-aware form', () => {
    const tcpOrigin = {
      ...origin,
      guid: 'tg',
      identifier: 'redis-a',
      name: 'Redis A',
      port: 6379,
      ssl: false,
      type: 'Tcp',
      rateLimitRequestsThreshold: 77,
      slowStartMs: 5000,
      healthCheckRules: { timeoutMs: 2500, expectedStatusCodes: '200' },
      connection: { expandAddresses: true, dnsRefreshSeconds: 60, idleConnectionSeconds: 45 },
    };
    const HTTP_ONLY_LABELS = [
      'Use SSL/TLS',
      'Health Check URL',
      'Health Check Method',
      'Rate Limit',
      'Slow Start (ms)',
      'Log requests',
      'Capture request bodies',
      'Max Captured Request Body (bytes)',
    ];

    const openTcp = async (c) => {
      c.enumerateOrigins = vi.fn().mockResolvedValue(page([tcpOrigin]));
      mocks.auth.apiClient = c;
      render(<OriginsView />);
      fireEvent.click(await screen.findByText('Redis A'));
    };

    it('hides HTTP-only fields for a TCP origin and shows the TCP ones', async () => {
      await openTcp(client());
      HTTP_ONLY_LABELS.forEach((label) => expect(screen.queryByLabelText(label)).toBeNull());
      expect(screen.queryByText(en.policies.origin.healthRules)).toBeNull();
      expect(screen.queryByText(en.policies.origin.tls)).toBeNull();
      expect(screen.getByText(en.origins.typeTcpHint)).toBeInTheDocument();
      expect(screen.getByText(en.origins.healthTcpHint)).toBeInTheDocument();
      expectFieldTip('Max connections', en.origins.maxConnectionsTcpTip);
      expectFieldTip('Connect timeout (ms)', en.origins.connectTimeoutTcpTip);
      expect(screen.getByLabelText('Connect timeout (ms)')).toHaveValue(2500);
      expectFieldTip('Health Check Interval (ms)', en.origins.healthCheckIntervalTcpTip);
      expectFieldTip('Ejection Threshold', en.origins.maxFailuresTcpTip);
      expect(screen.getByLabelText('Unhealthy Threshold')).toBeInTheDocument();
      expect(screen.getByLabelText('Ejection Duration (ms)')).toBeInTheDocument();
      expect(screen.getByLabelText('Health from')).toBeInTheDocument();
      expect(screen.getByTestId('origin-nav-resilience')).toHaveTextContent(en.origins.sectionResilienceTcp);
      expect(screen.queryByTestId('origin-nav-tls')).toBeNull();
      expect(screen.queryByTestId('origin-nav-logging')).toBeNull();
      // Connection settings shrink to DNS: refresh and address expansion, no HTTP pool or protocol settings.
      fireEvent.click(screen.getByTestId('origin-nav-connection'));
      expect(screen.getByLabelText(en.policies.origin.dnsRefreshSeconds)).toHaveValue(60);
      expect(screen.getByLabelText(en.policies.origin.expandAddresses)).toBeChecked();
      expect(screen.queryByLabelText(en.policies.origin.idleConnectionSeconds)).toBeNull();
      expect(screen.queryByLabelText(en.policies.origin.protocol)).toBeNull();
    });

    it('saves a TCP origin with the connect timeout and keeps the hidden HTTP values the server ignores', async () => {
      const c = client();
      await openTcp(c);
      type(screen.getByLabelText('Connect timeout (ms)'), '3000');
      type(screen.getByLabelText('Max connections'), '500');
      fireEvent.click(screen.getByRole('button', { name: 'Update' }));
      await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
      const body = c.updateOrigin.mock.calls[0][1];
      expect(body).toMatchObject({
        type: 'Tcp',
        ssl: false,
        maxParallelRequests: 500,
        rateLimitRequestsThreshold: 77,
        slowStartMs: 5000,
        healthCheckUrl: '/health',
        healthCheckMethod: 'GET',
        logRequest: true,
        futureOriginField: 3,
      });
      expect(body.healthCheckRules).toMatchObject({ timeoutMs: 3000, expectedStatusCodes: '200' });
      expect(body.connection).toMatchObject({ expandAddresses: true, dnsRefreshSeconds: 60, idleConnectionSeconds: 45 });
    });

    it('switching to TCP resets the values the server would reject, says so, and switching back shows HTTP fields', async () => {
      const c = client();
      c.enumerateOrigins = vi.fn().mockResolvedValue(page([{ ...origin, connection: { protocol: 'Http3' } }]));
      mocks.auth.apiClient = c;
      render(<OriginsView />);
      fireEvent.click(await screen.findByText('Origin'));
      expect(screen.getByLabelText('Use SSL/TLS')).toBeChecked();
      expect(screen.queryByText(en.origins.typeChangeHint)).toBeNull();
      type(screen.getByLabelText('Type'), 'Tcp');
      HTTP_ONLY_LABELS.forEach((label) => expect(screen.queryByLabelText(label)).toBeNull());
      expect(screen.getByRole('status')).toHaveTextContent(en.origins.typeTcpResetHint);
      expect(screen.getByText(en.origins.typeChangeHint)).toBeInTheDocument();
      type(screen.getByLabelText('Type'), 'Http');
      expect(screen.queryByText(en.origins.typeTcpResetHint)).toBeNull();
      expect(screen.getByLabelText('Health Check URL')).toHaveValue('/health');
      expect(screen.getByLabelText('Use SSL/TLS')).not.toBeChecked();
      type(screen.getByLabelText('Type'), 'Tcp');
      fireEvent.click(screen.getByRole('button', { name: 'Update' }));
      await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
      const body = c.updateOrigin.mock.calls[0][1];
      expect(body).toMatchObject({ type: 'Tcp', ssl: false, healthCheckUrl: '/health', captureRequestBody: true });
      expect(body.connection.protocol).toBe('Http11');
    });

    it('shows the server error when a type change is refused for an origin in use', async () => {
      const c = client();
      c.updateOrigin = vi.fn().mockRejectedValue(
        new Error("HttpEndpointRequiresHttpOrigin: Endpoint 'api' references origin 'o1' of type Tcp; HTTP endpoints take only Http origins.")
      );
      mocks.auth.apiClient = c;
      render(<OriginsView />);
      fireEvent.click(await screen.findByText('Origin'));
      type(screen.getByLabelText('Type'), 'Tcp');
      fireEvent.click(screen.getByRole('button', { name: 'Update' }));
      expect(await screen.findByText(/HttpEndpointRequiresHttpOrigin: Endpoint 'api'/)).toBeInTheDocument();
    });

    it('applyOriginType resets only what the server would reject', () => {
      const base = originToForm({ ...origin, connection: { protocol: 'Http2' } });
      const kept = applyOriginType({ ...base, ssl: false }, 'Tcp');
      expect(kept.reset).toBe(false);
      expect(kept.form).toMatchObject({ type: 'Tcp', healthCheckUrl: '/health', rateLimitRequestsThreshold: 30 });
      expect(kept.form.connection.protocol).toBe('Http2');
      const fixed = applyOriginType({ ...base, rateLimitRequestsThreshold: '', slowStartMs: 999999, healthCheckUrl: 'x' }, 'Tcp');
      expect(fixed.reset).toBe(true);
      expect(fixed.form).toMatchObject({ ssl: false, rateLimitRequestsThreshold: 30, slowStartMs: 0, healthCheckUrl: '/' });
      expect(validateOriginGeneral(fixed.form, t)).toEqual([]);
      expect(applyOriginType(base, 'Http')).toEqual({ form: { ...base, type: 'Http' }, reset: false });
    });

    it('does not show HTTP-only values for TCP origins in the list or the view modal', async () => {
      const c = client();
      c.enumerateOrigins = vi.fn().mockResolvedValue(page([origin, tcpOrigin]));
      mocks.auth.apiClient = c;
      render(<OriginsView />);
      const tcpRow = (await screen.findByText('Redis A')).closest('tr');
      expect(within(tcpRow).queryByText('Yes')).toBeNull();
      expect(within(tcpRow).queryByText('No')).toBeNull();
      expect(tcpRow.querySelector(`span[title="${en.origins.notApplicableTcpTip}"]`)).toBeTruthy();
      expect(within(tcpRow).getByText('h')).toHaveAttribute('title', 'TCP connections are relayed to h:6379.');
      fireEvent.click(within(tcpRow).getByRole('button', { name: /Actions for/ }));
      fireEvent.click(screen.getByRole('menuitem', { name: 'View' }));
      const dialog = screen.getByRole('dialog');
      expect(within(dialog).queryByText('Health Check URL')).toBeNull();
      expect(within(dialog).queryByText('Rate Limit')).toBeNull();
      expect(within(dialog).queryByText('SSL')).toBeNull();
      expect(within(dialog).getByText('Max connections')).toBeInTheDocument();
      expect(within(dialog).getByText('2500')).toBeInTheDocument();
      expect(within(dialog).getByText(en.origins.notApplicableTcp)).toBeInTheDocument();
    });
  });

  it('limits the label editor to four labels and removes them', async () => {
    const c = client();
    c.enumerateOrigins = vi.fn().mockResolvedValue(page([{ ...origin, labels: { a: '1', b: '2', c: '3', d: '4' } }]));
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    fireEvent.click(screen.getByTestId('origin-nav-labels'));
    expect(screen.getByRole('button', { name: /Add label/ })).toBeDisabled();
    fireEvent.click(screen.getAllByRole('button', { name: 'Remove' })[0]);
    expect(screen.getByRole('button', { name: /Add label/ })).not.toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(c.updateOrigin).toHaveBeenCalledTimes(1));
    expect(c.updateOrigin.mock.calls[0][1].labels).toEqual({ b: '2', c: '3', d: '4' });
  });

  it('shows a configuration-file origin read-only with a badge, View instead of Edit, no Delete, and Drain kept', async () => {
    const c = client();
    c.enumerateOrigins = vi.fn().mockResolvedValue(page([{ ...origin, source: 'SettingsFile' }]));
    c.deleteOrigin = vi.fn();
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    expect(within(row).getByText(en.common.configPill)).toHaveAttribute('title', en.origins.configPillTip);
    expect(within(row).getByRole('note', { name: `${en.common.configPill}: ${en.origins.configPillTip}` })).toHaveAttribute('tabindex', '0');

    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'View' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Duplicate' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Drain' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Edit' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'Delete' })).toBeNull();
    fireEvent.click(screen.getByRole('menuitem', { name: 'View' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.origins.settingsFileNotice)).toBeInTheDocument();
    expect(c.updateOrigin).not.toHaveBeenCalled();
    expect(c.deleteOrigin).not.toHaveBeenCalled();
  });

  it('opens a configuration-file origin in the read-only view on row click', async () => {
    const c = client();
    c.enumerateOrigins = vi.fn().mockResolvedValue(page([{ ...origin, source: 'SettingsFile' }]));
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    fireEvent.click(await screen.findByText('Origin'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.origins.settingsFileNotice)).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Update' })).toBeNull();
  });

  it('keeps Edit and Delete for a database origin, without the badge', async () => {
    const c = client();
    c.enumerateOrigins = vi.fn().mockResolvedValue(page([{ ...origin, source: 'Database' }]));
    mocks.auth.apiClient = c;
    render(<OriginsView />);
    const row = (await screen.findByText('Origin')).closest('tr');
    expect(within(row).queryByText(en.common.configPill)).toBeNull();
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'Edit' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
  });
});

describe('Configuration-file rewrites and blocked headers', () => {
  const rewrite = { id: 7, endpointIdentifier: 'ep-one', httpMethod: 'GET', sourcePattern: '/old/{id}', targetPattern: '/new/{id}', sortOrder: 0 };

  function rewriteClient(row) {
    return {
      enumerateRewrites: vi.fn().mockResolvedValue(page([row])),
      enumerateEndpoints: vi.fn(pagedFrom([{ guid: 'g', identifier: 'ep-one', name: 'One' }])),
      updateRewrite: vi.fn(),
      deleteRewrite: vi.fn(),
    };
  }

  it('shows a rewrite of a configuration-file endpoint read-only with a badge and no Edit or Delete', async () => {
    const c = rewriteClient({ ...rewrite, source: 'SettingsFile' });
    mocks.auth.apiClient = c;
    render(<RewritesView />);
    const row = (await screen.findByText('/old/{id}')).closest('tr');
    expect(within(row).getByText(en.common.configPill)).toHaveAttribute('title', en.rewrites.configPillTip);
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'View' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Edit' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'Delete' })).toBeNull();

    // A row click opens the read-only view, not the edit form.
    fireEvent.keyDown(document, { key: 'Escape' });
    fireEvent.click(within(row).getByText('/old/{id}'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(en.rewrites.settingsFileNotice)).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Update' })).toBeNull();
    expect(c.updateRewrite).not.toHaveBeenCalled();
    expect(c.deleteRewrite).not.toHaveBeenCalled();
  });

  it('keeps Edit and Delete for a database rewrite, without the badge', async () => {
    mocks.auth.apiClient = rewriteClient({ ...rewrite, source: 'Database' });
    render(<RewritesView />);
    const row = (await screen.findByText('/old/{id}')).closest('tr');
    expect(within(row).queryByText(en.common.configPill)).toBeNull();
    fireEvent.click(within(row).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'Edit' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
  });

  it('marks a header blocked by the configuration file and offers no Delete for it', async () => {
    mocks.auth.apiClient = {
      enumerateBlockedHeaders: vi.fn().mockResolvedValue(
        page([
          { id: 1, headerName: 'x-file', source: 'SettingsFile' },
          { id: 2, headerName: 'x-db', source: 'Database' },
        ])
      ),
      deleteBlockedHeader: vi.fn(),
    };
    render(<BlockedHeadersView />);
    const fileRow = (await screen.findByText('x-file')).closest('tr');
    expect(within(fileRow).getByText(en.common.configPill)).toHaveAttribute('title', en.blockedHeaders.configPillTip);
    fireEvent.click(within(fileRow).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'View JSON' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Delete' })).toBeNull();
    fireEvent.keyDown(document, { key: 'Escape' });

    const dbRow = screen.getByText('x-db').closest('tr');
    expect(within(dbRow).queryByText(en.common.configPill)).toBeNull();
    fireEvent.click(within(dbRow).getByRole('button', { name: /Actions for/ }));
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
  });
});

describe('RewritesView and BlockedHeadersView tooltips', () => {
  it('rewrites table explains every column and value', async () => {
    mocks.auth.apiClient = {
      enumerateRewrites: vi.fn().mockResolvedValue(
        page([{ id: 7, endpointIdentifier: 'ep-one', httpMethod: '', sourcePattern: '/old/{id}', targetPattern: '/new/{id}', sortOrder: 0 }])
      ),
      enumerateEndpoints: vi.fn(pagedFrom([{ guid: 'g', identifier: 'ep-one', name: 'One' }])),
    };
    render(<RewritesView />);
    const row = (await screen.findByText('/old/{id}')).closest('tr');
    expectHeaderTips();
    expect(within(row).getByText('Any')).toHaveAttribute('title', en.rewrites.anyMethodTip);
    await waitFor(() =>
      expect(within(row).getByText('ep-one')).toHaveAttribute('title', 'Applies to requests routed to One (ep-one).')
    );
    expect(within(row).getByText('/old/{id}').getAttribute('title')).toMatch(/parameterized/);
    expect(screen.getByRole('button', { name: /Add Rewrite/ })).toHaveAttribute('title', en.rewrites.addTip);
  });

  it('blocked headers page explains the column, cells and add button', async () => {
    mocks.auth.apiClient = { enumerateBlockedHeaders: vi.fn().mockResolvedValue(page([{ id: 1, headerName: 'x-secret' }])) };
    render(<BlockedHeadersView />);
    const cell = await screen.findByText('x-secret');
    expect(cell.getAttribute('title')).toMatch(/x-secret removed/);
    expectHeaderTips();
    const add = screen.getByRole('button', { name: /Add header/ });
    expect(add).toHaveAttribute('title', en.blockedHeaders.addDisabledTip);
    type(screen.getByLabelText('Header name'), 'X-Debug');
    expect(add).toHaveAttribute('title', 'Block X-Debug: strip it from requests forwarded to origins, starting within a few seconds.');
  });
});
