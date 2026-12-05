# Change Log

## Current Version

v6.0.0

### Changes in v6.0.0

A major release. v6.0.0 adds the edge features most gateways ship with (header rules, per-client rate
limiting, trusted proxies, configurable CORS, built-in API key and JWT authentication, IP filtering,
WebSockets, host routing, maintenance mode), makes session affinity stable, and moves to .NET 10. Every
policy is documented field by field in the new [POLICIES.md](POLICIES.md). Read
[Breaking changes](#breaking-changes-in-v600) before upgrading.

#### Platform and dependencies

- **Breaking:** Switchboard now targets **.NET 10.0 only**. The net8.0 target has been removed from every
  project, and the NuGet package (`SwitchboardApplicationProxy`) ships net10.0 assemblies only
- Library dependencies: Microsoft.Data.SqlClient 7.1.1 -> 8.0.0, Microsoft.Data.Sqlite 10.0.12 -> 11.0.0,
  MySqlConnector 2.6.2 -> 3.0.0, Npgsql 10.0.3 -> 11.0.0, OpenTelemetry and
  OpenTelemetry.Exporter.OpenTelemetryProtocol 1.19.1 -> 1.21.0, RestWrapper 3.3.1 -> 3.3.3, SyslogLogging
  2.3.1 -> 2.4.2, Watson 7.2.2 -> 7.3.3
- New dependency: Microsoft.IdentityModel.JsonWebTokens 8.25.0, for JWT validation
- The Microsoft.Data.SqlClient update removes the vulnerable `System.Security.Cryptography.Pkcs` transitive
  dependency (GHSA-846f-f764-76mx, high; GHSA-2fmv-rv2c-59x7, moderate)
- Test dependencies: Touchstone 0.2.0 -> 1.1.0 (the xUnit host moves from the deprecated
  `Touchstone.XunitAdapter` to `Touchstone.Xunit2Adapter`), Microsoft.NET.Test.Sdk 18.10.1 -> 18.12.0,
  coverlet.collector 10.1.0 -> 10.1.1, xunit.runner.visualstudio 4.0.0 -> 4.0.2, NUnit3TestAdapter
  6.3.0 -> 6.4.0
- The console test runner (`Test.Automated`) now accepts every Touchstone console option (`--results`,
  `--html`, `--suite`, `--tag`, `--stop-on-failure`, ...) in addition to `--unit`
- Docker images, compose files, the dashboard, and the Postman collection are versioned `v6.0.0`

#### Routing

- **Host-based routing.** Endpoint `Hosts` lists exact names or `*.example.com` wildcards (empty means any
  host). Endpoints are tried in tiers (exact host, wildcard host, any host), so one Switchboard can front
  several domains. The host honors a trusted `X-Forwarded-Host`
- **Header, query, and cookie route predicates.** Endpoint `MatchConditions` require a request header, query
  parameter, or cookie to be present, absent, equal, prefixed, suffixed, contained, in a list, or matching a
  regex. Within a host tier, endpoints with conditions are tried before endpoints without them
- **WebSocket proxying.** A `GET` with `Upgrade: websocket` that matches a route goes through the full
  pipeline (IP filter, maintenance, authentication, rate limit, origin selection with pinning and affinity)
  and is then tunneled to the origin with bidirectional relay. Connect failures are retried against another
  origin; `Timeouts.IdleTimeoutMs` closes idle tunnels. A non-`101` answer from the origin is relayed to the
  client, including chunked and close-delimited bodies. HTTP/1.1 only (an upgrade over HTTP/2 gets `400`)

#### Load balancing and resilience

- **Stable affinity hashing.** Sticky sessions now use weighted rendezvous hashing instead of cumulative weight
  ranges, so ejecting, draining, adding, or ramping one origin moves only that origin's clients (previously a
  single health flap remapped about half of all sessions). Results stay identical across instances and
  restarts
- **Affinity key sources.** With `StickySessionEnabled`, `Affinity.KeySource` takes the sticky key from the
  client IP, a header, cookie, query parameter, route parameter, or the authenticated identity. Unset keeps the
  v5 behavior (`StickySessionHeader`, else client IP)
- **Signed affinity cookies.** `Affinity.Cookie` issues an HMAC-SHA256 signed cookie (default `sb-affinity`)
  naming the origin that served the client, bound to the endpoint, with configurable TTL, path, `Secure`,
  `HttpOnly`, and `SameSite` (`Secure` is added automatically on HTTPS requests and with `SameSite=None`). It
  works with or without `StickySessionEnabled`. The global `AffinityCookieSecret` lets every instance honor
  the same cookies
