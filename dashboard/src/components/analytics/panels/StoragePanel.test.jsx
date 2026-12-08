// AN-70 Storage on the Instances view: from the analytics mock and from recorded `GET /analytics/storage` answers
// (SQLite with free disk, PostgreSQL with nulls and an unbounded history), the tips' links to their settings, the
// growth chart from the DatabaseBytes gauge, and the "Editing a setting" formulas the Settings page uses.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import i18n from '../../../i18n';

const mocks = vi.hoisted(() => ({
  auth: { apiClient: null, serverUrl: 'http://gw.test:8000', isAdmin: true },
  app: { showSuccess: vi.fn(), showError: vi.fn() },
}));

vi.mock('../../../context/AuthContext', () => ({ useAuth: () => mocks.auth }));
vi.mock('../../../context/AppContext', () => ({ useApp: () => mocks.app }));

import AnalyticsView from '../../views/AnalyticsView';
import { ANALYTICS_MOCK_KEY, ApiClient, keysToCamelCase } from '../../../utils/api';
import { analyticsMockResponse } from '../../../utils/analyticsMock';
import { VIEW_PANELS } from './index';
import { historyProjection, settingAnchor, storageEffect, storageWarnings, tipHref } from '../../../utils/storage';
import { formatBytes } from '../../../i18n/formatters';

const t = (key, opts) => i18n.t(key, opts);
const fixture = (name) => JSON.parse(readFileSync(resolve(process.cwd(), `src/test/fixtures/analytics/storage/${name}.json`), 'utf8'));
const camel = (name) => keysToCamelCase(fixture(name));
const bytes = (value) => formatBytes(value, 'en');

function renderInstances() {
  return render(
    <MemoryRouter initialEntries={['/dashboard/analytics/instances']}>
      <Routes>
        <Route path="/dashboard/analytics/:view" element={<AnalyticsView />} />
      </Routes>
    </MemoryRouter>
  );
}

/** A client on the analytics mock whose storage route answers `body` (PascalCase) when given. */
function client(body = null) {
  const c = new ApiClient('http://gw.test:8000', 'tok');
  vi.spyOn(c, 'getAnalyticsGauges');
  if (body) vi.spyOn(c, 'getAnalyticsStorage').mockResolvedValue(keysToCamelCase(body));
  else vi.spyOn(c, 'getAnalyticsStorage');
  vi.spyOn(c, 'enumerateOriginsHealth').mockResolvedValue({ objects: [], totalRecords: 0 });
  return c;
}

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem(ANALYTICS_MOCK_KEY, 'populated');
});

afterEach(() => localStorage.clear());

