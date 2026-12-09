#!/usr/bin/env node
// Visual QA for the dashboard (DASHBOARD_STYLE_AND_USABILITY.md, Mandatory Visual QA).
//
//   npm run qa:visual                       # every page, 1280/768/390 px, light and dark
//   npm run qa:visual -- --pages origins    # a subset (comma-separated page names)
//   npm run qa:visual -- --themes dark      # one theme (light, dark)
//   npm run qa:visual -- --widths 1280,390  # a subset of the viewport widths
//   QA_PORT=19199 npm run qa:visual         # another port (default 5199)
//
// Builds the dashboard into qa/dist and serves it with `vite preview` on 127.0.0.1 (a production build is a
// handful of files; the dev server's hundreds of module requests per page exhaust local ports over a full run),
// serves the management API from mocked fixtures (no Switchboard
// server needed), and drives Chromium through Playwright. Screenshots go to qa/<theme>-<width>-<page>.png and
// a summary of automatic checks to qa/report.json. The qa/ folder is gitignored.
//
// Automatic checks per screenshot: no horizontal scrolling of the page body, the table toolbar above the
// table, and no clipped text in buttons, badges, and the pager (scrollWidth larger than clientWidth).
// Read the screenshots too: the checks catch overflow, not every layout problem.

import { mkdirSync, writeFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { build, preview } from 'vite';
import { chromium } from '@playwright/test';
import { analyticsMockResponse, isAnalyticsPath } from '../src/utils/analyticsMock.js';
import { CHART_VIEWS } from '../src/utils/analytics.js';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const OUT = join(ROOT, 'qa');
const PORT = Number(process.env.QA_PORT) || 5199;
const API_ORIGIN = `http://127.0.0.1:${PORT}`;
const VIEWPORTS = [
  { width: 1280, height: 800 },
  { width: 768, height: 1024 },
  { width: 390, height: 844 },
];
const THEMES = ['light', 'dark'];

// ---------------------------------------------------------------------------------------------------------
// Fixtures. The real API answers in PascalCase; the client camelCases every response, so camelCase here is
// equivalent and easier to read.
const now = Date.now();
const iso = (msAgo) => new Date(now - msAgo).toISOString();

const origins = Array.from({ length: 37 }, (_, i) => ({
  guid: `00000000-0000-0000-0000-${String(i + 1).padStart(12, '0')}`,
  identifier: `origin-${i + 1}`,
  name: i % 5 === 0 ? `Primary backend pool member number ${i + 1}` : `Origin ${i + 1}`,
  hostname: `10.0.${Math.floor(i / 10)}.${i + 10}`,
  port: 8000 + i,
  ssl: i % 3 === 0,
  type: i % 7 === 0 ? 'Tcp' : 'Http',
  healthFrom: i > 0 && i % 6 === 0 ? 'origin-1' : null,
  maxParallelRequests: 10,
  createdUtc: iso(i * 3600000),
}));

const originHealth = origins.map((o, i) => ({
  guid: o.guid,
  identifier: o.identifier,
  isHealthy: i % 4 !== 1,
  draining: i === 2,
  healthFrom: o.healthFrom,
  history: Array.from({ length: 10 }, (_, j) => ({ success: (i + j) % 5 !== 0, timestampUtc: iso(j * 10000) })),
  // AN-58: two origins expanded from DNS, with their live instances.
  ...(i === 3 || i === 8
    ? { hostname: `pool-${i}.internal`, instanceCount: i === 3 ? 3 : 2, instances: Array.from({ length: i === 3 ? 3 : 2 }, (_, j) => ({ isHealthy: j !== 2 })) }
    : {}),
}));

// AN-52: the Management API usage breakdown by route group or principal.
function managementBreakdown(url) {
  const principal = url.searchParams.get('groupBy') === 'principal';
  const rows = principal
    ? [
        { key: 'deploy-bot', total: 412, success: 409, failure: 3, avgDurationMs: 4.1, lastUtc: iso(60000) },
        { key: 'admin', total: 128, success: 120, failure: 8, avgDurationMs: 6.3, lastUtc: iso(120000) },
        { key: 'audit-readonly-credential-with-a-long-name', total: 64, success: 40, failure: 24, avgDurationMs: 2.2, lastUtc: iso(300000) },
        { key: '(none)', total: 9, success: 0, failure: 9, avgDurationMs: 0.8, lastUtc: iso(400000) },
      ]
    : [
        { key: 'origins', total: 301, success: 298, failure: 3, avgDurationMs: 3.9, lastUtc: iso(60000) },
        { key: 'endpoints', total: 140, success: 139, failure: 1, avgDurationMs: 4.4, lastUtc: iso(90000) },
        { key: 'login', total: 52, success: 40, failure: 12, avgDurationMs: 48.2, lastUtc: iso(120000) },
        { key: 'tcp-endpoints', total: 41, success: 41, failure: 0, avgDurationMs: 3.1, lastUtc: iso(200000) },
        { key: '(unmatched)', total: 9, success: 0, failure: 9, avgDurationMs: 0.8, lastUtc: iso(400000) },
        { key: '(other)', total: 70, success: 52, failure: 18, avgDurationMs: 5.5, lastUtc: iso(500000) },
      ];
  const total = rows.reduce((sum, row) => sum + row.total, 0);
  const failed = rows.reduce((sum, row) => sum + row.failure, 0);
  return { groupBy: principal ? 'principal' : 'routeGroup', totalRequests: total, failedRequests: failed, distinctPrincipals: 3, rows };
}

const endpoints = Array.from({ length: 12 }, (_, i) => ({
  guid: `10000000-0000-0000-0000-${String(i + 1).padStart(12, '0')}`,
  identifier: `api-${i + 1}`,
  name: i === 0 ? 'Public storefront API with a long display name' : `API ${i + 1}`,
  loadBalancingMode: i % 2 ? 'RoundRobin' : 'Weighted',
  createdUtc: iso(i * 7200000),
}));

const routes = [
  { id: 1, endpointIdentifier: 'api-1', httpMethod: 'GET', urlPattern: '/api/products/{id}', requiresAuthentication: false },
  { id: 2, endpointIdentifier: 'api-1', httpMethod: 'POST', urlPattern: '/api/orders', requiresAuthentication: true },
  { id: 3, endpointIdentifier: 'api-1', httpMethod: 'GET', urlPattern: '/static/{*rest}', requiresAuthentication: false },
];

const mappings = [
  { id: 11, endpointIdentifier: 'api-1', originIdentifier: 'origin-1', weight: 100, priority: 0 },
  { id: 12, endpointIdentifier: 'api-1', originIdentifier: 'origin-2', weight: 0, priority: 1, canaryHeader: 'x-canary', canaryValue: 'on' },
];

const rewrites = [
  { id: 1, endpointIdentifier: 'api-1', httpMethod: 'GET', sourcePattern: '/v1/{*rest}', targetPattern: '/api/{rest}', sortOrder: 0, createdUtc: iso(86400000) },
  { id: 2, endpointIdentifier: null, httpMethod: null, sourcePattern: '/legacy', targetPattern: '/', sortOrder: 10, createdUtc: iso(172800000) },
];

const users = [
  { guid: 'u-1', username: 'admin', email: 'admin@switchboard', firstName: 'Ada', lastName: 'Admin', isAdmin: true, active: true, createdUtc: iso(9e8) },
  { guid: 'u-2', username: 'operator-with-a-very-long-username', email: 'ops@example.com', isAdmin: false, active: false, createdUtc: iso(5e8) },
];

const credentials = [
  { guid: 'c-1', name: 'CI deploy key', userGuid: 'u-1', bearerToken: '****************', active: true, isReadOnly: false, createdUtc: iso(4e8) },
  { guid: 'c-2', name: 'Read-only dashboards', userGuid: 'u-2', bearerToken: '****************', active: true, isReadOnly: true, createdUtc: iso(3e8) },
];

const headers = ['X-Debug-Token', 'X-Internal-User'].map((h, i) => ({ id: i + 1, headerName: h, createdUtc: iso(i * 1e7) }));

const listeners = [
  { id: 'web', type: 'Http', address: '0.0.0.0', port: 8000, tls: false, bound: true, endpointCount: 12, inFlight: 3, source: 'SettingsFile' },
  { id: 'web-tls', type: 'Http', address: '0.0.0.0', port: 8443, tls: true, bound: true, endpointCount: 4, inFlight: 0, source: 'SettingsFile' },
  { id: 'redis', type: 'Tcp', address: '0.0.0.0', port: 6379, tls: false, bound: false, endpointCount: 0, inFlight: 0, source: 'SettingsFile' },
];

const history = Array.from({ length: 64 }, (_, i) => ({
  requestId: `req-${i + 1}`,
  timestampUtc: iso(i * 61000),
  httpMethod: ['GET', 'POST', 'PUT', 'DELETE'][i % 4],
  requestPath: i % 9 === 0 ? '/api/products/12345/reviews/with/a/long/path/segment' : `/api/products/${i}`,
  queryString: i % 5 === 0 ? '?page=2' : '',
  statusCode: [200, 201, 404, 503][i % 4],
  durationMs: 12 + i * 7,
  clientIp: `10.1.0.${i}`,
  endpointIdentifier: 'api-1',
  originIdentifier: 'origin-1',
  listenerId: 'web',
}));

const settings = {
  logging: { minimumSeverity: 1 },
  database: { type: 'Sqlite', filename: 'switchboard.db' },
  management: { hostname: '*', port: 9000, ssl: { enable: false, mutuallyAuthenticate: false } },
  listeners: {
    http: [
      { id: 'web', hostname: '*', port: 8000, ssl: { enable: false } },
      { id: 'web-tls', hostname: '*', port: 8443, ssl: { enable: true, pfxCertificateFile: '/certs/gateway.pfx', pfxCertificatePassword: '********' } },
    ],
    tcp: [{ id: 'redis', ipAddress: '0.0.0.0', port: 6379, maxConnections: 0 }],
  },
  shutdown: { readinessGraceMs: 10000, drainTimeoutMs: 30000 },
  requestHistory: { enable: true, retentionDays: 7 },
  tcpSessionHistory: { enable: true, retentionDays: 0 },
  managementHistory: { enable: true, retentionDays: 30 },
  analytics: { enable: true, flushIntervalSeconds: 15, sampleIntervalSeconds: 60, minuteRetentionHours: 26, quarterHourRetentionDays: 8, hourRetentionDays: 35, sixHourRetentionDays: 90, maxSeries: 2000, slowRequestRetentionDays: 7, captureClients: true },
  openApi: { enable: true },
  telemetry: { enable: false, otlp: {} },
  forwarding: { trustedProxies: [] },
  cors: { enabled: false, allowedOrigins: [], allowedMethods: ['GET'], allowedHeaders: ['*'], exposedHeaders: [] },
  errorResponses: [],
  restartRequiredSettings: ['Management.Hostname', 'Management.Port', 'Listeners'],
  runtimeEditableSettings: ['Forwarding', 'Cors', 'ErrorResponses', 'Shutdown'],
};

function enumeration(list, url) {
  const q = url.searchParams;
  const max = Math.min(1000, Number(q.get('maxResults') || 100));
  const skip = Number(q.get('skip') || 0);
  const search = (q.get('search') || '').toLowerCase();
  const rows = search ? list.filter((r) => JSON.stringify(r).toLowerCase().includes(search)) : list;
  const objects = rows.slice(skip, skip + max);
  return {
    success: true,
    maxResults: max,
    skip,
    continuationToken: null,
    endOfResults: skip + objects.length >= rows.length,
    totalRecords: rows.length,
    recordsRemaining: Math.max(0, rows.length - skip - objects.length),
    totalMs: 1,
    objects,
  };
}

// state: 'populated' (default), 'empty' (every collection empty), 'error' (every collection 500).
function api(path, url, state) {
  const collections = {
    '/origins': origins,
    '/origins/health': originHealth,
    '/endpoints': endpoints,
    '/routes': routes,
    '/mappings': mappings,
    '/rewrites': rewrites,
    '/users': users,
    '/credentials': credentials,
    '/headers': headers,
    '/listeners': listeners,
    '/history': history,
    '/management-history': [],
  };
  if (collections[path]) {
    if (state === 'error') return { status: 500, body: { error: 'InternalError', message: 'Mocked failure for visual QA' } };
    return { status: 200, body: enumeration(state === 'empty' ? [] : collections[path], url) };
  }
  // What renaming a listener updates (L4.4c): two endpoints for web, nothing for the others.
  const references = /^\/listeners\/([^/]+)\/references$/.exec(path);
  if (references) {
    const id = decodeURIComponent(references[1]);
    return {
      status: 200,
      body: {
        listenerId: id,
        endpoints: id === 'web' ? ['api-1', 'api-2'] : [],
        tcpEndpoints: id === 'redis' ? ['cache'] : [],
        settingsFileEndpoints: [],
        settingsFileTcpEndpoints: [],
      },
    };
  }
  switch (path) {
    case '/health':
      return { status: 200, body: { status: 'Healthy', version: '7.1.0', uptime: '1.02:03:04' } };
    case '/me':
      return { status: 200, body: { username: 'admin', email: 'admin@switchboard', isAdmin: true } };
    case '/settings':
      return { status: 200, body: settings };
    case '/instance':
      return { status: 200, body: { state: 'Ready', ready: true, drained: false, changedUtc: iso(3600000) } };
    case '/history/stats':
      return { status: 200, body: { totalRecords: history.length, successCount: 32, failureCount: 32 } };
    case '/history/timeseries':
    case '/management-history/timeseries':
      return { status: 200, body: { buckets: [] } };
    case '/management-history/breakdown':
      return { status: 200, body: state === 'empty' ? { totalRequests: 0, failedRequests: 0, rows: [] } : managementBreakdown(url) };
    case '/management-history/stats':
      return { status: 200, body: { totalRequests: 0, failedRequests: 0, successRate: 100 } };
    case '/cache':
      return { status: 200, body: { enabled: false, endpoints: [] } };
    case '/acme':
      return { status: 200, body: { enabled: false } };
    case '/openapi.json':
      return {
        status: 200,
        body: {
          openapi: '3.0.1',
          info: { title: 'Switchboard Management API', version: '7.1.0' },
          paths: { '/_sb/v1.0/origins': { get: { tags: ['Origins'], summary: 'List origins', responses: { 200: { description: 'OK' } } } } },
        },
      };
    default:
      return { status: 404, body: { error: 'NotFound', message: `No mock for ${path}` } };
  }
}

// ---------------------------------------------------------------------------------------------------------
// Pages and interactions. Each step returns after the page settles.
const settle = (page) => page.waitForTimeout(350);

// Row menus close when anything scrolls, so bring the kebab into view before clicking it.
async function openRowMenu(page) {
  const kebab = page.getByRole('button', { name: /Actions for/ }).first();
  await kebab.scrollIntoViewIfNeeded();
  await settle(page);
  await kebab.click();
}

// The visible styled tooltip must sit wholly inside the viewport.
async function assertTooltipInViewport(page) {
  const box = await page.getByRole('tooltip').boundingBox();
  const viewport = page.viewportSize();
  if (!box || box.x < 0 || box.y < 0 || box.x + box.width > viewport.width || box.y + box.height > viewport.height) {
    throw new Error(`tooltip outside the viewport: ${JSON.stringify(box)}`);
  }
}

const PAGES = [
  { name: 'overview', path: '/dashboard' },
  { name: 'origins', path: '/dashboard/origins', table: true },
  {
    name: 'origins-columns',
    path: '/dashboard/origins',
    act: async (page) => page.getByRole('button', { name: /Columns/ }).click(),
  },
  {
    name: 'origins-row-menu',
    path: '/dashboard/origins',
    act: openRowMenu,
  },
  {
    name: 'origins-delete-confirm',
    path: '/dashboard/origins',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'Delete' }).click();
    },
  },
  {
    name: 'origins-health-from-picker',
    path: '/dashboard/origins',
    act: async (page) => {
      await page.getByText('Origin 2', { exact: true }).click();
      const picker = page.getByRole('combobox', { name: 'Health from' });
      await picker.scrollIntoViewIfNeeded();
      await picker.click();
    },
  },
  // The first fixture origin is a Tcp origin (with Ssl set, which the TCP form and list leave out).
  {
    name: 'origins-tcp-form',
    path: '/dashboard/origins',
    act: async (page) => {
      await page.getByText('Primary backend pool member number 1', { exact: true }).click();
      await page.getByLabel('Max connections').waitFor();
    },
  },
  {
    name: 'origins-tcp-form-health',
    path: '/dashboard/origins',
    act: async (page) => {
      await page.getByText('Primary backend pool member number 1', { exact: true }).click();
      await page.getByLabel('Connect timeout (ms)').scrollIntoViewIfNeeded();
    },
  },
  {
    name: 'origins-type-switch',
    path: '/dashboard/origins',
    act: async (page) => {
      // Origin 4 is an HTTP origin with Ssl on, so switching it to Tcp shows the reset note.
      await page.getByText('Origin 4', { exact: true }).click();
      await page.getByLabel('Type').selectOption('Tcp');
      await page.getByText(/Switching to TCP turned off/).scrollIntoViewIfNeeded();
    },
  },
  {
    name: 'origins-tcp-view',
    path: '/dashboard/origins',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
    },
  },
  {
    // The Analytics tab of an origin's detail view (AN-13).
    name: 'origins-analytics-tab',
    path: '/dashboard/origins',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
      await page.getByRole('radio', { name: 'Analytics', exact: true }).click();
    },
  },
  { name: 'origins-empty', path: '/dashboard/origins', state: 'empty' },
  { name: 'origins-error', path: '/dashboard/origins', state: 'error' },
  { name: 'endpoints', path: '/dashboard/endpoints', table: true },
  {
    name: 'endpoint-mappings',
    path: '/dashboard/endpoints',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
      await page.getByRole('radio', { name: /Origin Servers/ }).click();
    },
  },
  {
    // The mapped origins table below the attach form, with a long origin name in the Name column.
    name: 'endpoint-mappings-table',
    path: '/dashboard/endpoints',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
      await page.getByRole('radio', { name: /Origin Servers/ }).click();
      await settle(page);
      await page.locator('.ep-tabpanel .sb-dt').scrollIntoViewIfNeeded();
    },
  },
  {
    name: 'endpoint-origin-picker',
    path: '/dashboard/endpoints',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
      await page.getByRole('radio', { name: /Origin Servers/ }).click();
      await page.getByRole('combobox', { name: /Select an origin server/ }).click();
    },
  },
  {
    // The Analytics tab of an endpoint's detail view (AN-12).
    name: 'endpoint-analytics-tab',
    path: '/dashboard/endpoints',
    act: async (page) => {
      await openRowMenu(page);
      await page.getByRole('menuitem', { name: 'View', exact: true }).click();
      await page.getByRole('radio', { name: 'Analytics', exact: true }).click();
    },
  },
  { name: 'listeners', path: '/dashboard/listeners', table: true },
  {
    // The Analytics tab of an HTTP and a TCP listener's detail view (AN-27).
    name: 'listeners-analytics-tab',
    path: '/dashboard/listeners',
    act: async (page) => {
      await page.getByRole('cell', { name: 'web', exact: true }).click();
      await page.getByRole('radio', { name: 'Analytics', exact: true }).click();
    },
  },
  {
    name: 'listeners-tcp-analytics-tab',
    path: '/dashboard/listeners',
    act: async (page) => {
      await page.getByRole('cell', { name: 'redis', exact: true }).click();
      await page.getByRole('radio', { name: 'Analytics', exact: true }).click();
    },
  },
  { name: 'rewrites', path: '/dashboard/rewrites', table: true },
  // Analytics (F6): Request History is its first tab, reached here through the old address's redirect; every
  // chart view runs on the analytics mock (PascalCase answers, camelCased by the real client).
  { name: 'analytics-requests', path: '/dashboard/history', table: true },
  { name: 'analytics-management', path: '/dashboard/management-history', table: true },
  ...CHART_VIEWS.map((view) => ({ name: `analytics-${view}`, path: `/dashboard/analytics/${view}` })),
  { name: 'analytics-filtered', path: '/dashboard/analytics/latency?range=week&listener=web&protocol=Http2&statusClass=ServerError&pct=p999' },
  { name: 'analytics-window', path: `/dashboard/analytics/traffic?from=${iso(3 * 3600000)}&to=${iso(3600000)}` },
  {
    name: 'analytics-view-menu',
    path: '/dashboard/analytics/traffic',
    act: async (page) => page.getByRole('button', { name: 'Share this view' }).click(),
  },
  {
    // Every chart's share menu: Copy CSV, Copy PNG, Download CSV, Download PNG.
    name: 'analytics-chart-share-menu',
    path: '/dashboard/analytics/traffic',
    act: async (page) => page.getByRole('button', { name: /^Share chart: / }).first().click(),
  },
  {
    // The styled tooltip of an icon-only button (a chart's share button), hovered: above the button, inside the
    // viewport, in the theme's colors. Fails when the tooltip does not show or spills out of the viewport.
    name: 'analytics-chart-share-tooltip',
    path: '/dashboard/analytics/traffic',
    widths: [1280, 390],
    act: async (page) => {
      const share = page.getByRole('button', { name: /^Share chart: / }).first();
      await share.scrollIntoViewIfNeeded();
      await settle(page);
      await share.hover();
      await page.getByRole('tooltip').waitFor({ state: 'visible' });
      await assertTooltipInViewport(page);
    },
  },
  {
    // The same tooltip on keyboard focus: Tab onto the first chart's data table toggle shows it at once.
    name: 'analytics-chart-table-tooltip-focus',
    path: '/dashboard/analytics/traffic',
    widths: [1280, 390],
    act: async (page) => {
      const toggle = page.getByRole('button', { name: 'Show data table' }).first();
      await toggle.scrollIntoViewIfNeeded();
      await settle(page);
      // Focus the control before the toggle, then Tab onto it, so the focus comes from the keyboard.
      await toggle.evaluate((el) => {
        const focusable = [...document.querySelectorAll('button, a[href], input, select, [tabindex="0"]')];
        focusable[focusable.indexOf(el) - 1]?.focus();
      });
      await page.keyboard.press('Tab');
      await page.getByRole('tooltip').waitFor({ state: 'visible' });
      await assertTooltipInViewport(page);
    },
  },
  {
    // The TCP outcome chart switched to close reasons as a 100% area (AN-05).
    name: 'analytics-tcp-reasons',
    path: '/dashboard/analytics/tcp',
    act: async (page) => page.getByRole('radio', { name: 'Close reasons (100%)' }).click(),
  },
  { name: 'analytics-tcp-http-only', path: '/dashboard/analytics/tcp?protocol=Http2' },
  // The storage panel (AN-70), reached the way the Overview attention item and the Database tile link to it.
  { name: 'analytics-instances-storage', path: '/dashboard/analytics/instances#an-70' },
  { name: 'analytics-empty', path: '/dashboard/analytics/traffic', analytics: 'empty' },
  { name: 'analytics-disabled', path: '/dashboard/analytics/traffic', analytics: 'disabled' },
  { name: 'analytics-unavailable', path: '/dashboard/analytics/traffic', analytics: 'unavailable' },
  { name: 'users', path: '/dashboard/users', table: true },
  { name: 'credentials', path: '/dashboard/credentials', table: true },
  { name: 'blocked-headers', path: '/dashboard/blocked-headers', table: true },
  { name: 'settings', path: '/dashboard/settings' },
  // A storage tip's link (AN-70): the analytics retention fields with their storage notes.
  { name: 'settings-storage', path: '/dashboard/settings#setting-analytics-minuteRetentionHours' },
  {
    name: 'settings-drain-confirm',
    path: '/dashboard/settings',
    act: async (page) => page.getByRole('button', { name: 'Drain instance' }).click(),
  },
  {
    name: 'settings-listeners',
    path: '/dashboard/settings',
    act: async (page) => page.locator('#settings-section-listeners').scrollIntoViewIfNeeded(),
  },
  {
    // A new HTTP listener saved without an ID and with the TCP listener's port: inline errors and the summary.
    name: 'settings-listeners-errors',
    path: '/dashboard/settings',
    act: async (page) => {
      await page.getByRole('button', { name: 'Add HTTP listener' }).click();
      const ports = page.locator('.settings-listener').nth(2).getByRole('spinbutton', { name: 'Port' });
      await ports.fill('6379');
      await page.getByRole('button', { name: 'Save', exact: true }).click();
      await settle(page);
      await page.locator('.settings-listener').nth(2).scrollIntoViewIfNeeded();
    },
  },
  {
    // A renamed listener (L4.4c): the hint under its ID, then the confirmation with the endpoint counts.
    name: 'settings-listeners-rename-hint',
    path: '/dashboard/settings',
    act: async (page) => {
      const id = page.locator('.settings-listener').first().getByRole('textbox', { name: 'ID' });
      await id.fill('edge');
      await page.locator('.settings-listener').first().scrollIntoViewIfNeeded();
    },
  },
  {
    name: 'settings-listeners-rename-confirm',
    path: '/dashboard/settings',
    act: async (page) => {
      await page.locator('.settings-listener').first().getByRole('textbox', { name: 'ID' }).fill('edge');
      await page.getByRole('button', { name: 'Save', exact: true }).click();
      await page.getByRole('dialog').waitFor();
    },
  },
  {
    name: 'settings-listeners-remove-confirm',
    path: '/dashboard/settings',
    act: async (page) => page.getByRole('button', { name: 'Remove listener redis' }).click(),
  },
  { name: 'api-explorer', path: '/dashboard/api-explorer' },
  // Sign-in form: signed out, with the default server URL from the page host.
  { name: 'login', path: '/', signedOut: true },
  // A server URL on port 8000 saved by a v6 dashboard: moved to 9000 once, with a notice.
  { name: 'login-migrated', path: '/', signedOut: true, savedServerUrl: 'http://127.0.0.1:8000' },
  {
    name: 'login-network-error',
    path: '/',
    signedOut: true,
    offline: true,
    act: async (page) => {
      await page.getByLabel('Email or username').fill('admin@switchboard');
      await page.getByLabel('Password', { exact: true }).fill('password');
      await page.getByRole('button', { name: 'Sign in' }).click();
      await page.locator('.login-error').waitFor();
    },
  },
];