- **Pinning rules.** Endpoint `PinningRules` map key values (tenants, users, devices) to a specific origin,
  evaluated before every other selection step, with a `Pool` or `Reject` (`503`) fallback when the origin is
  unavailable. The selection pipeline is now: pinning, canary, availability, priority tier, affinity
  cookie, sticky (rendezvous) hash, load-balancing mode
- **Retry refinements.** `RetryPolicy` adds a retryable status list (`RetryOnStatusCodes`), exponential
  backoff with equal jitter, a per-endpoint retry budget (a percentage of recent requests plus a minimum), and
  honors an upstream `Retry-After` up to `MaxRetryAfterMs` (a longer one forwards the response instead of
  retrying)
- **Granular timeouts.** `Timeouts` sets separate connect, response-headers, and streaming idle timeouts. A
  connect or response-headers timeout on the last attempt returns `504 GatewayTimeout` (previously `502`);
  an idle timeout aborts the stream
- **Connection pooling and DNS re-resolution.** Each origin uses a pooled keep-alive `SocketsHttpHandler`.
  Origin `Connection.DnsRefreshSeconds` (default 300) recycles pooled connections so a hostname that moves is
  re-resolved without a restart; `IdleConnectionSeconds` and `MaxConnections` are also configurable
- **Health check enhancements.** Origin `HealthCheckRules` adds expected status codes and ranges
  (`200-299,301`, which also disables redirect following), a response body match, custom probe headers, a
  `Host` override, a separate probe port, and a probe timeout

#### Security and traffic policy

- **Header rules.** Endpoint `HeaderRules` add, set, or remove request and response headers, with template
  variables such as `{client_ip}`, `{request_id}`, `{identity}`, `{route:name}`, and `{header:Name}`. Blocked
  headers win, and hop-by-hop headers cannot be targeted. Response rules also apply to responses Switchboard
  generates and can remove `x-sb-origin-id`
- **Per-client rate limiting.** Endpoint `RateLimit` is a token bucket keyed by client IP, header, cookie,
  query parameter, route parameter, authenticated identity, or one global key, with `Burst`. A rejected
  request gets `429` with `Retry-After`; responses carry `RateLimit-Limit`, `RateLimit-Remaining`, and
  `RateLimit-Reset`. The per-origin concurrency limit is unchanged
- **Trusted proxies and forwarded headers.** Global `Forwarding` resolves the real client IP, scheme, host,
  and port from `X-Forwarded-*` or RFC 7239 `Forwarded`, only for peers in `TrustedProxies`, walking the
  chain from the right so clients cannot spoof it. Switchboard now sends `X-Forwarded-Proto`, `-Host`, and
  `-Port` upstream as well as `X-Forwarded-For`. The resolved IP is used by sticky sessions, rate limiting,
  IP filtering, request history, and logs
- **Configurable CORS.** Global `Cors` plus a per-endpoint override: allowed origins (including
  `https://*.example.com`), methods, headers, exposed headers, credentials, and max-age. Preflights are
  answered from the policy; actual responses get `Access-Control-Allow-Origin` and `Vary: Origin` for
  permitted origins
- **Built-in API key authentication.** `Authentication.ApiKey` validates keys from a header (or query
  parameter) against keys declared in configuration (plaintext or SHA-256) and, optionally, credentials in
  the credential store scoped to the endpoint with the new `Credential.ApiKeyEndpoints`. The key is stripped
  before forwarding by default. Credentials with `ApiKeyEndpoints` are gateway-only (the management API
  rejects them with `401`), and credential changes made through the management API clear the gateway's
  credential cache immediately
- **JWT validation.** `Authentication.Jwt` validates bearer tokens signed with an HMAC secret or keys from a
  JWKS URL (cached, refreshed on unknown `kid`), checks issuer, audience, lifetime with clock skew, required
  claims, and allowed algorithms (`none` is never accepted), and forwards chosen claims as headers. Failures
  return `401` with `WWW-Authenticate`; expired tokens return `TokenExpired`. `InvokeCallback` chains the
  `AuthenticateAndAuthorize` callback after built-in authentication
- `AuthContext` gains `Identity`, `Method`, and `Claims`; the identity feeds `AuthIdentity` key sources and
  the `{identity}` template variable
- **IP allow and deny lists.** Endpoint `IpFilter` allows or denies IPv4 and IPv6 CIDRs, evaluated against
  the resolved client IP; rejected clients get `403 Forbidden`
