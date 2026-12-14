import { describe, it, expect, vi } from 'vitest';
import { useState } from 'react';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import {
  StringListEditor,
  KeyValueEditor,
  NumberField,
  SecretField,
  CheckboxField,
  SelectField,
  TextField,
  ValidationList,
  RowActions,
  moveItem,
} from './PolicyControls';
import OriginPolicyEditor from './OriginPolicyEditor';
import PolicyBadges from './PolicyBadges';
import ApiKeyEndpointsPicker from './ApiKeyEndpointsPicker';
import { ForwardingSettingsEditor, GlobalCorsEditor, ErrorResponsesEditor, AffinitySecretEditor, HistoryRedactionEditor } from './GlobalPolicySettings';
import RedactionRulesEditor from './RedactionRulesEditor';
import { SECRET_MASK, buildOriginPayload } from '../../utils/policies';
import { pagedFrom } from '../../test/enumeration';
import { tipOf } from '../../test/tooltip';

// Endpoint lookup backed by an in-memory list, with the same shape as utils/lookups endpointLookup().
function fakeEndpointLookup(endpoints) {
  return {
    fetchPage: vi.fn(pagedFrom(endpoints)),
    resolve: vi.fn(async (id) => endpoints.find((e) => e.identifier === id) || null),
    getValue: (e) => e.identifier,
    getLabel: (e) => (e.name ? `${e.name} (${e.identifier})` : e.identifier),
  };
}

const type = (el, value) => fireEvent.change(el, { target: { value } });

// Generic controlled wrapper: renders `render(value, setValue)` and reports state.
function Controlled({ initial, children, onState }) {
  const [value, setValue] = useState(initial);
  onState(value);
  return children(value, setValue);
}

function controlled(initial, renderFn) {
  const state = { current: undefined };
  const utils = render(
    <Controlled initial={initial} onState={(v) => (state.current = v)}>
      {renderFn}
    </Controlled>
  );
  return { ...utils, state };
}

