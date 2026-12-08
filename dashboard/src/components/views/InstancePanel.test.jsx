import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import InstancePanel from './InstancePanel';
import { stopGraceSeconds } from './SettingsView';
import en from '../../i18n/locales/en/translation.json';

const ready = { state: 'Ready', ready: true, drained: false, changedUtc: '2026-12-07T10:00:00Z' };
const drained = { state: 'Drained', ready: false, drained: true, changedUtc: '2026-12-07T10:30:00Z' };

function client(initial = ready) {
  let current = initial;
  return {
    getInstanceStatus: vi.fn(async () => current),
    drainInstance: vi.fn(async () => {
      current = drained;
      return current;
    }),
    undrainInstance: vi.fn(async () => {
      current = ready;
      return current;
    }),
  };
}

describe('InstancePanel', () => {
  it('shows the readiness state and drains only after the in-app confirmation', async () => {
    const c = client();
    render(<InstancePanel apiClient={c} canDrain />);
    expect(await screen.findByText('Ready')).toHaveAttribute('title', en.settings.instance.stateReadyTip);
    expect(screen.getByText('200 (ready)')).toBeInTheDocument();
    const confirmSpy = vi.spyOn(window, 'confirm');
    fireEvent.click(screen.getByRole('button', { name: 'Drain instance' }));
    expect(confirmSpy).not.toHaveBeenCalled();
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(en.settings.instance.drainConfirmBody)).toBeInTheDocument();
    expect(c.drainInstance).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Drain instance' }));
    await waitFor(() => expect(c.drainInstance).toHaveBeenCalledTimes(1));
    expect(await screen.findByText('Drained')).toBeInTheDocument();
    expect(screen.getByText('503 (not ready)')).toBeInTheDocument();
    confirmSpy.mockRestore();

    fireEvent.click(screen.getByRole('button', { name: 'Undrain instance' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Undrain instance' }));
    await waitFor(() => expect(c.undrainInstance).toHaveBeenCalledTimes(1));
    expect(await screen.findByText('Ready')).toBeInTheDocument();
  });

  it('cancelling the confirmation changes nothing', async () => {
    const c = client();
    render(<InstancePanel apiClient={c} canDrain />);
    fireEvent.click(await screen.findByRole('button', { name: 'Drain instance' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(c.drainInstance).not.toHaveBeenCalled();
  });

  it('disables drain for read-only callers and while shutting down', async () => {
    const { unmount } = render(<InstancePanel apiClient={client()} canDrain={false} />);
    const button = await screen.findByRole('button', { name: 'Drain instance' });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('title', en.settings.instance.readOnlyTip);
    unmount();
    render(<InstancePanel apiClient={client({ state: 'ShuttingDown', ready: false, drained: false })} canDrain />);
    expect(await screen.findByText('Shutting down')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Drain instance' })).toBeDisabled();
  });

  it('reports a failed drain and reloads the state', async () => {
    const c = client();
    c.drainInstance.mockRejectedValueOnce(new Error('shutdown started'));
    render(<InstancePanel apiClient={c} canDrain />);
    fireEvent.click(await screen.findByRole('button', { name: 'Drain instance' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Drain instance' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('shutdown started');
    expect(c.getInstanceStatus).toHaveBeenCalledTimes(2);
  });

  it('says so when the server has no instance route', async () => {
    const c = client();
    c.getInstanceStatus.mockRejectedValue(Object.assign(new Error('not found'), { status: 404 }));
    render(<InstancePanel apiClient={c} canDrain />);
    expect(await screen.findByText(en.settings.instance.unavailable)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Drain instance' })).toBeNull();
  });
});

describe('stopGraceSeconds', () => {
  it('adds the readiness grace and the drain timeout, rounded up to seconds', () => {
    expect(stopGraceSeconds({ readinessGraceMs: 10000, drainTimeoutMs: 30000 })).toBe(40);
    expect(stopGraceSeconds({ readinessGraceMs: 1500 })).toBe(12);
    expect(stopGraceSeconds({ readinessGraceMs: 1, drainTimeoutMs: 0 })).toBe(1);
  });
});
