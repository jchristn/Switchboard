import { describe, it, expect, vi } from 'vitest';
import { useState } from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import EndpointPolicyEditor from './EndpointPolicyEditor';

const SCRIPTS = { scripts: [{ name: 'tenant', language: 'Python', file: 'tenant.py' }, { name: 'mask', language: 'JavaScript', file: 'mask.js' }, { name: 'hide', language: 'CSharp', file: 'hide.cs' }] };
let form;

function Harness({ initial, ...props }) {
  const [value, setValue] = useState(initial);
  form = value;
  return <EndpointPolicyEditor form={value} setForm={setValue} initialSection="hooks" {...props} />;
}

const setup = (hooks, getScripts = vi.fn().mockResolvedValue(SCRIPTS), props = {}) =>
  render(<Harness initial={{ identifier: 'ep', hooks }} apiClient={{ getScripts }} {...props} />);

describe('script of an endpoint', () => {
  it('sets the decision handler to the chosen script, and back to none', async () => {
    setup(null);
    const select = await screen.findByLabelText('Script to run');
    expect([...select.options].map((o) => o.textContent)).toEqual(['None', 'tenant (Python)', 'mask (JavaScript)', 'hide (CSharp)']);
    fireEvent.change(select, { target: { value: 'mask' } });
    expect(form.hooks.decisionHandler).toBe('mask');
    fireEvent.change(select, { target: { value: '' } });
    expect(form.hooks.decisionHandler).toBeNull();
  });

  it('offers the request body limit once a script is chosen', async () => {
    setup({ decisionHandler: 'tenant', decisionTimeoutMs: 4000 });
    await screen.findByLabelText('Script to run');
    fireEvent.change(screen.getByLabelText('Request body for the script (bytes)'), { target: { value: '65536' } });
    expect(form.hooks).toMatchObject({ decisionHandler: 'tenant', decisionTimeoutMs: 4000, decisionBodyLimitBytes: 65536 });
  });

  it("keeps an application's handler that is not a script", async () => {
    setup({ decisionHandler: 'corp-auth' });
    const select = await screen.findByLabelText('Script to run');
    expect(select).toHaveValue('corp-auth');
    expect(select.selectedOptions[0]).toHaveTextContent('corp-auth (application handler)');
    expect(screen.queryByLabelText('Request body for the script (bytes)')).not.toBeInTheDocument();
  });

  it('says where to add scripts when the server has none', async () => {
    setup(null, vi.fn().mockResolvedValue({ scripts: [] }));
    expect(await screen.findByText(/Add scripts to Scripting/)).toBeInTheDocument();
  });

  it('is disabled for a read-only endpoint', async () => {
    setup({ decisionHandler: 'tenant' }, undefined, { readOnly: true });
    expect(await screen.findByLabelText('Script to run')).toBeDisabled();
  });

  it('is hidden when the server has no script status', async () => {
    const getScripts = vi.fn().mockRejectedValue(new Error('404'));
    setup(null, getScripts);
    await waitFor(() => expect(getScripts).toHaveBeenCalled());
    expect(screen.queryByTestId('script-fields')).not.toBeInTheDocument();
  });
});