// Checks run in the page. Returns a list of problem strings.
function inPageChecks(expectTable) {
  const problems = [];
  const doc = document.documentElement;
  if (doc.scrollWidth > doc.clientWidth + 1) problems.push(`page scrolls horizontally (${doc.scrollWidth} > ${doc.clientWidth})`);
  if (expectTable) {
    const toolbar = document.querySelector('.sb-pagination');
    const table = document.querySelector('.sb-dt');
    if (!toolbar || !table) problems.push('table or table toolbar missing');
    else if (!(toolbar.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING)) problems.push('pager is not above the table');
    if (!document.querySelector('.sb-colsel__button')) problems.push('column selector missing');
  }
  // Tab strips (segmented controls) must fit their container: a tab past the edge cannot be reached.
  for (const seg of document.querySelectorAll('.sb-segmented')) {
    const box = seg.getBoundingClientRect();
    const parent = seg.parentElement.getBoundingClientRect();
    if (box.width > 0 && (box.right > parent.right + 1 || box.left < parent.left - 1)) {
      problems.push(`tabs overflow their container (${Math.round(box.width)} > ${Math.round(parent.width)})`);
    }
  }
  const clipped = [];
  for (const el of document.querySelectorAll('button, .sb-badge, .sb-pagination__showing, .sb-colsel__button')) {
    const style = getComputedStyle(el);
    if (style.display === 'none' || style.visibility === 'hidden') continue;
    if (el.scrollWidth > el.clientWidth + 1 && style.overflow !== 'visible' && el.textContent.trim()) clipped.push(el.textContent.trim().slice(0, 40));
  }
  if (clipped.length) problems.push(`clipped text: ${[...new Set(clipped)].slice(0, 8).join(' | ')}`);
  return problems;
}