describe('AN-70 Storage panel', () => {
  it('is part of the Instances view', () => {
    expect(VIEW_PANELS.instances).toBeTruthy();
  });

  it('renders the size by table group, tiers, and tips from the mock', async () => {
    mocks.auth.apiClient = client();
    renderInstances();
    const size = await screen.findByRole('figure', { name: t('storage.size.title') });
    await within(size).findByText(t('storage.groups.AnalyticsRollups'));
    const mock = keysToCamelCase(analyticsMockResponse({ path: '/analytics/storage' }).body);
    expect(within(size).getByText(bytes(mock.databaseBytes))).toBeInTheDocument();
    for (const group of mock.groups) expect(within(size).getByText(t(`storage.groups.${group.group}`))).toBeInTheDocument();
    expect(within(size).getByText(t('storage.estimated'))).toBeInTheDocument();
    expect(within(size).getByRole('list', { name: t('storage.size.barsLabel') })).toBeInTheDocument();

    const tiers = screen.getByRole('figure', { name: t('storage.tiersTitle') });
    expect(within(tiers).getAllByRole('row')).toHaveLength(5);

    const tips = screen.getByRole('figure', { name: t('storage.tips.title') });
    const items = within(tips).getAllByRole('listitem');
    expect(items).toHaveLength(mock.tips.length);
    expect(within(items[0]).getByText(t(`storage.tips.names.${mock.tips[0].tip}`))).toBeInTheDocument();
    expect(mocks.auth.apiClient.getAnalyticsStorage).toHaveBeenCalled();
  });

  it('draws the database size over time from the DatabaseBytes gauge', async () => {
    mocks.auth.apiClient = client();
    renderInstances();
    const growth = await screen.findByRole('figure', { name: t('storage.growth.title') });
    await waitFor(() => expect(within(growth).getAllByTestId('analytics-bucket').length).toBeGreaterThan(0));
    const calls = mocks.auth.apiClient.getAnalyticsGauges.mock.calls.map((call) => call[0]);
    expect(calls).toEqual(expect.arrayContaining([expect.objectContaining({ metric: 'DatabaseBytes' })]));
  });

  it('renders the recorded SQLite answer with free disk and links each tip to its setting', async () => {
    const body = fixture('storage-sqlite');
    mocks.auth.apiClient = client(body);
    renderInstances();
    const size = await screen.findByRole('figure', { name: t('storage.size.title') });
    await within(size).findByText(t('storage.stats.free'));
    expect(within(size).getByText(t('storage.stats.freeOf', { free: bytes(body.FreeDiskBytes), disk: bytes(body.DiskBytes) }))).toBeInTheDocument();
    expect(within(size).getByText(t('storage.stats.unused'))).toBeInTheDocument();

    const tips = screen.getByRole('figure', { name: t('storage.tips.title') });
    const capture = within(tips).getByRole('link', { name: t('storage.tips.openLabel', { name: t('storage.tips.names.CaptureClients') }) });
    expect(capture).toHaveAttribute('href', `/dashboard/settings#${settingAnchor('analytics.captureClients')}`);
    const sampling = within(tips).getByRole('link', { name: t('storage.tips.openLabel', { name: t('storage.tips.names.RequestHistorySampleRate') }) });
    expect(sampling).toHaveAttribute('href', '/dashboard/endpoints');
    expect(within(tips).getByText(t('storage.tips.change', { setting: 'Analytics.CaptureClients', from: 'true', to: 'false' }))).toBeInTheDocument();
  });

  it('renders the recorded PostgreSQL answer: no free disk or free pages, exact sizes, unbounded warning', async () => {
    const body = fixture('storage-postgres');
    mocks.auth.apiClient = client(body);
    renderInstances();
    const size = await screen.findByRole('figure', { name: t('storage.size.title') });
    await within(size).findByText(t('storage.groups.ManagementHistory'));
    expect(within(size).queryByText(t('storage.stats.free'))).toBeNull();
    expect(within(size).queryByText(t('storage.stats.unused'))).toBeNull();
    expect(within(size).queryByText(t('storage.estimated'))).toBeNull();
    expect(within(size).getByRole('alert')).toHaveTextContent(t('storage.warnings.UnboundedGrowth'));
  });

  it('shows a full disk warning', async () => {
    const body = fixture('storage-full-disk');
    mocks.auth.apiClient = client(body);
    renderInstances();
    const size = await screen.findByRole('figure', { name: t('storage.size.title') });
    const alert = await within(size).findByRole('alert');
    expect(alert).toHaveTextContent(t('storage.warnings.ProjectedExceedsFreeDisk', { growth: bytes(body.ProjectedBytes - body.DatabaseBytes), free: bytes(body.FreeDiskBytes) }));
  });

  it('says the route is unavailable on an older server', async () => {
    mocks.auth.apiClient = client();
    mocks.auth.apiClient.getAnalyticsStorage.mockRejectedValue(Object.assign(new Error('Not found'), { status: 404 }));
    renderInstances();
    const size = await screen.findByRole('figure', { name: t('storage.size.title') });
    expect(await within(size).findByText(t('analytics.empty.unavailableTitle'))).toBeInTheDocument();
  });
});

