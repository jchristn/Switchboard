import { describe, it, expect } from 'vitest';
import { useState } from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import EndpointListenersPicker, { httpListenersFromSettings } from './EndpointListenersPicker';
import { endpointToForm, validateEndpointGeneral, buildEndpointSavePayload } from '../views/EndpointsView';

const t = (key, opts) => (opts ? `${key} ${JSON.stringify(opts)}` : key);

const AVAILABLE = [
  { id: 'rest', hostname: '*', port: 8000, ssl: false },
  { id: 's3', hostname: '*', port: 8001, ssl: true },
];

function Harness({ initial, available = AVAILABLE, onValue }) {
  const [value, setValue] = useState(initial);
  return (
    <EndpointListenersPicker
      value={value}
      available={available}
      onChange={(v) => {
        setValue(v);
        onValue?.(v);
      }}
    />
  );
}

describe('EndpointListenersPicker', () => {
  it('reads the HTTP listeners from the settings document', () => {
    expect(
      httpListenersFromSettings({ listeners: { http: [{ id: 'rest', hostname: '*', port: 8000, ssl: { enable: true } }, { hostname: 'x' }], tcp: [{ id: 'resp' }] } })
    ).toEqual([{ id: 'rest', hostname: '*', port: 8000, ssl: true }]);
    expect(httpListenersFromSettings(null)).toBeNull();
  });

  it('selects listeners, keeps unknown IDs, and adds typed IDs', () => {
    const seen = [];
    render(<Harness initial={['mcp']} onValue={(v) => seen.push(v)} />);
    expect(screen.getByText('rest (*:8000)')).toBeInTheDocument();
    expect(screen.getByText('mcp (not on this server)')).toBeInTheDocument();
    fireEvent.click(screen.getByText('s3 (*:8001)'));
    expect(seen.at(-1)).toEqual(['mcp', 's3']);
    fireEvent.change(screen.getByLabelText('Add listener'), { target: { value: 'ws' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add listener' }));
    expect(seen.at(-1)).toEqual(['mcp', 's3', 'ws']);
    fireEvent.change(screen.getByLabelText('Add listener'), { target: { value: 'bad id' } });
    expect(screen.getByRole('button', { name: 'Add listener' })).toBeDisabled();
    fireEvent.click(screen.getByText('mcp (not on this server)'));
    expect(seen.at(-1)).toEqual(['s3', 'ws']);
  });

  it('says an empty list serves every listener', () => {
    render(<Harness initial={[]} />);
    expect(screen.getByText(/serves every HTTP listener/)).toBeInTheDocument();
  });

  it('round-trips and validates endpoint listeners in the form helpers', () => {
    expect(endpointToForm(null).listeners).toEqual([]);
    const form = endpointToForm({ identifier: 'ep', listeners: ['s3'] });
    expect(form.listeners).toEqual(['s3']);
    expect(buildEndpointSavePayload(form).listeners).toEqual(['s3']);
    expect(validateEndpointGeneral(form, t)).toEqual([]);
    const bad = validateEndpointGeneral({ ...form, listeners: ['bad id'] }, t);
    expect(bad.join(' ')).toContain('endpoints.v.listenerId');
  });
});
