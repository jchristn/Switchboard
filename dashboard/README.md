# Switchboard Dashboard

Version 7.6.1. The management console for a Switchboard server. It talks to the management API under
`/_sb/v1.0` with a bearer token you provide on the connect screen, or with the session token returned by a
username and password sign-in (`POST /login`), and it never persists anything
server-side of its own: everything it shows comes from the API. The user guide is
[docs/DASHBOARD-GUIDE.md](../docs/DASHBOARD-GUIDE.md).

## Features

- Overview with KPI tiles, a request activity chart, health alerts, and quick actions
- Server-paged tables everywhere: search, sort by name or creation time, page size, first/previous/jump/
  next/last, and totals all come from the API's `EnumerationResult`; a column selector with pinned columns
  (remembered per table), and a row menu with View, Edit, View JSON, Duplicate, and Delete where they apply
- Request history with a time-bucket chart, method/status/success/endpoint/origin/path/time filters applied
  by the server, request details, replay in the API Explorer, and cleanup
- Origin servers with health history, health check rules, and connection settings
- API endpoints with routes, origin mappings (weight, priority, canary), and a policy editor for hosts,
  match conditions, header rules, rate limit, CORS, affinity, API key and JWT authentication, IP filter,
  maintenance mode, retry policy, timeouts, response compression, response caching, and pinning rules; active policies
  show as badges in the endpoint list
- Response cache store settings, and cache statistics with purging (everything, one endpoint, one path, or a path
  prefix) on the Settings page
- Automatic TLS (ACME) settings, and the certificate's status with a "Renew now" action, on the Settings page
- Pages for Analytics, TCP endpoints and sessions, Listeners, Certificates, Scripts, and management history
- URL rewrites, blocked headers, users (set password, reset password with a one-time temporary password),
  and credentials (API key endpoint scoping, reveal token)
- Password sign-in, a forced change-password screen, and a change-password item in the account menu
- Instance readiness with drain and undrain, and the Shutdown timings, on the Settings page
- Settings on one page, including the v6 global `Forwarding`, `Cors`, `ErrorResponses`, and
  `AffinityCookieSecret`, listener protocols, and restart handling
- API Explorer driven by the management OpenAPI document
- Observability page for the telemetry pipeline
- Setup wizard and guided tour, light and dark themes, a hover tooltip on every control, and 14 languages

## Running it

```bash
npm install
npm run dev        # Vite dev server on :5173, proxying /_sb to http://localhost:9000 (the management listener)
npm run build      # production build into dist/
npm run preview    # serve the production build
npm run lint       # eslint, zero-warning gate
npm run format     # prettier over src/
npm run test       # vitest unit/component tests (jsdom)
npm run test:watch # vitest in watch mode
npm run qa:visual  # Playwright screenshots of every page at 1280/768/390 px, light and dark, into qa/
```

`npm run qa:visual` starts its own Vite dev server on `127.0.0.1:5199` and answers the management API from
fixtures in `scripts/visual-qa.mjs` (no Switchboard server needed), including empty and error states, open
menus, the column selector, and confirm dialogs. It writes `qa/<theme>-<width>-<page>.png` and `qa/report.json`,
which lists horizontal page scrolling, a pager that is not above its table, and clipped button or badge text.
`--pages origins,settings` limits the run. It needs a Chromium for Playwright (`npx playwright install chromium`).

To build the Docker image (nginx serving `dist/`):

```bash
docker build -t jchristn77/switchboard-ui:v7.6.1 .
```

The dev server proxies the management API, so point a Switchboard server's management listener at `localhost:9000` (the default `Management.Port`; or
change the proxy target in `vite.config.js`) and sign in with email `admin@switchboard` and password
`password`, or with the admin token `sbadmin` (the defaults on a fresh install).

## Stack

React 19, Vite 6, React Router 7, and the browser `fetch` API, with no axios, no UI kit, no charting
library. State lives in three React contexts (`AuthContext`, `AppContext`, `OnboardingContext`).
Internationalization is `i18next` + `react-i18next`, and the request-activity chart is hand-rolled
SVG rather than a dependency.

## Layout

```
src/
  main.jsx, App.jsx            # entry + routes (PrivateRoute guards session restore)
  index.css                    # design tokens (light/dark) + base reset
  version.js
  i18n/                        # i18next setup, locale registry, formatters, one catalog per locale
  context/                     # AuthContext, AppContext, OnboardingContext
  hooks/                       # useFormatters, useServerTable, usePersistentPageSize, useResolved
  utils/api.js                 # the single ApiClient (fetch), ApiError
  utils/enumeration.js         # the shared enumeration query builder and EnumerationResult normalizer
  utils/lookups.js             # bounded endpoint/origin/user lookups for pickers and label resolution
  utils/policies.js            # policy defaults, normalization, client-side validation, badges
  components/
    ui/                        # reusable library (see below) + co-located CSS
    common/                    # Sidebar, Topbar, navConfig, LanguageSelector, Toast, ...
    policies/                  # endpoint/origin policy editors, global policy settings, badges
    onboarding/                # SetupWizard, Tour
    views/                     # one file per route (Overview, History, Origins, ...)
  test/setup.js
```

## The component library (`src/components/ui`)