- **Custom error responses.** Global `ErrorResponses` replaces the body of any response Switchboard
  generates (400, 401, 403, 413, 429, 502, 503, 504, 505) per status code, with template variables and JSON
  escaping. Origin responses are never altered
- **Maintenance mode.** Endpoint `Maintenance` answers every request with a configurable status (default
  `503`), optional templated body, and `Retry-After`, without contacting origins. Without a body, the
  standard JSON error is sent with the configured status. CORS preflights still work
- **HTTP/2, HTTP/3, and mTLS on the listener.** Watson's `Webserver.Protocols`, `Webserver.AltSvc`, and
  `Webserver.Ssl.MutuallyAuthenticate` settings are now documented (README and POLICIES.md); they already
  passed through `sb.json`. HTTP/2 is verified by tests over TLS and as h2c (`EnableHttp2Cleartext`). HTTP/3
  requires QUIC (libmsquic) and is not covered by tests. With mTLS, client certificates must chain to a CA
  trusted by the host operating system: Watson 7.3.3 installs no custom validation callback, and
  `AcceptInvalidAcertificates` does not make self-signed client certificates work

#### Management API, persistence, and telemetry

- Endpoint and origin create and update return `400` with every problem listed when a policy is invalid
  (bad CIDR, unknown template variable, invalid regex, `*` origin with credentials, short API key, missing
  JWT key, pinning to an unbound origin, and so on). `PUT /settings` validates `Forwarding`, `Cors`, and
  `ErrorResponses` the same way and hot-applies them, along with `AffinityCookieSecret`
- `GET /settings` masks `AffinityCookieSecret` as `********`; sending the mask back keeps the stored value
- `POST /config/validate` reports policy problems as `InvalidEndpointPolicy` and `InvalidOriginPolicy`
- The OpenAPI document describes every policy schema
- Database: new `policies_json` columns on `api_endpoints` and `origin_servers` and `api_key_endpoints` on
  `credentials`, added by idempotent startup migrations on SQLite, MySQL, PostgreSQL, and SQL Server.
  `sb.json` import carries policies into the database
- New metrics: `switchboard_rate_limited_total`, `switchboard_retry_budget_exhausted_total`,
  `switchboard_auth_failures_total` (by method), `switchboard_timeouts_total` (by phase),
  `switchboard_pinned_requests_total`, `switchboard_websocket_connections_total`,
  `switchboard_websocket_connections_active`, and `switchboard_websocket_bytes_total` (by direction)
- Docs: new [POLICIES.md](POLICIES.md); README, REST_API.md, LOAD_BALANCING.md, the Docker Hub README, the
  Docker `sb*.json` files, and the Postman collection cover the new settings. The README's "What It Doesn't
  Do" list is accurate again

#### Breaking changes in v6.0.0

- **No CORS headers by default.** Previously every gateway response carried `Access-Control-Allow-Origin: *`
  and every `OPTIONS` request got a permissive preflight. Now gateway routes get CORS headers only when a
  `Cors` policy is enabled. Browser apps that call Switchboard from another origin need
  `"Cors": { "Enabled": true, "AllowedOrigins": ["https://your.app"] }` (or `["*"]` to restore the old
  behavior). An `OPTIONS` request that matches an endpoint `OPTIONS` route is now proxied to the origin when
  CORS is disabled. The management API, `/openapi.json`, and `/swagger` keep permissive CORS
- **Sticky sessions remap once.** Rendezvous hashing assigns keys to origins differently from the v5 range
  mapping, so each sticky client may move to a different origin once after the upgrade. Afterwards
  assignments are more stable than before
- **Origin redirects are no longer followed, and the proxy no longer keeps cookies.** Requests now go through
  a pooled `SocketsHttpHandler` with automatic redirects and the cookie container off. A 3xx from an origin
  is returned to the client (which is what a reverse proxy should do), and origin `Set-Cookie` headers reach
  the client without being stored and replayed by Switchboard
- **`X-Forwarded-For` from untrusted clients is replaced, not appended.** Unless the peer is in
  `Forwarding.TrustedProxies`, `X-Forwarded-For` contains only the peer address, and client-supplied
  `X-Forwarded-Proto`, `-Host`, and `-Port` are replaced too. When a `Forwarding.SendXForwarded*` toggle is
  off, a client-supplied header of that name is stripped unless the peer is a trusted proxy (then it passes
  through unchanged). Put upstream proxies and load balancers in `TrustedProxies` to keep their chain
