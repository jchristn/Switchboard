# Switchboard v7 Analytics Plan

Status: **planned on `feature/v7.0`** (written 2026-12-07). Part of the v7.0.0 release; tracked as item `AN` in
[`V7_PLAN.md`](../V7_PLAN.md).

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

- **Foundations (`F1` to `F13`)**: the recorder, storage, API, and page shell that every chart needs. They are not
  scored; they are prerequisites.
- **Surfaces (`AN-01` to `AN-69`)**: everything that could be shown, each scored for value (1 to 10, how much it
  helps an operator of a multiprotocol gateway) and simplicity (1 to 10, how little work it is once the
  foundations exist). The [scored table](#surfaces-ranked-by-total-score) is ordered by total score, highest
  first. Ties are broken by value.

To record progress, follow the rules in [`V7_PLAN.md`](../V7_PLAN.md#how-to-use-this-plan): change the status in the
[status board](#status-board), tick tasks as they land (`- [x] F1.2 ... (name, date, commit)`), and add notes
under each item's **Log**. Strike out planned text that turned out wrong (`~~text~~`) and say why. Scores may be
revised; record the old and new score and the reason in the log.

Version numbers are not changed by any item here.

## Status board

| ID | Item | Depends on | Status |
|---|---|---|---|
| F1 | Recorder: per-minute accumulators and histograms | | Done (a76ffb5); client-side setup timing needs a Watson hook |
| F2 | Tiers, storage, retention, and cardinality limits | F1 | Done (a76ffb5; F2.5 e0ee969) |
| F3 | Gauge sampler | F2 | Done (604459e) |
| F4 | Analytics API: series, breakdown, histogram, gauges, catalog, reset | F2, F3 | Done (2646e66; gauges wired 604459e) |
| F5 | Live route | F1 | Done (2646e66) |
| F6 | Analytics page shell | F4 | Done (c798051) |
| F7 | Several instances on one database | F2 | Done (a76ffb5) |
| F8 | Slow request store | F1 | Done (604459e) |
| F9 | Settings, self-telemetry, overhead budget, and documentation | F1 to F8 | Done (e0ee969; F9.3 measured 2026-12-08) |
| F10 | Management API history tab | F6 | Done (fcd2603); page moves into Analytics with F6 |
| F11 | TCP session history | F1 | Done (a76ffb5) |
| F12 | TCP telemetry additions | F11.2 | Done (a76ffb5) |
| F13 | Grafana dashboards reorganized by protocol | F12 | Done (ef3bf32) |
| AN-A | Surfaces, wave A (rank 1 to 22) | F1 to F6 | Done (1590646) |
| AN-B | Surfaces, wave B (rank 23 to 50) | AN-A | Done (378c509) |
| AN-C | Surfaces, wave C (rank 51 to 69): the twelve breakdowns in AD16; seven deferred | AN-B | Done; seven deferred (AD16) |

## Execution order

1. The API contract in `ANALYTICS.md` (part of F9.5), with F10 and F11/F12 in parallel, since they do not depend on
   the recorder.
2. Backend core F1, F2, F7 and the page shell F6 against the contract with mocked data, in parallel.
3. F3, F4, F5, F8 on the core; F13 on F12.
4. Wave A surfaces by view group, then wave B, then the wave C breakdowns (AD16); F9 overhead budget in B1.

## Decisions

| # | Decision | Date |
|---|---|---|
| AD1 | Analytics is built in and works without OpenTelemetry, Prometheus, or Grafana, as in PepperX. Grafana stays the fleet tool; analytics is the operator's view in the dashboard. | 2026-12-07 |
| AD2 | Analytics is recorded from pre-aggregated per-minute rollups, never from request history rows. Request history is sampled and per endpoint (H2), and TCP has no history (Q3), so history cannot be the source. | 2026-12-07 |
| AD3 | Every request and every TCP connection is recorded, whatever the request history policy says. History policy decides which rows are stored; it does not affect analytics. | 2026-12-07 |
| AD5 | AQ1: analytics is on by default (`Analytics.Enable` true), inside the F9.3 overhead budget. | 2026-12-07 |
| AD6 | AQ2: Request History moves into the Analytics page as its first tab; the old route redirects with its query string. | 2026-12-07 |
| AD7 | AQ3: management API traffic gets its own Management API history tab in Analytics (F10), separate from gateway request history, and is not mixed into the gateway charts. The Analytics page's own polling is excluded from that history by default (`ManagementHistory.ExcludePaths`). | 2026-12-07 |
| AD8 | AQ4: `Analytics.CaptureClients` defaults to true, as in PepperX, and is documented as personal data; off, Top clients reports not applicable. | 2026-12-07 |
| AD10 | Every latency surface reports p50, p95, p99, p99.9, and average (plus maximum where it fits) for total time, time to first byte, and connection setup, from the mergeable histograms in F1.2. | 2026-12-07 |
| AD11 | TCP gets a per-connection session history (F11), written at close, with a live table of open connections, parallel to request history. This supersedes Q3 in `V7_PLAN.md` (D32). The H2.4 TCP history policy governs its rows. | 2026-12-07 |
| AD12 | TCP connections are classified by one close-reason enum and five outcome groups (F11.2), used by the rollups, the session history, telemetry, and every TCP chart. | 2026-12-07 |
| AD13 | The provisioned Grafana dashboards are reorganized into folders by protocol (HTTP, TCP, shared), keeping the UIDs of dashboards that moved whole (F13). | 2026-12-07 |
| AD14 | TCP instruments requested for Prometheus map onto existing `switchboard_tcp_*` instruments where they exist; only connect duration, connection bytes, and failovers are new (F12). | 2026-12-07 |
| AD15 | The built-in charts reuse the dashboard's existing patterns: KPI tiles as on the Overview, `ActivityChart` and its zero-filled, bucket-aligned grid, and the `/timeseries` bucket shape, extended rather than replaced. | 2026-12-07 |
| AD16 | Wave C scope for v7.0: the twelve breakdown surfaces are built (AN-43, AN-46, AN-47, AN-48, AN-49, AN-50, AN-51, AN-52, AN-53, AN-54, AN-58, AN-59). Deferred past v7.0: AN-55 attention items, AN-57 period comparison, AN-60 service level objectives, AN-56 analytics in the SDK, AN-61 MCP tool, AN-62 capacity projections, AN-63 client geography. | 2026-12-07 |
| AD17 | AQ6: SNI capture on TCP listeners (F11.7) is in v7.0, on by default (`CaptureSni` true), and can be turned off per TCP listener. | 2026-12-07 |
| AD18 | Contract additions accepted (`ANALYTICS.md`): HTTP status code in the series key, response source `NoOrigin`, named event counters read with `metric=counter`, slow TCP connections judged by time to origin connected, settings `Analytics.InstanceId`, `RecorderStripes`, `LargeBodyThresholdBytes`, `ManagementHistory.CaptureWriteRequestBodies`, `MaxRequestBodySize`, `/management-history/stats` and `/timeseries`, SNI peek bounded at 16389 bytes or 250 ms. New top-level settings sections use `Enable` (as `RequestHistory.Enable`, `Telemetry.Enable`, `Acme.Enable`); policy objects keep `Enabled` (as `HistoryPolicy`). | 2026-12-07 |
| AD19 | Client-side connection setup (`clientTls`, `clientFirstRequest`) is deferred past v7.0: Watson 8.0.1 gives no accept or handshake timestamps and .NET 10 has no TLS metric. The chart says it is not measured. Origin-side setup (pool wait with handler queue time, DNS, connect, TLS) and time to first byte are complete. The Watson change that would enable it is in the F1 log. | 2026-12-07 |
| AD20 | Defaults stay: `CaptureClients` on and the tier retention unchanged. Storage use becomes first class (AN-70): the dashboard and the analytics API show how much database Switchboard uses (analytics tables, request history, TCP session history, management history), how fast it grows, where it will settle at the configured retention, and tips to reduce it with the estimated saving of each. | 2026-12-08 |
| AD9 | AQ5: retention defaults follow PepperX: 1-minute buckets for 26 hours, 15-minute for 8 days, 60-minute for 35 days, 360-minute for 90 days. | 2026-12-07 |
| AD4 | The scope is every gateway listener (HTTP and TCP; management traffic per AD7), every client protocol, every endpoint and TCP endpoint, and every origin, on every Switchboard instance sharing the database. | 2026-12-07 |

## Open questions

| # | Question | Blocks | Answer |
|---|---|---|---|
| AQ1 | Is analytics on by default (`Analytics.Enable`)? PepperX defaults to on. Recommendation: on, inside the overhead budget in F9. | F9 | Decided 2026-12-07, see AD5. |
| AQ2 | Does Request History move into the Analytics page as its first tab, with the old address redirecting, as PepperX did? Recommendation: yes. | F6 | Decided 2026-12-07, see AD6. |
| AQ3 | Is the management listener's own traffic recorded? PepperX excludes its analytics routes from analytics. Recommendation: record management traffic as its own listener, and exclude `/_sb/v1.0/analytics*` by default. | F1 | Decided 2026-12-07, see AD7. |
| AQ4 | Are client identities (IP address, User-Agent product token, credential name) captured for AN-49? Recommendation: an `Analytics.CaptureClients` setting, default on, as in PepperX, documented as personal data. | AN-49 | Decided 2026-12-07, see AD8. |
| AQ6 | Is optional SNI capture on TCP listeners (F11.7) in v7.0? It peeks the TLS ClientHello without terminating TLS. Recommendation: yes, off by default. | F11.7 | Decided 2026-12-07, see AD17. |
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
| Status class | `Success`, `ClientError`, `ServerError` | Close reason and outcome group (F11.2) |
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

- [x] F1.1 A series key (instance, listener, protocol, client HTTP version, endpoint, origin, origin protocol,
      status class, response source) and a series handle resolved once per request or connection, so recording
      is interlocked adds on striped counters with no allocation in steady state.
- [x] F1.2 The latency histogram: log-linear over microseconds, 16 sub-buckets per power of two, capped near 38
      hours, exact sum and maximum, mergeable by adding buckets (percentiles within 3.2%). Size histograms in
      power-of-two buckets from 0 to 2^40 bytes.
- [x] F1.6 Connection setup record points: the listener's accept and TLS handshake, the first request on a new
      connection, and the origin `ConnectCallback` (DNS, TCP connect, TLS) and pool wait, as in
      [Timings per protocol](#timings-per-protocol). A setup histogram is updated only when a connection opens.
- [x] F1.3 Record points in the gateway (HTTP, including Switchboard-generated responses with their reason), the
      WebSocket tunnel, the SSE relay, gRPC (status from trailers), and the TCP proxy (one record per connection at
      close). Classify the protocol as in [Protocols](#protocols).
- [x] F1.4 With `Analytics.Enable` off, recording is one volatile read and a return.
- [x] F1.5 Unit tests: series keys, histogram accuracy against exact percentiles, merge exactness, concurrent
      recording from many threads, zero allocation per record (BenchmarkDotNet or allocation counter).

Log:

- 2026-12-07: F1.6 origin side done (v7-an-setup-timing f10ee9a, merged 7d187c1). `originTls` timed on every HTTP/1.1 and HTTP/2 https origin (TLS made in the default pool's ConnectCallback); `originPoolWait` adds the handler queue time (`http.client.request.time_in_queue`, `OriginQueueTimeListener`). Client side deferred (AD19). The Watson change: take a Stopwatch timestamp after `AcceptTcpClientAsync` and after `AuthenticateAsServerAsync`; add `AcceptedTimestamp`, `TlsHandshakeCompletedTimestamp`, `TlsProtocol`, `CipherSuite`, and `RequestIndex` to `ConnectionMetadata`; optionally pass `ctx.Connection.Guid` to `ConnectionReceived`.

- 2026-12-07: Done (v7-an-core, merged a76ffb5). Recorder, histograms and codec, record points for HTTP, cache, WebSocket, SSE, gRPC, TCP, origin and TCP setup timing; zero allocation and the Enable-off read tested. Gaps: `clientTls` and `clientFirstRequest` need an accept/handshake hook in Watson; origin TLS timed only on own-TLS clients; pool wait is the `MaxParallelRequests` wait; `PeakConcurrent` not yet; most catalog counters not yet wired; status code, host, and client sketches not yet stored.

### F2. Tiers, storage, retention, and cardinality limits

Status: Not started · Depends on: F1

- [x] F2.1 Four tiers aligned to UTC: 1, 15, 60, and 360 minutes, each fed at flush time so a minute and its hour
      never disagree. A flusher drains the recorder every `Analytics.FlushIntervalSeconds` (default 15).
- [x] F2.2 Tables in both drivers, typed columns, guarded idempotent migrations: `analytics_rollups` (one row per
      tier, bucket, instance, and series, with counts, byte sums, and histograms as compact binary or arrays),
      `analytics_samples` (gauges), `analytics_slow_requests` (F8). Indexes on tier, bucket start, and each filter
      dimension. One write transaction per flush.
- [x] F2.3 Retention per tier (AQ5) enforced by a janitor; the open bucket is read back on start so a restart
      neither drops nor double counts.
- [x] F2.4 Cardinality: `Analytics.MaxSeries` (default 2000); series past it fold into `(other)` per dimension, and
      the catalog reports how many did. DNS instances always roll up to their origin.
- [x] F2.5 Storage sizing documented for SQLite and PostgreSQL at 50, 200, and 2000 active series, measured.
- [x] F2.6 Tests on both providers: flush, tier alignment, retention pruning, restart mid-bucket, overflow to
      `(other)`.

Log:

- 2026-12-07: Done (v7-an-core, merged a76ffb5). Four tiers, one transaction per flush, restart read-back, janitor, MaxSeries overflow; tables `analytics_rollups`, `analytics_setup_rollups`, `analytics_counters`, `analytics_dimension_counts`, `analytics_instances`; tested on both providers. F2.5 sizing open.

### F3. Gauge sampler

Status: Not started · Depends on: F2

- [x] F3.1 Every `Analytics.SampleIntervalSeconds` (default 60), read existing state and store last, minimum,
      maximum, sum, and count per bucket: open connections per listener and protocol (with opened, closed, and an
      exact peak counted on connect and disconnect), WebSocket tunnels and SSE streams open, origin state
      (healthy, unhealthy, ejected, draining), origin active and pending requests, learned affinity sessions per
      origin, instance state (ready, draining, stopping), certificate days to expiry, shared store up, process CPU,
      working set, GC heap, thread pool queue.
- [x] F3.2 A bucket with no reading is a gap, not a zero, and the API says so (`SampleCount: 0`).
- [x] F3.3 Tests for each gauge with a fake clock.

Log:

- 2026-12-07: Done (v7-an-gauges 0f4c810, 20ba532; merged 604459e). Gauge sampler into `analytics_samples` for all tiers, instance and shared scope (lowest live instance), gaps for missing readings; wired to `/analytics/gauges`. Also: named counters at their sources, dimension counts (status, host, user agent, and with CaptureClients the client and credential), `PeakConcurrent` per series, gRPC status names including Switchboard's own errors. V7Unit_AnalyticsGauges, V7Int_AnalyticsGauges on both providers. Not yet wired: affinity session count, shared store operations, TLS handshakes, SSE events, PROXY v2 header bytes, affinity counters, protocol fallbacks, backoff doublings, rate-limit store fallbacks, `TimeoutsTotal`; the gauge route applies the instance filter to shared gauges.

### F4. Analytics API

Status: Not started · Depends on: F2, F3

Routes on the management listener under `/_sb/v1.0/analytics`, admin or read-only credentials, mirroring PepperX's
`/v1.0/admin/analytics/*` contract where it fits.

- [x] F4.1 Common parameters: `range` (`hour`, `day`, `week`, `month`) or `fromUtc` and `toUtc`, `bucketMinutes`,
      and filters `instance`, `listener`, `protocol`, `endpoint`, `tcpEndpoint`, `origin`, `statusClass`,
      `source`, `excludeStatus`. Unknown values answer 400 naming the parameter.
- [x] F4.2 `GET /analytics/series`: one metric (`requests`, `errors`, `bytesIn`, `bytesOut`, `latency` with
      `latency=total|ttfb|origin|overhead|clientTls|clientFirstRequest|originPoolWait|originDns|originConnect|originTls|tcpOriginConnect`)
      and `percentiles` (default `p50,p95,p99,p999,avg`; `max` on request) over time, optionally `groupBy` one dimension with `top` (1 to 50) and
      the rest as `(other)`. Every bucket present, the open one marked `Open`, `Partial` when data may be missing.
- [x] F4.3 `GET /analytics/breakdown`: one row per value of a dimension with requests, errors, error rate, bytes,
      and percentiles, `orderBy`, `top` (1 to 50).
- [x] F4.4 `GET /analytics/histogram`: the merged latency or size distribution for the filters.
- [x] F4.5 `GET /analytics/gauges`: one gauge over time, `groupBy` where the gauge has a dimension.
- [x] F4.6 `GET /analytics/catalog`: whether recording is on, the listeners, protocols, endpoints, origins, and
      instances seen in the window (each list capped with a count, C2 rules), the tiers with retention and oldest
      bucket, stored bytes, series count and overflow, and the settings.
- [x] F4.7 `DELETE /analytics?confirm=true`: clears every tier and slow request; 400 without `confirm=true`.
- [x] F4.8 Every response is bounded (C2 and `BACKEND_ARCHITECTURE.md` Retrieval and Enumeration): at most 1000
      points per series (400 beyond), at most 50 groups plus `(other)`, capped catalog lists with counts. The
      bounds are in the OpenAPI document and `REST_API.md`.
- [x] F4.9 Integration tests for every route and every 400, on both providers.

Log:

- 2026-12-07: Done (v7-an-api 34a5dad, merged 2646e66). Series, breakdown, histogram, catalog, gauges (shape; data from F3), live, DELETE reset; OpenAPI, Postman, REST_API.md; `PUT /settings` applies Analytics; fixed percent-encoded query values (46 of 161 dashboard KPI requests failed with 400 before). V7Int_AnalyticsApi passes on SQLite and PostgreSQL. Deviations listed in the agent report: PeakConcurrent null until F3, host/client breakdowns empty until the dimension sketches are stored, live HTTP connection counts come from per-request counts.

### F5. Live route

Status: Not started · Depends on: F1

- [x] F5.1 `GET /analytics/live`: read from memory now, not from rollups: requests per second over the last 10
      seconds, active requests, and open connections per listener and protocol, draining origins with requests in
      flight, TCP connections left and affinity pins held until (D23), the instance's own state, and the other
      instances' latest samples (no call to other instances).
- [x] F5.2 Tests, including a drain in progress.

Log:

### F6. Analytics page shell

Status: Not started · Depends on: F4

Modeled on PepperX `AnalyticsView.jsx`, `AnalyticsToolbar.jsx`, `useAnalyticsParams.js`, `chartKit.jsx`, and the
chart components (`MultiLineChart`, `StackedAreaChart`, `StackedBarChart`, `HistogramChart`, `ChartFrame`).

- [x] F6.1 A new Analytics page in the navigation with one route per view (`/analytics/:view`), the view selector,
      one range control (hour, day, week, month, custom window by dragging on a chart), filters filled from the
      catalog, auto refresh, and a refresh button, all above the charts and all in the URL (AN-38).
- [x] F6.2 Views: Traffic, Protocols, Latency, Errors, Throughput, Connections, TCP, Origins, Resilience,
      Policies, Hotspots, Instances, Security, Live, and Request History as the first tab if AQ2 says so.
- [x] F6.6 Reuse the existing dashboard patterns (AD15): the Overview KPI tile component, `ActivityChart.jsx` and its
      zero-filled bucket grid, and the `/timeseries` bucket shape.
- [x] F6.3 A chart kit following `DASHBOARD_STYLE_AND_USABILITY.md`: light and dark palettes with checked
      contrast, gaps drawn as gaps, accessible names and data tables behind every chart, tooltips on every
      metric, empty and loading states, 14 locales.
- [x] F6.4 Click-through from any bucket or bar to Request History with the matching filters (AN-14).
- [x] F6.5 Playwright visual QA (`npm run qa:visual`) for every view at 1280, 768, and 390 px, light and dark, with
      mocked API data.

Log:

- 2026-12-07: Done (v7-an-shell 218133f; merged c798051). `/analytics/:view` with Request History and Management API tabs (old routes redirect with the query string), 14 views as placeholders with KPI rows wired to the mock, toolbar in the URL, share menu, chart kit with checked palette contrast, ApiClient analytics methods with mock mode, 14 locales, 64 new tests (561/561), visual QA clean at 1280, 768, and 390 in both themes. AN-14 and AN-38 partly done. Open: register TCP Sessions in `HISTORY_PANELS` when F11 merges; check the KPI rows against the real routes (F4).

### F7. Several instances on one database

Status: Not started · Depends on: F2

- [x] F7.1 Every instance writes only its own rows; queries merge them, so a p99 is the p99 of every request on
      every instance.
- [x] F7.2 `instance` filter and `groupBy=instance`; each response lists the instances that contributed, with last
      flush and whether they are alive (from the shared state store when configured, otherwise from the last flush).
- [x] F7.3 Instance-wide gauges that would double count (origin state, certificate expiry) are sampled by one
      instance at a time, chosen as the live instance with the lowest identifier.
- [x] F7.4 Tests with two instances on one SQLite file and one PostgreSQL database.

Log:

- 2026-12-07: Done (v7-an-core, merged a76ffb5). InstanceId, own-row writes, merged reads, `analytics_instances` liveness, shared-gauge sampler choice; two instances on one SQLite file and one PostgreSQL database tested. Management history and TCP sessions use `Analytics.ResolveInstanceId`.

### F8. Slow request store

Status: Not started · Depends on: F1

- [x] F8.1 Requests and TCP connections whose total time reaches `Analytics.SlowRequestThresholdMs` (default 1000
      for a gateway) are kept, at most `Analytics.SlowRequestMaxPerMinute` (default 60) per instance, for
      `Analytics.SlowRequestRetentionDays` (default 7).
- [x] F8.2 `GET /analytics/slow-requests` and `POST /analytics/slow-requests/enumerate` with `EnumerationQuery`
      and `EnumerationResult<T>`, filters as F4.1, newest first.
- [x] F8.3 Tests including the per-minute cap and retention.

Log:

- 2026-12-07: Done (merged 604459e). Ring of at most 10,000 per instance, `SlowRequestMaxPerMinute`, `analytics_slow_requests` pruned after `SlowRequestRetentionDays`; `GET /analytics/slow-requests` and `POST /analytics/slow-requests/enumerate`. Slow TCP judged by time to origin connected.

### F9. Settings, self-telemetry, overhead budget, and documentation

Status: Not started · Depends on: F1 to F8

- [x] F9.1 An `Analytics` settings section (`Enabled`, `FlushIntervalSeconds`, `SampleIntervalSeconds`, tier
      retentions, `MaxSeries`, `ExcludePaths`, slow request settings, `CaptureClients`), editable on the Settings
      page with the restart-required pattern where a change needs a restart.
- [x] F9.2 Instruments about analytics itself: series, stored bytes, flushes, flush duration, overflow.
- [x] F9.3 Overhead budget, enforced by B1: with analytics on, HTTP throughput at 64 workers drops by at most 3%
      and p99 rises by at most 5% against analytics off; TCP relay throughput by at most 2%. Recording allocates
      nothing per request.
- [x] F9.4 A test that analytics counts agree with `switchboard_requests_total` and
      `switchboard_tcp_connections_total` over the same traffic.
- [x] F9.5 `ANALYTICS.md` (what is recorded, timings per protocol, tiers, percentiles, settings, API, overhead,
      troubleshooting), `REST_API.md`, the Postman collection, `README.md`, `CHANGELOG.md`, and the dashboard
      guide.

Log:

- 2026-12-08: F9.3 closed. The round 2 open-loop failure was the laptop entering idle sleep during that level (pmset log), not Switchboard; the harness now holds a sleep assertion and marks runs that span a sleep or freeze incomplete (v7-b1-stall 5729368, merged e437fb0). The overhead result stands. Caveat: two stray traffic generators from the review stack (connection-refused loops against stopped ports) were running on the machine during the overhead and round 2 runs; they ran through both arms of each pair, so the on/off comparison is fair, but absolute numbers may be slightly low.

- 2026-12-08: F9.3 overhead run at d7050f2 (`run-analytics-overhead.sh round2-d7050f2 --duration 30`), closed loop at 64, analytics on against off: HTTP 34,535 against 34,909 req/s (-1.1%), p99 4.925 against 4.838 ms (+1.8%); TCP 55,627 against 55,105 round trips/s (+0.9%), p99 1.327 against 1.338 ms. Within budget (3%, 5%, 2%). The same day's B1 round 2 found open-loop 5,000 req/s failing (502s, p99 seconds); under investigation, so F9.3 stays open until it is explained.

- 2026-12-08: (v7-an-f9 f9f7f49..5dc3b3a, merged e0ee969). F9.1 Settings page Analytics and TCP session history sections, client range checks, clamp and InstanceId test. F9.2 eight `switchboard_analytics_*` instruments; Grafana dashboard 36 recorder panels. F9.3 prep: `--analytics true|false` benchmark arms, `benchmarks/run-analytics-overhead.sh`/`.bat`, budget in BENCHMARKING.md; the run is open. F9.4 agreement covers HTTP/1.1, TCP, SSE, WebSocket. F2.5 sizing in ANALYTICS.md: at default retention about 0.45 GB for 50 series, 1.7 GB for 200, 16 GB for 2000; client capture is over half. F9.5 ANALYTICS.md reviewed against the code (16 fixes), README, dashboard guide, Postman (slow-requests routes), CHANGELOG, upgrade guide. Notes: stored bytes not reported on SQLite without `dbstat`; HTTP/2 and gRPC share the HTTP/1.1 agreement path.

### F10. Management API history tab

Status: Not started · Depends on: F6 · Decision AD7

Management API requests (dashboard and scripts on the management listener) get a history of their own, shown as a
Management API tab in Analytics next to the gateway Request History tab. Today management requests are not in
request history at all.

- [x] F10.1 A `management_history` table in both drivers (typed columns: time, method, route template, path, status,
      duration, user or credential name, client address, success), with its own retention
      (`ManagementHistory.RetentionDays`, default 30) and `ManagementHistory.ExcludePaths` (default the analytics
      routes and the liveness and readiness paths, so the dashboard's polling does not fill it).
- [x] F10.2 No request or response bodies by default; headers never include `Authorization` or cookies, and
      secrets in bodies are never stored (`no-secrets-in-logs`). An opt-in for bodies of write requests only, with
      the same masking the settings view uses.
- [x] F10.3 `GET /management-history`, `POST /management-history/enumerate` (`EnumerationQuery` and
      `EnumerationResult<T>`, filters by user, route, method, status, time), and `GET /management-history/{id}`.
      Admin credentials only.
- [x] F10.4 The Management API tab: KPI strip (requests, failures, distinct users), an activity chart with range
      control, filters, a paged table, and a detail modal, as the Request History tab.
- [x] F10.5 Tests on both providers, including exclusion, masking, and retention.

Log:

- 2026-12-07: Done (v7-an-mgmt-history, 603fed1, 9e440a3; merged fcd2603). `management_history` on SQLite and PostgreSQL; settings apply at once; batched recording, opt-in write bodies masked, never login or credential bodies; admin-only routes per `ANALYTICS.md`; Management API page and Settings section in 14 locales. V7Unit_ManagementHistory and V7Int_ManagementHistory pass on both databases; unit 1804/1804, dashboard 496/496. Follow-ups: add the cleanup route to the `ANALYTICS.md` route table; use `Analytics.InstanceId` once it exists; move the page into Analytics.

### F11. TCP session history

Status: Not started · Depends on: F1 · Decision AD11

A per-connection record for TCP, parallel to request history for HTTP, written when a connection closes, plus a
live table of connections open now. It feeds the TCP Sessions tab (AN-69) and the click-through from TCP charts.
The TCP charts themselves read the rollups (AD2), so sampling here never changes a chart.

- [x] F11.1 A `tcp_session_history` table in both drivers, typed columns, guarded migration:

      | Column | Purpose |
      |---|---|
      | `id`, `connection_guid` | Primary key and correlation key (also logged on the open and close lines) |
      | `instance_id` | The Switchboard instance that relayed it |
      | `listener_id`, `tcp_endpoint_identifier`, `origin_identifier` | Which listener and TCP endpoint took it and which origin served it (null when none was reached) |
      | `client_address`, `client_port`, `origin_address`, `origin_port` | Source and selected upstream endpoints |
      | `connected_utc`, `origin_connected_utc`, `closed_utc` | Lifecycle timestamps (UTC, C1.5) |
      | `connect_latency_ms`, `duration_ms` | Time to establish the upstream connection (including the PROXY v2 header), and the whole lifetime |
      | `bytes_from_client`, `bytes_to_client` | Bytes in each direction |
      | `close_reason`, `outcome` | See F11.2 |
      | `proxy_protocol` | Whether a PROXY v2 header was sent |
      | `sni_hostname` | Server name from the client's TLS ClientHello, when F11.7 is on; null otherwise |

      Indexes on `closed_utc`, `listener_id`, `tcp_endpoint_identifier`, `origin_identifier`, `close_reason`.
- [x] F11.2 `TcpCloseReasonEnum`: `ClientFin`, `OriginFin`, `ClientRst`, `OriginRst`, `IdleTimeout`,
      `LifetimeExceeded`, `ConnectRefused`, `ConnectTimeout`, `DnsError`, `NoHealthyOrigin` (every origin
      unhealthy, ejected, or draining), `RejectedLimit`, `RejectedFilter`, `NoEndpoint`, `Drained`, `ShutDown`. Each
      maps to one outcome group (`TcpOutcomeEnum`): `Clean` (`ClientFin`, `OriginFin`), `DialFailure` (`ConnectRefused`,
      `ConnectTimeout`, `DnsError`, `NoHealthyOrigin`), `ResetOrTimeout` (`ClientRst`, `OriginRst`, `IdleTimeout`,
      `LifetimeExceeded`), `Rejected` (`RejectedLimit`, `RejectedFilter`, `NoEndpoint`), and `Drained` (`Drained`,
      `ShutDown`). The relay records which side closed first and whether it was a reset. The same reasons are used by
      the rollups (F1) and telemetry (F12).
- [x] F11.3 Rows follow the H2.4 TCP history policy (TCP endpoint, then TCP listener, then default): `Enabled`,
      `SampleRate` (one roll per connection, shared with the open and close log lines), and `AlwaysRecordErrors`
      (any outcome other than `Clean` is kept). Rows are written in batches as H2 does for request history, and
      pruned after `TcpSessionHistory.RetentionDays` (default 7).
- [x] F11.4 Live sessions: an in-memory table of open connections with listener, TCP endpoint, origin, client,
      age, and bytes so far. `GET /tcp-sessions/active` and `POST /tcp-sessions/active/enumerate`
      (`EnumerationQuery`, `EnumerationResult<T>`).
- [x] F11.5 Routes on the management listener: `GET /tcp-sessions`, `POST /tcp-sessions/enumerate` (filters:
      listener, TCP endpoint, origin, client IP, close reason, outcome, minimum duration, minimum bytes, time
      window), `GET /tcp-sessions/{id}`, `POST /tcp-sessions/cleanup`, `GET /tcp-sessions/stats`, and
      `GET /tcp-sessions/timeseries`. The time series uses the request history bucket shape (zero-filled,
      `total`, `success`, `failure`, `avgDurationMs`, at most 1000 buckets) extended with `peakActiveConnections`,
      `avgActiveConnections`, `bytesIn`, `bytesOut`, `avgConnectLatencyMs`, and a count per outcome group. It
      serves the TCP Sessions tab's activity chart; it reflects sampling, which the tab says.
- [x] F11.6 The TCP Sessions tab in Analytics (AN-69), mirroring the Request History tab: KPI strip, activity
      chart (stacked by outcome group), filters, paged table, detail modal, a live sessions table, and
      click-through from every TCP chart.
- [x] F11.7 SNI capture (AD17): a TCP listener setting `CaptureSni` (default true) peeks the first TLS record
      without terminating TLS, reads the server name within a bounded number of bytes and a short timeout, and
      relays the peeked bytes unchanged. A connection that is not TLS, or a peek that times out, relays as usual
      with a null `sni_hostname`. Measure the added first-byte latency in B1 and record it.
- [x] F11.8 Tests on both providers (every close reason produced by a real socket test, sampling, errors kept,
      retention, filters, live table); docs in `ANALYTICS.md`, `REST_API.md`, the Postman collection,
      `CHANGELOG.md`, and `docs/V6_TO_V7_MIGRATION.md`; `V7_PLAN.md` records that D32 supersedes Q3.

Log:

- 2026-12-07: Done (v7-an-tcp-sessions b955505, 12fdaee, 030adad; reconciled in v7-an-merge d677de9; merged a76ffb5). `tcp_session_history`, 15 close reasons in one enum shared with analytics, SNI captured inline while relaying (no added wait), `/tcp-sessions` routes, TCP Sessions tab in Analytics. V7Unit_TcpSessions and V7Int_TcpSessions pass on SQLite and PostgreSQL. Extra fields `DnsMs`, `TcpConnectMs`, `ProxyHeaderMs`, `ConnectAttempts`.

### F12. TCP telemetry additions

Status: Not started · Depends on: F11.2 · Decision AD14

The TCP instruments requested for Prometheus and Grafana, mapped onto Switchboard's existing names
(`switchboard_` prefix, underscores, `listener`, `endpoint`, and `origin` labels). Existing instruments are
reused rather than duplicated.

| Requested | Switchboard instrument | Work |
|---|---|---|
| `switchboard.tcp.connections.active` (gauge by listener, origin) | `switchboard_tcp_active_connections` (listener, endpoint, origin) | Exists |
| `switchboard.tcp.connections.total` (by status, close reason) | `switchboard_tcp_connections_total` (outcome) | Exists; counts each accepted connection once, at accept (`relayed`, `rejected_limit`, `rejected_filter`, `no_origin`, `no_endpoint`); closes are counted by the duration histogram |
| `switchboard.tcp.connections.closed` (by reason) | The count of `switchboard_tcp_connection_duration_seconds` by `reason` | Exists; `reason` values become the F11.2 close reasons (`client_fin`, `origin_fin`, `client_rst`, `origin_rst`, `idle_timeout`, `lifetime`, `drained`, `shut_down`) instead of `completed` and `reset` |
| `switchboard.tcp.session.duration` (histogram) | `switchboard_tcp_connection_duration_seconds` | Exists |
| `switchboard.tcp.bytes.received`, `switchboard.tcp.bytes.sent` | `switchboard_tcp_bytes_total` (direction `client_to_origin`, `origin_to_client`) | Exists; one counter with a direction label |
| `switchboard.tcp.connect.duration` (histogram, `DurationBucketBoundariesSeconds`) | `switchboard_tcp_connect_duration_seconds` (listener, endpoint, origin, outcome) | New |
| `switchboard.tcp.connection.bytes` (payload size distribution) | `switchboard_tcp_connection_bytes` (direction), power-of-two buckets | New |
| `switchboard.tcp.failovers.total` | `switchboard_tcp_failovers_total` (listener, endpoint, from origin, to origin): a connection that moved to another origin after a dial failure | New |
| `switchboard.tcp.origin.healthy` | `switchboard_origin_up` with an `origin_type` label (`http`, `tcp`) | Exists; add the label |

- [x] F12.1 The three new instruments and the `origin_type` label, with tests.
- [x] F12.2 The close-reason values on `switchboard_tcp_connection_duration_seconds`; the change of label values is
      listed in `docs/V6_TO_V7_MIGRATION.md` for anyone alerting on `reason="completed"`.
- [x] F12.3 `TELEMETRY.md` (or the README telemetry section) lists every TCP instrument and label value.

Log:

- 2026-12-07: Done (merged a76ffb5). New TCP instruments and close-reason labels; migration note for the label change. Note: a relayed connection was counted at relay and again at close; fixed 2026-12-07 (6e7c45a, merged d68a38f): counted once at accept, closes by `switchboard_tcp_connection_duration_seconds` `_count` by `reason`. Tcp origins also ignore `Ssl` now (no TLS validation or probe client).

### F13. Grafana dashboards reorganized by protocol

Status: Not started · Depends on: F12 · Decision AD13

The provisioned dashboards in `Docker/telemetry/grafana/dashboards/switchboard/` are organized by subject today
(overview, traffic and endpoints, origins, origin detail, load balancing, gateway HTTP, traces and logs, policies,
response cache), with TCP panels mixed into three of them. They are reorganized into folders by protocol, so HTTP
endpoints and TCP endpoints each have a complete set.

| Folder | Dashboard | Content |
|---|---|---|
| Switchboard | 00 Overview | Every listener and protocol: requests and connections per listener, errors, bandwidth, instances, readiness |
| Switchboard / HTTP | 10 HTTP traffic and endpoints | From today's 02: requests, status codes, and bytes per listener and endpoint |
| | 11 HTTP latency | Total time, time to first byte, and connection setup (client TLS, origin DNS, connect, TLS) with p50, p95, p99, p99.9, and average |
| | 12 HTTP gateway | From today's 06: rejections, timeouts, retries, protocol negotiation, HTTP/3 downgrades |
| | 13 WebSockets, SSE, and gRPC | Tunnels, streams, gRPC status codes |
| Switchboard / TCP | 20 TCP overview | Active connections per listener, TCP endpoint, and origin; connections accepted; connect success rate; bandwidth by direction |
| | 21 TCP connections | Upstream connect latency percentiles (p50, p95, p99, p99.9), close reasons as a 100% stacked area, session duration heatmap, connection bytes distribution |
| | 22 TCP origin saturation and failover | Per-origin active connections against ejections, failovers, and health; PROXY v2 usage |
| Switchboard / Shared | 30 Origins, 31 Origin detail | From today's 03 and 04, with panels shown by origin type |
| | 32 Load balancing and resilience | From today's 05, HTTP and TCP rows |
| | 33 Policies and security, 34 Response cache | From today's 08 and 09 |
| | 35 Traces and logs | From today's 07 |
| | 36 Instances and analytics recorder | Process resources, shared state store, analytics recorder instruments (F9.2) |

- [x] F13.1 Build the folders and dashboards; every dashboard has `instance`, `listener` (limited to the folder's
      protocol), `endpoint` or `tcp_endpoint`, and `origin` variables, and links to the matching dashboards in the
      other folders.
- [x] F13.2 Keep the UIDs of dashboards that moved whole (02 to 10, 06 to 12, 03 to 30, 04 to 31, 05 to 32, 08 to
      33, 09 to 34, 07 to 35), so existing links and bookmarks still open them; update the dashboard's
      Observability page links and the per-panel Grafana links (AN-44).
- [x] F13.3 A check (script in `benchmarks/` or `Docker/telemetry/`) that every panel query names an instrument
      Switchboard exports, run in CI.
- [x] F13.4 Bring up the compose telemetry stack with HTTP and TCP traffic and confirm every panel shows data;
      record screenshots in the log.
- [x] F13.5 Update `README.md` and the telemetry documentation with the new layout.

Log:

- 2026-12-07: Done (v7-an-grafana 7f7ac24, merged ef3bf32). 15 dashboards in folders Switchboard, Switchboard / HTTP, Switchboard / TCP, Switchboard / Shared; moved UIDs kept; `Docker/telemetry/check-dashboards.py` in CI (15 dashboards, 460 queries OK); Observability page lists dashboards by folder. Checked through the Grafana API under HTTP and TCP traffic: 269 of 333 panels with data, none errored; the empty ones need WebSocket, ACME, cookie affinity, retry budget, HTTP/3 downgrade, or cache purge traffic. Found: `switchboard_tcp_connections_total` counted a relayed connection at relay and at close (fix in progress, v7-tcp-count-fix); Watson 8.0.1 reports 0 for `watson_server_connections_active` and bytes; no Prometheus metric for TTFB, setup, SSE/gRPC streams, PROXY v2 usage, readiness, or the recorder (text panels point to Analytics); `service_version` reports 6.0.1 until R5.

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
| 7 | AN-05 | TCP connection activity by outcome | Stacked bars on the zero-filled bucket grid, per listener, TCP endpoint, or origin: clean closes (client or origin FIN), dial failures (refused, timeout, DNS, no healthy origin), resets and timeouts (client or origin RST, idle timeout, lifetime), rejected (limit, IP filter, no endpoint), and drained. A toggle shows the close reasons as a 100% stacked area, so a spike in origin resets or idle timeouts stands out against clean closes. | TCP | Rollup | 9 | 8 | 17 | F1-F4, F11.2 |
| 8 | AN-66 | TCP KPI tiles | Top row of the TCP view: active connections (live gauge), connections accepted (window, with the all-time total as a note), connect success rate, failure and reset rate, bandwidth in and out, average dial latency, and average session duration. | TCP | Rollup + live | 9 | 8 | 17 | F1-F5 |
| 9 | AN-67 | HTTP KPI tiles | Top row of the HTTP views: requests (window, with the all-time total as a note), success rate, active connections (live), p99 time to first byte, p99 total time, bandwidth in and out, and average origin connection setup. | Traffic | Rollup + live | 9 | 8 | 17 | F1-F5 |
| 10 | AN-08 | Latency percentiles | p50, p95, p99, p99.9, average, and maximum of total time over time, filterable by listener, protocol, endpoint, and origin, with time to first byte (AN-64) and connection setup (AN-65) one click away. | Latency | Rollup | 10 | 6 | 16 | F1-F4 |
| 11 | AN-06 | Status code breakdown | Bar chart of status codes and status classes per listener or endpoint, with Switchboard-generated responses (no route, rate limited, blocked, maintenance, timeout) split from origin responses. | Errors | Rollup | 9 | 7 | 16 | F1-F4 |
| 12 | AN-09 | Throughput by listener and protocol | Bytes in and out per second, stacked by listener or protocol, including TCP relay bytes and WebSocket tunnel bytes. | Throughput | Rollup | 9 | 7 | 16 | F1-F4 |
| 13 | AN-10 | Top endpoints table | Breakdown of HTTP and TCP endpoints by requests, errors, error rate, p99, and bytes, sortable, top N with the rest as (other). | Hotspots | Rollup | 9 | 7 | 16 | F1-F4 |
| 14 | AN-11 | Origin load distribution | Horizontal bars and a table per origin within an endpoint or TCP endpoint: share of requests (HTTP) or connections (TCP), active connections now, total connections, bytes transferred, error rate, and health and ejection status. Shows load-balancing fairness, which matters most on long-lived TCP streams where round robin can skew compared with least connections. | Origins | Rollup + live | 9 | 7 | 16 | F1-F5 |
| 15 | AN-12 | Endpoint detail Analytics tab | The endpoint's own requests, errors, p99, status codes, and origin split, inside the endpoint detail view. | Endpoint detail | Rollup | 9 | 7 | 16 | F1-F4, AN-01 |
| 16 | AN-13 | Origin detail Analytics tab | Requests, errors, latency, health checks, ejections, and drains for one origin (and its DNS instances), inside the origin detail view. | Origin detail | Rollup + gauges | 9 | 7 | 16 | F1-F4 |
| 17 | AN-68 | Concurrent connections over time | Peak and average concurrent connections per bucket, per listener, protocol, endpoint, TCP endpoint, and origin. The peak is counted exactly on connect and disconnect; the average is connection-seconds divided by the bucket length. Ten 1-second connections and ten 1-hour connections look alike in a count chart; this separates them and shows leaks and pool exhaustion. | Connections | Rollup + gauges | 9 | 7 | 16 | F1-F4 |
| 18 | AN-14 | Chart click-through to request history | Clicking a bucket or a bar opens Request History filtered to that window and dimension (listener, endpoint, origin, status). | All | Existing history | 8 | 8 | 16 | F6 |
| 19 | AN-15 | TCP throughput in both directions | Bytes per second client to origin and origin to client on one chart (dual series or diverging bars) per bucket, per listener, TCP endpoint, or origin, so asymmetric workloads (database reads against log ingestion or backup writes) are obvious. | TCP | Rollup | 8 | 8 | 16 | F1-F4 |
| 20 | AN-18 | Origin health timeline | One row per origin: healthy, unhealthy, ejected, and draining as colored bands over time, with health check failures marked. | Origins | Gauges | 9 | 6 | 15 | F3 |
| 21 | AN-17 | Connection churn and peak | Connections opened and closed per minute and peak open connections, per listener and protocol, to spot clients that do not reuse connections. | Connections | Gauges | 8 | 7 | 15 | F3 |
| 22 | AN-19 | Origin latency by origin | p50 and p99 per origin over time, beside the EWMA that least-latency selection uses. | Origins | Rollup | 8 | 7 | 15 | F1-F4 |
| 23 | AN-20 | Retries, failovers, and retry budget | Retries, failovers to a backup tier, Retry-After honored, and retry budget exhausted per endpoint over time. | Resilience | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 24 | AN-21 | Rate limiting | Requests rate limited per endpoint and per key, and shared-store fallbacks (D20), over time. | Policies | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 25 | AN-22 | Response cache | Hit ratio, hits, misses, revalidations, stores, not-stored reasons, and bytes served from cache, per endpoint. | Policies | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 26 | AN-23 | Gateway rejections | Requests refused before an origin: no route match, blocked header, CORS rejection, IP filter, maintenance, request too large, per listener. | Errors | Rollup counters | 8 | 7 | 15 | F1-F4 |
| 27 | AN-24 | WebSocket tunnels | Open tunnels, opened per minute, tunnel duration distribution, and bytes each way, per endpoint. | Protocols | Rollup + gauges | 8 | 7 | 15 | F1-F4 |
| 28 | AN-25 | Drain monitor | Live view of every draining origin and the instance drain: requests in flight, TCP connections left, affinity pins held until (D23), with a countdown. | Live | Live | 8 | 7 | 15 | F5 |
| 29 | AN-26 | TCP endpoint detail Analytics tab | Connections, outcomes, bytes, duration, and origin split for one TCP endpoint. | TCP endpoint detail | Rollup | 8 | 7 | 15 | F1-F4 |
| 30 | AN-27 | Listener detail Analytics tab | The listener's traffic, protocols, errors, latency, and connections inside the Listeners page. | Listener detail | Rollup | 8 | 7 | 15 | F1-F4 |
| 31 | AN-16 | Gateway overhead | Time spent in Switchboard (routing, policies, queueing for a connection) against time waiting on the origin, per endpoint, as two percentile lines. | Latency | Rollup | 9 | 5 | 14 | F1-F4 |
| 32 | AN-35 | Instance comparison | Any chart split by Switchboard instance, to see whether instances behind one address behave alike. | All | Rollup | 9 | 5 | 14 | F7 |
| 33 | AN-65 | Connection setup time | p50, p95, p99, p99.9, and average of connection setup on both sides. Client side, per listener: accept to TLS handshake done, and accept to first request (new connections only). Origin side, per origin: wait for a pooled connection, DNS lookup, TCP connect, TLS handshake, and the share of requests that opened a new connection rather than reusing one. TCP endpoints: accept to origin connected. | Latency | Rollup | 9 | 5 | 14 | F1-F4 |
| 34 | AN-69 | TCP Sessions tab | A per-connection history parallel to Request History: KPI strip, activity chart, a paged table filterable by listener, TCP endpoint, origin, client IP, close reason, outcome, minimum duration, and minimum bytes, a detail modal, and a live table of connections open now. | TCP | TCP session history | 9 | 5 | 14 | F11 |
| 35 | AN-33 | Slow requests | A paged list of requests past a threshold, newest first: listener, protocol, endpoint, origin, status, first byte, total, bytes. Kept separately from request history, so it covers sampled-out requests. | Latency | Slow request store | 8 | 6 | 14 | F8 |
| 36 | AN-34 | Affinity and sessions | Active learned sessions (MCP-Session-Id) per origin, affinity hits and misses, cookie pins, and pins moved by drains. | Resilience | Rollup + gauges | 8 | 6 | 14 | F1-F4 |
| 37 | AN-36 | Capacity against limits | Open connections against MaxConnections per listener and TCP endpoint, and requests against connection and request limits, as utilization percentages. | Connections | Gauges | 8 | 6 | 14 | F3 |
| 38 | AN-37 | Live now | Requests per second over the last 10 seconds, active requests, and open connections per listener, read from memory, refreshed every few seconds. | Live | Live | 8 | 6 | 14 | F5 |
| 39 | AN-28 | Timeouts by kind | Connect, first byte, idle, and total timeouts per endpoint and origin over time. | Errors | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 40 | AN-29 | Origin connection pressure | Active and pending requests per origin (the existing gauges) over time, with the endpoint's limits drawn as lines. | Origins | Gauges | 7 | 7 | 14 | F3 |
| 41 | AN-30 | Auth failures | Authentication failures by endpoint and scheme (API key, JWT, basic), and management logins, over time. | Policies | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 42 | AN-31 | Ejections, early returns, and backoffs | Passive ejections per origin over time with early returns (D25) and backoff doublings marked. | Resilience | Rollup counters | 7 | 7 | 14 | F1-F4 |
| 43 | AN-32 | Instance readiness and uptime | Each Switchboard instance sharing the database: ready, draining, or stopping; uptime; last flush; version. | Instances | Gauges | 7 | 7 | 14 | F3, F7 |
| 44 | AN-38 | Shareable links and range control | Range (hour, day, week, month, custom) and filters in the URL so one link reproduces a view, with a copy-link menu. | All | Client | 6 | 8 | 14 | F6 |
| 45 | AN-39 | ACME certificates | Days until expiry per certificate, renewals and failures over time, names excluded by the 100-name cap. | Security | Gauges | 6 | 8 | 14 | F3 |
| 46 | AN-42 | Process resources | CPU, working set, GC heap and pauses, thread pool queue, and open handles per instance. | Instances | Gauges | 7 | 6 | 13 | F3 |
| 47 | AN-45 | TCP session duration | Distribution of TCP session lifetimes per listener, TCP endpoint, and origin as a histogram, with p50, p95, p99, p99.9, and average over time, to tell short-lived RPC-style connections from pooled long-lived ones and from stuck sockets. | TCP | Rollup | 7 | 6 | 13 | F1-F4 |
| 48 | AN-40 | Origin protocol mix | Requests to origins by negotiated protocol (HTTP/1.1, HTTP/2, HTTP/3), HTTP/3 downgrades (D29), and protocol fallbacks. | Protocols | Rollup counters | 6 | 7 | 13 | F1-F4 |
| 49 | AN-41 | Shared state store | Shared store up or down, operation latency, and failures (Redis or PepperX), over time. | Instances | Rollup counters | 6 | 7 | 13 | F1-F4 |
| 50 | AN-44 | Grafana links | Each panel links to the matching Grafana dashboard panel when telemetry is enabled. | All | Client | 5 | 8 | 13 | F6 |
| 51 | AN-55 | Attention items from analytics | Overview attention items for an error spike, a p99 jump, or a listener with no traffic, compared with the previous period. | Overview | Rollup | 8 | 4 | 12 | F1-F4 |
| 52 | AN-49 | Top clients | The busiest clients per listener by IP address, User-Agent product token, and credential, counted with a bounded sketch and switchable off for privacy. | Hotspots | Sketch | 7 | 5 | 12 | F1-F4 |
| 53 | AN-50 | gRPC status codes | grpc-status values per gRPC endpoint and method, split from the HTTP status. | Errors | Rollup | 7 | 5 | 12 | F1-F4 |
| 54 | AN-43 | Top hosts | The busiest Host header values per listener, counted with a bounded sketch. | Hotspots | Sketch | 6 | 6 | 12 | F1-F4 |
| 55 | AN-46 | Request and response sizes | Size distributions (power-of-two buckets) per endpoint, with averages and p95. | Throughput | Rollup | 6 | 6 | 12 | F1-F4 |
| 56 | AN-51 | SSE streams | Open server-sent event streams, stream duration, and events relayed per endpoint. | Protocols | Rollup + gauges | 6 | 6 | 12 | F1-F4 |
| 57 | AN-47 | Compression | Responses compressed, bytes saved, and requests decompressed, per endpoint. | Policies | Rollup counters | 5 | 7 | 12 | F1-F4 |
| 58 | AN-48 | History capture | Request history rows written, sampled out, dropped, and queue depth, per listener and endpoint. | Instances | Rollup counters | 5 | 7 | 12 | F1-F4 |
| 59 | AN-52 | Management API usage | Management API requests by route group and user, logins, and failed logins. | Security | Rollup | 5 | 7 | 12 | F1-F4 |
| 60 | AN-56 | Analytics in the SDK | SwitchboardClient methods for series, breakdown, histogram, gauges, live, and slow requests. | SDK | Rollup | 5 | 7 | 12 | F1-F4 |
| 61 | AN-53 | PROXY v2 usage | Connections sent with PROXY v2 per TCP endpoint and origin, and its byte cost. | TCP | Rollup counters | 4 | 8 | 12 | F1-F4 |
| 62 | AN-60 | Service level objectives | Per-endpoint availability and latency objectives with error budget burn charts. | Overview | Rollup | 7 | 4 | 11 | F1-F4 |
| 63 | AN-54 | Client TLS | TLS handshakes and failures per listener, TLS versions and cipher suites negotiated, mutual TLS failures. | Security | Rollup counters | 6 | 5 | 11 | F1-F4 |
| 64 | AN-57 | Period comparison | Overlay the previous period (same hour yesterday, same day last week) on any time series. | All | Rollup | 6 | 5 | 11 | F1-F4 |
| 65 | AN-58 | DNS instance changes | Addresses added and removed per expanded origin over time, with resolution latency and failures. | Origins | Rollup counters | 5 | 6 | 11 | F1-F4 |
| 66 | AN-59 | Streamed large bodies | Requests and responses over a size threshold (for example 100 MiB) per endpoint, with their duration. | Throughput | Rollup | 4 | 7 | 11 | F1-F4 |
| 67 | AN-61 | Analytics in an MCP tool | A read-only management MCP tool with the analytics views, like pepperx_analytics, for agents. | SDK | Rollup | 4 | 4 | 8 | F1-F4, an MCP surface |
| 68 | AN-62 | Capacity projections | Growth rate and projected date a listener reaches its connection limit. | Connections | Gauges | 3 | 5 | 8 | F3 |
| 69 | AN-63 | Client geography | Requests per country from client IP addresses, using a GeoIP database the operator supplies. | Hotspots | Rollup | 4 | 3 | 7 | F1-F4, GeoIP |

### Surface checklist

Tick each surface when its chart, API support, tests (component test and a visual QA page), tooltips, and 14
locales are merged. Waves follow the rank: wave A is rank 1 to 22, wave B rank 23 to 50, wave C rank 51 to 69.
AN-65 (connection setup time) and AN-69 (TCP Sessions tab) are pulled into wave A at the maintainer's request
(2026-12-07), whatever their rank. Wave C items are candidates: confirm each with the maintainer before starting.


Log:

- 2026-12-07: Wave A HTTP surfaces (v7-an-wave-a-http 5d19b6d, merged 1e39fbe): AN-01, AN-02, AN-07, AN-06, AN-08, AN-64, AN-65 (HTTP side), AN-09, AN-67, and AN-14 on every chart; panels in `dashboard/src/components/analytics/panels/`; verified against a real server; dashboard tests 643/643. Server gaps for AN-65: `clientTls` and `clientFirstRequest` not recorded; origin TLS timed only on own-TLS clients.
- 2026-12-07: Wave A TCP and Connections (v7-an-wave-a-tcp 1839065, 235d46c): AN-66, AN-05 (outcome bars, close-reason 100% toggle), AN-15, AN-65 TCP part (`tcpOriginConnect` percentiles and per origin), AN-04, AN-68, AN-17; TCP click-through to TCP Sessions with `outcome` and `closeReason`; verified with two TCP echo origins. AN-65 ticks when the setup-timing work lands.
- 2026-12-07: Wave A origins (v7-an-wave-a-origins a46e3e6, 0191b01; merged 1590646): AN-03 listener tiles on Overview, AN-10 top endpoints, AN-11 load by origin, AN-18 health timeline (verified with real gauges: unhealthy, ejected, draining), AN-19 latency by origin with EWMA, AN-12/AN-13/AN-26 Analytics tabs in endpoint, origin, TCP endpoint detail. `/origins/health` gains `LatencyEwmaMs` and `EjectedUntilUtc`. Wave A complete. Follow-ups: every origin samples unhealthy in its first bucket before the first health check (should be a gap); "1 origins" plural.
- 2026-12-07: Wave B policies and resilience (v7-an-wave-b-policies 25a269b, 3af97c6, 930f985; merged 7afa741): AN-20, AN-31, AN-34 (Resilience), AN-21, AN-22, AN-30 (Policies), AN-23, AN-28 (Errors), AN-16, AN-33 (Latency); counters wired (TimeoutsTotal, BackoffDoublings, affinity, RateLimitStoreFallbacks), new CacheKeysPurged; AffinitySessions is an Instance gauge; the client setup chart states it is not measured (AD19). Follow-ups: rate limited by credential needs a contract change; CORS rejections never recorded as a response source (preflights bypass the record); y-axis labels repeat when a count chart peaks at 1.
- 2026-12-07: Wave B live, instances, security, protocols (v7-an-wave-b-live 1afb47b, 7ebd08b; merged 1d94733): AN-37 Live view, AN-25 drain monitor, AN-24 WebSocket tunnels, AN-40 origin protocol mix and downgrades, AN-45 TCP session duration, AN-36 capacity against limits, AN-32 readiness and uptime, AN-35 instance comparison, AN-41 shared store, AN-42 process resources, AN-39 ACME certificates. Verified with two instances on one database and a shared store outage. New: SharedStoreMicroseconds, WebSocketTunnelsOpened, GcCollections, ThreadPoolThreads; live route other-instance state fixed. Gaps: TlsHandshakes cannot be wired on Watson 8.0.1 (AD19); HTTP/3 not run live; instance split per chart, not toolbar-wide.
- 2026-12-07: Wave C HTTP breakdowns (v7-an-wave-c-http ef4989e, f302202; merged 224bb3e): AN-43, AN-49 (Hotspots), AN-46, AN-59 (Throughput), AN-51 (Protocols), AN-50 (Errors), AN-47 (Policies), AN-54 (Security). `SseEventsRelayed` counted at the SSE relay. AN-54 shows TLS against plain requests and negotiated HTTP version; handshake counts, versions, and failures are not measured (AD19), and the Security TLS tiles say so. AN-59 does not split duration by body size. Follow-up: the sketch breakdowns (host, clientIp, userAgent, credential, grpcStatus) return 0 success and error counts although `ANALYTICS.md` says they are filled.
- 2026-12-07: Wave C ops (v7-an-wave-c-ops 76d1037): AN-48 history capture (Instances), AN-52 Management API usage (new `GET /management-history/breakdown`), AN-53 PROXY v2 usage (TCP), AN-58 DNS instance changes (Origins). History counters wired for TCP session and management history; request history write failures count as dropped; `HistoryQueueDepth` sums the three writers; `ProxyV2HeaderBytes` wired. Verified on a real server. AN-58 shows no DNS resolution latency (not recorded).
- 2026-12-07: Sketch breakdowns (v7-an-sketch-counts 005cf9a, merged eb575d6): `host`, `clientIp`, `userAgent`, `credential`, and `grpcStatus` breakdowns now return success, client error, and server error counts per value (three columns in `analytics_dimension_counts` with a guarded migration; rows from before read 0), so `orderBy=errors` and `errorRate` work for them. gRPC codes are classed as client or server errors by the `google.rpc.Code` HTTP mapping (`AnalyticsClassifier.GrpcStatusClass`). Both providers.
- 2026-12-08: Wave B rest (v7-an-wave-b-rest 220fe90, 9d97f10, 85a6823, 86f5763; merged 378c509): AN-27 listener Analytics tab (HTTP and TCP), AN-29 origin connection pressure with limit lines, AN-38 chart-local controls and Hotspots sort in the URL, AN-44 Open in Grafana per chart from `Telemetry.GrafanaUrl` (catalog `GrafanaUrl`; set to http://localhost:3001 in the Docker settings files). Fixes: origin state is a gap before the first health check; CORS rejections recorded with source `Cors`; plural forms in 14 locales; whole-number ticks on count charts. About a dozen sentences with two or more numbers keep their wording. All surfaces planned for v7.0 are built.

- [x] AN-01 Requests by listener (total 18).
- [x] AN-02 Requests by protocol (total 17).
- [x] AN-07 Error rate over time (total 17).
- [x] AN-64 Time to first byte (total 17).
- [x] AN-03 Listener KPI strip on Overview (total 17).
- [x] AN-04 Live connections per listener (total 17).
- [x] AN-05 TCP connection activity by outcome (total 17).
- [x] AN-66 TCP KPI tiles (total 17).
- [x] AN-67 HTTP KPI tiles (total 17).
- [x] AN-08 Latency percentiles (total 16).
- [x] AN-06 Status code breakdown (total 16).
- [x] AN-09 Throughput by listener and protocol (total 16).
- [x] AN-10 Top endpoints table (total 16).
- [x] AN-11 Origin load distribution (total 16).
- [x] AN-12 Endpoint detail Analytics tab (total 16).
- [x] AN-13 Origin detail Analytics tab (total 16).
- [x] AN-68 Concurrent connections over time (total 16).
- [x] AN-14 Chart click-through to request history (total 16).
- [x] AN-15 TCP throughput in both directions (total 16).
- [x] AN-18 Origin health timeline (total 15).
- [x] AN-17 Connection churn and peak (total 15).
- [x] AN-19 Origin latency by origin (total 15).
- [x] AN-20 Retries, failovers, and retry budget (total 15).
- [x] AN-21 Rate limiting (total 15).
- [x] AN-22 Response cache (total 15).
- [x] AN-23 Gateway rejections (total 15).
- [x] AN-24 WebSocket tunnels (total 15).
- [x] AN-25 Drain monitor (total 15).
- [x] AN-26 TCP endpoint detail Analytics tab (total 15).
- [x] AN-27 Listener detail Analytics tab (total 15).
- [x] AN-16 Gateway overhead (total 14).
- [x] AN-35 Instance comparison (total 14).
- [x] AN-65 Connection setup time (total 14).
- [x] AN-69 TCP Sessions tab (total 14).
- [x] AN-70 Storage utilization (AD20): database size per table group (analytics, request history, TCP session history, management history), rows, growth per day, projected steady state at the configured retention and series, database file and free disk where readable, and tips with estimated savings (CaptureClients off, shorter tier retention, history sampling and retention, MaxSeries). A `GET /analytics/storage` route; a Storage panel on the Instances view; a KPI tile and attention item on the Overview when growth would exceed a threshold; the same figures next to the retention fields on the Settings page; a startup log line with the estimate. Works on bundled SQLite without `dbstat` (page counts and measured row sizes).
  - 2026-12-08: Done (v7-an-storage 01208b8, merged a5ac01d). `GET /analytics/storage`: per group rows, bytes, growth per day, steady state at the configured retention, file size, free disk on SQLite, tips with savings, warnings; no `dbstat` needed (page counts and sampled row sizes, marked estimated); exact chunked counts measured in the background by the shared sampler at most every 5 minutes. `DatabaseBytes` gauge, startup log line, Storage panel on Instances, Overview Database tile and attention items, size notes on Settings, 14 locales. Follow-ups: long group names cut at 390 px in the shared bar; the Instances "Analytics storage" tile showed a dash on a real server before this change.
- [x] AN-33 Slow requests (total 14).
- [x] AN-34 Affinity and sessions (total 14).
- [x] AN-36 Capacity against limits (total 14).
- [x] AN-37 Live now (total 14).
- [x] AN-28 Timeouts by kind (total 14).
- [x] AN-29 Origin connection pressure (total 14).
- [x] AN-30 Auth failures (total 14).
- [x] AN-31 Ejections, early returns, and backoffs (total 14).
- [x] AN-32 Instance readiness and uptime (total 14).
- [x] AN-38 Shareable links and range control (total 14).
- [x] AN-39 ACME certificates (total 14).
- [x] AN-42 Process resources (total 13).
- [x] AN-45 TCP session duration (total 13).
- [x] AN-40 Origin protocol mix (total 13).
- [x] AN-41 Shared state store (total 13).
- [x] AN-44 Grafana links (total 13).
- [ ] ~~AN-55~~ Deferred past v7.0 (AD16). AN-55 Attention items from analytics (total 12).
- [x] AN-49 Top clients (total 12).
- [x] AN-50 gRPC status codes (total 12).
- [x] AN-43 Top hosts (total 12).
- [x] AN-46 Request and response sizes (total 12).
- [x] AN-51 SSE streams (total 12).
- [x] AN-47 Compression (total 12).
- [x] AN-48 History capture (total 12).
- [x] AN-52 Management API usage (total 12).
- [ ] ~~AN-56~~ Deferred past v7.0 (AD16). AN-56 Analytics in the SDK (total 12).
- [x] AN-53 PROXY v2 usage (total 12).
- [ ] ~~AN-60~~ Deferred past v7.0 (AD16). AN-60 Service level objectives (total 11).
- [x] AN-54 Client TLS (total 11).
- [ ] ~~AN-57~~ Deferred past v7.0 (AD16). AN-57 Period comparison (total 11).
- [x] AN-58 DNS instance changes (total 11).
- [x] AN-59 Streamed large bodies (total 11).
- [ ] ~~AN-61~~ Deferred past v7.0 (AD16). AN-61 Analytics in an MCP tool (total 8).
- [ ] ~~AN-62~~ Deferred past v7.0 (AD16). AN-62 Capacity projections (total 8).
- [ ] ~~AN-63~~ Deferred past v7.0 (AD16). AN-63 Client geography (total 7).

## Analytics page contents by protocol

Every KPI card and chart the Analytics page shows, grouped by the kind of listener it describes. Every view has
the same toolbar (range, filters, auto refresh) above it, and every chart clicks through to the matching history
tab. Latency cards and charts show p50, p95, p99, p99.9, and average (AD10).

### All listeners (Traffic, Connections, Live, and Instances views)

| Kind | Name | Surface |
|---|---|---|
| KPI card | Requests and connections in the window, per listener type | AN-67, AN-66 |
| KPI card | Active connections now, all listeners (live) | AN-04 |
| KPI card | Error rate, all listeners | AN-07 |
| KPI card | Bandwidth in and out | AN-09 |
| Chart | Requests and connections by listener (stacked area) | AN-01 |
| Chart | Traffic by protocol: HTTP/1.1, HTTP/2, HTTP/3, WebSocket, SSE, gRPC, TCP, TCP with PROXY v2 (stacked area) | AN-02 |
| Chart | Throughput by listener and protocol | AN-09 |
| Chart | Live connections per listener, with the hour's peak | AN-04 |
| Chart | Concurrent connections over time, peak and average | AN-68 |
| Chart | Connections opened and closed, and peak | AN-17 |
| Chart | Capacity against limits (connections and requests against their limits) | AN-36 |
| Chart | Live now: requests per second over 10 s, active requests, open connections | AN-37 |
| Chart | Drain monitor: draining origins and the instance, in flight, TCP left, pins held until | AN-25 |
| Chart | Instance readiness and uptime | AN-32 |
| Chart | Any chart split by instance | AN-35 |
| Chart | Process resources per instance | AN-42 |
| Chart | Shared state store | AN-41 |
| Chart | History capture (written, sampled out, dropped) | AN-48 |
| Chart | Period comparison overlay on any time series (wave C) | AN-57 |

### HTTP listeners (Protocols, Latency, Errors, Throughput, Hotspots, Resilience, and Policies views)

| Kind | Name | Surface |
|---|---|---|
| KPI card | Requests (window, all-time note) | AN-67 |
| KPI card | Success rate | AN-67 |
| KPI card | Active connections (live) | AN-67 |
| KPI card | p99 time to first byte | AN-67 |
| KPI card | p99 total time | AN-67 |
| KPI card | Bandwidth in and out | AN-67 |
| KPI card | Average origin connection setup | AN-67 |
| Chart | Error rate over time, client and server errors | AN-07 |
| Chart | Status codes, origin responses against Switchboard responses | AN-06 |
| Chart | Gateway rejections (no route, blocked, CORS, IP filter, maintenance, too large) | AN-23 |
| Chart | Timeouts by kind | AN-28 |
| Chart | Total time percentiles | AN-08 |
| Chart | Time to first byte percentiles, origin wait against Switchboard time | AN-64 |
| Chart | Connection setup: client TLS, accept to first request; origin pool wait, DNS, connect, TLS; new against reused | AN-65 |
| Chart | Gateway overhead against origin time | AN-16 |
| Table | Slow requests | AN-33 |
| Chart | Throughput in and out | AN-09 |
| Chart | Request and response sizes | AN-46 |
| Chart | Streamed large bodies (wave C) | AN-59 |
| Table | Top endpoints by requests, errors, p99, bytes | AN-10 |
| Table | Top hosts | AN-43 |
| Table | Top clients by IP, User-Agent, credential | AN-49 |
| Chart | WebSocket tunnels: open, opened, duration, bytes | AN-24 |
| Chart | SSE streams | AN-51 |
| Chart | gRPC status codes | AN-50 |
| Chart | Origin protocol mix and HTTP/3 downgrades | AN-40 |
| Chart | Retries, failovers, retry budget | AN-20 |
| Chart | Affinity and sessions (learned MCP sessions, cookie pins, pins moved by drains) | AN-34 |
| Chart | Rate limiting | AN-21 |
| Chart | Authentication failures | AN-30 |
| Chart | Response cache | AN-22 |
| Chart | Compression | AN-47 |
| Chart | Client TLS handshakes, versions, failures | AN-54 |
| Tab | Request History, with click-through from every HTTP chart | AD6, AN-14 |

### TCP listeners (TCP view and TCP Sessions tab)

| Kind | Name | Surface |
|---|---|---|
| KPI card | Active connections (live gauge) | AN-66 |
| KPI card | Connections accepted (window, all-time note) | AN-66 |
| KPI card | Connect success rate | AN-66 |
| KPI card | Failure and reset rate | AN-66 |
| KPI card | Bandwidth in and out | AN-66 |
| KPI card | Average dial latency | AN-66 |
| KPI card | Average session duration | AN-66 |
| Chart | Connection activity by outcome: clean, dial failure, reset or timeout, rejected, drained (stacked bars), with a close-reason 100% toggle | AN-05 |
| Chart | Throughput, client to origin against origin to client | AN-15 |
| Chart | Concurrent connections, peak and average | AN-68 |
| Chart | Dial latency percentiles (accept to origin connected) | AN-65 |
| Chart | Session duration distribution and percentiles | AN-45 |
| Chart | Per-origin distribution: active, total, bytes, error rate, health and ejection | AN-11 |
| Table | Top TCP endpoints | AN-10 |
| Chart | PROXY v2 usage | AN-53 |
| Chart | Capacity against `MaxConnections` | AN-36 |
| Tab | TCP Sessions: KPI strip, activity chart by outcome, filterable session table, detail modal, live sessions | AN-69 |

### Origins (Origins view, both protocols)

| Kind | Name | Surface |
|---|---|---|
| Chart | Origin health timeline | AN-18 |
| Chart | Load distribution per origin | AN-11 |
| Chart | Latency by origin, with the EWMA | AN-19 |
| Chart | Ejections, early returns, backoffs | AN-31 |
| Chart | Origin connection pressure (active and pending requests) | AN-29 |
| Chart | DNS instance changes | AN-58 |

### Management listener (Management API tab)

| Kind | Name | Surface |
|---|---|---|
| KPI card | Requests, failures, distinct users | F10.4 |
| Chart | Activity chart with range control | F10.4 |
| Chart | Management API usage by route group and user, logins | AN-52 |
| Tab | Management API history: filters, paged table, detail modal | F10 |

### Security and certificates (Security view)

| Kind | Name | Surface |
|---|---|---|
| Chart | ACME certificates: days to expiry, renewals, excluded names | AN-39 |
| Chart | Client TLS (also on the HTTP views) | AN-54 |

### Outside the Analytics page

| Where | Name | Surface |
|---|---|---|
| Overview | Listener KPI strip | AN-03 |
| Overview | Attention items from analytics (wave C) | AN-55 |
| Overview | Service level objectives (wave C) | AN-60 |
| Endpoint, origin, TCP endpoint, and listener detail views | Analytics tabs | AN-12, AN-13, AN-26, AN-27 |
| Every chart | Shareable link and Grafana link | AN-38, AN-44 |
| SDK and MCP (wave C) | Analytics in the SDK and an MCP tool | AN-56, AN-61 |
| Not planned for the page | Capacity projections, client geography (wave C) | AN-62, AN-63 |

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
- Every TCP close reason in F11.2 appears in the TCP Sessions tab and the TCP charts from real socket tests.
- Every provisioned Grafana dashboard (F13) shows data under HTTP and TCP traffic, and every panel query names an
  exported instrument.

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
