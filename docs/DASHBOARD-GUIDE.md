# Switchboard Dashboard User Guide

The Switchboard Dashboard is a web-based management interface for configuring and monitoring your Switchboard API gateway. This guide covers the v7.6.1 dashboard.

Everything the dashboard shows and changes goes through the Switchboard management API. Policy fields are described here by their dashboard labels; [POLICIES.md](POLICIES.md) documents the matching configuration fields, defaults, and ranges.

## Getting Started

### Prerequisites

- A running Switchboard server with the Management API enabled
- For development: Node.js 18 or later (the Docker image builds with Node.js 20)
- For Docker: Docker and Docker Compose

### Running the Dashboard

#### Docker (Recommended)

The easiest way to run both the server and dashboard is with Docker Compose:

```bash
cd Docker

# Start with SQLite database (recommended for getting started)
docker compose -f compose.sqlite.yaml up -d
```

This starts:
- **Switchboard Server** at `http://localhost:8000` (gateway) and `http://localhost:9000` (management API)
- **Web Dashboard** at `http://localhost:3000`

The images are `jchristn77/switchboard:v7.6.1` and `jchristn77/switchboard-ui:v7.6.1`, as named in the compose files.

Stop the services:

```bash
docker compose -f compose.sqlite.yaml down
```

#### Development Mode

For local development without Docker:

```bash
cd dashboard
npm install
npm run dev
```

The dashboard will be available at `http://localhost:5173`. The dev server proxies `/_sb` to `http://localhost:9000` (the management listener).

#### Production Build

```bash
cd dashboard
npm run build
```

The built files will be in `dashboard/dist/` and can be served by any static file server.

### Connecting to Switchboard

1. Open the dashboard in your browser
2. Enter your Switchboard management URL (e.g., `http://localhost:9000`; since v7 the management API has its own port, `Management.Port`). The field starts with port 9000 on the host you opened the dashboard from
3. Choose how to sign in:
   - **Email & password** (the default) - Enter the email address or username and the password of a user who has a password, then click **Sign in**. The server issues a session token. On a fresh install, use email `admin@switchboard` and password `password`. The dashboard then suggests choosing a new password; click **Skip for now** to go straight to the dashboard and change it later from the user menu
   - **Access token** - Enter a bearer token: the admin token (configured in `sb.json` as `Management.AdminToken`, default: `sbadmin`) or a credential's bearer token, then click **Connect**

The default credentials (`admin@switchboard` / `password`, and the token `sbadmin`) are public. Change the password on the **Users** page (or from the user menu) and replace the admin token before exposing Switchboard.

**Docker Default Credentials:**
- Server URL: `http://localhost:9000`
- Admin Token: `sbadmin` (from `sb.sqlite.json`)

The URL and token (or session token) are stored in the browser's local storage so the session is restored on the next visit. A URL on port 8000 remembered from a v6 dashboard is changed once to the same host on port 9000, with a notice on the sign-in form (see [V6_TO_V7_MIGRATION.md](V6_TO_V7_MIGRATION.md#dashboard-server-url-and-the-settings-page)). The dashboard remembers which sign-in method you used last. Use the log out button in the top bar to clear them; for a password sign-in this also ends the session on the server.

If an administrator set your password with **Require a password change at next sign-in**, or reset it, the dashboard asks for a new password right after you sign in. Nothing else is available until you change it or sign out. The same screen appears if the server reports that your password must be changed at any point.

To change your own password later, open the account menu in the top bar (your user name) and choose **Change password**. It is offered only when you signed in with a password.

If the connection fails, the login screen says why:

| Message | Cause |
|---------|-------|
| Server unreachable | No response from the URL. The server is down, the URL or port is wrong, or the browser blocked the request (CORS, mixed HTTP/HTTPS content) |
| Invalid token | The server answered `401`. The token is wrong, inactive, or expired, or it belongs to a credential scoped as a gateway API key |
| Forbidden | The server answered `403`. The token is valid but not allowed to use the management API |
| Wrong URL | The server answered `404`. The URL points at something other than the Switchboard management API, or `Management.BasePath` differs from `/_sb/v1.0` |
| Server error | The server answered with a `5xx` status. Check the Switchboard logs |
| Timed out | The server did not answer in time |
| Sign-in failed | Password sign-in only: the server answered `401`. The username or password is wrong, or the user has no password |
| Account not allowed to sign in | Password sign-in only: the server answered `403`, usually because the user is inactive |
| Too many attempts | The server answered `429`. Wait for the time shown and try again |