- **`Forwarded` is stripped from untrusted peers.** The RFC 7239 header is forwarded only when the peer is a
  trusted proxy
- **Hop-by-hop response headers are stripped.** `Connection`, `Keep-Alive`, `Proxy-Authenticate`,
  `Proxy-Connection`, `TE`, `Trailer`, and `Upgrade` from origins no longer reach the client
- **Timeouts return `504`.** An origin that times out on the last attempt now produces `504 GatewayTimeout`
  instead of `502 BadGateway`
- **.NET 10.0 only** (see above)

#### Upgrade notes

1. Install the .NET 10 runtime, or use the `v6.0.0` Docker images.
2. Start v6 against your existing database once; the schema migrations run automatically. Existing endpoints,
   origins, and credentials load with default (disabled) policies.
3. If browsers call gateway routes cross-origin, add a global or per-endpoint `Cors` policy.
4. If Switchboard runs behind a load balancer, CDN, or ingress, list its addresses in
   `Forwarding.TrustedProxies` so client IPs (and IP filters, rate limits, and sticky sessions keyed on
   them) reflect the real client.
5. If you enable affinity cookies and run more than one instance, set the same `AffinityCookieSecret` on
   every instance.
6. If an origin relied on Switchboard following its redirects, have the client follow them, or point the
   origin's `HealthCheckUrl` or route at the final location.
7. Review dashboards that alerted on `502` for slow origins; timeouts are now `504`.
8. Existing credentials keep working for the management API. Credentials you give a non-empty
   `ApiKeyEndpoints` become gateway-only API keys and stop working for the management API; issue them
   under a dedicated user per partner or application.

## Previous Versions

### Changes in v5.2.3

A dependency-maintenance release. There are no API or behavior changes; all test runners (console, xUnit,
NUnit) pass on net8.0 and net10.0.

- Library (`SwitchboardApplicationProxy`) dependencies: Microsoft.Data.SqlClient 7.0.2 -> 7.1.1,
  Microsoft.Data.Sqlite 10.0.11 -> 10.0.12, OpenTelemetry and OpenTelemetry.Exporter.OpenTelemetryProtocol
  1.17.0 -> 1.19.1, RestWrapper 3.2.0 -> 3.3.1, SerializationHelper 2.0.3 -> 2.1.0, SyslogLogging
  2.2.1 -> 2.3.1, Watson 7.2.1 -> 7.2.2
- Test dependencies: NUnit 4.6.1 -> 5.0.0, NUnit.Analyzers 4.14.0 -> 4.15.0, NUnit3TestAdapter
  6.2.0 -> 6.3.0, Microsoft.NET.Test.Sdk 18.9.0 -> 18.10.1, coverlet.collector 10.0.1 -> 10.1.0, Touchstone
  (Core, Cli, XunitAdapter, NunitAdapter) 0.1.12 -> 0.2.0
- Docker images were rebuilt in place under the existing `v5.2.2` and `latest` tags with these dependencies

### Changes in v5.2.2

A dashboard release: the activity charts and the KPI tiles next to them now tell the same story. The library
and server are unchanged apart from the version number.

- The Request Activity chart shows a loading spinner over the plot while data loads (first load, range
  change, or refresh) on both Overview and Request History; Overview's 30-second background poll refreshes
  quietly without the overlay
- Request History and Overview KPI tiles (requests, failures, success rate, average duration) now describe
  the chart's selected range, so they agree with the bars; all-time totals appear as notes under each tile.
  Previously the tiles showed all-time totals and average duration came from only the rows on the current
  table page, so "Last hour" could show a single green bar next to an 82% success rate
- Overview and Request History activity charts now agree. Overview requested "now minus the window" with an
  unaligned start, so the server's buckets straddled the chart's and counts shifted or the oldest bucket was
  dropped. Both pages now query the same bucket-aligned window (`rangeWindow`) and draw exactly the window
  they fetched, and the KPI tiles are computed from those same buckets
- Overview's origin tile read "0 of 3 healthy" for healthy origins because it counted health from
  `/origins`, which carries no health state; it now uses `/origins/health`, which also makes unhealthy
  origins appear under Attention again

### Changes in v5.2.1

A telemetry-accuracy and dashboard release on top of v5.2.0's catch-all routing. Upgrading is recommended
for anyone using the Grafana dashboards or the latency and uptime metrics, which were misleading in v5.2.0.

