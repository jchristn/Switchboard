import { describe, it, expect, vi } from 'vitest';
import { useState } from 'react';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import EndpointPolicyEditor, { ENDPOINT_POLICY_SECTIONS } from './EndpointPolicyEditor';
import { buildEndpointPayload, validateEndpointPolicies, activePolicyBadges, sectionSummary } from '../../utils/policies';
import { tipOf } from '../../test/tooltip';

// Holds the edited endpoint in real React state and exposes it for assertions.
function Harness({ initial, boundOrigins = null, readOnly = false, initialSection, apiClient = null, onState }) {
  const [form, setForm] = useState(initial);
  onState(form);
  return (
    <EndpointPolicyEditor form={form} setForm={setForm} boundOrigins={boundOrigins} readOnly={readOnly} initialSection={initialSection} apiClient={apiClient} />
  );
}

function setup(initial = { identifier: 'ep' }, opts = {}) {
  const state = { current: null };
  const utils = render(<Harness initial={initial} {...opts} onState={(f) => (state.current = f)} />);
  return { ...utils, state };
}

const panel = () => screen.getByRole('tabpanel');
const openSection = (label) => fireEvent.click(screen.getByRole('tab', { name: new RegExp(`^${label}`) }));
const type = (el, value) => fireEvent.change(el, { target: { value } });

const SECTION_LABELS = {
  hosts: 'Hosts',
  match: 'Match conditions',
  headers: 'Header rules',
  rateLimit: 'Rate limit',
  cors: 'CORS',
  affinity: 'Affinity',
  auth: 'Authentication',
  ipFilter: 'IP filter',
  maintenance: 'Maintenance',
  retry: 'Retry policy',
  timeouts: 'Timeouts',
  compression: 'Compression',
  cache: 'Response cache',
  pinning: 'Pinning rules',
  responseRules: 'Response rules',
  history: 'History',
  hooks: 'Hooks',
};

describe('EndpointPolicyEditor navigation', () => {
  it('lists every section and renders each one', () => {
    setup();
    expect(screen.getAllByRole('tab')).toHaveLength(ENDPOINT_POLICY_SECTIONS.length);
    for (const key of ENDPOINT_POLICY_SECTIONS) {
      openSection(SECTION_LABELS[key]);
      expect(screen.getByRole('tab', { name: new RegExp(`^${SECTION_LABELS[key]}`) })).toHaveAttribute('aria-selected', 'true');
      expect(within(panel()).getByRole('heading', { name: SECTION_LABELS[key] })).toBeInTheDocument();
    }
  });

  it('shows counts and enabled markers in the navigator', () => {
    setup({ hosts: ['a.example.com', 'b.example.com'], rateLimit: { enabled: true } });
    expect(screen.getByRole('tab', { name: /^Hosts/ })).toHaveTextContent('2');
    expect(screen.getByRole('tab', { name: /^Rate limit/ })).toHaveTextContent('Enabled');
    expect(screen.getByRole('tab', { name: /^Match conditions/ })).not.toHaveTextContent(/\d/);
  });

  it('honors initialSection', () => {
    setup({}, { initialSection: 'timeouts' });
    expect(within(panel()).getByRole('heading', { name: 'Timeouts' })).toBeInTheDocument();
  });
});

describe('hosts', () => {
  it('adds (comma separated), dedupes, and removes hosts', () => {
    const { state } = setup();
    type(within(panel()).getByLabelText('Hosts'), 'a.example.com, *.b.example.com');
    fireEvent.click(within(panel()).getByRole('button', { name: /Add/ }));
    expect(state.current.hosts).toEqual(['a.example.com', '*.b.example.com']);
    type(within(panel()).getByLabelText('Hosts'), 'a.example.com');
    fireEvent.keyDown(within(panel()).getByLabelText('Hosts'), { key: 'Enter' });
    expect(state.current.hosts).toEqual(['a.example.com', '*.b.example.com']);
    fireEvent.click(within(panel()).getByRole('button', { name: 'Remove a.example.com' }));
    expect(state.current.hosts).toEqual(['*.b.example.com']);
  });
});