Credentials with API key endpoints (see [Credentials](#credentials)) are gateway-only and cannot sign in to the dashboard.

### Roles

An admin user (or the admin token) can change everything. A read-only principal can view every page except **TCP Endpoints**, **Users**, and **Credentials**, and the **Management API** tab of Analytics, which are hidden; edit and delete actions are not offered, and forms open read-only. The top bar shows **Admin** or **Read-only**.

## Layout

### Sidebar

The sidebar groups the pages:

| Group | Pages |
|-------|-------|
| Operate | Overview, Analytics, Observability |
| Provision | Origin Servers, API Endpoints, TCP Endpoints, Listeners, Certificates, URL Rewrites, Scripts |
| Govern | Users, Credentials, Blocked Headers |
| System | Settings, API Explorer |

**TCP Endpoints**, **Users**, and **Credentials** are shown to administrators only. When the sidebar is collapsed to icons, each item shows its name and purpose in a tooltip on hover or keyboard focus.

The sidebar footer has buttons to launch the **Setup Wizard** and **Take Tour**, and shows the dashboard version.

### Top Bar

From left to right:

- **Collapse navigation** button, followed by the **server URL** you are connected to, with a copy button
- **Server health** indicator (Healthy, Draining, Unreachable, or Checking), refreshed every 30 seconds and at once after a drain or undrain on the Settings page. **Draining** (amber) means this instance is drained: `/_sb/ready` answers 503 on every listener, so load balancers send it no new traffic; undrain it under Settings, Instance readiness
- **Role** (Admin or Read-only)
- Links to GitHub and Discord (on phone-sized screens they move into the account menu)
- **Language** selector
- **Theme** toggle (light or dark)
- **Account menu** - Your user name. **Change password** (password sign-ins only) and **Sign out**; on phone-sized screens also **View on GitHub** and **Join us on Discord**, which open in a new tab
- **Log out**

On narrow screens the collapse button keeps its size and the right-hand controls give way first.

### Tooltips

Every control has a hover tooltip that describes what it does, the values it accepts, and, for settings, whether a change applies live or needs a restart. Hover over a field label or input to see it.

Icon-only buttons (chart table and share buttons, refresh, copy, row action menus, the top bar icons, the pager, search clear, password show and hide, modal and toast close, and collapsed sidebar items) show a styled tooltip about 300 ms after the pointer enters, and at once when you move focus to them with Tab. It hides when the pointer leaves, focus moves, you press `Esc`, the page scrolls, or the button opens a menu. Only one tooltip shows at a time, and screen readers announce it as the button's description.

### Config pill

Origins, API endpoints, TCP endpoints, URL rewrites, blocked headers, and listeners that come from the settings file (`sb.json`) show a **Config** pill. Its tooltip names the kind of resource, for example "This origin server is defined in the node's configuration file." The management API refuses to change or delete these records (`409`), so they open read-only, with **View** in place of **Edit** and no **Delete**. **Duplicate** still makes an editable copy, and origins from the file can still be drained. Change the originals in `sb.json` and restart.

### Tables, Search, and Pickers

Every list that comes from the server (origins, endpoints, routes, origin mappings, rewrites, users, credentials, blocked headers, listeners, and request history) is paged by the server. Only the current page is loaded. Above each table:

- **Search** - Sent to the server, which searches the whole collection. Typing waits for a short pause before searching, and a new search starts at page 1
- **Columns** - Choose which columns the table shows. Pinned columns (the identifier or name, and the row menu) always show. Some columns start hidden, such as **Max parallel** on Origin Servers. The choice is remembered per table in the browser; **Reset** goes back to the defaults
- **Showing X-Y of Z** - Z is the server's total for the current search and filters
- **Rows** - Page size, remembered per table in the browser (up to 1000)
- **First**, **Previous**, page number box, **Next**, **Last**, and **Refresh**

Columns that the server can sort by (name or identifier, and **Created**) have a sort button: click once for ascending, again for descending, and a third time to return to the server's default order. Other columns are not sortable.

Each row has an action menu (the three dots at the end of the row) with the actions that apply to it: **View**, **Edit**, **View JSON**, **Duplicate**, and **Delete**, plus page-specific actions such as **Drain**. **Duplicate** opens the create form filled in from the row, without its identifier, so you can adjust it and save a new record. Clicking anywhere else on a row opens it for editing, or read-only where you cannot edit it or the record cannot be changed (listeners, request history, blocked headers, origin mappings). Deleting, detaching, and draining always ask for confirmation in a dialog first.

Fields that pick an endpoint, origin, or user are searchable lookups. Type to search; at most 50 matches are listed, and if there are more the list says so and asks you to refine the search. A selected value shows its name, looked up by its identifier.

### Setup Wizard and Tour

The **Setup Wizard** (sidebar footer) verifies the connection, creates your first origin servers, creates an endpoint (attaching those origins and a starter `GET /` route), and validates the configuration. The tour highlights the main pages.

## Dashboard Sections

### Overview

The Overview page provides a live summary of your gateway:

- **KPI tiles** - Origin servers (with how many are healthy; with more than 100 origins the healthy count is a sample of the first 100 by name), API endpoints, total and failed requests, success rate, active credentials, blocked headers, and **Database** (the database size and the free disk on its volume; click it to open the [Storage panel](#storage-panel)). With no requests in the chart's range, Success rate says **No requests**
- **Listeners, last hour** - One tile per HTTP and TCP listener: requests or connections per second, error rate, p99 request time (or connection duration for TCP), open connections (with the limit for a TCP listener), and a per-minute sparkline. A listener that is not bound shows **Not bound**. Click a tile to open Analytics filtered to that listener. The KPI tiles and listener tiles share one column grid
- **Request Activity** chart - Successful and failed requests over the last hour, day, week, or month, with optional auto-refresh. The request counts in the tiles describe the same window as the chart
- **Attention** - A drained instance (readiness 503 on every listener), draining origins and draining addresses of DNS-expanded origins, issues from the configuration check (`POST /config/validate`: for example an endpoint inactive here because none of its listeners runs on this instance, or a listener that serves no endpoint; at most five, the rest counted), unhealthy origins, failed requests in the selected window, and storage warnings (low free disk on the database volume, or a history kept with no limit)
- **Quick Actions** - Add an origin, create an endpoint, open the API Explorer, view failures

The `HookHandlerNotRegistered` warning reads, for example, "Endpoint api names hook handler tenant-auth, which this Switchboard process has not registered". The endpoint's Hooks policy names a decision handler key, and the process you are connected to has no handler for it. Switchboard fails closed, so every request to that endpoint gets `503` until the embedding application registers the handler or the key is cleared. Click the item to open API Endpoints. For a WebSocket interceptor the warning reads "Endpoint chat names WebSocket interceptor chat-filter, which this Switchboard process has not registered": every WebSocket upgrade to that endpoint gets `503` until the interceptor is registered or `Hooks.WebSocketInterceptor` is cleared. Click the item to open API Endpoints. For a TCP endpoint the warning reads "TCP endpoint redis names session handler resp-auth, which this Switchboard process has not registered": each connection to it is closed at accept until the handler is registered or the endpoint's `Handler` is cleared. Click the item to open TCP Endpoints.

### Analytics

Traffic analytics for every listener, protocol, endpoint, TCP endpoint, and origin, read from the server's
analytics rollups (see [ANALYTICS.md](ANALYTICS.md)). Nothing outside Switchboard is needed: no Prometheus or
Grafana. With `Analytics.Enable` off, stored data stays readable and new traffic is not recorded.

The page address names the view (`/dashboard/analytics/<view>`); the range, custom window, filters, percentile,
and auto refresh are in the query string, so switching views keeps them and a copied link opens the same view.

#### Toolbar

- **View** - The view selector, grouped as History, Traffic (Traffic, Live, Connections, Throughput), HTTP
  (Latency, Errors, Protocols, Hotspots, Policies), TCP, Origins (Origins, Resilience), and Operations (Instances,
  Security)
- **Range** - The last hour, day, week, or month. Each range has its bucket size (1, 15, 60, and 360 minutes).
  Dragging across a chart sets a **custom window**; remove it to return to the range
- **Filters** - Instance, listener, protocol, endpoint, TCP endpoint, origin, and status class. A filter applies to
  every chart and tile on the view. Clicking a row of a breakdown table filters to it. A view leaves out the
  filters its charts do not read: TCP endpoint on Latency, Errors, and Policies, endpoint on TCP, and on Live the
  range and every filter but the listener
- **Percentile** - P50, P95, P99, P99.9, average, or maximum for the latency tiles and charts
- **Auto refresh** - Off, or every few seconds or minutes; a reload is skipped while the previous one runs
- **Share** - Copy a link to this view, or to the exact window on screen. Each chart (and the activity charts on
  Request History, TCP Sessions, Management API, and Overview) has its own share icon with **Copy CSV**, **Copy
  PNG**, **Download CSV**, and **Download PNG**. The CSV holds the values as shown, one column per series with its
  unit, ISO-8601 UTC times, and empty cells for gaps; a table copies its rows. The PNG is the chart with its title,
  legend, and time window in the current theme. Where the browser has no clipboard (plain http on a host other
  than localhost), the copy items download the file instead

Each chart view starts with a row of KPI tiles, the view's own first. Each chart has its data table and share
icons at its top right, its own controls (measure, split, mode) under its title, and **Open in history** and
**Open in Grafana** below it. Every chart and table is full width, one per row, so no chart is squeezed beside
another; ranked bar lists keep their bars to a readable width on wide screens. When part of the window is older
than the stored history, one note above the KPI row says so for the whole view. Clicking a chart bucket opens the matching history: HTTP charts
open the Request History tab, TCP charts the TCP Sessions tab, filtered to that bucket.

#### History tabs

- **Request History** - The request history table, chart, filters, details, and cleanup described in
  [Request History](#request-history)
- **TCP Sessions** - One row per TCP connection: a KPI strip, an activity chart by outcome (clean, dial failure,
  reset or timeout, rejected, drained), a filterable table (listener, TCP endpoint, origin, client address, close
  reason, outcome, minimum duration and bytes), a detail dialog (which shows the load balancer's address and
  whether a PROXY header was received when the listener accepts one), and the live sessions still open. Sessions
  run by a TCP session handler can close with **Handler closed** (clean) or **Handler error** (reset or timeout). Needs
  `TcpSessionHistory.Enable`
- **Management API** - Calls to the management API: requests, failures, and distinct users, an activity chart,
  usage by route group and user, sign-ins, and a filterable table with a detail dialog (request bodies only with
  `ManagementHistory.CaptureWriteRequestBodies`). Administrators only

#### Chart views

| View | What it shows |
|---|---|
| **Traffic** | The landing view: requests and connections by listener, then four overview cards, each with a **More on** link to its detail view that keeps the range and filters: status over time (successful, client errors, server errors; More on Errors), latency over time (p50, p95, p99, p99.9, and average, the Latency view's lines; More on Latency), top endpoints (HTTP by requests and TCP by connections in one ranked list with a protocol tag, top 8; More on Hotspots), and traffic by origin (requests and connections per origin colored by its current state, top 8; More on Origins). The cards have no controls of their own; a protocol filter that rules out HTTP or TCP leaves that part out with a note |
| **Protocols** | Requests by protocol (HTTP/1.1, HTTP/2, HTTP/3, WebSocket, SSE, gRPC, TCP, TCP with PROXY v2), WebSocket tunnels, server-sent event streams, and gRPC status codes |
| **Throughput** | Bytes in and out by listener and protocol, request and response sizes, body sizes by endpoint, and large bodies |
| **Connections** | Live connections per listener, connections opened and closed, concurrent connections (peak and average), and capacity against limits |
| **Live** | This instance read from memory now: requests per second over 10 seconds, requests in flight, open connections, the drain monitor, and the other instances |
| **Latency** | Total time and time to first byte percentiles, origin time against time in Switchboard, connection setup (origin DNS, connect, TLS, pool wait; new against reused origin connections), and slow requests |
| **Errors** | Error rate over time, status codes (origin against Switchboard responses), rejected requests by reason, timeouts by kind, and gRPC status codes |
| **Hotspots** | Top HTTP and TCP endpoints by requests, errors, p99, and bytes; top hosts; top clients by address, user agent, and credential (with `Analytics.CaptureClients`) |
| **TCP** | Connection activity by outcome, throughput in both directions, dial latency, session duration, and PROXY v2 usage |
| **Origins** | Origin health timeline, load and latency by origin, origin protocol mix and HTTP/3 downgrades, and DNS instance changes |
| **Resilience** | Retries, ejections by origin, learned sessions, and affinity hits and misses |
| **Policies** | Rate limiting, response cache lookups, stores and purges, authentication failures, and compression |
| **Instances** | Readiness and uptime of every instance sharing the database, an instance comparison (HTTP requests, error rate, and latency count HTTP only, as on the Traffic and Latency views; TCP connections and their session duration at the toolbar percentile have their own columns; bytes are both together), process resources, the shared state store, history capture (queue, rows written, sampled out, dropped), and the [Storage panel](#storage-panel). Readiness is counted only among instances that are still reporting: an instance that has not flushed for two flush intervals is marked not reporting, sorts last, shows no state or uptime, and is left out of the resource and shared store summaries |
| **Security** | Certificate expiry, ACME renewals, management sign-ins, and client TLS (requests over TLS by listener and their HTTP versions) |

A chart with nothing in its window says so rather than drawing an empty axis. A range older than a tier keeps, or
an instance that stopped writing, marks the answer as partial. Client TLS handshakes and the time from accept to
the first request are not measured; their charts say so.

The endpoint, origin, TCP endpoint, and listener detail views have an **Analytics** tab with the same charts
filtered to that object, and the Overview page shows a tile per listener.

#### Storage panel

The Storage panel on the Instances view shows how much of the database analytics and history take, for every
instance sharing it (from `GET /analytics/storage`):

- **Database totals** - The database size, free pages inside the SQLite file, rows, and the free disk of the
  SQLite volume
- **Database size by table group** - Rows, size, bytes per row, and retention for the analytics rollups,
  connection setup rollups, counters, dimension counts, gauge samples, slow requests, request history, TCP session
  history, management history, and everything else
- **Analytics tiers** - The minute, 15-minute, hour, and 6-hour tiers, each with its retention, its bytes now, and
  one bucket at the current rate
- **Database size over time** - The measured size, sampled with the gauges
- **Ways to use less storage** - Tips that name a setting, a suggested value, and the estimated saving, with a
  link to the setting (or to the endpoints, for request history sampling)

The panel shows sizes as they are now, not a growth forecast: a rate measured minutes after a first start, or on
an idle install, extrapolates badly. Warnings say when the free disk is low (under 1 GiB, or under 5% of the
volume) and when a history is kept until deleted. On SQLite the split over table groups is estimated from sampled
row sizes, and the panel says so. The Settings page shows what the data of the retention, client capture, and
series cap fields takes now, and notes a history retention of 0 with no row cap. See [ANALYTICS.md](ANALYTICS.md#get-analyticsstorage) for how the figures are measured.

### Request History

View and analyze proxied requests. History must be enabled (`RequestHistory.Enable`). Request History is the first
tab of the [Analytics](#analytics) page; its old address opens that tab.

The page shows a request history chart for the selected range (click a bar to filter the table to that time bucket), KPI tiles, and the request table.

#### Filtering

Every filter is applied by the server to all retained history, and the table pages through the matching records.

- **Method** - One HTTP method, or any
- **Status** - Comma-separated terms: `200` (exact), `200,201` (list), `403-429` (range), `4xx` (class), `>=200,<=299` (comparisons), `!2xx` (exclude). An invalid expression is flagged and not sent
- **Path contains** - Partial match on the path
- **Endpoint** and **Origin** - Searchable lookups
- **Listener** - The HTTP listener that received the request
- **From** / **To** - Date and time range in your local timezone
- **Tags** - Tags set by a decision hook, as comma-separated `key:value` terms that must all match. A key on its own, such as `plan`, matches any value of that key. `tenant:acme, plan` finds requests tagged for tenant `acme` that also carry a `plan` tag. An invalid term (a key longer than 32 characters or with characters other than letters, digits, `_`, `.`, and `-`, or a value over 128 characters) is flagged and not sent
- **Failures only** - Requests the server recorded as failed. Clicking the **Failures** tile sets this filter and clears the others

A link can open the page with filters already set: `?tags=tenant:acme` works next to `endpoint`, `status`, and the other address parameters.

#### Viewing Details

Click any row to see full request details:
- Request ID, endpoint, origin, and client IP
- Method, complete URL, and query string
- Request and response headers
- Request and response bodies (if captured; large bodies are marked truncated, binary bodies are marked binary)
- Status, sizes, duration, and whether the request was authenticated
- Tags, when the request has any
- **Redacted** badges (7.4.0) on the headers, bodies, URL, and client address that a redaction rule changed or that hold the built-in `[redacted]` credential value, and a **Redactions** list naming each rule's target, header or parameter, and action. The original values are not stored, so they cannot be shown

**Replay in API Explorer** opens the request in the API Explorer. A single record can be deleted from the row's action menu.

#### Tags

When Switchboard runs inside another application, that application's decision hook can attach up to eight key/value tags to a request, such as the tenant or the plan it resolved. Standalone servers never set tags, so most installations can ignore this column. The table has a **Tags** column that starts hidden; turn it on with **Columns** and each record shows its tags as small `key=value` chips. The request details list the same tags with copy buttons. Tags are recorded with the history row and removed with it by cleanup.

#### Cleanup

The server deletes old history on its own: records older than `RequestHistory.RetentionDays`, and the oldest records past `RequestHistory.MaxRecords`. The first run is 60 to 90 seconds after startup, then every `RequestHistory.CleanupIntervalSeconds`. Deletes run in small batches with pauses between them, and wait while new history is queued for writing, so recording new history always comes first; a large backlog can take a while to trim.

To purge old history by hand:
1. Click **Clean up**
2. Enter the number of days to retain
3. Confirm deletion

The TCP Sessions tab has the same **Clean up** button for closed sessions.

### Observability

Shows whether telemetry is enabled, which signals are exported (metrics, traces, logs), the trace sampling ratio and metric export interval, the service name, OTLP endpoint and protocol, whether trace context is propagated to origins, and the native Prometheus scrape endpoint (its path and whether a scrape needs a token, or Off). When you run the Docker Compose stack, it links to Grafana and Prometheus, explains where Loki and Tempo data can be browsed, and lists the Grafana dashboards by folder (Switchboard, Switchboard / HTTP, Switchboard / TCP, Switchboard / Shared), each opening in a new tab. Telemetry is configured under **Settings**.

### Origin Servers

Manage your backend servers from this section.

#### Viewing Origins

The table pages through the configured origin servers (see [Tables, Search, and Pickers](#tables-search-and-pickers)) and shows:
- Identifier, name, hostname, and port
- SSL status
- Type, and the origin it takes its health from, if any
- Health status with a short health-check history, refreshed every 15 seconds; click it for details
- Max parallel requests (hidden by default; turn it on with **Columns**)
- When the origin was created

#### Adding or Editing an Origin

1. Click **Add Origin**, click the row (or choose **Edit** from its action menu), or choose **Duplicate** to start from a copy
2. Fill in the connection fields:
   - **Identifier** - Unique name for this server (cannot be changed later)
   - **Name** - Display name
   - **Hostname** and **Port**
   - **Use SSL/TLS** - Enable for HTTPS connections
   - **Type** - **HTTP** (the default) or **TCP**. HTTP endpoints take only HTTP origins and TCP endpoints only TCP origins, so the server refuses a type change while endpoints of the other kind use the origin; the form shows the server's message
3. Configure health checks:
   - **Health from** - Optionally pick another origin whose health, ejection, and drain state this origin uses; it then runs no health check of its own. The picker searches the existing origins and leaves out this origin and origins that take their health from another one
   - **Health Check URL** - Endpoint to check (e.g., `/health`)
   - **Health Check Method** - HTTP method (HEAD, GET)
   - **Health Check Interval (ms)** - Milliseconds between checks
   - **Unhealthy Threshold** - Failures before marking unhealthy
   - **Healthy Threshold** - Successes before marking healthy
4. Configure limits and resilience:
   - **Max Parallel** - Concurrent request limit
   - **Rate Limit** - Requests threshold for this origin
   - **Slow Start (ms)** - Ramp traffic to a newly healthy origin over this window (0 disables)
   - **Ejection Threshold** - Consecutive failed requests before the origin is ejected (0 disables)
   - **Ejection Duration (ms)** - How long an ejected origin stays out of rotation
5. Optionally expand the origin policy sections:
   - **Health check rules** - Expected status codes (for example `200-299,301`; setting a value disables redirect following), body contains, Host header, probe port (0 uses the origin port), probe timeout, and probe headers
   - **Connection settings** - DNS refresh, idle connection lifetime, and max connections (0 is unlimited). DNS refresh is the maximum pooled connection lifetime, so a moved hostname is re-resolved (0 keeps connections). With **Expand DNS addresses** on, the help text switches: it is how often the hostname is resolved again to add and remove instances (0 resolves once at start); 5 to 10 seconds suits Docker Compose service names. **Discover instances from DNS SRV** (7.4.0) builds the instances from SRV records instead: **SRV name** (for example `_https._tcp.api.example.com`), **DNS resolvers** (up to 8, `address`, `address:port`, or `[IPv6]:port`; empty uses the host's resolvers), **Minimum refresh (seconds)** and **Maximum refresh (seconds)** around the record TTL, and **Lookup timeout (ms)**. It cannot be combined with **Expand DNS addresses** or HTTP/3, and the form says so. In the origin's health details each SRV instance shows its target, priority, and weight. See [Origins discovered from DNS SRV](LOAD_BALANCING.md#origins-discovered-from-dns-srv)
6. Click **Create** or **Update**

With Type **TCP**, the form shows only what a TCP origin uses. A TCP origin relays raw connections and is checked by opening a TCP connection to its hostname and port, so it has no SSL/TLS setting, health check URL, method, or rules, rate limit, slow start, logging, capture, or HTTP connection, protocol, and TLS settings. It shows:
- **Hostname** and **Port**
- **Max connections** - The most TCP connections relayed to the origin at once (stored as `MaxParallelRequests`); when it is full, a new connection tries the endpoint's next origin
- **Health from**, **Health Check Interval (ms)**, **Unhealthy Threshold**, **Healthy Threshold**, and **Connect timeout (ms)**, how long each check waits for the connection to open (`HealthCheckRules.TimeoutMs`)
- **Passive ejection** - Ejection threshold (consecutive failed connection attempts), duration, maximum duration, and backoff window
- **Labels**
- **DNS settings** - **Expand DNS addresses** and **DNS refresh (seconds)**, how often an expanded hostname is resolved again, or **Discover instances from DNS SRV** with its fields (7.4.0)

Values of the hidden HTTP fields are kept, since the server ignores them on a TCP origin. Switching an origin to TCP turns **Use SSL/TLS** off and sets an HTTP/3 protocol back to HTTP/1.1, because the server still validates those, and the form says so. The origin's view and the list leave the HTTP-only values out for TCP origins.

Changes take effect immediately without restarting Switchboard. If the server rejects a policy, the problems are listed in the form.

#### Draining an Origin

Administrators can take an origin out of rotation before restarting it:

1. Choose **Drain** from the origin's action menu. Optionally set a **Deadline (ms)**, **Close WebSockets at the deadline**, and a **WebSocket close code**, then confirm. The origin, and every origin that takes its health from it, gets no new requests or TCP connections. Requests in flight finish, and sessions already pinned to it by learned or cookie affinity keep reaching it until the endpoint's drain hold (**Drain hold for pinned sessions** in the Affinity policy) ends
2. The health column shows a **Draining** badge. The **Live** view of [Analytics](#analytics) has a drain monitor with the requests in flight, TCP connections still open, and when the affinity pins are released for each draining origin. The origin is done when it is idle and its pins are released
3. Choose **Undrain** from the menu to let it take new requests again once healthy

Other Switchboard instances sharing the database apply a drain on their next reload. Origins defined in the settings file can be drained too.

#### Deleting an Origin

1. Choose **Delete** from the row's action menu
2. Confirm the deletion

**Note:** You cannot delete an origin that is mapped to endpoints. Detach it from those endpoints first.

### API Endpoints

Manage your API routing configuration.

#### Viewing Endpoints

The table shows:
- Endpoint identifier and name
- URL routes
- **Policies** - Badges for the policies that are active on the endpoint
- Load balancing mode
- When the endpoint was created

The routes column previews the first few routes and shows how many more there are.

Policy badges:

| Badge | Shown when |
|-------|------------|
| API key, JWT, or Auth | API key authentication, JWT authentication, or both are enabled |
| Rate limit | The rate limit is enforced |
| Maintenance | Maintenance mode is on |
| CORS | The endpoint has its own enabled CORS policy |
| Pinning | At least one pinning rule is enabled |
| Basic auth | HTTP Basic authentication is enabled (v7.4.0) |
| Forward auth | Forward authentication is enabled (v7.4.0) |
| IP filter | The IP filter is enforced |
| Affinity | The affinity cookie is enabled |
| Hosts | The endpoint lists host names |
| Header rules | The endpoint has header rules |
| Match | A match expression or match conditions are set |
| Compression | Response compression is on |
| Cache | Response caching is on |
| History | The endpoint has its own history policy |
| Hooks | A script, a decision handler, or a WebSocket interceptor is set |
| Response rules | The endpoint has response rules |
| Static or Redirect | The endpoint answers by itself (its **Action**) |

#### Adding an Endpoint

1. Click **Add Endpoint**
2. On the **General** tab, fill in:
   - **Identifier** - Unique name (cannot be changed later)
   - **Name** - Display name
   - **Action** (7.4.0) - **Proxy to origins** (the default), **Static response**, or **Redirect**. The last two answer without an origin and take no origin mappings
   - **Load Balancing** - Round Robin, Random, Least Connections, Power of Two Choices, Weighted, Latency (EWMA), **Hash (by key)**, or **First available** (7.4.0). **First available** sends everything to the first available origin in list order. **Hash (by key)** shows three more fields: **Hash key source** (client IP, header, cookie, query, route parameter, authenticated identity, or path), **Hash key name** (for the sources that need one), and **Fallback mode** for requests without the key. See [Hash load balancing](LOAD_BALANCING.md#hash-load-balancing)
   - **Timeout (ms)** - Overall request timeout
   - **Max Request Body Size (bytes)**
   - **Max Retries** and **Retry on 5xx** - Retry failed idempotent requests against other origins
   - **Listeners** - The HTTP listeners (by ID) the endpoint serves. None selected serves every HTTP listener. The checkboxes list this server's listeners; type an ID to add one that only another instance sharing the database runs (shown as "not on this server")
   - **Sticky sessions** and **Sticky Session Header**
   - **Block HTTP/1.0 requests**, **Include auth context header**, **Auth Context Header**, **Use global blocked headers**
3. Optionally set policies on the **Policies** tab (see [Endpoint Policies](#endpoint-policies)) and describe routes on the **API documentation** tab
4. Click **Create**

After creating, open the endpoint to add routes and attach origins.

#### Endpoint Details

Open an endpoint (row action **Edit routes**, or **View routes** for read-only users) to see its policy badges and five tabs:

- **URL Routes** - Add, edit, and delete routes
- **Origin Servers** - Attach and detach origins
- **Settings** - The general fields listed above
- **Policies** - The policy editor
- **API documentation** (7.4.1) - What the gateway OpenAPI document says about each route (see [API Documentation](#api-documentation-tab))

Edits on the Settings, Policies, and API documentation tabs are saved together with **Save**; **Reset** discards them.

#### API Documentation Tab

Lists the endpoint's routes. Open one to describe it: summary, description, operation ID, tags, deprecated, and, in sections
that open on their own, parameters, request body, and responses. Each body and parameter has either a **type and format** or
a **JSON** schema. A JSON schema is stored as you write it, and can refer to a schema in **Settings**, **OpenAPI & Swagger**,
**Reusable schemas** with `{ "$ref": "#/components/schemas/Name" }`. JSON that is not valid is marked, and saving waits until
it is corrected.

- **Documented** marks a route with a description. A route without one still appears in the document with a generated
  summary.
- **No matching route** marks a description whose method and pattern are not a route of the endpoint. It is left out of the
  document; remove it, or add the route.
- A new endpoint has no routes yet: enter the method and URL pattern to describe, then add the same route after creating the
  endpoint.

A saved change shows in the document within about 3 seconds, without a restart. It is served when **Enable OpenAPI** is on in
**Settings**; turning that on needs a restart.

#### Managing Routes

Routes define which URL patterns this endpoint handles.

1. Open the endpoint and select the **URL Routes** tab
2. Choose the **Method**, enter the **URL Pattern**, and check **Requires Auth** if the route needs authentication
3. Click **Add Route**

**URL Pattern Syntax:**
- Literal paths: `/api/users` (case-sensitive)
- Parameters: `/api/users/{id}` (matches exactly one segment, e.g. `/api/users/123`)
- Catch-all: `/api/{*rest}` (matches `/api` and anything under it, e.g. `/api/users/123/orders`). The catch-all must be the whole last segment, and a pattern can have only one.

A bare `*` is literal text, not a wildcard. Routes whose pattern ends in a catch-all show a **Catch-all** badge in the routes table.

When several routes match a request, a route without a catch-all always wins, whichever endpoint it belongs to. Catch-all routes are a fallback: the one with the longest literal prefix wins, so `/api/v2/{*rest}` beats `/api/{*rest}`, which beats `/{*path}`. A `/{*path}` route therefore catches everything no other route handles, including `GET /`. Host and match-condition policies are applied before route precedence (see [Hosts](#hosts) and [Match conditions](#match-conditions)).

The dashboard checks the pattern before saving and explains what is wrong, for example when a catch-all is not the last segment (`/api/{*rest}/edit`). The server applies the same check and rejects invalid patterns.

#### Managing Origin Mappings

Attach backend servers to this endpoint.

1. Open the endpoint and select the **Origin Servers** tab
2. Search for and select an origin server. Origins already attached are listed but cannot be picked again
3. Optionally set the fields, each labeled above its input:
   - **Weight** - Traffic share (0 drains the origin)
   - **Priority** - Priority tier; lower tiers are backups
   - **Canary Header** and **Canary Value** - Requests with this header value go to this origin
4. Click **Attach Origin**

Each mapping's action menu has **View JSON** and, for administrators, **Detach**, which asks for confirmation. Clicking a mapping row shows its JSON. To change a mapping's weight or priority, detach it and attach it again.

Requests are distributed across attached origins based on the load balancing mode.

### Endpoint Policies

The **Policies** tab lists the policy sections on the left. A count or **Enabled** marker next to a section shows that it is configured. Policies are validated in the browser before saving, and any problems the server reports are listed in the form. Policy changes apply on the next request; no restart is needed.

Fields that accept templates (header rule values, maintenance bodies, error response bodies) have a **Template variables** help panel listing the variables, such as `{client_ip}`, `{request_id}`, `{identity}`, `{header:Name}`, and `{route:name}`.

Several sections use a **Key source** to identify a client: Client IP, Header, Cookie, Query parameter, Route parameter, Authenticated identity, or Global (one shared bucket). Header, Cookie, Query parameter, and Route parameter require a **Key name**.

#### Hosts

Host names this endpoint serves: an exact name, `*.example.com`, or `*`. Leave empty to serve any host. Endpoints with a matching host are tried before host-agnostic endpoints.

#### Match Conditions

Conditions on a request **Header**, **Query** parameter, or **Cookie** (these need a **Name**), or on the request **Method**, **Path**, **Host**, or **Client IP** (no name), that must all hold for the endpoint's routes to match. Operators: Equals, Not equals, Present, Absent, Starts with, Ends with, Contains, Regex, In list (comma-separated), and In IP range (comma-separated addresses or CIDR ranges, usually with Client IP). **Ignore case** applies to value comparisons.

Below the list, **Match expression** adds OR and NOT logic. **Create match expression** starts an **All** group with one condition. Each group has an **All** / **Any** / **Not** toggle (every entry holds, at least one holds, its single entry does not hold), and **Add condition** and **Add group** buttons; nested groups start as **Any**. The line under **Reads as:** shows the whole expression, for example `ANY(header x-beta = "1", ALL(client IP in 10.0.0.0/8, NOT(cookie legacy present)))`. When the list and the expression are both set, a request must satisfy both. An expression can be at most 8 levels deep with 128 entries, and its Regex conditions cannot use lookarounds or backreferences. **Remove expression** deletes the expression and keeps the list. The endpoint's **Match** badge shows the same summary in its tooltip.

#### Header Rules

Ordered rules that **Add**, **Set**, or **Remove** a header in the **Request** phase (sent to origins) or the **Response** phase (returned to clients). Rules can be moved up and down. Protected hop-by-hop headers cannot be targeted.

#### Rate Limit

**Enforce rate limit** with a token bucket per client key: **Requests per window**, **Window (seconds)**, **Burst** (0 uses the per-window limit), the key source, and whether to send the `RateLimit-Limit`, `RateLimit-Remaining`, and `RateLimit-Reset` headers. Requests over the limit receive `429` with `Retry-After`.

**Scope** sets where requests are counted. **Instance** (the default) keeps a token bucket in each Switchboard instance, so N instances allow up to N times the limit. **Shared** keeps a sliding window counter in the shared state store (Settings, **Shared state store**), so the limit holds across instances; **Burst** does not apply. **When the store is unreachable** picks **Limit per instance** (the default) or **Allow all requests** until the store answers again.

#### CORS

Choose **Inherit global default** (the global policy under Settings) or **Custom for this endpoint**. A custom policy sets **Emit CORS headers**, **Allowed origins** (full origins with scheme, `https://*.example.com`, or `*`), **Allowed methods**, **Allowed headers**, **Exposed headers**, **Allow credentials** (not allowed with `*`), and **Preflight max age (seconds)**. A custom policy with CORS headers turned off opts the endpoint out of an enabled global policy.

CORS is off by default for proxied traffic in v6.0.0. See [MIGRATION.md](MIGRATION.md#cors-is-off-by-default-for-proxied-traffic).

#### Affinity

Keeps a client on the same origin. The **Key source** selects what identifies a client for sticky sessions; **Legacy** uses the sticky session header, else the client IP. The **Affinity cookie** section issues and honors a signed cookie naming the origin, with **Cookie name**, **Lifetime (seconds)** (0 issues a session cookie), **Path**, **Secure**, **HttpOnly**, and **SameSite**. Set the **Affinity cookie secret** under Settings when you run more than one instance.

**Learn from response header** (for example `MCP-Session-Id`) records the header's value against the origin that returned it; later requests carrying the value go to the same origin. **Learned entry lifetime (seconds)** sets how long an entry lives after it was recorded or last used (default 300). Learned entries are kept in the shared state store, so every instance sees them when the store is PepperX or Redis. **Drain hold for pinned sessions (ms)** keeps requests pinned by a learned entry or the cookie reaching a draining origin for this long after the drain starts (default 30,000; 0 moves them at once).

#### Authentication

Built-in authentication runs before the authentication callback. Enabled methods are tried in the order API key,
JWT, Basic, forward authentication, and the first success authenticates the request; failures return `401`, or, when
forward authentication was asked, its own answer (a `401`, a login redirect), `503` when the service is unreachable,
or `504` on a timeout.

- **API key** - **Accept API keys** from a **Header name** or an optional **Query parameter**. **Static keys** each have a name, the key (at least 16 characters) or its SHA-256 hash, and an Active flag. **Accept credential bearer tokens scoped to this endpoint** also accepts credentials whose API key endpoints include this endpoint. **Strip the key before forwarding** removes it from the proxied request.
- **JWT** - **Accept JWT bearer tokens** validated with a **JWKS URL** or an HMAC **Signing key** (at least 32 bytes; prefix `base64:` for a Base64 value). Also: **Valid issuers**, **Valid audiences**, **Required claims**, **Forwarded claims** (claim to request header), **Clock skew (seconds)**, **Identity claim**, **JWKS refresh (seconds)**, and **Allowed algorithms** (`none` is never accepted).
- **HTTP Basic** (v7.4.0) - **Enable Basic authentication** with a **Realm** (shown by browsers in the sign-in prompt) and a list of **Users**. To add a user, type a **User name** and a **Password** and select **Hash and add**: the server hashes the password (`POST /auth/basic/hash`) and only the hash is saved with the endpoint; adding an existing user name replaces its password. Each user row shows its name, whether the stored hash is valid, and an Active switch. **Strip the Authorization header before forwarding** is on by default.
- **Forward authentication** (v7.4.0) - **Enable forward authentication** with the **Service URL** (for example Authelia's `/api/verify`), **Method**, **Timeout (ms)**, **Identity header**, **Headers sent to the service** (default `Authorization` and `Cookie`), and **Headers copied to the origin** (for example `Remote-User`; client copies of these are always removed). **Success cache** sets a **Cache lifetime (s)** keyed by a **Cache key header** or **Cache key cookie**, and **Cache entries**. **TLS to the service** takes the same fields as an origin's TLS settings.
- **Also invoke the authentication callback after built-in authentication succeeds**.

Secrets are masked in the editor; use **Show** to reveal them.

#### IP Filter

**Enforce IP filter** in **Allow only listed** or **Deny listed** mode, with a list of addresses and CIDR ranges (IPv4 and IPv6). Rejected requests receive `403`. An enabled allow list with no entries rejects every request, and the editor warns about it. The client IP is resolved using the trusted proxies under Settings.

#### Maintenance

**Maintenance mode** answers every request with a fixed response instead of proxying: **Status code**, **Content type**, **Body** (empty uses the standard JSON error body; template variables are supported), and **Retry-After (seconds)** (0 omits the header). CORS preflights still work.

#### Retry Policy

Refines retries of idempotent requests (**Max Retries** is on the General or Settings tab): **Retry on status codes** (empty keeps the default, 5xx when Retry on 5xx is on), **Backoff base (ms)**, **Backoff max (ms)**, **Jitter**, **Retry budget (%)** (0 disables the budget), **Budget minimum retries**, **Budget window (seconds)**, **Respect upstream Retry-After**, **Max Retry-After wait (ms)**, and (7.4.0) **Wait for an origin (ms)** and **Wait poll interval (ms)**: when no origin is available, hold the request up to that long, checking again at that interval, instead of answering `502` at once (0, the default, turns it off; see [Waiting for an origin](LOAD_BALANCING.md#waiting-for-an-origin)).

#### Timeouts

Phase-specific timeouts: **Connect timeout (ms)**, **Response headers timeout (ms)**, and **Streaming idle timeout (ms)**. 0 disables a phase timeout. Timeouts return `504`.

#### Compression

**Compress responses** turns on response compression for clients that accept it. **Encodings** lists Brotli, gzip, and Deflate: numbered encodings are offered in that order (use the arrows to change the preference), and at least one stays selected. **Level** trades CPU for size (**Fastest** is recommended), **Minimum size (bytes)** leaves small responses alone, and **Compress chunked (streaming) responses** covers chunked responses (server-sent events are never compressed). **Content types** lists the types to compress (`type/subtype`, `type/*`, or `type/*+suffix`); **Reset to defaults** restores the built-in list.

**Who gets what** previews the encoding a web browser, `curl --compressed`, a gzip-only client, and a client without `Accept-Encoding` would receive, and **Try a header** evaluates any `Accept-Encoding` value you type, q-values included. When compression is on, the section shows a reminder about BREACH. Endpoints with compression on show a **Compression** badge.

#### Response Cache

**Enable response caching**, the default lifetime, the largest stored body, extra vary headers, coalescing, stale serving, and caching of authenticated requests. See [CACHING.md](CACHING.md).

#### Response Rules

Ordered rules (7.4.0) that match the origin's response by status code or header and send a static response, a redirect, or an error template, or forward to another origin. See [POLICIES.md](POLICIES.md#responserules).

#### Pinning Rules

Route requests whose key matches one of the listed **Values** to a specific attached **Origin**. Each rule has a name, an Enabled flag, a key source, and a fallback **When the origin is unavailable**: **Use the normal pool** or **Reject with 503**. Rules can be reordered. Only origins attached to the endpoint can be selected; attach origins on the Origin Servers tab first.

#### History

**Inherit default** records every request (or follows the listener's default). **Custom for this endpoint** sets **Record requests**, the **Sample rate**, and **Always record errors**, and (7.4.0) **Redaction** rules for the endpoint's history records: each rule has a **Target** (request or response header, query parameter, client address, path, request or response body), a **Name** or **Name pattern** for headers and query parameters, and an **Action**: **Delete**, **Hash** (a keyed `hmac:` hash, so equal values still group), **Mask** (keep the network part of an IP address, with the IPv4 and IPv6 prefix lengths), or **Replace** (a **Pattern** and **Replacement**). The actions offered depend on the target. The rules run after the global ones under Settings, **Request history redaction**; **Replace global rules** uses only the endpoint's. See [POLICIES.md](POLICIES.md#redaction).

#### Hooks

Hooks are code that runs for the endpoint's requests. Under **Script to run**, choose one of the [scripts](#scripts) in the server's settings file. Once you have chosen one, **Request body for the script (bytes)** sets how much of a request body it gets; `0` gives it none. **None** removes the script.

The rest of the section is read-only. It describes hooks written in .NET: code in the application that embeds Switchboard and run only in that application's process; the endpoint names them by key. The application sets them in its code, its settings file, or through the management API, and the dashboard cannot change them. Saving the endpoint from the dashboard sends the Hooks policy back exactly as it was loaded, so editing a rate limit cannot clear a hook by accident.

An endpoint with nothing set shows **No hooks**. Otherwise the section lists the **Decision handler** key, the **Decision timeout** (or **Application default**, which is 5 seconds unless the application changed it), the **Request body for the hook** limit and the **Body routes** it applies to, the **WebSocket interceptor** key, and the **WebSocket message limit**. Endpoints with a decision handler or a WebSocket interceptor show a **Hooks** badge in the endpoint list. If the process you are connected to has no handler for the key, the endpoint's requests get `503` and the Overview flags it (see [Overview](#overview)). Requests a decision hook answers itself appear in Analytics with the response source **Decision hook**.

### TCP Endpoints

Admin only. A TCP endpoint relays raw TCP connections from one TCP listener (`Listeners.Tcp` in `sb.json`) to a pool of origins of type **TCP**. A TCP listener serves one TCP endpoint.

The table shows the identifier, name, listener, origins, load balancing, PROXY protocol, and **Active connections** on this instance (refreshed every 15 seconds; the tooltip also counts connections still draining).

To add one, click **Add TCP Endpoint** and fill in:

- **Identifier** and **Name**
- **Routing** - The **Listener**, picked from the TCP listeners this server runs (if the listeners cannot be read, type the ID; a saved listener this server does not run is shown as "not run by this server"), the **Origins** (1 to 64, only origins of type TCP are offered), **Load balancing** (Round Robin, Random, Least Connections, and since 7.4.0 First available and Hash, which hashes the client address), and **PROXY protocol** (**None**, or **Version 2** to send the client address to origins that expect it). Next to it, **Handler** shows the endpoint's TCP session handler key, read-only, with the hint "Set by the embedding application": the key is set in `sb.json` or through the API, and the handler itself is registered in code by an application that embeds Switchboard (see [EMBEDDING.md](EMBEDDING.md#tcp-session-handlers)). Saving the form keeps the key. The view shows it too
- **Connection** - **Connect timeout (ms)** (100 to 300000), **Idle timeout (ms)**, **Max connection lifetime (ms)**, and **Drain timeout (ms)**, how long open connections may continue after the endpoint changes or is deleted. 0 means no limit for the idle timeout and lifetime
- **IP filter** - **Filter client addresses** in **Allow listed ranges** or **Deny listed ranges** mode, with a list of CIDR ranges

The view shows whether the listener is bound on this instance and has an **Analytics** tab. Deleting a TCP endpoint drains its connections within its drain timeout. If no TCP listener is configured, the page explains how to add one: a listener under `Listeners.Tcp` in `sb.json`, origins of type TCP, then the TCP endpoint.

### Listeners

The Listeners page lists every gateway listener this server runs, HTTP and TCP, from the `Listeners` section of `sb.json`. It is read-only: add, change, or remove listeners on the [Settings](#settings) page or in the file, then restart.

The table shows the ID, type (a TCP listener that reads a load balancer's PROXY v2 header is marked **PROXY v2, required** or **PROXY v2, optional**), address (host name for HTTP, IP address for TCP), port, TLS, status (**Listening** or **Not listening**; check the server log for a bind error), the number of endpoints served, and the requests in flight (HTTP) or open connections (TCP). An HTTP endpoint with an empty **Listeners** list counts toward every HTTP listener. A listener renamed on the Settings page since the server started is **Listening** under its new ID, with the note "Renamed from *old ID*; restart to apply the new name everywhere": it is the same running listener, and request history, telemetry, and analytics show the old ID until the restart.

A listener's details show its source (the **Config** pill), **PROXY protocol** for a TCP listener, **Keep-alive** (for an HTTP listener, whether client connections stay open between requests; for a TCP listener, whether TCP keepalive probes are sent), its request history defaults, the endpoints it serves (the first 100), and an **Analytics** tab.

### Certificates

The Certificates page (7.4.0, route `/dashboard/certificates`) shows the certificates Switchboard chooses per host
name on its TLS listeners: names from `Certificates.HostNames`, names issued on demand, and the internal CA. See
[CERTIFICATES.md](CERTIFICATES.md) for the setup.

- **Counters** - Stored certificates, configured names, names still pending, and TLS listeners using per-name
  certificates.
- **Certificate selection** - How many handshakes got an exact-name certificate, a wildcard, an on-demand
  certificate, or the listener's own certificate, and the last renewal check.
- **On-demand TLS** - On or off, a warning when nothing limits which names can be issued, and the issued,
  refused, cached, rate-limited, failed, timed-out, and limit counters.
- **Internal CA** - The root (with its SHA-256 fingerprint and a copy button) and expiry, the current intermediate
  and its validity, and the permitted names. **Download root CA** (in the header, shown when the internal CA is on)
  saves `switchboard-root-ca.pem`; see [Trust the root](CERTIFICATES.md#trust-the-root).
- **Pending names** and the **last error** when there is one.
- **Stored certificates** - Searched on the server as you type (name and the names on the certificate), filtered
  by **Issuer** (ACME, Internal) and **Source** (Configured, On demand), and paged, so thousands of names stay
  fast. Columns: name (with its other names), issuer, source, expiry (red when expired, amber within 14 days),
  renewal time, last used, and last error; thumbprint and created time can be shown. The row menu has **View
  JSON**, and for administrators **Renew** (issue a new certificate now) and **Delete** (a configured name is
  issued again at the next check; an on-demand name at its next handshake).

On a server older than 7.4 the page says the feature is not available.

### Scripts

Lists the Python, JavaScript, and C# scripts in the `Scripting` section of the server's settings file. The top of the page shows each interpreter in use, with its version and its number of workers, which is how many scripts it runs at the same time. The table shows each script's file, whether it runs for requests, responses, or both, what happens when it fails, its state, its calls and failures since the server started, and its last error.

**Ready** means that the script loaded and its last call worked. **Failed** means that it did not load or its last call failed; the server log has the full error. **Not loaded** means that this server does not run it.

Scripts are files on the server, so the page does not add or edit them. To add one, put it in the script directory, name it in `sb.json`, and restart the server. To use it, open an endpoint and choose it under [Hooks](#hooks). Changes to a script file apply by themselves. See [SCRIPTING.md](SCRIPTING.md).

### URL Rewrites

Transform URLs before forwarding to origins. Rewrites have their own page.

1. Click **Add Rewrite**
2. Configure:
   - **Endpoint** - The endpoint the rewrite belongs to
   - **Method** - Method to match, or Any
   - **Source Pattern** - Incoming URL pattern
   - **Target Pattern** - Rewritten URL
   - **Sort Order** - Evaluation order
3. Click **Create**

**Example:**
- Source: `/api/v2/users/{id}`
- Target: `/users/{id}`

Requests to `/api/v2/users/123` are forwarded as `/users/123`.

**Catch-all example:**
- Source: `/legacy/{*rest}`
- Target: `/v2/{rest}`

Requests to `/legacy/users/123/orders` are forwarded as `/v2/users/123/orders`. The captured remainder is passed through exactly, including a trailing slash. When a request matches both a catch-all rewrite and one without a catch-all, the one without the catch-all is used.

### Users

Admin only. Users are the people and applications that authenticate to the management API. Each user has a username, email, first and last name, an **Admin** flag, and an **Active** flag. Deleting a user also deletes the user's credentials. The table can be searched and filtered to active or inactive users.

The **Password** column shows **Set** or **Not set**, and a **Must change password** badge when the user has to choose a new password at their next sign-in. A user with a password can sign in to the dashboard with their username or email (see [Connecting to Switchboard](#connecting-to-switchboard)).

From a user's action menu:

- **Set Password** - Enter the new password twice (8 to 256 characters). **Require a password change at next sign-in** is on by default; leave it on when you will tell the user the password. Saving ends the user's existing sessions
- **Reset Password** - After you confirm, the server generates a temporary password and shows it once, with a copy button. Give it to the user over a secure channel. The user's sessions end and they must change the password when they sign in. If the temporary password is lost, reset it again

### Credentials

Admin only. Credentials are bearer tokens that belong to a user.

1. Click **Add Credential**
2. Search for and select the **User**, and optionally give it a **Name**
3. Set **Active** and **Read-only**
4. Optionally add **API key endpoints**
5. Click **Create**

The table can be searched and filtered by user and by active state. Tokens are not included in the list; the token column shows **Hidden**.

The bearer token is shown after creation and after **Regenerate**. To see it later, choose **Reveal token** from the credential's action menu (or the button in its details) and confirm. The server records every reveal. The token is masked; use the eye button to show it and the copy button to copy it. If the server cannot recover the token (for example, the credential was created before tokens were stored for reveal), the dialog shows the server's reason and offers **Regenerate**, which issues a new token that can be revealed later. Clients using the old token must then be updated. Only administrators can reveal tokens.

**API key endpoints** turns the credential into a gateway API key for the selected endpoints, or for **All endpoints (\*)**. The endpoint must enable API key authentication with **Accept credential bearer tokens scoped to this endpoint**, and the client sends the credential's bearer token in the endpoint's API key header. The credentials table shows an **API key** badge with the number of endpoints, or **all**.

A credential with any API key endpoints is gateway-only: the management API and the dashboard reject its token. Credentials without API key endpoints are management API tokens and are never accepted as gateway API keys. Issue gateway keys under a dedicated user per partner or application.

### Blocked Headers

Manage request headers that are not forwarded to origins.

1. Enter a header name and click **Add header**
2. Choose **Delete** from a header's action menu to stop blocking it

The list is paged and searchable. This page is the only place to edit it. Endpoints use it when **Use global blocked headers** is on.

### Settings

Settings is one scrolling page. Each field is marked **Restart required** or **Applies live**. Click **Save** to apply changes; if any saved change needs a restart, a banner offers **Restart Server**, which restarts the server process and reconnects when it is back (in Docker, the container's restart policy brings it up). Secrets (database password, admin token, OTLP headers, affinity cookie secret) are masked; leave them untouched to keep the stored value.

Sections:

- **Instance readiness** - The state of the instance serving this management API (**Ready**, **Drained**, **Starting**, or **Shutting down**), what its readiness probe `/_sb/ready` answers, and when that last changed. **Drain instance** makes `/_sb/ready` answer `503` on every listener so load balancers take the instance out of rotation, while it keeps serving the requests it receives; **Undrain instance** makes it ready again. Both ask for confirmation and need write access. The drain state is held in memory, so a restart makes the instance ready again
- **Shutdown** - **Readiness grace (ms)** and **Drain timeout (ms)** (`Shutdown.ReadinessGraceMs` and `Shutdown.DrainTimeoutMs`). Applies live. With a grace period set, the section shows the minimum Docker Compose `stop_grace_period` and Kubernetes `terminationGracePeriodSeconds` (grace plus drain timeout)
- **Management listener** - Hostname, port, SSL/TLS, and **Require client certificates (mutual TLS)** of the management API's own listener. All need a restart
- **Gateway listeners** - Add, change, and remove HTTP listeners (ID, address, port, keep-alive, TLS with PFX file and password, mutual TLS) and TCP listeners (ID, IP address, port, maximum connections, and **Accept PROXY protocol**: None, V2, or V2 optional, with the **Trusted proxies** allowed to send the header, one address or CIDR range per line, and the **PROXY header timeout**; see [Behind a load balancer](../README.md#behind-a-load-balancer-inbound-proxy-protocol)). **Keep-alive** (`IO.EnableKeepAlive`, on by default) lets clients reuse a connection; off answers every response with `Connection: close`, as v6 did, and a draining or stopping instance closes connections either way. Changing a listener's ID renames it: the field notes the old ID and, once the server has checked the rename, how many endpoints and TCP endpoints name it and will be updated with it, or why the save would refuse the rename (for example a TCP endpoint already naming the new ID). **Save** shows the counts again before saving. Endpoints and TCP endpoints from `sb.json` are renamed in the file in the same save. The renamed endpoints keep being served without a gap: the running listener answers to its new ID at once and binds under it at the next restart. Saving the Settings page never writes the origins, endpoints, TCP endpoints, or blocked headers created in the dashboard into `sb.json`; those sections of the file stay as they were. Other instances sharing the database need the same rename in their settings files. Removing a listener asks for confirmation, and other listener options are kept as they are. The form checks the listener rules before saving and shows each problem at its field. Restart required
- **Logging** - Minimum severity, console logging, colored output, log directory and filename
- **Database** - Type (SQLite or PostgreSQL) and connection fields
- **Management** - Enable, base path, admin token, require authentication
- **Request History** - Enable, body and header capture, retention days, max records, cleanup interval
- **Hook buffers** - **Total hook buffer limit (bytes)**, 0 for no limit. Restart required
- **Management API history** - Enable, retention days, excluded paths, capture of write request bodies, and the
  largest stored body. Applies live
- **Analytics** - Enable, instance ID, flush and gauge sample intervals, maximum series, recorder stripes, excluded
  paths, the retention of each tier (minute, 15-minute, hour, and 6-hour), slow request threshold, per-minute cap,
  and retention, client capture, and the large body threshold. Out-of-range numbers are flagged before saving.
  Instance ID and recorder stripes need a restart; the rest apply live
- **TCP session history** - Enable and retention days. Applies live
- **OpenAPI & Swagger** - Enable OpenAPI and Swagger UI; title, version, and description; and **Reusable schemas** (7.4.1), a JSON object of named schemas that endpoint documentation can refer to
- **Response cache store** - Where endpoints with response caching keep their entries: memory, PepperX, or Redis, with the connection fields. Restart required (see [CACHING.md](CACHING.md))
- **Automatic TLS (ACME)** - Obtain and renew a listener's certificate from Let's Encrypt or another ACME service: directory URL, terms, contact email, host names (at most 100), endpoint host names, renewal window, HTTP-01 port and redirect, key type, external account binding, renewal information (ARI), and the challenge type. With **DNS-01** the DNS provider (Cloudflare, AWS Route 53, RFC 2136, or webhook) appears, then only the fields that provider uses (API token, access keys, name server and TSIG key, or webhook URL and token; secrets show as set and are kept unless replaced), and the propagation resolvers, timeout, check interval, record TTL, skip-check, and CNAME-following options. Wildcard host names are accepted with DNS-01. Restart required
- **Certificates**, **On-demand TLS**, and **Internal CA** (7.4.0) - Per-name certificates: host names, the default issuer, issuer rules (pattern and issuer, in order), the most stored certificates, and the check interval; on-demand TLS (allowed names, ask URL and timeout, handshake timeout, issuance limits, refusal and failure cache times; a hint when no gate is set); the internal CA (name, permitted names, root, intermediate, and certificate validity). Shown when the server reports a `Certificates` section. Restart required (see [CERTIFICATES.md](CERTIFICATES.md))
- **Shared state store** - Where shared rate limit counters and learned affinity are kept: **Memory** (this instance only), **PepperX (RESP)**, or **Redis**, with the endpoint, password, database, key prefix, and timeout. Instances that share limits and affinity must point at the same server with the same key prefix. Restart required
- **Telemetry & Observability** - Service name, metrics, traces (sampling ratio, propagation to origins), logs, the OTLP protocol, endpoint, timeout, and headers, and (7.4.0) the Prometheus scrape endpoint: on or off and its path (both restart-required) and whether a scrape needs a management token (applies live)
- **Forwarding** - **Trusted proxies** (addresses or CIDR ranges whose forwarding headers are trusted; empty trusts none), whether to trust `X-Forwarded-*` and `Forwarded` from them, and whether to send `X-Forwarded-For`, `-Proto`, `-Host`, and `-Port` upstream
- **CORS (global default)** - The CORS policy for endpoints without their own. Disabled by default
- **Error responses** - Replacement bodies, by status code, for responses Switchboard generates itself (400, 401, 403, 413, 429, 502, 503, 504, 505). Each template has a status, content type, and body, and can use `{status}`, `{error}`, `{message}`, `{description}`, and the request template variables such as `{request_id}`. Responses from origins are never altered
- **Session affinity** - **Affinity cookie secret**, used to sign affinity cookies. Set the same value on every instance. Empty generates a random secret at startup. **Generate** fills in a random value; **Clear stored secret** removes a stored value
- **Request history redaction** (7.4.0) - Rules applied to every endpoint's history records, slow requests, client breakdown, and log lines (same editor as the endpoint History section), and the **Hash key** of Hash rules (masked once stored; **Generate** fills in a random value). Without a hash key, one is derived from the management secret encryption key. Applies live; Authorization, cookies, and API keys are always redacted
- **Response cache** - Statistics for the running server's response cache, and purging
- **Automatic TLS certificate** - The certificate the running server serves, and renewing it now. On 7.4 servers it also shows the challenge type (and the DNS provider for DNS-01), why the next renewal happens (renew-before days, the ACME service's window, an immediate replacement such as after a revocation, changed host names, or no certificate yet), the renewal window the ACME service suggested, and a warning when renewal information could not be fetched
- **Blocked Headers** - A link to the [Blocked Headers](#blocked-headers) page, where the global list is managed

Shutdown, Forwarding, CORS, Error responses, the affinity cookie secret, and request history redaction apply live.

### API Explorer

Browse and call the management API from the dashboard. The explorer loads the server's management OpenAPI document (`/_sb/v1.0/openapi.json`, falling back to `/openapi.json` for older servers) and lists its operations by category, with configured system endpoints at the bottom.

1. Search for or select an operation
2. Fill in path and query parameters, add headers, and edit the request body (JSON bodies are checked before sending)
3. Click **Execute**. Requests that change data ask for confirmation first
4. Inspect the response on the **Body**, **Headers**, **Status & Timing**, and **Generated Code** tabs

System endpoints are loaded one page at a time; if there are more routes than are shown, search for a route to narrow the list. Recent requests are listed for reuse. If the document cannot be loaded, check that the server is reachable and the management API is enabled.

## Languages

The dashboard is available in English, Spanish, Portuguese, French, Italian, German, Mandarin Chinese, Cantonese, Japanese, Russian, Malay, Hindi, Arabic, and Persian. Arabic and Persian use a right-to-left layout.

Choose a language with the selector on the login screen or in the top bar. The choice is saved in the browser. Numbers, dates, durations, and sizes are formatted for the selected language.

## Keyboard Shortcuts

| Key | Action |
|-----|--------|
| `Esc` | Close modal |
| `Enter` | Submit form (in modals) |

## Troubleshooting

### Cannot Connect

1. Read the message on the login screen (see [Connecting to Switchboard](#connecting-to-switchboard))
2. Verify the Switchboard server is running
3. Check the server URL is correct (include the scheme and port). It must point at the management listener (port 9000 by default), not a gateway listener: a gateway listener does not serve the management API, and the browser reports a network or CORS error
4. Verify the token matches `Management.AdminToken` or an active credential without API key endpoints. For password sign-in, check that the user is active and has a password (see [Users](#users))
5. If the dashboard is served over HTTPS, the server URL must also use HTTPS

The management API always allows cross-origin requests, so the gateway's CORS settings do not affect the dashboard.

### Changes Not Reflected

Configuration changes are applied immediately, except settings marked **Restart required**. If changes don't appear:
1. Refresh the dashboard
2. Check whether Settings shows changes pending restart
3. Check the Switchboard server logs for errors
4. Verify the database is writable

### Request History Empty

1. Verify **Enable Request History** is on under Settings (`RequestHistory.Enable` in `sb.json`)
2. Make some requests through the gateway
3. Check that the database is configured correctly

## Security Considerations

1. **Use HTTPS** - Always use HTTPS in production
2. **Strong Token** - Use a long, random admin token
3. **Network Security** - Restrict access to the Management API
4. **Regular Rotation** - Periodically rotate admin tokens and credentials
5. **Least Privilege** - Give operators who only need to view the gateway read-only credentials
6. **Separate Gateway Keys** - Keep gateway API key credentials under their own users, apart from management credentials
