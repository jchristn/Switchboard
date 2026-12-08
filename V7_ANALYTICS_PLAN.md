# Switchboard v7 Analytics Plan

Status: **planned on `feature/v7.0`** (written 2026-12-07). Part of the v7.0.0 release; tracked as item `AN` in
[`V7_PLAN.md`](V7_PLAN.md).

v7 makes Switchboard a multiprotocol gateway: several HTTP listeners carrying REST, S3, WebSockets, server-sent
events, and gRPC over HTTP/1.1, HTTP/2, and HTTP/3, plus raw TCP listeners with optional PROXY protocol v2. The
dashboard does not yet show any of that as analytics. Today it has an Overview with all-time request counts and
one activity chart from request history, a request history page with a listener filter, current connection counts
on the TCP Endpoints page, and nothing at all for TCP traffic over time (Q3 left TCP to metrics and logs). Every
cross-protocol view lives in Grafana, which needs the telemetry stack.

This plan gives Switchboard a full set of built-in monitoring and analytics charts across every listener,
protocol, endpoint, and origin, modeled on the PepperX Analytics page (`~/Code/PepperX/ANALYTICS.md`,
`dashboard/src/views/AnalyticsView.jsx` and `views/analytics/`). Like PepperX, it needs no telemetry stack: a
single Switchboard on SQLite with nothing else running has it.

## How to use this plan

The plan has two parts:

- **Foundations (`F1` to `F9`)**: the recorder, storage, API, and page shell that every chart needs. They are not
  scored; they are prerequisites.