describe('storage helpers', () => {
  const sqlite = camel('storage-sqlite');

  it('links tips to the setting field, and the sampling tip to the endpoints', () => {
    expect(tipHref({ tip: 'MinuteRetentionHours' })).toBe('/dashboard/settings#setting-analytics-minuteRetentionHours');
    expect(tipHref({ tip: 'ManagementHistoryRetentionDays' })).toBe('/dashboard/settings#setting-managementHistory-retentionDays');
    expect(tipHref({ tip: 'RequestHistorySampleRate' })).toBe('/dashboard/endpoints');
  });

  it('keeps only the warnings it knows', () => {
    expect(storageWarnings({ warnings: ['UnboundedGrowth', 'SomethingNew'] })).toEqual(['UnboundedGrowth']);
    expect(storageWarnings(null)).toEqual([]);
  });

  it('computes a tier retention change from BytesPerBucket', () => {
    const minute = sqlite.tiers.find((tier) => tier.bucketMinutes === 1);
    const effect = storageEffect(sqlite, 'analytics.minuteRetentionHours', 13);
    expect(effect.delta).toBe(Math.round(minute.bytesPerBucket * (13 - 26) * 60));
    expect(effect.current).toBe(minute.bytes);
    expect(storageEffect(sqlite, 'analytics.minuteRetentionHours', 26).delta).toBe(0);
    const hour = sqlite.tiers.find((tier) => tier.bucketMinutes === 60);
    expect(storageEffect(sqlite, 'analytics.hourRetentionDays', 70).delta).toBe(Math.round((hour.bytesPerBucket * (70 * 24 - 840) * 60) / 60));
  });

  it('matches the server tip for a tier retention', () => {
    const tip = sqlite.tips.find((entry) => entry.tip === 'MinuteRetentionHours');
    expect(-storageEffect(sqlite, 'analytics.minuteRetentionHours', Number(tip.suggestedValue)).delta).toBe(tip.savingsBytes);
  });

  it('computes a history retention change with the row cap and unbounded retention', () => {
    const history = sqlite.groups.find((group) => group.group === 'RequestHistory');
    // 18,000 rows a day for 3 days is under the 100,000 row cap.
    expect(storageEffect(sqlite, 'requestHistory.retentionDays', 3).delta).toBe(Math.round(history.growthBytesPerDay * 3 - history.projectedBytes));
    // 30 days would pass the cap, so the cap holds.
    expect(historyProjection(history, 30).bytes).toBe(history.maxRows * history.bytesPerRow);
    expect(storageEffect(sqlite, 'requestHistory.retentionDays', 0).unbounded).toBe(false);
    const tcp = storageEffect(sqlite, 'tcpSessionHistory.retentionDays', 0);
    expect(tcp.unbounded).toBe(true);
    expect(tcp.delta).toBeNull();
  });

  it('uses the CaptureClients tip for turning capture off, and gives no estimate for turning it on', () => {
    const tip = sqlite.tips.find((entry) => entry.tip === 'CaptureClients');
    expect(storageEffect(sqlite, 'analytics.captureClients', false).delta).toBe(-tip.savingsBytes);
    expect(storageEffect(sqlite, 'analytics.captureClients', true).delta).toBe(0);
    expect(storageEffect({ ...sqlite, captureClients: false }, 'analytics.captureClients', true).delta).toBeNull();
  });

  it('scales the series groups for a MaxSeries below the active series', () => {
    const storage = { ...sqlite, activeSeries: 400 };
    const series = ['AnalyticsRollups', 'SetupRollups', 'Counters', 'DimensionCounts'];
    const projected = sqlite.groups.filter((group) => series.includes(group.group)).reduce((sum, group) => sum + group.projectedBytes, 0);
    expect(storageEffect(storage, 'analytics.maxSeries', 200).delta).toBe(-Math.round(projected / 2));
    expect(storageEffect(storage, 'analytics.maxSeries', 2000).delta).toBe(0);
  });

  it('has no effect for other settings or without a response', () => {
    expect(storageEffect(sqlite, 'analytics.flushIntervalSeconds', 5)).toBeNull();
    expect(storageEffect(null, 'analytics.minuteRetentionHours', 5)).toBeNull();
  });
});