- **Accurate latency quantiles.** Latency histograms (`switchboard_request_duration_seconds` and Watson's
  `http.server.request.duration`) recorded seconds but used OpenTelemetry's default bucket boundaries
  (0, 5, 10 ... 10000), which are sized for milliseconds, so nearly every request fell in the first bucket
  and p50/p95/p99 were meaningless. They now use seconds-scale buckets from 1 ms to 60 s, and the body-size
  histograms use 64 B to 64 MiB. The boundaries are public on `SwitchboardTelemetry`
  (`DurationBucketBoundariesSeconds`, `SizeBucketBoundariesBytes`) for embedders
- **Origin uptime gauge fixed.** `switchboard_origin_uptime_ratio` ignored the current, still-open health
  period, so an origin healthy since startup reported 0% and one that had just gone down reported 100%. It
  now uses the same computation as the management API's health endpoint (shared through
  `OriginServer.ComputeUptime`) and reports nothing until an origin has been checked
- **Watson HTTP telemetry collected.** The telemetry service now subscribes to Watson's built-in meter and
  activity source, adding `http.server.*` and `watson.*` metrics (per-route latency, connections,
  throughput, uptime) and a server span per request that the proxy span nests under
- **Grafana dashboards rebuilt by domain.** The single overview dashboard is replaced by seven dashboards
  in a *Switchboard* folder: Overview, Traffic & Endpoints, Origins, Origin Detail, Load Balancing &
  Resilience, Gateway & HTTP, and Traces & Logs. The Origins dashboard is designed for large fleets: a
  *needs attention* table that lists only problem origins, a sortable and filterable table of every origin
  that drills into Origin Detail, top-N outlier panels, and per-origin health timelines. Origin error ratios
  count transport failures (status code 0) alongside 5xx
- **Dashboard (web UI):**
  - Rows-per-page choices are remembered per table across page visits and reloads
  - Clicking a table row opens the Edit dialog when the user can edit, and the View dialog otherwise
  - The API Endpoints row menu has an *Edit routes* action (*View routes* for read-only users)
  - The route editor keeps the HTTP method narrow and on the same line as the URL pattern, and shows a
    URL-pattern legend (literal, parameter, catch-all, precedence) in a side column
  - Request History: the success rate showed 1/100th of its value (0.8% instead of 80%) and is fixed; the
    *Retained* card is now *All* and clears every filter; the *Failures* card filters to non-2xx; and the
    Status filter accepts codes, lists, ranges, classes, comparisons, and exclusions (`200`, `200,201`,
    `403-429`, `4xx`, `>=200,<=299`, `!2xx`) with an inline error for anything it cannot parse. Status,
    method, and path filters apply to the 1,000 most recent requests with an accurate filtered count
  - The Observability view has cards for Grafana, Prometheus, Loki, and Tempo with URLs and default
    credentials
  - Smaller navigation text and padding; the top-bar server badge no longer repeats the word "Server"
- **Docker:** `update.bat` pulls images first as separate, labeled steps that stop on failure, and starts
  the stack with `--pull always`
- **Tests:** new unit cases for the Watson subscription, histogram buckets, and the uptime gauge (console
  runner 267 to 272), and 15 new dashboard unit tests (persistent page size and the status filter parser)

### Changes in v5.2.0

