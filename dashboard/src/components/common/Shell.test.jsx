import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import Topbar from './Topbar';
import Sidebar from './Sidebar';
import Toast from './Toast';
import { NAV_GROUPS } from './navConfig';

const LONG_URL = 'https://a-very-long-switchboard-host-name.internal.example.com:8443';

const authState = vi.hoisted(() => ({ isSession: false, signOut: null }));
vi.mock('../../context/AuthContext', () => ({
  useAuth: () => ({
    serverUrl: LONG_URL,
    currentUser: { email: 'a@b.c' },
    isAdmin: true,
    apiClient: { getHealth: () => new Promise(() => {}) },
    disconnect: () => {},
    changePassword: async () => {},
    ...authState,
  }),
}));
vi.mock('../../context/AppContext', () => ({
  useApp: () => ({ toggleSidebar: () => {}, sidebarCollapsed: false, theme: 'dark', toggleTheme: () => {} }),
}));
vi.mock('../../context/OnboardingContext', () => ({
  useOnboarding: () => ({ startWizard: () => {}, startTour: () => {} }),
}));

describe('Topbar', () => {
  it('puts the server URL in the left group, next to the sidebar toggle, with the full URL in the tooltip', () => {
    const { container } = render(
      <MemoryRouter>
        <Topbar />
      </MemoryRouter>
    );
    const left = container.querySelector('.sb-topbar-left');
    const toggle = left.querySelector('button');
    const chip = left.querySelector('[data-testid="topbar-server"]');
    expect(chip).toBeTruthy();
    expect(toggle.nextElementSibling).toBe(chip);
    expect(chip.querySelector('.sb-chip-value').title).toContain(LONG_URL);
    expect(container.querySelector('.sb-topbar-right [data-testid="topbar-server"]')).toBeNull();
  });

  it('gives every control a tooltip', () => {
    const { container } = render(
      <MemoryRouter>
        <Topbar />
      </MemoryRouter>
    );
    container.querySelectorAll('button, a, select').forEach((el) => {
      expect(el.getAttribute('title')).toBeTruthy();
    });
    expect(screen.getByLabelText('Toggle theme').title).toMatch(/light/);
    expect(screen.getByLabelText('Log Out').title).toMatch(/token/);
  });

  it('offers Change password in the user menu only for password sessions', () => {
    const renderBar = () =>
      render(
        <MemoryRouter>
          <Topbar />
        </MemoryRouter>
      );
    authState.isSession = false;
    const first = renderBar();
    const tokenTrigger = screen.getByRole('button', { name: 'Account menu' });
    expect(tokenTrigger.title).toMatch(/bearer token/);
    fireEvent.click(tokenTrigger);
    expect(screen.queryByRole('menuitem', { name: 'Change Password' })).toBeNull();
    first.unmount();

    authState.isSession = true;
    authState.signOut = vi.fn();
    renderBar();
    const trigger = screen.getByRole('button', { name: 'Account menu' });
    expect(trigger.title).toMatch(/with a password/);
    fireEvent.click(trigger);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Change Password' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByLabelText('Current password')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Change password' }).title).toBeTruthy();
    fireEvent.click(screen.getByLabelText('Log Out'));
    expect(authState.signOut).toHaveBeenCalledTimes(1);
    authState.isSession = false;
    authState.signOut = null;
  });
});

describe('Sidebar', () => {
  it('explains what every page is for', () => {
    render(
      <MemoryRouter>
        <Sidebar />
      </MemoryRouter>
    );
    const items = NAV_GROUPS.flatMap((g) => g.items);
    for (const item of items) {
      const link = document.querySelector(`a[href="${item.to}"]`);
      expect(link).toBeTruthy();
      expect(link.title.length).toBeGreaterThan(30);
      expect(link.title).not.toMatch(/^nav\./);
    }
    expect(screen.getByText('Setup Wizard').title).toBeTruthy();
    expect(screen.getByText('Take Tour').title).toBeTruthy();
  });
});

describe('Toast', () => {
  it('has a labelled, titled dismiss button', () => {
    render(<Toast message="hi" type="error" onClose={() => {}} />);
    expect(screen.getByLabelText('Dismiss notification').title).toBeTruthy();
  });
});
