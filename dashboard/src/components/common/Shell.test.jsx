import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import Topbar from './Topbar';
import { INSTANCE_STATE_EVENT } from '../views/InstancePanel';
import Sidebar from './Sidebar';
import Toast from './Toast';
import { NAV_GROUPS } from './navConfig';
import { tipOf } from '../../test/tooltip';
import { APP_VERSION } from '../../version';
import pkg from '../../../package.json';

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

  it('shows Draining while this instance is drained, and Healthy again after an undrain (UT-04)', async () => {
    let state = 'Drained';
    authState.apiClient = { getHealth: async () => ({ status: 'healthy' }), getInstanceStatus: async () => ({ state }) };
    try {
      const { container } = render(
        <MemoryRouter>
          <Topbar />
        </MemoryRouter>
      );
      const badge = container.querySelector('.sb-health');
      await waitFor(() => expect(badge).toHaveTextContent('Draining'));
      expect(badge).toHaveClass('sb-health--draining');
      expect(badge.getAttribute('title')).toMatch(/\/_sb\/ready answers 503/);
      state = 'Ready';
      window.dispatchEvent(new CustomEvent(INSTANCE_STATE_EVENT));
      await waitFor(() => expect(badge).toHaveTextContent('Healthy'));
    } finally {
      delete authState.apiClient;
    }
  });

  it('stays Healthy on a server without the instance route', async () => {
    authState.apiClient = { getHealth: async () => ({ status: 'healthy' }), getInstanceStatus: async () => { throw new Error('Not found'); } };
    try {
      const { container } = render(
        <MemoryRouter>
          <Topbar />
        </MemoryRouter>
      );
      await waitFor(() => expect(container.querySelector('.sb-health')).toHaveTextContent('Healthy'));
    } finally {
      delete authState.apiClient;
    }
  });

  it('gives every control a tooltip', () => {
    const { container } = render(
      <MemoryRouter>
        <Topbar />
      </MemoryRouter>
    );
    container.querySelectorAll('button, a, select').forEach((el) => {
      expect(tipOf(el)).toBeTruthy();
    });
    // Icon-only controls use the styled tooltip in place of the native title, so only one ever shows.
    expect(screen.getByLabelText('Toggle theme').getAttribute('title')).toBeNull();
    expect(tipOf(screen.getByLabelText('Toggle theme'))).toMatch(/light/);
    expect(tipOf(screen.getByLabelText('Log Out'))).toMatch(/token/);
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
    expect(tipOf(tokenTrigger)).toMatch(/bearer token/);
    fireEvent.click(tokenTrigger);
    expect(screen.queryByRole('menuitem', { name: 'Change Password' })).toBeNull();
    first.unmount();

    authState.isSession = true;
    authState.signOut = vi.fn();
    renderBar();
    const trigger = screen.getByRole('button', { name: 'Account menu' });
    expect(tipOf(trigger)).toMatch(/with a password/);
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

  it('moves the GitHub and Discord links into the user menu on phones only', () => {
    const original = window.matchMedia;
    const openMenu = (phone) => {
      window.matchMedia = (query) => ({ matches: phone && query === '(max-width: 560px)', addEventListener: () => {}, removeEventListener: () => {} });
      const view = render(
        <MemoryRouter>
          <Topbar />
        </MemoryRouter>
      );
      fireEvent.click(screen.getByRole('button', { name: 'Account menu' }));
      return view;
    };
    try {
      const wide = openMenu(false);
      expect(screen.queryByRole('menuitem', { name: 'View on GitHub' })).toBeNull();
      expect(screen.queryByRole('menuitem', { name: 'Join us on Discord' })).toBeNull();
      wide.unmount();

      openMenu(true);
      for (const [name, href] of [
        ['View on GitHub', 'https://github.com/jchristn/switchboard'],
        ['Join us on Discord', 'https://discord.gg/tRAN8HgvK5'],
      ]) {
        const link = screen.getByRole('menuitem', { name });
        expect(link.tagName).toBe('A');
        expect(link.getAttribute('href')).toBe(href);
        expect(link.getAttribute('target')).toBe('_blank');
        expect(link.getAttribute('rel')).toBe('noopener noreferrer');
        expect(link.querySelector('svg')).toBeTruthy();
      }
    } finally {
      window.matchMedia = original;
    }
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

  it('shows the package version in the footer', () => {
    render(
      <MemoryRouter>
        <Sidebar />
      </MemoryRouter>
    );
    expect(APP_VERSION).toBe(pkg.version);
    expect(document.querySelector('.sb-footer-version').textContent).toContain(pkg.version);
  });
});

describe('Toast', () => {
  it('has a labelled, titled dismiss button', () => {
    render(<Toast message="hi" type="error" onClose={() => {}} />);
    expect(tipOf(screen.getByLabelText('Dismiss notification'))).toBeTruthy();
  });
});
