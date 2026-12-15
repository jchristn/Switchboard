import { describe, it, expect, vi, beforeEach } from 'vitest';
import { useState } from 'react';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import en from '../../i18n/locales/en/translation.json';
import { page, pagedFrom } from '../../test/enumeration';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, isAdmin: true },
  app: { showSuccess: () => {}, showError: () => {} },
}));

vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import EndpointsView, { detachAllMappings, buildEndpointSavePayload, endpointToForm } from './EndpointsView';
import EndpointPolicyEditor from '../policies/EndpointPolicyEditor';

const type = (el, value) => fireEvent.change(el, { target: { value } });

function endpointRecord(overrides = {}) {
  return {
    guid: 'g-1',
    identifier: 'ep-one',
    name: 'Endpoint One',
    loadBalancingMode: 'Weighted',
    timeoutMs: 30000,
    maxRequestBodySize: 1024,
    createdUtc: '2026-01-01T00:00:00Z',
    ...overrides,
  };
}

// A client whose mapping store shrinks as mappings are deleted, recording the order of calls.
function client(endpoints, mappings = []) {
  const calls = [];
  let store = [...mappings];
  return {
    calls,
    enumerateEndpoints: vi.fn(pagedFrom(endpoints)),
    enumerateRoutes: vi.fn().mockResolvedValue(page([])),
    enumerateMappings: vi.fn(async (q = {}) => page(store.filter((m) => !q.filters?.endpoint || m.endpointIdentifier === q.filters.endpoint))),
    enumerateOrigins: vi.fn().mockResolvedValue(page([])),
    deleteMapping: vi.fn(async (id) => {
      calls.push(`delete:${id}`);
      store = store.filter((m) => m.id !== id);
      return null;
    }),
    updateEndpoint: vi.fn(async (_guid, body) => {
      calls.push('update');
      return body;
    }),
    createEndpoint: vi.fn(async (body) => body),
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

describe('EndpointsView: endpoint actions (7.4.0)', () => {
  it('round-trips a Proxy endpoint with the new members at their defaults', () => {
    const payload = buildEndpointSavePayload(endpointToForm(endpointRecord()));
    expect(payload).toMatchObject({ action: 'Proxy', respond: null, redirect: null, responseRules: [] });
  });

  it('switches an endpoint to a static response, warns, removes its mappings before the save, and hides the proxy fields', async () => {
    const mappings = [
      { id: 7, endpointIdentifier: 'ep-one', originIdentifier: 'o1' },
      { id: 8, endpointIdentifier: 'ep-one', originIdentifier: 'o2' },
    ];
    const api = client([endpointRecord()], mappings);
    mocks.auth.apiClient = api;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    const action = within(dialog).getByLabelText(en.policies.action.label);
    expect(action).toHaveValue('Proxy');
    expect(within(action).getAllByRole('option').map((o) => o.value)).toEqual(['Proxy', 'Respond', 'Redirect']);
    expect(within(dialog).getByLabelText('Load Balancing')).toBeInTheDocument();

    fireEvent.change(action, { target: { value: 'Respond' } });
    expect(within(dialog).queryByLabelText('Load Balancing')).toBeNull();
    expect(within(dialog).getByTestId('endpoint-action-note')).toHaveTextContent(en.endpoints.actionNoOrigins);
    await waitFor(() => expect(within(dialog).getByTestId('endpoint-action-detach')).toHaveTextContent('2'));
    type(within(dialog).getByLabelText(en.policies.action.statusCode), '410');
    type(within(dialog).getByLabelText(en.policies.action.body), 'Gone: {rest}');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(api.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(api.calls).toEqual(['delete:7', 'delete:8', 'update']);
    expect(api.updateEndpoint.mock.calls[0][1]).toMatchObject({
      action: 'Respond',
      respond: { statusCode: 410, contentType: 'text/plain; charset=utf-8', body: 'Gone: {rest}', headers: {} },
    });
    expect(mocks.app.showSuccess).toHaveBeenCalledWith(expect.stringContaining('2'));
  });

  it('edits a redirect and leaves mappings alone for a Proxy save', async () => {
    const api = client([endpointRecord()], []);
    mocks.auth.apiClient = api;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(en.policies.action.label), { target: { value: 'Redirect' } });
    const status = within(dialog).getByLabelText(en.policies.action.statusCode);
    expect(within(status).getAllByRole('option').map((o) => o.value)).toEqual(['301', '302', '303', '307', '308']);
    fireEvent.change(status, { target: { value: '308' } });
    type(within(dialog).getByLabelText(en.policies.action.location), 'https://example.com/docs/{rest}');
    fireEvent.click(within(dialog).getByLabelText(en.policies.action.preserveQuery));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(api.updateEndpoint).toHaveBeenCalledTimes(1));
    expect(api.updateEndpoint.mock.calls[0][1]).toMatchObject({
      action: 'Redirect',
      redirect: { statusCode: 308, location: 'https://example.com/docs/{rest}', preserveQuery: true },
    });
    expect(api.deleteMapping).not.toHaveBeenCalled();
  });

  it('refuses to save an invalid redirect Location and stays on the form', async () => {
    const api = client([endpointRecord()], []);
    mocks.auth.apiClient = api;
    renderEndpoints();
    fireEvent.click(await screen.findByText('Endpoint One'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(en.policies.action.label), { target: { value: 'Redirect' } });
    type(within(dialog).getByLabelText(en.policies.action.location), '//evil.example');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Update' }));
    await waitFor(() => expect(within(dialog).getByText(/must not start with \/\//)).toBeInTheDocument());
    expect(api.updateEndpoint).not.toHaveBeenCalled();
  });

  it('marks static endpoints in the list, shows no load balancing for them, and has no Origins tab', async () => {
    const api = client([
      endpointRecord({ guid: 'g-s', identifier: 'robots', name: 'Robots', action: 'Respond', respond: { statusCode: 200, body: 'x' } }),
      endpointRecord({ guid: 'g-r', identifier: 'docs', name: 'Docs', action: 'Redirect', redirect: { statusCode: 302, location: '/d' } }),
    ]);
    mocks.auth.apiClient = api;
    mocks.auth.isAdmin = false;
    renderEndpoints();
    const robotsRow = (await screen.findByText('Robots')).closest('tr');
    expect(within(robotsRow).getByText(en.policies.badges.respond)).toHaveAttribute('title', en.policies.badgeTips.respond);
    expect(within(robotsRow).getByTitle(en.endpoints.lbNoOriginTip)).toHaveTextContent('—');
    const docsRow = screen.getByText('Docs').closest('tr');
    expect(within(docsRow).getByText(en.policies.badges.redirect)).toBeInTheDocument();

    fireEvent.click(robotsRow);
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(api.enumerateMappings).toHaveBeenCalled());
    expect(within(dialog).getByRole('radio', { name: new RegExp(en.endpoints.tabRoutes) })).toBeInTheDocument();
    expect(within(dialog).queryByRole('radio', { name: new RegExp(en.endpoints.tabOrigins) })).toBeNull();
  });

  it('keeps the Origins tab for a Proxy endpoint', async () => {
    mocks.auth.apiClient = client([endpointRecord()]);
    mocks.auth.isAdmin = false;
    renderEndpoints();
    fireEvent.click((await screen.findByText('Endpoint One')).closest('tr'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('radio', { name: new RegExp(en.endpoints.tabOrigins) })).toBeInTheDocument();
  });

  it('removes every mapping across pages', async () => {
    const mappings = Array.from({ length: 5 }, (_, i) => ({ id: i + 1, endpointIdentifier: 'ep', originIdentifier: `o${i}` }));
    const api = client([], mappings);
    // Serve two at a time, as a server with a small page would.
    const full = api.enumerateMappings.getMockImplementation();
    api.enumerateMappings.mockImplementation(async (q) => {
      const result = await full(q);
      return page(result.objects.slice(0, 2), { totalRecords: result.totalRecords });
    });
    expect(await detachAllMappings(api, 'ep')).toBe(5);
    expect(api.deleteMapping).toHaveBeenCalledTimes(5);
  });
});

// Holds the edited endpoint in React state for the policy editor.
function Harness({ initial, onState }) {
  const [form, setForm] = useState(initial);
  onState(form);
  return <EndpointPolicyEditor form={form} setForm={setForm} initialSection="responseRules" />;
}

describe('EndpointPolicyEditor: response rules (7.4.0)', () => {
  const setup = (initial = { identifier: 'ep' }) => {
    const state = { current: null };
    render(<Harness initial={initial} onState={(f) => (state.current = f)} />);
    return state;
  };

  it('adds, edits, reorders, and removes rules', () => {
    const state = setup();
    const panel = screen.getByRole('tabpanel');
    expect(within(panel).getByRole('heading', { name: en.policies.sections.responseRules })).toBeInTheDocument();
    fireEvent.click(within(panel).getByRole('button', { name: en.policies.responseRules.add }));
    fireEvent.click(within(panel).getByRole('button', { name: en.policies.responseRules.add }));
    expect(state.current.responseRules).toHaveLength(2);
    expect(state.current.responseRules[0]).toMatchObject({ action: 'Respond', match: { statusCodes: '404', operator: 'Present' }, respond: { statusCode: 404 } });

    const second = screen.getByTestId('response-rule-1');
    type(within(second).getByLabelText(en.policies.responseRules.name), 'fallback');
    // Operator and value stay disabled until a header is named.
    expect(within(second).getByLabelText(en.policies.responseRules.operator)).toBeDisabled();
    type(within(second).getByLabelText(en.policies.responseRules.header), 'x-error');
    fireEvent.change(within(second).getByLabelText(en.policies.responseRules.operator), { target: { value: 'Equals' } });
    // The match value comes before the static response's header value editor, which shares the label.
    type(within(second).getAllByLabelText(en.policies.responseRules.value)[0], 'missing');
    fireEvent.change(within(second).getByLabelText(en.policies.responseRules.action), { target: { value: 'Forward' } });
    type(within(second).getByLabelText(en.policies.responseRules.forwardOrigin), 'backup');
    expect(state.current.responseRules[1]).toMatchObject({
      name: 'fallback',
      match: { header: 'x-error', operator: 'Equals', value: 'missing' },
      action: 'Forward',
      forward: { origin: 'backup', path: null },
    });

    fireEvent.click(within(second).getByRole('button', { name: en.policies.moveUp }));
    expect(state.current.responseRules.map((r) => r.name)).toEqual(['fallback', null]);
    fireEvent.click(within(screen.getByTestId('response-rule-1')).getByRole('button', { name: en.policies.remove }));
    expect(state.current.responseRules.map((r) => r.name)).toEqual(['fallback']);
  });

  it('offers only the operators that can test a response header', () => {
    setup({ identifier: 'ep', responseRules: [{ match: { statusCodes: '404', header: 'x-a' } }] });
    const options = within(screen.getByLabelText(en.policies.responseRules.operator)).getAllByRole('option').map((o) => o.value);
    expect(options).toEqual(['Present', 'Absent', 'Equals', 'NotEquals', 'Prefix', 'Suffix', 'Contains', 'Regex']);
  });

  it('notes that a static endpoint ignores its response rules', () => {
    setup({ identifier: 'ep', action: 'Redirect', redirect: { statusCode: 302, location: '/' } });
    expect(screen.getByTestId('ignored-without-origin')).toHaveTextContent(en.policies.action.options.Redirect);
  });

  it('stops adding at the server limit', () => {
    setup({ identifier: 'ep', responseRules: Array.from({ length: 32 }, () => ({ match: { statusCodes: '404' } })) });
    expect(screen.getByRole('button', { name: en.policies.responseRules.add })).toBeDisabled();
  });
});
