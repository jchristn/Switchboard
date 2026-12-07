import { describe, it, expect, vi, beforeAll, afterAll } from 'vitest';
import { render } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from './index';
import { resources } from './resources';
import { PSEUDO_LOCALES, PSEUDO_OPEN, PSEUDO_CLOSE, pseudoLocalize, buildPseudoCatalog } from './pseudo';
import Login from '../components/Login';
import Topbar from '../components/common/Topbar';
import Sidebar from '../components/common/Sidebar';

vi.mock('../context/AuthContext', () => ({
  useAuth: () => ({
    serverUrl: 'http://127.0.0.1:8000',
    currentUser: { email: 'a@b.c' },
    isAdmin: true,
    isSession: false,
    apiClient: { getHealth: () => new Promise(() => {}) },
    connect: () => {},
    signIn: () => {},
    disconnect: () => {},
    signOut: null,
    changePassword: async () => {},
    clearError: () => {},
    isLoading: false,
    error: null,
    isAuthenticated: false,
  }),
}));
vi.mock('../context/AppContext', () => ({
  useApp: () => ({ toggleSidebar: () => {}, sidebarCollapsed: false, theme: 'dark', toggleTheme: () => {}, showSuccess: () => {} }),
}));
vi.mock('../context/OnboardingContext', () => ({
  useOnboarding: () => ({ startWizard: () => {}, startTour: () => {} }),
}));

function flatten(obj, prefix = '', out = {}) {
  for (const [k, v] of Object.entries(obj)) {
    const key = prefix ? `${prefix}.${k}` : k;
    if (v && typeof v === 'object') flatten(v, key, out);
    else out[key] = v;
  }
  return out;
}

const tokens = (s) => (String(s).match(/\{\{[^}]*\}\}|\$t\([^)]*\)|<\/?\w+\s*\/?>/g) || []).sort();

// Text the user reads that did not come through the catalog: a text node or a text-bearing attribute with
// Latin letters but no pseudo bracket. Language names in the selector are autonyms by design.
function untranslated(container) {
  const leaks = [];
  const walker = document.createTreeWalker(container, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    if (node.parentElement?.closest('option')) continue;
    const text = node.textContent;
    if (/[A-Za-z]/.test(text) && !text.includes(PSEUDO_OPEN)) leaks.push(`text: ${text.trim()}`);
  }
  for (const el of container.querySelectorAll('*')) {
    for (const attr of ['title', 'aria-label', 'placeholder', 'alt']) {
      const value = el.getAttribute(attr);
      if (value && /[A-Za-z]/.test(value) && !value.includes(PSEUDO_OPEN) && !/^https?:\/\//.test(value)) {
        leaks.push(`${el.tagName.toLowerCase()}[${attr}]: ${value}`);
      }
    }
  }
  return leaks;
}

describe('pseudoLocalize', () => {
  it('accents, brackets, and lengthens text by at least 30%', () => {
    const out = pseudoLocalize('Save changes');
    expect(out.startsWith(PSEUDO_OPEN)).toBe(true);
    expect(out.endsWith(PSEUDO_CLOSE)).toBe(true);
    expect(out).not.toMatch(/[A-Za-z]/);
    expect(out.length).toBeGreaterThanOrEqual(Math.ceil('Save changes'.length * 1.3));
  });

  it('keeps interpolation, nesting, and markup unchanged', () => {
    const source = 'Hello {{name}}, see $t(nav.settings) and <0>docs</0>';
    const out = pseudoLocalize(source);
    expect(tokens(source)).toHaveLength(4);
    expect(tokens(out)).toEqual(tokens(source));
  });

  it('wraps right-to-left text in bidi embedding marks', () => {
    expect(pseudoLocalize('Origins', 'bidi')).toBe('‫Origins‬');
  });

  it.each(PSEUDO_LOCALES.map((p) => [p.code, p.mode]))('%s covers every English key with the same placeholders', (_code, mode) => {
    const en = flatten(resources.en.translation);
    const pseudo = flatten(buildPseudoCatalog(resources.en.translation, mode));
    expect(Object.keys(pseudo).sort()).toEqual(Object.keys(en).sort());
    for (const [key, value] of Object.entries(en)) expect([key, tokens(pseudo[key])]).toEqual([key, tokens(value)]);
  });
});

describe('pseudo-locale rendering', () => {
  beforeAll(async () => {
    await i18n.changeLanguage('en-XA');
  });
  afterAll(async () => {
    await i18n.changeLanguage('en');
  });

  it('renders the login screen with no text outside the catalog', () => {
    const { container } = render(
      <MemoryRouter>
        <Login />
      </MemoryRouter>
    );
    expect(untranslated(container)).toEqual([]);
  });

  it('renders the topbar and sidebar with no text outside the catalog', () => {
    const { container } = render(
      <MemoryRouter>
        <Topbar />
        <Sidebar />
      </MemoryRouter>
    );
    const leaks = untranslated(container).filter((l) => !l.includes('127.0.0.1') && !l.includes('a@b.c'));
    expect(leaks).toEqual([]);
  });

  it('switches the document to right-to-left for ar-XB', async () => {
    await i18n.changeLanguage('ar-XB');
    expect(document.documentElement.getAttribute('dir')).toBe('rtl');
    expect(document.documentElement.getAttribute('lang')).toBe('ar-XB');
    expect(i18n.t('nav.origins')).toBe(`‫${resources.en.translation.nav.origins}‬`);
    await i18n.changeLanguage('en-XA');
    expect(document.documentElement.getAttribute('dir')).toBe('ltr');
  });
});