- **Surfaces (`AN-01` to `AN-65`)**: everything that could be shown, each scored for value (1 to 10, how much it
  helps an operator of a multiprotocol gateway) and simplicity (1 to 10, how little work it is once the
  foundations exist). The [scored table](#surfaces-ranked-by-total-score) is ordered by total score, highest
  first. Ties are broken by value.

To record progress, follow the rules in [`V7_PLAN.md`](V7_PLAN.md#how-to-use-this-plan): change the status in the
[status board](#status-board), tick tasks as they land (`- [x] F1.2 ... (name, date, commit)`), and add notes
under each item's **Log**. Strike out planned text that turned out wrong (`~~text~~`) and say why. Scores may be
revised; record the old and new score and the reason in the log.

Version numbers are not changed by any item here.

## Status board

| ID | Item | Depends on | Status |
|---|---|---|---|
| F1 | Recorder: per-minute accumulators and histograms | | Not started |
| F2 | Tiers, storage, retention, and cardinality limits | F1 | Not started |
| F3 | Gauge sampler | F2 | Not started |
| F4 | Analytics API: series, breakdown, histogram, gauges, catalog, reset | F2, F3 | Not started |
| F5 | Live route | F1 | Not started |
| F6 | Analytics page shell | F4 | Not started |
| F7 | Several instances on one database | F2 | Not started |
| F8 | Slow request store | F1 | Not started |
| F9 | Settings, self-telemetry, overhead budget, and documentation | F1 to F8 | Not started |
| F10 | Management API history tab | F6 | Not started |
| AN-A | Surfaces, wave A (rank 1 to 20) | F1 to F6 | Not started |
| AN-B | Surfaces, wave B (rank 21 to 47) | AN-A | Not started |
| AN-C | Surfaces, wave C (rank 48 to 65): candidates, each decided before work starts | AN-B | Not started |

## Decisions

| # | Decision | Date |
|---|---|---|
| AD1 | Analytics is built in and works without OpenTelemetry, Prometheus, or Grafana, as in PepperX. Grafana stays the fleet tool; analytics is the operator's view in the dashboard. | 2026-12-07 |
| AD2 | Analytics is recorded from pre-aggregated per-minute rollups, never from request history rows. Request history is sampled and per endpoint (H2), and TCP has no history (Q3), so history cannot be the source. | 2026-12-07 |
| AD3 | Every request and every TCP connection is recorded, whatever the request history policy says. History policy decides which rows are stored; it does not affect analytics. | 2026-12-07 |
| AD5 | AQ1: analytics is on by default (`Analytics.Enabled` true), inside the F9.3 overhead budget. | 2026-12-07 |
| AD6 | AQ2: Request History moves into the Analytics page as its first tab; the old route redirects with its query string. | 2026-12-07 |
| AD7 | AQ3: management API traffic gets its own Management API history tab in Analytics (F10), separate from gateway request history, and is not mixed into the gateway charts. The Analytics page's own polling is excluded from that history by default (`ManagementHistory.ExcludePaths`). | 2026-12-07 |
| AD8 | AQ4: `Analytics.CaptureClients` defaults to true, as in PepperX, and is documented as personal data; off, Top clients reports not applicable. | 2026-12-07 |
| AD10 | Every latency surface reports p50, p95, p99, p99.9, and average (plus maximum where it fits) for total time, time to first byte, and connection setup, from the mergeable histograms in F1.2. | 2026-12-07 |
| AD9 | AQ5: retention defaults follow PepperX: 1-minute buckets for 26 hours, 15-minute for 8 days, 60-minute for 35 days, 360-minute for 90 days. | 2026-12-07 |
| AD4 | The scope is every gateway listener (HTTP and TCP; management traffic per AD7), every client protocol, every endpoint and TCP endpoint, and every origin, on every Switchboard instance sharing the database. | 2026-12-07 |

## Open questions

| # | Question | Blocks | Answer |
|---|---|---|---|
| AQ1 | Is analytics on by default (`Analytics.Enabled`)? PepperX defaults to on. Recommendation: on, inside the overhead budget in F9. | F9 | Decided 2026-12-07, see AD5. |
| AQ2 | Does Request History move into the Analytics page as its first tab, with the old address redirecting, as PepperX did? Recommendation: yes. | F6 | Decided 2026-12-07, see AD6. |
| AQ3 | Is the management listener's own traffic recorded? PepperX excludes its analytics routes from analytics. Recommendation: record management traffic as its own listener, and exclude `/_sb/v1.0/analytics*` by default. | F1 | Decided 2026-12-07, see AD7. |
| AQ4 | Are client identities (IP address, User-Agent product token, credential name) captured for AN-49? Recommendation: an `Analytics.CaptureClients` setting, default on, as in PepperX, documented as personal data. | AN-49 | Decided 2026-12-07, see AD8. |
| AQ5 | Default retention per tier. Recommendation: PepperX's (1 minute for 26 hours, 15 minutes for 8 days, 60 minutes for 35 days, 360 minutes for 90 days). | F2 | Decided 2026-12-07, see AD9. |

## What is recorded

### One record per request or connection

Each HTTP request and each TCP connection produces one record, added to the open minute of every tier. Records
are never stored one by one (except slow requests, F8).

| Field | HTTP request | TCP connection |
|---|---|---|
| Instance | The Switchboard instance | The same |
| Listener | `ListenerId` of the HTTP listener | `Id` of the TCP listener |
| Protocol | See [Protocols](#protocols) | `Tcp`, or `TcpProxyV2` when the origin is sent a PROXY v2 header |
| Endpoint | Endpoint identifier, or `(none)` when no endpoint matched | TCP endpoint identifier |
| Origin | Origin identifier (a DNS instance rolls up to its origin), or `(none)` when no origin was reached | The same |
| Origin protocol | `Http11`, `Http2`, or `Http3` as negotiated | Not applicable |
| Status class | `Success`, `ClientError`, `ServerError` | `Relayed`, `RejectedLimit`, `RejectedFilter`, `ConnectFailed`, `Reset`, `Drained` |
| Status code | The HTTP status (and gRPC status for gRPC, AN-50) | Not applicable |
| Source of the response | `Origin`, or the Switchboard reason (`NoRoute`, `RateLimited`, `Blocked`, `Cors`, `IpFilter`, `Maintenance`, `Timeout`, `TooLarge`, `AuthFailed`, `Cache`) | Not applicable |
| Timings | Start, first byte, end, and time waiting on the origin | Accept, origin connected, close |
| Connection setup | On a new client connection: accept, TLS handshake done, first request parsed. On the origin side: pool wait, DNS lookup, TCP connect, TLS handshake, and whether the connection was new or reused | Accept to origin connected, split into DNS, TCP connect, and PROXY v2 header sent |
| Bytes | Request body bytes in, response body bytes out | Bytes client to origin, origin to client |

Each minute accumulator is keyed by instance, listener, protocol, endpoint, origin, origin protocol, status class,
and response source. It holds counts, byte sums, and histograms of first-byte time, total time, origin time,
request size, and response size (connection duration for TCP), plus connection setup histograms (client TLS
handshake, accept to first request, origin pool wait, DNS, TCP connect, origin TLS handshake) and a count of new
against reused origin connections.

### Protocols

| Protocol value | How it is recognized |
|---|---|
| `Http11`, `Http2`, `Http3` | The client connection's HTTP version, for a request that is none of the kinds below |
| `WebSocket` | A request upgraded to a WebSocket tunnel; one record when the tunnel closes, with its duration and bytes |
| `Sse` | A response with `Content-Type: text/event-stream`; one record when the stream ends |
| `Grpc` | A request with `Content-Type: application/grpc*` |
| `Tcp`, `TcpProxyV2` | A TCP listener connection |

The client HTTP version is kept as its own dimension too, so `Grpc` over HTTP/2 and HTTP/3 can be told apart.

### Timings per protocol

All timings are taken on the server with `Stopwatch.GetTimestamp()` and exclude the network between the client and
Switchboard.

| Protocol | Start | First byte | End | Origin time |
|---|---|---|---|---|
| HTTP (all versions), gRPC | Request headers parsed | Response status and headers handed to the client connection | Last body byte sent | From sending to the origin until the origin's response headers arrive |
| SSE | As HTTP | As HTTP (the stream opened) | The stream closed | As HTTP |
| WebSocket | Upgrade request parsed | Upgrade response sent | Tunnel closed | Until the origin accepted the upgrade |
| TCP | Connection accepted | Origin connection established | Both sides closed | Origin connect time |

Connection setup is measured separately from request timings and recorded only when a connection is opened:

| Phase | Measured from | To | Recorded per |
|---|---|---|---|
| Client TLS handshake | Connection accepted | Handshake complete | Listener, TLS version |
| Client first request | Connection accepted | First request headers parsed | Listener, client HTTP version |
| Origin pool wait | Request ready to send | A connection is available | Origin |
| Origin DNS | Lookup started | Address returned (0 for a literal address or a cached answer) | Origin |
| Origin TCP connect | Connect started | Socket connected | Origin |
| Origin TLS handshake | Socket connected | Handshake complete | Origin, negotiated protocol |
| TCP endpoint origin connect | Client connection accepted | Origin connected and the PROXY v2 header sent | TCP endpoint, origin |

Origin connection phases come from the `SocketsHttpHandler` `ConnectCallback` for HTTP/1.1 and HTTP/2. HTTP/3
opens QUIC connections with no callback (H1.6), so for HTTP/3 origins only the pool wait and the total setup
seen before the first byte are available; the API says so (`SetupMeasured: false`).

Gateway overhead (AN-16) is total time minus origin time minus the time spent sending the body, for requests that
reached an origin.

### Not recorded

- Request and response bodies and headers. Analytics never stores either.
- Management listener traffic, which has its own history (F10, AD7). `Analytics.ExcludePaths` can exclude gateway
  paths as well.
- CORS preflight `OPTIONS` requests answered by Switchboard, which are counted only in AN-23.
- Health checks Switchboard sends to origins, which are counted in the origin health surfaces, not as traffic.

### Relationship to request history and OpenTelemetry

- **Request history** answers "what exactly did that request send and receive", for HTTP endpoints whose history
  policy records them. **Analytics** answers "how much, how fast, and how often" for every listener and protocol.
  Charts click through to request history (AN-14).
- **OpenTelemetry metrics** (`switchboard_*`) are fleet tooling with alerting and correlation. Analytics counts
  the same requests as `switchboard_requests_total` and the same TCP connections as
  `switchboard_tcp_connections_total`, except excluded paths; F9 adds a test that they agree. Analytics adds no
  per-request instrument and no new labels to existing instruments.


## Foundations

### F1. Recorder

Status: Not started · Depends on: none

Modeled on PepperX `AnalyticsRecorder`, `AnalyticsStripe`, `AnalyticsSeriesHandle`, and its log-linear histogram.

- [ ] F1.1 A series key (instance, listener, protocol, client HTTP version, endpoint, origin, origin protocol,
      status class, response source) and a series handle resolved once per request or connection, so recording
      is interlocked adds on striped counters with no allocation in steady state.
- [ ] F1.2 The latency histogram: log-linear over microseconds, 16 sub-buckets per power of two, capped near 38
      hours, exact sum and maximum, mergeable by adding buckets (percentiles within 3.2%). Size histograms in
      power-of-two buckets from 0 to 2^40 bytes.
- [ ] F1.6 Connection setup record points: the listener's accept and TLS handshake, the first request on a new
      connection, and the origin `ConnectCallback` (DNS, TCP connect, TLS) and pool wait, as in
      [Timings per protocol](#timings-per-protocol). A setup histogram is updated only when a connection opens.
- [ ] F1.3 Record points in the gateway (HTTP, including Switchboard-generated responses with their reason), the
      WebSocket tunnel, the SSE relay, gRPC (status from trailers), and the TCP proxy (one record per connection at
      close). Classify the protocol as in [Protocols](#protocols).
- [ ] F1.4 With `Analytics.Enabled` off, recording is one volatile read and a return.
- [ ] F1.5 Unit tests: series keys, histogram accuracy against exact percentiles, merge exactness, concurrent
      recording from many threads, zero allocation per record (BenchmarkDotNet or allocation counter).

Log:

### F2. Tiers, storage, retention, and cardinality limits

Status: Not started · Depends on: F1

- [ ] F2.1 Four tiers aligned to UTC: 1, 15, 60, and 360 minutes, each fed at flush time so a minute and its hour
      never disagree. A flusher drains the recorder every `Analytics.FlushIntervalSeconds` (default 15).
- [ ] F2.2 Tables in both drivers, typed columns, guarded idempotent migrations: `analytics_rollups` (one row per
      tier, bucket, instance, and series, with counts, byte sums, and histograms as compact binary or arrays),
      `analytics_samples` (gauges), `analytics_slow_requests` (F8). Indexes on tier, bucket start, and each filter
      dimension. One write transaction per flush.
- [ ] F2.3 Retention per tier (AQ5) enforced by a janitor; the open bucket is read back on start so a restart
      neither drops nor double counts.
- [ ] F2.4 Cardinality: `Analytics.MaxSeries` (default 2000); series past it fold into `(other)` per dimension, and
      the catalog reports how many did. DNS instances always roll up to their origin.
- [ ] F2.5 Storage sizing documented for SQLite and PostgreSQL at 50, 200, and 2000 active series, measured.
- [ ] F2.6 Tests on both providers: flush, tier alignment, retention pruning, restart mid-bucket, overflow to
      `(other)`.

Log:

### F3. Gauge sampler

Status: Not started · Depends on: F2

- [ ] F3.1 Every `Analytics.SampleIntervalSeconds` (default 60), read existing state and store last, minimum,
      maximum, sum, and count per bucket: open connections per listener and protocol (with opened, closed, and an
      exact peak counted on connect and disconnect), WebSocket tunnels and SSE streams open, origin state
      (healthy, unhealthy, ejected, draining), origin active and pending requests, learned affinity sessions per
      origin, instance state (ready, draining, stopping), certificate days to expiry, shared store up, process CPU,
      working set, GC heap, thread pool queue.
- [ ] F3.2 A bucket with no reading is a gap, not a zero, and the API says so (`SampleCount: 0`).
- [ ] F3.3 Tests for each gauge with a fake clock.

Log:

### F4. Analytics API

Status: Not started · Depends on: F2, F3

Routes on the management listener under `/_sb/v1.0/analytics`, admin or read-only credentials, mirroring PepperX's
`/v1.0/admin/analytics/*` contract where it fits.

- [ ] F4.1 Common parameters: `range` (`hour`, `day`, `week`, `month`) or `fromUtc` and `toUtc`, `bucketMinutes`,
      and filters `instance`, `listener`, `protocol`, `endpoint`, `tcpEndpoint`, `origin`, `statusClass`,
      `source`, `excludeStatus`. Unknown values answer 400 naming the parameter.
- [ ] F4.2 `GET /analytics/series`: one metric (`requests`, `errors`, `bytesIn`, `bytesOut`, `latency` with
      `latency=total|ttfb|origin|overhead|clientTls|clientFirstRequest|originPoolWait|originDns|originConnect|originTls|tcpOriginConnect`)
      and `percentiles` (default `p50,p95,p99,p999,avg`; `max` on request) over time, optionally `groupBy` one dimension with `top` (1 to 50) and
      the rest as `(other)`. Every bucket present, the open one marked `Open`, `Partial` when data may be missing.
- [ ] F4.3 `GET /analytics/breakdown`: one row per value of a dimension with requests, errors, error rate, bytes,
      and percentiles, `orderBy`, `top` (1 to 50).
- [ ] F4.4 `GET /analytics/histogram`: the merged latency or size distribution for the filters.
- [ ] F4.5 `GET /analytics/gauges`: one gauge over time, `groupBy` where the gauge has a dimension.
- [ ] F4.6 `GET /analytics/catalog`: whether recording is on, the listeners, protocols, endpoints, origins, and
      instances seen in the window (each list capped with a count, C2 rules), the tiers with retention and oldest
      bucket, stored bytes, series count and overflow, and the settings.
- [ ] F4.7 `DELETE /analytics?confirm=true`: clears every tier and slow request; 400 without `confirm=true`.
- [ ] F4.8 Every response is bounded (C2 and `BACKEND_ARCHITECTURE.md` Retrieval and Enumeration): at most 1000
      points per series (400 beyond), at most 50 groups plus `(other)`, capped catalog lists with counts. The
      bounds are in the OpenAPI document and `REST_API.md`.
- [ ] F4.9 Integration tests for every route and every 400, on both providers.

Log:

### F5. Live route

Status: Not started · Depends on: F1

- [ ] F5.1 `GET /analytics/live`: read from memory now, not from rollups: requests per second over the last 10
      seconds, active requests, and open connections per listener and protocol, draining origins with requests in
      flight, TCP connections left and affinity pins held until (D23), the instance's own state, and the other
      instances' latest samples (no call to other instances).
- [ ] F5.2 Tests, including a drain in progress.

Log:

### F6. Analytics page shell

Status: Not started · Depends on: F4

Modeled on PepperX `AnalyticsView.jsx`, `AnalyticsToolbar.jsx`, `useAnalyticsParams.js`, `chartKit.jsx`, and the
chart components (`MultiLineChart`, `StackedAreaChart`, `StackedBarChart`, `HistogramChart`, `ChartFrame`).

- [ ] F6.1 A new Analytics page in the navigation with one route per view (`/analytics/:view`), the view selector,
      one range control (hour, day, week, month, custom window by dragging on a chart), filters filled from the
      catalog, auto refresh, and a refresh button, all above the charts and all in the URL (AN-38).
- [ ] F6.2 Views: Traffic, Protocols, Latency, Errors, Throughput, Connections, TCP, Origins, Resilience,
      Policies, Hotspots, Instances, Security, Live, and Request History as the first tab if AQ2 says so.
- [ ] F6.3 A chart kit following `DASHBOARD_STYLE_AND_USABILITY.md`: light and dark palettes with checked
      contrast, gaps drawn as gaps, accessible names and data tables behind every chart, tooltips on every
      metric, empty and loading states, 14 locales.
- [ ] F6.4 Click-through from any bucket or bar to Request History with the matching filters (AN-14).
- [ ] F6.5 Playwright visual QA (`npm run qa:visual`) for every view at 1280, 768, and 390 px, light and dark, with
      mocked API data.

Log:

### F7. Several instances on one database

Status: Not started · Depends on: F2

- [ ] F7.1 Every instance writes only its own rows; queries merge them, so a p99 is the p99 of every request on
      every instance.
- [ ] F7.2 `instance` filter and `groupBy=instance`; each response lists the instances that contributed, with last
      flush and whether they are alive (from the shared state store when configured, otherwise from the last flush).
- [ ] F7.3 Instance-wide gauges that would double count (origin state, certificate expiry) are sampled by one
      instance at a time, chosen as the live instance with the lowest identifier.
- [ ] F7.4 Tests with two instances on one SQLite file and one PostgreSQL database.

Log:

### F8. Slow request store

Status: Not started · Depends on: F1

- [ ] F8.1 Requests and TCP connections whose total time reaches `Analytics.SlowRequestThresholdMs` (default 1000
      for a gateway) are kept, at most `Analytics.SlowRequestMaxPerMinute` (default 60) per instance, for
      `Analytics.SlowRequestRetentionDays` (default 7).
- [ ] F8.2 `GET /analytics/slow-requests` and `POST /analytics/slow-requests/enumerate` with `EnumerationQuery`
      and `EnumerationResult<T>`, filters as F4.1, newest first.
- [ ] F8.3 Tests including the per-minute cap and retention.

Log:

### F9. Settings, self-telemetry, overhead budget, and documentation

Status: Not started · Depends on: F1 to F8

- [ ] F9.1 An `Analytics` settings section (`Enabled`, `FlushIntervalSeconds`, `SampleIntervalSeconds`, tier
      retentions, `MaxSeries`, `ExcludePaths`, slow request settings, `CaptureClients`), editable on the Settings
      page with the restart-required pattern where a change needs a restart.
- [ ] F9.2 Instruments about analytics itself: series, stored bytes, flushes, flush duration, overflow.
- [ ] F9.3 Overhead budget, enforced by B1: with analytics on, HTTP throughput at 64 workers drops by at most 3%
      and p99 rises by at most 5% against analytics off; TCP relay throughput by at most 2%. Recording allocates
      nothing per request.
- [ ] F9.4 A test that analytics counts agree with `switchboard_requests_total` and
      `switchboard_tcp_connections_total` over the same traffic.
- [ ] F9.5 `ANALYTICS.md` (what is recorded, timings per protocol, tiers, percentiles, settings, API, overhead,
      troubleshooting), `REST_API.md`, the Postman collection, `README.md`, `CHANGELOG.md`, and the dashboard
      guide.

Log:

### F10. Management API history tab

Status: Not started · Depends on: F6 · Decision AD7

Management API requests (dashboard and scripts on the management listener) get a history of their own, shown as a
Management API tab in Analytics next to the gateway Request History tab. Today management requests are not in
request history at all.

- [ ] F10.1 A `management_history` table in both drivers (typed columns: time, method, route template, path, status,
      duration, user or credential name, client address, success), with its own retention
      (`ManagementHistory.RetentionDays`, default 30) and `ManagementHistory.ExcludePaths` (default the analytics
      routes and the liveness and readiness paths, so the dashboard's polling does not fill it).
- [ ] F10.2 No request or response bodies by default; headers never include `Authorization` or cookies, and
      secrets in bodies are never stored (`no-secrets-in-logs`). An opt-in for bodies of write requests only, with
      the same masking the settings view uses.
- [ ] F10.3 `GET /management-history`, `POST /management-history/enumerate` (`EnumerationQuery` and
      `EnumerationResult<T>`, filters by user, route, method, status, time), and `GET /management-history/{id}`.
      Admin credentials only.
- [ ] F10.4 The Management API tab: KPI strip (requests, failures, distinct users), an activity chart with range
      control, filters, a paged table, and a detail modal, as the Request History tab.
- [ ] F10.5 Tests on both providers, including exclusion, masking, and retention.

Log:

## Surfaces

### Scoring

- **Value (1 to 10):** how much the surface helps someone operating Switchboard in front of a multiprotocol
  service such as PepperX: finding an outage, a slow path, a misbehaving client, or uneven load. 10 is something
  an operator looks at every day.
- **Simplicity (1 to 10):** how little work it is once F1 to F6 exist. 8 is a new chart over data the recorder
  already has; 5 needs a new record point or a new store; 3 needs an outside dependency.
- **Total:** value plus simplicity. The table is ordered by total, then by value.

### Surfaces ranked by total score

| Rank | ID | Surface | What it shows | View | Data | Value | Simplicity | Total | Depends on |
|---|---|---|---|---|---|---|---|---|---|
| 1 | AN-01 | Requests by listener | Stacked area of requests per minute, one band per HTTP listener and one per TCP listener (connections), with totals and the busiest bucket. | Traffic | Rollup | 10 | 8 | 18 | F1-F4 |
| 2 | AN-02 | Requests by protocol | Stacked area by client protocol: HTTP/1.1, HTTP/2, HTTP/3, WebSocket, SSE, gRPC, TCP relay, TCP with PROXY v2. Answers "what is this gateway actually carrying". | Protocols | Rollup | 10 | 7 | 17 | F1-F4 |
| 3 | AN-07 | Error rate over time | Client errors and server errors per minute, as counts and as a rate line, per listener, endpoint, or origin. A 404 toggle like PepperX's. | Errors | Rollup | 10 | 7 | 17 | F1-F4 |
| 4 | AN-64 | Time to first byte | Time to first byte as its own chart and table, with p50, p95, p99, p99.9, and average over time, per listener, protocol, endpoint, and origin, split into time waiting on the origin and time in Switchboard. | Latency | Rollup | 10 | 7 | 17 | F1-F4 |
| 5 | AN-03 | Listener KPI strip on Overview | One card per listener: requests or connections per second, error rate, p99, open connections, and a sparkline. Click opens Analytics filtered to that listener. | Overview | Rollup + live | 9 | 8 | 17 | F1-F5 |
| 6 | AN-04 | Live connections per listener | Open client connections right now on every listener (HTTP keep-alive, WebSocket tunnels, TCP relays), with the hour's peak. | Connections | Live | 9 | 8 | 17 | F5 |
| 7 | AN-05 | TCP connection outcomes | Stacked bars per TCP endpoint: relayed, rejected by limit, rejected by IP filter, origin connect failed, drained. | TCP | Rollup | 9 | 8 | 17 | F1-F4 |
| 8 | AN-08 | Latency percentiles | p50, p95, p99, p99.9, average, and maximum of total time over time, filterable by listener, protocol, endpoint, and origin, with time to first byte (AN-64) and connection setup (AN-65) one click away. | Latency | Rollup | 10 | 6 | 16 | F1-F4 |
| 9 | AN-06 | Status code breakdown | Bar chart of status codes and status classes per listener or endpoint, with Switchboard-generated responses (no route, rate limited, blocked, maintenance, timeout) split from origin responses. | Errors | Rollup | 9 | 7 | 16 | F1-F4 |
| 10 | AN-09 | Throughput by listener and protocol | Bytes in and out per second, stacked by listener or protocol, including TCP relay bytes and WebSocket tunnel bytes. | Throughput | Rollup | 9 | 7 | 16 | F1-F4 |
| 11 | AN-10 | Top endpoints table | Breakdown of HTTP and TCP endpoints by requests, errors, error rate, p99, and bytes, sortable, top N with the rest as (other). | Hotspots | Rollup | 9 | 7 | 16 | F1-F4 |
| 12 | AN-11 | Origin load distribution | Share of requests (HTTP) and connections (TCP) per origin within an endpoint, over time and as a table, to show whether load balancing is even. | Origins | Rollup | 9 | 7 | 16 | F1-F4 |
| 13 | AN-12 | Endpoint detail Analytics tab | The endpoint's own requests, errors, p99, status codes, and origin split, inside the endpoint detail view. | Endpoint detail | Rollup | 9 | 7 | 16 | F1-F4, AN-01 |
| 14 | AN-13 | Origin detail Analytics tab | Requests, errors, latency, health checks, ejections, and drains for one origin (and its DNS instances), inside the origin detail view. | Origin detail | Rollup + gauges | 9 | 7 | 16 | F1-F4 |
| 15 | AN-14 | Chart click-through to request history | Clicking a bucket or a bar opens Request History filtered to that window and dimension (listener, endpoint, origin, status). | All | Existing history | 8 | 8 | 16 | F6 |
| 16 | AN-15 | TCP bytes per TCP endpoint | Bytes client to origin and origin to client per TCP endpoint over time. | TCP | Rollup | 8 | 8 | 16 | F1-F4 |
| 17 | AN-18 | Origin health timeline | One row per origin: healthy, unhealthy, ejected, and draining as colored bands over time, with health check failures marked. | Origins | Gauges | 9 | 6 | 15 | F3 |
| 18 | AN-17 | Connection churn and peak | Connections opened and closed per minute and peak open connections, per listener and protocol, to spot clients that do not reuse connections. | Connections | Gauges | 8 | 7 | 15 | F3 |
| 19 | AN-19 | Origin latency by origin | p50 and p99 per origin over time, beside the EWMA that least-latency selection uses. | Origins | Rollup | 8 | 7 | 15 | F1-F4 |
| 20 | AN-20 | Retries, failovers, and retry budget | Retries, failovers to a backup tier, Retry-After honored, and retry budget exhausted per endpoint over time. | Resilience | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 21 | AN-21 | Rate limiting | Requests rate limited per endpoint and per key, and shared-store fallbacks (D20), over time. | Policies | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 22 | AN-22 | Response cache | Hit ratio, hits, misses, revalidations, stores, not-stored reasons, and bytes served from cache, per endpoint. | Policies | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 23 | AN-23 | Gateway rejections | Requests refused before an origin: no route match, blocked header, CORS rejection, IP filter, maintenance, request too large, per listener. | Errors | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 24 | AN-24 | WebSocket tunnels | Open tunnels, opened per minute, tunnel duration distribution, and bytes each way, per endpoint. | Protocols | Rollup + gauges | 8 | 7 | 15 | F1-F4 |
| 25 | AN-25 | Drain monitor | Live view of every draining origin and the instance drain: requests in flight, TCP connections left, affinity pins held until (D23), with a countdown. | Live | Live | 8 | 7 | 15 | F5 |
| 26 | AN-26 | TCP endpoint detail Analytics tab | Connections, outcomes, bytes, duration, and origin split for one TCP endpoint. | TCP endpoint detail | Rollup | 8 | 7 | 15 | F1-F4 |
| 27 | AN-27 | Listener detail Analytics tab | The listener's traffic, protocols, errors, latency, and connections inside the Listeners page. | Listener detail | Rollup | 8 | 7 | 15 | F1-F4 |
| 28 | AN-16 | Gateway overhead | Time spent in Switchboard (routing, policies, queueing for a connection) against time waiting on the origin, per endpoint, as two percentile lines. | Latency | Rollup | 9 | 5 | 14 | F1-F4 |
| 29 | AN-35 | Instance comparison | Any chart split by Switchboard instance, to see whether instances behind one address behave alike. | All | Rollup | 9 | 5 | 14 | F7 |
| 30 | AN-65 | Connection setup time | p50, p95, p99, p99.9, and average of connection setup on both sides. Client side, per listener: accept to TLS handshake done, and accept to first request (new connections only). Origin side, per origin: wait for a pooled connection, DNS lookup, TCP connect, TLS handshake, and the share of requests that opened a new connection rather than reusing one. TCP endpoints: accept to origin connected. | Latency | Rollup | 9 | 5 | 14 | F1-F4 |
| 31 | AN-33 | Slow requests | A paged list of requests past a threshold, newest first: listener, protocol, endpoint, origin, status, first byte, total, bytes. Kept separately from request history, so it covers sampled-out requests. | Latency | Slow request store | 8 | 6 | 14 | F8 |
| 32 | AN-34 | Affinity and sessions | Active learned sessions (MCP-Session-Id) per origin, affinity hits and misses, cookie pins, and pins moved by drains. | Resilience | Rollup + gauges | 8 | 6 | 14 | F1-F4 |
| 33 | AN-36 | Capacity against limits | Open connections against MaxConnections per listener and TCP endpoint, and requests against connection and request limits, as utilization percentages. | Connections | Gauges | 8 | 6 | 14 | F3 |
| 34 | AN-37 | Live now | Requests per second over the last 10 seconds, active requests, and open connections per listener, read from memory, refreshed every few seconds. | Live | Live | 8 | 6 | 14 | F5 |
| 35 | AN-28 | Timeouts by kind | Connect, first byte, idle, and total timeouts per endpoint and origin over time. | Errors | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 36 | AN-29 | Origin connection pressure | Active and pending requests per origin (the existing gauges) over time, with the endpoint's limits drawn as lines. | Origins | Gauges | 7 | 7 | 14 | F3 |
| 37 | AN-30 | Auth failures | Authentication failures by endpoint and scheme (API key, JWT, basic), and management logins, over time. | Policies | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 38 | AN-31 | Ejections, early returns, and backoffs | Passive ejections per origin over time with early returns (D25) and backoff doublings marked. | Resilience | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 39 | AN-32 | Instance readiness and uptime | Each Switchboard instance sharing the database: ready, draining, or stopping; uptime; last flush; version. | Instances | Gauges | 7 | 7 | 14 | F3, F7 |
| 40 | AN-38 | Shareable links and range control | Range (hour, day, week, month, custom) and filters in the URL so one link reproduces a view, with a copy-link menu. | All | Client | 6 | 8 | 14 | F6 |
| 41 | AN-39 | ACME certificates | Days until expiry per certificate, renewals and failures over time, names excluded by the 100-name cap. | Security | Gauges | 6 | 8 | 14 | F3 |
| 42 | AN-42 | Process resources | CPU, working set, GC heap and pauses, thread pool queue, and open handles per instance. | Instances | Gauges | 7 | 6 | 13 | F3 |
| 43 | AN-45 | TCP connection duration | Distribution of TCP connection lifetimes per TCP endpoint, as a histogram and percentiles. | TCP | Rollup | 7 | 6 | 13 | F1-F4 |
| 44 | AN-40 | Origin protocol mix | Requests to origins by negotiated protocol (HTTP/1.1, HTTP/2, HTTP/3), HTTP/3 downgrades (D29), and protocol fallbacks. | Protocols | Rollup counters | 6 | 7 | 13 | F1-F4 |
| 45 | AN-41 | Shared state store | Shared store up or down, operation latency, and failures (Redis or PepperX), over time. | Instances | Rollup counters | 6 | 7 | 13 | F1-F4 |
| 46 | AN-44 | Grafana links | Each panel links to the matching Grafana dashboard panel when telemetry is enabled. | All | Client | 5 | 8 | 13 | F6 |
| 47 | AN-55 | Attention items from analytics | Overview attention items for an error spike, a p99 jump, or a listener with no traffic, compared with the previous period. | Overview | Rollup | 8 | 4 | 12 | F1-F4 |
| 48 | AN-49 | Top clients | The busiest clients per listener by IP address, User-Agent product token, and credential, counted with a bounded sketch and switchable off for privacy. | Hotspots | Sketch | 7 | 5 | 12 | F1-F4 |
| 49 | AN-50 | gRPC status codes | grpc-status values per gRPC endpoint and method, split from the HTTP status. | Errors | Rollup | 7 | 5 | 12 | F1-F4 |
| 50 | AN-43 | Top hosts | The busiest Host header values per listener, counted with a bounded sketch. | Hotspots | Sketch | 6 | 6 | 12 | F1-F4 |
| 51 | AN-46 | Request and response sizes | Size distributions (power-of-two buckets) per endpoint, with averages and p95. | Throughput | Rollup | 6 | 6 | 12 | F1-F4 |
| 52 | AN-51 | SSE streams | Open server-sent event streams, stream duration, and events relayed per endpoint. | Protocols | Rollup + gauges | 6 | 6 | 12 | F1-F4 |
| 53 | AN-47 | Compression | Responses compressed, bytes saved, and requests decompressed, per endpoint. | Policies | Rollup counters | 5 | 7 | 12 | F1-F4 |
| 54 | AN-48 | History capture | Request history rows written, sampled out, dropped, and queue depth, per listener and endpoint. | Instances | Rollup counters | 5 | 7 | 12 | F1-F4 |
| 55 | AN-52 | Management API usage | Management API requests by route group and user, logins, and failed logins. | Security | Rollup | 5 | 7 | 12 | F1-F4 |
| 56 | AN-56 | Analytics in the SDK | SwitchboardClient methods for series, breakdown, histogram, gauges, live, and slow requests. | SDK | Rollup | 5 | 7 | 12 | F1-F4 |
| 57 | AN-53 | PROXY v2 usage | Connections sent with PROXY v2 per TCP endpoint and origin, and its byte cost. | TCP | Rollup counters | 4 | 8 | 12 | F1-F4 |
| 58 | AN-60 | Service level objectives | Per-endpoint availability and latency objectives with error budget burn charts. | Overview | Rollup | 7 | 4 | 11 | F1-F4 |
| 59 | AN-54 | Client TLS | TLS handshakes and failures per listener, TLS versions and cipher suites negotiated, mutual TLS failures. | Security | Rollup counters | 6 | 5 | 11 | F1-F4 |
| 60 | AN-57 | Period comparison | Overlay the previous period (same hour yesterday, same day last week) on any time series. | All | Rollup | 6 | 5 | 11 | F1-F4 |
| 61 | AN-58 | DNS instance changes | Addresses added and removed per expanded origin over time, with resolution latency and failures. | Origins | Rollup counters | 5 | 6 | 11 | F1-F4 |
| 62 | AN-59 | Streamed large bodies | Requests and responses over a size threshold (for example 100 MiB) per endpoint, with their duration. | Throughput | Rollup | 4 | 7 | 11 | F1-F4 |
| 63 | AN-61 | Analytics in an MCP tool | A read-only management MCP tool with the analytics views, like pepperx_analytics, for agents. | SDK | Rollup | 4 | 4 | 8 | F1-F4, an MCP surface |
| 64 | AN-62 | Capacity projections | Growth rate and projected date a listener reaches its connection limit. | Connections | Gauges | 3 | 5 | 8 | F3 |
| 65 | AN-63 | Client geography | Requests per country from client IP addresses, using a GeoIP database the operator supplies. | Hotspots | Rollup | 4 | 3 | 7 | F1-F4, GeoIP |

### Surface checklist

Tick each surface when its chart, API support, tests (component test and a visual QA page), tooltips, and 14
locales are merged. Waves follow the rank: wave A is rank 1 to 20, wave B rank 21 to 47, wave C rank 48 to 65. AN-65 (connection setup time) is pulled into wave A at the maintainer's request (2026-12-07),
whatever its rank.
Wave C items are candidates: confirm each with the maintainer before starting.

- [ ] AN-01 Requests by listener (total 18).
- [ ] AN-02 Requests by protocol (total 17).
- [ ] AN-07 Error rate over time (total 17).
- [ ] AN-64 Time to first byte (total 17).
- [ ] AN-03 Listener KPI strip on Overview (total 17).
- [ ] AN-04 Live connections per listener (total 17).
- [ ] AN-05 TCP connection outcomes (total 17).
- [ ] AN-08 Latency percentiles (total 16).
- [ ] AN-06 Status code breakdown (total 16).
- [ ] AN-09 Throughput by listener and protocol (total 16).
- [ ] AN-10 Top endpoints table (total 16).
- [ ] AN-11 Origin load distribution (total 16).
- [ ] AN-12 Endpoint detail Analytics tab (total 16).
- [ ] AN-13 Origin detail Analytics tab (total 16).
- [ ] AN-14 Chart click-through to request history (total 16).
- [ ] AN-15 TCP bytes per TCP endpoint (total 16).
- [ ] AN-18 Origin health timeline (total 15).
- [ ] AN-17 Connection churn and peak (total 15).
- [ ] AN-19 Origin latency by origin (total 15).
- [ ] AN-20 Retries, failovers, and retry budget (total 15).
- [ ] AN-21 Rate limiting (total 15).
- [ ] AN-22 Response cache (total 15).
- [ ] AN-23 Gateway rejections (total 15).
- [ ] AN-24 WebSocket tunnels (total 15).
- [ ] AN-25 Drain monitor (total 15).
- [ ] AN-26 TCP endpoint detail Analytics tab (total 15).
- [ ] AN-27 Listener detail Analytics tab (total 15).
- [ ] AN-16 Gateway overhead (total 14).
- [ ] AN-35 Instance comparison (total 14).
- [ ] AN-65 Connection setup time (total 14).
- [ ] AN-33 Slow requests (total 14).
- [ ] AN-34 Affinity and sessions (total 14).
- [ ] AN-36 Capacity against limits (total 14).
- [ ] AN-37 Live now (total 14).
- [ ] AN-28 Timeouts by kind (total 14).
- [ ] AN-29 Origin connection pressure (total 14).
- [ ] AN-30 Auth failures (total 14).
- [ ] AN-31 Ejections, early returns, and backoffs (total 14).
- [ ] AN-32 Instance readiness and uptime (total 14).
- [ ] AN-38 Shareable links and range control (total 14).
- [ ] AN-39 ACME certificates (total 14).
- [ ] AN-42 Process resources (total 13).
- [ ] AN-45 TCP connection duration (total 13).
- [ ] AN-40 Origin protocol mix (total 13).
- [ ] AN-41 Shared state store (total 13).
- [ ] AN-44 Grafana links (total 13).
- [ ] AN-55 Attention items from analytics (total 12).
- [ ] AN-49 Top clients (total 12).
- [ ] AN-50 gRPC status codes (total 12).
- [ ] AN-43 Top hosts (total 12).
- [ ] AN-46 Request and response sizes (total 12).
- [ ] AN-51 SSE streams (total 12).
- [ ] AN-47 Compression (total 12).
- [ ] AN-48 History capture (total 12).
- [ ] AN-52 Management API usage (total 12).
- [ ] AN-56 Analytics in the SDK (total 12).
- [ ] AN-53 PROXY v2 usage (total 12).
- [ ] AN-60 Service level objectives (total 11).
- [ ] AN-54 Client TLS (total 11).
- [ ] AN-57 Period comparison (total 11).
- [ ] AN-58 DNS instance changes (total 11).
- [ ] AN-59 Streamed large bodies (total 11).
- [ ] AN-61 Analytics in an MCP tool (total 8).
- [ ] AN-62 Capacity projections (total 8).
- [ ] AN-63 Client geography (total 7).

## Acceptance criteria

- Against the PepperX compose stack (two PepperX nodes behind Switchboard with the REST, S3, WebSocket, MCP HTTP,
  RESP, and MCP TCP surfaces on their own listeners, R3), every listener and every protocol shows up on the
  Traffic, Protocols, Latency, Errors, Connections, and TCP views within one flush interval, and the counts agree
  with `switchboard_requests_total` and `switchboard_tcp_connections_total`.
- A rolling restart through the drain API is visible on the Live view (AN-25) and on the origin health timeline
  (AN-18).
- Two Switchboard instances on one database show merged totals, and `groupBy=instance` splits them (AN-35).
- The overhead budget in F9.3 holds in the B1 benchmark gate.
- Every analytics response is bounded as F4.8 says.

## Requirements compliance

| Requirement | Position |
|---|---|
| `BACKEND_ARCHITECTURE.md` Retrieval and Enumeration | Series and breakdowns are aggregate objects with bounded lists (F4.8). Slow requests are an enumeration with `EnumerationQuery` and `EnumerationResult<T>` (F8.2). Catalog lists are capped with counts. |
| Structured persistence (no catch-all JSON columns) | Rollups, samples, and slow requests use typed columns. Histograms are stored as a fixed-layout binary column, documented in `ANALYTICS.md`. |
| Supported databases | SQLite and PostgreSQL, with guarded migrations in both drivers. |
| `TELEMETRY_REQUIREMENTS.md` | New instruments use the `switchboard_` prefix and add no high-cardinality labels. |
| `DASHBOARD_STYLE_AND_USABILITY.md` | Range controls, click-through to request history, tooltips, light and dark palettes, 14 locales, visual QA at three widths. |
| `BENCHMARKING.md` | The overhead budget is a gate in B1. |
| `WRITING_DOCUMENTS.md` | No em-dashes; `ANALYTICS.md` follows the PepperX document's structure. |

## Where PepperX's design is reused and where it differs

| PepperX | Switchboard |
|---|---|
| Protocols `Rest`, `S3`, `Resp`, `Websocket`, `McpHttp`, `McpTcp` | Protocols are wire protocols (`Http11`, `Http2`, `Http3`, `WebSocket`, `Sse`, `Grpc`, `Tcp`, `TcpProxyV2`); the application protocol behind them is told apart by listener and endpoint |
| Operations from fixed tables (routes, S3 operations, RESP commands, MCP tools) | Endpoints and TCP endpoints, which the operator defines; bounded by `MaxSeries` |
| Containers and top keys | Origins, endpoints, hosts, and clients; no key capture |
| Nodes | Switchboard instances sharing one database |
| Memory mode store in process | Always stored in the configured database (SQLite or PostgreSQL) |
| Capacity, keyspace, uploads, inventory views | Not applicable; replaced by Origins, Resilience, Policies, and TCP views |
