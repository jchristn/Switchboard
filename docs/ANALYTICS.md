# Switchboard Analytics

Switchboard records every HTTP request and every TCP connection it relays, on every gateway listener, into small
per-minute rollups and keeps them in four tiers, so you can look back an hour, a day, a week, or a month. The
dashboard's **Analytics** page draws them, and the same data is available over the management REST API.
Analytics needs no telemetry stack: a single Switchboard on SQLite with nothing else running has it.

What you get:

- Requests, connections, errors, and throughput per listener, protocol, endpoint, TCP endpoint, origin, and
  instance.
- Latency split into total time, time to first byte, time waiting on the origin, and time spent in Switchboard,
  plus connection setup on both sides (client TLS, origin pool wait, DNS, TCP connect, origin TLS, TCP dial), each
  with p50, p95, p99, p99.9, average, and maximum.
- Request and response size distributions, and TCP bytes in each direction.
- Event counters (retries, rate limiting, cache, timeouts, ejections, and more) and gauges sampled over time (open
  connections, origin state, process resources, certificate expiry).
- Slow requests, a TCP session history with a live table of open connections, and a history of management API
  calls.

Analytics is on by default (`Analytics.Enable`). Client identities are captured by default
(`Analytics.CaptureClients`), and so is the TLS server name on TCP listeners (`Listeners.Tcp[].CaptureSni`); both
can be turned off. Request history keeps its own routes and storage and is the first tab of the Analytics page.

This document is the contract for the v7.0 analytics API: field names, enum values, bounds, and errors below are
what the server sends and accepts.

---

## Contents

