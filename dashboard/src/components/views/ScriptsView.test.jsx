import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';

const mocks = vi.hoisted(() => ({ auth: { apiClient: null, isAdmin: true } }));
vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));

import ScriptsView from './ScriptsView';

const STATUS = {
  available: true,
  languages: [
    { language: 'Python', version: '3.14.8', workerCount: 4 },
    { language: 'JavaScript', version: null, workerCount: 2, error: 'node was not found' },
  ],
  scripts: [
    { name: 'tenant', language: 'Python', file: 'tenant.py', onRequest: true, onResponse: 'Buffered', onFailure: 'Reject', state: 'Ready', invocations: 1200, failures: 0 },
    { name: 'mask', language: 'JavaScript', file: 'mask.js', onRequest: false, onResponse: 'HeadersOnly', onFailure: 'Continue', state: 'Failed', invocations: 2, failures: 1, lastError: 'TypeError: x', lastErrorUtc: '2026-12-15T10:00:00Z' },
  ],
};

function setup(getScripts) {
  mocks.auth.apiClient = { getScripts };
  return render(
    <MemoryRouter>
      <ScriptsView />
    </MemoryRouter>
  );
}

const row = (name) => screen.getByText(name).closest('tr');

describe('ScriptsView', () => {
  beforeEach(() => {
    mocks.auth.apiClient = null;
  });

  it('shows the interpreters, and why one did not start', async () => {
    setup(vi.fn().mockResolvedValue(STATUS));
    const python = await screen.findByTestId('script-language-Python');
    expect(python).toHaveTextContent('Python 3.14.8');
    expect(python).toHaveTextContent('Workers: 4');
    expect(screen.getByTestId('script-language-JavaScript')).toHaveTextContent('node was not found');
  });

  it('shows each script with what it runs for, its failure setting, state, counts, and last error', async () => {
    setup(vi.fn().mockResolvedValue(STATUS));
    await screen.findByText('tenant');
    expect(row('tenant')).toHaveTextContent('Requests');
    expect(row('tenant')).toHaveTextContent('Responses');
    expect(row('tenant')).toHaveTextContent('Answer 500');
    expect(within(row('tenant')).getByText('Ready')).toBeInTheDocument();
    expect(row('tenant')).toHaveTextContent('1,200');
    expect(row('mask')).not.toHaveTextContent('Requests');
    expect(row('mask')).toHaveTextContent('Response headers');
    expect(row('mask')).toHaveTextContent('Go on without it');
    expect(within(row('mask')).getByText('Failed')).toBeInTheDocument();
    expect(row('mask')).toHaveTextContent('TypeError: x');
  });

  it('opens the JSON of a script, and refreshes on request', async () => {
    const getScripts = vi.fn().mockResolvedValue(STATUS);
    setup(getScripts);
    fireEvent.click(await screen.findByText('tenant.py'));
    expect(await screen.findByRole('dialog')).toHaveTextContent('tenant.py');
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(getScripts).toHaveBeenCalledTimes(2));
  });

  it('says where to add scripts when there are none', async () => {
    setup(vi.fn().mockResolvedValue({ available: false, languages: [], scripts: [] }));
    expect(await screen.findByText('No scripts are configured')).toBeInTheDocument();
    expect(screen.getByText(/Scripting in the server's settings file/)).toBeInTheDocument();
  });

  it('shows an error and tries again', async () => {
    const getScripts = vi.fn().mockRejectedValueOnce(new Error('no answer')).mockResolvedValue(STATUS);
    setup(getScripts);
    expect(await screen.findByText(/no answer/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText('tenant')).toBeInTheDocument();
    expect(screen.queryByText(/no answer/)).not.toBeInTheDocument();
  });
});
