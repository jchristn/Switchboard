# Switchboard Roadmap (v6.x)

Status: **updated for v6.0.0**. Drafted 2026-12-04 against the `feature/v6.0.0` branch. Items 1–13, 15–18,
21, and 22 shipped in v6.0.0 (see the [change log](CHANGELOG.md) and [POLICIES.md](POLICIES.md)). Items 14,
19, 20, 23, 24, and 25 remain future work.

This roadmap compares Switchboard with current reverse proxies, load balancers, and API gateways (NGINX,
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
| HTTP/2 and HTTP/3 to clients | ✅ v6.0.0 (HTTP/2 tested; HTTP/3 configuration only) | ✅ | ✅ | ✅ | ✅ | ◐ HTTP/2 only | ✅ | ✅ |
| gRPC | — | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Response compression | — | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Response caching | — | ✅ | — | ◐ | ◐ | ◐ | ◐ | ◐ |
| Traffic mirroring | — | ✅ | ✅ | ✅ | ◐ | ◐ | ◐ | — |
| Automatic TLS certificates (ACME) | — | — | ✅ | — | — | — | — | ✅ |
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
> [LOAD_BALANCING.md](LOAD_BALANCING.md#sticky-sessions).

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
identity), on stability (range mapping instead of consistent hashing), and on explicit assignment. Roadmap
items 4, 5, and 15 close these gaps.

## 3. Proposed roadmap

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
| 9 | HTTP/2, HTTP/3, and mTLS on the listener | Document, test, and expose in the dashboard the Watson protocol and TLS settings that already pass through `sb.json` | 8 | 7 | **15** | ✅ v6.0.0 (documented) |
| 10 | WebSocket proxying | Upgrade-aware routing with bidirectional frame relay to the chosen origin, governed by the same selection pipeline | 5 | 9 | **14** | ✅ v6.0.0 |
| 11 | JWT validation | Validate bearer JWTs per endpoint (JWKS URL or static key, issuer, audience, required claims) and forward claims to origins | 5 | 9 | **14** | ✅ v6.0.0 |
| 12 | Host-based routing | Let an endpoint match on host name (exact or wildcard) in addition to path, so one Switchboard can front several domains | 6 | 8 | **14** | ✅ v6.0.0 |
| 13 | Health check enhancements | Configurable expected status codes, response body match, custom headers or Host, and a separate health check port | 8 | 6 | **14** | ✅ v6.0.0 |
| 14 | Response compression | gzip and Brotli for compressible content types, with size thresholds; disabled for SSE and already-encoded responses | 7 | 6 | **13** | Future |
| 15 | Explicit pinning rules | Per-endpoint table mapping key values (user, tenant) to origins, with a fallback policy; generalizes canary bindings | 7 | 6 | **13** | ✅ v6.0.0 |
| 16 | Retry policy refinements | Retry on a configurable status list, exponential backoff with jitter, a per-endpoint retry budget, and respect for `Retry-After` | 8 | 5 | **13** | ✅ v6.0.0 |
| 17 | Custom error responses and maintenance mode | Per-endpoint maintenance flag and templated JSON or HTML bodies for gateway errors (401, 429, 502, 503, 504) | 8 | 5 | **13** | ✅ v6.0.0 |
| 18 | Header and query route predicates | Route-level match conditions on headers and query parameters, beyond canary bindings | 5 | 7 | **12** | ✅ v6.0.0 |
| 19 | Upstream TLS options | Per-origin certificate validation toggle, custom CA, client certificate (mTLS to the origin), and SNI override | 6 | 6 | **12** | Future |
| 20 | Traffic mirroring | Copy a percentage of requests to a shadow origin and discard its responses | 5 | 6 | **11** | Future |
| 21 | DNS re-resolution | Re-resolve origin host names on a TTL and optionally expand A/AAAA or SRV records into origin instances | 5 | 6 | **11** | ✅ v6.0.0 (re-resolution; address expansion and SRV not done) |
| 22 | Granular timeouts | Separate connect, first-byte, and idle timeouts per endpoint or origin, in place of the single `TimeoutMs` | 6 | 5 | **11** | ✅ v6.0.0 |
| 23 | Automatic TLS (ACME) | Obtain and renew Let's Encrypt certificates for configured host names | 3 | 7 | **10** | Future |
| 24 | Response caching | In-memory caching of GET responses that honors `Cache-Control`, with per-endpoint opt-in and a purge API | 4 | 6 | **10** | Future |
| 25 | gRPC proxying | HTTP/2 end-to-end proxying with trailers, for gRPC origins | 3 | 6 | **9** | Future |

### v6.0.0 outcome

v6.0.0 shipped the core set (items 1–9), the stretch item (10), and most of the rest: JWT validation (11),
host routing (12), health check enhancements (13), pinning rules (15), retry refinements (16), error
templates and maintenance mode (17), header, query, and cookie predicates (18), DNS re-resolution through
pooled connection lifetimes (21), and granular timeouts (22). The README's "What It Doesn't Do" section was
rewritten.

Still open for v6.x and later:

- **14. Response compression**
- **19. Upstream TLS options** (custom CA, client certificates to origins, SNI override)
- **20. Traffic mirroring**
- **23. Automatic TLS (ACME)**
- **24. Response caching**
- **25. gRPC proxying** (needs HTTP/2 to origins)
- From item 21: expanding one origin into per-address instances and SRV records
- From item 9: forwarding client certificate details from mTLS to origins

## 4. Implementation notes

These are the notes written before implementation. For shipped items, the behavior that actually shipped is
documented in [POLICIES.md](POLICIES.md) and [LOAD_BALANCING.md](LOAD_BALANCING.md); some names differ from the
proposals below (for example `HeaderRules`, `RateLimit.PermitLimit`, `Affinity.KeySource`, `MatchConditions`
on the endpoint, policies stored in a `policies_json` column rather than child tables).

Shared conventions for every item:

- **New persisted fields** need the three-location change in each of the four database drivers plus a guarded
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

### 14. Response compression (future)

- Endpoint `Compression { Enabled, MinSizeBytes, ContentTypes }`. Negotiate with `Accept-Encoding` and use
  in-box `BrotliStream` and `GZipStream`.
- Skip when the origin already set `Content-Encoding`, for SSE, and for `Range` responses. For chunked
  responses, compress per stream, not per chunk.
- Fix up `Content-Length` and add `Vary: Accept-Encoding`.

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

### 19. Upstream TLS options (future)

- Origin `TlsVerify` (default true), `TlsCaBundle`, `TlsClientCertificate` (PFX path and password), and
  `TlsServerName`.
- Requires per-origin `HttpClient` or handler configuration. Check what RestWrapper exposes; a
  `SocketsHttpHandler` per origin, cached, may be needed.
- Health checks must use the same handler.

### 20. Traffic mirroring (future)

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

### 23. Automatic TLS (ACME) (future)

- An ACME client (for example `Certes`) with the HTTP-01 challenge served by Switchboard itself, certificate
  storage in the database, and renewal in the background.
- Requires the listener to hot-swap certificates. Check whether Watson's `SslSettings` supports a certificate
  selector callback; if not, that is a Watson change first. Depends on item 12 to know which host names to
  certify.

### 24. Response caching (future)

- Endpoint `Cache { Enabled, MaxEntryBytes, MaxTotalBytes, DefaultTtlSeconds, VaryHeaders }`. Use a
  `MemoryCache`-backed store that honors `Cache-Control`, `Expires`, `ETag`, and `Vary`, and answers
  conditional requests.
- Bypass for authenticated requests unless explicitly enabled. Add a management API purge by endpoint or
  prefix, and record cache status in a header and in request history.

### 25. gRPC proxying (future)

- Requires HTTP/2 to the origin, trailer propagation, and no buffering. The current RestWrapper path is
  HTTP/1.1 and request/response oriented, so this needs a dedicated `HttpClient` streaming path with
  `HttpVersion.Version20` and `HttpVersionPolicy.RequestVersionExact`.
- Depends on item 9. Best attempted after WebSockets, which builds similar streaming infrastructure.