- **Catch-all routes.** A route pattern whose last segment is `{*name}` matches that prefix and zero or more
  remaining segments, so `/api/{*rest}` serves `/api`, `/api/users`, and `/api/users/42/orders`, and
  `/{*path}` works as a fallback for everything else. The captured value is the raw remainder of the path:
  repeated and trailing slashes are kept, nothing is URL-decoded, and the query string is excluded (it is
  still forwarded). See [Route Patterns and Catch-All Routes](README.md#route-patterns-and-catch-all-routes)
- **Route precedence.** A route without a catch-all always wins, in configuration order, exactly as before.
  Catch-all routes are consulted only when nothing else matches, and the most specific one wins: longest
  literal prefix, then most fixed segments, then configuration order. A fallback can therefore be declared
  before the routes it must not shadow
- **Catch-all URL rewrites.** Rewrite sources accept `{*name}`, and captured values fill `{name}` or `{*name}`
  placeholders in the target, so `/legacy/{*rest}` to `/v2/{rest}` moves a whole subtree. Within each method
  set, rewrites without a catch-all are tried first, then the most specific catch-all
- **Pattern validation.** A catch-all that is not the entire last segment, or a second catch-all, makes a
  pattern invalid. The management API rejects such routes and rewrites with `400` on create and update;
  `POST /config/validate` reports them as `InvalidRoutePattern`; `sb.json` import skips them with a warning
  and counts them in the new `ImportResult.InvalidPatternsSkipped`; configuration reloads log a warning for
  each one; and an invalid pattern never matches a request
- **New public `RouteMatcher` class** in `Switchboard.Core` with `TryParsePattern`, `FindEndpoint`,
  `TrySelectRewrite`, and `FindInvalidPatterns`. Patterns are parsed once and cached (`MaxCachedPatterns`,
  default 10000) instead of being re-split on every request
- **OpenAPI.** The generated gateway document lists a catch-all route such as `/files/{*path}` as
  `/files/{path}` with a `path` parameter, and leaves invalid patterns out
- **Dashboard.** Routes ending in a catch-all show a *Catch-all* badge; the route and rewrite forms validate
  patterns before saving, with messages in all nine languages; route and rewrite tooltips describe the syntax
- **Dependencies.** Watson 7.2.1, which brings UrlMatcher 3.1.0 (catch-all segments and pre-parsed patterns)
- **Compatibility.** `{*name}` used to be an ordinary one-segment parameter named `*name`; it is now a
  catch-all. `{*}` is now literal text, like `{}`. No other pattern changes meaning
- **Docs.** README, REST_API.md, the dashboard guide, the Docker Hub README, and the Postman collection
  describe the pattern syntax and precedence rules. The dashboard guide previously advertised a `/api/*`
  wildcard that never worked; it now documents `{*name}`
- **Tests.** 61 new cases (console runner 206 to 267): network-free `RouteMatcher` coverage of parsing,
  precedence, captured values, rewrites, invalid patterns, and OpenAPI output; an end-to-end catch-all
  routing scenario against live origins; management API, config validation, settings import, and
  configuration reload cases; and dashboard unit tests for the client-side validator

### Changes in v5.1.0

- Dependency refresh across the stack (Npgsql 10, Microsoft.Data.Sqlite 10, Microsoft.Data.SqlClient 7,
  MySqlConnector 2.6, Watson 7.1, RestWrapper 3.2, SyslogLogging 2.2)
- Fix forwarding of the client `Authorization` header to origin servers. RestWrapper 3.2 applies
  Authorization through a typed property and ignores a raw entry in the header collection, so the gateway
  now forwards it through `Authorization.Raw`, preserving any scheme (Bearer, Basic, or custom)
- Removed the SQLite CVE (GHSA-2m69-gcr7-jv3q) audit suppression; Microsoft.Data.Sqlite 10.x bundles a
  patched SQLite

### Changes in v5.0.0

- **Observability via OpenTelemetry.** Switchboard now instruments the hot path with a `Meter` and
  `ActivitySource` and exports metrics and traces over OTLP. Metrics cover request rate/latency/body sizes,
  per-origin load/health/ejections, load-balancer selections, and retries/failovers; one span is emitted per
  proxied request with W3C `traceparent` propagated to the origin. Configuration lives in a new `Telemetry`
  settings block (surfaced in the dashboard under Settings and a new read-only **Observability** view), and
  `docker compose up` now brings up a turnkey OpenTelemetry Collector + Prometheus + Tempo + Loki + Grafana
  stack (Grafana on `:3001` with a pre-provisioned dashboard). See the [Observability](README.md#observability) section
- Intelligent routing and load balancing. Four new per-endpoint load-balancing modes join round-robin and
  random: **least-connections**, **power-of-two-choices**, **weighted**, and **latency-based** (EWMA). The
  gateway now applies a layered selection pipeline per request — explicit canary header match → availability
  (health, passive ejection, drain) → priority tier → sticky-session affinity → mode — documented in the new
  [LOAD_BALANCING.md](LOAD_BALANCING.md)
- **Passive health checks / outlier ejection**: an origin returning transport errors or 5xx on real traffic is
  ejected from routing after `MaxFailures` consecutive failures for `EjectionDurationMs`, independent of the
  active health probe
- **Automatic retries / failover**: a failed idempotent request (transport error or, optionally, a 5xx) is
  retried against another origin up to the endpoint's `MaxRetries`, never after any bytes have been sent
- **Weight and priority per endpoint-origin mapping**: weights split traffic proportionally (0 drains an
  origin); priority tiers create backups used only when the primary tier is down — enabling true per-endpoint
  weighted canary
- **Canary header routing**: a per-mapping `CanaryHeader`/`CanaryValue` pins matching requests to a specific
  origin for explicit blue-green/canary targeting
- **Sticky sessions**: consistent-hash affinity by a named header (or client IP) pins a client to one origin
  regardless of the base mode
- **Slow start**: a newly-healthy origin's effective weight ramps up over `SlowStartMs` so a cold backend is
  not flooded the instant it recovers
- Added the backing configuration (origin `SlowStartMs`/`MaxFailures`/`EjectionDurationMs`; endpoint
  `StickySessionEnabled`/`StickySessionHeader`/`MaxRetries`/`RetryOn5xx`; mapping `Weight`/`Priority`/
  `CanaryHeader`/`CanaryValue`) across all four database providers with idempotent startup migrations, the
  dashboard forms, the OpenAPI document, the Postman collection, and `REST_API.md`
- Added positive and negative tests for every capability: deterministic `OriginSelector` unit tests plus
  real-daemon integration tests that boot Switchboard in front of live origins on random ports
- Exposed origin server health checks through the management API and dashboard. Two new read-only,
  bearer-authenticated endpoints — `GET /origins/health` (all origins) and `GET /origins/{guid}/health`
  (single origin) — return live health with uptime percentage, a rolling 24-hour window of individual
  check results, first/last-check and last-healthy/unhealthy timestamps, consecutive success/failure
  counts, and the most recent error (`OriginServerHealthStatus` / `HealthCheckRecord` models)
- The dashboard Origins view now renders a health status badge with a bar histogram of recent checks in
  the Health column, and a detail modal with uptime, consecutive counts, last error, the full histogram,
  and check timestamps; health refreshes every 15 seconds. Health telemetry is in-memory only and never
  persisted
- Documented the new endpoints and models in `REST_API.md`, the Postman collection, and the generated
  OpenAPI/Swagger document; added positive and negative integration tests for both endpoints
- Fixed a bug where editing an existing origin's hostname, port, SSL, or health-check URL/method did not
  take effect: the background health check now re-reads the target on every iteration, so in-place
  configuration changes are picked up without a restart (previously an edited origin kept probing its old
  address and stayed unhealthy, while a newly created origin worked)
- The health check history is now a fixed-size FIFO window (the most recent 200 samples), preserved across
  edits and health transitions, and the dashboard histogram renders one bar per check attempt (green for
  success, red for failure), oldest to newest, so recovering to healthy no longer collapses the graph to a
  single bar
- Health checks are now deduplicated: origins that resolve to the same target (method + scheme + host +
  port + URL) are probed by a single shared monitor and the one result is applied to all of them, so
  multiple origins pointing at the same backend report consistent health instead of each running its own
  independent check
- Health checks now run on a fixed cadence: the interval is measured from the start of each check, so a
  slow or timing-out target no longer accrues samples more slowly than a fast, healthy one (previously the
  probe time was added on top of the interval, so healthy origins showed more bars than unhealthy ones over
  the same period)
- The default health-check interval is now 10 seconds (was 5), and the per-check timeout is 1 second (was 5)
- The dashboard Health column now renders a fixed 10-slot histogram — every origin shows the same number of
  bars, filling from newest (right) to oldest (left) with muted cells for not-yet-collected samples — so
  origins added at different times are visually consistent
- Hardened the shared health monitor so exactly one active check runs per target: each monitor loop
  verifies it is still the one registered for its key before probing, guaranteeing each origin records a
  single sample per interval even if a monitor were ever superseded or leaked. Strengthened the
  shared-target test to assert the sample rate (once per interval, not once per subscriber)
- Added contextual hover tooltips to every form control across the dashboard — every label, dropdown,
  checkbox, and text/number input (and read-only detail values) in every view and modal now explains what
  the field does, its effect, and valid values, rather than just repeating the label

### Changes in v4.1.0

- Reworked the management dashboard end to end: grouped navigation, an operator overview with KPI cards and a request-activity chart, a request-history inspector, form-based settings editing with restart-required annotations, a first-run setup wizard, an OpenAPI-driven API Explorer, kebab action menus with consistent View / Edit / View JSON / Delete, an icon topbar with a GitHub link, and full internationalization
- Database-managed configuration (origins, endpoints, routes, origin mappings, URL rewrites, and blocked headers created via the dashboard or management API) now projects into the running gateway automatically, so it takes effect without a restart; file/programmatic configuration remains an untouched baseline
- Fixed origin and endpoint retrieval, update, and delete by GUID, which previously returned HTTP `500` (`no such column: guid`); GUIDs are now derived deterministically from the identifier and resolved without a persisted column
- Expanded the dashboard to nine languages — English, Spanish, German, French, Portuguese, Mandarin, Cantonese, Japanese, and Farsi (Farsi with right-to-left layout); moved the login language selector into the login card
- The API Endpoints table now shows each endpoint's HTTP method and URL pattern (its routes) directly in the list
- Added management API endpoints backing the dashboard: `GET /history/timeseries` (bucketed request activity), `GET`/`PUT /settings` (global configuration with masked secrets and restart-required/runtime-editable metadata), `POST /system/restart` (graceful restart for supervised deployments), and `POST /config/validate` (configuration validation)
- The default administrator credential is now writable, so the out-of-box admin can actually create, update, and delete resources through the dashboard and management API
- Permission failures on management writes now return HTTP `403` instead of `401`, so a read-only credential attempting a write is no longer treated as a logged-out session
- The dashboard client only ends the session on an authentication `401`, not on an authorization failure
- Setup wizard: toggling SSL/TLS on an origin now sets the port to the conventional value (443 with SSL, 80 without)
- Request Activity chart: the Y-axis now uses whole-number ticks, so an empty chart shows `0` and `1` instead of duplicated labels
- Aligned the version to `v4.1.0` across the NuGet package, Docker image tags, compose files, `sb.json`, the dashboard, build scripts, and documentation
- Added a Postman collection covering the full management API, and a `DOCKERHUB_README.md`

### Changes in v4.0.10

- Enforce configured blocked headers (global and per-endpoint) when forwarding requests to origins; previously only a fixed hop-by-hop set was stripped
- Return HTTP `413` (instead of `400`) when a request exceeds `MaxRequestBodySize`, matching the `TooLarge` error model
- Add human-readable error messages for the `SlowDown` (429) and `TokenExpired` (401) error codes
- Re-architected the test suite onto the [Touchstone](https://github.com/jchristn/touchstone) framework (Test.Shared / Test.Automated / Test.Xunit / Test.Nunit) with substantially expanded coverage

### Changes in v4.0.9

- Upgraded `Switchboard.Core` to `Watson` `7.0.14`
- Added explicit OpenAPI / Swagger route metadata for documentation endpoints
- Added documented CORS preflight coverage for OpenAPI and Swagger surfaces
- Expanded integration coverage to validate documentation preflight behavior and metadata

### New Features

- **Database Backend** - Store configuration in SQLite, MySQL, PostgreSQL, or SQL Server
  - Runtime configuration changes without restart
  - Multi-instance configuration sharing (with external databases)
  - Automatic schema creation and migration

- **Management API** - Full RESTful API for configuration management
  - CRUD operations for origins, endpoints, routes, and mappings
  - URL rewrite rule management
  - Blocked headers management
  - User and credential management
  - Bearer token authentication
  - OpenAPI 3.0.3 specification at `/openapi.json`
  - Interactive Swagger UI at `/swagger`

- **Web Dashboard** - React-based management interface
  - Visual configuration of origins and endpoints
  - Real-time health monitoring
  - Request history viewer with filtering
  - Settings management

- **Request History** - Track and analyze proxied requests
  - Searchable request/response history
  - Configurable body capture
  - Automatic cleanup with retention policies
  - Statistics and metrics

- **Docker Improvements**
  - Separate Docker images: `jchristn77/switchboard` (server) and `jchristn77/switchboard-ui` (dashboard)
  - Dashboard container with nginx serving React SPA
  - Database-specific compose files (SQLite, MySQL, PostgreSQL, SQL Server)
  - Network troubleshooting tools included (curl, wget, dig, ping, vim, jq)
  - Improved health checks for all services

### Configuration Changes

New settings sections:

```json
{
  "Database": {
    "Enable": true,
    "Type": "Sqlite",
    "Filename": "switchboard.db"
  },
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-token",
    "RequireAuthentication": true
  },
  "RequestHistory": {
    "Enable": true,
    "CaptureRequestBody": false,
    "CaptureResponseBody": false,
    "RetentionDays": 7,
    "MaxRecords": 10000
  }
}
```

### Documentation

- Added `docs/REST_API.md` - Complete REST API reference
- Added `docs/DASHBOARD-GUIDE.md` - Dashboard user guide
- Added `docs/MIGRATION.md` - Migration guide from JSON-only configuration

---

## Previous Versions

v3.0.x

- Added origin server healthchecks and ratelimiting
- Added OpenAPI/Swagger documentation support

v2.0.x

- Added authentication support
- Reorganized API endpoints into groups (`ApiEndpointGroup`) for authenticated `Authenticated` and unauthenticated `Unauthenticated`

v1.0.x

- Initial release
