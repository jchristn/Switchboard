# Switchboard v6 Plan

Status: **in progress on `feature/v6.0.0`**. Drafted 2026-12-04 as `ROADMAP.md`; renamed and updated
2026-12-05. v6.0.0 is a major, breaking release, so it is being packed with as much as possible before it
ships.

| Status | Items |
|---|---|
| ✅ **Done** in v6.0.0 | 1–19, 21–26, plus the unplanned work in [Also done in v6.0.0](#also-done-in-v600) |
| ⏸ **Deferred** past v6.0.0 | 20 (traffic mirroring), and the unfinished parts of 9 (client certificate forwarding), 21 (address expansion, SRV), and 23 (DNS-01 and wildcard certificates, per-host SNI selection) |

See the [change log](../CHANGELOG.md), [POLICIES.md](../docs/POLICIES.md), and [LOAD_BALANCING.md](../docs/LOAD_BALANCING.md) for
what shipped.

This plan compares Switchboard with current reverse proxies, load balancers, and API gateways (NGINX,
Traefik, Envoy, HAProxy, Kong, YARP, Caddy) and proposes work that stays close to what Switchboard is today: an
embeddable .NET gateway with a strong load-balancing pipeline, a database-backed management API, a dashboard,
and OpenTelemetry built in. It deliberately leaves out service-mesh control planes, a plugin marketplace,
GraphQL federation, and Layer 4 proxying.

## 1. Where Switchboard stands

### Comparison

✅ supported · ◐ partial, add-on, or commercial edition only · — not supported

| Capability | Switchboard | NGINX | Traefik | Envoy | HAProxy | Kong | YARP | Caddy |
|---|---|---|---|---|---|---|---|---|
| Path routing with parameters and catch-all | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Host (virtual host) routing | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Header and query match conditions | ✅ v6.0.0 (header, query, cookie) | ◐ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Load-balancing algorithms | ✅ six modes, tiers, slow start | ✅ | ◐ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Session affinity | ✅ v6.0.0 rendezvous hash, any key, signed cookie | ✅ | ✅ cookie | ✅ | ✅ | ✅ | ✅ | ✅ |
| Active health checks | ✅ | ◐ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Passive ejection and retries | ✅ | ◐ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Per-client rate limiting | ✅ v6.0.0 (per instance) | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ◐ |
| Request and response header rewriting | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Configurable CORS | ✅ v6.0.0 | ◐ | ✅ | ✅ | ◐ | ✅ | ✅ | ◐ |
| Built-in authentication (API key, JWT) | ✅ v6.0.0 | ◐ | ◐ | ✅ | ◐ | ✅ | ✅ | ◐ |
| Trusted proxies and `X-Forwarded-*` | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| WebSocket proxying | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| HTTP/2 and HTTP/3 to clients | ✅ v6.0.0 (HTTP/3 needs libmsquic, in the image) | ✅ | ✅ | ✅ | ✅ | ◐ HTTP/2 only | ✅ | ✅ |
| gRPC | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Response compression | ✅ v6.0.0 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Response caching | ✅ v6.0.0 (memory, PepperX, Redis) | ✅ | — | ◐ | ◐ | ◐ | ◐ | ◐ |
| Traffic mirroring | — | ✅ | ✅ | ✅ | ◐ | ◐ | ◐ | — |
| Automatic TLS certificates (ACME) | ✅ v6.0.0 (HTTP-01) | — | ✅ | — | — | — | — | ✅ |
| Runtime config API with persistence | ✅ database-backed | ◐ | ◐ | ✅ xDS | ◐ | ✅ | ◐ | ✅ |
| Management UI | ✅ | ◐ | ◐ read-only | — | ◐ | ◐ | — | — |
| Searchable request history | ✅ | — | — | — | — | ◐ | — | — |
| OpenTelemetry metrics and traces | ✅ | ◐ | ✅ | ✅ | ◐ | ✅ | ◐ | ✅ |
| Embeddable as a .NET library | ✅ | — | — | — | — | — | ✅ | — |

The Switchboard column reflects v6.0.0; it was written before v6.0.0 and updated when the items shipped. The
table reflects the products' documented capabilities as of late 2026. Where a capability exists only in
a commercial edition (for example NGINX Plus active health checks and JWT validation), it is marked ◐. Kong
refers to Kong Gateway OSS 3.9, the last open-source release. Corrected after a source check in December 2026
(NGINX OSS gained `sticky` in 1.29.6; Traefik gained passive health checks in v3.6).

### Strengths to protect

- **The load-balancing pipeline.** Canary, availability, priority tiers, affinity, then six modes with slow
  start and passive ejection. That is closer to Envoy than to NGINX OSS or Traefik.
- **Operability.** A persisted management API, a dashboard, request history, and a bundled Grafana stack. Most
  of the alternatives need a separate product for this.
- **Embeddability.** Only YARP competes here, and YARP has no management plane or UI.

### Gaps that matter most

1. **The edge basics** that every alternative has: header rewriting, per-client rate limiting, configurable
   CORS, forwarded-header handling, and host routing.
2. **WebSockets.** The README tells users to look elsewhere for this.
3. **Correctness of affinity.** Sticky sessions remap far more clients than necessary when origins change
   (see section 2).

(All three were addressed in v6.0.0.) The README's "What It Doesn't Do" list was also out of date; v6.0.0
rewrote it. It says Switchboard has no retries, circuit
breakers, or distributed tracing, but retries, passive ejection, and OpenTelemetry tracing all ship today.
That should be corrected in v6.0.0 whatever else is chosen.

## 2. Endpoint pinning before v6.0.0 (user A on endpoint B goes to server C)

> **Resolved in v6.0.0.** This section describes v5 behavior. v6.0.0 replaced range mapping with weighted
> rendezvous hashing, added affinity key sources (header, cookie, query, route parameter, identity, client
> IP behind trusted proxies), signed affinity cookies, and explicit pinning rules. See
> [LOAD_BALANCING.md](../docs/LOAD_BALANCING.md#sticky-sessions).

Switchboard had two pinning mechanisms. Both live in `OriginSelector.Select`.

**Sticky sessions (per endpoint).** With `StickySessionEnabled`, the affinity key is the value of
`StickySessionHeader`, or the client IP when no header is configured or the header is missing. The key is
hashed (FNV-1a) and mapped onto the surviving priority tier, weighted by effective weight. This overrides the
endpoint's load-balancing mode. Unit and integration tests cover it (`StickySameKeySameOrigin`,
`StickyFallsBackWhenOriginDown`, `StickySessionPinsByHeader`), and the dashboard exposes both settings.

What it does well:

- It is deterministic across restarts and across multiple Switchboard instances, because there is no stored
  state.
- It honors weights, and it fails over when the pinned origin is unavailable.

Its limits:

- **"User A" must arrive as a header, or else the client IP is used.** The key cannot come from a cookie, a
  query parameter, a route parameter, or the identity the `AuthenticateAndAuthorize` callback has already
  established. Switchboard also cannot issue an affinity cookie itself, as Traefik, YARP, HAProxy, and Caddy
  do.
- **The IP fallback uses the direct peer address.** `X-Forwarded-For` is not trusted. Behind a load balancer,
  NAT, or a corporate proxy, many users share one key, and all of them pin to the same origin.
- **It is not a true consistent hash.** The code maps the hash onto cumulative weight ranges in tier order.
  When an origin is ejected, recovers, is drained, or ramps through slow start, the ranges shift and clients
  on *healthy* origins are remapped too. A simulation of the exact algorithm with four equal origins and
  100,000 keys gave these results:

  | Event | Keys remapped | Minimum possible |
  |---|---|---|
  | First or last origin in the tier ejected | ~50% | 25% |
  | Middle origin ejected | ~33% | 25% |
  | One origin at 10% slow-start weight | ~29% | ~22.5% |

  In practice a single health flap moves about half of all sessions, and recovery moves them again.
- **Pinning is per request, not remembered.** After the pinned origin fails over, the client returns to it
  once it recovers, which is usually the right behavior. There is no option to keep the client where it moved
  to.

**Canary header bindings (per endpoint-origin mapping).** `CanaryHeader` and `CanaryValue` on a mapping send a
request with an exact header match to that origin, and this is evaluated before stickiness. It is the only
*explicit* "A goes to C" rule. Each mapping holds one header/value pair, though, so it pins one value per
origin per endpoint. It is designed for canaries, not for user-to-server assignment tables. If the target is
unavailable, the request falls through to the normal pool.

**Verdict:** hash-based pinning exists and works for the simple case: a client-supplied header, a stable
origin set, and no intermediate proxy. It is weaker than the alternatives on key sources (no cookie or
identity), on stability (range mapping instead of consistent hashing), and on explicit assignment. Plan
items 4, 5, and 15 close these gaps.

## 3. Plan

Simplicity is how easy the item is to integrate into the current codebase (10 = trivial). Value is the
benefit to users (10 = high). Score = Simplicity + Value. Ties are ordered by value.

| # | Item | Description | Simplicity | Value | Score | Status |
|---|---|---|---|---|---|---|
| 1 | Header policies | Add, set, and remove request and response headers per endpoint, with variables such as `{client_ip}`, `{request_id}`, `{route.param}` | 8 | 9 | **17** | ✅ v6.0.0 |
| 2 | Per-client rate limiting | Token-bucket limits per endpoint, keyed by client IP, header, or authenticated identity; 429 responses with `RateLimit-*` and `Retry-After` headers | 7 | 9 | **16** | ✅ v6.0.0 |
| 3 | Trusted proxies and forwarded headers | Resolve the real client IP from `X-Forwarded-For` or `Forwarded` (RFC 7239) only for trusted proxy CIDRs; send `X-Forwarded-Proto`, `-Host`, and `-Port` upstream | 8 | 8 | **16** | ✅ v6.0.0 |
| 4 | Per-endpoint CORS policy | Replace the hard-coded allow-all preflight with configurable origins, methods, headers, credentials, and max-age | 8 | 8 | **16** | ✅ v6.0.0 |
| 5 | Stable affinity hashing | Replace range mapping with weighted rendezvous hashing, so only clients of a changed origin move | 9 | 7 | **16** | ✅ v6.0.0 |
| 6 | Affinity key sources and cookie affinity | Take the sticky key from a header, cookie, query parameter, route parameter, auth identity, or client IP; optionally issue a signed affinity cookie | 7 | 8 | **15** | ✅ v6.0.0 |
| 7 | Built-in API key authentication | Declarative API key validation per endpoint, using the existing credential store, without writing a callback | 8 | 7 | **15** | ✅ v6.0.0 |
| 8 | Per-endpoint IP allow and deny lists | CIDR allow and deny lists per endpoint, plus documentation for the global list Watson already supports | 8 | 7 | **15** | ✅ v6.0.0 |
| 9 | HTTP/2, HTTP/3, and mTLS on the listener | Document, test, and expose in the dashboard the Watson protocol and TLS settings that already pass through `sb.json` | 8 | 7 | **15** | ✅ v6.0.0 (documented); ⏸ client certificate forwarding deferred |
| 10 | WebSocket proxying | Upgrade-aware routing with bidirectional frame relay to the chosen origin, governed by the same selection pipeline | 5 | 9 | **14** | ✅ v6.0.0 |
| 11 | JWT validation | Validate bearer JWTs per endpoint (JWKS URL or static key, issuer, audience, required claims) and forward claims to origins | 5 | 9 | **14** | ✅ v6.0.0 |
| 12 | Host-based routing | Let an endpoint match on host name (exact or wildcard) in addition to path, so one Switchboard can front several domains | 6 | 8 | **14** | ✅ v6.0.0 |
| 13 | Health check enhancements | Configurable expected status codes, response body match, custom headers or Host, and a separate health check port | 8 | 6 | **14** | ✅ v6.0.0 |
| 14 | Response compression | gzip and Brotli for compressible content types, with size thresholds; disabled for SSE and already-encoded responses | 7 | 6 | **13** | ✅ v6.0.0 (responses, and request decompression) |
| 15 | Explicit pinning rules | Per-endpoint table mapping key values (user, tenant) to origins, with a fallback policy; generalizes canary bindings | 7 | 6 | **13** | ✅ v6.0.0 |
| 16 | Retry policy refinements | Retry on a configurable status list, exponential backoff with jitter, a per-endpoint retry budget, and respect for `Retry-After` | 8 | 5 | **13** | ✅ v6.0.0 |
| 17 | Custom error responses and maintenance mode | Per-endpoint maintenance flag and templated JSON or HTML bodies for gateway errors (401, 429, 502, 503, 504) | 8 | 5 | **13** | ✅ v6.0.0 |
| 18 | Header and query route predicates | Route-level match conditions on headers and query parameters, beyond canary bindings | 5 | 7 | **12** | ✅ v6.0.0 |
| 19 | Upstream TLS options | Per-origin certificate validation toggle, custom CA, client certificate (mTLS to the origin), and SNI override | 6 | 6 | **12** | ✅ v6.0.0 |
| 20 | Traffic mirroring | Copy a percentage of requests to a shadow origin and discard its responses | 5 | 6 | **11** | ⏸ Deferred |
| 21 | DNS re-resolution | Re-resolve origin host names on a TTL and optionally expand A/AAAA or SRV records into origin instances | 5 | 6 | **11** | ✅ v6.0.0 (re-resolution); ⏸ address expansion and SRV deferred |
| 22 | Granular timeouts | Separate connect, first-byte, and idle timeouts per endpoint or origin, in place of the single `TimeoutMs` | 6 | 5 | **11** | ✅ v6.0.0 |
| 23 | Automatic TLS (ACME) | Obtain and renew certificates from Let's Encrypt or any other ACME service for configured host names | 3 | 7 | **10** | ✅ v6.0.0 |
| 24 | Response caching | Caching of GET responses that honors `Cache-Control`, with per-endpoint opt-in and a purge API; an in-memory store and a PepperX store | 4 | 6 | **10** | ✅ v6.0.0 |
| 25 | gRPC proxying | HTTP/2 end-to-end proxying with trailers, for gRPC origins | 3 | 6 | **9** | ✅ v6.0.0 |
| 26 | Protocol preservation to origins | Send to the origin with the protocol the client used (HTTP/1.1, HTTP/2, HTTP/3), or a fixed protocol per origin, with fallback | 5 | 7 | **12** | ✅ v6.0.0 |

### Done

v6.0.0 has the core set (items 1–9), the stretch item (10), and most of the rest: JWT validation (11),
host routing (12), health check enhancements (13), response compression (14), pinning rules (15), retry refinements (16), error
templates and maintenance mode (17), header, query, and cookie predicates (18), DNS re-resolution through
pooled connection lifetimes (21), and granular timeouts (22). The README's "What It Doesn't Do" section was
rewritten.

### Also done in v6.0.0

Work that was not on the original roadmap:

- **Enumeration everywhere.** Every list API takes an `EnumerationQuery` (`maxResults`, `skip`,
  `continuationToken`, `ordering`, search, typed filters) and returns an `EnumerationResult`, following the
  pattern used across the other projects. `GET /history/recent` and `GET /history/failed` were removed in favor
  of request-history filters. The dashboard, .NET client, Postman collection, and documentation all changed to
  match.
- **Users can sign in.** Email or username and password sign-in (`POST /login`) issuing session tokens, sign
  out, change own password, and administrator Set Password and Reset Password (temporary password, forced
  change). The dashboard signs in with email and password by default; an access token is still accepted.
- **Default credentials.** The first-startup administrator is `admin` / `admin@switchboard` with password
  `password` and token `sbadmin`. The server logs a warning while the default password is in use, and the
  dashboard suggests a change that can be skipped.
- **Credential token reveal.** Bearer tokens are stored encrypted with `Management.SecretEncryptionKey`, and
  administrators can reveal them. The Docker demo uses an all-zero key that the server warns about.
- **No secrets in logs or history.** Tokens, passwords, API keys, cookies, and endpoint API-key headers and
  query parameters are redacted from logs and captured request history.
- **Origin content headers relayed.** Found while building compression: the HTTP client library exposes only
  an origin response's general headers, so `Content-Encoding`, `Content-Range`, `Content-Disposition`,
  `Last-Modified`, and the rest were silently dropped (an origin's gzipped body reached the client without
  `Content-Encoding`). Fixed for good when the proxy path moved to `HttpClient` (see the streaming fixes
  below); the interim `DelegatingHandler` is gone.
- **Streaming relay fixes (reported by Conductor, 2026-12-05).** The proxy path now calls origins with
  `HttpClient` directly (`HttpCompletionOption.ResponseHeadersRead`) instead of RestWrapper. Fixed: SSE events
  and chunks were held one behind (read-ahead loops); the response said `Transfer-Encoding: chunked` without
  chunk framing (`curl` error 18, first event lost); a newline was appended to every chunk (binary corrupted);
  Watson's default `Accept`, `Accept-Language`, `Accept-Charset`, and `Host` headers leaked into every
  response; header values with spaces (`Server: BaseHTTP Python/3.15.2`) were split in two. Bodies are now
  relayed as raw bytes as each read completes. Covered by `V6Int_StreamingRelay` (raw-socket origin and client:
  per-event latency, strict chunk framing, byte-for-byte binary, SSE fields, no leaked headers).
- **Client disconnects and container health (reported by Conductor, 2026-12-05).** A client that closes mid-stream,
  or before the origin's headers arrive, now cancels the origin request and closes its connection (it kept reading
  to the end, holding an LLM's slot). Not retried, not failed over, not counted against the origin. New liveness
  route `GET`/`HEAD /_sb/health` on the gateway listener, independent of the management API and never proxied; the
  image's HEALTHCHECK reads the URL Switchboard writes to `SWITCHBOARD_HEALTHCHECK_FILE`, so it follows the port and
  TLS. Covered by `V6Int_StreamingRelay` (ClientDisconnectMidStream, ClientDisconnectBeforeHeaders),
  `V6Unit_Liveness`, and `V6Int_Liveness`.
- **HA from the settings file (Conductor).** `OriginServers` entries in `sb.json` can be objects with
  `Identifier`, `Weight`, `Priority`, `CanaryHeader`, and `CanaryValue` (`OriginServerEntryListConverter`), so a
  primary/standby pair needs no management API call. POST and PATCH now fail over when the failed attempt
  never reached the origin (connection refused, DNS, TLS, or connect timeout, before any body was sent);
  anything that may have reached the origin is still never replayed. Covered by `V6Int_Failover`.
- **Watson's default `Cache-Control: no-cache` removed (2026-12-05).** It was added to every response
  without one, proxied responses included, making origin responses uncacheable. The stock default is dropped;
  management, OpenAPI, and Swagger responses set `no-cache` in the pre-routing hook. Item 24 can rely on the
  origin's own `Cache-Control`.
- **Console logging in containers (2026-12-05).** `ConsoleLogging: true` produced no console output under
  Docker because SyslogLogging's terminal check failed; Switchboard sets `DetectConsole = false` first.
- **Headless operation.** Already covered: the origins, endpoints, routes, rewrites, and mappings in `sb.json`
  seed the database at startup, and the dashboard is a separate container. The import into the database only
  adds (an identifier already stored is skipped), but endpoints and origins defined in the file are also the
  runtime baseline: they are applied at startup and on every reload and override the stored copies, so edits
  to the file do take effect. Decided 2026-12-05: no further headless work for v6.
- **SQLite and PostgreSQL only.** The MySQL and SQL Server drivers were removed. The PostgreSQL driver uses a
  data source (connection pooling), and the SQLite driver serializes access to its shared connection.

### Deferred past v6.0.0

- **20. Traffic mirroring**
- From item 23: wildcard certificates, TLS-ALPN-01, and per-host certificates selected by SNI. Decided
  2026-12-07: no DNS provider integrations; wildcards wait for `dns-persist-01` (a one-time TXT record naming
  the CA and ACME account, like ACM's one-time CNAME) once Let's Encrypt offers it in production, rather than
  standard DNS-01, whose TXT value changes on every issuance
- From item 21: expanding one origin into per-address instances, and SRV records
- From item 9: forwarding client certificate details from mTLS to origins

## 4. Implementation notes

These are the notes written before implementation. For shipped items, the behavior that actually shipped is
documented in [POLICIES.md](../docs/POLICIES.md) and [LOAD_BALANCING.md](../docs/LOAD_BALANCING.md); some names differ from the
proposals below (for example `HeaderRules`, `RateLimit.PermitLimit`, `Affinity.KeySource`, `MatchConditions`
on the endpoint, policies stored in a `policies_json` column rather than child tables).

Shared conventions for every item:

- **New persisted fields** need the three-location change in each of the two database drivers (SQLite and
  PostgreSQL) plus a guarded
  `ALTER TABLE` startup migration (see `CLAUDE.md`). They also need the matching `ApiEndpointConfig` or
  `OriginServerConfig` property, management API support, `SettingsImportService` support, a dashboard form
  field, and translations.
- **New request-time behavior** belongs in `GatewayService.DefaultRoute` or in a small policy class it calls,
  not inline.
- **Tests:** unit cases go in `Test.Shared` (for example `RoutingUnitSuites`) and integration cases in a new
  or existing suite, so all three runners pick them up.
- **Documentation:** each item updates `README.md`, `REST_API.md`, the Postman collection, and `CHANGELOG.md`.

### 1. Header policies (shipped in v6.0.0)

- Model: `HeaderPolicy { Phase (Request|Response), Action (Add|Set|Remove), Name, Value }`, held as a list per
  endpoint. Store it as a child table (`endpoint_header_policies`), like `url_rewrites`, so it can be edited
  row by row.
- A `HeaderTemplate` expander for `{client_ip}`, `{request_id}`, `{endpoint}`, `{origin}`, `{host}`,
  `{scheme}`, and `{route.<param>}`. Route parameters are already available from `RouteMatcher`.
- Apply request policies in `ProxyRequest` after blocked-header filtering. Apply response policies before
  headers are written, including on the SSE and chunked paths.
- Blocked headers always win, so a policy cannot reintroduce a hop-by-hop header.
- Today blocked headers filter only the request direction (`ShouldForwardRequestHeader`). Response headers
  are copied from the origin wholesale (`ctx.Response.Headers = resp.Headers`), including hop-by-hop headers
  such as `Connection`, and every response gains `x-sb-origin`, which reveals the origin identifier to
  clients. Add response-side hop-by-hop stripping, and make `x-sb-origin` removable (or opt-in).
- Dashboard: a "Headers" tab in the endpoint editor. Tests: add/set/remove on both phases, template expansion,
  and the interaction with blocked headers.

### 2. Per-client rate limiting (shipped in v6.0.0)

- `RateLimitPolicy { Enabled, PermitsPerWindow, WindowSeconds, Burst, KeySource (ClientIp|Header|AuthIdentity), KeyName }`
  per endpoint. Keep the existing per-origin concurrency limit unchanged; it protects origins, while this
  protects the service from clients.
- Use `System.Threading.RateLimiting` (`PartitionedRateLimiter` with `TokenBucketRateLimiter`). It is
  in-box, so no new dependency is needed. Partitions should expire when idle.
- Evaluate it after authentication, so `AuthIdentity` can use the `AuthContext`, and before origin selection.
  Send the `RateLimit-Limit`, `RateLimit-Remaining`, `RateLimit-Reset`, and `Retry-After` headers.
- Limits are per instance. Document that a cluster's effective limit is N × the configured limit; a shared
  store (Redis) can come later if users ask for it.
- Telemetry: a `switchboard_rate_limited_total{endpoint}` counter. The 429s already flow through
  `RecordRejection`.

### 3. Trusted proxies and forwarded headers (shipped in v6.0.0)

- Global `Forwarding { TrustedProxies: [CIDR], ClientIpHeader ("x-forwarded-for" | "forwarded"), SendXForwardedProto, SendXForwardedHost, SendXForwardedPort }`.
- One `ClientAddressResolver` used everywhere `ctx.Request.Source.IpAddress` is read today: sticky keys, rate
  limit keys, request history, logs, and IP filtering. It walks the `X-Forwarded-For` chain from the right,
  skipping trusted hops. Watson's `ForwardedHeaderResolver` can be reused or mirrored.
- Upstream, append to an existing `X-Forwarded-For` instead of replacing it, and add `-Proto`, `-Host`, and
  `-Port`. The default global blocked-header list currently strips the incoming `x-forwarded-for`, and
  Switchboard then sends only the direct peer address, so the client chain is lost behind any upstream
  proxy. Keep stripping it for untrusted peers, and append to it for trusted ones.
- Tests: spoofed headers from an untrusted peer are ignored; a multi-hop chain resolves correctly.

### 4. Per-endpoint CORS policy (shipped in v6.0.0)

- `CorsPolicy { Enabled, AllowedOrigins (list, supports "*"), AllowedMethods, AllowedHeaders, ExposedHeaders, AllowCredentials, MaxAgeSeconds }`
  per endpoint, with a global default.
- Rewrite `GatewayService.OptionsRoute` to match the endpoint first, then answer the preflight from its policy.
  Add `Access-Control-Allow-Origin` and `Vary: Origin` to actual responses. Reject the invalid combination of
  `*` with credentials at validation time.
- **Breaking:** the default becomes "no CORS headers". Add a one-line opt-in (`"AllowedOrigins": ["*"]`) and
  a CHANGELOG migration note.

### 5. Stable affinity hashing (shipped in v6.0.0)

- Replace `ConsistentHashPick` with weighted rendezvous (highest random weight) hashing. For each origin,
  `score = -weight / ln(h(key, origin) / 2^64)` with a stable 64-bit hash (xxHash64 or FNV-1a 64), and choose
  the highest score. This is O(n) over the tier, which is fine at gateway origin counts, needs no ring
  rebuilds, and moves only the keys of an origin that changed.
- Keep the FNV-based stability across processes.
- Add tests that assert remapping stays at or below 1/N plus a tolerance when an origin is removed, and that
  weights still hold.
- Note in the CHANGELOG that existing sticky clients are remapped once on upgrade.

### 6. Affinity key sources and cookie affinity (shipped in v6.0.0)

- Replace `StickySessionHeader` with `StickySessionKeySource (Header|Cookie|Query|RouteParameter|AuthIdentity|ClientIp)`
  and `StickySessionKeyName`. Migrate existing header values automatically.
- `AuthIdentity` uses a new optional `AuthContext.Identity` string set by the callback, or by item 7 or 11.
  Selection already runs after authentication.
- Cookie mode can optionally *issue* a cookie (`sb-affinity`) holding an HMAC-signed origin identifier, with a
  configurable name, TTL, `Secure`, `HttpOnly`, and `SameSite`. When the cookie names an available origin,
  route there directly; otherwise re-pick and reissue the cookie. This gives Traefik/YARP-style stickiness
  that is independent of hashing.
- Thread the cookie and query values into `OriginSelector.Select` through a small `AffinityContext` instead of
  adding more parameters.

### 7. Built-in API key authentication (shipped in v6.0.0)

- Endpoint `AuthMode (Callback|ApiKey|None)` and `ApiKeyHeader` (default `x-api-key`), with an optional query
  parameter.
- Validate against the existing `Credential` store, which already has users, credentials, and CRUD.
  Add an optional scope list on credentials so they can be restricted to specific endpoints.
- On success, populate the `AuthContext`, including the identity used by item 6. A configured callback still
  runs after built-in validation if present.
- Hash keys at rest if they are not already. Dashboard: a key generation and rotation UI.

### 8. Per-endpoint IP allow and deny lists (shipped in v6.0.0)

- `IpFilter { Mode (Allow|Deny), Cidrs }` per endpoint. Evaluate it right after endpoint match using the
  resolved client IP from item 3, and return 403.
- Document the existing listener-wide `Webserver.AccessControl` (Watson `AccessControlManager`) for the global
  case.
- Use `System.Net.IPNetwork` (in-box on .NET 8+) for CIDR matching.

### 9. HTTP/2, HTTP/3, and mTLS on the listener (shipped in v6.0.0)

- `Webserver` in `sb.json` is Watson's `WebserverSettings`, so `Protocols.EnableHttp2`, `EnableHttp3`,
  `Ssl.MutuallyAuthenticate`, and the related settings already take effect. The work is verification and
  surfacing:
  - integration tests that send HTTP/2 (TLS and h2c) through the proxy to an HTTP/1.1 origin, including SSE
    and chunked responses
  - a README section
  - dashboard Settings fields
  - `AltSvc` guidance for HTTP/3
- Confirm that client certificate details from mTLS can be forwarded to origins as a header (an optional
  header policy variable, `{client_cert_subject}`).

### 10. WebSocket proxying (shipped in v6.0.0)

- Watson 7.3 has server-side WebSocket support (`WebSocketSettings`, `WebserverBase.WebSocket(...)`,
  `IsWebSocketRequest`). In `DefaultRoute`, detect an upgrade request after endpoint match and authentication,
  select an origin with the normal pipeline, and connect upstream with `ClientWebSocket`. Copy the
  subprotocol, the allowed headers, and the auth context header. Then relay frames in both directions with two
  pump tasks, propagating close codes.
- Count connections against `MaxParallelRequests` (or a new `MaxWebSocketConnections`) and record
  `switchboard_websocket_connections` and the message and byte counters.
- Request history records the handshake only.
- Retries apply only to the upgrade handshake. Affinity matters here, so pair this with items 5 and 6.
- Tests: echo, binary frames, close propagation, an origin dropping the connection, and authentication
  rejection before upgrade.

### 11. JWT validation (shipped in v6.0.0)

- Endpoint `JwtPolicy { JwksUrl | SigningKey, Issuers, Audiences, RequiredClaims, ClockSkewSeconds, ForwardClaimsAsHeaders }`.
- Use `Microsoft.IdentityModel.JsonWebTokens` with a cached `ConfigurationManager` for JWKS rotation. This is
  the one new dependency on the roadmap.
- Map `sub` into `AuthContext.Identity`, which feeds items 2, 6, and 15. Return 401 with a
  `WWW-Authenticate` header on failure.

### 12. Host-based routing (shipped in v6.0.0)

- Add `Hosts` (a list of exact or `*.example.com` patterns) to the endpoint. An empty list means "any host",
  which preserves current behavior.
- `RouteMatcher.FindEndpoint` filters candidates by host before path precedence; a specific host beats a
  wildcard, which beats any.
- Normalize the host by lowercasing and stripping the port, honoring the trusted `X-Forwarded-Host` from item
  3.
- The OpenAPI generator should emit `servers` per host.

### 13. Health check enhancements (shipped in v6.0.0)

- Origin `HealthCheckExpectedStatus` (ranges, for example `200-299,301`), `HealthCheckBodyContains`,
  `HealthCheckHeaders`, `HealthCheckHost`, and `HealthCheckPort`.
- These change only `HealthCheckService`, plus `HealthCheckRecord` capturing the failure reason.

### 14. Response compression (shipped in v6.0.0)

Shipped as planned, with these details (see [POLICIES.md](../docs/POLICIES.md#compression)):

- `Compression { Enabled, Encodings (Brotli, Gzip, Deflate, in preference order), Level, MinSizeBytes,
  ContentTypes (with `type/*` and `type/*+suffix`), CompressStreaming }`, validated, cloned, imported, and in
  the OpenAPI schema.
- Chunked responses are compressed as one stream, flushed after every chunk. SSE, `HEAD`, 1xx/204/304, 206
  and `Content-Range`, `no-transform`, and already-encoded responses are never compressed.
- `Vary: Accept-Encoding` whenever the type is compressible; `Content-Length` removed; strong `ETag` weakened.
- Metrics `switchboard_compressed_responses_total`, `switchboard_compression_bytes_total` (stage original or
  compressed), and `switchboard_compression_skipped_total` (by reason), with a Compression row on the Grafana
  Traffic and Endpoints dashboard.
- Dashboard: a Compression section in the endpoint editor with an ordered encoding list, a "who gets what"
  preview for common clients and any typed `Accept-Encoding`, a BREACH reminder, and a policy badge.
- Request body decompression (2026-12-07): `Compression.DecompressRequests` (off by default) decodes gzip,
  br, and deflate bodies, or a list of them, before forwarding, without `Content-Encoding`; other codings pass
  through. Buffered bodies are decoded once before origin selection (`ProxyAttemptState.DecodedRequestBody`, so
  retries reuse them); chunked uploads are decoded as they stream (`RequestDecompressor.Streamed` wrapping the
  `ClientBodyContent` reader). The decoded size is capped by the smaller of `MaxRequestBodySize` and
  `MaxDecompressedRequestBytes` (100 MiB default) with 413; undecodable data gets 400 (`bad_content_encoding`);
  gRPC is skipped. Brotli reports bad data as `InvalidOperationException`, mapped to `InvalidDataException`;
  .NET's decoders do not detect a stream that ends early. Metric `switchboard_decompressed_requests_total`.
  Dashboard: a Request bodies group in the Compression section. Tests: `V6Unit_RequestDecompression`,
  `V6Int_RequestDecompression`. WebSockets never reach this code path.

Original notes:

- Today Switchboard passes compression through: the origin handler sets `AutomaticDecompression = None`, so an
  origin's compressed response reaches the client unchanged, and the gateway never compresses anything itself.
- Endpoint `Compression { Enabled, MinSizeBytes, ContentTypes }`, as an endpoint policy next to the others,
  off by default. Negotiate with `Accept-Encoding` (including q-values) and use in-box `BrotliStream`,
  `GZipStream`, and `DeflateStream`.
- Skip when the origin already set `Content-Encoding`, for SSE, WebSockets, gRPC (it has its own
  compression), `Range` responses, and `Cache-Control: no-transform`. For chunked responses, compress per
  stream, not per chunk.
- Fix up `Content-Length` and add `Vary: Accept-Encoding`.
- Optional: decompress gzip request bodies for origins that cannot.
- Security: compressing responses that mix secrets with attacker-controlled input over TLS is exposed to
  BREACH. Keep it opt-in per endpoint and say so in POLICIES.md.
- Telemetry: bytes before and after compression, by endpoint and encoding.

### 15. Explicit pinning rules (shipped in v6.0.0)

- `PinningRule { EndpointIdentifier, KeySource, KeyName, Values (list), OriginIdentifier, Fallback (Pool|Fail503) }`,
  stored in its own table and evaluated in `OriginSelector` as step 0, before canary.
- Covers "tenant A always goes to origin C" assignment tables. Canary bindings remain as they are for
  backward compatibility, and can later be expressed as single-value rules.
- Management API CRUD plus a dashboard grid. Index values in memory (a dictionary per endpoint) so lookup
  stays O(1).

### 16. Retry policy refinements (shipped in v6.0.0)

- Endpoint `RetryOnStatus` (a list, replacing the `RetryOn5xx` boolean with a migration), `RetryBackoffMs`
  with jitter, `RetryBudgetPercent` (a cap on retries as a share of recent requests, in the style of Envoy's
  retry budgets), and respect for upstream `Retry-After` up to a cap.
- These change the retry loop in `DefaultRoute` and telemetry only.

### 17. Custom error responses and maintenance mode (shipped in v6.0.0)

- Endpoint `Maintenance { Enabled, StatusCode (default 503), Body, RetryAfterSeconds }`, checked immediately
  after endpoint match.
- A global `ErrorTemplates` map from status code to body and content type, used everywhere `ApiErrorResponse`
  is written today.
- Dashboard: a maintenance toggle on the endpoint row.

### 18. Header and query route predicates (shipped in v6.0.0)

- Optional `Conditions` on `EndpointRoute`: header equals, regex, or present; query equals or present.
- `RouteMatcher` evaluates conditions after the pattern matches. A route with conditions outranks the same
  pattern without them.
- Needs care with route precedence documentation and the OpenAPI output.

### 19. Upstream TLS options (done in v6.0.0)

Done 2026-12-06 as origin `Connection.Tls`: `ValidateCertificate`, `TrustedCaCertificateFile` (PEM, added to the
system's roots with a custom chain build, as ACME's private-CA trust does), `ServerName`, and
`ClientCertificateFile` with `ClientKeyFile` (PEM, or PKCS#12 without a password). Applied to the cached
per-origin `SocketsHttpHandler` (part of its pool key), the health check handler, and WebSocket tunnels
(`OriginTls`). .NET's handler takes the TLS server name from the `Host` header and overrides
`SslOptions.TargetHost`, so `ServerName` is also sent as `Host`. Certificate files are cached per path and
modification time; a file that cannot be read fails the origin's requests (and is not cached, so a fixed file is
picked up), and saving an https origin validates the files. No password-protected keys, to keep secrets out of
the settings. Dashboard: an Origin TLS section. Tests: `V6Unit_OriginTls`, `V6Int_OriginTls` (a private CA,
another CA, a name mismatch rescued by `ServerName`, validation off, mutual TLS with PEM and PKCS#12 against an
`SslStream` origin, since Watson rejects client certificates the OS does not trust, HTTP/2 over TLS, and
HTTP/3 to origins and from clients).

The original plan:

- Origin `TlsVerify` (default true), `TlsCaBundle`, `TlsClientCertificate` (PFX path and password), and
  `TlsServerName`.
- Requires per-origin `HttpClient` or handler configuration. Check what RestWrapper exposes; a
  `SocketsHttpHandler` per origin, cached, may be needed.
- Health checks must use the same handler.

### 20. Traffic mirroring (deferred)

- Mapping-level `MirrorPercent` to a shadow origin. Send asynchronously after buffering the request body, with
  a capped size, and ignore the response apart from metrics.
- Never mirror streaming request bodies over the cap. Add separate telemetry so shadow failures never affect
  origin health or ejection.

### 21. DNS re-resolution (shipped in v6.0.0)

- Origin `DnsRefreshSeconds` re-resolves the host name; set `SocketsHttpHandler.PooledConnectionLifetime` so
  connections follow DNS.
- Optional `ExpandAddresses` turns one origin into N virtual instances, one per address, for health checking
  and selection. SRV support could follow.

### 22. Granular timeouts (shipped in v6.0.0)

- Endpoint or origin `ConnectTimeoutMs`, `ResponseHeadersTimeoutMs`, and `IdleTimeoutMs` (for streaming).
  Keep `TimeoutMs` as the overall cap.
- Depends on handler-level control, as in item 19. Return 504 with a distinct error code for each phase.

### 23. Automatic TLS (ACME) (done in v6.0.0)

Done 2026-12-05: an in-house ACME client (`Switchboard.Core/Acme`, RFC 8555 with ES256 JWS and external account
binding), HTTP-01 through `IAcmeChallengeProvider` (so DNS-01 can be added), a plain-HTTP challenge listener
with an HTTPS redirect, one certificate for `Acme.HostNames` plus endpoint host names, background renewal with
a hot swap of `Webserver.Ssl.SslCertificate`, a placeholder certificate until the first issuance, the account
and certificate encrypted in the new `acme_records` table, `GET /acme` and `POST /acme/renew`, two metrics, and
a dashboard settings section and status panel in all 14 locales. Tested against Pebble in Docker (issuance,
renewal, restart, a second instance adopting the stored certificate, host changes, failure, EAB, the
management API, PostgreSQL). `Docker/compose.acme.yaml` runs the same flow against Pebble with compose. Not done: DNS-01, TLS-ALPN-01, and
SNI selection. Watson
8.0.0 sent only the leaf certificate; Watson 8.0.1 added `SslCertificateChain`, which Switchboard sets from the
ACME chain, so the intermediate is sent in every handshake.

The original plan follows.

Estimate: 1.5–2 weeks with HTTP-01 only; DNS-01 adds 2–3 days per DNS provider.

- Any ACME directory URL, so Let's Encrypt (production and staging), ZeroSSL (with external account binding),
  Google Trust Services, and step-ca all work from one implementation.
- An ACME client: `Certes`, if it is still maintained, or a minimal in-house client (about 1,000 lines).
- Challenges: HTTP-01 served by Switchboard itself on port 80 (`/.well-known/acme-challenge/`) first.
  TLS-ALPN-01 and DNS-01 (one plugin per provider; needed for wildcards) are open questions.
- Certificates and the account key stored in the database, encrypted with `Management.SecretEncryptionKey`,
  so they work on SQLite and PostgreSQL and survive container replacement.
- Background renewal about 30 days before expiry, with metrics and log warnings when it fails, plus dashboard
  status and a manual "renew now".
- Requires the listener to hot-swap certificates and pick one per host name (SNI). Check whether Watson's
  `SslSettings` supports a certificate selector callback; if not, that is a Watson change first. This is the
  main risk. Depends on item 12 to know which host names to certify.
  Checked 2026-12-05 (Watson 7.3.3): there is no selector callback, but `Settings.Ssl.SslCertificate` is read
  for every new TCP and QUIC connection, so assigning a renewed certificate hot-swaps it with no Watson change.
  Without SNI selection, one certificate carrying every configured host name as a SAN (Let's Encrypt allows
  100) covers multiple hosts. HTTP-01 needs a plain listener on port 80 next to the TLS one (a second Watson
  instance that serves only `/.well-known/acme-challenge/` and redirects the rest).
- Tests: Pebble (Let's Encrypt's test ACME server) in Docker, so issue and renew run in the test suite and in
  a compose profile. Real Let's Encrypt cannot issue for localhost.

### 24. Response caching (done in v6.0.0)

Done 2026-12-05 in the server, management API, telemetry, Grafana, Docker, and dashboard (the endpoint's
Response cache policy section, the store in Settings, and a Settings panel with statistics and purging, in all 14
locales). Documented in CACHING.md, POLICIES.md (Cache, ResponseCache), and
REST_API.md (Response Cache).

- **Rules** (`Caching/HttpCacheRules`): RFC 9111 shared cache. Freshness from `s-maxage`, `max-age`,
  `Expires`, or the endpoint's `DefaultTtlSeconds`; age from `Date`, `Age`, and the round trip. Stored: `GET`
  responses with a cacheable status and a known size up to `MaxEntryBytes`. Never stored: `no-store`,
  `private`, `Set-Cookie`, `Vary: *`, streamed responses, and `Authorization` without `public`, `s-maxage`,
  or `must-revalidate`. Authenticated requests bypass unless `CacheAuthenticated`. Request `no-store`,
  `no-cache`, `max-age`, `Pragma: no-cache`, and `only-if-cached` (504) are honored.
- **Compression:** the origin's body is stored and compressed on the way out, so one entry serves every
  `Accept-Encoding` and no encoding a client did not accept is ever sent.
- **Validation:** stale entries with a validator are kept for `StaleRetentionSeconds` and revalidated with
  `If-None-Match` / `If-Modified-Since`; a `304` refreshes headers and lifetime (`REVALIDATED`). The client's
  conditionals are answered by the gateway, never forwarded on a cacheable request.
- **Keys and vary:** one vary record per URL (`{base}~`) naming the request headers (origin `Vary` plus
  `VaryHeaders`), one entry per combination of their values (`{base}#{hash}`). Key parts escape `|` and `%`, so
  purges are prefix deletes.
- **Coalescing:** concurrent misses wait behind the first (up to the response-headers timeout), then read the
  entry it stored.
- **Invalidation:** a 2xx or 3xx `POST`, `PUT`, `PATCH`, or `DELETE` deletes the URL's entries on every
  caching endpoint before its response is sent.
- **Stores:** `ResponseCache.Store` `Memory` (LRU, `MemoryMaxBytes`), `Redis` (added 2026-12-06:
  StackExchange.Redis, `SET ... PX`, `SCAN` purges per primary, fail-fast while disconnected, password masked;
  works against Redis and PepperX's RESP port), or `PepperX` (REST:
  `x-pepperx-ttl-seconds` on each write, container created on first use, prefix purge by enumeration). A
  revalidated entry is rewritten with its new lifetime rather than updated with `PUT .../object/expiry`. An
  unreachable node is a miss and a skipped write, warned at most once a minute. `GET /cache` omits entry and
  byte counts for PepperX, whose counts include expired objects.
- **Surfaces:** `X-Cache` (also in captured request history headers) and `Age`; `GET /cache` and
  `POST /cache/purge`; `switchboard_cache_*` metrics; the **Switchboard / Response Cache** Grafana dashboard.
- **Docker:** one compose file per shared store (2026-12-06, replacing the earlier `pepperx` profile):
  `compose.redis.yaml`, `compose.pepperx-ram.yaml`, `compose.pepperx-disk.yaml`, `compose.pepperx-ram-resp.yaml`,
  and `compose.pepperx-disk-resp.yaml`, each with its settings in `Docker/cache/<name>/` (PepperX v0.2.0, Redis
  8.12.1, `allkeys-lru`, ports on 127.0.0.1). Switchboard reaches it at `http://pepperx:8000`. PepperX sends OTLP to
  the shared collector, which now forwards OTLP logs to Loki (dropping Switchboard's copy, which arrives from its
  log files), and PepperX's dashboards are provisioned in Grafana's **PepperX** folder. PepperX v0.1.3 exported
  no OTLP log records; v0.1.4 fixed that, verified in the shared Loki.
- **Tests:** `V6CacheSuites`: rules, memory and PepperX stores (fake handler), 17 gateway integration cases
  through `CacheTestOrigin`, and the management API. Checked live against a PepperX v0.1.4 node. Since
  2026-12-06, `V6Int_CacheStores` runs live in Docker against Redis 8.12.1 and PepperX v0.2.0 in Memory and
  Durable mode (REST, and RESP through the Redis store): store contract, gateway, two instances sharing a
  store, PepperX restarts (Memory loses entries, Durable keeps them), a full Memory node under `noeviction` and
  `allkeys-lru`, and an unresponsive Redis. Also verified end to end with each compose file. Documented in
  CACHING.md.
- **Stale serving (2026-12-06):** `StaleWhileRevalidateSeconds` and `StaleIfErrorSeconds` on the policy, and the
  origin's `stale-while-revalidate` and `stale-if-error` directives (which take precedence), never for
  `must-revalidate`, `proxy-revalidate`, or `no-cache`. stale-while-revalidate answers from the entry and then
  refreshes it on the same request (one refresh per entry per instance, not cancelled by the client leaving);
  stale-if-error replaces no origin, connection failures, timeouts, and 500/502/503/504. `X-Cache: STALE`, a
  `stale` statistic and metric result, and entries kept for their stale windows. Tests: `V6Unit_CacheStale`,
  `V6Int_CacheStale`.
- **Not done:** a per-instance memory tier kept coherent through PepperX change notifications; caching of
  range requests.

### 25. gRPC proxying (done in v6.0.0)

Done 2026-12-05 for unary and server-streaming calls. Detection, not configuration: HTTP/2 or HTTP/3 with
`Content-Type: application/grpc` (`GrpcProtocol`). Replies stream as they arrive (a gRPC response always takes
the streaming path, whatever Content-Length the origin claims), origin trailers and Trailers-Only responses are
relayed (`RelayTrailers`), `TE: trailers` is sent to the origin when the client sent it, gateway errors become
Trailers-Only responses with the spec's HTTP-to-gRPC status mapping, and compression always skips gRPC (reason
`grpc`). Tests: `V6Unit_Grpc`, `V6Int_Grpc` (a real Grpc.Net.Client with byte marshallers, a hand-framed Watson
h2c origin: unary, 1 MiB message, server streaming with per-message latency, origin statuses, Trailers-Only,
no-origin, maintenance, auth, unknown route, compression, no Content-Length on HTTP/2).

**Client-streaming and bidirectional calls: done 2026-12-05 with Watson 8.0.0.** Watson 7.3.3 dispatched an
HTTP/2 request only at END_STREAM. Watson 8.0.0 adds `Protocols.StreamRequestBodies`, which Switchboard always
turns on: gRPC request bodies go to the origin through `ClientBodyContent` over `Request.ReadChunk` as they
arrive (HttpClient's HTTP/2 is full duplex), and `GatewayService.BufferRequestBodyAsync`, called from the
pre-routing hook and `OptionsRoute`, reads every other HTTP/2 and HTTP/3 body in full first, so policies,
capture, retries, and the management API are unchanged. Tests: `V6Int_Grpc.ClientStreaming` (each message
reaches the origin within 200 ms of being sent), `V6Int_Grpc.Bidirectional` (each reply arrives before the next
message is sent), and `V6Int_Tls_Http2.Http2LargePostBody` (a 200 KB HTTP/2 POST, larger than the initial
flow-control window, is buffered and relayed whole). Endpoint `MaxRequestBodySize` is enforced on streamed bodies
(gRPC and HTTP/1.1 chunked) as they arrive, ending a gRPC call with `RESOURCE_EXHAUSTED` (2026-12-06,
`V6Int_StreamedBodyLimit`). Not done: request trailers from the client are not forwarded (.NET's `HttpClient`
cannot send request trailers).

**Watson HTTP/2 content-length bug (found here, fixed in Watson 8.0.0).** `Http2Response` wrote
`content-length` (0 by default) on chunked responses, so a streamed HTTP/2 response was malformed (curl: error
16). Switchboard's workaround (server-sent events mode for streamed HTTP/2 responses) was removed with the
upgrade.

Grpcurl against the Docker stack has not been done.

The original plan:

- Requires HTTP/2 end to end, bodies streamed in both directions without buffering, and trailers passed
  through (`grpc-status`, `grpc-message`). The current RestWrapper path is HTTP/1.1 and request/response
  oriented, so this needs a dedicated `HttpClient` streaming path with `HttpVersion.Version20` and
  `HttpVersionPolicy.RequestVersionExact`. Watson already exposes request and response trailers.
- A gRPC mode on the endpoint (or detection by `content-type: application/grpc`) that turns off body capture,
  body size limits, and anything else that reads the whole body.
- Gateway errors (rate limit, authentication, circuit breaker, timeouts) map to gRPC status codes, sent as
  trailers on a 200 response, because gRPC clients do not read HTTP error statuses.
- Validation: a small gRPC test service (Grpc.AspNetCore) in the test suite covering unary, server streaming,
  client streaming, and bidirectional calls, plus cancellation, deadlines, large messages, and a check that
  request history does not hold the stream open. Then `grpcurl` against the Docker stack.
- Depends on items 9 and 26.

### 26. Protocol preservation to origins (done in v6.0.0)

Done 2026-12-05. The proxy path uses `HttpClient` directly. Origin `Connection.Protocol` (`Http11` default,
`Http2`, `Http3`, `MatchClient`) and `ProtocolFallback` (default true) pick the version through
`OriginProtocolSelector`: HTTP/2 over https negotiates with ALPN, over http uses prior-knowledge h2c (always
exact), `MatchClient` follows the client over https and stays on 1.1 over http. Validation rejects `Http3` on an
http origin. Health checks use the same version; `switchboard_origin_requests_total` has a `protocol` label and
the proxy span `network.protocol.version`. The SSE path no longer forces HTTP/1.1. Dashboard: Protocol and
fallback in the origin's Connection settings. Tests: `V6Unit_OriginProtocol`, `V6Int_OriginProtocol` (a Watson
origin speaking HTTP/1.1 and h2c reports the version it received). On 2026-12-06 the image gained libmsquic, and
`V6Int_OriginTls` covers HTTP/2 over TLS and HTTP/3 to origins and HTTP/3 from clients (the HTTP/3 cases are
skipped where QUIC is unavailable, such as macOS; they pass on Linux with libmsquic).

The original plan:

- Today clients can use HTTP/2 or HTTP/3 (item 9), but Switchboard always talks HTTP/1.1 to origins:
  RestWrapper pins the request version (`_HttpRequestMessage.Version = new Version(1, 1)` in
  `RestRequest.cs`).
- Add a protocol version setting to RestWrapper (a small change, since it is ours), or use `HttpClient`
  directly on the proxy path. The origin handlers are already per-origin `SocketsHttpHandler`s
  (`OriginHttpClientCache`), which speak HTTP/2 and HTTP/3.
- Origin `Protocol (Http11 | Http2 | Http3 | MatchClient)` with a version policy (`RequestVersionOrLower` to
  fall back, `RequestVersionExact` to fail), plus h2c (HTTP/2 without TLS) for internal origins.
- Remove HTTP/1.1 assumptions: the SSE path forces `HTTP/1.1` on the response, the HTTP/1.0 block compares
  version strings, and HTTP/2 forbids hop-by-hop headers (`Connection`, `Transfer-Encoding`, `Keep-Alive`,
  `Upgrade`), so header filtering needs per-protocol rules.
- HTTP/3 needs TLS and the native QUIC library (libmsquic) in the Docker image, UDP published in compose, and
  `Alt-Svc` advertised (Watson builds it).
- Health checks use the origin's protocol setting.
- Tests: a Kestrel test origin serving HTTP/1.1, HTTP/2, h2c, and HTTP/3, asserting the version the origin
  actually received for each client and origin combination, and the fallback behavior.
- Telemetry: a protocol label on origin request metrics.