// ---------------------------------------------------------------------------------------------------------
async function main() {
  const arg = (name) => {
    const i = process.argv.indexOf(name);
    return i > 0 ? new Set(process.argv[i + 1].split(',')) : null;
  };
  const only = arg('--pages');
  const themes = arg('--themes');
  const widths = arg('--widths');
  mkdirSync(OUT, { recursive: true });

  const outDir = join(OUT, 'dist');
  await build({ root: ROOT, logLevel: 'error', build: { outDir, emptyOutDir: true, sourcemap: false } });
  const server = await preview({
    root: ROOT,
    logLevel: 'error',
    build: { outDir },
    preview: { host: '127.0.0.1', port: PORT, strictPort: true },
  });
  const browser = await chromium.launch();
  const report = [];
  try {
    for (const theme of THEMES.filter((th) => !themes || themes.has(th))) {
      for (const viewport of VIEWPORTS.filter((vp) => !widths || widths.has(String(vp.width)))) {
        for (const def of PAGES) {
          if (only && !only.has(def.name)) continue;
          if (def.widths && !def.widths.includes(viewport.width)) continue;
          const context = await browser.newContext({ viewport, locale: 'en-US', reducedMotion: 'reduce' });
          await context.addInitScript(
            ({ origin, theme: th, signedOut, savedServerUrl }) => {
              // Also runs on Chromium's own error pages (a failed navigation), where storage is off limits.
              if (!/^https?:$/.test(window.location.protocol)) return;
              if (savedServerUrl) localStorage.setItem('switchboard_server_url', savedServerUrl);
              if (!signedOut) {
                localStorage.setItem('switchboard_server_url', origin);
                localStorage.setItem('switchboard_token', 'qa-token');
                localStorage.setItem('switchboard_auth_method', 'token');
              }
              localStorage.setItem('switchboard_setup_completed', 'true');
              localStorage.setItem('switchboard_tour_completed', 'true');
              localStorage.setItem('switchboard_theme', th);
              localStorage.setItem('i18nextLng', 'en');
            },
            { origin: API_ORIGIN, theme, signedOut: !!def.signedOut, savedServerUrl: def.savedServerUrl || null }
          );
          const page = await context.newPage();
          page.setDefaultTimeout(8000);
          const consoleErrors = [];
          page.on('pageerror', (err) => consoleErrors.push(String(err)));
          await page.route('**/_sb/v1.0/**', async (route) => {
            // No server answering (the browser reports a network error, as for a CORS block).
            if (def.offline) return route.abort('connectionrefused');
            const url = new URL(route.request().url());
            const path = url.pathname.replace(/^\/_sb\/v1\.0/, '').replace(/\/enumerate$/, '');
            const { status, body } = isAnalyticsPath(path)
              ? analyticsMockResponse({ method: route.request().method(), path, query: url.searchParams, scenario: def.analytics || 'populated' })
              : api(path, url, def.state);
            await route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
          });
          const file = `${theme}-${viewport.width}-${def.name}.png`;
          const entry = { page: def.name, theme, width: viewport.width, file, problems: [] };
          try {
            for (let attempt = 1; ; attempt++) {
              try {
                await page.goto(`http://127.0.0.1:${PORT}${def.path}`, { waitUntil: 'networkidle' });
                break;
              } catch (err) {
                // ERR_ADDRESS_INVALID: no free local port right now; wait for TIME_WAIT sockets to clear.
                if (attempt >= 6 || !/ERR_ADDRESS_INVALID/.test(String(err))) throw err;
                await new Promise((r) => setTimeout(r, 5000 * attempt));
              }
            }
            await settle(page);
            if (def.act) {
              // Menus close when the page re-renders under them (the origins health poll), so try twice.
              try {
                await def.act(page);
              } catch {
                await page.keyboard.press('Escape');
                await page.reload({ waitUntil: 'networkidle' });
                await settle(page);
                await def.act(page);
              }
              await settle(page);
            }
            entry.problems = await page.evaluate(inPageChecks, Boolean(def.table));
          } catch (err) {
            entry.problems.push(`interaction failed: ${String(err.message || err).split('\n')[0]}`);
          }
          entry.problems.push(...consoleErrors.map((e) => `page error: ${e}`));
          await page.screenshot({ path: join(OUT, file), fullPage: !def.act });
          report.push(entry);
          const flag = entry.problems.length ? `  ${entry.problems.join('; ')}` : '';
          process.stdout.write(`${entry.problems.length ? 'WARN' : 'ok  '} ${file}${flag}\n`);
          await context.close();
        }
      }
    }
  } finally {
    await browser.close();
    await server.httpServer.close();
  }
  writeFileSync(join(OUT, 'report.json'), JSON.stringify(report, null, 2) + '\n');
  const warned = report.filter((r) => r.problems.length).length;
  process.stdout.write(`\n${report.length} screenshots in qa/, ${warned} with findings (qa/report.json)\n`);
}

main().catch((err) => {
  process.stderr.write(`${err.stack || err}\n`);
  process.exit(1);
});
