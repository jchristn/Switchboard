// The Analytics page layout pass: the chart frame's fixed places (icon actions top right, the chart's own controls
// on their own row, links out in a footer), the partial-window note said once per page, compact empty charts, the
// view selector's groups, the KPI row's balanced columns, and the toolbar leaving out what a view does not read; and
// every card full width, one per row, on every view (charts are never put side by side).

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, fireEvent, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({ auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true } }));

vi.mock('../../context/AppContext', () => ({ useApp: () => ({ showSuccess: vi.fn(), showError: vi.fn() }) }));
vi.mock('../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));

import ChartFrame from './ChartFrame';
import AnalyticsToolbar from './AnalyticsToolbar';
import { kpiColumns } from './KpiRow';
import { AnalyticsContext } from './AnalyticsContext';
import { tipOf } from '../../test/tooltip';
import { VIEW_KPIS } from './kpis';
import AnalyticsView from '../views/AnalyticsView';
import { ANALYTICS_MOCK_KEY, ApiClient } from '../../utils/api';
import { ANALYTICS_VIEW_GROUPS, CHART_VIEWS, FILTER_KEYS, HISTORY_TABS, VIEW_HIDDEN_CONTROLS, parseAnalyticsParams } from '../../utils/analytics';

const t = (key, opts) => i18n.t(key, opts);

const table = { columns: [{ key: 'value', label: 'Requests' }], rows: [{ id: 1, value: 5 }] };

function frame(props = {}, context = null) {
  const node = (
    <ChartFrame title="Requests" exportName="traffic" table={table} historyHref="/dashboard/analytics/requests" {...props}>
      <svg className="sb-an-chart" viewBox="0 0 10 10" />
    </ChartFrame>
  );
  return render(<MemoryRouter>{context ? <AnalyticsContext.Provider value={context}>{node}</AnalyticsContext.Provider> : node}</MemoryRouter>);
}

beforeEach(() => {
  i18n.changeLanguage('en');
});

describe('chart frame layout', () => {
  it('puts the data table toggle and share at the top right, the controls on their own row, and the links in a footer', () => {
    const { container } = frame({ actions: <button type="button">Split</button> });
    const actions = container.querySelector('.sb-an-frame__actions');
    const toggle = within(actions).getByRole('button', { name: t('analytics.chart.showTable') });
    expect(toggle).not.toHaveAttribute('title');
    expect(tipOf(toggle)).toBe(t('analytics.chart.tableTip'));
    expect(within(actions).getByRole('button', { name: t('analytics.share.chartLabel', { title: 'Requests' }) })).toBeInTheDocument();
    expect(within(container.querySelector('.sb-an-frame__controls')).getByRole('button', { name: 'Split' })).toBeInTheDocument();
    expect(within(container.querySelector('.sb-an-frame__footer')).getByRole('link', { name: t('analytics.chart.openHistory') })).toBeInTheDocument();
    fireEvent.click(toggle);
    expect(within(actions).getByRole('button', { name: t('analytics.chart.hideTable') })).toHaveAttribute('aria-expanded', 'true');
    expect(container.querySelector('.sb-an-frame__table')).not.toBeNull();
  });

  it('shows the partial-window note on the chart outside the Analytics page', () => {
    frame({ state: { partial: true } });
    expect(screen.getByText(t('analytics.empty.partial'))).toBeInTheDocument();
  });

  it('reports a partial window to the page instead of repeating the note on the chart', () => {
    const reportPartial = vi.fn();
    frame({ state: { partial: true } }, { params: parseAnalyticsParams(''), window: { fromMs: 0, toMs: 1 }, reportPartial });
    expect(screen.queryByText(t('analytics.empty.partial'))).toBeNull();
    expect(reportPartial).toHaveBeenCalled();
  });

  it('puts a "More on" link to the detail view in the footer', () => {
    const { container } = frame({ more: { href: '/dashboard/analytics/errors?range=day', label: 'More on Errors', tip: 'Open Errors' } });
    const link = within(container.querySelector('.sb-an-frame__footer')).getByRole('link', { name: 'More on Errors' });
    expect(link).toHaveAttribute('href', '/dashboard/analytics/errors?range=day');
    expect(link).toHaveClass('sb-an-frame__more');
  });

  it('marks an empty chart compact and leaves out its data actions and history link', () => {
    const { container } = frame({ state: { empty: true } });
    expect(container.querySelector('figure')).toHaveClass('sb-an-frame--empty');
    expect(screen.queryByRole('button', { name: t('analytics.chart.showTable') })).toBeNull();
    expect(screen.queryByRole('link', { name: t('analytics.chart.openHistory') })).toBeNull();
  });
});

describe('view selector groups', () => {
  it('holds every view exactly once, in the routed order, with a label in each group', () => {
    const grouped = ANALYTICS_VIEW_GROUPS.flatMap((group) => group.views);
    expect(grouped).toEqual([...HISTORY_TABS, ...CHART_VIEWS]);
    for (const group of ANALYTICS_VIEW_GROUPS) expect(i18n.exists(`analytics.viewGroups.${group.key}`)).toBe(true);
  });
});

describe('KPI row', () => {
  it('shows one row of at most six tiles on every view but TCP, which has two even rows of four', () => {
    for (const view of CHART_VIEWS) expect(VIEW_KPIS[view].tiles.length).toBeLessThanOrEqual(view === 'tcp' ? 8 : 6);
  });

  it('fills every row: one row up to six tiles, even rows past that', () => {
    expect(kpiColumns(6)).toEqual({ '--sb-an-kpi-cols-wide': 6, '--sb-an-kpi-cols-medium': 3 });
    expect(kpiColumns(5)).toEqual({ '--sb-an-kpi-cols-wide': 5, '--sb-an-kpi-cols-medium': 3 });
    expect(kpiColumns(4)).toEqual({ '--sb-an-kpi-cols-wide': 4, '--sb-an-kpi-cols-medium': 4 });
    expect(kpiColumns(8)).toEqual({ '--sb-an-kpi-cols-wide': 4, '--sb-an-kpi-cols-medium': 4 });
  });
});

describe('toolbar controls per view', () => {
  const toolbar = (hidden) =>
    render(
      <AnalyticsToolbar hidden={hidden} params={parseAnalyticsParams('')} catalog={null} onRange={vi.fn()} onFilter={vi.fn()} onClearFilters={vi.fn()} onRefresh={vi.fn()} onAutoRefresh={vi.fn()} />
    );

  it('leaves out the TCP endpoint filter on the HTTP-only views', () => {
    toolbar(VIEW_HIDDEN_CONTROLS.errors);
    expect(screen.queryByLabelText(t('analytics.filters.tcpEndpoint'))).toBeNull();
    expect(screen.getByLabelText(t('analytics.filters.endpoint'))).toBeInTheDocument();
  });

  it('leaves out the HTTP endpoint filter on the TCP view', () => {
    toolbar(VIEW_HIDDEN_CONTROLS.tcp);
    expect(screen.queryByLabelText(t('analytics.filters.endpoint'))).toBeNull();
    expect(screen.getByLabelText(t('analytics.filters.tcpEndpoint'))).toBeInTheDocument();
  });

  it('on Live, keeps only the listener filter and says why the range is gone', () => {
    toolbar(VIEW_HIDDEN_CONTROLS.live);
    expect(screen.getByText(t('analytics.toolbar.liveNote'))).toBeInTheDocument();
    expect(screen.queryByRole('radiogroup', { name: t('analytics.toolbar.range') })).toBeNull();
    for (const key of FILTER_KEYS) {
      if (key === 'listener') expect(screen.getByLabelText(t(`analytics.filters.${key}`))).toBeInTheDocument();
      else expect(screen.queryByLabelText(t(`analytics.filters.${key}`))).toBeNull();
    }
  });
});

describe('full-width cards', () => {
  const ANALYTICS_DIR = resolve(process.cwd(), 'src/components/analytics');
  const css = [
    ...readdirSync(ANALYTICS_DIR).filter((name) => name.endsWith('.css')).map((name) => resolve(ANALYTICS_DIR, name)),
    ...readdirSync(resolve(ANALYTICS_DIR, 'panels')).filter((name) => name.endsWith('.css')).map((name) => resolve(ANALYTICS_DIR, 'panels', name)),
  ].map((file) => readFileSync(file, 'utf8'));

  afterEach(() => localStorage.clear());

  it('leaves no two-column card grid in the stylesheets', () => {
    for (const text of css) {
      expect(text).not.toMatch(/\.sb-an-grid--two|\.sb-an-conn-grid|\.sb-an-grid2/);
    }
    const grid = css.join('\n').match(/\.sb-an-grid \{[^}]*\}/)[0];
    expect(grid).toContain('grid-template-columns: minmax(0, 1fr);');
  });

  it('caps the width of ranked bar lists so each value stays near its bar', () => {
    const text = css.join('\n');
    for (const list of ['.sb-an-bars', '.sb-an-sharebars', '.sb-an-conn-bars']) {
      expect(text.match(new RegExp(`\\${list} \\{[^}]*\\}`))[0]).toContain('max-width: 64rem;');
    }
  });

  it.each(CHART_VIEWS)('renders the %s view with every card in the one-column grid', async (view) => {
    localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
    mocks.auth.apiClient = new ApiClient('http://gw.test:8000', 'tok');
    const { container } = render(
      <MemoryRouter initialEntries={[`/dashboard/analytics/${view}?range=hour`]}>
        <Routes>
          <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
        </Routes>
      </MemoryRouter>
    );
    await screen.findAllByRole('figure');
    expect(container.querySelectorAll('.sb-an-grid--two, .sb-an-conn-grid, .sb-an-conn-grid__wide, .sb-an-grid2')).toHaveLength(0);
    // Every card sits in a one-column grid or a section of the view, never in a row of its own making.
    for (const figure of container.querySelectorAll('.sb-an-view figure.sb-an-frame')) {
      expect(figure.closest('.sb-an-grid, .sb-an-group')).not.toBeNull();
    }
  });
});