describe('StringListEditor', () => {
  it('shows an empty marker, adds, splits, dedupes, and removes', () => {
    const { state } = controlled([], (v, set) => <StringListEditor label="Items" values={v} onChange={set} />);
    expect(screen.getByText('No entries.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Add/ })).toBeDisabled();
    type(screen.getByLabelText('Items'), 'a, b c,d');
    fireEvent.click(screen.getByRole('button', { name: /Add/ }));
    expect(state.current).toEqual(['a', 'b', 'c', 'd']);
    expect(screen.getByLabelText('Items')).toHaveValue('');
    type(screen.getByLabelText('Items'), 'a');
    fireEvent.keyDown(screen.getByLabelText('Items'), { key: 'Enter' });
    expect(state.current).toEqual(['a', 'b', 'c', 'd']);
    fireEvent.click(screen.getByRole('button', { name: 'Remove b' }));
    expect(state.current).toEqual(['a', 'c', 'd']);
  });

  it('keeps entries verbatim when split is off and ignores whitespace-only input', () => {
    const { state } = controlled([], (v, set) => <StringListEditor label="Values" values={v} onChange={set} split={false} />);
    type(screen.getByLabelText('Values'), '   ');
    fireEvent.keyDown(screen.getByLabelText('Values'), { key: 'Enter' });
    expect(state.current).toEqual([]);
    type(screen.getByLabelText('Values'), 'tenant a, b');
    fireEvent.keyDown(screen.getByLabelText('Values'), { key: 'Enter' });
    expect(state.current).toEqual(['tenant a, b']);
  });

  it('parses integers in numeric mode and flags invalid input', () => {
    const { state } = controlled([500], (v, set) => <StringListEditor label="Codes" values={v} onChange={set} numeric />);
    type(screen.getByLabelText('Codes'), '502 5x3');
    fireEvent.keyDown(screen.getByLabelText('Codes'), { key: 'Enter' });
    expect(state.current).toEqual([500]);
    expect(screen.getByLabelText('Codes')).toHaveClass('pol-invalid');
    type(screen.getByLabelText('Codes'), '502 503 500');
    fireEvent.keyDown(screen.getByLabelText('Codes'), { key: 'Enter' });
    expect(state.current).toEqual([500, 502, 503]);
  });

  it('renders a datalist of suggestions', () => {
    const { container } = render(<StringListEditor label="Algs" values={[]} onChange={() => {}} suggestions={['RS256', 'ES256']} />);
    const list = container.querySelector('datalist');
    expect([...list.querySelectorAll('option')].map((o) => o.value)).toEqual(['RS256', 'ES256']);
    expect(screen.getByLabelText('Algs')).toHaveAttribute('list', list.id);
  });

  it('hides editing controls when read-only', () => {
    render(<StringListEditor label="Items" values={['a']} onChange={() => {}} readOnly />);
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.getByText('a')).toBeInTheDocument();
  });
});

describe('KeyValueEditor', () => {
  it('adds entries, edits values in place, keeps keys case-sensitive, and removes', () => {
    const { state } = controlled({ Role: 'admin' }, (v, set) => <KeyValueEditor label="Claims" value={v} onChange={set} keyLabel="Claim" valueLabel="Value" />);
    type(screen.getByLabelText('Value Role'), 'owner');
    type(screen.getByLabelText('Claim'), ' role ');
    type(screen.getByLabelText('Value'), 'user');
    fireEvent.click(screen.getByRole('button', { name: /Add/ }));
    expect(state.current).toEqual({ Role: 'owner', role: 'user' });
    fireEvent.click(screen.getByRole('button', { name: 'Remove Role' }));
    expect(state.current).toEqual({ role: 'user' });
  });

  it('requires a key and shows the empty marker', () => {
    controlled({}, (v, set) => <KeyValueEditor label="Headers" value={v} onChange={set} keyLabel="Header" valueLabel="Value" />);
    expect(screen.getByText('No entries.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Add/ })).toBeDisabled();
  });

  it('is read-only on request', () => {
    render(<KeyValueEditor label="Headers" value={{ a: '1' }} onChange={() => {}} keyLabel="Header" valueLabel="Value" readOnly />);
    expect(screen.getByLabelText('Value a')).toBeDisabled();
    expect(screen.queryByRole('button')).toBeNull();
  });
});

describe('scalar fields', () => {
  it('NumberField reports numbers, keeps blank, and shows the range', () => {
    const onChange = vi.fn();
    render(<NumberField label="Port" value={5} onChange={onChange} range={[0, 65535]} hint="Zero uses the default." />);
    const input = screen.getByLabelText('Port');
    expect(input).toHaveAttribute('min', '0');
    expect(input).toHaveAttribute('max', '65535');
    type(input, '80');
    type(input, '');
    expect(onChange.mock.calls).toEqual([[80], ['']]);
    expect(screen.getByText('Zero uses the default. Range 0 to 65535.')).toBeInTheDocument();
  });

  it('SecretField toggles visibility', () => {
    render(<SecretField label="Secret" value="s3cret" onChange={() => {}} />);
    expect(screen.getByLabelText('Secret')).toHaveAttribute('type', 'password');
    fireEvent.click(screen.getByRole('button', { name: 'Show' }));
    expect(screen.getByLabelText('Secret')).toHaveAttribute('type', 'text');
    fireEvent.click(screen.getByRole('button', { name: 'Hide' }));
    expect(screen.getByLabelText('Secret')).toHaveAttribute('type', 'password');
  });

  it('CheckboxField, SelectField, and TextField are controlled', () => {
    const onCheck = vi.fn();
    const onSelect = vi.fn();
    const onText = vi.fn();
    render(
      <>
        <CheckboxField label="On" checked={false} onChange={onCheck} />
        <SelectField label="Pick" value="a" onChange={onSelect} options={[{ value: 'a', label: 'A' }, { value: 'b', label: 'B' }]} />
        <TextField label="Text" value={null} onChange={onText} multiline />
      </>
    );
    fireEvent.click(screen.getByLabelText('On'));
    fireEvent.change(screen.getByLabelText('Pick'), { target: { value: 'b' } });
    type(screen.getByLabelText('Text'), 'hello');
    expect(onCheck).toHaveBeenCalledWith(true);
    expect(onSelect).toHaveBeenCalledWith('b');
    expect(onText).toHaveBeenCalledWith('hello');
    expect(screen.getByLabelText('Text')).toHaveValue('');
  });
});

describe('ValidationList / RowActions / moveItem', () => {
  it('renders nothing without errors and a list with them', () => {
    const { container, rerender } = render(<ValidationList title="Fix" errors={[]} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<ValidationList title="Fix" errors={['one', 'two']} />);
    expect(screen.getByRole('alert')).toHaveTextContent('Fix');
    expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual(['one', 'two']);
  });

  it('RowActions calls back and hides when read-only', () => {
    const onMove = vi.fn();
    const onRemove = vi.fn();
    const { rerender } = render(<RowActions index={1} count={3} onMove={onMove} onRemove={onRemove} />);
    fireEvent.click(screen.getByRole('button', { name: 'Move up' }));
    fireEvent.click(screen.getByRole('button', { name: 'Move down' }));
    fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
    expect(onMove.mock.calls).toEqual([
      [1, 0],
      [1, 2],
    ]);
    expect(onRemove).toHaveBeenCalledWith(1);
    rerender(<RowActions index={1} count={3} onMove={onMove} onRemove={onRemove} readOnly />);
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('moveItem moves within bounds only', () => {
    expect(moveItem(['a', 'b', 'c'], 2, 0)).toEqual(['c', 'a', 'b']);
    const list = ['a'];
    expect(moveItem(list, 0, 1)).toBe(list);
  });
});

describe('OriginPolicyEditor', () => {
  it('edits health check rules and connection settings, preserving other fields', () => {
    const { state } = controlled({ identifier: 'o', hostname: 'h', futureField: 7 }, (v, set) => <OriginPolicyEditor form={v} setForm={set} />);
    fireEvent.click(screen.getByRole('button', { name: 'Health check rules' }));
    type(screen.getByLabelText('Expected status codes'), '200-299,301');
    type(screen.getByLabelText('Body contains'), 'ok');
    type(screen.getByLabelText('Host header'), 'internal.example.com');
    type(screen.getByLabelText('Probe port'), '8081');
    type(screen.getByLabelText('Probe timeout (ms)'), '2500');
    const headers = screen.getByRole('group', { name: 'Probe headers' });
    type(within(headers).getByLabelText('Header'), 'X-Probe');
    type(within(headers).getByLabelText('Value'), 'yes');
    fireEvent.click(within(headers).getByRole('button', { name: /Add/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
    type(screen.getByLabelText('DNS refresh (seconds)'), '60');
    type(screen.getByLabelText('Idle connection (seconds)'), '30');
    type(screen.getByLabelText('Max connections'), '');
    expect(state.current.futureField).toBe(7);
    expect(state.current.healthCheckRules).toEqual({
      expectedStatusCodes: '200-299,301',
      bodyContains: 'ok',
      headers: { 'X-Probe': 'yes' },
      hostHeader: 'internal.example.com',
      port: 8081,
      timeoutMs: 2500,
    });
    expect(buildOriginPayload(state.current).connection).toEqual({
      dnsRefreshSeconds: 60,
      idleConnectionSeconds: 30,
      maxConnections: 0,
      protocol: 'Http11',
      protocolFallback: true,
      tls: { validateCertificate: true, trustedCaCertificateFile: null, serverName: null, clientCertificateFile: null, clientKeyFile: null },
    });
  });

  it('explains DNS refresh as the re-resolve interval when Expand DNS addresses is on (UT-08)', () => {
    controlled({ identifier: 'o', hostname: 'h', ssl: false }, (v, set) => <OriginPolicyEditor form={v} setForm={set} />);
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
    expect(screen.getByText(/^Maximum pooled connection lifetime\. 0 keeps connections until idle\./)).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Expand DNS addresses'));
    expect(screen.queryByText(/^Maximum pooled connection lifetime/)).toBeNull();
    expect(screen.getByText(/^How often the host name is resolved again; 0 resolves it once\. 5 to 10 suits Docker Compose\./)).toBeInTheDocument();
    expect(tipOf(screen.getByLabelText('DNS refresh (seconds)'))).toMatch(/^With Expand DNS addresses on, seconds between lookups/);
  });

  it('turns on DNS SRV discovery, edits it, and turns it off again (7.4.0)', () => {
    const { state } = controlled({ identifier: 'o', hostname: 'api.example.com', ssl: false }, (v, set) => <OriginPolicyEditor form={v} setForm={set} />);
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
    expect(screen.queryByLabelText('SRV name')).toBeNull();
    expect(buildOriginPayload(state.current).connection.srv).toBeUndefined();
    fireEvent.click(screen.getByLabelText('Discover instances from DNS SRV'));
    type(screen.getByLabelText('SRV name'), '_http._tcp.api.example.com.');
    type(screen.getByLabelText('DNS resolvers'), '10.0.0.53:5353');
    fireEvent.keyDown(screen.getByLabelText('DNS resolvers'), { key: 'Enter' });
    type(screen.getByLabelText('Minimum refresh (seconds)'), '10');
    type(screen.getByLabelText('Maximum refresh (seconds)'), '');
    expect(buildOriginPayload(state.current).connection.srv).toEqual({
      name: '_http._tcp.api.example.com',
      resolvers: ['10.0.0.53:5353'],
      minRefreshSeconds: 10,
      maxRefreshSeconds: 300,
      timeoutMs: 2000,
    });
    fireEvent.click(screen.getByLabelText('Expand DNS addresses'));
    expect(screen.getByText('SRV discovery and Expand DNS addresses cannot both be on.')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Expand DNS addresses'));
    fireEvent.click(screen.getByLabelText('Discover instances from DNS SRV'));
    expect(screen.queryByLabelText('SRV name')).toBeNull();
    expect(buildOriginPayload(state.current).connection.srv).toBeUndefined();
  });

  it('edits origin TLS settings and notes they apply to https origins only', () => {
    const { state } = controlled({ identifier: 'o', hostname: 'h', ssl: false }, (v, set) => <OriginPolicyEditor form={v} setForm={set} />);
    fireEvent.click(screen.getByRole('button', { name: 'Origin TLS' }));
    expect(screen.getByText('These settings apply only when the origin uses https.')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText("Validate the origin's certificate"));
    type(screen.getByLabelText('Trusted CA file'), '/certs/ca.pem');
    type(screen.getByLabelText('Server name'), 'api.internal');
    type(screen.getByLabelText('Client certificate file'), '/certs/gw.pem');
    type(screen.getByLabelText('Client key file'), '/certs/gw.key');
    expect(buildOriginPayload(state.current).connection.tls).toEqual({
      validateCertificate: false,
      trustedCaCertificateFile: '/certs/ca.pem',
      serverName: 'api.internal',
      clientCertificateFile: '/certs/gw.pem',
      clientKeyFile: '/certs/gw.key',
    });
  });

  it('picks the origin protocol; fallback applies only to HTTP/2 and HTTP/3', () => {
    const { state } = controlled({ identifier: 'o', ssl: false }, (v, set) => <OriginPolicyEditor form={v} setForm={set} />);
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
    const fallback = screen.getByLabelText('Fall back to a lower version');
    expect(fallback).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Protocol'), { target: { value: 'Http2' } });
    expect(state.current.connection.protocol).toBe('Http2');
    expect(screen.getByLabelText('Fall back to a lower version')).not.toBeDisabled();
    fireEvent.click(screen.getByLabelText('Fall back to a lower version'));
    expect(state.current.connection.protocolFallback).toBe(false);
    fireEvent.change(screen.getByLabelText('Protocol'), { target: { value: 'Http3' } });
    expect(screen.getByText('HTTP/3 requires an https origin (enable SSL).')).toBeInTheDocument();
  });

  it('disables inputs when read-only', () => {
    render(<OriginPolicyEditor form={{}} setForm={() => {}} readOnly />);
    fireEvent.click(screen.getByRole('button', { name: 'Health check rules' }));
    expect(screen.getByLabelText('Expected status codes')).toBeDisabled();
    expect(screen.getByLabelText('Probe timeout (ms)')).toHaveValue(1000);
  });
});

describe('PolicyBadges', () => {
  it('renders one badge per active policy with a tone', () => {
    const { container } = render(
      <PolicyBadges endpoint={{ authentication: { jwt: { enabled: true } }, rateLimit: { enabled: true }, maintenance: { enabled: true } }} />
    );
    expect([...container.querySelectorAll('[data-policy]')].map((b) => b.dataset.policy)).toEqual(['jwt', 'rateLimit', 'maintenance']);
    expect(screen.getByText('JWT')).toBeInTheDocument();
    expect(screen.getByText('Maintenance')).toHaveClass('sb-badge--warning');
  });

  it('renders Basic and forward authentication badges', () => {
    const { container } = render(<PolicyBadges endpoint={{ authentication: { basic: { enabled: true }, forwardAuth: { enabled: true } } }} />);
    expect([...container.querySelectorAll('[data-policy]')].map((b) => b.dataset.policy)).toEqual(['basicAuth', 'forwardAuth']);
    expect(screen.getByText('Basic auth')).toHaveClass('sb-badge--success');
    expect(screen.getByText('Forward auth')).toHaveClass('sb-badge--success');
  });

  it('renders the empty label or nothing', () => {
    const { container, rerender } = render(<PolicyBadges endpoint={{}} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<PolicyBadges endpoint={{}} emptyLabel="—" />);
    expect(screen.getByText('—')).toBeInTheDocument();
  });
});

describe('ApiKeyEndpointsPicker', () => {
  const endpoints = [{ identifier: 'a', name: 'Alpha' }, { identifier: 'b' }];

  const addEndpoint = async (text, option) => {
    const box = screen.getByRole('combobox', { name: 'Add an endpoint…' });
    fireEvent.focus(box);
    type(box, text);
    fireEvent.click(await screen.findByRole('option', { name: option }));
  };

  it('adds endpoints through a bounded search and toggles "*", disabling individual boxes for "*"', async () => {
    const lookup = fakeEndpointLookup(endpoints);
    const { state } = controlled([], (v, set) => <ApiKeyEndpointsPicker value={v} onChange={set} lookup={lookup} />);
    await addEndpoint('a', 'Alpha (a)');
    await addEndpoint('b', 'b');
    expect(state.current).toEqual(['a', 'b']);
    lookup.fetchPage.mock.calls.forEach(([q]) => expect(q.maxResults).toBeLessThanOrEqual(50));
    fireEvent.click(await screen.findByLabelText('a (Alpha)'));
    expect(state.current).toEqual(['b']);
    fireEvent.click(screen.getByLabelText('All endpoints (*)'));
    expect(state.current).toEqual(['b', '*']);
    expect(screen.getByLabelText('b')).toBeDisabled();
    expect(screen.getByLabelText('b')).toBeChecked();
    expect(screen.queryByRole('combobox', { name: 'Add an endpoint…' })).toBeNull();
    fireEvent.click(screen.getByLabelText('All endpoints (*)'));
    expect(state.current).toEqual(['b']);
  });

  it('resolves only the selected identifiers and keeps ones that are no longer known', async () => {
    const lookup = fakeEndpointLookup(endpoints);
    const { state } = controlled(['gone', 'a'], (v, set) => <ApiKeyEndpointsPicker value={v} onChange={set} lookup={lookup} />);
    expect(await screen.findByLabelText('gone (not found)')).toBeChecked();
    expect(await screen.findByLabelText('a (Alpha)')).toBeChecked();
    expect(lookup.resolve.mock.calls.map(([id]) => id).sort()).toEqual(['a', 'gone']);
    expect(lookup.fetchPage).not.toHaveBeenCalled();
    fireEvent.click(screen.getByLabelText('gone (not found)'));
    expect(state.current).toEqual(['a']);
  });

  it('handles an empty selection and read-only', () => {
    render(<ApiKeyEndpointsPicker value={[]} onChange={() => {}} lookup={fakeEndpointLookup([])} readOnly />);
    expect(screen.getByText('No endpoints selected.')).toBeInTheDocument();
    expect(screen.getByLabelText('All endpoints (*)')).toBeDisabled();
    expect(screen.queryByRole('combobox')).toBeNull();
  });

  it('marks endpoints that are already selected in the search results', async () => {
    const lookup = fakeEndpointLookup(endpoints);
    render(<ApiKeyEndpointsPicker value={['a']} onChange={() => {}} lookup={lookup} />);
    const box = screen.getByRole('combobox', { name: 'Add an endpoint…' });
    fireEvent.focus(box);
    const option = await screen.findByRole('option', { name: 'Alpha (a)' });
    expect(option).toHaveAttribute('aria-disabled', 'true');
    expect(option.getAttribute('title')).toMatch(/already in the list/);
    await waitFor(() => expect(screen.getByLabelText('a (Alpha)')).toBeChecked());
  });
});

describe('global settings editors', () => {
  it('ForwardingSettingsEditor edits proxies and every toggle', () => {
    const { state } = controlled(undefined, (v, set) => <ForwardingSettingsEditor value={v} onChange={set} />);
    type(screen.getByLabelText('Trusted proxies'), '10.0.0.0/8');
    fireEvent.keyDown(screen.getByLabelText('Trusted proxies'), { key: 'Enter' });
    [
      'Trust X-Forwarded-* from trusted proxies',
      'Trust Forwarded (RFC 7239) from trusted proxies',
      'Send X-Forwarded-For',
      'Send X-Forwarded-Proto',
      'Send X-Forwarded-Host',
      'Send X-Forwarded-Port',
    ].forEach((label) => {
      expect(screen.getByLabelText(label)).toBeChecked();
      fireEvent.click(screen.getByLabelText(label));
    });
    expect(state.current).toEqual({
      trustedProxies: ['10.0.0.0/8'],
      trustXForwardedHeaders: false,
      trustForwardedHeader: false,
      sendXForwardedFor: false,
      sendXForwardedProto: false,
      sendXForwardedHost: false,
      sendXForwardedPort: false,
    });
  });

  it('GlobalCorsEditor starts from the disabled default', () => {
    const { state } = controlled(null, (v, set) => <GlobalCorsEditor value={v} onChange={set} />);
    expect(screen.getByLabelText('Emit CORS headers')).not.toBeChecked();
    fireEvent.click(screen.getByLabelText('Emit CORS headers'));
    expect(state.current).toMatchObject({ enabled: true, allowedOrigins: [], maxAgeSeconds: 600 });
  });

  it('ErrorResponsesEditor adds templates with unused status codes, edits, and removes', () => {
    const { state } = controlled([{ statusCode: 500, contentType: 'application/json', body: '' }], (v, set) => (
      <ErrorResponsesEditor value={v} onChange={set} />
    ));
    expect(screen.getByText(/\{status\}, \{error\}, \{message\}, and \{description\}/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Add template/ }));
    expect(state.current.map((r) => r.statusCode)).toEqual([500, 502]);
    const row = screen.getByTestId('error-template-1');
    type(within(row).getByLabelText('Status'), '503');
    type(within(row).getByLabelText('Content type'), 'text/html');
    type(within(row).getByLabelText('Body'), '<h1>{status}</h1>');
    expect(state.current[1]).toEqual({ statusCode: 503, contentType: 'text/html', body: '<h1>{status}</h1>' });
    fireEvent.click(within(screen.getByTestId('error-template-0')).getByRole('button', { name: 'Remove' }));
    expect(state.current.map((r) => r.statusCode)).toEqual([503]);
  });
});

describe('AffinitySecretEditor masked secret handling', () => {
  const renderSecret = (initial) =>
    controlled(initial, (v, set) => <AffinitySecretEditor value={v} originalValue={initial} onChange={set} />);

  it('keeps the mask while untouched and shows the stored status', () => {
    const { state } = renderSecret(SECRET_MASK);
    const input = screen.getByLabelText('Affinity cookie secret');
    expect(input).toHaveValue('');
    expect(input).toHaveAttribute('placeholder', SECRET_MASK);
    expect(screen.getByText(/A secret is stored/)).toBeInTheDocument();
    expect(state.current).toBe(SECRET_MASK);
    expect(screen.queryByRole('button', { name: 'Keep stored secret' })).toBeNull();
  });

  it('replaces on typing and restores the mask when the input is emptied', () => {
    const { state } = renderSecret(SECRET_MASK);
    const input = screen.getByLabelText('Affinity cookie secret');
    type(input, 'new-secret');
    expect(state.current).toBe('new-secret');
    expect(input).toHaveValue('new-secret');
    type(input, '');
    expect(state.current).toBe(SECRET_MASK);
  });

  it('clears and un-clears a stored secret explicitly', () => {
    const { state } = renderSecret(SECRET_MASK);
    fireEvent.click(screen.getByRole('button', { name: 'Clear stored secret' }));
    expect(state.current).toBe('');
    expect(screen.getByText(/will be cleared on save/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Keep stored secret' }));
    expect(state.current).toBe(SECRET_MASK);
  });

  it('generates a random secret', () => {
    const { state } = renderSecret(SECRET_MASK);
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }));
    expect(state.current).not.toBe(SECRET_MASK);
    expect(atob(state.current)).toHaveLength(32);
  });

  it('handles an unset secret: no clear button, emptying returns to null', () => {
    const { state } = renderSecret(null);
    expect(screen.getByText(/Not set/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Clear stored secret' })).toBeNull();
    type(screen.getByLabelText('Affinity cookie secret'), 'abc');
    expect(state.current).toBe('abc');
    type(screen.getByLabelText('Affinity cookie secret'), '');
    expect(state.current).toBeNull();
  });

  it('is read-only on request', () => {
    render(<AffinitySecretEditor value={SECRET_MASK} originalValue={SECRET_MASK} onChange={() => {}} readOnly />);
    expect(screen.getByLabelText('Affinity cookie secret')).toBeDisabled();
    expect(screen.queryByRole('button')).toBeNull();
  });
});

describe('policy tooltips', () => {
  const untitled = (root) =>
    [...root.querySelectorAll('input, select, textarea, button, label.form-label, legend')].filter(
      (el) => !tipOf(el)
    );

  it('titles every policy badge with what it means', () => {
    render(
      <PolicyBadges
        endpoint={{
          rateLimit: { enabled: true },
          maintenance: { enabled: true },
          authentication: { apiKey: { enabled: true } },
          hosts: ['a.example.com'],
        }}
      />
    );
    for (const name of ['Rate limit', 'Maintenance', 'API key', 'Hosts']) {
      const title = screen.getByText(name).getAttribute('title');
      expect(title).toBeTruthy();
      expect(title).not.toBe(name);
    }
  });

  it('titles the match badge with the readable conditions', () => {
    render(
      <PolicyBadges
        endpoint={{
          matchConditions: [{ source: 'Path', operator: 'Prefix', value: '/api' }],
          match: { any: [{ condition: { source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/8' } }, { not: { condition: { source: 'Cookie', name: 'legacy', operator: 'Present' } } }] },
        }}
      />
    );
    expect(screen.getByText('Match').getAttribute('title')).toBe(
      'Requests must also satisfy: path starts with "/api" AND ANY(client IP in 10.0.0.0/8, NOT(cookie legacy present))'
    );
  });

  it('titles the empty badge placeholder', () => {
    render(<PolicyBadges endpoint={{}} emptyLabel="—" />);
    expect(screen.getByText('—').getAttribute('title')).toMatch(/No v6 policies/);
  });

  it('titles every control in the origin and global settings editors', () => {
    const { container } = render(
      <div>
        <OriginPolicyEditor form={{}} setForm={() => {}} />
        <ForwardingSettingsEditor value={{ trustedProxies: ['10.0.0.0/8'] }} onChange={() => {}} />
        <GlobalCorsEditor value={{}} onChange={() => {}} />
        <ErrorResponsesEditor value={[{ statusCode: 503, contentType: 'text/html', body: 'x' }]} onChange={() => {}} />
        <AffinitySecretEditor value={SECRET_MASK} originalValue={SECRET_MASK} onChange={() => {}} />
      </div>
    );
    // Open the origin editor's collapsible groups so their fields render.
    fireEvent.click(screen.getByRole('button', { name: 'Health check rules' }));
    fireEvent.click(screen.getByRole('button', { name: 'Connection settings' }));
    // Collapsible toggles belong to the shared UI component; their titles live on the inner span.
    const missing = untitled(container).filter((el) => !el.classList.contains('sb-collapsible__toggle'));
    expect(missing.map((el) => el.outerHTML.slice(0, 80))).toEqual([]);
    expect(screen.getByLabelText('Trusted proxies').getAttribute('title')).toMatch(/Security/);
    expect(screen.getByLabelText('Affinity cookie secret').getAttribute('title')).toMatch(/every instance/);
  });

  it('titles the API key endpoint picker and each endpoint choice', async () => {
    const { container } = render(
      <ApiKeyEndpointsPicker value={['gone', 'ep-one']} lookup={fakeEndpointLookup([{ identifier: 'ep-one' }])} onChange={() => {}} />
    );
    expect((await screen.findByLabelText('ep-one')).getAttribute('title')).toMatch(/ep-one/);
    expect((await screen.findByLabelText('gone (not found)')).getAttribute('title')).toMatch(/no endpoint/);
    expect(untitled(container)).toEqual([]);
    expect(screen.getByRole('combobox', { name: 'Add an endpoint…' }).getAttribute('title')).toMatch(/Search endpoints/);
  });
});

describe('RedactionRulesEditor (7.4.0)', () => {
  function Harness({ initial = [], onChange }) {
    const [rules, setRules] = useState(initial);
    return (
      <RedactionRulesEditor
        rules={rules}
        onChange={(r) => {
          setRules(r);
          onChange?.(r);
        }}
      />
    );
  }

  it('adds a rule, shows the fields its target and action use, and keeps actions valid for the target', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.click(screen.getByRole('button', { name: /Add redaction rule/ }));
    const row = screen.getByTestId('redaction-rule-0');
    expect(within(row).getByLabelText('Name')).toBeInTheDocument();
    expect(within(row).queryByLabelText('Pattern')).toBeNull();
    fireEvent.change(within(row).getByLabelText('Action'), { target: { value: 'Replace' } });
    expect(within(row).getByLabelText('Pattern')).toBeInTheDocument();
    fireEvent.change(within(row).getByLabelText('Action'), { target: { value: 'Delete' } });
    fireEvent.change(within(row).getByLabelText('Target'), { target: { value: 'Path' } });
    // Delete does not apply to the path, so the action moves to the first one that does.
    expect(onChange.mock.calls.at(-1)[0][0]).toMatchObject({ target: 'Path', action: 'Hash' });
    expect(within(row).queryByLabelText('Name')).toBeNull();
    const actions = within(within(row).getByLabelText('Action')).getAllByRole('option').map((o) => o.value);
    expect(actions).toEqual(['Hash', 'Replace']);
  });

  it('shows prefix lengths for Mask and nothing to add when read-only', () => {
    render(<RedactionRulesEditor readOnly rules={[{ ...{ target: 'ClientIp', action: 'Mask', iPv4PrefixLength: 16, iPv6PrefixLength: 48 } }]} onChange={() => {}} />);
    expect(screen.getByLabelText('IPv4 prefix length')).toHaveValue(16);
    expect(screen.queryByRole('button', { name: /Add redaction rule/ })).toBeNull();
  });

  it('the global editor keeps a stored hash key masked and reports a derived key when none is set', () => {
    const onChange = vi.fn();
    const { rerender } = render(<HistoryRedactionEditor value={{ rules: [], hashKey: SECRET_MASK }} originalHashKey={SECRET_MASK} onChange={onChange} />);
    expect(screen.getByLabelText('Hash key')).toHaveValue('');
    expect(screen.getByLabelText('Hash key')).toHaveAttribute('placeholder', SECRET_MASK);
    fireEvent.click(screen.getByRole('button', { name: /Clear/ }));
    expect(onChange.mock.calls.at(-1)[0].hashKey).toBe('');
    rerender(<HistoryRedactionEditor value={{ rules: [], hashKey: null }} originalHashKey={null} onChange={onChange} />);
    expect(screen.getByText('Derived from the secret encryption key')).toBeInTheDocument();
  });
});