describe('match conditions', () => {
  it('adds a row, edits every field, and removes it', () => {
    const { state } = setup();
    openSection('Match conditions');
    fireEvent.click(screen.getByRole('button', { name: /Add condition/ }));
    const row = screen.getByTestId('match-row-0');
    fireEvent.change(within(row).getByLabelText('Source'), { target: { value: 'Query' } });
    type(within(row).getByLabelText('Name'), 'version');
    fireEvent.change(within(row).getByLabelText('Operator'), { target: { value: 'In' } });
    type(within(row).getByLabelText('Value'), 'v1,v2');
    fireEvent.click(within(row).getByLabelText('Ignore case'));
    expect(state.current.matchConditions).toEqual([{ source: 'Query', name: 'version', operator: 'In', value: 'v1,v2', ignoreCase: true }]);
    fireEvent.click(within(row).getByRole('button', { name: 'Remove' }));
    expect(state.current.matchConditions).toEqual([]);
  });

  it('disables the value for Present/Absent operators', () => {
    setup({ matchConditions: [{ source: 'Header', name: 'x-a', operator: 'Present', value: null }] });
    openSection('Match conditions');
    expect(within(screen.getByTestId('match-row-0')).getByLabelText('Value')).toBeDisabled();
  });

  it('disables and clears the name for sources that take none', () => {
    const { state } = setup({ matchConditions: [{ source: 'Header', name: 'x-a', operator: 'Equals', value: '1' }] });
    openSection('Match conditions');
    const row = screen.getByTestId('match-row-0');
    expect(within(row).getByLabelText('Name')).toBeEnabled();
    for (const source of ['Method', 'Path', 'Host', 'ClientIp']) {
      fireEvent.change(within(row).getByLabelText('Source'), { target: { value: source } });
      expect(within(row).getByLabelText('Name')).toBeDisabled();
      expect(state.current.matchConditions[0]).toMatchObject({ source, name: '' });
    }
    fireEvent.change(within(row).getByLabelText('Operator'), { target: { value: 'Cidr' } });
    type(within(row).getByLabelText('Value'), '10.0.0.0/8');
    expect(buildEndpointPayload(state.current).matchConditions).toEqual([{ source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/8', ignoreCase: false }]);
  });
});

// The group's own controls, not those of nested groups.
const own = (group, selector) => group.querySelector(`:scope > ${selector}`);
const ownButton = (group, name) => within(own(group, '.pol-mexpr__actions')).getByRole('button', { name });
const ownKind = (group, name) => within(own(group, '.pol-mexpr__group-head')).getByRole('radio', { name });
const LEAF = (source, value, extra = {}) => ({ condition: { source, name: '', operator: 'Equals', value, ignoreCase: false, ...extra } });

describe('match expression editor', () => {
  it('creates an expression, edits its condition, and shows the summary', () => {
    const { state } = setup();
    openSection('Match conditions');
    expect(state.current.match).toBeUndefined();
    fireEvent.click(screen.getByRole('button', { name: /Create match expression/ }));
    expect(state.current.match).toEqual({ all: [{ condition: { source: 'Header', name: '', operator: 'Equals', value: '', ignoreCase: false } }] });
    const row = screen.getByTestId('match-expr-leaf-0');
    type(within(row).getByLabelText('Name'), 'x-beta');
    type(within(row).getByLabelText('Value'), '1');
    expect(state.current.match.all[0].condition).toMatchObject({ name: 'x-beta', value: '1' });
    expect(screen.getByTestId('match-expression-summary')).toHaveTextContent('ALL(header x-beta = "1")');
    // The navigator counts flat conditions plus expression conditions.
    expect(screen.getByRole('tab', { name: /^Match conditions/ })).toHaveTextContent('1');
  });

  it('adds conditions and groups, and removes entries and the whole expression', () => {
    const { state } = setup({ match: { all: [LEAF('Method', 'GET')] } });
    openSection('Match conditions');
    const root = screen.getByTestId('match-expr-group-root');
    fireEvent.click(ownButton(root, 'Add condition'));
    fireEvent.click(ownButton(root, 'Add group'));
    expect(state.current.match.all).toHaveLength(3);
    expect(state.current.match.all[2]).toEqual({ any: [{ condition: { source: 'Header', name: '', operator: 'Equals', value: '', ignoreCase: false } }] });
    // Add a condition inside the nested group.
    fireEvent.click(ownButton(screen.getByTestId('match-expr-group-2'), 'Add condition'));
    expect(state.current.match.all[2].any).toHaveLength(2);
    // Remove the second condition of the root, then the nested group.
    fireEvent.click(within(screen.getByTestId('match-expr-leaf-1')).getByRole('button', { name: 'Remove' }));
    expect(state.current.match.all).toHaveLength(2);
    fireEvent.click(within(own(screen.getByTestId('match-expr-group-1'), '.pol-mexpr__group-head')).getByRole('button', { name: 'Remove group' }));
    expect(state.current.match).toEqual({ all: [LEAF('Method', 'GET')] });
    fireEvent.click(screen.getByRole('button', { name: /Remove expression/ }));
    expect(state.current.match).toBeNull();
    expect(buildEndpointPayload(state.current).match).toBeNull();
    expect(screen.getByRole('button', { name: /Create match expression/ })).toBeInTheDocument();
  });

  it('toggles All / Any / Not without losing entries', () => {
    const a = LEAF('Method', 'GET');
    const b = LEAF('Path', '/x', { operator: 'Prefix' });
    const { state } = setup({ match: { all: [a, b] } });
    openSection('Match conditions');
    const root = () => screen.getByTestId('match-expr-group-root');
    expect(ownKind(root(), 'All')).toHaveAttribute('aria-checked', 'true');
    expect(ownKind(root(), 'Any').getAttribute('title')).toMatch(/at least one/);
    fireEvent.click(ownKind(root(), 'Any'));
    expect(state.current.match).toEqual({ any: [a, b] });
    // Several entries under Not are wrapped in a group of the previous kind: Not(Any(a, b)) = none of them.
    fireEvent.click(ownKind(root(), 'Not'));
    expect(state.current.match).toEqual({ not: { any: [a, b] } });
    expect(screen.getByTestId('match-expression-summary')).toHaveTextContent('NOT(ANY(method = "GET", path starts with "/x"))');
    // A Not holding its entry offers no add buttons.
    expect(own(root(), '.pol-mexpr__actions')).toBeNull();
    // Back to All: the Not's one entry becomes the list.
    fireEvent.click(ownKind(root(), 'All'));
    expect(state.current.match).toEqual({ all: [{ any: [a, b] }] });
  });

  it('lets an emptied Not take a new entry', () => {
    const { state } = setup({ match: { not: LEAF('Method', 'GET') } });
    openSection('Match conditions');
    fireEvent.click(within(screen.getByTestId('match-expr-leaf-0')).getByRole('button', { name: 'Remove' }));
    expect(state.current.match).toEqual({ not: null });
    expect(screen.getByText(/Not needs one entry/)).toBeInTheDocument();
    expect(screen.getByText(/Match expression at Not: the group has no entries/)).toBeInTheDocument();
    fireEvent.click(ownButton(screen.getByTestId('match-expr-group-root'), 'Add group'));
    expect(state.current.match).toEqual({ not: { any: [{ condition: { source: 'Header', name: '', operator: 'Equals', value: '', ignoreCase: false } }] } });
  });

  it('disables Add group at the depth limit', () => {
    // Six Not groups, then an All group at level 7 holding a condition at level 8.
    let match = { all: [LEAF('Method', 'GET')] };
    for (let i = 0; i < 6; i++) match = { not: match };
    setup({ match });
    openSection('Match conditions');
    const deepest = screen.getByTestId('match-expr-group-0-0-0-0-0-0');
    expect(ownButton(deepest, 'Add condition')).toBeEnabled();
    expect(ownButton(deepest, 'Add group')).toBeDisabled();
    expect(ownButton(deepest, 'Add group').getAttribute('title')).toMatch(/at most 8 levels/);
  });

  it('hides editing controls when read-only', () => {
    setup({ match: { any: [LEAF('Method', 'GET')] } }, { readOnly: true });
    openSection('Match conditions');
    expect(screen.queryByRole('button', { name: /Remove expression/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Add group' })).toBeNull();
    expect(screen.queryByRole('radio')).toBeNull();
    expect(screen.getByTestId('match-expression-summary')).toHaveTextContent('ANY(method = "GET")');
  });

  it('titles every control of the expression editor', () => {
    setup({ match: { all: [LEAF('Method', 'GET'), { not: LEAF('Header', '1', { name: 'x-a' }) }, { any: [] }] } });
    openSection('Match conditions');
    const missing = [...panel().querySelectorAll('input, select, textarea, button, label.form-label')]
      .filter((el) => !tipOf(el))
      .map((el) => `${el.tagName} ${el.textContent || el.getAttribute('aria-label') || ''}`);
    expect(missing).toEqual([]);
  });
});

describe('header rules', () => {
  const rules = [
    { phase: 'Request', action: 'Set', name: 'x-one', value: '1' },
    { phase: 'Response', action: 'Remove', name: 'x-sb-origin-id', value: null },
  ];

  it('shows template variable help and disables the value for Remove', () => {
    setup({ headerRules: rules });
    openSection('Header rules');
    expect(screen.getByText('Template variables')).toBeInTheDocument();
    expect(screen.getByText(/\{client_ip\}/)).toBeInTheDocument();
    expect(within(screen.getByTestId('header-row-1')).getByLabelText('Value')).toBeDisabled();
    expect(within(screen.getByTestId('header-row-0')).getByLabelText('Value')).not.toBeDisabled();
  });

  it('reorders, edits, adds, and removes rules', () => {
    const { state } = setup({ headerRules: rules });
    openSection('Header rules');
    fireEvent.click(within(screen.getByTestId('header-row-1')).getByRole('button', { name: 'Move up' }));
    expect(state.current.headerRules.map((r) => r.name)).toEqual(['x-sb-origin-id', 'x-one']);
    expect(within(screen.getByTestId('header-row-0')).getByRole('button', { name: 'Move up' })).toBeDisabled();
    expect(within(screen.getByTestId('header-row-1')).getByRole('button', { name: 'Move down' })).toBeDisabled();
    fireEvent.change(within(screen.getByTestId('header-row-1')).getByLabelText('Phase'), { target: { value: 'Response' } });
    fireEvent.change(within(screen.getByTestId('header-row-1')).getByLabelText('Action'), { target: { value: 'Add' } });
    type(within(screen.getByTestId('header-row-1')).getByLabelText('Value'), '{request_id}');
    expect(state.current.headerRules[1]).toEqual({ phase: 'Response', action: 'Add', name: 'x-one', value: '{request_id}' });
    fireEvent.click(screen.getByRole('button', { name: /Add rule/ }));
    expect(state.current.headerRules[2]).toEqual({ phase: 'Request', action: 'Set', name: '', value: '' });
    fireEvent.click(within(screen.getByTestId('header-row-0')).getByRole('button', { name: 'Remove' }));
    expect(state.current.headerRules.map((r) => r.name)).toEqual(['x-one', '']);
  });
});

describe('rate limit', () => {
  it('edits all fields and only enables the key name for named sources', () => {
    const { state } = setup();
    openSection('Rate limit');
    const p = panel();
    expect(within(p).getByLabelText('Key name')).toBeDisabled();
    fireEvent.click(within(p).getByLabelText('Enforce rate limit'));
    type(within(p).getByLabelText('Requests per window'), '10');
    type(within(p).getByLabelText('Window (seconds)'), '');
    type(within(p).getByLabelText('Burst'), '20');
    fireEvent.change(within(p).getByLabelText('Key source'), { target: { value: 'Header' } });
    expect(within(p).getByLabelText('Key name')).not.toBeDisabled();
    type(within(p).getByLabelText('Key name'), 'x-tenant');
    fireEvent.click(within(p).getByLabelText(/RateLimit-Limit/));
    expect(state.current.rateLimit).toEqual({
      enabled: true,
      permitLimit: 10,
      windowSeconds: '',
      burst: 20,
      keySource: 'Header',
      keyName: 'x-tenant',
      includeHeaders: false,
      scope: 'Instance',
      onStoreFailure: 'LocalFallback',
    });
    expect(buildEndpointPayload(state.current).rateLimit.windowSeconds).toBe(60);
    expect(within(p).getByText('Range 1 to 1000000.')).toBeInTheDocument();
  });

  it('sets a shared scope and enables the store failure choice only for it', () => {
    const { state } = setup();
    openSection('Rate limit');
    const p = panel();
    expect(within(p).getByLabelText('When the store is unreachable')).toBeDisabled();
    fireEvent.change(within(p).getByLabelText('Scope'), { target: { value: 'Shared' } });
    expect(within(p).getByLabelText('When the store is unreachable')).not.toBeDisabled();
    fireEvent.change(within(p).getByLabelText('When the store is unreachable'), { target: { value: 'FailOpen' } });
    expect(state.current.rateLimit).toMatchObject({ scope: 'Shared', onStoreFailure: 'FailOpen' });
  });

  it('offers every key source', () => {
    setup();
    openSection('Rate limit');
    const options = within(within(panel()).getByLabelText('Key source')).getAllByRole('option').map((o) => o.value);
    expect(options).toEqual(['ClientIp', 'Header', 'Cookie', 'Query', 'RouteParameter', 'AuthIdentity', 'Global', 'Path']);
  });
});

describe('CORS', () => {
  it('switches between inherit and custom and edits the custom policy', () => {
    const { state } = setup();
    openSection('CORS');
    expect(screen.getByLabelText('Inherit global default')).toBeChecked();
    expect(screen.getByText(/uses the global CORS policy/)).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Custom for this endpoint'));
    expect(state.current.cors).toMatchObject({ enabled: true, allowedHeaders: ['*'], maxAgeSeconds: 600 });
    type(screen.getByLabelText('Allowed origins'), 'https://app.example.com');
    fireEvent.keyDown(screen.getByLabelText('Allowed origins'), { key: 'Enter' });
    type(screen.getByLabelText('Allowed methods'), 'get');
    fireEvent.keyDown(screen.getByLabelText('Allowed methods'), { key: 'Enter' });
    type(screen.getByLabelText('Exposed headers'), 'x-request-id');
    fireEvent.keyDown(screen.getByLabelText('Exposed headers'), { key: 'Enter' });
    fireEvent.click(screen.getByLabelText('Allow credentials'));
    type(screen.getByLabelText('Preflight max age (seconds)'), '120');
    expect(state.current.cors.allowedOrigins).toEqual(['https://app.example.com']);
    expect(state.current.cors.allowedMethods).toEqual(['GET', 'HEAD', 'POST', 'PUT', 'PATCH', 'DELETE', 'OPTIONS']);
    expect(state.current.cors.exposedHeaders).toEqual(['x-request-id']);
    expect(state.current.cors.allowCredentials).toBe(true);
    expect(state.current.cors.maxAgeSeconds).toBe(120);
    fireEvent.click(screen.getByLabelText('Inherit global default'));
    expect(state.current.cors).toBeNull();
  });

  it('uppercases added methods', () => {
    const { state } = setup({ cors: { enabled: true, allowedMethods: [] } });
    openSection('CORS');
    type(screen.getByLabelText('Allowed methods'), 'patch');
    fireEvent.keyDown(screen.getByLabelText('Allowed methods'), { key: 'Enter' });
    expect(state.current.cors.allowedMethods).toEqual(['PATCH']);
  });
});

describe('affinity', () => {
  it('edits key source (legacy default, no Global) and cookie settings', () => {
    const { state } = setup();
    openSection('Affinity');
    const p = panel();
    const opts = within(within(p).getByLabelText('Key source')).getAllByRole('option').map((o) => o.value);
    expect(opts).toEqual(['', 'ClientIp', 'Header', 'Cookie', 'Query', 'RouteParameter', 'AuthIdentity', 'Path']);
    fireEvent.change(within(p).getByLabelText('Key source'), { target: { value: 'Cookie' } });
    type(within(p).getByLabelText('Key name'), 'session');
    fireEvent.click(within(p).getByLabelText('Issue and honor the affinity cookie'));
    type(within(p).getByLabelText('Cookie name'), 'sb-aff');
    type(within(p).getByLabelText('Lifetime (seconds)'), '3600');
    type(within(p).getByLabelText('Path'), '/api');
    fireEvent.change(within(p).getByLabelText('SameSite'), { target: { value: 'Strict' } });
    fireEvent.click(within(p).getByLabelText('Secure'));
    fireEvent.click(within(p).getByLabelText('HttpOnly'));
    expect(state.current.affinity).toEqual({
      keySource: 'Cookie',
      keyName: 'session',
      cookie: { enabled: true, name: 'sb-aff', ttlSeconds: 3600, path: '/api', secure: true, httpOnly: false, sameSite: 'Strict' },
      learnFromResponseHeader: null,
      learnedTtlSeconds: 300,
      drainTimeoutMs: 30000,
      learnedOnStoreFailure: 'Balance',
      learnedOnOriginUnavailable: 'Forget',
      learnedRefreshIntervalSeconds: 0,
    });
    fireEvent.change(within(p).getByLabelText('Key source'), { target: { value: '' } });
    expect(state.current.affinity.keySource).toBeNull();
  });

  it('edits learned affinity and enables its lifetime only with a header', () => {
    const { state } = setup();
    openSection('Affinity');
    const p = panel();
    expect(within(p).getByLabelText('Learned entry lifetime (seconds)')).toBeDisabled();
    type(within(p).getByLabelText('Learn from response header'), 'Mcp-Session-Id');
    type(within(p).getByLabelText('Learned entry lifetime (seconds)'), '600');
    expect(state.current.affinity).toMatchObject({ learnFromResponseHeader: 'Mcp-Session-Id', learnedTtlSeconds: 600 });
    type(within(p).getByLabelText('Learn from response header'), '  ');
    expect(buildEndpointPayload(state.current).affinity.learnFromResponseHeader).toBeNull();
  });

  it('edits the learned affinity store failure, unavailable origin, and refresh interval options (7.2.0)', () => {
    const { state } = setup();
    openSection('Affinity');
    const p = panel();
    const storeFailure = within(p).getByLabelText('When the learned store fails');
    const unavailable = within(p).getByLabelText('When the learned origin is unavailable');
    const refresh = within(p).getByLabelText('Lifetime refresh interval (seconds)');
    expect(storeFailure).toBeDisabled();
    expect(unavailable).toBeDisabled();
    expect(refresh).toBeDisabled();
    expect(storeFailure).toHaveValue('Balance');
    expect(unavailable).toHaveValue('Forget');
    expect(refresh).toHaveValue(0);

    type(within(p).getByLabelText('Learn from response header'), 'Mcp-Session-Id');
    expect(within(storeFailure).getAllByRole('option').map((o) => o.value)).toEqual(['Balance', 'LocalFallback', 'Reject503']);
    expect(within(unavailable).getAllByRole('option').map((o) => o.value)).toEqual(['Forget', 'Keep']);
    fireEvent.change(storeFailure, { target: { value: 'LocalFallback' } });
    fireEvent.change(unavailable, { target: { value: 'Keep' } });
    type(refresh, '60');
    expect(state.current.affinity).toMatchObject({
      learnFromResponseHeader: 'Mcp-Session-Id',
      learnedOnStoreFailure: 'LocalFallback',
      learnedOnOriginUnavailable: 'Keep',
      learnedRefreshIntervalSeconds: 60,
    });
    expect(buildEndpointPayload(state.current).affinity).toMatchObject({
      learnedOnStoreFailure: 'LocalFallback',
      learnedOnOriginUnavailable: 'Keep',
      learnedRefreshIntervalSeconds: 60,
    });
  });

  it('enables the drain hold only with learned or cookie affinity', () => {
    const { state } = setup();
    openSection('Affinity');
    const p = panel();
    expect(within(p).getByLabelText('Drain hold for pinned sessions (ms)')).toBeDisabled();
    fireEvent.click(within(p).getByLabelText('Issue and honor the affinity cookie'));
    type(within(p).getByLabelText('Drain hold for pinned sessions (ms)'), '120000');
    expect(state.current.affinity.drainTimeoutMs).toBe(120000);
    expect(buildEndpointPayload(state.current).affinity.drainTimeoutMs).toBe(120000);
  });
});

describe('authentication', () => {
  it('edits API key settings and static keys', () => {
    const { state } = setup();
    openSection('Authentication');
    fireEvent.click(screen.getByLabelText('Accept API keys'));
    type(screen.getByLabelText('Header name'), 'x-key');
    type(screen.getByLabelText('Query parameter'), 'api_key');
    fireEvent.click(screen.getByRole('button', { name: /Add key/ }));
    const row = screen.getByTestId('apikey-row-0');
    type(within(row).getByLabelText('Name'), 'ci');
    type(within(row).getByLabelText('Key'), 'k'.repeat(20));
    type(within(row).getByLabelText('SHA-256'), 'a'.repeat(64));
    fireEvent.click(within(row).getByLabelText('Active'));
    fireEvent.click(screen.getByLabelText(/credential bearer tokens/));
    fireEvent.click(screen.getByLabelText('Strip the key before forwarding'));
    fireEvent.click(screen.getByLabelText(/Also invoke the authentication callback/));
    const ak = state.current.authentication.apiKey;
    expect(ak).toMatchObject({ enabled: true, headerName: 'x-key', queryParameter: 'api_key', useCredentialStore: false, stripFromRequest: false });
    expect(ak.keys).toEqual([{ name: 'ci', key: 'k'.repeat(20), keySha256: 'a'.repeat(64), active: false }]);
    expect(state.current.authentication.invokeCallback).toBe(true);
    // Key input is masked until revealed.
    expect(within(row).getByLabelText('Key')).toHaveAttribute('type', 'password');
    fireEvent.click(within(row).getByRole('button', { name: 'Show' }));
    expect(within(row).getByLabelText('Key')).toHaveAttribute('type', 'text');
    fireEvent.click(within(row).getByRole('button', { name: 'Remove' }));
    expect(state.current.authentication.apiKey.keys).toEqual([]);
  });

  it('edits JWT settings including lists and claim dictionaries', () => {
    const { state } = setup({ authentication: { jwt: { requiredClaims: { role: 'admin' } } } });
    openSection('Authentication');
    fireEvent.click(screen.getByLabelText('Accept JWT bearer tokens'));
    type(screen.getByLabelText('JWKS URL'), 'https://issuer.example.com/jwks');
    type(screen.getByLabelText('Signing key (HMAC)'), 'x'.repeat(32));
    type(screen.getByLabelText('Identity claim'), 'email');
    type(screen.getByLabelText('Clock skew (seconds)'), '30');
    type(screen.getByLabelText('JWKS refresh (seconds)'), '600');
    type(screen.getByLabelText('Valid issuers'), 'https://issuer.example.com');
    fireEvent.keyDown(screen.getByLabelText('Valid issuers'), { key: 'Enter' });
    type(screen.getByLabelText('Valid audiences'), 'api');
    fireEvent.keyDown(screen.getByLabelText('Valid audiences'), { key: 'Enter' });
    type(screen.getByLabelText('Allowed algorithms'), 'RS256');
    fireEvent.keyDown(screen.getByLabelText('Allowed algorithms'), { key: 'Enter' });

    const required = screen.getByRole('group', { name: 'Required claims' });
    expect(within(required).getByText('role')).toBeInTheDocument();
    type(within(required).getByLabelText('Value role'), 'owner');
    type(within(required).getByLabelText('Claim'), 'tenant');
    type(within(required).getByLabelText('Value'), 'acme');
    fireEvent.click(within(required).getByRole('button', { name: /Add/ }));

    const forwarded = screen.getByRole('group', { name: 'Forwarded claims' });
    type(within(forwarded).getByLabelText('Claim'), 'sub');
    type(within(forwarded).getByLabelText('Header'), 'x-user-id');
    fireEvent.keyDown(within(forwarded).getByLabelText('Header'), { key: 'Enter' });

    const jwt = state.current.authentication.jwt;
    expect(jwt).toMatchObject({
      enabled: true,
      jwksUrl: 'https://issuer.example.com/jwks',
      signingKey: 'x'.repeat(32),
      identityClaim: 'email',
      clockSkewSeconds: 30,
      jwksRefreshSeconds: 600,
      validIssuers: ['https://issuer.example.com'],
      validAudiences: ['api'],
      allowedAlgorithms: ['RS256'],
      requiredClaims: { role: 'owner', tenant: 'acme' },
      forwardClaims: { sub: 'x-user-id' },
    });
    fireEvent.click(within(required).getByRole('button', { name: 'Remove role' }));
    expect(state.current.authentication.jwt.requiredClaims).toEqual({ tenant: 'acme' });
  });
  const HASH_A = 'pbkdf2-sha256$210000$c2FsdHNhbHRzYWx0c2FsdA==$aGFzaGhhc2hoYXNoaGFzaGhhc2hoYXNoaGFzaGhhc2g=';
  const HASH_B = 'pbkdf2-sha256$210000$b3RoZXJzYWx0b3RoZXJzYQ==$b3RoZXJoYXNob3RoZXJoYXNob3RoZXJoYXNob3RoZXI=';

  it('hashes a Basic password through the API and stores only the returned hash', async () => {
    const apiClient = { hashBasicPassword: vi.fn().mockResolvedValue({ passwordHash: HASH_A, algorithm: 'pbkdf2-sha256', iterations: 210000 }) };
    const { state } = setup({ identifier: 'ep' }, { apiClient });
    openSection('Authentication');
    fireEvent.click(screen.getByLabelText('Enable Basic authentication'));
    type(screen.getByLabelText('Realm'), 'Staff');
    const adder = screen.getByTestId('basic-user-adder');
    type(within(adder).getByLabelText('User name'), ' alice ');
    type(within(adder).getByLabelText('Password'), 'correct horse');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    await waitFor(() => expect(state.current.authentication.basic.users).toHaveLength(1));
    expect(apiClient.hashBasicPassword).toHaveBeenCalledWith('correct horse');
    expect(state.current.authentication.basic).toMatchObject({ enabled: true, realm: 'Staff', users: [{ username: 'alice', passwordHash: HASH_A, active: true }] });
    // The plaintext never reaches policy state, and the adder is cleared.
    expect(JSON.stringify(state.current)).not.toContain('correct horse');
    expect(within(adder).getByLabelText('Password')).toHaveValue('');
    expect(within(adder).getByLabelText('User name')).toHaveValue('');
    // The row shows a truncated hash with the full hash on hover, and a valid-hash badge.
    const hash = screen.getByTestId('basic-user-hash-0');
    expect(hash).toHaveTextContent('pbkdf2-sha256$210000$…aGFzaGhh');
    expect(hash).toHaveAttribute('title', HASH_A);
    expect(within(screen.getByTestId('basic-user-row-0')).getByText('Hashed')).toBeInTheDocument();

    // Adding the same username again replaces its hash rather than adding a second row.
    apiClient.hashBasicPassword.mockResolvedValueOnce({ passwordHash: HASH_B });
    type(within(adder).getByLabelText('User name'), 'alice');
    type(within(adder).getByLabelText('Password'), 'another secret');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    await waitFor(() => expect(state.current.authentication.basic.users[0].passwordHash).toBe(HASH_B));
    expect(state.current.authentication.basic.users).toHaveLength(1);

    // Deactivate and remove.
    fireEvent.click(within(screen.getByTestId('basic-user-row-0')).getByLabelText('Active'));
    expect(state.current.authentication.basic.users[0].active).toBe(false);
    fireEvent.click(screen.getByLabelText('Strip the Authorization header before forwarding'));
    expect(state.current.authentication.basic.stripFromRequest).toBe(false);
    fireEvent.click(within(screen.getByTestId('basic-user-row-0')).getByRole('button', { name: 'Remove' }));
    expect(state.current.authentication.basic.users).toEqual([]);
  });

  it('checks the username and password length before calling the API, and reports API errors', async () => {
    const apiClient = { hashBasicPassword: vi.fn().mockRejectedValue(new Error('Password must be 8 to 256 characters.')) };
    const { state } = setup({ identifier: 'ep' }, { apiClient });
    openSection('Authentication');
    const adder = screen.getByTestId('basic-user-adder');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a user name.');
    type(within(adder).getByLabelText('User name'), 'bob');
    type(within(adder).getByLabelText('Password'), 'short');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    expect(screen.getByRole('alert')).toHaveTextContent('The password must be 8 to 256 characters.');
    expect(apiClient.hashBasicPassword).not.toHaveBeenCalled();
    type(within(adder).getByLabelText('Password'), 'long enough');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Password must be 8 to 256 characters.'));
    expect(apiClient.hashBasicPassword).toHaveBeenCalledTimes(1);
    expect(state.current.authentication?.basic?.users ?? []).toEqual([]);
  });

  it('reports that hashing is unavailable without an API client', () => {
    setup();
    openSection('Authentication');
    const adder = screen.getByTestId('basic-user-adder');
    type(within(adder).getByLabelText('User name'), 'carol');
    type(within(adder).getByLabelText('Password'), 'long enough');
    fireEvent.click(within(adder).getByRole('button', { name: /Hash and add/ }));
    expect(screen.getByRole('alert')).toHaveTextContent('The password could not be hashed.');
  });

  it('flags a stored hash that is not in the server format', () => {
    setup({ authentication: { basic: { enabled: true, users: [{ username: 'dave', passwordHash: 'plaintext-password', active: true }] } } });
    openSection('Authentication');
    expect(within(screen.getByTestId('basic-user-row-0')).getByText('Invalid hash')).toBeInTheDocument();
  });

  it('hides the Basic user adder when read-only', () => {
    setup({ authentication: { basic: { enabled: true, users: [{ username: 'erin', passwordHash: HASH_A, active: true }] } } }, { readOnly: true });
    openSection('Authentication');
    expect(screen.queryByTestId('basic-user-adder')).not.toBeInTheDocument();
    expect(screen.getByTestId('basic-user-hash-0')).toHaveAttribute('title', HASH_A);
  });

  it('edits forward authentication settings including cache and TLS', () => {
    const { state } = setup();
    openSection('Authentication');
    fireEvent.click(screen.getByLabelText('Enable forward authentication'));
    type(screen.getByLabelText('Service URL'), 'https://auth.internal/verify');
    fireEvent.change(screen.getByLabelText('Method'), { target: { value: 'POST' } });
    type(screen.getByLabelText('Timeout (ms)'), '2500');
    type(screen.getByLabelText('Identity header'), 'Remote-User');
    type(screen.getByLabelText('Headers copied to the origin'), 'Remote-User');
    fireEvent.keyDown(screen.getByLabelText('Headers copied to the origin'), { key: 'Enter' });
    type(screen.getByLabelText('Cache lifetime (s)'), '30');
    type(screen.getByLabelText('Cache key header'), 'Authorization');
    type(screen.getByLabelText('Cache key cookie'), 'session');
    type(screen.getByLabelText('Cache entries'), '500');
    fireEvent.click(screen.getByLabelText("Validate the service's certificate"));
    type(screen.getByLabelText('Server name'), 'auth.example.com');
    type(screen.getByLabelText('Client certificate file'), '/certs/client.pem');
    type(screen.getByLabelText('Client key file'), '/certs/client.key');
    const fa = state.current.authentication.forwardAuth;
    expect(fa).toMatchObject({
      enabled: true,
      url: 'https://auth.internal/verify',
      method: 'POST',
      timeoutMs: 2500,
      identityHeader: 'Remote-User',
      requestHeaders: ['Authorization', 'Cookie'],
      responseHeaders: ['Remote-User'],
      cacheTtlSeconds: 30,
      cacheKeyHeader: 'Authorization',
      cacheKeyCookie: 'session',
      cacheMaxEntries: 500,
      tls: { validateCertificate: false, serverName: 'auth.example.com', clientCertificateFile: '/certs/client.pem', clientKeyFile: '/certs/client.key' },
    });
    expect(screen.getByText(/API key, JWT, Basic, then forward authentication/)).toBeInTheDocument();
  });
});

describe('IP filter', () => {
  it('edits mode and CIDRs and warns about an empty allow list', () => {
    const { state } = setup();
    openSection('IP filter');
    fireEvent.click(screen.getByLabelText('Enforce IP filter'));
    expect(screen.getByRole('note')).toHaveTextContent('rejects every request');
    type(screen.getByLabelText('Addresses and CIDR ranges'), '10.0.0.0/8 ::1');
    fireEvent.keyDown(screen.getByLabelText('Addresses and CIDR ranges'), { key: 'Enter' });
    expect(screen.queryByRole('note')).toBeNull();
    fireEvent.change(screen.getByLabelText('Mode'), { target: { value: 'Deny' } });
    expect(state.current.ipFilter).toEqual({ enabled: true, mode: 'Deny', cidrs: ['10.0.0.0/8', '::1'] });
  });
});

describe('maintenance', () => {
  it('edits every field', () => {
    const { state } = setup();
    openSection('Maintenance');
    fireEvent.click(screen.getByLabelText('Maintenance mode'));
    type(screen.getByLabelText('Status code'), '502');
    type(screen.getByLabelText('Content type'), 'text/plain');
    type(screen.getByLabelText('Body'), 'Back soon ({request_id})');
    type(screen.getByLabelText('Retry-After (seconds)'), '120');
    expect(state.current.maintenance).toEqual({ enabled: true, statusCode: 502, contentType: 'text/plain', body: 'Back soon ({request_id})', retryAfterSeconds: 120 });
    expect(screen.getByLabelText('Body').tagName).toBe('TEXTAREA');
  });
});

describe('retry and timeouts', () => {
  it('edits the retry policy, rejecting non-numeric status codes', () => {
    const { state } = setup();
    openSection('Retry policy');
    const codes = screen.getByLabelText('Retry on status codes');
    type(codes, 'abc');
    fireEvent.keyDown(codes, { key: 'Enter' });
    expect(codes).toHaveClass('pol-invalid');
    expect(state.current.retryPolicy?.retryOnStatusCodes ?? []).toEqual([]);
    type(codes, '502, 503');
    fireEvent.keyDown(codes, { key: 'Enter' });
    expect(codes).not.toHaveClass('pol-invalid');
    type(screen.getByLabelText('Backoff base (ms)'), '100');
    type(screen.getByLabelText('Backoff max (ms)'), '1000');
    type(screen.getByLabelText('Retry budget (%)'), '20');
    type(screen.getByLabelText('Budget minimum retries'), '5');
    type(screen.getByLabelText('Budget window (seconds)'), '30');
    type(screen.getByLabelText('Max Retry-After wait (ms)'), '500');
    fireEvent.click(screen.getByLabelText('Jitter'));
    fireEvent.click(screen.getByLabelText('Respect upstream Retry-After'));
    type(screen.getByLabelText('Wait for an origin (ms)'), '5000');
    type(screen.getByLabelText('Wait poll interval (ms)'), '100');
    expect(state.current.retryPolicy).toEqual({
      retryOnStatusCodes: [502, 503],
      backoffBaseMs: 100,
      backoffMaxMs: 1000,
      jitter: false,
      budgetPercent: 20,
      budgetMinRetries: 5,
      budgetWindowSeconds: 30,
      respectRetryAfter: false,
      maxRetryAfterMs: 500,
      waitForOriginMs: 5000,
      waitForOriginPollMs: 100,
    });
  });

  it('edits the timeouts', () => {
    const { state } = setup();
    openSection('Timeouts');
    type(screen.getByLabelText('Connect timeout (ms)'), '2000');
    type(screen.getByLabelText('Response headers timeout (ms)'), '5000');
    type(screen.getByLabelText('Streaming idle timeout (ms)'), '30000');
    expect(state.current.timeouts).toEqual({ connectTimeoutMs: 2000, responseHeadersTimeoutMs: 5000, idleTimeoutMs: 30000 });
  });
});

describe('compression', () => {
  const encodingRows = () => [...panel().querySelectorAll('.pol-compress__enc')];
  const offered = () => encodingRows().filter((r) => !r.classList.contains('pol-compress__enc--off')).map((r) => r.querySelector('code').textContent);

  it('enables compression and edits level, size, streaming, and content types', () => {
    const { state } = setup();
    openSection('Compression');
    fireEvent.click(screen.getByLabelText('Compress responses'));
    fireEvent.change(screen.getByLabelText('Level'), { target: { value: 'SmallestSize' } });
    type(screen.getByLabelText('Minimum size (bytes)'), '256');
    fireEvent.click(screen.getByLabelText('Compress chunked (streaming) responses'));
    const types = screen.getByLabelText('Content types');
    type(types, 'application/vnd.api+json');
    fireEvent.keyDown(types, { key: 'Enter' });
    const c = state.current.compression;
    expect(c).toMatchObject({ enabled: true, level: 'SmallestSize', minSizeBytes: 256, compressStreaming: false, encodings: ['Brotli', 'Gzip'] });
    expect(c.contentTypes).toContain('application/vnd.api+json');
    expect(c.contentTypes).toContain('text/*');
  });

  it('turns on request decompression and edits its limit', () => {
    const { state } = setup();
    openSection('Compression');
    expect(screen.queryByLabelText('Largest decompressed body (bytes)')).toBeNull();
    fireEvent.click(screen.getByLabelText('Decompress request bodies'));
    type(screen.getByLabelText('Largest decompressed body (bytes)'), '1048576');
    expect(state.current.compression).toMatchObject({ enabled: false, decompressRequests: true, maxDecompressedRequestBytes: 1048576 });
  });

  it('reorders, adds, and removes encodings but keeps at least one', () => {
    const { state } = setup();
    openSection('Compression');
    expect(offered()).toEqual(['br', 'gzip']);
    fireEvent.click(within(encodingRows()[1]).getByRole('button', { name: 'Move up' }));
    expect(state.current.compression.encodings).toEqual(['Gzip', 'Brotli']);
    fireEvent.click(within(panel()).getByLabelText('Deflate'));
    expect(state.current.compression.encodings).toEqual(['Gzip', 'Brotli', 'Deflate']);
    fireEvent.click(within(panel()).getByLabelText('Brotli'));
    fireEvent.click(within(panel()).getByLabelText('Deflate'));
    expect(state.current.compression.encodings).toEqual(['Gzip']);
    expect(within(panel()).getByLabelText('gzip')).toBeDisabled();
  });

  it('previews the negotiated encoding per client and for a typed header', () => {
    setup({ compression: { enabled: true, encodings: ['Gzip', 'Brotli'] } });
    openSection('Compression');
    const row = (name) => screen.getByText(name).closest('tr');
    expect(row('Web browser')).toHaveTextContent('gzip');
    expect(row('No Accept-Encoding')).toHaveTextContent('Uncompressed');
    type(screen.getByLabelText('Try a header'), 'gzip;q=0.5, br');
    expect(screen.getByLabelText('Try a header').closest('tr')).toHaveTextContent(/br$/);
    type(screen.getByLabelText('Try a header'), 'zstd');
    expect(screen.getByLabelText('Try a header').closest('tr')).toHaveTextContent('Uncompressed');
  });

  it('says every client gets uncompressed responses while disabled, and warns about BREACH only when enabled', () => {
    setup();
    openSection('Compression');
    expect(screen.getByText(/Compression is off/)).toBeInTheDocument();
    expect(screen.queryByText(/BREACH/)).toBeNull();
    fireEvent.click(screen.getByLabelText('Compress responses'));
    expect(screen.queryByText(/Compression is off/)).toBeNull();
    expect(screen.getByText(/BREACH/)).toBeInTheDocument();
  });

  it('resets customized content types to the defaults', () => {
    const { state } = setup({ compression: { contentTypes: ['application/json'] } });
    openSection('Compression');
    fireEvent.click(screen.getByRole('button', { name: 'Reset to defaults' }));
    expect(state.current.compression.contentTypes).toContain('image/svg+xml');
    expect(screen.queryByRole('button', { name: 'Reset to defaults' })).toBeNull();
  });
});

describe('pinning rules', () => {
  it('offers bound origins, flags an unbound current origin, and edits a rule', () => {
    const { state } = setup({ pinningRules: [{ name: 'vip', keySource: 'Header', keyName: 'x-tenant', values: ['a'], origin: 'gone', fallback: 'Pool' }] }, { boundOrigins: ['o1', 'o2'] });
    openSection('Pinning rules');
    const rule = screen.getByTestId('pinning-row-0');
    const originSelect = within(rule).getByLabelText('Origin');
    expect(within(originSelect).getAllByRole('option').map((o) => o.textContent)).toEqual(['Select an origin…', 'o1', 'o2', 'gone (not bound)']);
    fireEvent.change(originSelect, { target: { value: 'o2' } });
    fireEvent.change(within(rule).getByLabelText('When the origin is unavailable'), { target: { value: 'Reject' } });
    const values = within(rule).getByLabelText('Values');
    type(values, 'tenant b');
    fireEvent.keyDown(values, { key: 'Enter' });
    fireEvent.click(within(rule).getByLabelText('Enabled'));
    expect(state.current.pinningRules[0]).toEqual({
      name: 'vip',
      enabled: false,
      keySource: 'Header',
      keyName: 'x-tenant',
      values: ['a', 'tenant b'],
      origin: 'o2',
      fallback: 'Reject',
    });
    const keySources = within(within(rule).getByLabelText('Key source')).getAllByRole('option').map((o) => o.value);
    expect(keySources).not.toContain('Global');
  });

  it('adds, reorders, and removes rules; falls back to a text origin when bindings are unknown', () => {
    const { state } = setup({}, { boundOrigins: null });
    openSection('Pinning rules');
    fireEvent.click(screen.getByRole('button', { name: /Add rule/ }));
    fireEvent.click(screen.getByRole('button', { name: /Add rule/ }));
    type(within(screen.getByTestId('pinning-row-0')).getByLabelText('Origin'), 'first');
    type(within(screen.getByTestId('pinning-row-1')).getByLabelText('Origin'), 'second');
    fireEvent.click(within(screen.getByTestId('pinning-row-1')).getByRole('button', { name: 'Move up' }));
    expect(state.current.pinningRules.map((r) => r.origin)).toEqual(['second', 'first']);
    fireEvent.click(within(screen.getByTestId('pinning-row-0')).getByRole('button', { name: 'Remove' }));
    expect(state.current.pinningRules.map((r) => r.origin)).toEqual(['first']);
  });

  it('hints when no origins are bound', () => {
    setup({}, { boundOrigins: [] });
    openSection('Pinning rules');
    expect(screen.getByText(/Attach origins on the Origins tab/)).toBeInTheDocument();
  });
});

describe('read-only and round trip', () => {
  it('disables every input and hides add/remove controls when read-only', () => {
    setup({ hosts: ['a.example.com'], headerRules: [{ name: 'x', value: '1' }], pinningRules: [{ origin: 'o', values: ['v'] }] }, { readOnly: true });
    for (const key of ENDPOINT_POLICY_SECTIONS) {
      openSection(SECTION_LABELS[key]);
      const p = panel();
      p.querySelectorAll('input, select, textarea').forEach((el) => {
        if (el.type !== 'radio') expect(el).toBeDisabled();
      });
      expect(within(p).queryByRole('button', { name: /^(Add|Remove)/ })).toBeNull();
    }
  });

  it('preserves unknown fields through edits', () => {
    const initial = {
      guid: 'g',
      identifier: 'ep',
      futureField: { a: 1 },
      rateLimit: { enabled: false, futureLimitField: 'x' },
      routes: [{ id: 1 }],
    };
    const { state } = setup(initial);
    openSection('Rate limit');
    fireEvent.click(screen.getByLabelText('Enforce rate limit'));
    const payload = buildEndpointPayload(state.current);
    expect(payload.futureField).toEqual({ a: 1 });
    expect(payload.rateLimit).toMatchObject({ enabled: true, futureLimitField: 'x' });
    expect(payload.guid).toBe('g');
    expect(payload.routes).toBeUndefined();
  });
});

describe('EndpointPolicyEditor tooltips', () => {
  // Every interactive control and label in every section must carry a non-empty, explanatory title.
  const untitled = (root) =>
    [...root.querySelectorAll('input, select, textarea, button, label.form-label, legend')].filter(
      (el) => !tipOf(el)
    );

  it('titles every navigation tab with an explanation, not the label', () => {
    setup();
    for (const [key, label] of Object.entries(SECTION_LABELS)) {
      const tab = screen.getByRole('tab', { name: new RegExp(`^${label}`) });
      expect(tab.getAttribute('title'), key).toBeTruthy();
      expect(tab.getAttribute('title')).not.toBe(label);
    }
  });

  it('titles every control in every section, including added rows', () => {
    setup({ identifier: 'ep' }, { boundOrigins: ['o1'] });
    const addButtons = {
      match: /Add condition/,
      headers: /Add rule/,
      auth: /Add key/,
      pinning: /Add rule/,
    };
    for (const key of ENDPOINT_POLICY_SECTIONS) {
      openSection(SECTION_LABELS[key]);
      if (key === 'cors' || key === 'history') fireEvent.click(within(panel()).getByLabelText('Custom for this endpoint'));
      if (addButtons[key]) fireEvent.click(within(panel()).getByRole('button', { name: addButtons[key] }));
      const missing = untitled(panel()).map((el) => `${el.tagName} ${el.textContent || el.getAttribute('aria-label') || ''}`);
      expect([key, missing]).toEqual([key, []]);
    }
  });

  it('explains rate limit defaults and units in the tooltip', () => {
    setup({ identifier: 'ep' }, { initialSection: 'rateLimit' });
    expect(within(panel()).getByLabelText('Requests per window').getAttribute('title')).toMatch(/Default 100/);
    expect(within(panel()).getByLabelText('Window (seconds)').getAttribute('title')).toMatch(/seconds/);
  });
});

describe('history', () => {
  it('inherits by default, then sets enabled, sample rate, and errors for this endpoint', () => {
    const { state } = setup();
    openSection('History');
    expect(buildEndpointPayload(state.current).history).toBeNull();
    fireEvent.click(within(panel()).getByLabelText('Custom for this endpoint'));
    type(within(panel()).getByLabelText('Sample rate'), '0.25');
    fireEvent.click(within(panel()).getByLabelText('Always record errors'));
    expect(buildEndpointPayload(state.current).history).toEqual({ enabled: true, sampleRate: 0.25, alwaysRecordErrors: false });
    expect(screen.getByRole('tab', { name: /^History/ })).toHaveTextContent('Enabled');
    fireEvent.click(within(panel()).getByLabelText('Inherit default'));
    expect(buildEndpointPayload(state.current).history).toBeNull();
  });

  it('adds endpoint redaction rules and can replace the global ones (7.4.0)', () => {
    const { state } = setup();
    openSection('History');
    fireEvent.click(within(panel()).getByLabelText('Custom for this endpoint'));
    expect(within(panel()).getByTestId('history-redaction')).toBeInTheDocument();
    fireEvent.click(within(panel()).getByRole('button', { name: /Add redaction rule/ }));
    const row = within(panel()).getByTestId('history-redaction-rule-0');
    fireEvent.change(within(row).getByLabelText('Target'), { target: { value: 'ClientIp' } });
    fireEvent.change(within(row).getByLabelText('Action'), { target: { value: 'Mask' } });
    fireEvent.click(within(panel()).getByLabelText('Replace global rules'));
    const history = buildEndpointPayload(state.current).history;
    expect(history.redaction.replaceGlobalRules).toBe(true);
    expect(history.redaction.rules).toEqual([
      { target: 'ClientIp', name: null, namePattern: null, action: 'Mask', pattern: null, replacement: null, iPv4PrefixLength: 24, iPv6PrefixLength: 64 },
    ]);
  });

  it('rejects a sample rate outside 0 to 1', () => {
    const t = (key, opts) => `${key}${opts ? JSON.stringify(opts) : ''}`;
    expect(validateEndpointPolicies({ history: { enabled: true, sampleRate: 1.5, alwaysRecordErrors: true } }, t).some((e) => e.startsWith('policies.v.sampleRate'))).toBe(true);
    expect(validateEndpointPolicies({ history: { enabled: true, sampleRate: 0.5, alwaysRecordErrors: true } }, t).some((e) => e.startsWith('policies.v.sampleRate'))).toBe(false);
  });
});

describe('cache', () => {
  it('enables caching and edits lifetime, size, retention, stale serving, vary headers, and coalescing', () => {
    const { state } = setup();
    openSection('Response cache');
    fireEvent.click(screen.getByLabelText('Enable response caching'));
    type(screen.getByLabelText('Default lifetime (seconds)'), '30');
    type(screen.getByLabelText('Largest stored body (bytes)'), '2048');
    type(screen.getByLabelText('Keep stale entries (seconds)'), '60');
    type(screen.getByLabelText('Serve stale while refreshing (seconds)'), '30');
    type(screen.getByLabelText('Serve stale on origin errors (seconds)'), '600');
    const vary = screen.getByLabelText('Extra vary headers');
    type(vary, 'X-Tenant');
    fireEvent.keyDown(vary, { key: 'Enter' });
    fireEvent.click(screen.getByLabelText('Coalesce concurrent misses'));
    expect(state.current.cache).toEqual({
      enabled: true,
      defaultTtlSeconds: 30,
      maxEntryBytes: 2048,
      staleRetentionSeconds: 60,
      varyHeaders: ['X-Tenant'],
      coalesceMisses: false,
      cacheAuthenticated: false,
      staleWhileRevalidateSeconds: 30,
      staleIfErrorSeconds: 600,
    });
    expect(screen.getByRole('tab', { name: /^Response cache/ })).toHaveTextContent('Enabled');
  });

  it('warns when authenticated requests are cached', () => {
    const { state } = setup();
    openSection('Response cache');
    expect(within(panel()).queryByRole('note')).toBeNull();
    fireEvent.click(screen.getByLabelText('Cache authenticated requests'));
    expect(state.current.cache.cacheAuthenticated).toBe(true);
    expect(within(panel()).getByRole('note')).toHaveTextContent(/wrongly marks public/);
  });

  it('is read-only for read-only users', () => {
    setup({ cache: { enabled: true } }, { readOnly: true });
    openSection('Response cache');
    expect(screen.getByLabelText('Enable response caching')).toBeDisabled();
    expect(screen.getByLabelText('Default lifetime (seconds)')).toBeDisabled();
  });
});

describe('Hooks (read-only, set by the embedding application)', () => {
  const hooks = {
    decisionHandler: 'tenant-auth',
    decisionTimeoutMs: 2500,
    decisionBodyLimitBytes: 65536,
    decisionBodyRoutes: { POST: ['/rpc', '/v1/{*rest}'] },
    webSocketInterceptor: null,
    webSocketMaxMessageBytes: 1048576,
    futureHookField: 'kept',
  };

  it('shows the compact No hooks state with the hint when the policy is missing or at its defaults', () => {
    for (const initial of [
      { identifier: 'ep' },
      { identifier: 'ep', hooks: null },
      {
        identifier: 'ep',
        hooks: { decisionHandler: null, decisionTimeoutMs: null, decisionBodyLimitBytes: 0, decisionBodyRoutes: {}, webSocketInterceptor: null, webSocketMaxMessageBytes: 1048576 },
      },
    ]) {
      const { unmount } = setup(initial, { initialSection: 'hooks' });
      expect(within(panel()).getByTestId('hooks-none')).toHaveTextContent('No hooks');
      expect(panel()).toHaveTextContent("Set by the application that embeds Switchboard; hooks run only in that application's process.");
      expect(within(panel()).getByText('Read-only')).toBeInTheDocument();
      expect(screen.getByRole('tab', { name: /^Hooks/ })).not.toHaveTextContent('Enabled');
      unmount();
    }
  });

  it('lists the configured hooks without any input that could change them', () => {
    setup({ identifier: 'ep', hooks }, { initialSection: 'hooks' });
    const list = within(panel()).getByTestId('hooks-list');
    expect(list).toHaveTextContent('tenant-auth');
    expect(list).toHaveTextContent('/v1/{*rest}');
    expect(list).toHaveTextContent('POST');
    expect(within(list).getByText('Decision handler')).toHaveAttribute('title', expect.stringMatching(/503/));
    expect(within(list).getByText('WebSocket interceptor').closest('.pol-hooks__row')).toHaveTextContent('Not set');
    expect(within(list).getByText('Decision timeout').closest('.pol-hooks__row')).toHaveTextContent(/2\.5/);
    // The handler keys and limits have no inputs; the only control is the response mode rules editor (7.2.0).
    expect(list.querySelectorAll('input, select, textarea, button')).toHaveLength(0);
    const rules = within(panel()).getByTestId('response-mode-rules');
    expect(rules.querySelectorAll('input, select, textarea')).toHaveLength(0);
    expect(panel().querySelectorAll('input, select, textarea, button')).toHaveLength(rules.querySelectorAll('button').length);
    expect(within(rules).getAllByRole('button')).toHaveLength(1);
    expect(screen.getByRole('tab', { name: /^Hooks/ })).toHaveTextContent('Enabled');
  });

  it('shows whether bodies without a length are read for the hook and keeps the flag on save (7.2.0)', () => {
    const { unmount } = setup({ identifier: 'ep', hooks }, { initialSection: 'hooks' });
    const row = within(within(panel()).getByTestId('hooks-list')).getByText('Bodies without a length').closest('.pol-hooks__row');
    expect(row).toHaveTextContent('Streamed');
    unmount();
    const withFlag = { ...hooks, decisionBodyLimitBytes: 104857600, decisionBodyBufferUnknownLength: true };
    const { state } = setup({ identifier: 'ep', hooks: structuredClone(withFlag) }, { initialSection: 'hooks' });
    const on = within(within(panel()).getByTestId('hooks-list')).getByText('Bodies without a length').closest('.pol-hooks__row');
    expect(on).toHaveTextContent('Read for the hook');
    expect(within(panel()).getByTestId('hooks-list')).toHaveTextContent(/100/);
    expect(buildEndpointPayload(state.current).hooks).toEqual(withFlag);
  });

  it('counts the unknown-length flag alone as a configured hook', () => {
    setup({ identifier: 'ep', hooks: { decisionBodyBufferUnknownLength: true } }, { initialSection: 'hooks' });
    expect(within(panel()).queryByTestId('hooks-none')).toBeNull();
  });

  it('sends the loaded Hooks object back unchanged after other edits', () => {
    const { state } = setup({ identifier: 'ep', hooks: structuredClone(hooks) });
    openSection('Hooks');
    openSection('Maintenance');
    fireEvent.click(screen.getByLabelText('Maintenance mode'));
    const payload = buildEndpointPayload(state.current);
    expect(payload.maintenance.enabled).toBe(true);
    expect(payload.hooks).toEqual(hooks);
  });

  it('does not invent a Hooks object for a record that has none', () => {
    const { state } = setup({ identifier: 'ep' }, { initialSection: 'hooks' });
    openSection('Rate limit');
    fireEvent.click(screen.getByLabelText('Enforce rate limit'));
    expect(buildEndpointPayload(state.current).hooks).toBeUndefined();
  });

  it('adds, edits, reorders, and removes response mode rules, keeping the other hook members as loaded', () => {
    const { state } = setup({ identifier: 'ep', hooks: structuredClone(hooks) }, { initialSection: 'hooks' });
    const rules = () => within(panel()).getByTestId('response-mode-rules');
    expect(rules()).toHaveTextContent('Response mode rules');
    expect(rules()).toHaveTextContent('text/event-stream to EventStream, application/x-ndjson to Stream, everything else to Buffered');
    fireEvent.click(within(rules()).getByRole('button', { name: 'Add rule' }));
    expect(state.current.hooks.responseModeRules).toEqual([{ contentType: '*/*', mode: 'Buffered' }]);
    const row0 = () => within(screen.getByTestId('response-mode-rule-0'));
    type(row0().getByLabelText('Content type'), 'text/event-stream');
    const mode = row0().getByLabelText('Mode');
    expect([...mode.querySelectorAll('option')].map((o) => o.value)).toEqual(['HeadersOnly', 'Buffered', 'EventStream', 'Stream']);
    expect(mode.querySelector('option[value="Stream"]')).toHaveAttribute('title', expect.stringMatching(/chunk transform/));
    fireEvent.change(mode, { target: { value: 'EventStream' } });
    fireEvent.click(within(rules()).getByRole('button', { name: 'Add rule' }));
    expect(state.current.hooks.responseModeRules).toEqual([
      { contentType: 'text/event-stream', mode: 'EventStream' },
      { contentType: '*/*', mode: 'Buffered' },
    ]);
    fireEvent.click(within(screen.getByTestId('response-mode-rule-1')).getByRole('button', { name: 'Move up' }));
    expect(state.current.hooks.responseModeRules.map((r) => r.mode)).toEqual(['Buffered', 'EventStream']);
    fireEvent.click(within(screen.getByTestId('response-mode-rule-0')).getByRole('button', { name: /Remove/ }));
    const payload = buildEndpointPayload(state.current);
    expect(payload.hooks).toEqual({ ...hooks, responseModeRules: [{ contentType: 'text/event-stream', mode: 'EventStream' }] });
  });

  it('shows response mode rules read-only for a viewer and an unknown mode as it was loaded', () => {
    setup(
      { identifier: 'ep', hooks: { responseModeRules: [{ contentType: 'application/json', mode: 'Buffered' }, { contentType: '*/*', mode: 'Future' }] } },
      { initialSection: 'hooks', readOnly: true }
    );
    const rules = within(panel()).getByTestId('response-mode-rules');
    expect(within(rules).queryByRole('button')).toBeNull();
    expect(within(screen.getByTestId('response-mode-rule-0')).getByLabelText('Content type')).toHaveValue('application/json');
    const unknown = within(screen.getByTestId('response-mode-rule-1')).getByLabelText('Mode');
    expect(unknown).toHaveValue('Future');
    expect(unknown).toBeDisabled();
    expect(screen.getByRole('tab', { name: /^Hooks/ })).toBeInTheDocument();
  });

  it('stops adding at 32 rules', () => {
    const many = Array.from({ length: 32 }, (_, i) => ({ contentType: `application/x-t${i}`, mode: 'Stream' }));
    setup({ identifier: 'ep', hooks: { responseModeRules: many } }, { initialSection: 'hooks' });
    const rules = within(panel()).getByTestId('response-mode-rules');
    expect(within(rules).getByRole('button', { name: 'Add rule' })).toBeDisabled();
    expect(rules).toHaveTextContent('The maximum of 32 rules is reached.');
  });

  it('validates response mode rules as the server does (InvalidResponseModeRule)', () => {
    const t = (key, vars) => `${key}${vars ? JSON.stringify(vars) : ''}`;
    const errs = (rules) => validateEndpointPolicies({ identifier: 'ep', hooks: { responseModeRules: rules } }, t);
    expect(errs([{ contentType: 'text/*', mode: 'EventStream' }, { contentType: '*/*', mode: 'HeadersOnly' }, { contentType: 'Application/X-NDJSON', mode: 'Stream' }])).toEqual([]);
    for (const bad of ['text/event-stream; charset=utf-8', '*/json', 'json', '', 'a/b/c', 'te xt/plain', 'text/pl*n']) {
      expect(errs([{ contentType: bad, mode: 'Buffered' }])).toEqual([`policies.v.responseModeRuleType{"n":1,"value":"${bad}"}`]);
    }
    for (const bad of ['None', 'ByContentType', 'stream', undefined]) {
      expect(errs([{ contentType: '*/*', mode: bad }])).toEqual(['policies.v.responseModeRuleMode{"n":1}']);
    }
    expect(errs([null])).toEqual(['policies.v.responseModeRuleType{"n":1,"value":""}', 'policies.v.responseModeRuleMode{"n":1}']);
    const many = Array.from({ length: 33 }, () => ({ contentType: '*/*', mode: 'Buffered' }));
    expect(errs(many)).toEqual(['policies.v.responseModeRulesTooMany{"max":32}']);
  });

  it('counts response mode rules as configured hooks without adding a badge', () => {
    const endpoint = { identifier: 'ep', hooks: { responseModeRules: [{ contentType: '*/*', mode: 'Buffered' }] } };
    expect(activePolicyBadges(endpoint).map((b) => b.key)).not.toContain('hooks');
    setup(endpoint, { initialSection: 'hooks' });
    expect(within(panel()).queryByTestId('hooks-none')).toBeNull();
    expect(within(panel()).getByTestId('hooks-list')).toBeInTheDocument();
  });

  it('adds a Hooks badge only when a decision handler or WebSocket interceptor is named', () => {
    const keys = (endpoint) => activePolicyBadges(endpoint).map((b) => b.key);
    expect(keys({ identifier: 'ep' })).not.toContain('hooks');
    expect(keys({ identifier: 'ep', hooks: { decisionTimeoutMs: 1000, decisionBodyLimitBytes: 1024 } })).not.toContain('hooks');
    expect(keys({ identifier: 'ep', hooks: { decisionHandler: 'a' } })).toContain('hooks');
    expect(keys({ identifier: 'ep', hooks: { webSocketInterceptor: 'ws' } })).toContain('hooks');
    expect(sectionSummary({ identifier: 'ep', hooks: { decisionHandler: 'a' } }).hooks).toBe(true);
  });
});