- [What is recorded](#what-is-recorded)
- [Timings per protocol](#timings-per-protocol)
- [Tiers, retention, and resolution](#tiers-retention-and-resolution)
  - [Storage sizing](#storage-sizing)
- [Percentiles and their accuracy](#percentiles-and-their-accuracy)
- [Counters](#counters)
- [Gauges](#gauges)
- [Several instances](#several-instances)
- [Privacy](#privacy)
- [Settings](#settings)
- [REST API](#rest-api)
- [Analytics, Grafana, and OpenTelemetry](#analytics-grafana-and-opentelemetry)
- [Request history, TCP session history, and management history](#request-history-tcp-session-history-and-management-history)
- [Overhead](#overhead)
- [Troubleshooting](#troubleshooting)
- [Appendix: contract notes for implementers](#appendix-contract-notes-for-implementers)

---

## What is recorded

Each HTTP request and each TCP connection produces one record. Records are not stored one by one (except slow
requests). They are added to per-minute accumulators keyed by a **series key**, which hold counts, byte sums, and
histograms.

| Field | HTTP request | TCP connection |
|---|---|---|
| Instance | The Switchboard instance (`Analytics.InstanceId`) | The same |
| Listener | `Id` of the HTTP listener | `Id` of the TCP listener |
| Protocol | See [Protocols](#protocols) | `Tcp`, or `TcpProxyV2` when the origin is sent a PROXY v2 header |
| Client HTTP version | `Http11`, `Http2`, or `Http3` | Not applicable (null) |
| Endpoint | Endpoint identifier, or `(none)` when no endpoint matched | Not applicable (null) |
| TCP endpoint | Not applicable (null) | TCP endpoint identifier, or `(none)` when the listener has none |
| Origin | Origin identifier (a DNS instance rolls up to its origin), or `(none)` when no origin was reached | The same |
| Origin protocol | `Http11`, `Http2`, or `Http3` as negotiated; null when no origin was reached | Not applicable (null) |
| Status class | `Success`, `ClientError`, `ServerError` | From the close reason (see [TCP close reasons](#tcp-close-reasons-and-outcomes)) |
| Status code | The HTTP status sent to the client | Not applicable (null) |
| Response source | See [Response source](#response-source) | Not applicable (null) |
| Close reason, outcome | Not applicable (null) | See [TCP close reasons](#tcp-close-reasons-and-outcomes) |
| Timings | Start, first byte, end, origin time | Accept, origin connected, close |
| Bytes | Request body bytes in, response body bytes out | Bytes client to origin (in), origin to client (out) |

The series key is (instance, listener, protocol, client HTTP version, endpoint, TCP endpoint, origin, origin
protocol, status class, status code, response source, close reason). Each accumulator holds counts by status
class, byte sums, histograms of total time, first-byte time, origin time, gateway overhead, request size, and
response size, and the exact peak and connection-seconds of concurrent requests or connections (see
[`metric=concurrency`](#get-analyticsseries)). Connection setup histograms are kept in their own accumulators,
keyed as [Connection setup](#connection-setup) says.

When a dimension does not apply to a record (an endpoint on a TCP connection, a close reason on an HTTP request),
the record is grouped under `(none)` when you group by that dimension. Filter by protocol to keep HTTP and TCP
apart.

### Protocols

`Protocol` values are wire protocols. The application behind them (REST, S3, RESP, MCP) is told apart by listener
and endpoint.

| Value | How it is recognized |
|---|---|
| `Http11` | An HTTP/1.1 (or HTTP/1.0) request that is none of the kinds below |
| `Http2` | An HTTP/2 request that is none of the kinds below |
| `Http3` | An HTTP/3 request that is none of the kinds below |
| `WebSocket` | A request upgraded to a WebSocket tunnel. One record when the tunnel closes, with its duration and bytes |
| `Sse` | A response with `Content-Type: text/event-stream`. One record when the stream ends |
| `Grpc` | A request with `Content-Type: application/grpc` or `application/grpc+*` |
| `Tcp` | A TCP listener connection relayed without a PROXY header |
| `TcpProxyV2` | A TCP listener connection whose origin was sent a PROXY protocol v2 header |

The client HTTP version is a dimension of its own (`clientHttpVersion`), so `Grpc` over HTTP/2 and HTTP/3 can be
told apart.

### Status classes

| Class | HTTP | TCP |
|---|---|---|
| `Success` | Status below 400 | Close reasons `ClientFin`, `OriginFin`, `Drained`, `ShutDown`, `HandlerClosed` |
| `ClientError` | 400 to 499 | `ClientRst`, `IdleTimeout`, `LifetimeExceeded`, `RejectedLimit`, `RejectedFilter`, `NoEndpoint`, `ProxyProtocolRejected` |
| `ServerError` | 500 and up | `OriginRst`, `ConnectRefused`, `ConnectTimeout`, `DnsError`, `NoHealthyOrigin`, `HandlerError` |

`ErrorRate` everywhere is `(ClientErrorCount + ServerErrorCount) / Count`, a fraction from 0 to 1 (0 when `Count`
is 0). A gRPC call's status class follows its HTTP status; its `grpc-status` is counted separately (`groupBy=grpcStatus`).

### Response source

`Source` tells a response the origin sent from one Switchboard generated. It is null for TCP records.

| Value | Meaning |
|---|---|
| `Origin` | The origin's response, relayed (including a failed attempt's status when no retry succeeded) |
| `Cache` | Served from the response cache (a hit, a stale hit, or `only-if-cached` 504) |
| `NoRoute` | No endpoint matched (400) |
| `IpFilter` | Refused by the endpoint IP filter (403) |
| `Maintenance` | The endpoint is in maintenance |
| `Blocked` | `BlockHttp10` (505) or a WebSocket upgrade over HTTP/2 (400) |
| `Cors` | A CORS rejection: a preflight from an `Origin` the enabled policy does not allow (answered 204 without CORS headers), or a request from such an `Origin` whose response went out without CORS headers (unless Switchboard refused it for another reason, which keeps that source) |
| `AuthFailed` | Built-in or callback authentication failed (401, or 403 with `LegacyDenialStatus` `DistinguishForbidden`) |
| `RateLimited` | The endpoint rate limit or the origin concurrency threshold (429) |
| `TooLarge` | The request body exceeded `MaxRequestBodySize` (413) |
| `Timeout` | Switchboard answered 504 after a connect or response headers timeout, or because the decision hook, or a response transform before the response started, passed its timeout |
| `NoOrigin` | Switchboard answered 502 or 503 because no origin was available or every attempt failed; also a decision hook failure (500), an endpoint naming a decision handler or WebSocket interceptor the process has not registered (503), a response transform failure (500), a request body filter failure (500, v7.3.0), and a response a transform could not buffer under `Fail502` or a server-sent event over the transform's limit (502, policy `response_unbufferable`). The origin answered these, but the client got Switchboard's answer, so they count as Switchboard's (v7.1.0) |
| `Hook` | The embedding application's decision hook answered the request with `GatewayDecision.Respond`, at whatever status it chose, and no origin was contacted (v7.1.0; see [POLICIES.md, Hooks](POLICIES.md#hooks)); since v7.3.0 also a request body filter's rejection (policy `request_body_rejected`), where the origin may have received part of the body but never its end |
| `Static` | The endpoint answered by itself (`Action` `Respond` or `Redirect`), at the configured status; no origin was contacted (v7.4.0; see [POLICIES.md, Action](POLICIES.md#action-respond-and-redirect)) |
| `Intercepted` | An origin answered, and a [response rule](POLICIES.md#responserules) replaced its response (or forwarded the request to another origin, whose response was sent). The status is the one sent to the client; the origin is the one whose response matched, or the forward origin (v7.4.0) |

A `Hook` answer is not a rejection by itself: a hook can answer 200 for a route the application serves on its
own. Neither is a `Static` answer: a `410` from a static endpoint is what the endpoint is configured to send. The dashboard's Errors view lists it with the other responses Switchboard generated.

### TCP close reasons and outcomes

Every TCP connection ends with one `CloseReason`, which maps to one `Outcome` group. The same values are used by the
rollups, the [TCP session history](#tcp-sessions), the slow request store, and telemetry.

| `CloseReason` | Meaning | `Outcome` |
|---|---|---|
| `ClientFin` | The client closed first, cleanly | `Clean` |
| `OriginFin` | The origin closed first, cleanly | `Clean` |
| `ClientRst` | The client reset the connection | `ResetOrTimeout` |
| `OriginRst` | The origin reset the connection | `ResetOrTimeout` |
| `IdleTimeout` | No bytes either way for `IdleTimeoutMs` | `ResetOrTimeout` |
| `LifetimeExceeded` | Open longer than `MaxConnectionLifetimeMs` | `ResetOrTimeout` |
| `ConnectRefused` | Every origin tried refused the connection | `DialFailure` |
| `ConnectTimeout` | Every origin tried timed out (`ConnectTimeoutMs`) | `DialFailure` |
| `DnsError` | The origin host name did not resolve | `DialFailure` |
| `NoHealthyOrigin` | Every origin was unhealthy, ejected, or draining | `DialFailure` |
| `RejectedLimit` | Closed at accept: the listener's `MaxConnections` was reached | `Rejected` |
| `RejectedFilter` | Closed at accept: the TCP endpoint IP filter refused the client | `Rejected` |
| `NoEndpoint` | Closed at accept: no TCP endpoint serves the listener | `Rejected` |
| `Drained` | Closed after `DrainTimeoutMs` because the endpoint, origin, or listener was drained or changed | `Drained` |
| `ShutDown` | Closed by instance shutdown | `Drained` |
| `ProxyProtocolRejected` | Closed at accept by the listener's `AcceptProxyProtocol`: an untrusted peer while a header is required, or a PROXY v2 header that was missing, malformed, over 64 KiB, cut off, or late (`ProxyHeaderTimeoutMs`) | `Rejected` |
| `HandlerClosed` | A [TCP session handler](EMBEDDING.md#tcp-session-handlers) returned and ended the session without a relay end of its own (for example after a refused login or a client's `QUIT`); a handler that finished with `TcpRelay.PumpAsync` records the relay's end (`ClientFin`, `OriginRst`, and so on) instead (v7.1.0) | `Clean` |
| `HandlerError` | The TCP session handler threw, its factory threw or returned null, or no handler is registered under the endpoint's `Handler` key; the client is reset (v7.1.0) | `ResetOrTimeout` |

`Outcome` values: `Clean`, `DialFailure`, `ResetOrTimeout`, `Rejected`, `Drained`. A connection that failed over
to a second origin and then connected is recorded once, with the origin that served it, and counted in the
`TcpFailovers` counter.

### Not recorded

- Request and response bodies and headers. Analytics never stores either.
- Management listener traffic. It has its own [management history](#management-history) and is never mixed into
  the gateway charts.
- Gateway paths matching `Analytics.ExcludePaths` (default empty).
- CORS preflight `OPTIONS` requests answered by Switchboard from an allowed `Origin`. They are counted only in the
  `CorsPreflights` counter. A rejected preflight is counted there and also recorded with `Source: Cors`. An
  `OPTIONS` request proxied to an origin is recorded.
- Health checks Switchboard sends to origins. They are counted in `HealthChecks` and `HealthCheckFailures`, not as
  traffic.
- Cache refreshes Switchboard sends on its own (stale-while-revalidate). The client's request, served from the
  cache, is recorded with `Source: Cache`.

Every request and connection is recorded whatever the request history policy says. History policy decides which
history rows are stored; it never affects analytics.

---

## Timings per protocol

All timings are taken on the server with `Stopwatch.GetTimestamp()` and exclude the network between the client
and Switchboard. A client always sees more.

| Protocol | Start | First byte | End | Origin time |
|---|---|---|---|---|
| `Http11`, `Http2`, `Http3`, `Grpc` | Request headers parsed | Response status and headers handed to the client connection | Last body byte (and gRPC trailers) sent | From sending the request to the origin until the origin's response headers arrive (the last attempt) |
| `Sse` | As HTTP | As HTTP (the stream opened) | The stream closed | As HTTP |
| `WebSocket` | Upgrade request parsed | Upgrade response sent | Tunnel closed | Until the origin accepted the upgrade |
| `Tcp`, `TcpProxyV2` | Connection accepted | Origin connected and the PROXY v2 header sent | Both directions closed | Origin connect time (the same as first byte minus the IP filter and selection) |

**Gateway overhead** (latency kind `overhead`) is total time minus origin time minus the time spent sending the
response body, for HTTP requests that reached an origin. It covers routing, policies, waiting for a pooled origin
connection, and retries' backoff. It is not recorded for requests that never reached an origin, for WebSocket,
SSE, or TCP.

For a response served without an origin (cache hit, rejection), origin time and overhead are not recorded; first
byte and total are.

### Connection setup

Connection setup is measured separately from request timings, once per new connection, never per request.

| Latency kind | Measured from | To | Dimensions |
|---|---|---|---|
| `clientTls` | Client connection accepted | TLS handshake complete | instance, listener, `tlsVersion`, `cipherSuite` |
| `clientFirstRequest` | Client connection accepted | First request headers parsed | instance, listener, clientHttpVersion |
| `originPoolWait` | Request ready to send | An origin connection is available (per request) | instance, origin, originProtocol |
| `originDns` | Lookup started | Address returned (0 for a literal address or a cached answer) | instance, origin |
| `originConnect` | Connect started | Socket connected | instance, origin |
| `originTls` | Socket connected | TLS handshake complete | instance, origin, originProtocol |
| `tcpOriginConnect` | TCP client connection accepted | Origin connected and the PROXY v2 header sent | instance, listener, tcpEndpoint, origin, protocol |

How each kind is measured:

- `originDns`, `originConnect`, `originTls`: Switchboard opens every HTTP/1.1 and HTTP/2 origin connection itself,
  in the `SocketsHttpHandler` `ConnectCallback`: it resolves the name, connects, and for an https origin makes the
  TLS connection with the options, server name, and ALPN protocols the handler would use, timing each phase. The
  handler uses the returned TLS stream as is, so there is one handshake per connection, recorded once, under the
  protocol ALPN negotiated (`Http11` or `Http2`). A connection through an HTTP proxy is left to the handler and its
  TLS handshake is not timed. HTTP/3 opens QUIC connections with no callback, so `originDns`, `originConnect`, and
  `originTls` leave those connections out and the API says so with `SetupMeasured: false`.
- `originPoolWait` is recorded once per proxied request, not per connection: the wait for a `MaxParallelRequests`
  slot plus the time the request waited in the handler's queue for a connection. The queue time is .NET's
  `http.client.request.time_in_queue` (meter `System.Net.Http`), read in process with a `MeterListener` and
  attributed to the request it was measured on. A request that finds an idle pooled connection does not wait (0); a
  request that waits while a new connection opens includes that connection's DNS, connect, and TLS time, so pool
  wait is not added to the other setup kinds.
- New and reused origin connections are counted in `OriginConnectionsNew` and `OriginConnectionsReused`.
- `clientTls` and `clientFirstRequest` are **not recorded yet**. Both are measured from the moment the client
  connection is accepted, and the web server (Watson 8.1.0) exposes neither that moment nor the handshake's timing (its certificate selector
  runs during the handshake but reports no start or end):
  its `ConnectionReceived` event fires after the TLS handshake, and its connection identifier does not match the
  request's. .NET has no TLS handshake metric to fall back on (there is no `System.Net.Security` meter), and the
  `System.Net.Security` event source cannot tell one listener's handshakes from another's. Rather than record a
  wrong start time, these kinds return no data (`Latency.Count` 0) until the web server reports accept and
  handshake times.
- `tcpOriginConnect`: the TCP proxy's own dial, timed in the proxy.

### Latency kinds

`latency` (series and breakdown) and `measure` (histogram) take one of:

| Value | Response value | What | Applies to |
|---|---|---|---|
| `total` | `Total` | Start to end | Every protocol (TCP: session duration; WebSocket: tunnel duration) |
| `ttfb` | `Ttfb` | Start to first byte | Every protocol (TCP: accept to origin connected) |
| `origin` | `Origin` | Origin time | HTTP, gRPC, SSE, WebSocket, TCP |
| `overhead` | `Overhead` | Gateway overhead | HTTP and gRPC requests that reached an origin |
| `clientTls` | `ClientTls` | See [Connection setup](#connection-setup) | HTTP listeners with TLS (not recorded yet) |
| `clientFirstRequest` | `ClientFirstRequest` | | HTTP listeners (not recorded yet) |
| `originPoolWait` | `OriginPoolWait` | | HTTP origins |
| `originDns` | `OriginDns` | | HTTP origins (not HTTP/3) |
| `originConnect` | `OriginConnect` | | HTTP origins (not HTTP/3) |
| `originTls` | `OriginTls` | | HTTPS origins (not HTTP/3) |
| `tcpOriginConnect` | `TcpOriginConnect` | | TCP endpoints |

The first four are **request kinds**: they take every filter and `groupBy`. The rest are **setup kinds**: filters
and `groupBy` are limited to the dimensions in the [Connection setup](#connection-setup) table (anything else is
`400`), and the request counting fields of a response are 0; `Latency.Count` is the number of setups measured.

---

## Tiers, retention, and resolution

A flusher drains the recorder every `Analytics.FlushIntervalSeconds` (default 15) and adds what it drained to the
open bucket of all four tiers in one database transaction, so a minute bucket and the hour bucket that contains it
never disagree.

| Tier (`Resolution`) | `BucketMinutes` | Serves | Points per range | Default retention | Setting |
|---|---|---|---|---|---|
| `Minute` | 1 | `range=hour`, custom windows of 6 hours or less | 60 | 26 hours | `Analytics.MinuteRetentionHours` (1 to 168) |
| `QuarterHour` | 15 | `range=day` | 96 | 8 days | `Analytics.QuarterHourRetentionDays` (1 to 90) |
| `Hour` | 60 | `range=week` | 168 | 35 days | `Analytics.HourRetentionDays` (1 to 400) |
| `SixHour` | 360 | `range=month`, longer custom windows | 120 | 90 days | `Analytics.SixHourRetentionDays` (1 to 3650) |

- **Buckets are aligned to UTC.** A six-hour bucket starts at 00:00, 06:00, 12:00, or 18:00 UTC. A `range` ends
  with the bucket that contains now, which is open. `FromUtc` and `ToUtc` in a response are the aligned bounds
  (`ToUtc` is the end of the last bucket).
- **A custom window** (`fromUtc` and `toUtc`) gets the smallest of 1, 15, 60, or 360 minutes that gives at most
  360 points, raised to the next tier when the window starts before the finer tier's retention. `fromUtc` is
  aligned down and `toUtc` up to that bucket. `bucketMinutes` overrides the choice; a window and bucket that would
  return more than 1000 points are refused with `400`.
- **Every bucket is present.** An empty bucket comes back as zeros (latency `null`), so a chart needs no gap
  filling. The last bucket carries `Open: true` while it is still filling.
- **`Partial: true`** means some data may be missing: an instance listed as alive has not flushed for more than
  two flush intervals, or the window starts before the tier's configured retention (`RetentionHours` in the
  catalog).
- **The data lags by at most one flush interval.** The open bucket is read from storage plus this instance's
  unflushed recorder, so a request shows up on the instance that served it at once and on other instances within
  `FlushIntervalSeconds`.
- **A restart neither drops nor double counts.** An instance reads its own open buckets back on start.

Rollups, gauge samples, and slow requests are stored in the configured database (SQLite or PostgreSQL), in the
tables `analytics_rollups`, `analytics_setup_rollups`, `analytics_counters`, `analytics_samples`,
`analytics_dimension_counts` (status codes, gRPC status, hosts, clients), and `analytics_slow_requests`. Histograms
are stored as a fixed-layout binary column. A janitor deletes each tier's buckets past its retention and slow
requests past `Analytics.SlowRequestRetentionDays`. It runs every ten minutes.

- **One row per tier, bucket, instance, and series.** Each flush rewrites this instance's rows of its open bucket
  in every tier (delete, then insert) in one transaction, and records the flush in `analytics_instances`
  (`instance_id`, `last_flush_utc`, `version`, `flush_interval_seconds`), which `Instances` and `IsAlive` are read
  from. An instance never writes another instance's rows.
- **Histogram layout.** A histogram column holds: a format byte (`1`); a kind byte (`1` latency in microseconds,
  `2` size in bytes); then unsigned LEB128 varints for the exact sum, the exact maximum, the number of non-empty
  buckets, and for each non-empty bucket the gap since the previous non-empty bucket and its count. Latency
  histograms have 560 buckets: values 0 to 15 one bucket each, then 16 buckets per power of two up to 2^38 - 1
  microseconds (about 76 hours); size histograms have 42: 0, then one per power of two, the last holding 2^40
  bytes and up. A reader refuses an unknown format or kind, a truncated or overlong varint, a bucket out of range,
  a zero count, and trailing bytes.
- **Timestamps** are UTC: round-trip text in SQLite, `TIMESTAMP(6)` holding UTC in PostgreSQL.
- **Memory.** The recorder keeps up to `RecorderStripes` stripes per active series, each about 9.4 KB, allocated
  when a core first records into the series.

### Storage sizing

How much database the analytics tables take on one instance, measured by writing synthetic rollups through the
storage layer for N active series (one series is one combination of listener, protocol, endpoint, origin, status,
and the other series dimensions; `OverflowedSeries` and `switchboard_analytics_series` show the live count). Each
series carried about 60 requests a minute with skewed traffic and lognormal latency, `CaptureClients` on (up to 32
client addresses, 8 user agents, and 6 credentials per endpoint), 2 hosts and 4 status codes per endpoint, and
the gauges of a typical deployment sampled every 60 seconds. "Per hour" and "per day" are what is added while
traffic runs; "steady state" is the size once every tier holds its default retention (1560 minute, 768
quarter-hour, 840 hour, and 360 six-hour buckets). Bytes include indexes: SQLite from `dbstat`, PostgreSQL from
`pg_total_relation_size` after `VACUUM ANALYZE`.

| Database | Active series | Rows per hour | MB per hour | Rows per day | MB per day | Steady-state rows | Steady-state size |
|---|---|---|---|---|---|---|---|
| SQLite | 50 | 30,673 | 6.2 | 736,157 | 148 | 2.0 million | 455 MB |
| SQLite | 200 | 107,093 | 21.9 | 2.6 million | 526 | 7.4 million | 1.7 GB |
| SQLite | 2000 | 942,631 | 196 | 22.6 million | 4,705 | 70.6 million | 16.1 GB |
| PostgreSQL | 50 | 30,673 | 5.9 | 736,157 | 141 | 2.0 million | 426 MB |
| PostgreSQL | 200 | 107,093 | 20.6 | 2.6 million | 495 | 7.4 million | 1.6 GB |
| PostgreSQL | 2000 | 942,631 | 179 | 22.6 million | 4,307 | 70.6 million | 14.8 GB |

Where the space goes at 2000 series (SQLite / PostgreSQL):

| Table | Rows per hour | MB per hour | Steady-state rows | Steady-state size |
|---|---|---|---|---|
| `analytics_rollups` | 130,333 | 73.4 / 64.5 | 7.1 million | 6.2 / 5.6 GB |
| `analytics_dimension_counts` | 685,483 | 103.4 / 97.3 | 56.7 million | 8.7 / 8.0 GB |
| `analytics_setup_rollups` | 26,067 | 4.9 / 4.5 | 1.4 million | 386 / 372 MB |
| `analytics_counters` | 52,133 | 7.1 / 6.1 | 2.8 million | 393 / 342 MB |
| `analytics_samples` | 48,614 | 7.2 / 7.0 | 2.6 million | 397 / 393 MB |

- **A rollup row** with its indexes takes about 550 bytes in the minute tier on SQLite (480 on PostgreSQL), and
  1000 to 1500 bytes in the coarser tiers, whose histograms have more non-empty buckets. Counter, sample, and
  dimension rows take 120 to 170 bytes.
- **Client capture is the largest lever.** Dimension counts are over half the bytes, most of them client
  addresses, user agents, and credentials. With `CaptureClients` off that table shrinks by 85 to 89%, so 2000
  series take about 8 GB instead of 16 (derived from the table sizes, not measured separately).
- **Retention is the next.** Steady state is linear in each tier's bucket count: the minute tier holds about 44% of
  the rollup rows at the defaults (1560 of 3528 buckets per series), the six-hour tier about 10%.
- **Slow requests** take about 405 bytes a row on SQLite and 464 on PostgreSQL. The worst case at the defaults
  (60 a minute for 7 days, 604,800 rows) is about 234 MB on SQLite and 268 MB on PostgreSQL.
- **Several instances on one database** each write their own rows, so multiply by the number of instances.
- **Fewer requests per series** mean smaller histograms and fewer distinct clients, so lower numbers; these
  figures are an upper guide for the stated traffic, not a promise.
- **Write volume.** At 2000 series each flush rewrites about 8,000 rollup rows and up to 120,000 dimension rows.
  On PostgreSQL autovacuum reclaims the deleted rows; SQLite reuses free pages, and its `dbstat` figure counts the
  free space inside pages.

`StoredBytes` in the catalog and the `switchboard_analytics_stored_bytes` gauge report the live size. PostgreSQL
always reports it; SQLite reports it only when the SQLite library includes the `dbstat` table, which the
`SQLitePCLRaw` library bundled with Switchboard does not, so on a default SQLite install both are absent.

[`GET /analytics/storage`](#get-analyticsstorage) reports the live figures on every install, bundled SQLite
included: the database size, rows and bytes per table group (analytics, request history, TCP session history,
management history, and the rest), growth per day, the steady state at the configured retention and the series
active now, the free disk, and tips with the saving of each. The dashboard shows the sizes as they are now (no
growth or steady-state figures, which extrapolate from a short window on a new or idle install) in the Storage panel
of the Analytics Instances view, a Database tile on the Overview, and next to the retention fields on the Settings
page, and the server logs the projection once after start:

```
[AnalyticsStorageService] storage: database 414.1 MB on SQLite (2.1 TB free on its volume); analytics and history projected at 1.8 GB at the configured retention (analytics 17.1 MB, request history 1.8 GB, TCP session history 0 B, management history 138.5 KB), growing 66.3 MB a day
```

---

## Percentiles and their accuracy

Every latency surface reports p50, p95, p99, p99.9, and average, plus maximum where it fits. In JSON they are one
object, `LatencySummary`, in milliseconds:

```json
{ "Count": 9000, "P50": 4.1, "P95": 18.2, "P99": 41.0, "P999": 120.5, "Avg": 6.37, "Max": 310.2 }
```

| Field | Type | Meaning |
|---|---|---|
| `Count` | integer | Samples in the histogram |
| `P50`, `P95`, `P99`, `P999` | number or null | 50th, 95th, 99th, and 99.9th percentile, ms |
| `Avg` | number or null | Exact mean, ms |
| `Max` | number or null | Exact maximum, ms |

A whole `LatencySummary` is null when it has no samples. A field the request did not ask for (series
`percentiles`) is null.

Latency is kept as a log-linear histogram over microseconds: 16 sub-buckets per power of two, linear below 16
microseconds, capped at 2^38 - 1 microseconds (about 76 hours). A percentile is the midpoint of the bucket it falls
in, so it is within 3.2% of the exact value. The average and the maximum are exact: the histogram keeps an exact
sum and maximum beside the buckets.

Merging two histograms adds their buckets, so merging minutes into an hour, or instances into one view, gives the
histogram of all the requests together. A p99 over a week is the p99 of that week's requests, not an average of
daily p99s.

Request and response sizes use power-of-two buckets from 0 to 2^40 bytes. Size percentiles (`RequestBytesP95`,
`ResponseBytesP95`) are within a factor of two; size averages are exact.

---

## Counters

Counters count events that are not requests. They are kept per bucket and tier like the rollups, with the
dimensions listed (instance always), and read with `series?metric=counter&counter=<name>`. Names match
case-insensitively in the query and come back as written here.

| Counter | Dimensions | Counts |
|---|---|---|
| `Retries` | listener, endpoint, origin | Retry attempts (origin is the one retried against) |
| `Failovers` | listener, endpoint, origin | Requests that moved to a lower priority tier |
| `RetryAfterHonored` | listener, endpoint, origin | Retries delayed by an origin's `Retry-After` |
| `RetryBudgetExhausted` | listener, endpoint | Retries refused by the retry budget |
| `RateLimited` | listener, endpoint | Requests refused by the endpoint rate limit |
| `RateLimitStoreFallbacks` | listener, endpoint | Shared rate limit decisions taken without the shared store (`OnStoreFailure` `LocalFallback` or `FailOpen`) |
| `CacheHits`, `CacheMisses`, `CacheStaleHits`, `CacheRevalidations`, `CacheStores`, `CacheNotStored` | listener, endpoint | Response cache events |
| `CacheBytesServed` | listener, endpoint | Response bytes served from the cache |
| `CacheKeysPurged` | listener, endpoint | Cache keys deleted: by `POST /cache/purge` (no listener; no endpoint for a purge of every endpoint) and by unsafe requests that invalidate the URL |
| `CorsPreflights` | listener, endpoint | Preflights answered by Switchboard |
| `TimeoutsConnect`, `TimeoutsFirstByte`, `TimeoutsIdle`, `TimeoutsTotal` | listener, endpoint, origin | Timeouts by kind (`Timeouts.ConnectTimeoutMs`, `ResponseHeadersTimeoutMs`, `IdleTimeoutMs`, endpoint `TimeoutMs`). A wait for response headers that ran out is `TimeoutsTotal` when the endpoint's `TimeoutMs` was the limit in force (set, and no larger than `ResponseHeadersTimeoutMs` or with that unset), else `TimeoutsFirstByte` |
| `AuthFailuresApiKey`, `AuthFailuresJwt`, `AuthFailuresCallback`, `AuthFailuresBasic`, `AuthFailuresForwardAuth` | listener, endpoint | Authentication failures by scheme (`Basic` and `ForwardAuth` since v7.4.0; a forward authentication failure is a denial relayed from the service, or the service unreachable or timed out) |
| `ForwardAuthSubrequests` | listener, endpoint | Forward authentication subrequests sent; answers reused from the success cache are not counted (v7.4.0) |
| `ManagementLogins`, `ManagementLoginFailures` | | `POST /login` results |
| `Ejections`, `EarlyReturns`, `BackoffDoublings` | origin | Passive ejection events, HTTP and TCP (`BackoffDoublings`: ejections lengthened by backoff) |
| `HealthChecks`, `HealthCheckFailures` | origin | Active health checks |
| `AffinityHits`, `AffinityMisses`, `AffinityCookiePins`, `AffinityPinsMovedByDrain` | listener, endpoint, origin | Affinity events. A request that carried a learned session or a valid affinity cookie is a hit when the first attempt went to that origin and a miss otherwise (origin: the pinned one); a miss whose pinned origin was draining is also a pin moved by drain. `AffinityCookiePins` counts `Set-Cookie` headers issued (origin: the one named) |
| `OriginConnectionsNew`, `OriginConnectionsReused` | origin | Requests that opened a new origin connection, or reused one |
| `Http3Downgrades`, `ProtocolFallbacks` | origin | Origin protocol downgrades (HTTP/3 sent as HTTP/2 because of the `Host`), and responses whose HTTP version is lower than the one asked for (`ProtocolFallback` let ALPN or the handler fall back) |
| `SharedStoreOperations`, `SharedStoreFailures` | | Shared state store calls, and those that failed (a cancelled call is not a failure) |
| `SharedStoreMicroseconds` | | Total time of shared state store calls in microseconds; divided by `SharedStoreOperations` it is the average call latency |
| `ResponsesCompressed`, `CompressionBytesSaved`, `RequestsDecompressed` | listener, endpoint | Compression |
| `HistoryWritten`, `HistorySampledOut`, `HistoryDisabled`, `HistoryDropped` | listener, endpoint, tcpEndpoint | Request history, TCP session history, and management history rows by outcome. `HistoryDropped` counts rows lost to a full queue or a failed database write; `HistoryDisabled` counts rows no policy records (history off, or a management path in `ManagementHistory.ExcludePaths`). Management history rows count under the listener `management` |
| `ProxyV2HeaderBytes` | listener, tcpEndpoint, origin | Bytes of PROXY v2 headers sent (origin: the parent of an expanded instance). Connections sent with PROXY v2 are the requests with protocol `TcpProxyV2` |
| `TcpFailovers` | listener, tcpEndpoint, origin | TCP connections that moved to another origin after a dial failure (origin is the one that failed) |
| `TlsHandshakes`, `TlsHandshakeFailures`, `MutualTlsFailures` | listener | Client TLS handshakes. Not recorded yet: the web server exposes no handshake hook (as with `clientTls`), so they read 0 |
| `DnsAddressesAdded`, `DnsAddressesRemoved`, `DnsResolutionFailures` | origin | DNS expansion and (7.4.0) SRV discovery changes: instances added and removed, failed or empty lookups |
| `LargeRequestBodies`, `LargeResponseBodies` | listener, endpoint | Bodies of at least `Analytics.LargeBodyThresholdBytes` |
| `SseEventsRelayed` | listener, endpoint | SSE events relayed (counted on blank-line event terminators; the bytes are never changed) |
| `AcmeRenewals`, `AcmeRenewalFailures` | | Certificate orders (counted by the instance that ran them) |
| `OriginWaits`, `OriginWaitTimeouts` | listener, endpoint | 7.4.0. Requests held because no origin was available (`RetryPolicy.WaitForOriginMs`), and those for which none became available in time |
| `StaticResponses` | listener, endpoint | 7.4.0. Requests an endpoint answered by itself (`Action` `Respond` or `Redirect`) |
| `ResponseRuleMatches` | listener, endpoint, origin | 7.4.0. Origin responses a response rule replaced or forwarded; the origin is the one whose response matched |

---

## Gauges

A sampler reads existing state every `Analytics.SampleIntervalSeconds` (default 60) and folds each reading into
the open bucket of every tier as last, minimum, maximum, sum, and count. Nothing new runs on a request path.

| Gauge | Dimensions | Scope | Kind | Unit |
|---|---|---|---|---|
| `ConnectionsOpen` | listener, protocol | Instance | Level | Count |
| `ConnectionsPeak` | listener, protocol | Instance | Level (exact peak since the last sample, counted on connect and disconnect) | Count |
| `ConnectionsOpened`, `ConnectionsClosed` | listener, protocol | Instance | Delta | Count |
| `WebSocketTunnelsOpen`, `SseStreamsOpen` | listener, endpoint | Instance | Level | Count |
| `WebSocketTunnelsOpened` | listener, endpoint | Instance | Delta | Count |
| `OriginHealthy`, `OriginUnhealthy`, `OriginEjected`, `OriginDraining` | origin | Shared | Level (1 or 0) | Boolean |
| `OriginActiveRequests`, `OriginPendingRequests`, `OriginTcpConnections` | origin | Instance | Level | Count |
| `AffinitySessions` | origin | Instance | Level | Count |
| `InstanceReady`, `InstanceDrained`, `InstanceShuttingDown` | | Instance | Level (1 or 0) | Boolean |
| `InstanceUptimeSeconds` | | Instance | Level | Seconds |
| `CertificateDaysToExpiry` | certificate | Shared | Level | Days |
| `SharedStoreUp` | | Instance | Level (1 or 0) | Boolean |
| `ProcessCpuPercent` | | Instance | Level | Percent |
| `ProcessWorkingSetBytes`, `GcHeapBytes` | | Instance | Level | Bytes |
| `GcPauseMs` | | Instance | Delta | Ms |
| `GcCollections` | | Instance | Delta (collections of any generation) | Count |
| `ThreadPoolQueueLength`, `ThreadPoolThreads`, `ProcessHandles`, `HistoryQueueDepth` | | Instance | Level | Count |
| `DatabaseBytes` | | Shared | Level | Bytes |

`HistoryQueueDepth` is the rows waiting in the request history, TCP session history, and management history
writers together.
`DatabaseBytes` is the size of the whole database as `GET /analytics/storage` last measured it (at most every five
minutes), so its line shows how the database grows.

- **Scope** `Instance`: every instance samples its own. `Shared`: one instance samples for all (the live instance
  with the lowest `InstanceId`), so the value is never double counted.
- **Kind** `Delta`: the reading is the change since the previous sample, so `Sum` is the total for the bucket.
  `Level`: a reading of the current value.
- A 0 or 1 gauge's `Average` is the share of samples in that state, which draws an origin health timeline.
- An `Origin*` state gauge reads `OriginHealthy` 1 when the origin is healthy and none of ejected or draining;
  exactly one of the four is 1 at each sample. Before an origin's first completed health check its state is
  unknown, so none of the four is read (a gap) unless it is draining or ejected.
- `certificate` is the first DNS name of a certificate Switchboard holds (ACME, a listener's PFX, or the
  management listener's), or the certificate's simple name when it has no DNS name.
- A point with `SampleCount: 0` had no reading in that bucket. That is a gap, not a zero, and its value fields
  are null.
- HTTP listeners: the web server raises no event when a client connection closes, so `ConnectionsOpen` is the
  level read at each sample from its statistics (HTTP/1.1 connections; HTTP/2 and HTTP/3 as open streams, as the
  live route reports them), and `ConnectionsPeak` and `ConnectionsClosed` are sampled for TCP listeners only.
  `ConnectionsOpened` is counted for both.
- `AffinitySessions` is each instance's own view: the learned sessions (`Affinity.LearnFromResponseHeader`) it
  learned or used and that have not expired, per origin (DNS instances counted under their origin), tracked in
  memory up to 100,000 sessions. The shared state store cannot count its entries, so with a shared store a
  session used by several instances is counted by each; with the `Memory` store the sum over instances is exact.
- Samples are stored in `analytics_samples` (one row per tier, bucket, instance, gauge, and dimension values),
  with the same per-tier retention as the rollups. A `Shared` gauge's row carries the id of the instance that
  sampled it.

---

## Several instances

Several Switchboard instances may share one database. Every instance writes only its own rows; a query reads every
instance's rows and merges them, so a p99 is the p99 of every request on every instance.

- `Analytics.InstanceId` names the instance. The default is the machine name and the management port
  (`host-a:9000`), which stays the same across restarts.
- `instance=<id>` limits a query to one instance; `groupBy=instance` splits it per instance.
- Each windowed response lists `Instances`: every instance that contributed, with `LastFlushUtc`, `IsAlive`, and
  `Version`. `IsAlive` is true when the instance flushed within the last two flush intervals. A dead instance's
  data stays in the results until its buckets age out.
- Gauges with `Shared` scope are sampled by one instance at a time (the live instance with the lowest
  `InstanceId`). If it stops, the next takes over within two sample intervals.
- The `live` route reports this instance read now, plus the other instances' latest samples. It makes no call to
  other instances.
- TCP live sessions (`/tcp-sessions/active`) are this instance's connections only.

---

## Privacy

Analytics stores no request or response bodies and no headers.

**Client identities are captured by default** (`Analytics.CaptureClients`, default `true`). They are personal
data. They appear in two places: the client breakdowns (`groupBy=clientIp`, `userAgent`, `credential`) and the
`ClientIp` of slow requests. Turning `CaptureClients` off stops storing them; the client breakdowns then answer
`Applicable: false` with no rows, and new slow requests have `ClientIp: null`.

- `clientIp` is the resolved client address (after trusted forwarding headers, or the inbound PROXY v2 header on a
  TCP listener with `AcceptProxyProtocol`), `userAgent` the product token of
  the `User-Agent` header (`curl` from `curl/8.4.0`), and `credential` the name of the credential or API key that
  authenticated the request.
- Client and host values are counted per listener and bucket with a bounded sketch that keeps 32 values; the rest
  are counted under `(other)`.

**Slow requests store the request path** (without the query string), the same as request history does.

**Request history redaction applies here too** (v7.4.0). The `ClientIp` and `Path` rules of
`RequestHistory.Redaction` and the endpoint's `History.Redaction` (see [POLICIES.md](POLICIES.md#redaction)) are
applied to the client address counted in the `clientIp` breakdown and to the path and client address of slow
requests, so a masked address (`203.0.113.0/24`) or a hashed one (`hmac:...`) is what analytics stores and groups by.
They apply whether or not request history is on. Rows stored before a rule was added keep their values.

**TCP session history stores client and origin addresses** (and the load balancer's address, `PeerAddress`, when a
TCP listener reads its PROXY v2 header; the client address is then the one the header named), and the TLS server
name (SNI) when `Listeners.Tcp[].CaptureSni` is on (default `true`). SNI is read from the client's TLS ClientHello without
terminating TLS. Turn it off per TCP listener when the server name is sensitive (see [Settings](#settings)).

**Management history** stores who called the management API (user or credential name), from where, and what,
never request bodies unless `ManagementHistory.CaptureWriteRequestBodies` is on, and never `Authorization`,
cookies, passwords, or tokens.

`DELETE /_sb/v1.0/analytics?confirm=true` removes everything analytics has stored, including client values.
`POST /tcp-sessions/cleanup` and the retention settings remove TCP sessions.

---

## Settings

Settings are in the `Analytics`, `ManagementHistory`, and `TcpSessionHistory` blocks of `sb.json`, plus
`CaptureSni` on each TCP listener. `GET /settings` returns the three blocks; `PUT /settings` changes them (send
back the object from `GET /settings` with your edits, as for every other block). Settings marked "Restart" are
listed in `restartRequiredSettings`, the rest in `runtimeEditableSettings`. Out-of-range numbers are clamped into
range, as for the other Switchboard settings.

### `Analytics`

| Setting | Type | Default | Range | Applies |
|---|---|---|---|---|
| `Enable` | boolean | `true` | | At once. Off, recording is one volatile read and a return; the routes keep answering from what is stored and the catalog reports `Enable: false` |
| `InstanceId` | string | null (machine name and management port, `host-a:9000`) | 1 to 64 characters: letters, digits, `.`, `-`, `_`, `:` | Restart |
| `FlushIntervalSeconds` | integer | `15` | 5 to 60 | At once |
| `SampleIntervalSeconds` | integer | `60` | 10 to 3600 | At once |
| `MinuteRetentionHours` | integer | `26` | 1 to 168 | Next prune |
| `QuarterHourRetentionDays` | integer | `8` | 1 to 90 | Next prune |
| `HourRetentionDays` | integer | `35` | 1 to 400 | Next prune |
| `SixHourRetentionDays` | integer | `90` | 1 to 3650 | Next prune |
| `MaxSeries` | integer | `2000` | 100 to 100000 | New series only. Past it, new series fold into `(other)` per dimension; the catalog reports how many did |
| `RecorderStripes` | integer | `0` (one per core, at most 8) | 0, or 1 to 64 rounded up to a power of two | Restart |
| `ExcludePaths` | string[] | `[]` | At most 64 globs (`*` matches any characters), matched case-insensitively against the gateway request path without the query | At once |
| `SlowRequestThresholdMs` | integer | `1000` | 1 to 600000 | At once |
| `SlowRequestMaxPerMinute` | integer | `60` | 0 to 10000 per instance (0 turns slow requests off) | At once |
| `SlowRequestRetentionDays` | integer | `7` | 1 to 90 | Next prune |
| `CaptureClients` | boolean | `true` | | At once |
| `LargeBodyThresholdBytes` | integer (int64) | `104857600` (100 MiB) | 1048576 to 1099511627776 | At once |

### `ManagementHistory`

| Setting | Type | Default | Range | Applies |
|---|---|---|---|---|
| `Enable` | boolean | `true` | | At once |
| `RetentionDays` | integer | `30` | 0 to 3650 (0 keeps rows until deleted) | Next prune |
| `ExcludePaths` | string[] | `["/_sb/v1.0/analytics*", "/_sb/v1.0/management-history*", "/_sb/health", "/_sb/ready"]` | At most 64 globs, matched against the management request path; the defaults follow `Management.BasePath` | At once |
| `CaptureWriteRequestBodies` | boolean | `false` | | At once. On, `POST`, `PUT`, and `DELETE` request bodies are stored with secrets masked as `"********"` (the same masking `GET /settings` uses); bodies of `/login`, `/me/password`, `/users/{id}/password`, and credential routes are never stored |
| `MaxRequestBodySize` | integer | `65536` | 0 to 1048576 bytes; a larger body is not stored | At once |

### `TcpSessionHistory`

| Setting | Type | Default | Range | Applies |
|---|---|---|---|---|
| `Enable` | boolean | `true` | | At once. Off, no session rows are written whatever the TCP history policies say; the live table still works |
| `RetentionDays` | integer | `7` | 0 to 3650 (0 keeps rows until deleted) | Next prune |

Which TCP connections get a row is decided by the TCP history policy (`TcpEndpoints[].History`, then
`Listeners.Tcp[].History`, then record every connection): `Enabled`, `SampleRate` (one roll per connection, shared
with the open and close log lines), and `AlwaysRecordErrors` (any outcome other than `Clean` is kept). Rows are
written in batches by a background writer with the request history batch settings (`RequestHistory.BatchSize`,
`BatchMaxWaitMs`, `QueueCapacity`); a full queue drops the row.

### `Listeners.Tcp[].CaptureSni`

| Setting | Type | Default | Applies |
|---|---|---|---|
| `CaptureSni` | boolean | `true` | Restart (like every `Listeners` change) |

On, the server name is read inline: as the relay forwards the client's first bytes to the origin, a copy of them
goes to the ClientHello parser, at most 16389 bytes (one TLS record) and only bytes that arrive within 250 ms of
accept. Nothing is held back or changed, so no connection waits for the capture, and protocols where the server
speaks first (MySQL, SMTP, FTP) relay exactly as with the setting off. A connection that is not TLS, or whose first
bytes arrive later than 250 ms after accept, gets `SniHostname: null`. Turn it off when the server name should not
be stored.

```json
{
  "Analytics": { "Enable": true, "CaptureClients": false, "SlowRequestThresholdMs": 500 },
  "ManagementHistory": { "RetentionDays": 90 },
  "TcpSessionHistory": { "RetentionDays": 14 },
  "Listeners": { "Tcp": [ { "Id": "mysql", "Port": 3306, "CaptureSni": false } ] }
}
```

---

## REST API

Every route is on the management listener under the base path (`/_sb/v1.0`), requires authentication, and appears
in the OpenAPI document: `/analytics/*` and slow requests under the **Analytics** tag, management history under
**Management History**, and TCP sessions under **TCP sessions**.

| Route | Returns | Credential |
|---|---|---|
| `GET /analytics/series` | A time series of requests, errors, bytes, latency, concurrency, or a counter | Any |
| `GET /analytics/breakdown` | Totals per group | Any |
| `GET /analytics/histogram` | A latency or size distribution | Any |
| `GET /analytics/gauges` | Sampled gauges over time | Any |
| `GET /analytics/catalog` | What analytics holds, and its settings | Any |
| `GET /analytics/live` | This instance now, and the other instances' latest samples | Any |
| `GET /analytics/storage` | Database size by table group, growth, projection at the configured retention, and tips | Any |
| `GET /analytics/slow-requests`, `POST /analytics/slow-requests/enumerate` | Slow requests and connections, paged | Any |
| `DELETE /analytics?confirm=true` | Clears analytics | Write access |
| `GET /management-history`, `POST /management-history/enumerate` | Management API calls, paged | Administrator |
| `GET /management-history/{id}` | One management API call | Administrator |
| `GET /management-history/stats` | All-time counts | Administrator |
| `GET /management-history/timeseries` | Bucketed activity | Administrator |
| `GET /management-history/breakdown` | Calls by route group, route, or caller | Administrator |
| `POST /management-history/cleanup` | Deletes old management API calls | Administrator |
| `GET /tcp-sessions`, `POST /tcp-sessions/enumerate` | Closed TCP sessions, paged | Any |
| `GET /tcp-sessions/{id}` | One TCP session | Any |
| `GET /tcp-sessions/stats` | All-time counts | Any |
| `GET /tcp-sessions/timeseries` | Bucketed activity | Any |
| `POST /tcp-sessions/cleanup` | Deletes old sessions | Write access |
| `GET /tcp-sessions/active`, `POST /tcp-sessions/active/enumerate` | TCP connections open on this instance, paged | Any |

"Any" means any accepted credential, read-only included. "Write access" refuses a read-only credential with
`403`. "Administrator" is the admin token, or a session or credential of a user with `IsAdmin` that is not
read-only; anyone else gets `403`.

**JSON casing.** The `/analytics/*` routes and the session and management history records are **PascalCase**, like
the resource models. The `stats`, `timeseries`, and `cleanup` routes of `/tcp-sessions` and `/management-history`
are **camelCase**, like `/history/stats`, `/history/timeseries`, and `/history/cleanup`. Query parameter names are
camelCase. Query parameter values (`range=hour`, `groupBy=tcpEndpoint`, `protocol=Http2`) match
case-insensitively; the server always answers with the spelling in this document.

### Common parameters

The windowed routes (`series`, `breakdown`, `histogram`, `gauges`, `catalog`) take these (`catalog` takes only the first
four and ignores the others):

| Parameter | Type | Default | Values and bounds | Notes |
|---|---|---|---|---|
| `range` | string | `day` | `hour`, `day`, `week`, `month` | Picks the tier. Not allowed with `fromUtc` or `toUtc` |
| `fromUtc` | ISO 8601 | | Any; a start older than the tier's retention answers `Partial: true` | Custom window start; requires `toUtc` |
| `toUtc` | ISO 8601 | | Later than `fromUtc`, at most one bucket past now | Custom window end; requires `fromUtc` |
| `bucketMinutes` | integer | Chosen by the window | `1`, `15`, `60`, `360` | Must be servable by the tier's retention; at most 1000 points |
| `instance` | string list | all | Instance ids | Comma-separated, exact |
| `listener` | string list | all | Listener ids | Comma-separated, case-insensitive |
| `protocol` | string list | all | [Protocols](#protocols) | Comma-separated |
| `clientHttpVersion` | string list | all | `Http11`, `Http2`, `Http3` | Comma-separated |
| `endpoint` | string list | all | Endpoint identifiers, `(none)` | Comma-separated, exact |
| `tcpEndpoint` | string list | all | TCP endpoint identifiers, `(none)` | Comma-separated, exact |
| `origin` | string list | all | Origin identifiers, `(none)` | Comma-separated, exact. A DNS instance's name (`api@10.0.0.7`) is `400`; use the origin |
| `originProtocol` | string list | all | `Http11`, `Http2`, `Http3` | Comma-separated |
| `statusClass` | string list | all | `Success`, `ClientError`, `ServerError` | Comma-separated |
| `source` | string list | all | [Response source](#response-source) values | Comma-separated. Matches HTTP records only |
| `closeReason` | string list | all | [Close reasons](#tcp-close-reasons-and-outcomes) | Comma-separated. Matches TCP records only |
| `outcome` | string list | all | `Clean`, `DialFailure`, `ResetOrTimeout`, `Rejected`, `Drained` | Comma-separated. Matches TCP records only |
| `excludeStatus` | integer list | none | Status codes 400 to 599 | Comma-separated. Left out before aggregation, so charts and totals agree (`excludeStatus=404`) |

Filters on different parameters combine with AND; values within one parameter combine with OR. Identifiers that do
not exist (any more) are accepted and simply match nothing, so a deleted endpoint's history stays readable.

`groupBy` takes one dimension. Its values, and the routes that take each:

| `groupBy` | Response `GroupBy` | series | breakdown | gauges | Notes |
|---|---|---|---|---|---|
| `none` | `None` | yes | | yes | One series (series and gauges default) |
| `instance` | `Instance` | yes | yes | yes | |
| `listener` | `Listener` | yes | yes | yes | |
| `protocol` | `Protocol` | yes | yes | yes | |
| `clientHttpVersion` | `ClientHttpVersion` | yes | yes | | |
| `endpoint` | `Endpoint` | yes | yes (default) | yes | |
| `tcpEndpoint` | `TcpEndpoint` | yes | yes | | |
| `origin` | `Origin` | yes | yes | yes | |
| `originProtocol` | `OriginProtocol` | yes | yes | | |
| `statusClass` | `StatusClass` | yes | yes | | |
| `statusCode` | `StatusCode` | yes | yes | | HTTP records; TCP under `(none)` |
| `source` | `Source` | yes | yes | | |
| `closeReason` | `CloseReason` | yes | yes | | |
| `outcome` | `Outcome` | yes | yes | | |
| `tlsVersion` | `TlsVersion` | yes | yes | | `latency=clientTls` only. Values `Tls12`, `Tls13` |
| `cipherSuite` | `CipherSuite` | | yes | | `latency=clientTls` only. IANA names (`TLS_AES_128_GCM_SHA256`) |
| `certificate` | `Certificate` | | | yes | `CertificateDaysToExpiry` only |
| `grpcStatus` | `GrpcStatus` | | yes | | Counts only. Values `OK`, `CANCELLED`, ... `UNAUTHENTICATED` |
| `host` | `Host` | | yes | | Counts only, estimated. The `Host` header (or `:authority`) without the port |
| `clientIp` | `ClientIp` | | yes | | Counts only, estimated; needs `CaptureClients` |
| `userAgent` | `UserAgent` | | yes | | Counts only, estimated; needs `CaptureClients` |
| `credential` | `Credential` | | yes | | Counts only, estimated; needs `CaptureClients` |

`top` (integer, 1 to 50; default 8 for series, 20 for breakdown, 10 for gauges) caps the groups. Series and
breakdown groups past `top`, ranked as the route says, merge into one group named `(other)` (with `Other: true`),
so groups always add up to the total. Gauge series past `top` are dropped instead (levels cannot be summed), and
`GroupCount` gives the full number.

### Window fields

Every response from `series`, `breakdown`, `histogram`, `gauges`, and `catalog` starts with:

```json
{
  "FromUtc": "2026-12-06T11:15:00.0000000Z",
  "ToUtc": "2026-12-07T11:15:00.0000000Z",
  "BucketSeconds": 900,
  "BucketMinutes": 15,
  "Resolution": "QuarterHour",
  "Partial": false,
  "Instances": [
    { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:00:45.0000000Z", "IsAlive": true, "Version": "7.0.0" }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `FromUtc`, `ToUtc` | datetime | Aligned window bounds |
| `BucketSeconds`, `BucketMinutes` | integer | Bucket width |
| `Resolution` | string | `Minute`, `QuarterHour`, `Hour`, `SixHour` |
| `Partial` | boolean | Some data may be missing (see [Tiers](#tiers-retention-and-resolution)) |
| `Instances` | array | Every instance with rows in the window, by `InstanceId`, at most 100 |
| `Instances[].InstanceId` | string | Instance id |
| `Instances[].LastFlushUtc` | datetime or null | Newest flush by that instance |
| `Instances[].IsAlive` | boolean | Flushed within the last two flush intervals |
| `Instances[].Version` | string | Switchboard version at its last flush |

### `GET /analytics/series`

A time series over the window, optionally split into groups.

| Parameter | Type | Default | Values and bounds |
|---|---|---|---|
| Common parameters | | | See above |
| `metric` | string | `requests` | `requests`, `errors`, `bytesIn`, `bytesOut`, `latency`, `concurrency`, `counter` |
| `latency` | string | `total` | A [latency kind](#latency-kinds); used with `metric=latency` |
| `percentiles` | string list | `p50,p95,p99,p999,avg` | Any of `p50`, `p95`, `p99`, `p999`, `avg`, `max`, comma-separated; used with `metric=latency` |
| `counter` | string | | One [counter](#counters) name; required with `metric=counter`, otherwise `400` |
| `groupBy` | string | `none` | See the table above |
| `top` | integer | `8` | 1 to 50 |

`metric` decides what the groups are ranked by for `top` (request count, error count, bytes in, bytes out,
request count for `latency` and `concurrency`, counter total) and which optional fields are filled. Every point
always carries the count and byte fields.

- `concurrency`: in-flight HTTP requests (a WebSocket tunnel or SSE stream counts while open) and open TCP
  connections. `PeakConcurrent` is counted on start and end per listener and endpoint (or TCP endpoint); a point or
  total spanning several endpoints reports the highest of them, so it is exact when the query is narrowed or grouped
  to one endpoint and a lower bound otherwise. `AverageConcurrent` is request-seconds or connection-seconds divided
  by the bucket length.
- `counter`: `groupBy` and filters are limited to the counter's dimensions (`400` otherwise).

```bash
# Requests per listener over the last hour
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/series?metric=requests&range=hour&groupBy=listener'

# p50 to p99.9 time to first byte for one endpoint over the last week, with the maximum
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/series?metric=latency&latency=ttfb&percentiles=p50,p95,p99,p999,avg,max&range=week&endpoint=orders-api'

# TCP connections by outcome
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/series?metric=requests&protocol=Tcp,TcpProxyV2&groupBy=outcome&range=day'

# Retries per endpoint
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/series?metric=counter&counter=Retries&groupBy=endpoint&range=day'
```

```json
{
  "FromUtc": "2026-12-07T10:16:00.0000000Z",
  "ToUtc": "2026-12-07T11:16:00.0000000Z",
  "BucketSeconds": 60,
  "BucketMinutes": 1,
  "Resolution": "Minute",
  "Partial": false,
  "Instances": [ { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:15:45.0000000Z", "IsAlive": true, "Version": "7.0.0" } ],
  "Metric": "Latency",
  "Latency": "Ttfb",
  "Percentiles": [ "P50", "P95", "P99", "P999", "Avg" ],
  "Counter": null,
  "GroupBy": "Listener",
  "Top": 8,
  "GroupCount": 2,
  "Totals": {
    "Count": 120400,
    "SuccessCount": 119800,
    "ClientErrorCount": 450,
    "ServerErrorCount": 150,
    "ErrorRate": 0.00498,
    "PeakRequestsPerSecond": 41.5,
    "PeakBucketStartUtc": "2026-12-07T10:58:00.0000000Z",
    "BytesIn": 1048576,
    "BytesOut": 838860800,
    "Latency": { "Count": 120400, "P50": 3.1, "P95": 11.8, "P99": 24.0, "P999": 98.0, "Avg": 4.42, "Max": null },
    "PeakConcurrent": null,
    "AverageConcurrent": null,
    "CounterValue": null
  },
  "Series": [
    {
      "Name": "s3",
      "Dimension": "Listener",
      "Value": "s3",
      "Other": false,
      "SetupMeasured": true,
      "Points": [
        {
          "BucketStartUtc": "2026-12-07T11:15:00.0000000Z",
          "Open": true,
          "Count": 2400,
          "SuccessCount": 2390,
          "ClientErrorCount": 10,
          "ServerErrorCount": 0,
          "ErrorRate": 0.00417,
          "RequestsPerSecond": 40.0,
          "BytesIn": 40960,
          "BytesOut": 16384000,
          "BytesInPerSecond": 682.67,
          "BytesOutPerSecond": 273066.67,
          "Latency": { "Count": 2400, "P50": 2.9, "P95": 10.2, "P99": 21.7, "P999": 80.1, "Avg": 4.01, "Max": null },
          "PeakConcurrent": null,
          "AverageConcurrent": null,
          "CounterValue": null,
          "CounterPerSecond": null
        }
      ]
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `Metric` | string | `Requests`, `Errors`, `BytesIn`, `BytesOut`, `Latency`, `Concurrency`, `Counter` |
| `Latency` | string or null | The latency kind's response value with `metric=latency`, otherwise null |
| `Percentiles` | string[] or null | The percentile fields filled, from `P50`, `P95`, `P99`, `P999`, `Avg`, `Max`, with `metric=latency` |
| `Counter` | string or null | The counter name with `metric=counter` |
| `GroupBy`, `Top` | string, integer | As requested |
| `GroupCount` | integer | Distinct groups in the window before `top` folded any into `(other)` |
| `Totals` | object | The whole window, all groups |
| `Totals.PeakRequestsPerSecond`, `PeakBucketStartUtc` | number, datetime or null | The busiest bucket |
| `Totals.Latency` | LatencySummary or null | With `metric=latency` |
| `Totals.PeakConcurrent`, `AverageConcurrent` | integer, number, or null | With `metric=concurrency` |
| `Totals.CounterValue` | integer or null | With `metric=counter` |
| `Series[].Name` | string | Display name: the group value, `(none)`, `(other)`, or `All` with `groupBy=none` |
| `Series[].Dimension` | string or null | Same as `GroupBy`; null with `groupBy=none` |
| `Series[].Value` | string or null | The group's value as text; null with `groupBy=none` and for `(other)` |
| `Series[].Other` | boolean | This is the `(other)` group |
| `Series[].SetupMeasured` | boolean | False when HTTP/3 origin connections were left out of a setup kind (`originDns`, `originConnect`, `originTls`); true otherwise |
| `Points[]` | array | One per bucket, oldest first, every bucket present |
| `Points[].Open` | boolean | The bucket is still filling |
| `Points[].Count`, `SuccessCount`, `ClientErrorCount`, `ServerErrorCount` | integer | Requests or connections ended in the bucket (0 for setup kinds and counters) |
| `Points[].ErrorRate` | number | 0 to 1 |
| `Points[].RequestsPerSecond` | number | `Count` / `BucketSeconds` (the open bucket divides by the seconds elapsed) |
| `Points[].BytesIn`, `BytesOut` | integer | Request body bytes, response body bytes (TCP: client to origin, origin to client) |
| `Points[].BytesInPerSecond`, `BytesOutPerSecond` | number | Per second, like `RequestsPerSecond` |
| `Points[].Latency` | LatencySummary or null | With `metric=latency`; null when the bucket has no samples |
| `Points[].PeakConcurrent`, `AverageConcurrent` | integer, number, or null | With `metric=concurrency` |
| `Points[].CounterValue`, `CounterPerSecond` | integer, number, or null | With `metric=counter` |

### `GET /analytics/breakdown`

Totals per group over the window, one row per value.

| Parameter | Type | Default | Values and bounds |
|---|---|---|---|
| Common parameters | | | See above |
| `groupBy` | string | `endpoint` | See the table above (not `none`) |
| `orderBy` | string | `count` | `count`, `errors`, `errorRate`, `bytes`, `bytesIn`, `bytesOut`, `p50`, `p95`, `p99`, `p999`, `avg`, `max`, `value` |
| `latency` | string | `total` | A [latency kind](#latency-kinds): the kind `Latency` holds and percentile ordering uses |
| `top` | integer | `20` | 1 to 50 |

Rows are sorted by `orderBy`, descending (ascending for `value`, which sorts by the group value, ordinal), and
`top` is applied in that order: rows past it merge into one `(other)` row, always last, so `SharePercent` adds up
to 100. The percentile orderings use the `latency` kind.

```bash
# The slowest endpoints of the day by p99 time to first byte
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/breakdown?groupBy=endpoint&orderBy=p99&latency=ttfb&range=day'

# Origin load distribution within one TCP endpoint
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/breakdown?groupBy=origin&tcpEndpoint=resp&range=hour'
```

```json
{
  "FromUtc": "2026-12-06T11:15:00.0000000Z",
  "ToUtc": "2026-12-07T11:15:00.0000000Z",
  "BucketSeconds": 900,
  "BucketMinutes": 15,
  "Resolution": "QuarterHour",
  "Partial": false,
  "Instances": [ { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:00:45.0000000Z", "IsAlive": true, "Version": "7.0.0" } ],
  "GroupBy": "Endpoint",
  "OrderBy": "P99",
  "Latency": "Ttfb",
  "Top": 20,
  "Applicable": true,
  "Estimated": false,
  "TotalCount": 120400,
  "GroupCount": 7,
  "Rows": [
    {
      "Value": "orders-api",
      "Other": false,
      "Count": 80000,
      "SharePercent": 66.45,
      "SuccessCount": 79600,
      "ClientErrorCount": 300,
      "ServerErrorCount": 100,
      "ErrorRate": 0.005,
      "BytesIn": 1200000,
      "BytesOut": 90000000,
      "RequestBytesAvg": 15.0,
      "RequestBytesP95": 64,
      "ResponseBytesAvg": 1125.0,
      "ResponseBytesP95": 2048,
      "Total": { "Count": 80000, "P50": 4.0, "P95": 15.1, "P99": 30.2, "P999": 101.0, "Avg": 5.6, "Max": 410.0 },
      "Ttfb": { "Count": 80000, "P50": 3.2, "P95": 12.0, "P99": 25.3, "P999": 95.0, "Avg": 4.4, "Max": 400.1 },
      "Origin": { "Count": 79200, "P50": 2.9, "P95": 11.0, "P99": 24.1, "P999": 90.0, "Avg": 4.0, "Max": 399.0 },
      "Latency": { "Count": 80000, "P50": 3.2, "P95": 12.0, "P99": 25.3, "P999": 95.0, "Avg": 4.4, "Max": 400.1 },
      "SetupMeasured": true
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `GroupBy`, `Latency`, `Top` | string, string, integer | As requested |
| `OrderBy` | string | `Count`, `Errors`, `ErrorRate`, `Bytes`, `BytesIn`, `BytesOut`, `P50`, `P95`, `P99`, `P999`, `Avg`, `Max`, `Value` |
| `Applicable` | boolean | False for `clientIp`, `userAgent`, and `credential` while `CaptureClients` is off (no rows then) |
| `Estimated` | boolean | True for `host`, `clientIp`, `userAgent`, `credential` (sketch counts) |
| `TotalCount` | integer | Requests or connections in the window matching the filters |
| `GroupCount` | integer | Distinct groups before `(other)` |
| `Rows[].Value` | string or null | The group value; null for `(other)` |
| `Rows[].Other` | boolean | The `(other)` row |
| `Rows[].Count` | integer | Requests or connections (setups for a setup kind) |
| `Rows[].SharePercent` | number | `Count` / `TotalCount` * 100 |
| `Rows[].SuccessCount`, `ClientErrorCount`, `ServerErrorCount`, `ErrorRate` | integer, number | As in series |
| `Rows[].BytesIn`, `BytesOut` | integer | Byte sums |
| `Rows[].RequestBytesAvg`, `ResponseBytesAvg` | number | Exact average body size |
| `Rows[].RequestBytesP95`, `ResponseBytesP95` | integer | 95th percentile body size (power-of-two bucket upper bound) |
| `Rows[].Total`, `Ttfb`, `Origin` | LatencySummary or null | Request kinds, all six fields |
| `Rows[].Latency` | LatencySummary or null | The kind named by `latency` (equal to one of the three above for a request kind) |
| `Rows[].SetupMeasured` | boolean | As in series |

`groupBy=grpcStatus`, `host`, `clientIp`, `userAgent`, and `credential` fill `Value`, `Other`, `Count`,
`SharePercent`, and the success and error counts; byte fields are 0 and latency fields null. `orderBy` `errors`
and `errorRate` rank by those counts (ties by count); every other `orderBy` but `value` ranks by count. The status
class is the request's, except for `grpcStatus`: `OK` is a success; `CANCELLED`, `INVALID_ARGUMENT`, `NOT_FOUND`,
`ALREADY_EXISTS`, `PERMISSION_DENIED`, `RESOURCE_EXHAUSTED`, `FAILED_PRECONDITION`, `ABORTED`, `OUT_OF_RANGE`, and
`UNAUTHENTICATED` are client errors; the other codes are server errors (the HTTP status `google.rpc.Code` maps each
code to). For the estimated kinds, a value that replaced a less frequent one in the sketch inherits its status
counts as well as its count. Counts stored before the status was kept per value have 0 in every class. At most 64
status codes, 17 gRPC status values, and 32 hosts or client values are kept per bucket and listener; the rest are
counted under `(other)`. A setup kind (`latency=clientTls`, ...) fills `Count`, `SharePercent`, and `Latency`; the rest are
0 or null.

### `GET /analytics/histogram`

The merged distribution for the filters.

| Parameter | Type | Default | Values and bounds |
|---|---|---|---|
| Common parameters | | | See above (no `groupBy`, no `top`) |
| `measure` | string | `total` | A [latency kind](#latency-kinds), `requestBytes`, or `responseBytes` |

At most 120 bins, in ascending order; runs of empty bins are merged into one bin with `Count: 0`, and leading and
trailing empty bins are dropped. When more than 120 remain, adjacent bins are merged in pairs until 120 or fewer
are left.

```bash
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/histogram?measure=total&protocol=Tcp&range=day'
```

```json
{
  "FromUtc": "2026-12-06T11:15:00.0000000Z",
  "ToUtc": "2026-12-07T11:15:00.0000000Z",
  "BucketSeconds": 900,
  "BucketMinutes": 15,
  "Resolution": "QuarterHour",
  "Partial": false,
  "Instances": [ { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:00:45.0000000Z", "IsAlive": true, "Version": "7.0.0" } ],
  "Measure": "Total",
  "Unit": "Ms",
  "Count": 1003,
  "Summary": { "Count": 1003, "P50": 0.264, "P95": 4.224, "P99": 4.352, "P999": 4.352, "Avg": 0.71, "Max": 4.31 },
  "SetupMeasured": true,
  "Bins": [
    { "LowerBound": 0.256, "UpperBound": 0.272, "Count": 900 },
    { "LowerBound": 0.272, "UpperBound": 4.096, "Count": 0 },
    { "LowerBound": 4.096, "UpperBound": 4.352, "Count": 103 }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `Measure` | string | The latency kind's response value, `RequestBytes`, or `ResponseBytes` |
| `Unit` | string | `Ms` for latency, `Bytes` for sizes |
| `Count` | integer | Samples |
| `Summary` | LatencySummary or null | For latency measures; null for sizes and when `Count` is 0 |
| `SetupMeasured` | boolean | As in series |
| `Bins[].LowerBound`, `UpperBound` | number | Inclusive lower and exclusive upper bound, in `Unit` |
| `Bins[].Count` | integer | Samples in the bin |

### `GET /analytics/gauges`

Sampled gauges over time.

| Parameter | Type | Default | Values and bounds |
|---|---|---|---|
| `range`, `fromUtc`, `toUtc`, `bucketMinutes` | | | As the common parameters |
| `metric` | string list | required | 1 to 10 [gauge](#gauges) names, comma-separated, case-insensitive |
| `instance`, `listener`, `protocol`, `endpoint`, `origin` | string list | all | Narrow only the gauges with that dimension; the others ignore them |
| `certificate` | string list | all | Narrows `CertificateDaysToExpiry` |
| `groupBy` | string | `none` | `none`, `instance`, `listener`, `protocol`, `endpoint`, `origin`, `certificate` |
| `top` | integer | `10` | 1 to 50 |

The other common filters (`statusClass`, `source`, `tcpEndpoint`, ...) are `400` here. A `groupBy` that none of
the requested gauges has is `400`; a gauge without it comes back as one series. `Instance` scope gauges grouped by
`none` are summed across instances per sample time (`ProcessCpuPercent` and the 0 or 1 gauges are averaged
instead). Groups are ranked for `top` by their highest `Average`.

```bash
# Open connections per listener over the last hour, with the exact peak
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/gauges?metric=ConnectionsOpen,ConnectionsPeak&groupBy=listener&range=hour'

# Origin health timeline
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/gauges?metric=OriginHealthy,OriginUnhealthy,OriginEjected,OriginDraining&groupBy=origin&range=day'
```

```json
{
  "FromUtc": "2026-12-07T10:16:00.0000000Z",
  "ToUtc": "2026-12-07T11:16:00.0000000Z",
  "BucketSeconds": 60,
  "BucketMinutes": 1,
  "Resolution": "Minute",
  "Partial": false,
  "Instances": [ { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:15:45.0000000Z", "IsAlive": true, "Version": "7.0.0" } ],
  "GroupBy": "Listener",
  "Top": 10,
  "GroupCount": 2,
  "Series": [
    {
      "Gauge": "ConnectionsOpen",
      "Dimension": "Listener",
      "Value": "s3",
      "Scope": "Instance",
      "Kind": "Level",
      "Unit": "Count",
      "Points": [
        { "BucketStartUtc": "2026-12-07T11:14:00.0000000Z", "Open": false, "Last": 42, "Min": 40, "Max": 45, "Average": 42.5, "Sum": 85, "SampleCount": 2 },
        { "BucketStartUtc": "2026-12-07T11:15:00.0000000Z", "Open": true, "Last": null, "Min": null, "Max": null, "Average": null, "Sum": null, "SampleCount": 0 }
      ]
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `GroupBy`, `Top`, `GroupCount` | | As in series (`GroupCount` counts groups across all requested gauges) |
| `Series[].Gauge` | string | Gauge name |
| `Series[].Dimension`, `Value` | string or null | The group; null when ungrouped |
| `Series[].Scope` | string | `Instance` or `Shared` |
| `Series[].Kind` | string | `Level` or `Delta` |
| `Series[].Unit` | string | `Count`, `Bytes`, `Percent`, `Seconds`, `Ms`, `Days`, `Boolean` |
| `Points[].Last`, `Min`, `Max`, `Average`, `Sum` | number or null | Over the readings in the bucket; null when `SampleCount` is 0 |
| `Points[].SampleCount` | integer | Readings in the bucket |

### `GET /analytics/catalog`

Everything a client needs to build filters and labels: whether recording is on, the values seen in the window,
the instances, tiers, storage, the gauge and counter definitions, and the settings. Takes `range`, `fromUtc`,
`toUtc`, and `bucketMinutes` only.

```bash
curl -H "Authorization: Bearer sbadmin" 'http://localhost:9000/_sb/v1.0/analytics/catalog?range=day'
```

```json
{
  "FromUtc": "2026-12-06T11:15:00.0000000Z",
  "ToUtc": "2026-12-07T11:15:00.0000000Z",
  "BucketSeconds": 900,
  "BucketMinutes": 15,
  "Resolution": "QuarterHour",
  "Partial": false,
  "Instances": [ { "InstanceId": "sb-a:9000", "LastFlushUtc": "2026-12-07T11:00:45.0000000Z", "IsAlive": true, "Version": "7.0.0" } ],
  "Enable": true,
  "CaptureClients": true,
  "InstanceId": "sb-a:9000",
  "GrafanaUrl": "http://localhost:3001",
  "Protocols": [ "Http11", "Http2", "Http3", "WebSocket", "Sse", "Grpc", "Tcp", "TcpProxyV2" ],
  "Listeners": [ { "Value": "s3", "Type": "Http", "Count": 90000, "MaxConnections": null }, { "Value": "resp", "Type": "Tcp", "Count": 400, "MaxConnections": 1000 } ],
  "ListenerCount": 2,
  "Endpoints": [ { "Value": "s3-api", "Count": 90000 } ],
  "EndpointCount": 1,
  "TcpEndpoints": [ { "Value": "resp", "Count": 400 } ],
  "TcpEndpointCount": 1,
  "Origins": [ { "Value": "pepperx-1", "Count": 45210 }, { "Value": "pepperx-2", "Count": 45190 } ],
  "OriginCount": 2,
  "Tiers": [
    { "Resolution": "Minute", "BucketMinutes": 1, "BucketSeconds": 60, "RetentionHours": 26, "OldestBucketUtc": "2026-12-06T09:16:00.0000000Z" },
    { "Resolution": "QuarterHour", "BucketMinutes": 15, "BucketSeconds": 900, "RetentionHours": 192, "OldestBucketUtc": "2026-11-29T11:15:00.0000000Z" },
    { "Resolution": "Hour", "BucketMinutes": 60, "BucketSeconds": 3600, "RetentionHours": 840, "OldestBucketUtc": null },
    { "Resolution": "SixHour", "BucketMinutes": 360, "BucketSeconds": 21600, "RetentionHours": 2160, "OldestBucketUtc": null }
  ],
  "StoredBytes": 2097152,
  "SeriesCount": 48,
  "OverflowedSeries": 0,
  "Gauges": [ { "Name": "ConnectionsOpen", "Dimensions": [ "Listener", "Protocol" ], "Scope": "Instance", "Kind": "Level", "Unit": "Count" } ],
  "Counters": [ { "Name": "Retries", "Dimensions": [ "Listener", "Endpoint", "Origin" ] } ],
  "Settings": { "Enable": true, "FlushIntervalSeconds": 15, "SampleIntervalSeconds": 60, "CaptureClients": true }
}
```

| Field | Type | Meaning |
|---|---|---|
| `Enable`, `CaptureClients` | boolean | The current settings |
| `GrafanaUrl` | string or null | `Telemetry.GrafanaUrl` while `Telemetry.Enable` and `Telemetry.Metrics.Enable` are on, or (v7.4.0) `Telemetry.Metrics.Prometheus.Enable` is, else null. The dashboard links each chart to its Grafana panel when set |
| `InstanceId` | string | The answering instance's id |
| `Protocols` | string[] | Every protocol value, always all eight, in this order |
| `Listeners`, `Endpoints`, `TcpEndpoints`, `Origins` | array | Values with records in the window, by `Count` descending, at most 100 each; the configured listeners with no records follow with `Count: 0` while there is room |
| `Listeners[].Type` | string | `Http` or `Tcp` |
| `Listeners[].MaxConnections` | integer or null | The TCP listener's `MaxConnections` (null for 0 and for HTTP listeners) |
| `ListenerCount`, `EndpointCount`, `TcpEndpointCount`, `OriginCount` | integer | Full counts, including values left out of the lists |
| `Tiers[]` | array | Always four, finest first. `RetentionHours` is the tier's retention in hours; `OldestBucketUtc` the oldest stored bucket, null when none |
| `StoredBytes` | integer or null | Approximate bytes of the analytics tables; null when the database cannot report it |
| `SeriesCount` | integer | Distinct series keys in the window |
| `OverflowedSeries` | integer | Series folded into `(other)` because `MaxSeries` was reached, in the window |
| `Gauges[]`, `Counters[]` | array | Every gauge and counter definition (fixed lists) |
| `Settings` | object | The whole `Analytics` block (the example shows five fields) |

### `GET /analytics/storage`

How much database Switchboard uses, how fast it grows, where it will settle at the configured retention, and what
would make it smaller. No parameters. Not windowed: it carries `MeasuredUtc` instead of the window fields. Any
credential may read it, read-only included.

```bash
curl -H "Authorization: Bearer sbadmin" 'http://localhost:9000/_sb/v1.0/analytics/storage'
```

```json
{
  "MeasuredUtc": "2026-12-08T10:15:02.1000000Z",
  "MeasureMs": 184,
  "DatabaseType": "Sqlite",
  "DatabaseBytes": 52428800,
  "UnusedBytes": 1048576,
  "FreeDiskBytes": 120034123776,
  "DiskBytes": 494384795648,
  "Estimated": true,
  "Rows": 412093,
  "GrowthBytesPerDay": 30146560,
  "ProjectedBytes": 181403648,
  "Unbounded": false,
  "ActiveSeries": 48,
  "MaxSeries": 2000,
  "CaptureClients": true,
  "Warnings": [],
  "Tiers": [
    { "Resolution": "Minute", "BucketMinutes": 1, "RetentionHours": 26, "Rows": 74880, "Bytes": 17222400, "RowsPerBucket": 48, "BytesPerBucket": 11040, "ProjectedRows": 74880, "ProjectedBytes": 17222400 }
  ],
  "Groups": [
    {
      "Group": "AnalyticsRollups",
      "Category": "Analytics",
      "Tables": [ "analytics_rollups" ],
      "Rows": 120412,
      "Bytes": 30103000,
      "BytesPerRow": 250,
      "RowsPerDay": 70272,
      "GrowthBytesPerDay": 17568000,
      "RetentionDays": null,
      "MaxRows": null,
      "ProjectedRows": 160128,
      "ProjectedBytes": 40032000,
      "Unbounded": false
    },
    {
      "Group": "RequestHistory",
      "Category": "History",
      "Tables": [ "request_history" ],
      "Rows": 40210,
      "Bytes": 21107200,
      "BytesPerRow": 525,
      "RowsPerDay": 18000,
      "GrowthBytesPerDay": 9450000,
      "RetentionDays": 7,
      "MaxRows": 100000,
      "ProjectedRows": 100000,
      "ProjectedBytes": 52500000,
      "Unbounded": false
    }
  ],
  "Tips": [
    { "Tip": "CaptureClients", "Setting": "Analytics.CaptureClients", "CurrentValue": "true", "SuggestedValue": "false", "SavingsBytes": 21004800, "SavingsPercent": 11.6 },
    { "Tip": "MinuteRetentionHours", "Setting": "Analytics.MinuteRetentionHours", "CurrentValue": "26", "SuggestedValue": "13", "SavingsBytes": 8611200, "SavingsPercent": 4.7 }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `MeasuredUtc` | string | When the figures were measured. The server measures in the background at most every five minutes (less often when a measurement takes long), so this may be a few minutes old |
| `MeasureMs` | integer | How long the measurement took |
| `DatabaseType` | string | `Sqlite` or `Postgres` |
| `DatabaseBytes` | integer | Size of the whole database: SQLite `page_count` times `page_size` (the main file, without the `-wal` file), PostgreSQL `pg_database_size` |
| `UnusedBytes` | integer or null | SQLite: free pages inside the file, reused before the file grows (`VACUUM` returns them to the disk). Null on PostgreSQL |
| `FreeDiskBytes`, `DiskBytes` | integer or null | Free space available to Switchboard, and the size, of the volume holding the SQLite file. Null on PostgreSQL, for an in-memory database, and when the volume cannot be read |
| `Estimated` | boolean | True when the bytes per group are estimated (SQLite, see below); the database size is always measured |
| `Rows` | integer | Rows in every table |
| `GrowthBytesPerDay` | integer | Bytes added per day at the current rate, every group together, before retention deletes anything. A forecast: the dashboard does not show it (see below) |
| `ProjectedBytes` | integer | Steady-state size of the whole database at the configured retention and the current rate: the groups' `ProjectedBytes` summed. A forecast: the dashboard does not show it |
| `Unbounded` | boolean | True when some group grows without a limit (a history `RetentionDays` of 0 without a row cap); that group's projection is then its size after 365 more days |
| `ActiveSeries`, `MaxSeries` | integer | Series this instance holds in memory now, and `Analytics.MaxSeries` |
| `CaptureClients` | boolean | `Analytics.CaptureClients` now |
| `Warnings` | string[] | At most 4 (three can occur): `ProjectedExceedsFreeDisk` (the projected growth is more than the free disk) or `ProjectedNearFreeDisk` (it would take more than 80% of the free disk), `UnboundedGrowth` (see `Unbounded`), and `LowFreeDisk` (measured, not projected: less than 1 GiB free on the volume, or less than 5% of it when its size is known). The dashboard shows `LowFreeDisk` and `UnboundedGrowth` only; the two projected warnings depend on the forecast |
| `Tiers[]` | array | Always four, finest first: the bucketed analytics groups (rollups, setup rollups, counters, dimension counts, samples) together per tier. `RowsPerBucket` and `BytesPerBucket` are what one bucket holds at the current rate; `ProjectedRows` and `ProjectedBytes` are that times the buckets the tier keeps (`RetentionHours * 60 / BucketMinutes`) |
| `Groups[]` | array | At most 10, in the order below. `Bytes` includes indexes |
| `Groups[].Group` | string | `AnalyticsRollups`, `SetupRollups`, `Counters`, `DimensionCounts`, `Samples`, `SlowRequests`, `RequestHistory`, `TcpSessionHistory`, `ManagementHistory`, `Other` (every other table: configuration, users, credentials, ACME, analytics instances) |
| `Groups[].Category` | string | `Analytics`, `History`, or `Other` |
| `Groups[].Tables` | string[] | The tables in the group, at most 64 |
| `Groups[].BytesPerRow` | integer | What one more row takes, indexes included: the sampled row size scaled to the measured bytes, so a nearly empty table's first pages do not inflate it. When the group is empty, the sizing figure of [Storage sizing](#storage-sizing) (request history 1000, TCP sessions 350, management history 400 bytes) |
| `Groups[].RowsPerDay`, `GrowthBytesPerDay` | integer | Rows and bytes added per day at the current rate. History and slow requests: the rows of the last 24 hours (scaled up when the oldest row is younger). Bucketed groups: each tier's rows per bucket times its buckets per day |
| `Groups[].RetentionDays` | integer or null | The history's or the slow requests' `RetentionDays` (0 keeps rows until deleted); null for the bucketed groups (see `Tiers`) and `Other` |
| `Groups[].MaxRows` | integer or null | `RequestHistory.MaxRecords` when it is above 0, else null |
| `Groups[].ProjectedRows`, `ProjectedBytes` | integer | Steady state: bucketed groups per tier as in `Tiers`; history and slow requests `RowsPerDay * RetentionDays`, at most `MaxRows` plus one `RequestHistory.CleanupIntervalSeconds` of rows (the cleanup enforces the cap periodically, first about a minute after startup, so this is the peak the disk holds); `Other` stays at its size |
| `Groups[].Unbounded` | boolean | See `Unbounded` |
| `Tips[]` | array | At most 12, largest saving first; only tips that would save something (see below) |

**How the figures are measured.** Row counts are exact, counted in short queries over time ranges so a large table
never holds the database for long (SQLite runs every statement on one shared connection). Rates come from recent
rows: the rows of the last 24 hours for history and slow requests, and for the bucketed groups the rows per bucket
of the last 15 minute, 4 quarter-hour, 6 hour, and 2 six-hour buckets that hold data, so a projection follows the
series active now. Bytes: PostgreSQL measures each table with `pg_total_relation_size` (indexes and TOAST
included). The SQLite bundled with Switchboard has no `dbstat`, so it measures the whole file (`page_count` and
`freelist_count`) and splits the used pages over the tables by their rows times an average row size taken from up
to 200 recent rows (the column lengths plus each index's columns); the split is an estimate (`Estimated: true`),
the total is not. The figures cover every instance sharing the database.

**Tips.** Each tip names a setting, its current value, a suggested value as written in `sb.json`, and the
estimated saving at steady state, computed from the tables:

| `Tip` | `Setting` | Suggested | Saving |
|---|---|---|---|
| `CaptureClients` | `Analytics.CaptureClients` | `false` | Per tier, the share of dimension count rows that hold client addresses, user agents, and credentials, of the projected dimension counts |
| `MinuteRetentionHours`, `QuarterHourRetentionDays`, `HourRetentionDays`, `SixHourRetentionDays` | `Analytics.<Tip>` | The default when above it, else half (at least 1) | The tier's `BytesPerBucket` times the buckets no longer kept |
| `RequestHistorySampleRate` | `History.SampleRate` (endpoint, listener, or global history policy; see POLICIES.md) | `0.1` with `AlwaysRecordErrors` | The request history projection at a tenth of the rows that are not errors (status 400 to 599 stay) |
| `RequestHistoryRetentionDays`, `TcpSessionHistoryRetentionDays`, `ManagementHistoryRetentionDays` | `RequestHistory.RetentionDays`, `TcpSessionHistory.RetentionDays`, `ManagementHistory.RetentionDays` | The default (7, 7, 30) when unlimited or above it, else half (at least 1) | The projection at the suggested retention |
| `MaxSeries` | `Analytics.MaxSeries` | Half the active series rounded down to a hundred, at least 100; only while more than 200 series are active | The series-proportional groups (rollups, setup rollups, counters, dimension counts) in proportion. New series past the cap fold into `(other)`, so the newest series lose their detail |

| Tip field | Type | Meaning |
|---|---|---|
| `Tip` | string | One of the names above |
| `Setting` | string | The setting to change |
| `CurrentValue` | string or null | The value now, as written in `sb.json` (`"true"`, `"26"`); null for `RequestHistorySampleRate`, which is set per policy |
| `SuggestedValue` | string | The suggested value (`"false"`, `"13"`, `"0.1"`) |
| `SavingsBytes` | integer | Estimated bytes saved at steady state |
| `SavingsPercent` | number | `SavingsBytes` as a percentage of `ProjectedBytes`, one decimal |

**Growth forecast.** `GrowthBytesPerDay`, `ProjectedBytes`, `Unbounded`, the groups' and tiers' `RowsPerDay`,
`ProjectedRows`, and `ProjectedBytes`, and the two projected warnings stay in the response, but they extrapolate
the current rate: minutes after a first start, or on an idle test install, a few requests can read as megabytes a
day. Since v7 the dashboard shows the sizes as they are now, the free disk, and the tips, and leaves the forecast
out (Overview Database tile, Storage panel, Settings notes).

**Editing a setting.** The figures let a client estimate the effect of a new value before it is saved (the
dashboard's Settings page shows only what the setting's data takes now, and notes a history retention of 0 with
no row cap):

- A tier retention: `Tiers[t].BytesPerBucket * (newHours - RetentionHours) * 60 / BucketMinutes` bytes more (fewer
  when negative).
- A history retention: the group's new projection is `GrowthBytesPerDay * newDays`, at most `MaxRows * BytesPerRow`
  when `MaxRows` is set; `0` days grows without a limit unless `MaxRows` is set.
- `CaptureClients` off: the `CaptureClients` tip's `SavingsBytes` (no tip means no client rows are stored).

The projection and the tips are computed on each request from the stored measurement and the live settings, so a
change made with `PUT /settings` shows at once; row counts and sizes refresh with the next measurement.
`DELETE /analytics?confirm=true` starts a new measurement. The gauge `DatabaseBytes` samples `DatabaseBytes` over
time (see [Gauges](#gauges)).

### `DELETE /analytics?confirm=true`

Clears every rollup, counter, gauge sample, dimension count, slow request, and instance record, for every instance (they share the
database). This instance's unflushed recorder is discarded too. Other instances may still write up to one flush
interval of data they recorded before the reset. Without `confirm=true` the server answers `400` and deletes
nothing. A read-only credential gets `403`. TCP sessions and management history are not touched.

```bash
curl -X DELETE -H "Authorization: Bearer sbadmin" 'http://localhost:9000/_sb/v1.0/analytics?confirm=true'
```

```json
{ "DeletedRows": 4821 }
```

### `GET /analytics/live`

The present, read from memory now rather than from rollups. No parameters. Not windowed: it carries `AsOfUtc`
instead of the window fields.

```bash
curl -H "Authorization: Bearer sbadmin" 'http://localhost:9000/_sb/v1.0/analytics/live'
```

```json
{
  "AsOfUtc": "2026-12-07T11:15:12.3450000Z",
  "InstanceId": "sb-a:9000",
  "State": "Ready",
  "RequestsPerSecond": 412.3,
  "ActiveRequests": 37,
  "OpenConnections": 520,
  "WebSocketTunnelsOpen": 3,
  "SseStreamsOpen": 1,
  "Listeners": [
    { "ListenerId": "s3", "Type": "Http", "Bound": true, "RequestsPerSecond": 400.1, "ActiveRequests": 35, "OpenConnections": 108, "PeakConnectionsLastHour": 140, "MaxConnections": null },
    { "ListenerId": "resp", "Type": "Tcp", "Bound": true, "RequestsPerSecond": 12.2, "ActiveRequests": 412, "OpenConnections": 412, "PeakConnectionsLastHour": 450, "MaxConnections": 1000 }
  ],
  "ListenerCount": 2,
  "Connections": [
    { "ListenerId": "s3", "Protocol": "Http11", "Open": 100, "PeakLastHour": 130 },
    { "ListenerId": "s3", "Protocol": "Http2", "Open": 8, "PeakLastHour": 12 },
    { "ListenerId": "resp", "Protocol": "Tcp", "Open": 412, "PeakLastHour": 450 }
  ],
  "ConnectionCount": 3,
  "DrainingOrigins": [
    { "Identifier": "pepperx-2", "DrainStartedUtc": "2026-12-07T11:14:00.0000000Z", "InFlightRequests": 2, "TcpConnections": 30, "AffinityPinsUntilUtc": "2026-12-07T11:14:30.0000000Z", "Idle": false }
  ],
  "DrainingOriginCount": 1,
  "InstanceDrain": { "State": "Ready", "ChangedUtc": "2026-12-07T09:00:00.0000000Z", "InFlightRequests": 37, "TcpConnections": 412 },
  "OtherInstances": [
    { "InstanceId": "sb-b:9000", "IsAlive": true, "LastSampleUtc": "2026-12-07T11:15:00.0000000Z", "State": "Ready", "RequestsPerSecond": 398.0, "OpenConnections": 505 }
  ],
  "OtherInstanceCount": 1
}
```

| Field | Type | Meaning |
|---|---|---|
| `AsOfUtc` | datetime | When the values were read |
| `InstanceId` | string | This instance |
| `State` | string | `Starting`, `Ready`, `Drained`, `ShuttingDown` |
| `RequestsPerSecond` | number | HTTP requests and TCP connections ended per second over the last 10 seconds, all listeners |
| `ActiveRequests` | integer | HTTP requests in flight plus open TCP connections |
| `OpenConnections` | integer | Open client connections, all listeners (HTTP keep-alive, WebSocket tunnels, TCP relays) |
| `WebSocketTunnelsOpen`, `SseStreamsOpen` | integer | Open tunnels and streams; WebSocket connections relayed through an interceptor (`Hooks.WebSocketInterceptor`, v7.1.0) count as tunnels |
| `Listeners[]` | array | Every listener of this instance, by id, at most 100 (`ListenerCount` is the full count) |
| `Listeners[].Bound` | boolean | Accepting connections now |
| `Listeners[].RequestsPerSecond`, `ActiveRequests`, `OpenConnections` | | As above, for the listener |
| `Listeners[].PeakConnectionsLastHour` | integer | Peak of `OpenConnections` over the last 60 minutes, by minute: exact for TCP (counted on accept and close), for HTTP the highest level read by the gauge sampler or this route. Across protocols, the highest protocol's peak |
| `Listeners[].MaxConnections` | integer or null | TCP listener limit; null when unlimited and for HTTP |
| `Connections[]` | array | One per listener and protocol with a connection in the last hour, at most 500 (`ConnectionCount`) |
| `DrainingOrigins[]` | array | Origins draining on this instance, by identifier, at most 100 (`DrainingOriginCount`). Fields as [OriginDrainStatus](REST_API.md#origindrainstatus) |
| `InstanceDrain` | object | This instance's readiness and what it still has in flight |
| `OtherInstances[]` | array | Other instances from their latest gauge samples, at most 100 (`OtherInstanceCount`); no call is made to them |
| `OtherInstances[].State` | string or null | From the newest `InstanceShuttingDown`, `InstanceDrained`, and `InstanceReady` samples of the last 3 minutes (in that order; `Starting` when none is set); null when unknown or not alive |
| `OtherInstances[].OpenConnections` | integer or null | Sum of the newest `ConnectionsOpen` samples of the last 3 minutes; null when unknown or not alive |

### Slow requests

```
GET  /_sb/v1.0/analytics/slow-requests
POST /_sb/v1.0/analytics/slow-requests/enumerate
```

HTTP requests whose total time reached `Analytics.SlowRequestThresholdMs`, and TCP connections whose **time to
origin connected** (first byte) reached it (a TCP session's duration is not latency; long sessions are normal),
at most `SlowRequestMaxPerMinute` per instance per minute, kept for `SlowRequestRetentionDays`. They are kept apart
from request history, so they include requests history sampled out. Each instance holds at most 10,000 between
flushes (the oldest are overwritten) and writes them to `analytics_slow_requests` with its analytics flush.
`ClientIp` is null while `Analytics.CaptureClients` is off.

**Parameters:** the [enumeration parameters](REST_API.md#enumeration) plus these filters (JSON body names in the
second column):

| Query string | JSON body | Type | Description |
|---|---|---|---|
| `instance` | `InstanceId` | string | Exact instance id |
| `listener` | `ListenerId` | string | Exact listener id, case-insensitive |
| `protocol` | `Protocol` | string | Comma-separated protocol values |
| `endpoint` | `EndpointIdentifier` | string | Exact endpoint identifier |
| `tcpEndpoint` | `TcpEndpointIdentifier` | string | Exact TCP endpoint identifier |
| `origin` | `OriginIdentifier` | string | Exact origin identifier |
| `statusClass` | `StatusClass` | string | Comma-separated status classes |
| `source` | `Source` | string | Comma-separated response sources |
| `excludeStatus` | `ExcludeStatus` | string | Comma-separated status codes 400 to 599 |

`createdAfterUtc` and `createdBeforeUtc` bound `CreatedUtc`; the Created orderings sort by `CreatedUtc` (default
`CreatedDescending`, newest first); the Name orderings sort by `TotalMs` (`NameDescending` is slowest first).
`search` matches `Path` and `EndpointIdentifier`. Ties break on `Id`.

**Response:** [EnumerationResult](REST_API.md#response) of `SlowRequest`.

```json
{
  "Success": true,
  "MaxResults": 100,
  "Skip": 0,
  "ContinuationToken": null,
  "EndOfResults": true,
  "TotalRecords": 1,
  "RecordsRemaining": 0,
  "TotalMs": 0.84,
  "Objects": [
    {
      "Id": "3f0b6a52-6a51-4f3c-9b1b-7d2c4e0a9a11",
      "InstanceId": "sb-a:9000",
      "CreatedUtc": "2026-12-07T10:15:02.1230000Z",
      "ListenerId": "s3",
      "Protocol": "Http2",
      "ClientHttpVersion": "Http2",
      "EndpointIdentifier": "s3-api",
      "TcpEndpointIdentifier": null,
      "OriginIdentifier": "pepperx-1",
      "OriginProtocol": "Http11",
      "HttpMethod": "GET",
      "Path": "/media/videos/a.mp4",
      "StatusCode": 200,
      "StatusClass": "Success",
      "Source": "Origin",
      "GrpcStatus": null,
      "CloseReason": null,
      "Outcome": null,
      "TtfbMs": 3.2,
      "OriginMs": 2.9,
      "TotalMs": 1412.7,
      "BytesIn": 0,
      "BytesOut": 157286400,
      "ClientIp": "192.0.2.10",
      "RequestId": "aa0e8400-e29b-41d4-a716-446655440005",
      "ConnectionGUID": null
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `Id` | string (GUID) | Primary key |
| `InstanceId` | string | Instance that served it |
| `CreatedUtc` | datetime | Start (request headers parsed, or connection accepted) |
| `ListenerId`, `Protocol`, `ClientHttpVersion` | string | As in [What is recorded](#what-is-recorded); `ClientHttpVersion` null for TCP |
| `EndpointIdentifier`, `TcpEndpointIdentifier`, `OriginIdentifier`, `OriginProtocol` | string or null | Null when not applicable or not reached |
| `HttpMethod`, `Path` | string or null | HTTP only; `Path` without the query string |
| `StatusCode`, `Source`, `GrpcStatus` | integer, string, string, or null | HTTP only (`GrpcStatus` for gRPC) |
| `StatusClass` | string | Always set |
| `CloseReason`, `Outcome` | string or null | TCP only |
| `TtfbMs`, `OriginMs`, `TotalMs` | number or null | Timings; `OriginMs` null when no origin was reached; `TotalMs` for TCP is the session duration |
| `BytesIn`, `BytesOut` | integer | As in series |
| `ClientIp` | string or null | Null while `CaptureClients` is off |
| `RequestId` | string (GUID) or null | The request's id (`x-sb-request-id`), which opens its request history row when one was stored |
| `ConnectionGUID` | string (GUID) or null | TCP: the connection's id, which opens its [TCP session](#tcp-sessions) when one was stored |

### Management history

Calls to the management API, one row each, written after the response is sent (excluding
`ManagementHistory.ExcludePaths` and CORS preflight `OPTIONS` requests). Administrators only.

#### List

```
GET  /_sb/v1.0/management-history
POST /_sb/v1.0/management-history/enumerate
```

**Parameters:** the [enumeration parameters](REST_API.md#enumeration) plus:

| Query string | JSON body | Type | Description |
|---|---|---|---|
| `user` | `Principal` | string | Exact user name or credential name (case-insensitive), or `AdminToken` |
| `route` | `RouteTemplate` | string | Exact route template (`/_sb/v1.0/origins/{guid}`) |
| `method` | `HttpMethod` | string | HTTP method, case-insensitive |
| `status` | `StatusFilter` | string | The request history status syntax (`200`, `403-429`, `4xx`, `!404`) |
| `success` | `Success` | boolean | `false` for failed calls |

`createdAfterUtc` and `createdBeforeUtc` bound `TimestampUtc`; the Created orderings sort by `TimestampUtc`; the
Name orderings sort by `RequestPath`. `search` matches `RequestPath`.

**Response:** [EnumerationResult](REST_API.md#response) of `ManagementHistoryRecord`.

```json
{
  "Id": 5121,
  "GUID": "7d4b1c2e-0f1a-4c3b-8e2d-1a2b3c4d5e6f",
  "TimestampUtc": "2026-12-07T10:30:45.1230000Z",
  "InstanceId": "sb-a:9000",
  "HttpMethod": "PUT",
  "RouteTemplate": "/_sb/v1.0/origins/{guid}",
  "RequestPath": "/_sb/v1.0/origins/backend-api-1",
  "StatusCode": 200,
  "Success": true,
  "DurationMs": 12.4,
  "Principal": "admin",
  "AuthMethod": "Session",
  "ClientIp": "192.0.2.100",
  "RequestBodySize": 512
}
```

| Field | Type | Meaning |
|---|---|---|
| `Id` | integer (int64) | Primary key |
| `GUID` | string (GUID) | Stable id; `{id}` accepts either |
| `TimestampUtc` | datetime | When the request arrived |
| `InstanceId` | string | Instance that served it |
| `HttpMethod`, `RouteTemplate`, `RequestPath` | string | `RouteTemplate` is the registered route with its parameters; `(unmatched)` for a 404 path. `RequestPath` without the query string |
| `StatusCode`, `Success` | integer, boolean | `Success` is a status below 400 |
| `DurationMs` | number | Request received to response sent |
| `Principal` | string or null | The user name of a session, the credential name of a credential (its GUID when the name is blank), `AdminToken` for the static token, null when unauthenticated |
| `AuthMethod` | string | `Session`, `Credential`, `AdminToken`, `None` |
| `ClientIp` | string | Client address |
| `RequestBodySize` | integer (int64) | Request body bytes |
| `RequestBody` | string or null | Only with `CaptureWriteRequestBodies`, secrets masked |

#### Get by ID

```
GET /_sb/v1.0/management-history/{id}
```

`{id}` is the `GUID` or the numeric `Id`. Returns the `ManagementHistoryRecord`; `404` when none matches, `400` when `{id}` is neither.

#### Statistics

```
GET /_sb/v1.0/management-history/stats
```

camelCase, all time, like `/history/stats`:

```json
{ "totalRequests": 5121, "failedRequests": 12, "successRate": 99.77 }
```

`successRate` is a percentage (0 to 100), rounded to two decimals, 0 when there are no rows.

#### Activity time series

```
GET /_sb/v1.0/management-history/timeseries?start={iso8601}&end={iso8601}&intervalMinutes=60
```

Parameters and rules are those of [`/history/timeseries`](REST_API.md#activity-time-series): `end` defaults to
now, `start` to 24 hours before `end`, `intervalMinutes` to 60 (minimum 1), more than 1000 buckets is `400`, empty
buckets are zero-filled. camelCase, with `distinctPrincipals` added to the wrapper (distinct non-null `Principal`
values in the window):

```json
{
  "startUtc": "2026-12-06T11:00:00.0000000Z",
  "endUtc": "2026-12-07T11:00:00.0000000Z",
  "intervalMinutes": 60,
  "distinctPrincipals": 3,
  "buckets": [
    { "bucketStartUtc": "2026-12-06T11:00:00.0000000Z", "total": 14, "success": 13, "failure": 1, "avgDurationMs": 9.8 }
  ]
}
```

#### Usage breakdown

```
GET /_sb/v1.0/management-history/breakdown?groupBy=routeGroup&top=10&start={iso8601}&end={iso8601}
```

Management API calls in a window, grouped, with the succeeded and failed split. Administrator.

| Parameter | Default | Rules |
|---|---|---|
| `groupBy` | `routeGroup` | `routeGroup` (the first segment of the route template after the base path, such as `origins`), `route` (the route template), or `principal` (the user or credential name). Anything else is `400` |
| `top` | 10 | 1 to 50, otherwise `400`. Groups past `top` fold into one `(other)` row |
| `start`, `end` | 24 hours before `end`, now | ISO 8601; a bad value or `start` not before `end` is `400` |

Calls with no principal group under `(none)`; calls that matched no route have the route group and route
`(unmatched)`. Rows are ordered by calls, most first. camelCase:

```json
{
  "startUtc": "2026-12-06T11:00:00.0000000Z",
  "endUtc": "2026-12-07T11:00:00.0000000Z",
  "groupBy": "principal",
  "totalRequests": 22,
  "failedRequests": 4,
  "distinctPrincipals": 3,
  "rows": [
    { "key": "deploy-bot", "total": 9, "success": 9, "failure": 0, "avgDurationMs": 2.4, "lastUtc": "2026-12-07T10:58:12.0000000Z" },
    { "key": "(none)", "total": 3, "success": 1, "failure": 2, "avgDurationMs": 0.9, "lastUtc": "2026-12-07T10:59:40.0000000Z" }
  ]
}
```

#### Cleanup

```
POST /_sb/v1.0/management-history/cleanup     (query: days)
```

Deletes rows whose `TimestampUtc` is older than `days` (integer). `days` missing, 0, negative, or not a number
deletes nothing, as for `/history/cleanup`. Administrator. camelCase:

```json
{ "deletedRecords": 42 }
```

### TCP sessions

One row per closed TCP connection that the TCP history policy keeps, plus a live table of open connections.

#### List

```
GET  /_sb/v1.0/tcp-sessions
POST /_sb/v1.0/tcp-sessions/enumerate
```

**Parameters:** the [enumeration parameters](REST_API.md#enumeration) plus:

| Query string | JSON body | Type | Description |
|---|---|---|---|
| `listener` | `ListenerId` | string | Exact TCP listener id, case-insensitive |
| `tcpEndpoint` | `TcpEndpointIdentifier` | string | Exact TCP endpoint identifier |
| `origin` | `OriginIdentifier` | string | Exact origin identifier |
| `clientIp` | `ClientIp` | string | Exact client address |
| `closeReason` | `CloseReason` | string | Comma-separated close reasons |
| `outcome` | `Outcome` | string | Comma-separated outcomes |
| `minDurationMs` | `MinDurationMs` | number | `DurationMs` at least this (0 or more) |
| `minBytes` | `MinBytes` | integer (int64) | `BytesFromClient + BytesToClient` at least this (0 or more) |

`createdAfterUtc` and `createdBeforeUtc` bound `ClosedUtc`; the Created orderings sort by `ClosedUtc` (default
newest first); the Name orderings sort by `ClientAddress`. `search` matches `ClientAddress` and `SniHostname`. An
unknown close reason or outcome, or a negative minimum, is `400` naming the parameter.

**Response:** [EnumerationResult](REST_API.md#response) of `TcpSessionRecord`.

```json
{
  "Id": 1042,
  "ConnectionGUID": "c0a8f1e2-1b2c-4d3e-9f40-5a6b7c8d9e0f",
  "InstanceId": "sb-a:9000",
  "ListenerId": "resp",
  "TcpEndpointIdentifier": "resp",
  "OriginIdentifier": "redis-1",
  "ClientAddress": "192.0.2.10",
  "ClientPort": 51234,
  "PeerAddress": null,
  "ProxyProtocolReceived": false,
  "OriginAddress": "10.0.0.5",
  "OriginPort": 6379,
  "ConnectedUtc": "2026-12-07T10:00:00.0000000Z",
  "OriginConnectedUtc": "2026-12-07T10:00:00.0018000Z",
  "ClosedUtc": "2026-12-07T10:20:34.5000000Z",
  "ConnectLatencyMs": 1.8,
  "DnsMs": null,
  "TcpConnectMs": 1.6,
  "ProxyHeaderMs": null,
  "ConnectAttempts": 1,
  "DurationMs": 1234500.0,
  "BytesFromClient": 1048576,
  "BytesToClient": 8388608,
  "CloseReason": "ClientFin",
  "Outcome": "Clean",
  "ProxyProtocol": false,
  "SniHostname": null
}
```

| Field | Type | Meaning |
|---|---|---|
| `Id` | integer (int64) | Primary key |
| `ConnectionGUID` | string (GUID) | Correlation id, also on the connection's open and close log lines; `{id}` accepts either |
| `InstanceId` | string | Instance that relayed it |
| `ListenerId` | string | TCP listener |
| `TcpEndpointIdentifier` | string or null | Null for `NoEndpoint` |
| `OriginIdentifier` | string or null | The origin that served it (a DNS instance's name, `redis@10.0.0.5`); null when none was reached |
| `ClientAddress`, `ClientPort` | string, integer | Client end point. On a listener with `AcceptProxyProtocol`, the client the load balancer's PROXY v2 header named (for a `LOCAL` header, the balancer) |
| `PeerAddress` | string or null | The load balancer's address, when the listener read a PROXY v2 header from it; null otherwise |
| `ProxyProtocolReceived` | boolean | A valid inbound PROXY v2 header was read from a trusted peer and removed before relaying |
| `OriginAddress`, `OriginPort` | string or null, integer or null | Selected upstream end point; null when none was reached |
| `ConnectedUtc` | datetime | Accepted |
| `OriginConnectedUtc` | datetime or null | Origin connected and PROXY v2 header sent |
| `ClosedUtc` | datetime | Both directions closed |
| `ConnectLatencyMs` | number or null | `OriginConnectedUtc - ConnectedUtc` at full timer resolution |
| `DnsMs` | number or null | Time resolving the connected origin's host name; null when the origin is an IP address or none was reached |
| `TcpConnectMs` | number or null | TCP handshake with the connected origin; null when none was reached |
| `ProxyHeaderMs` | number or null | Time sending the PROXY v2 header; null when none was sent |
| `ConnectAttempts` | integer | Origins dialed, the one that answered included (more than 1 means it failed over); 0 when none was tried |
| `DurationMs` | number | `ClosedUtc - ConnectedUtc` |
| `BytesFromClient`, `BytesToClient` | integer (int64) | Bytes relayed each way (neither the inbound nor the outbound PROXY header included) |
| `CloseReason`, `Outcome` | string | See [TCP close reasons](#tcp-close-reasons-and-outcomes) |
| `ProxyProtocol` | boolean | A PROXY v2 header was sent to the origin |
| `SniHostname` | string or null | TLS server name when `CaptureSni` is on and one was read |

#### Get by ID

```
GET /_sb/v1.0/tcp-sessions/{id}
```

`{id}` is the `ConnectionGUID` or the numeric `Id`. Returns the `TcpSessionRecord`; `404` when none matches (an
open connection is not there yet; see `/tcp-sessions/active`), `400` when `{id}` is neither.

#### Cleanup

```
POST /_sb/v1.0/tcp-sessions/cleanup     (query: days)
```

Deletes rows whose `ClosedUtc` is older than `days` (integer). `days` missing, 0, negative, or not a number deletes
nothing, as for `/history/cleanup`. Write access. camelCase:

```json
{ "deletedRecords": 150 }
```

#### Statistics

```
GET /_sb/v1.0/tcp-sessions/stats
```

camelCase, all stored rows, plus this instance's open connections:

```json
{ "totalSessions": 10000, "failedSessions": 50, "successRate": 99.5, "activeSessions": 412 }
```

A session is failed when its outcome is `DialFailure`, `ResetOrTimeout`, or `Rejected`. `successRate` is a
percentage (0 to 100), two decimals, 0 when there are no rows. The counts reflect history sampling.

#### Activity time series

```
GET /_sb/v1.0/tcp-sessions/timeseries?start={iso8601}&end={iso8601}&intervalMinutes=60
```

Parameters and rules are those of [`/history/timeseries`](REST_API.md#activity-time-series) (`end` defaults to
now, `start` to 24 hours before, `intervalMinutes` to 60, minimum 1, at most 1000 buckets, zero-filled). The bucket
shape is the request history one extended. camelCase:

```json
{
  "startUtc": "2026-12-06T11:00:00.0000000Z",
  "endUtc": "2026-12-07T11:00:00.0000000Z",
  "intervalMinutes": 60,
  "buckets": [
    {
      "bucketStartUtc": "2026-12-06T11:00:00.0000000Z",
      "total": 120,
      "success": 115,
      "failure": 5,
      "avgDurationMs": 6100.5,
      "peakActiveConnections": 44,
      "avgActiveConnections": 31.2,
      "bytesIn": 104857600,
      "bytesOut": 524288000,
      "avgConnectLatencyMs": 1.9,
      "clean": 112,
      "dialFailure": 2,
      "resetOrTimeout": 3,
      "rejected": 0,
      "drained": 3
    }
  ]
}
```

| Field | Type | Meaning |
|---|---|---|
| `total`, `success`, `failure` | integer | Sessions that closed in the bucket; failure as in stats, success the rest |
| `avgDurationMs` | number | Mean `DurationMs` of those sessions; 0 when empty |
| `peakActiveConnections` | integer | Most stored sessions open at one instant within the bucket (by `ConnectedUtc` and `ClosedUtc`) |
| `avgActiveConnections` | number | Session-seconds overlapping the bucket divided by its length |
| `bytesIn`, `bytesOut` | integer | `BytesFromClient` and `BytesToClient` of sessions that closed in the bucket |
| `avgConnectLatencyMs` | number | Mean `ConnectLatencyMs` of those that reached an origin; 0 when none |
| `clean`, `dialFailure`, `resetOrTimeout`, `rejected`, `drained` | integer | Sessions per outcome; they add up to `total` |

Every value is computed from stored rows, so it reflects sampling. For exact counts use the
[TCP charts](#get-analyticsseries), which read the rollups.

#### Live sessions

```
GET  /_sb/v1.0/tcp-sessions/active
POST /_sb/v1.0/tcp-sessions/active/enumerate
```

The connections open on this instance now, read from memory. Takes the [enumeration
parameters](REST_API.md#enumeration) and the filters `listener`, `tcpEndpoint`, `origin`, and `clientIp` (body
`ListenerId`, `TcpEndpointIdentifier`, `OriginIdentifier`, `ClientIp`). `createdAfterUtc` and `createdBeforeUtc`
bound `ConnectedUtc`; the Created orderings sort by `ConnectedUtc` (default newest first); the Name orderings sort
by `ClientAddress`; `search` matches `ClientAddress` and `SniHostname`. A continuation token names a connection;
one that has closed since is `400`, so start again (or page by `skip`).

**Response:** [EnumerationResult](REST_API.md#response) of `TcpActiveSession`.

```json
{
  "ConnectionGUID": "c0a8f1e2-1b2c-4d3e-9f40-5a6b7c8d9e0f",
  "InstanceId": "sb-a:9000",
  "ListenerId": "resp",
  "TcpEndpointIdentifier": "resp",
  "OriginIdentifier": "redis-1",
  "ClientAddress": "192.0.2.10",
  "ClientPort": 51234,
  "PeerAddress": null,
  "ProxyProtocolReceived": false,
  "OriginAddress": "10.0.0.5",
  "OriginPort": 6379,
  "ConnectedUtc": "2026-12-07T10:00:00.0000000Z",
  "OriginConnectedUtc": "2026-12-07T10:00:00.0018000Z",
  "AgeMs": 75012.3,
  "BytesFromClient": 1048576,
  "BytesToClient": 8388608,
  "ProxyProtocol": false,
  "SniHostname": null,
  "Draining": false
}
```

Fields as `TcpSessionRecord`, without `Id`, `ClosedUtc`, `ConnectLatencyMs`, `DurationMs`, `CloseReason`, and
`Outcome`, plus `AgeMs` (now minus `ConnectedUtc`) and `Draining` (the connection is in a drain and will be closed
at its deadline). `OriginIdentifier` and the origin fields are null while connecting.

### Errors

Errors use the standard body (`Error`, `Message`, `StatusCode`, `Description`). A `400 BadRequest` has a
`Description` naming the parameter, in the form `Invalid 'groupBy': 'foo' is not one of none, instance, listener,
...`. The cases:

- `range` together with `fromUtc` or `toUtc`; only one of `fromUtc` and `toUtc`; `fromUtc` not before `toUtc`; a
  `toUtc` more than one bucket past now; a malformed date.
- A window and bucket that would return more than 1000 points; `bucketMinutes` other than 1, 15, 60, or 360, or
  finer than the window's start allows by retention.
- An unknown value of `range`, `metric`, `latency`, `measure`, `percentiles`, `counter`, `groupBy`, `orderBy`,
  `protocol`, `clientHttpVersion`, `originProtocol`, `statusClass`, `source`, `closeReason`, `outcome`, or a gauge
  name.
- `metric=counter` without `counter`, or `counter` with another metric.
- `top` outside 1 to 50 or not an integer; an `excludeStatus` code outside 400 to 599 or not an integer.
- A `groupBy` the route does not take (see the table), `tlsVersion` or `cipherSuite` without `latency=clientTls`,
  and on the gauges route a filter other than `instance`, `listener`, `protocol`, `endpoint`, `origin`, and
  `certificate`, more than 10 gauges, or a `groupBy` none of them has.
- With a setup kind or a counter, a filter or `groupBy` on a dimension it does not carry.
- `origin` naming a DNS instance (`name@address`).
- `DELETE /analytics` without `confirm=true`.
- On the enumeration routes, the [enumeration errors](REST_API.md#errors) plus an unknown close reason, outcome,
  protocol, status class, or source, a negative `minDurationMs` or `minBytes`, and an invalid `status`.

`401` without a credential, `403` for a read-only credential on `DELETE /analytics` and `POST /tcp-sessions/cleanup`
and for anyone but an administrator on `/management-history`, `404` for an unknown `{id}`, `400` for one that is neither a GUID nor a number.

---

## Analytics, Grafana, and OpenTelemetry

They do different jobs and are meant to be used together.

- **OpenTelemetry, Prometheus, and Grafana** are fleet tooling: cumulative instruments scraped every few seconds,
  retention under Prometheus's control, alerting, and correlation with traces and logs. The provisioned Grafana
  dashboards are organized by protocol (HTTP, TCP, shared). Prometheus reads the instruments through the
  OpenTelemetry Collector or (v7.4.0) straight from Switchboard's `/metrics` on the management listener
  (`Telemetry.Metrics.Prometheus`, [REST_API.md](REST_API.md#prometheus-metrics)), under the same names.
- **Analytics** is built in. It works with no telemetry stack, splits latency into first byte, origin, overhead,
  and connection setup, has per-endpoint and per-origin breakdowns, TCP session history, and slow requests, and
  sits next to request history. No Grafana dashboard reads analytics data, and no existing instrument gains a label.

**They agree on counts.** Analytics counts the same requests as `switchboard_requests_total` and the same TCP
connections as `switchboard_tcp_connections_total` (its sum over every `outcome`, one per connection), with the
same error split, except for paths in
`Analytics.ExcludePaths` and CORS preflights Switchboard answers.

**They differ on durations, by definition.** The OpenTelemetry request duration ends when the response is handed
off; analytics total time ends with the last body byte sent, and analytics splits out first byte and origin time.
So an analytics p99 total is never shorter than the matching telemetry p99, and the gap points at slow clients or
large bodies.

**The dashboard links the two.** With `Telemetry.GrafanaUrl` set (and telemetry and metrics export on, or the
native Prometheus endpoint), every
Analytics chart that has a matching panel in the provisioned dashboards gets an **Open in Grafana** link: the
panel (`viewPanel`), the same window (a preset range as `now-1h` to `now-30d`, a custom window as epoch
milliseconds), and the listener, endpoint, TCP endpoint, and origin filters as the dashboard variables. The
instance filter is not passed on: Grafana's `instance` variable is the OpenTelemetry service instance id, not the
analytics instance id. Without a Grafana URL the links are hidden.

Analytics adds instruments about itself and no per-request instrument:

| Instrument | Kind | Labels | Meaning |
|---|---|---|---|
| `switchboard_analytics_series` | gauge | | Active series in the recorder |
| `switchboard_analytics_overflow_total` | counter | | Series, setup keys, and counter keys folded into `(other)` because `MaxSeries` was reached, since start |
| `switchboard_analytics_recorder_bytes` | gauge | | Estimated memory held by the recorder's series |
| `switchboard_analytics_stored_bytes` | gauge | | Bytes of the analytics tables, measured after the first flush and after each janitor run. Absent on SQLite without `dbstat` (see [Storage sizing](#storage-sizing)) |
| `switchboard_analytics_flushes_total` | counter | `outcome` (`success`, `failure`) | Flushes of the open buckets |
| `switchboard_analytics_flush_duration_seconds` | histogram | `outcome` | How long each flush took |
| `switchboard_analytics_sampler_runs_total` | counter | `outcome` | Gauge sampler runs; a failure is a failed write of the samples |
| `switchboard_analytics_slow_requests_dropped_total` | counter | | Slow requests not kept: over `SlowRequestMaxPerMinute` in their minute, or overwritten before a flush wrote them |

The Grafana dashboard **36 Instances and analytics recorder** (`sb-instances`) charts them per instance.

---

## Request history, TCP session history, and management history

| | Request history | TCP session history | Management history | Analytics |
|---|---|---|---|---|
| Answers | What exactly that request sent and received | What happened to that connection | Who changed what through the management API | How much, how fast, how often |
| Rows | One per HTTP request the history policy keeps | One per TCP connection the TCP history policy keeps | One per management call not excluded | Per-minute rollups; slow requests |
| Sampling | Endpoint, listener, global `History` policy | TCP endpoint, listener `History` policy | None | Never sampled |
| Routes | `/history` | `/tcp-sessions` | `/management-history` | `/analytics` |
| Retention | `RequestHistory.RetentionDays` | `TcpSessionHistory.RetentionDays` | `ManagementHistory.RetentionDays` | Per tier |
| Redaction | Built-in credential headers, plus `RequestHistory.Redaction` and `History.Redaction` rules (v7.4.0) | None (addresses and SNI; see [Privacy](#privacy)) | Built-in secret masking | `ClientIp` and `Path` rules (v7.4.0) |

In the dashboard, Request History is the first tab of Analytics, with TCP Sessions and Management API tabs beside
it. The old `/dashboard/history` page address redirects to `/dashboard/analytics/requests` with its query
string. Every analytics chart clicks through to the matching history tab with the window and dimension as filters.

How much each history keeps is on the Instances view (History capture): rows written, sampled out, dropped, and not
recorded per listener, HTTP endpoint, or TCP endpoint, and the writer queue. The Management API tab shows usage by
route group or by caller (`/management-history/breakdown`) with sign-ins; a bar filters the table.

---

## Overhead

Recording is built to cost close to nothing:

- A request resolves its series handle once; recording then updates striped counters with interlocked adds.
  Steady-state recording allocates nothing.
- With `Analytics.Enable` off, recording is one volatile read and a return.
- A flush writes one transaction per instance. Raise `FlushIntervalSeconds` to write less often.
- The budget, measured by `benchmarks/run-analytics-overhead.sh` in the B1 round (not enforced automatically):
  with analytics on, HTTP throughput at 64 workers drops by at most 3% and p99 rises by at most 5% against
  analytics off; TCP relay throughput drops by at most 2%.

SNI capture adds no wait: the parser reads a copy of bytes the relay is already forwarding, at most 16389 bytes
per connection. The benchmark harness has an analytics on and off arm (`--analytics true|false`), and
`benchmarks/run-analytics-overhead.sh` runs both arms for HTTP and TCP and compares them; see
[BENCHMARKING.md](BENCHMARKING.md#analytics-overhead-budget). Measured numbers are recorded there once B1 has run
with analytics.

---

## Troubleshooting

**The charts are empty.** Check the catalog: `Enable` must be `true`. Check that the traffic is not excluded by
`ExcludePaths`, and that the window is not older than the tier's retention (`Partial: true`, or
`OldestBucketUtc` in the catalog later than the window).

**The last bucket looks low.** It is still filling (`Open: true`).

**`Partial: true` with several instances.** An instance has not flushed for more than two flush intervals. The
`Instances` list shows which (`LastFlushUtc`, `IsAlive`).

**Series named `(other)`.** Groups past `top` merge into `(other)` by design. If `OverflowedSeries` in the catalog
is above zero, `MaxSeries` was reached and new series went to `(other)`; raise it.

**Client breakdowns say `Applicable: false`.** `Analytics.CaptureClients` is off.

**The database grows faster than expected.** Compare the series count (`switchboard_analytics_series`) with
[Storage sizing](#storage-sizing). Turn `CaptureClients` off, add noisy paths to `ExcludePaths`, or lower the
minute and quarter-hour retention.

**`SetupMeasured: false`.** Some origins use HTTP/3, whose DNS, connect, and TLS phases cannot be measured. The
pool wait is still measured.

**`clientTls` and `clientFirstRequest` are empty.** They are not recorded yet; see
[Connection setup](#connection-setup).

**The TCP Sessions tab and the TCP charts disagree.** The tab reads session rows, which follow the TCP history
policy's sampling; the charts read the rollups, which count every connection.

**Numbers differ from Grafana.** Counts should match; durations differ by definition. See
[Analytics, Grafana, and OpenTelemetry](#analytics-grafana-and-opentelemetry).

---

## Appendix: contract notes for implementers

This appendix is for the people building the server and the dashboard against this contract in parallel. It is
not user documentation.

### Enum values

Serialized as strings, exactly as written.

| C# enum | Values |
|---|---|
| `AnalyticsProtocolEnum` | `Http11`, `Http2`, `Http3`, `WebSocket`, `Sse`, `Grpc`, `Tcp`, `TcpProxyV2` |
| `ClientHttpVersionEnum` | `Http11`, `Http2`, `Http3` (also used for origin protocol) |
| `StatusClassEnum` | `Success`, `ClientError`, `ServerError` |
| `ResponseSourceEnum` | `Origin`, `Cache`, `NoRoute`, `IpFilter`, `Maintenance`, `Blocked`, `Cors`, `AuthFailed`, `RateLimited`, `TooLarge`, `Timeout`, `NoOrigin`, `Hook`, `Static` (v7.4.0), `Intercepted` (v7.4.0) |
| `TcpCloseReasonEnum` | `ClientFin`, `OriginFin`, `ClientRst`, `OriginRst`, `IdleTimeout`, `LifetimeExceeded`, `ConnectRefused`, `ConnectTimeout`, `DnsError`, `NoHealthyOrigin`, `RejectedLimit`, `RejectedFilter`, `NoEndpoint`, `Drained`, `ShutDown`, `ProxyProtocolRejected`, `HandlerClosed`, `HandlerError` |
| `TcpOutcomeEnum` | `Clean`, `DialFailure`, `ResetOrTimeout`, `Rejected`, `Drained` |
| `LatencyKindEnum` | `Total`, `Ttfb`, `Origin`, `Overhead`, `ClientTls`, `ClientFirstRequest`, `OriginPoolWait`, `OriginDns`, `OriginConnect`, `OriginTls`, `TcpOriginConnect` |
| `HistogramMeasureEnum` | the `LatencyKindEnum` values plus `RequestBytes`, `ResponseBytes` |
| `AnalyticsMetricEnum` | `Requests`, `Errors`, `BytesIn`, `BytesOut`, `Latency`, `Concurrency`, `Counter` |
| `PercentileEnum` | `P50`, `P95`, `P99`, `P999`, `Avg`, `Max` |
| `AnalyticsDimensionEnum` | `None`, `Instance`, `Listener`, `Protocol`, `ClientHttpVersion`, `Endpoint`, `TcpEndpoint`, `Origin`, `OriginProtocol`, `StatusClass`, `StatusCode`, `Source`, `CloseReason`, `Outcome`, `TlsVersion`, `CipherSuite`, `Certificate`, `GrpcStatus`, `Host`, `ClientIp`, `UserAgent`, `Credential` |
| `AnalyticsOrderByEnum` | `Count`, `Errors`, `ErrorRate`, `Bytes`, `BytesIn`, `BytesOut`, `P50`, `P95`, `P99`, `P999`, `Avg`, `Max`, `Value` |
| `AnalyticsRangeEnum` | `Hour`, `Day`, `Week`, `Month` |
| `AnalyticsResolutionEnum` | `Minute`, `QuarterHour`, `Hour`, `SixHour` |
| `GaugeScopeEnum` | `Instance`, `Shared` |
| `GaugeKindEnum` | `Level`, `Delta` |
| `AnalyticsUnitEnum` | `Count`, `Bytes`, `Percent`, `Seconds`, `Ms`, `Days`, `Boolean` |
| `ManagementAuthMethodEnum` | `Session`, `Credential`, `AdminToken`, `None` |

Query parameter values are the same words in camelCase (`tcpEndpoint`, `clientTls`, `bytesIn`, `p999`), parsed
case-insensitively. TLS versions are `Tls12` and `Tls13` (strings, not an enum). Gauge and counter names are strings
held in two static classes of constants, `AnalyticsGaugeNames` and `AnalyticsCounterNames` (in
`src/Switchboard.Core/Analytics/`, namespace `Switchboard.Core.Analytics`), one constant per name
in the [Gauges](#gauges) and [Counters](#counters) tables, plus a read-only list of definitions the catalog
returns.

The status class of a TCP record comes from its close reason as the [Status classes](#status-classes) table says.
Put the mapping in one static method (`TcpCloseReasons.ToOutcome` and `TcpCloseReasons.ToStatusClass`) used by the
recorder, the session history, and telemetry.

### C# model classes

One class or enum per file, under `src/Switchboard.Core/Models/Analytics/`, namespace
`Switchboard.Core.Models.Analytics`. Settings classes go with the other settings in `src/Switchboard.Core/Settings/`.

| Area | Classes |
|---|---|
| Enums | the enums in the table above |
| Names | `TcpCloseReasons` (mapping). `AnalyticsGaugeNames` and `AnalyticsCounterNames` are in `src/Switchboard.Core/Analytics/`, and `ManagementAuthMethodEnum` in `src/Switchboard.Core/Security/` |
| Shared | `LatencySummary`, `AnalyticsInstanceStatus`, `AnalyticsWindowResponse` (base class with the window fields; the windowed responses derive from it), `AnalyticsQuery` (parsed common parameters and filters) |
| Series | `AnalyticsSeriesResponse`, `AnalyticsSeriesTotals`, `AnalyticsSeries`, `AnalyticsSeriesPoint` |
| Breakdown | `AnalyticsBreakdownResponse`, `AnalyticsBreakdownRow` |
| Histogram | `AnalyticsHistogramResponse`, `AnalyticsHistogramBin` |
| Gauges | `AnalyticsGaugesResponse`, `AnalyticsGaugeSeries`, `AnalyticsGaugePoint`, `AnalyticsGaugeDefinition` |
| Catalog | `AnalyticsCatalogResponse`, `AnalyticsCatalogValue` (`Value`, `Count`), `AnalyticsCatalogListener`, `AnalyticsTierInfo`, `AnalyticsCounterDefinition` |
| Reset | `AnalyticsResetResponse` |
| Live | `AnalyticsLiveResponse`, `AnalyticsLiveListener`, `AnalyticsLiveConnection`, `AnalyticsLiveDrainingOrigin`, `AnalyticsLiveInstanceDrain`, `AnalyticsLiveInstance` |
| Slow requests | `SlowRequest`, `SlowRequestEnumerationQuery` (derives from `EnumerationQuery`) |
| Management history | `ManagementHistoryRecord`, `ManagementHistoryEnumerationQuery`, `ManagementHistoryStats`, `ManagementHistoryBreakdownRow` (OpenAPI: `ManagementHistoryTimeSeries`, `ManagementHistoryBreakdown`) |
| TCP sessions | `TcpSessionRecord`, `TcpSessionEnumerationQuery`, `TcpActiveSession`, `TcpActiveSessionEnumerationQuery`, `TcpSessionTimeSeriesBucket` |
| Settings | `Settings/AnalyticsSettings.cs`, `Settings/ManagementHistorySettings.cs`, `Settings/TcpSessionHistorySettings.cs`; `TcpListenerSettings.CaptureSni` |

The management history time series reuses the existing `TimeSeriesBucket`. The camelCase routes (`stats`,
`timeseries`, `cleanup`) project to camelCase anonymous objects as `GetHistoryTimeSeriesAsync` does; everything
else serializes the models (PascalCase). Nullable fields are present in the JSON as `null`, except `RequestBody` in management
history and `GrafanaUrl` and `Settings.InstanceId` in the catalog, which are left out when null. Timestamps are
UTC in the round-trip format (`2026-12-07T10:15:00.0000000Z`). Integers that can pass 2^31 (counts, bytes, ids) are
`long`.

### Dashboard API client

Methods on `ApiClient` in `dashboard/src/utils/api.js`. Each takes one object whose keys are the query parameter
names above (arrays are joined with commas; undefined and empty values are left out). Responses are camelCased by
the client, so the dashboard reads `latency.p50`, `latency.p999`, `latency.avg`, `points[].bucketStartUtc`,
`connectionGuid`, and so on. Avoid dictionaries keyed by data in responses: the client would camelCase their keys.

| Method | Route |
|---|---|
| `getAnalyticsSeries(params)` | `GET /analytics/series` |
| `getAnalyticsBreakdown(params)` | `GET /analytics/breakdown` |
| `getAnalyticsHistogram(params)` | `GET /analytics/histogram` |
| `getAnalyticsGauges(params)` | `GET /analytics/gauges` |
| `getAnalyticsCatalog(params)` | `GET /analytics/catalog` |
| `getAnalyticsLive()` | `GET /analytics/live` |
| `resetAnalytics()` | `DELETE /analytics?confirm=true` |
| `enumerateSlowRequests(query)` | `GET /analytics/slow-requests` (through `_enumerate`) |
| `enumerateManagementHistory(query)` | `GET /management-history` |
| `getManagementHistoryDetail(id)` | `GET /management-history/{id}` |
| `getManagementHistoryStats()` | `GET /management-history/stats` |
| `getManagementHistoryTimeseries({ start, end, intervalMinutes })` | `GET /management-history/timeseries` |
| `getManagementHistoryBreakdown({ groupBy, top, start, end })` | `GET /management-history/breakdown` |
| `runManagementHistoryCleanup(days)` | `POST /management-history/cleanup` |
| `enumerateTcpSessions(query)` | `GET /tcp-sessions` |
| `getTcpSessionDetail(id)` | `GET /tcp-sessions/{id}` |
| `runTcpSessionCleanup(days)` | `POST /tcp-sessions/cleanup` |
| `getTcpSessionStats()` | `GET /tcp-sessions/stats` |
| `getTcpSessionTimeseries({ start, end, intervalMinutes })` | `GET /tcp-sessions/timeseries` |
| `enumerateActiveTcpSessions(query)` | `GET /tcp-sessions/active` |

Mocked data for the page shell (F6) should be built from the JSON examples in this document, so the mocks and the
server agree.
