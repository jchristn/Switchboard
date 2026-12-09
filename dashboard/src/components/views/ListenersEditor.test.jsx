import { describe, it, expect } from 'vitest';
import { useState } from 'react';
import { render, screen, fireEvent, within } from '@testing-library/react';
import en from '../../i18n/locales/en/translation.json';
import ListenersEditor from './ListenersEditor';
import { CODES } from '../../utils/listeners';

const le = en.settings.listenerEditor;

const tcpListener = (overrides = {}) => ({ id: 'resp', ipAddress: '0.0.0.0', port: 6379, maxConnections: 0, ...overrides });

// The editor is controlled: this keeps its value as SettingsView does and exposes the latest one.
function Harness({ initial, errors, state }) {
  const [value, setValue] = useState(initial);
  state.current = value;
  return (
    <ListenersEditor
      value={value}
      original={initial}
      originalIds={{ http: [], tcp: (initial.tcp || []).map((l) => l.id) }}
      errors={errors}
      onChange={(next) => setValue(next)}
    />
  );
}

function renderEditor(listener, errors = {}) {
  const state = { current: null };
  render(<Harness initial={{ http: [], tcp: [listener] }} errors={errors} state={state} />);
  return state;
}

describe('ListenersEditor inbound PROXY protocol (E9)', () => {
  it('shows the trusted proxies and header timeout only when a PROXY header is accepted', () => {
    const state = renderEditor(tcpListener());
    const select = screen.getByLabelText(le.fieldAcceptProxy);
    expect(select).toHaveValue('None');
    expect(select).toHaveAttribute('title', le.fieldAcceptProxyTip);
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual([
      le.acceptProxyOptions.None,
      le.acceptProxyOptions.V2,
      le.acceptProxyOptions.V2Optional,
    ]);
    expect(screen.queryByLabelText(le.fieldTrustedProxies)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(le.fieldProxyHeaderTimeout)).not.toBeInTheDocument();

    fireEvent.change(select, { target: { value: 'V2Optional' } });
    expect(state.current.tcp[0].acceptProxyProtocol).toBe('V2Optional');
    expect(screen.getByLabelText(le.fieldTrustedProxies)).toHaveAttribute('title', le.fieldTrustedProxiesTip);
    const timeout = screen.getByLabelText(le.fieldProxyHeaderTimeout);
    expect(timeout).toHaveValue(3000);
    fireEvent.change(timeout, { target: { value: '50' } });
    expect(state.current.tcp[0].proxyHeaderTimeoutMs).toBe(100);
    fireEvent.change(timeout, { target: { value: '99999' } });
    expect(state.current.tcp[0].proxyHeaderTimeoutMs).toBe(30000);

    fireEvent.change(select, { target: { value: 'None' } });
    expect(screen.queryByLabelText(le.fieldTrustedProxies)).not.toBeInTheDocument();
  });

  it('edits the trusted proxies as an array, keeping the typed separators', () => {
    const state = renderEditor(tcpListener({ acceptProxyProtocol: 'V2', trustedProxies: ['10.0.0.0/8'] }));
    const input = screen.getByLabelText(le.fieldTrustedProxies);
    expect(input).toHaveValue('10.0.0.0/8');
    expect(input).toHaveClass('mono');
    fireEvent.change(input, { target: { value: '10.0.0.0/8, ' } });
    expect(state.current.tcp[0].trustedProxies).toEqual(['10.0.0.0/8']);
    expect(input).toHaveValue('10.0.0.0/8, ');
    fireEvent.change(input, { target: { value: ' 10.0.0.0/8,\n192.0.2.10 ,, 2001:db8::/32\n' } });
    expect(state.current.tcp[0].trustedProxies).toEqual(['10.0.0.0/8', '192.0.2.10', '2001:db8::/32']);
    fireEvent.change(input, { target: { value: '' } });
    expect(state.current.tcp[0].trustedProxies).toEqual([]);
  });

  it('shows server issues for the trusted proxy list and its entries at the field', () => {
    const path = 'Listeners.Tcp[0].TrustedProxies';
    renderEditor(tcpListener({ acceptProxyProtocol: 'V2', trustedProxies: ['10.0.0.1', 'nope'] }), {
      [path]: [{ code: CODES.TRUSTED_PROXY_INVALID, field: path, message: 'At most 256 entries.', serverText: true, params: {} }],
      [`${path}[1]`]: [{ code: CODES.TRUSTED_PROXY_INVALID, field: `${path}[1]`, params: { entry: 'nope' } }],
      'Listeners.Tcp[0].TrustedProxiesExtra': [{ code: 'Other', field: 'x', message: 'unrelated' }],
    });
    const input = screen.getByLabelText(le.fieldTrustedProxies);
    expect(input).toHaveAttribute('aria-invalid', 'true');
    const list = document.getElementById(input.getAttribute('aria-describedby'));
    expect(within(list).getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      'At most 256 entries.',
      'nope is not a valid IP address or CIDR range.',
    ]);
    expect(screen.queryByText('unrelated')).not.toBeInTheDocument();
  });

  it('keeps the trusted proxies visible while they have an issue, even with the header turned off', () => {
    const path = 'Listeners.Tcp[0].TrustedProxies';
    renderEditor(tcpListener({ acceptProxyProtocol: 'None', trustedProxies: ['nope'] }), {
      [`${path}[0]`]: [{ code: CODES.TRUSTED_PROXY_INVALID, field: `${path}[0]`, params: { entry: 'nope' } }],
    });
    expect(screen.getByLabelText(le.fieldTrustedProxies)).toHaveValue('nope');
    expect(screen.getByText('nope is not a valid IP address or CIDR range.')).toBeInTheDocument();
  });

  it('does not add the PROXY fields to a new TCP listener, so the server defaults apply', () => {
    const state = { current: null };
    render(<Harness initial={{ http: [], tcp: [] }} errors={{}} state={state} />);
    fireEvent.click(screen.getByRole('button', { name: le.addTcp }));
    expect(state.current.tcp[0]).not.toHaveProperty('acceptProxyProtocol');
    expect(state.current.tcp[0]).not.toHaveProperty('trustedProxies');
    expect(screen.getByLabelText(le.fieldAcceptProxy)).toHaveValue('None');
  });
});