One import surface (`import { ... } from '../ui'`) for every reusable primitive: `ServerDataTable` (the
list-view table: `TablePagination` toolbar, `ColumnSelector`, and `DataTable`), `DataTable` +
`TablePagination`, a portalled `ActionMenu` fed by the `entityActions` factory, `Modal` /
`ConfirmModal` / `JsonViewerModal`, `ActivityChart`, `Metric` / `PageHeader`, the `Badge` family,
`CopyButton` / `CopyableId`, `FilterBar`, `Segmented`, `Collapsible`, `EmptyState` / `ErrorBanner`,
`TableSearch`, `EntityLookup` (bounded search-as-you-type picker), `PasswordInput`, `SecretField`
(masked secret with show/hide and copy), and the `Icons` namespace. Build page-level views out of these rather than one-off markup.

## Conventions worth knowing

- **Tokens, not literals.** Colors, spacing, radii, shadows, control heights, chart series, and a
  z-index ramp are CSS variables in `index.css`, with a `[data-theme="dark"]` override block.
  Components reference the semantic aliases (`--color-surface`, `--color-text-muted`,
  `--color-accent`, …). Layout uses logical properties (`margin-inline`, `inset-inline-start`) so
  the Arabic and Persian RTL locales lay out correctly.
- **Every string is a key.** No hardcoded UI text: components call `t('...')` and format numbers,
  dates, durations, and bytes through `useFormatters()` so output follows the active locale. Add
  new strings to `src/i18n/locales/en/translation.json`; the other catalogs mirror its key set.
- **One client.** All HTTP goes through `ApiClient` in `utils/api.js`. A genuine authentication 401
  dispatches `auth:unauthorized`, which drops the session; an authorization failure
  (`403`/`AuthorizationFailed`) is surfaced to the caller instead, so a read-only user is not logged
  out for attempting a write.
- **Never fetch a whole collection.** Collections are read with the `enumerate*` methods, which take
  `{ page, pageSize, ordering, search, filters, createdAfterUtc, createdBeforeUtc }` and build the query
  string with `buildEnumerationParams` (`skip = (page - 1) * maxResults`, `maxResults` at most 1000).
  Remote tables use `useServerTable`, which keeps only the current page, rendered by `ServerDataTable`
  (`<ServerDataTable table={table} columns={...} toolbar={<TableSearch .../>} onRowClick={openEdit} />`);
  `DataTable` switches to server mode when given `onSortChange` (only columns with
  `sortField: 'Name' | 'Created'` sort). A column with `pinned: true` always shows (without one, the first
  column is pinned); `defaultHidden: true` starts it hidden. `useColumnVisibility` keeps the choice in
  `localStorage` under `switchboard_columns_<tableKey>`. Row menus come from `entityActions` (View, View JSON,
  Edit, Duplicate, Delete); destructive actions confirm in `ConfirmModal`, never the browser's `confirm`. Pickers use
  `EntityLookup` with at most 50 results and resolve the selected value by ID through `utils/lookups.js`.
  Counts read `totalRecords` from a `maxResults=1` request.
- **Sessions.** `AuthContext` stores the session token from `POST /login` exactly like a pasted token,
  plus the method (`token` or `session`). Signing out of a session also calls `POST /logout`. A
  `403 PasswordChangeRequired` from any call dispatches `auth:passwordChangeRequired`, and the protected
  routes then show the change-password screen (`PUT /me/password`) until it succeeds.
- **Restart-required vs. live.** The settings editor tags each field the server reports in
  `restartRequiredSettings`; everything else applies on save. The restart control exits the server
  process and waits for it to come back (the container's restart policy brings it up).

## Internationalization

Fourteen languages ship: English, Spanish, Portuguese, French, Italian, German, Mandarin Chinese,
Cantonese, Japanese, Russian, Malay, Hindi, Arabic (right-to-left), and Persian (right-to-left). The
language selector is on the login screen and in the topbar; the choice persists and sets
`document.documentElement` `lang`/`dir`. Append `?lang=cimode` to see raw keys, or `?lang=de` to force a
locale. To add a language, add an entry to `src/i18n/localeRegistry.js` and a catalog under
`src/i18n/locales/<code>/`.

CI runs three checks on every push, and you can run them locally:

```bash
npm run i18n:check # every locale has exactly the English key set and placeholders; no unused keys
npm run lint       # also fails on JSX text with letters and on words in title, aria-label, placeholder, ...
npm run test       # includes the pseudo-locale render tests in src/i18n/pseudo.test.jsx
```

`i18n:check` treats a key as used when it appears as a string literal in `src/` or when a template literal
such as `` t(`policies.sections.${s}`) `` can build it. A key built some other way (string concatenation,
for example) is reported as unused, so build dynamic keys with template literals. Product names and
protocol constants that stay in English, such as a header name, are written as an expression
(`{'Accept-Encoding'}`) so the lint rule lets them through and a reviewer can see the exception.

Two pseudo-locales are available in the dev server and in tests, not in production builds or the
selector. `?lang=en-XA` shows every catalog string accented, about 40% longer, and wrapped in `⟦ ⟧`, so
clipped labels and any text that bypasses the catalog stand out. `?lang=ar-XB` keeps the English text but
switches the page to right-to-left and wraps each string in bidi marks.
