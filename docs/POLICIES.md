# Switchboard Policy Reference

This is the complete reference for the request policies added in Switchboard v6.0.0 and extended in v7.0.0
(shared rate limits, learned affinity, affinity during a drain, and request history controls) and v7.1.0 (the
`Hooks` policy for applications that embed Switchboard) and v7.2.0 (learned affinity across replicas, response mode
rules, larger inspection limits with a buffer budget, and dot segments in paths): what each one does,
every field with its default and range, the order in which they run, and the status codes they produce.
For load-balancing behavior (modes, weights, tiers, sticky sessions, pinning, retries) see
[LOAD_BALANCING.md](LOAD_BALANCING.md). For the management API shapes see [REST_API.md](REST_API.md).

## Table of Contents

- [Where policies live](#where-policies-live)
- [Request evaluation order](#request-evaluation-order)
- [Status codes Switchboard generates](#status-codes-switchboard-generates)
- [Template variables](#template-variables)
- [Request key sources](#request-key-sources)
- [Global settings](#global-settings)
  - [Forwarding (trusted proxies)](#forwarding-trusted-proxies)
  - [Cors (global default)](#cors-global-default)
  - [ErrorResponses](#errorresponses)
  - [AffinityCookieSecret](#affinitycookiesecret)
  - [ResponseCache (store)](#responsecache-store)
  - [SharedState (store)](#sharedstate-store)
- [Endpoint policies](#endpoint-policies)
  - [Hosts](#hosts)
  - [MatchConditions](#matchconditions)
  - [Match](#match)
  - [HeaderRules](#headerrules)
  - [RateLimit](#ratelimit)
  - [Cors](#cors)
  - [Affinity](#affinity)
  - [Authentication](#authentication)
  - [IpFilter](#ipfilter)
  - [Maintenance](#maintenance)
  - [RetryPolicy](#retrypolicy)
  - [Timeouts](#timeouts)
  - [Compression](#compression)
  - [Cache](#cache)
  - [PinningRules](#pinningrules)
  - [History](#history)
  - [Hooks](#hooks)
  - [LoadBalancingKey](#loadbalancingkey)
  - [Action, Respond, and Redirect](#action-respond-and-redirect)
  - [ResponseRules](#responserules)
- [Origin policies](#origin-policies)
  - [HealthCheckRules](#healthcheckrules)
  - [Connection](#connection)
    - [Connection.Srv](#connectionsrv)
- [Credential API key scoping](#credential-api-key-scoping)
- [Origin Host header and PreserveHost](#origin-host-header-and-preservehost)
- [Dot segments in paths: PreservePathDotSegments](#dot-segments-in-paths-preservepathdotsegments)
- [WebSocket proxying](#websocket-proxying)
- [gRPC proxying](#grpc-proxying)
- [Listener protocols: HTTP/2, HTTP/3, and mTLS](#listener-protocols-http2-http3-and-mtls)
- [Listener certificates: Certificates](#listener-certificates-certificates)
- [Response headers Switchboard adds or removes](#response-headers-switchboard-adds-or-removes)
- [Validation](#validation)
- [Metrics](#metrics)
- [Complete example](#complete-example)

---

## Where policies live

| Scope | Object | Fields |
|---|---|---|
| Global | `SwitchboardSettings` (top level of `sb.json`, `PUT /settings`) | `Forwarding`, `Cors`, `ErrorResponses`, `AffinityCookieSecret`, `ResponseCache`, `SharedState`, `RequestHistory`, `HookBuffers`, `Certificates` |
| Endpoint | `ApiEndpoint` in `sb.json`, `ApiEndpointConfig` in the management API | `Hosts`, `MatchConditions`, `Match`, `HeaderRules`, `RateLimit`, `Cors`, `Affinity`, `Authentication`, `IpFilter`, `Maintenance`, `RetryPolicy`, `Timeouts`, `Compression`, `Cache`, `PinningRules`, `History`, `Hooks`, `LoadBalancingKey`, `Action`, `Respond`, `Redirect`, `ResponseRules` |
| Origin | `OriginServer` in `sb.json`, `OriginServerConfig` in the management API | `HealthCheckRules`, `Connection` |
| Credential | `Credential` in the management API | `ApiKeyEndpoints` |

Field names are identical in `sb.json` and in the management API, and all are PascalCase. Enum values
are strings (`"Header"`, `"Allow"`, `"Request"`). Every policy object is optional: an omitted object takes the
defaults listed below, which reproduce v5 behavior except where the [breaking changes](../CHANGELOG.md) say
otherwise. Endpoint `Cors`, `History`, `Match`, `Respond`, and `Redirect` are nullable: `null` (or omitted) means "use the default"
or "not set".

In the database, endpoint and origin policies are stored as one JSON document in a `policies_json` column on
`api_endpoints` and `origin_servers`, and credential scopes in `api_key_endpoints` on `credentials`. The
columns are added by idempotent startup migrations on SQLite and PostgreSQL.

Numeric fields are clamped into their documented range rather than rejected. Structural problems (an invalid
CIDR, an unknown template variable, a regex that does not compile) are rejected by the management API with
`400` and logged as warnings when loaded from `sb.json` or the database. See [Validation](#validation).

Policy changes made through the management API or the dashboard apply on the next request; no restart is
needed. Global `Forwarding`, `Cors`, `ErrorResponses`, and `AffinityCookieSecret` are also hot-applied by
`PUT /settings`.

---

## Request evaluation order

Every gateway request goes through these steps in order. The first step that produces a response ends the
request. Before step 1, each HTTP listener answers liveness (`/_sb/health`), readiness (`/_sb/ready`), and,
when ACME is enabled, HTTP-01 challenges on listeners without TLS; those requests never reach an endpoint.
`/favicon.ico` is always answered with a built-in icon, and `GET`/`HEAD /` with the built-in homepage when no endpoint
serves it.

| # | Step | Result when it stops the request |
|---|---|---|
| 1 | Resolve the client IP, scheme, host, and port ([Forwarding](#forwarding-trusted-proxies)) | |
| 2 | `OPTIONS` handling: CORS preflight from the effective [Cors](#cors) policy | `204` |
| 3 | Endpoint match, among endpoints bound to the listener that received the request (an endpoint with no `Listeners` serves every HTTP listener): [Hosts](#hosts) tier, then [MatchConditions](#matchconditions) and [Match](#match), then path and method. With `Callbacks.DecideUnmatchedRequests`, a request that matches nothing goes to the [decision hook](#hooks) first | `400` `BadRequest` when nothing matches, or the hook's answer |
| 4 | [IpFilter](#ipfilter) | `403` `Forbidden` |
| 5 | [Maintenance](#maintenance) | `503` (or the configured status) |
| 6 | `BlockHttp10` | `505` `UnsupportedHttpVersion` |
| 7 | [Authentication](#authentication), on routes in the endpoint's `Authenticated` group only: API key, JWT, Basic, then forward authentication | `401` `AuthenticationFailed` or `TokenExpired`; `403` `Forbidden` with `LegacyDenialStatus` `DistinguishForbidden`; with `ForwardAuth`, the service's own answer, `503` `ServiceUnavailable`, or `504` `GatewayTimeout` |
| 7a | [Decision hook](#hooks), on every route of an endpoint whose `Hooks.DecisionHandler` names a key (v7.1.0). With `Hooks.DecisionBodyLimitBytes`, the request body is read first, and decoded when `Compression.DecompressRequests` applies ([Request bodies in the hook](#request-bodies-in-the-hook)) | The hook's own answer (`Respond`), `500` `InternalError`, `503` `ServiceUnavailable`, or `504` `GatewayTimeout`; for a body read for the hook, `400` `BadRequest` or `413` `TooLarge` from decoding |
| 8 | [RateLimit](#ratelimit) | `429` `SlowDown` |
| 9 | `MaxRequestBodySize` | `413` `TooLarge` |
| 9a | [Endpoint action](#action-respond-and-redirect) `Respond` or `Redirect` (v7.4.0): the endpoint answers by itself, decorated as in step 16 and compressed as in step 17 | The configured answer; `500` `InternalError` for a redirect location that cannot be built |
| 9b | Request decompression, when `Compression.DecompressRequests` applies | `400` `BadRequest`, `413` `TooLarge` |
| 9c | [Request body filter](#request-body-filters) on a body already in memory, when the decision set `RequestBodyFilterMode` (v7.3.0) | The filter's rejection, `500` `InternalError`, `503` `ServiceUnavailable` (hook buffer budget), `504` `GatewayTimeout`, or `413` `TooLarge` (`Transform` output) |
| 10 | Read and verify the [affinity cookie](#affinity) | |
| 11 | WebSocket upgrade: tunnel to an origin ([WebSocket proxying](#websocket-proxying)), message by message through the interceptor when `Hooks.WebSocketInterceptor` names one | `503` `ServiceUnavailable` when no interceptor is registered under the key |
| 11a | [Cache](#cache) lookup (`GET` and `HEAD`): a fresh entry is sent from the cache, decorated as in step 16 and compressed as in step 17. Skipped, along with the store after step 15, when the decision asks for a [response transform](#response-transforms) | `504` `GatewayTimeout` for `only-if-cached` when nothing is cached |
| 12 | Origin selection: [PinningRules](#pinningrules), [learned affinity](#learned-affinity), canary, availability (draining origins keep their pins until `Affinity.DrainTimeoutMs`), priority tier, affinity cookie, sticky (rendezvous) hash, load-balancing mode | `503` `ServiceUnavailable` when a `Reject` pinning rule's origin is unavailable, and, with `Retry-After: 1`, when the learned affinity store is unavailable under `LearnedOnStoreFailure` `Reject503` |
| 13 | Per-origin concurrency limit (`RateLimitRequestsThreshold`) | `429` `SlowDown` |
| 14 | Build the forwarded request: the path and query (`RewriteUrls`, then the decision's `RewritePath` and `RewriteQuery`), forwarding headers, API key stripping, `Authorization` stripping after Basic, JWT claim headers, forward authentication headers (client copies removed, the service's values set), request-phase [HeaderRules](#headerrules), the decision's `RemoveHeaders` and `SetHeaders` (blocked headers still win), and the `Host` header (the origin's, the client's with `PreserveHost`, or a `Host` header rule; see [Origin Host header and PreserveHost](#origin-host-header-and-preservehost)) | |
| 15 | Proxy, with [Timeouts](#timeouts) and the [RetryPolicy](#retrypolicy) retry loop; when the origin's response headers arrive, the value of `Affinity.LearnFromResponseHeader` is recorded for that origin. A streamed body passes through the [request body filter](#request-body-filters) as it is sent (v7.3.0) | `504` `GatewayTimeout` (timeout) or `502` `BadGateway` (no origin answered); the filter's rejection or `500` `InternalError`, with the upstream request aborted and not retried |
| 15a | [ResponseRules](#responserules) (v7.4.0), on the final origin response (after retries, failover, and stale-if-error; not gRPC): the first matching rule replaces it before any body byte, or forwards the request once to another origin | The rule's answer; `502` `BadGateway` when a forward fails, `504` `GatewayTimeout` when it times out |
| 15b | [Response transform](#response-transforms), when the decision set `ResponseMode` (v7.1.0): hop-by-hop headers are stripped, then `TransformResponse` sees the final origin response (never one that is retried); `EventStream` hands each server-sent event to `TransformEvent` while the body is relayed | `500` `InternalError` or `504` `GatewayTimeout` when the transform fails, `502` `BadGateway` for a response it cannot buffer under `Fail502` or an event over the limit; once bytes were sent, a failing event stream is closed |
| 16 | Decorate the response: strip hop-by-hop headers, add `x-sb-origin-id` and `x-sb-request-id`, CORS headers, `RateLimit-*` headers, affinity `Set-Cookie`, then response-phase [HeaderRules](#headerrules) | |
| 17 | [Compression](#compression) of the response body, when the client accepts it | |
| 18 | Write request history as the endpoint's [History](#history) policy allows (`SampleRate`, with errors kept by default) | |
| 19 | Queue the request's summary for `Callbacks.RequestCompleted` when the embedding application assigned one (v7.1.0); the callback runs later, off the request path. Every request from step 3 on gets one, including CORS preflights answered in step 2 and WebSocket upgrades once the tunnel closes ([EMBEDDING.md](EMBEDDING.md#completion-callbacks)) | |

Consequences worth knowing:

- IP filtering and maintenance run before authentication, so a blocked or paused endpoint never reaches
  your auth callback or JWKS server.
- Rate limiting runs after authentication, so `AuthIdentity` keys are available and failed logins do not
  consume tokens. A rejected login is not rate limited by the endpoint policy.
- The decision hook runs after authentication and before rate limiting, so an `Identity` it returns is the key
  for `AuthIdentity` rate limits, sticky affinity, and pinning rules. A request the hook answers never counts
  against the rate limit.
- A body read for the decision hook is read before rate limiting, and a compressed one is decoded there too, so
  decoding errors (`400`, `413`) come before step 8 on those requests. The `MaxRequestBodySize` check stays at
  step 9, but the hook never reads a body whose declared length is over it.
- Every response Switchboard generates (steps 3 to 15b) carries `x-sb-request-id`, the CORS headers of the
  effective policy, and the endpoint's response-phase header rules, and its body can be replaced by an
  [ErrorResponses](#errorresponses) template.
- A response transform runs before step 16, so it cannot remove `x-sb-*`, CORS, `RateLimit-*`, or the affinity
  cookie, and response header rules and compression apply to what it returns. Learned affinity reads the
  origin's header before the transform can hide it. Responses Switchboard generates, `Respond` answers, and
  cache hits never reach a transform.

---

## Status codes Switchboard generates

| Status | `Error` code | Produced by |
|---|---|---|
| 400 | `BadRequest` | No endpoint matched the request; WebSocket upgrade over HTTP/2 or HTTP/3; a compressed request body that cannot be decoded |
| 401 | `AuthenticationFailed` | Built-in API key, JWT, or Basic authentication failed, or the auth callback denied both authentication and authorization (see [EMBEDDING.md](EMBEDDING.md#telling-401-from-403-in-the-legacy-callback)) |
| 401 | `TokenExpired` | The JWT was well formed and correctly signed but expired |
| 403 | `Forbidden` | The endpoint's IP filter rejected the client; the auth callback authenticated the caller but denied authorization, with `Callbacks.LegacyDenialStatus` set to `DistinguishForbidden` |
| 404 | `NotFound` | A management API or OpenAPI path requested on a gateway port, when no endpoint matches; the description names the management port |
| 413 | `TooLarge` | Request body larger than the endpoint's `MaxRequestBodySize` (a 64-bit value; `0` for no limit): a declared `Content-Length` is checked up front; a body with none (HTTP/1.1 chunked, gRPC) is counted as it streams and stopped when it passes the limit, before the excess reaches the origin; a decoded body over the limit |
| 429 | `SlowDown` | Endpoint rate limit exhausted, or the selected origin's concurrency threshold reached |
| 500 | `InternalError` | The [decision hook](#hooks) threw, returned nothing, or returned a decision that failed validation (including one that asks for a response transform the application has not assigned); a [response transform](#response-transforms) threw or left an invalid response or event before the response started; a redirect location that cannot be built; a request body filter failed |
| 502 | `BadGateway` | No origin was available, or every attempt failed without a timeout; a response a transform needed in memory had no length or was over its limit under `OnUnbufferableResponse` `Fail502`, or a server-sent event was over the limit before the response started; a response rule's forward failed |
| 503 | `ServiceUnavailable` | Endpoint in maintenance (status configurable), a `Reject` pinning rule's origin is unavailable, the endpoint names a decision handler the process has not registered, the forward authentication service cannot be reached, the learned affinity store is unavailable under `Reject503`, no WebSocket interceptor is registered under the key, or the hook buffer budget is used up |
| 504 | `GatewayTimeout` | The last attempt timed out connecting or waiting for response headers; a `Cache-Control: only-if-cached` request whose response is not cached; the decision hook, or a response transform before the response started, passed its timeout; the forward authentication service did not answer within `TimeoutMs` |
| 505 | `UnsupportedHttpVersion` | HTTP/1.0 request on an endpoint with `BlockHttp10` |

A decision hook can also answer with any status from 200 to 599 and a body of its own, and a forward
authentication denial is relayed with the service's status and body. Those answers are not error responses, so
`ErrorResponses` templates do not replace them.

The default body is the standard error JSON:

```json
{
  "Error": "Forbidden",
  "Message": "Your request was rejected by an access policy.",
  "StatusCode": 403,
  "Description": "Your address is not permitted to access this endpoint"
}
```

Responses relayed from origins are never rewritten, except by a [response transform](#response-transforms) the
embedding application registers, or a [script](SCRIPTING.md).

---

## Template variables

Header rule values, maintenance bodies, and error templates are expanded with these variables. Names are
case-insensitive. A variable with no value expands to an empty string; an unknown variable is left as is
at runtime, but the management API rejects it with `400`. Only brace pairs that look like a variable name are
treated as variables, so literal JSON such as `{ "status": "maintenance" }` in a body is fine.

| Variable | Value |
|---|---|
| `{client_ip}` | Resolved client IP (honors trusted proxies) |
| `{peer_ip}` | Address of the directly connected peer |
| `{request_id}` | The request's `x-sb-request-id` |
| `{host}` | Client-facing host (honors trusted `X-Forwarded-Host` / `Forwarded host=`) |
| `{scheme}` | Client-facing scheme (`http` or `https`) |
| `{method}` | Request method |
| `{path}` | Request path without the query string |
| `{endpoint}` | Matched endpoint identifier |
| `{origin}` | Selected origin identifier (empty before an origin is chosen) |
| `{identity}` | Authenticated identity (`AuthContext.Identity`) |
| `{timestamp}` | Current UTC time, ISO 8601 (`2026-12-04T10:30:00.000Z`) |
| `{header:Name}` | A request header |
| `{query:name}` | A query-string parameter |
| `{cookie:name}` | A request cookie |
| `{route:name}` or `{route.name}` | A route parameter, for example `tenant` in `/t/{tenant}/{*rest}` |

Error templates add four more:

| Variable | Value |
|---|---|
| `{status}` | Status code |
| `{error}` | Error code, for example `SlowDown` |
| `{message}` | Standard message for the error code |
| `{description}` | Request-specific detail, for example `Rate limit exceeded; retry after 3 second(s)` |

In header values, carriage returns and line feeds are removed from expanded values, so a client cannot inject
headers. In an error template whose `ContentType` contains `json`, expanded values are JSON-escaped (for
example `"` becomes `\"`), so place variables inside JSON string quotes: `"requestId": "{request_id}"`.

---

## Request key sources

Rate limiting, affinity, pinning rules, and hash load balancing ([LoadBalancingKey](#loadbalancingkey)) read a
per-request key from a `KeySource` (`RequestKeySourceEnum`) and, for named sources, a `KeyName`.

| `KeySource` | Key | `KeyName` |
|---|---|---|
| `ClientIp` | Resolved client IP | ignored |
| `Header` | Value of the request header | header name (required) |
| `Cookie` | Value of the request cookie | cookie name (required) |
| `Query` | Value of the query-string parameter | parameter name (required) |
| `RouteParameter` | Value of the route parameter | parameter name (required) |
| `AuthIdentity` | `AuthContext.Identity` from built-in authentication (API key, JWT, Basic, forward authentication), the auth callback, or the decision hook | ignored |
| `Global` | One shared key for every request | ignored; rate limiting only |
| `Path` (7.4.0) | The request path without the query string, as the client sent it (before `RewriteUrls` and hook rewrites) | ignored |

For rate limiting, and for affinity with a `KeySource`, a source that yields no value (missing header, unauthenticated request)
falls back to the client IP. A pinning rule whose source yields no value simply does not match. A `Hash`
endpoint whose key source yields no value uses its `LoadBalancingKey.Fallback` mode instead.

---

## Global settings

### Forwarding (trusted proxies)

How Switchboard identifies the real client behind other proxies, and which forwarding headers it sends
upstream. The resolved client IP is used by IP filtering, rate limiting, sticky sessions, the
`{client_ip}` variable, request history, and logs.

| Field | Type | Default | Description |
|---|---|---|---|
| `TrustedProxies` | string[] | `[]` | CIDR ranges or addresses of proxies whose forwarding headers are trusted. Empty trusts nobody: the client IP is the connected peer |
| `TrustXForwardedHeaders` | bool | `true` | Read `X-Forwarded-For`, `-Proto`, `-Host`, and `-Port` from trusted peers |
| `TrustForwardedHeader` | bool | `true` | Read RFC 7239 `Forwarded` from trusted peers. When both forms are present, `Forwarded` wins |
| `SendXForwardedFor` | bool | `true` | Send `X-Forwarded-For` upstream |
| `SendXForwardedProto` | bool | `true` | Send `X-Forwarded-Proto` (client-facing scheme) upstream |
| `SendXForwardedHost` | bool | `true` | Send `X-Forwarded-Host` (client-facing host, with a non-default port) upstream |
| `SendXForwardedPort` | bool | `true` | Send `X-Forwarded-Port` (client-facing port) upstream |

**Client resolution.** Forwarding headers are read only when the directly connected peer is in
`TrustedProxies`. The address chain is walked from the right, skipping trusted hops; the first untrusted
address is the client. A client therefore cannot spoof its address by sending its own `X-Forwarded-For`.

**Headers sent upstream.**

- `X-Forwarded-For`: for a trusted peer, the incoming chain with the peer address appended; for anyone
  else, only the peer address. A client-supplied value is **replaced**, not appended to.
- `X-Forwarded-Proto`, `X-Forwarded-Host`, `X-Forwarded-Port`: the resolved client-facing values. A
  client-supplied value is replaced.
- `Forwarded`: passed through only from trusted peers; stripped otherwise.
- When a `Send*` flag is false, Switchboard does not generate that header. A client-supplied header of that
  name is still stripped, unless the peer is a trusted proxy, in which case it passes through unchanged.

IPv4-mapped IPv6 addresses (`::ffff:10.0.0.1`) are compared as IPv4. Entries accept IPv4 and IPv6 CIDRs.

```json
"Forwarding": {
  "TrustedProxies": [ "10.0.0.0/8", "fd00::/8" ],
  "TrustXForwardedHeaders": true,
  "TrustForwardedHeader": true,
  "SendXForwardedFor": true,
  "SendXForwardedProto": true,
  "SendXForwardedHost": true,
  "SendXForwardedPort": true
}
```

### Cors (global default)

A [CorsPolicy](#cors) applied to every endpoint whose own `Cors` is null. **Disabled by default**, so
Switchboard adds no CORS headers unless you opt in. The management API (`/_sb/v1.0/...`), `/openapi.json`,
and `/swagger` are not affected: they are served on the management listener (`Management.Port`, default 9000),
which always answers preflights permissively and sends `Access-Control-Allow-Origin: *`, so the dashboard keeps
working from another origin.

```json
"Cors": {
  "Enabled": true,
  "AllowedOrigins": [ "https://app.example.com", "https://*.example.com" ],
  "AllowCredentials": true
}
```

### ErrorResponses

Replacement bodies for responses Switchboard generates itself, one per status code. Responses from origins
are never altered.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `StatusCode` | int | `500` | 400-599 (clamped) | Status the template applies to. Each status may appear once |
| `ContentType` | string | `application/json` | | `Content-Type` of the body |
| `Body` | string | `""` | | Body template; see [Template variables](#template-variables) |

The template is chosen by the final status code, so a maintenance response with `StatusCode: 503` and no
custom `Body` uses the `503` template. A maintenance policy with its own `Body` ignores templates.

```json
"ErrorResponses": [
  {
    "StatusCode": 429,
    "ContentType": "application/json",
    "Body": "{ \"code\": \"rate_limited\", \"detail\": \"{description}\", \"requestId\": \"{request_id}\" }"
  },
  {
    "StatusCode": 502,
    "ContentType": "text/html",
    "Body": "<h1>We'll be right back</h1><p>Reference {request_id}</p>"
  }
]
```

### AffinityCookieSecret

| Field | Type | Default | Description |
|---|---|---|---|
| `AffinityCookieSecret` | string | `null` | Secret for signing [affinity cookies](#affinity) (HMAC-SHA256). When null or empty, a random secret is generated at startup, so cookies are not honored after a restart or by other instances (a warning is logged when any endpoint enables cookie affinity). Set the same value on every instance behind a load balancer |

`GET /settings` returns it masked as `"********"`; sending the masked value back in `PUT /settings` keeps the
stored secret.

### ResponseCache (store)

Where cached responses are kept, for every endpoint with [Cache](#cache) enabled. Read at startup: a change
through `PUT /settings` is saved and takes effect after a restart.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Store` | string | `Memory` | `Memory`, `PepperX`, `Redis` | `Memory`: in-process, per instance, lost on restart. `PepperX`: a [PepperX](https://github.com/jchristn/PepperX) node (Durable or Memory mode), shared by every instance. `Redis`: a Redis server or any server that speaks the Redis protocol, shared by every instance |
| `MemoryMaxBytes` | long | `67108864` (64 MiB) | 1 MiB-16 GiB | Size cap of the memory store. Past it the least recently used entries are dropped |
| `PepperX.Url` | string | `http://localhost:8100` | | Base URL of the PepperX REST API |
| `PepperX.Container` | string | `switchboard-cache` | | Container that holds the entries; created on first use |
| `PepperX.TimeoutMs` | int | `2000` | 100-60,000 | Timeout for each PepperX call |
| `Redis.Endpoint` | string | `localhost:6379` | | `host:port`, optionally followed by StackExchange.Redis options (`ssl=true`, `user=name`) |
| `Redis.Password` | string | `null` | | Password; masked by `GET /settings` |
| `Redis.Database` | int | `0` | 0-255 | Database number |
| `Redis.KeyPrefix` | string | `switchboard-cache:` | | Prefix of every key written; purges touch only keys under it |
| `Redis.TimeoutMs` | int | `2000` | 100-60,000 | Timeout for connecting and for each command |

A store that cannot be reached is treated as an empty cache: lookups miss, writes are skipped, and requests
go to the origin as if caching were off. A warning is logged at most once a minute. PepperX has no
authentication; keep its port off untrusted networks. A PepperX node in Memory mode, or Redis, needs an
eviction policy such as `allkeys-lru`, or it refuses writes when full. [CACHING.md](CACHING.md) covers every
store, its settings, and how to run it.

```json
"ResponseCache": {
  "Store": "PepperX",
  "PepperX": { "Url": "http://pepperx:8000", "Container": "switchboard-cache", "TimeoutMs": 2000 }
}
```

```json
"ResponseCache": {
  "Store": "Redis",
  "Redis": { "Endpoint": "redis:6379", "Password": null, "KeyPrefix": "switchboard-cache:", "TimeoutMs": 2000 }
}
```

### SharedState (store)

Where state shared between Switchboard instances is kept: counters for [RateLimit](#ratelimit) with
`Scope: Shared`, and [learned affinity](#learned-affinity) entries. Read at startup: a change through
`PUT /settings` is saved and takes effect after a restart.

An application that embeds Switchboard can supply the store itself (7.2.0, `SwitchboardHostOptions.SharedStateStore`,
or `LearnedAffinityStore` for learned affinity only; see
[EMBEDDING.md, Shared state from the host](EMBEDDING.md#shared-state-from-the-host)). A host store overrides this
section: `Store` and its sub-settings are ignored (one informational log line names the host store), `GET /settings`
reports the store as `host:<Name>` in `sharedStateStoreInUse` (and `learnedAffinityStoreInUse`), and a change to
`SharedState` through `PUT /settings` is accepted and saved but takes effect only on an instance without a host
store (`restartRequiredNote` says so). `SharedStateNotShared` then follows the host store's `IsShared`.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Store` | string | `Memory` | `Memory`, `PepperX`, `Redis` | `Memory`: in-process, per instance, lost on restart; correct for a single instance only. `PepperX`: the RESP port of a [PepperX](https://github.com/jchristn/PepperX) node. `Redis`: a Redis server. Both are shared by every instance that points at them |
| `MemoryMaxEntries` | int | `1000000` | 1,000-100,000,000 | Most keys the memory store holds. Past it, expired keys are dropped first, then the 10% closest to expiry |
| `PepperX.Endpoint`, `Redis.Endpoint` | string | `localhost:6379` | | `host:port`, optionally followed by StackExchange.Redis options (`ssl=true`, `user=name`). PepperX's RESP port has no TLS, so `ssl=true` works with Redis only |
| `PepperX.Password`, `Redis.Password` | string | `null` | | Password; masked by `GET /settings`. PepperX has no authentication and does not check it (a startup warning says so) |
| `PepperX.Database`, `Redis.Database` | int | `0` | 0-255 | Database number |
| `PepperX.KeyPrefix`, `Redis.KeyPrefix` | string | `switchboard-state:` | | Prefix of every key written. Instances that share limits and affinity must use the same prefix |
| `PepperX.TimeoutMs`, `Redis.TimeoutMs` | int | `500` | 50-60,000 | Timeout for connecting and for each command. A command that times out is a store failure |

The store needs only plain string commands (`GET`, `SET` with `NX` and an expiry, `SETEX`, `INCR`/`INCRBY`/`DECR`,
`EXPIRE`/`PEXPIRE`, `UNLINK`) and `MULTI`/`EXEC`; no scripting. PepperX supports all of them in Memory and Durable mode;
[CACHING.md](CACHING.md#choosing-redis-or-pepperx-for-shared-state) lists every command and says when to choose
Redis or PepperX.
Keys never contain client values: the rate limit key, affinity key, and learned value are stored as a SHA-256
digest. When the store cannot be reached, rate limits follow [`OnStoreFailure`](#ratelimit), and learned affinity follows
`Affinity.LearnedOnStoreFailure` (only `Reject503` fails a request). A warning is logged at
most once a minute, and `switchboard_shared_state_up` is 1 while the store is connected (it reconnects on its own).
It may be the same server as the [response cache](#responsecache-store), with a different `KeyPrefix`.
[CACHING.md](CACHING.md#shared-state-store) covers running it.

```json
"SharedState": {
  "Store": "Redis",
  "Redis": { "Endpoint": "redis:6379", "Password": null, "KeyPrefix": "switchboard-state:", "TimeoutMs": 500 }
}
```

---

## Endpoint policies

### Hosts

`string[]`, default `[]`. Host names the endpoint serves. Empty or `["*"]` means any host.

| Entry | Matches |
|---|---|
| `api.example.com` | Exactly that host (case-insensitive, port ignored, trailing dot ignored) |
| `*.example.com` | Any subdomain such as `a.example.com` or `a.b.example.com`, but not `example.com` itself |
| `*` | Any host |

The host comes from the `Host` header, or from a trusted `X-Forwarded-Host` / `Forwarded host=` (see
[Forwarding](#forwarding-trusted-proxies)). Endpoints are grouped into tiers and the first tier with a
matching route wins:

1. exact host, with match conditions
2. exact host
3. wildcard host, with match conditions
4. wildcard host
5. any host, with match conditions
6. any host

Within a tier the usual path precedence applies: routes without a catch-all in configuration order, then the
most specific catch-all. An endpoint whose host does not match is never considered, even for a catch-all.

```json
"Hosts": [ "api.example.com", "*.api.example.com" ]
```

### MatchConditions

`MatchCondition[]`, default `[]`. Extra conditions every route of the endpoint requires. All conditions must
hold. Within a host tier, endpoints with conditions are tried before endpoints without them, so a
conditional endpoint can share paths with a general one. For OR and NOT, use [Match](#match) (v7.4.0); both
can be set, and then both must hold.

| Field | Type | Default | Description |
|---|---|---|---|
| `Source` | `Header` \| `Query` \| `Cookie` \| `Method` \| `Path` \| `Host` \| `ClientIp` | `Header` | Request attribute to inspect |
| `Name` | string | `x-switchboard` | Header (case-insensitive), query parameter, or cookie name. Not used for `Method`, `Path`, `Host`, and `ClientIp` |
| `Operator` | see below | `Equals` | Comparison |
| `Value` | string | `null` | Comparison value. Required except for `Present` and `Absent` |
| `IgnoreCase` | bool | `false` | Case-insensitive comparison (not for `Cidr`) |

Sources added in v7.4.0, which take no name:

| Source | Value inspected |
|---|---|
| `Method` | The request method, upper case (`GET`) |
| `Path` | The request path without the query string, as received (before any rewrite) |
| `Host` | The client-facing host, lower case, without the port (from `Host`, or a trusted forwarded host); absent when the request names none |
| `ClientIp` | The resolved client address ([trusted forwarding headers](#forwarding-trusted-proxies) applied) |

| Operator | True when |
|---|---|
| `Equals` | The value equals `Value` |
| `NotEquals` | The attribute is absent or its value differs from `Value` |
| `Present` | The attribute is present (any value, including empty) |
| `Absent` | The attribute is not present |
| `Prefix` / `Suffix` / `Contains` | The value starts with, ends with, or contains `Value` |
| `Regex` | The value matches the .NET regular expression in `Value` (see below) |
| `In` | The value equals one of the comma-separated entries in `Value` |
| `Cidr` | The value is an IP address inside one of the comma-separated addresses or CIDR ranges in `Value` (v7.4.0); a value that is not an address never matches |

Regular expressions are compiled once per distinct pattern and cached. Since v7.4.0 they run on .NET's
non-backtracking engine (`RegexOptions.NonBacktracking`, culture-invariant), whose time is linear in the input,
so a pattern cannot backtrack catastrophically. In `MatchConditions`, a pattern that engine does not support
(backreferences, lookarounds, atomic groups, conditionals) is still accepted, as before, and runs on the
backtracking engine with a 100 ms timeout (a timeout is no match). Inside a [Match](#match) expression such a
pattern is a validation error.

```json
"MatchConditions": [
  { "Source": "Header", "Name": "x-api-version", "Operator": "In", "Value": "2,2.1" },
  { "Source": "Query", "Name": "beta", "Operator": "Present" },
  { "Source": "Cookie", "Name": "plan", "Operator": "Regex", "Value": "^(pro|enterprise)$", "IgnoreCase": true },
  { "Source": "ClientIp", "Operator": "Cidr", "Value": "10.0.0.0/8, 192.168.0.0/16" }
]
```

### Match

`MatchExpression`, default `null` (v7.4.0). A composable match expression: conditions grouped with AND, OR,
and NOT, without a scripting language. Each node sets exactly one of:

| Field | Type | True when |
|---|---|---|
| `All` | `MatchExpression[]` | Every entry holds (AND). At least one entry |
| `Any` | `MatchExpression[]` | At least one entry holds (OR). At least one entry |
| `Not` | `MatchExpression` | The entry does not hold (NOT) |
| `Condition` | `MatchCondition` | The condition holds; same fields, sources, and operators as [MatchConditions](#matchconditions) |

Rules:

- `Match` and `MatchConditions` combine with AND: an endpoint with both matches only when every flat condition
  and the expression hold. A configuration without `Match` behaves exactly as before.
- An endpoint with `Match` counts as an endpoint with conditions for the [host tiers](#hosts), so it is tried
  before endpoints without conditions in its tier.
- Groups short-circuit: `All` stops at the first entry that fails, `Any` at the first that holds.
- Limits: at most 8 levels (the root is level 1) and 128 nodes, groups and conditions counted.
- Regular expressions must be supported by the non-backtracking engine (see above).
- Validation reports every problem with the node's path, for example
  `Match.Any[1].Not.Condition (Header 'x-beta'): requires a value for operator Equals.`; `/config/validate`
  reports these with the code `InvalidMatchExpression`. A node that is not valid never holds.
- Scope: `Match` selects endpoints. Pinning rules, header rules, and response mode rules have no conditions of
  their own. Embedding applications can evaluate an expression themselves with
  `MatchExpressionEvaluator.Evaluate(expression, facts)` (for example in a decision hook).

Beta users by header or cookie, but never from the legacy client:

```json
"Match": {
  "All": [
    { "Any": [
      { "Condition": { "Source": "Header", "Name": "x-beta", "Operator": "Equals", "Value": "1" } },
      { "Condition": { "Source": "Cookie", "Name": "beta", "Operator": "Present" } }
    ] },
    { "Not": { "Condition": { "Source": "Header", "Name": "user-agent", "Operator": "Prefix", "Value": "LegacyClient/" } } }
  ]
}
```

Internal callers only, for writes:

```json
"Match": {
  "Any": [
    { "Condition": { "Source": "Method", "Operator": "In", "Value": "GET,HEAD" } },
    { "Condition": { "Source": "ClientIp", "Operator": "Cidr", "Value": "10.0.0.0/8, fd00::/8" } }
  ]
}
```

### HeaderRules

`HeaderRule[]`, default `[]`. Add, set, or remove headers on the request forwarded to the origin or on the
response returned to the client. Rules run in list order.

| Field | Type | Default | Description |
|---|---|---|---|
| `Phase` | `Request` \| `Response` | `Request` | Message the rule applies to |
| `Action` | `Add` \| `Set` \| `Remove` | `Set` | `Add` appends a value, `Set` replaces, `Remove` deletes |
| `Name` | string | required | Header name |
| `Value` | string | `null` | Value with [template variables](#template-variables); ignored for `Remove` |

Rules:

- Request rules run after blocked-header filtering, and a rule cannot set a header the endpoint's blocked
  list removes (blocked headers win). `Host` is the exception: a request rule that sets or adds `Host`
  replaces the `Host` sent to the origin, even though `host` is in the default `BlockedHeaders`, and it wins
  over `PreserveHost` (see [Origin Host header and PreserveHost](#origin-host-header-and-preservehost)). In
  v6 such a rule was ignored.
- Neither phase can touch hop-by-hop or framing headers (`connection`, `content-length`, `keep-alive`,
  `proxy-connection`, `te`, `trailer`, `transfer-encoding`, `upgrade`); validation rejects such rules.
- Response rules run last, after CORS, rate-limit, and affinity headers, and also on responses Switchboard
  generates (errors, maintenance, CORS preflights). They can remove `x-sb-origin-id` to hide origin
  identifiers from clients.
- Values must not contain line breaks.

Request headers the client sends more than once (`X-Custom: one` and `X-Custom: two`) reach the origin as one
header with the values joined by a comma and no space (`X-Custom: one,two`), which is the same field under
RFC 9110 section 5.3.

Content headers the client sends (`Content-Type`, `Content-Language`, `Content-Disposition`, `Content-MD5`, and
`Content-Encoding` unless the gateway decoded the body) reach the origin even when the request has no body (since
v7.2.2); such a request is sent with an empty body, so on HTTP/1.1 it carries `Content-Length: 0`. `TRACE` never
carries content. The outbound `Content-Type` is always the client's (or a decision's `ReplacementContentType`): a
request rule that sets or removes `Content-Type` has no effect.

```json
"HeaderRules": [
  { "Phase": "Request", "Action": "Set", "Name": "x-client-ip", "Value": "{client_ip}" },
  { "Phase": "Request", "Action": "Set", "Name": "x-tenant", "Value": "{route:tenant}" },
  { "Phase": "Request", "Action": "Remove", "Name": "cookie" },
  { "Phase": "Response", "Action": "Remove", "Name": "x-sb-origin-id" },
  { "Phase": "Response", "Action": "Remove", "Name": "server" },
  { "Phase": "Response", "Action": "Set", "Name": "strict-transport-security", "Value": "max-age=31536000" }
]
```

### RateLimit

Per-client token bucket (with `Scope: Instance`, the default). Each partition (one per key) holds up to `Burst` tokens and refills at
`PermitLimit` tokens per `WindowSeconds`, continuously. A request takes one token; a request that finds the
bucket empty is rejected with `429 SlowDown` and `Retry-After`.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Enforce the limit |
| `PermitLimit` | int | `100` | 1-1,000,000 | Tokens added per window (steady rate) |
| `WindowSeconds` | int | `60` | 1-86,400 | Refill window |
| `Burst` | int | `0` | 0-1,000,000 | Bucket capacity. `0` means equal to `PermitLimit` |
| `KeySource` | [key source](#request-key-sources) | `ClientIp` | | Partition key |
| `KeyName` | string | `null` | | Name for `Header`, `Cookie`, `Query`, `RouteParameter` |
| `IncludeHeaders` | bool | `true` | | Add `RateLimit-Limit`, `RateLimit-Remaining`, `RateLimit-Reset` to responses |
| `Scope` | `Instance` \| `Shared` | `Instance` | | `Instance`: a token bucket in each instance's memory. `Shared`: a sliding window counter in the [shared state store](#sharedstate-store), so the limit holds across instances |
| `OnStoreFailure` | `LocalFallback` \| `FailOpen` | `LocalFallback` | | `Shared` only: what to do when the shared state store cannot be reached. `LocalFallback` enforces the limit per instance (the token bucket); `FailOpen` lets every request through |

Headers:

- `RateLimit-Limit`: bucket capacity.
- `RateLimit-Remaining`: whole tokens left after this request.
- `RateLimit-Reset`: seconds until the bucket is full again.
- `Retry-After` (on a `429` only, always sent): seconds until a token is available.

Limits are kept in memory per Switchboard instance; N instances behind a load balancer allow up to N times
the configured rate. Set `Scope` to `Shared` to enforce one limit across instances (below). Idle full buckets are evicted, and changing `PermitLimit`, `WindowSeconds`, or `Burst`
resets the endpoint's buckets. This limit is independent of the per-origin concurrency limit
(`RateLimitRequestsThreshold`), which protects origins rather than the service.

#### Shared scope

With `"Scope": "Shared"`, requests are counted in the [shared state store](#sharedstate-store) with a sliding
window counter instead of a token bucket:

- Time is cut into windows of `WindowSeconds`, aligned to the Unix epoch, with one counter per window and
  key. A request increments the current window's counter and reads the previous one.
- The estimate is `previous * (1 - elapsed fraction of the current window) + current`. The request is allowed
  while the estimate is at most `PermitLimit`. A rejected request takes its increment back, so a client that
  keeps retrying does not lock itself out.
- `Burst` does not apply: the most a client can send in any window is about `PermitLimit`. Counters expire
  after two windows.
- Headers: `RateLimit-Limit` is `PermitLimit`; `RateLimit-Remaining` is `PermitLimit` minus the estimate,
  rounded down; `RateLimit-Reset` is the seconds until the current window ends; `Retry-After` on a `429` is the
  seconds until the estimate drops below the limit.
- Each request makes one store round trip. Instances' clocks should agree to within a second or so.

When the store cannot be reached (an error or `TimeoutMs`), `OnStoreFailure` decides:

- `LocalFallback` (default): the request is counted by this instance's token bucket, as with `Instance`
  scope, so N instances allow up to N times the limit until the store is back.
- `FailOpen`: the request is allowed, and no `RateLimit-*` headers are sent.

Either way a warning is logged (at most once a minute), `switchboard_rate_limit_store_failures_total` counts
the request, and for the next second requests skip the store, so a store that times out does not slow every
request. `/config/validate` warns (`SharedStateNotShared`) when `Shared` scope is used with the `Memory`
store, which counts per instance.

A command that times out is not withdrawn. If a Redis or PepperX server is slow rather than down, an increment
that Switchboard already sent can still run after `TimeoutMs`, once the server catches up. By then the request
has been decided by `OnStoreFailure`, so the shared counter ends up one higher than the requests it admitted.
What that means in practice:

- The error is always in the strict direction: a late increment can make the limit reject sooner, never allow
  more. A late give-back of a rejected request's increment only puts the count right.
- It is bounded by the requests that were waiting on the store when it stalled. After a failure, requests skip
  the store for a second, so they send nothing that could run late.
- It lasts no longer than the counters: the extra count belongs to that window and fades out over the next
  one, and both expire after two windows.
- Commands that have not been sent when the connection drops fail at once and are never sent later.
  Switchboard does not retry a shared state command, so nothing is counted twice.

Making the increment idempotent (a marker keyed by request ID) would not help, because a late increment is
the request's first and only increment, not a repeat. Refusing late commands would need a server-side check
of a deadline (a script), which PepperX does not support. If a stricter limit for a short time after a store
stall matters, set `TimeoutMs` well above the store's normal latency so commands rarely time out.

```json
"RateLimit": {
  "Enabled": true,
  "PermitLimit": 600,
  "WindowSeconds": 60,
  "Burst": 50,
  "KeySource": "Header",
  "KeyName": "x-api-key",
  "IncludeHeaders": true
}
```

The same limit enforced across every Switchboard instance that shares the store, falling back to per-instance
counting while the store is down:

```json
"RateLimit": {
  "Enabled": true,
  "PermitLimit": 600,
  "WindowSeconds": 60,
  "KeySource": "Header",
  "KeyName": "x-api-key",
  "Scope": "Shared",
  "OnStoreFailure": "LocalFallback"
}
```

### Cors

`CorsPolicy`, default `null` (inherit the global `Cors`). Set an endpoint policy with `"Enabled": false` to
opt one endpoint out of an enabled global policy.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Emit CORS headers |
| `AllowedOrigins` | string[] | `[]` | | Permitted origins including the scheme (`https://app.example.com`). `*` permits any origin; `https://*.example.com` permits any subdomain. Case-insensitive |
| `AllowedMethods` | string[] | `GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS` | | Methods for preflight responses. `*` permits any |
| `AllowedHeaders` | string[] | `["*"]` | | Request headers for preflight responses. `*` echoes `Access-Control-Request-Headers` |
| `ExposedHeaders` | string[] | `[]` | | Sent as `Access-Control-Expose-Headers` |
| `AllowCredentials` | bool | `false` | | Send `Access-Control-Allow-Credentials: true`. Cannot be combined with the `*` origin |
| `MaxAgeSeconds` | int | `600` | 0-86,400 | `Access-Control-Max-Age`; `0` omits it |

Behavior:

- **Preflight** (`OPTIONS` with `Origin` and `Access-Control-Request-Method`): Switchboard finds the
  endpoint that would serve the requested method (or an `OPTIONS` route) and, when the effective policy is
  enabled, answers `204` itself. A permitted origin gets the full set of `Access-Control-*` headers; any
  other origin gets only `Vary: Origin`, so the browser blocks the call. Preflights are answered even when
  the endpoint is in maintenance, and are not rate limited or authenticated.
- When the policy is disabled, an `OPTIONS` request that matches an endpoint `OPTIONS` route is proxied to
  the origin (so an origin can implement CORS itself); any other `OPTIONS` request receives `204` with an
  `Allow` header listing the methods the path supports, and no CORS headers.
- **Actual responses**: when the policy is enabled, Switchboard removes any `Access-Control-Allow-Origin`,
  `-Allow-Credentials`, and `-Expose-Headers` from the origin, adds `Vary: Origin`, and for a permitted
  origin adds `Access-Control-Allow-Origin` (`*` when `*` is listed without credentials, otherwise the
  request's origin echoed), plus credentials and expose headers. When the policy is disabled, the origin's
  CORS headers pass through untouched.
- This holds on every client protocol: HTTP/1.1, HTTP/2, and HTTP/3 responses from a gateway listener carry
  the same CORS headers. With no enabled policy, Switchboard adds none, so any `Access-Control-*` header the
  client sees came from the origin.

Simplest opt-in, equivalent to the v5 behavior for gateway routes:

```json
"Cors": { "Enabled": true, "AllowedOrigins": [ "*" ] }
```

### Affinity

Session affinity for an endpoint. Works with `StickySessionEnabled` (hash-based) and adds signed cookies and
[learned affinity](#learned-affinity).

| Field | Type | Default | Description |
|---|---|---|---|
| `KeySource` | [key source](#request-key-sources) or `null` | `null` | Where the sticky key comes from. Used only when `StickySessionEnabled` is true. `null` keeps the v5 behavior: the `StickySessionHeader` value when that header is configured (a request without it is not sticky and is placed by the load-balancing mode), else the client IP. `Global` is not allowed |
| `KeyName` | string | `null` | Name for `Header`, `Cookie`, `Query`, `RouteParameter` |
| `Cookie` | object | see below | Cookie-based affinity |
| `LearnFromResponseHeader` | string | `null` | Origin response header whose value is learned as an affinity key, for example `Mcp-Session-Id`. See [Learned affinity](#learned-affinity). `null` or blank disables learning |
| `LearnedTtlSeconds` | int | `300` | How long a learned entry lives after it was recorded or last used. 1-604,800 |
| `DrainTimeoutMs` | int | `30000` | How long, from the start of an origin's drain, requests already pinned to it by a learned entry or the affinity cookie still go to it. See [Affinity while an origin drains](#affinity-while-an-origin-drains). 0-3,600,000 |
| `LearnedOnStoreFailure` | `Balance` \| `LocalFallback` \| `Reject503` | `Balance` | What learned affinity does when the store cannot be read (7.2.0). See [Learned affinity](#learned-affinity) |
| `LearnedOnOriginUnavailable` | `Forget` \| `Keep` | `Forget` | What happens to a learned entry when the origin it names is not available to this instance (7.2.0) |
| `LearnedRefreshIntervalSeconds` | int | `0` | Shortest time between two writes this instance makes to restart one learned entry's lifetime (7.2.0). `0` writes on every request that uses it. A positive value must be less than half of `LearnedTtlSeconds` (error `InvalidLearnedRefreshInterval`). 0-302,400 |

`Affinity.Cookie`:

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Issue and honor the affinity cookie. Works even when `StickySessionEnabled` is false |
| `Name` | string | `sb-affinity` | valid cookie name | Cookie name |
| `TtlSeconds` | int | `0` | 0-31,536,000 | `Max-Age`; `0` issues a session cookie |
| `Path` | string | `/` | | Cookie path |
| `Secure` | bool | `false` | | Add `Secure`. `Secure` is also added automatically when the client request is HTTPS or `SameSite` is `None` |
| `HttpOnly` | bool | `true` | | Add `HttpOnly` |
| `SameSite` | `Lax` \| `Strict` \| `None` | `Lax` | | Unrecognized values become `Lax` |

How it works:

- **Sticky hashing.** Only with `StickySessionEnabled`: the key (from `KeySource`) is mapped to an origin in
  the active priority tier with weighted rendezvous hashing. Adding, removing, ejecting, draining, or ramping one origin moves only
  the clients of that origin, and the result is the same on every instance and across restarts.
- **Cookies.** The cookie value is `base64url(endpoint + "\n" + origin) + "." + base64url(HMAC-SHA256)`,
  signed with [`AffinityCookieSecret`](#affinitycookiesecret). A cookie is bound to its endpoint, so it is
  ignored on other endpoints; tampered or foreign cookies are ignored. A valid cookie naming an origin in the
  active tier routes straight there. When the cookie is missing, invalid, or names an unavailable origin,
  normal selection runs and a new cookie is issued (`Set-Cookie` is sent only when the origin changes).
- Cookie affinity is consulted after pinning, canary, availability, and priority, and before sticky
  hashing. It does not require `StickySessionEnabled`: an endpoint can use cookie affinity alone, and then
  clients without a valid cookie are placed by the load-balancing mode. `KeySource` has no effect on
  cookies. See [LOAD_BALANCING.md](LOAD_BALANCING.md#the-selection-pipeline).

```json
"StickySessionEnabled": true,
"Affinity": {
  "KeySource": "AuthIdentity",
  "Cookie": { "Enabled": true, "TtlSeconds": 3600, "Secure": true, "SameSite": "Lax" }
}
```

#### Learned affinity

Some origins hand out a session in a response header and expect every later request of that session to come
back to them, for example an MCP server's `Mcp-Session-Id`. With `LearnFromResponseHeader` set:

- When an origin's response carries the header, Switchboard records value to origin for the endpoint in the
  [shared state store](#sharedstate-store), for `LearnedTtlSeconds`.
- A later request carrying the value goes to that origin while it is available. The request's value is read
  from `KeySource`/`KeyName` when set, else from the request header with the same name as
  `LearnFromResponseHeader`. There is no client IP fallback. Each request that uses the entry starts its
  lifetime again.
- When the recorded origin is not available (unhealthy, ejected, draining for longer than `DrainTimeoutMs`, or no
  longer mapped), normal selection applies and, with `LearnedOnOriginUnavailable` `Forget` (the default), the
  entry is removed; the origin that serves the request and returns the header is learned. With `Keep` the entry
  stays (until its lifetime ends), so the session returns to its origin once this instance sees it available
  again. Health views differ briefly between instances, so `Keep` stops one instance's transient failed check from
  removing the entry for all of them. If the origin that serves the request returns the header with the same
  value, the entry is overwritten (the session moved); a different value is learned separately. Either way the
  request counts as outcome `origin_unavailable`.
- A `DELETE` carrying the value removes the entry once it has been proxied (MCP ends a session with
  `DELETE`).
- An embedding application can look up, record, and forget entries itself (7.2.0): `daemon.LearnedAffinity`, see
  [EMBEDDING.md](EMBEDDING.md#learned-affinity-in-process).
- Learned affinity is consulted after pinning rules and before the canary header, priority tiers, the affinity
  cookie, and sticky hashing. It works without `StickySessionEnabled`.

Values are stored only as SHA-256 digests and never logged. With the `Memory` store each instance learns on
its own, so `/config/validate` warns (`SharedStateNotShared`); behind more than one instance use Redis, PepperX,
or a shared store supplied by the host application
([EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host)).

**Refresh cost (7.2.0).** Each request that uses an entry restarts its lifetime, which with a remote store is one
write per proxied request of every session. `LearnedRefreshIntervalSeconds` limits that to one write per entry per
interval on each instance (tracked in the instance's memory; when it tracks `MaxTrackedSessions` already, other
entries are written on every use). An entry then lives between `LearnedTtlSeconds` minus the interval and
`LearnedTtlSeconds` after its last use, which is why the interval must stay under half the lifetime: a positive
value that is not is the validation error `InvalidLearnedRefreshInterval` (`POST /config/validate`,
`ApplyConfigurationAsync`, and the endpoint routes, which answer `400`); an instance that still runs with one, from
a settings file, logs it and writes on every use.

**Store failures (7.2.0).** A store that throws, times out, or reports itself unavailable is a store failure.
Cancellation by the client is not. `LearnedOnStoreFailure` decides:

| Value | Requests carrying a learned key | Requests without a key |
|---|---|---|
| `Balance` (default) | Normal selection, as if nothing were recorded (the 7.1.0 behavior). A write that fails is skipped | Unaffected |
| `LocalFallback` | Routed by this instance's own memory of entries it recorded or refreshed within their lifetime (reason `Learned`, outcome `local_fallback`); otherwise normal selection. Writes that fail are skipped, but the instance still remembers what it learned, so it keeps routing its own sessions through the outage | Unaffected |
| `Reject503` | `503` with `Retry-After: 1` before origin selection, counted as rejection policy `affinity_store_unavailable` | Unaffected |

A warning is logged at most once a minute. **Recommendation: fail open.** Affinity is a routing optimization, not
access control: whoever enforces who may use a session must do so in authentication or the decision hook, never by
where the request lands. When the store is down, failing open sends some requests of stateful sessions to the wrong
origin, which answers "unknown session", and the client starts a new one; stateless traffic is unaffected. Failing
closed turns a store outage into an outage of every stateful session on every instance, including sessions the
instance could have routed from memory. Use `Balance` for one instance and `LocalFallback` behind several: it keeps
sessions working on the instance that last served them, which with a sticky edge or connection reuse covers most
traffic. Choose `Reject503` only for origins where a misrouted request is harmful, for example one that silently
creates a new session for an unknown identifier and loses the client's state.

```json
"Affinity": {
  "LearnFromResponseHeader": "Mcp-Session-Id",
  "LearnedTtlSeconds": 300,
  "LearnedOnStoreFailure": "LocalFallback",
  "LearnedOnOriginUnavailable": "Keep",
  "LearnedRefreshIntervalSeconds": 60
}
```

#### Affinity while an origin drains

When an origin [drains](LOAD_BALANCING.md#draining-an-origin), sessions already pinned to it may finish there
(decision D23), so a session held in the origin's memory (an MCP session, for example) is not cut by a rolling
restart:

- A request pinned by a learned entry or a valid affinity cookie still goes to the draining origin until
  `DrainTimeoutMs` has passed since the drain started (the drain of its `HealthFrom` source or expanded parent,
  when that is what drains it), while the origin is healthy and not ejected. A learned entry's lifetime is
  restarted as usual.
- No new pin ever names a draining origin: requests without a pin go elsewhere, no `Set-Cookie` names it, and
  a value it returns in `LearnFromResponseHeader` is not recorded.
- After `DrainTimeoutMs`, the remaining pins move: a learned entry is removed (or, with
  `LearnedOnOriginUnavailable` `Keep`, bypassed) and a new cookie names the new origin. `0` moves pins as soon as the drain starts.
- Sticky hashing keeps no record of earlier sessions, so it cannot tell a pinned client from a new one; its
  keys move off a draining origin at once. Pinning rules are configuration, not affinity: a draining origin is
  unavailable to them (`Pool` falls back, `Reject` answers `503`).

`GET /origins/{id}/drain` reports the end of the hold as `AffinityPinsUntilUtc`, and is not `Idle` before it.
A drain started with a deadline (7.2.0, `DeadlineMs` in the drain body) uses that deadline instead of
`DrainTimeoutMs` for every endpoint; see [LOAD_BALANCING.md](LOAD_BALANCING.md#one-deadline-for-everything).

### Authentication

Built-in authentication for the routes in an endpoint's `Authenticated` group. Routes in `Unauthenticated`
are never authenticated.

| Field | Type | Default | Description |
|---|---|---|---|
| `ApiKey` | object | disabled | API key authentication |
| `Jwt` | object | disabled | JWT bearer authentication |
| `Basic` | object | disabled | HTTP Basic authentication with hashed passwords (v7.4.0) |
| `ForwardAuth` | object | disabled | Forward authentication through an external service (v7.4.0) |
| `InvokeCallback` | bool | `false` | After built-in authentication succeeds, also call the `AuthenticateAndAuthorize` callback, which must succeed too (for example to apply authorization rules) |

To authenticate callers with your own code, use a Python, JavaScript, or C# script; see
[Authenticating requests](SCRIPTING.md#authenticating-requests).

When no built-in method is enabled, the `AuthenticateAndAuthorize` callback alone decides. Its authentication and
authorization results must both be `Success`.
When any is enabled, a request must satisfy at least one enabled method. They are tried in this order, and the
first success authenticates the request:

1. `ApiKey`
2. `Jwt`
3. `Basic`
4. `ForwardAuth` (a network call, so it is made only when the methods before it did not succeed)

When every enabled method fails:

- Without `ForwardAuth`: `401 AuthenticationFailed` (`TokenExpired` for an expired JWT), with a
  `WWW-Authenticate: Bearer ...` challenge when JWT is enabled and `WWW-Authenticate: Basic realm="..."` when
  Basic is enabled (both when both are).
- With `ForwardAuth`: the service was asked last, so its answer is the response. A denial (any status other than
  `2xx`) is relayed as the service sent it; an unreachable service is `503 ServiceUnavailable` and a timeout
  `504 GatewayTimeout` (fail closed).

`InvokeCallback` then applies after whichever method succeeded. Endpoints that enable neither `Basic` nor
`ForwardAuth` behave exactly as before v7.4.0. The authenticated identity becomes `AuthContext.Identity` and is
available to `{identity}`, `AuthIdentity` key sources, request history, and the `x-sb-auth-context` header;
`AuthContext.Method` is `ApiKey`, `Credential`, `Jwt`, `Basic`, or `ForwardAuth`.

#### Authentication.ApiKey

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | bool | `false` | Accept API keys |
| `HeaderName` | string | `x-api-key` | Request header carrying the key |
| `QueryParameter` | string | `null` | Query parameter checked when the header is absent. Query strings leak into logs and browser history; prefer the header |
| `Keys` | `StaticApiKey[]` | `[]` | Keys declared in configuration |
| `UseCredentialStore` | bool | `true` | Also accept credentials from the credential store scoped to this endpoint by [`ApiKeyEndpoints`](#credential-api-key-scoping). Requires a database |
| `StripFromRequest` | bool | `true` | Remove the key header (and query parameter) before forwarding |

`StaticApiKey`:

| Field | Type | Default | Description |
|---|---|---|---|
| `Name` | string | `api-key` | Key holder; becomes the identity when the key matches |
| `Key` | string | `null` | Plaintext key, at least 16 characters |
| `KeySha256` | string | `null` | SHA-256 of the key as 64 hex characters (keeps the secret out of `sb.json`) |
| `Active` | bool | `true` | Accept the key |

Each key needs `Key` or `KeySha256`. Comparison is constant-time over SHA-256 hashes. Credential-store
matches use the credential's `Name` (or its GUID) as the identity. Credential lookups are cached (30 seconds
for a hit, 5 seconds for a miss). Creating, updating, deleting, or regenerating users and credentials through
the management API clears the cache immediately; the TTL only delays changes made directly in the database or
through another Switchboard instance. Generate a hash with `printf '%s' 'the-key' | sha256sum`.

#### Authentication.Jwt

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Accept `Authorization: Bearer <jwt>` |
| `JwksUrl` | string | `null` | absolute http(s) URL | JSON Web Key Set for RS\*, PS\*, ES\* signatures; cached and refreshed |
| `SigningKey` | string | `null` | at least 32 bytes | Shared secret for HS256/384/512. UTF-8 text, or `base64:` followed by Base64 |
| `ValidIssuers` | string[] | `[]` | | Accepted `iss`; empty skips the check |
| `ValidAudiences` | string[] | `[]` | | Accepted `aud`; empty skips the check |
| `RequiredClaims` | object | `{}` | | Claim name to required value; `*` requires presence only |
| `ClockSkewSeconds` | int | `60` | 0-3,600 | Tolerance for `exp` and `nbf` |
| `IdentityClaim` | string | `sub` | | Claim that becomes the identity |
| `ForwardClaims` | object | `{}` | | Claim name to request header name, for example `{ "sub": "x-user-id" }`. A client-supplied header of that name is replaced |
| `JwksRefreshSeconds` | int | `3600` | 30-86,400 | JWKS refresh interval. An unknown `kid` also triggers a refresh, at most every 30 seconds |
| `AllowedAlgorithms` | string[] | `[]` | | Accepted `alg` values; empty accepts what the keys support. `none` is never accepted |

`JwksUrl` and `SigningKey` can be combined. A missing required claim answers with
`WWW-Authenticate: Bearer error="insufficient_scope"`; other failures with `error="invalid_token"`.

```json
"Authentication": {
  "ApiKey": {
    "Enabled": true,
    "HeaderName": "x-api-key",
    "Keys": [
      { "Name": "billing-batch", "KeySha256": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08" }
    ],
    "UseCredentialStore": true,
    "StripFromRequest": true
  },
  "Jwt": {
    "Enabled": true,
    "JwksUrl": "https://login.example.com/.well-known/jwks.json",
    "ValidIssuers": [ "https://login.example.com/" ],
    "ValidAudiences": [ "orders-api" ],
    "RequiredClaims": { "scope": "orders.read" },
    "ForwardClaims": { "sub": "x-user-id", "tenant": "x-tenant-id" },
    "AllowedAlgorithms": [ "RS256" ]
  },
  "InvokeCallback": false
}
```

#### Authentication.Basic

HTTP Basic authentication (RFC 7617; v7.4.0). The `Authorization: Basic` header is decoded as UTF-8 and checked
against `Users`. Passwords are stored only as PBKDF2-HMAC-SHA256 hashes; there is no plaintext password field.

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | bool | `false` | Accept HTTP Basic credentials |
| `Realm` | string | `Switchboard` | Realm in the `WWW-Authenticate: Basic realm="...", charset="UTF-8"` challenge sent with every `401`. At most 128 characters, no double quotes, backslashes, or control characters |
| `Users` | `BasicAuthUser[]` | `[]` | Accepted users, at most 256, unique names |
| `StripFromRequest` | bool | `true` | Remove the `Authorization` header before forwarding when Basic authenticated the request (a request authenticated by another method keeps its header) |

`BasicAuthUser`:

| Field | Type | Default | Description |
|---|---|---|---|
| `Username` | string | | Compared exactly (case-sensitive); becomes the identity. No colon or control characters |
| `PasswordHash` | string | | `pbkdf2-sha256$<iterations>$<salt base64>$<hash base64>` |
| `Active` | bool | `true` | Accept the user |

Make a hash with `POST /_sb/v1.0/auth/basic/hash` (see [REST_API.md](REST_API.md)), the dashboard's
**Hash and add** control in the endpoint's Authentication tab, or `BasicAuthenticator.HashPassword` when
embedding. The format is the one management user passwords use (210,000 iterations, a 16-byte random salt), so
an existing hash can be pasted in. The derived bytes are compared in constant time, and an unknown user costs one
verification against a dummy hash, so timing does not reveal which users exist. Because the hash is deliberately
slow, results are cached in memory (successes and failures, up to 10,000 entries per instance, emptied when full)
under an HMAC of the user name, the password, and the stored hash, keyed with a random per-process key: the same
credential is hashed once, a new password or a changed hash is verified again, and no password is kept. A user
that is inactive is rejected with the right password too. The hash is returned by `GET /endpoints` like the rest
of the policy; treat it as sensitive (it allows offline guessing), as management history does (it masks it).

```json
"Basic": {
  "Enabled": true,
  "Realm": "Staging",
  "Users": [
    { "Username": "alice", "PasswordHash": "<output of POST /_sb/v1.0/auth/basic/hash>", "Active": true }
  ],
  "StripFromRequest": true
}
```

#### Authentication.ForwardAuth

Forward authentication (v7.4.0): before a request to an authenticated route is proxied, Switchboard sends a
subrequest to an external authentication service (Authelia, oauth2-proxy, Authentik, or your own) and lets its
answer decide. It gives single sign-on, OIDC, and SAML through an existing identity proxy without Switchboard
issuing tokens.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Ask the service |
| `Url` | string | `null` | absolute http(s) URL | The service's verify URL, for example `http://authelia:9091/api/verify`. Required when enabled |
| `Method` | string | `GET` | `GET`, `HEAD`, `POST` | Subrequest method; no body is sent |
| `RequestHeaders` | string[] | `["Authorization", "Cookie"]` | at most 64 | Client headers sent to the service (allow-list). Hop-by-hop headers, `Host`, and `Content-*` are never sent |
| `ResponseHeaders` | string[] | `[]` | at most 64 | Headers copied from a `2xx` answer onto the origin request, for example `Remote-User`, `Remote-Groups`, `X-Auth-Request-Email`. Hop-by-hop, framing, and `Host` are refused |
| `IdentityHeader` | string | `null` | | Header of a `2xx` answer whose value becomes the identity |
| `TimeoutMs` | int | `5000` | 100-60,000 | Time for the whole subrequest, connect included |
| `CacheTtlSeconds` | int | `0` | 0-3,600 | Reuse a `2xx` answer for this long for requests carrying the same credential. `0` asks the service every time |
| `CacheKeyHeader` | string | `null` | | Request header whose value keys the cache, for example `Authorization` |
| `CacheKeyCookie` | string | `null` | | Request cookie whose value keys the cache, for example `authelia_session` (used when the header is absent) |
| `CacheMaxEntries` | int | `10000` | 1-1,000,000 | Most cached answers per instance; the cache is emptied when full |
| `Tls` | object | defaults | | TLS for an https `Url`, the same fields as an origin's [`Connection.Tls`](#connectiontls): `ValidateCertificate`, `TrustedCaCertificateFile`, `ServerName`, `ClientCertificateFile`, `ClientKeyFile` |

The subrequest carries the allow-listed client headers plus, set by Switchboard and replacing any client copy:

| Header | Value |
|---|---|
| `X-Forwarded-Method` | The client's method |
| `X-Forwarded-Proto` | `http` or `https`, as resolved through [Forwarding](#forwarding-trusted-proxies) |
| `X-Forwarded-Host` | The client's host, with the port when it is not the scheme's default |
| `X-Forwarded-Uri` | The path and query as the client sent them |
| `X-Forwarded-For` | The trusted forwarding chain plus the peer address, as sent to origins |
| `x-sb-request-id` | The request ID, for correlating the service's logs |

The answer decides:

- **`2xx`**: the request is authenticated. The `ResponseHeaders` the service sent are set on the origin request.
  Client-supplied copies of every `ResponseHeaders` name and of `IdentityHeader` are removed from every request
  to the endpoint (unauthenticated routes included, and whichever method authenticated it), so a client cannot
  forge `Remote-User`. The client's own headers (its `Authorization` and `Cookie`) still reach the origin; strip
  them with a request [HeaderRule](#headerrules) when the origin must not see them.
- **Any other status** (typically `401`, `403`, or a `302` to a login page): returned to the client as the service
  sent it: the status, the body (up to 64 KiB), and the `Content-Type`, `Location`, `WWW-Authenticate`,
  `Set-Cookie` (every value), and `Retry-After` headers, plus `x-sb-request-id`, the endpoint's CORS headers, and
  its response-phase header rules. Redirects are never followed. A gRPC request gets a Trailers-Only error with
  the matching `grpc-status` instead.
- **No answer**: a refused connection, a DNS or TLS failure, or a broken response is `503 ServiceUnavailable`; no
  answer within `TimeoutMs` is `504 GatewayTimeout`. There is no fail-open setting: a request is never let through
  without an answer.

The success cache keeps only `2xx` answers (the copied headers and the identity), per instance, per endpoint, and
per service URL, keyed by a SHA-256 digest of the credential. A request with neither the cache header nor the
cookie always asks the service. A session revoked at the service stays accepted on this instance until its entry
expires, so keep `CacheTtlSeconds` short (a few seconds to a minute). `CacheKeyHeader`'s value is redacted in logs
and request history like `Authorization`.

Subrequests go through pooled connections (one pool per service scheme, host, port, TLS settings, and timeout),
with no cookies kept and no redirects followed. Telemetry: `switchboard_forward_auth_total{endpoint,outcome}`
(`allowed`, `cached`, `denied`, `timeout`, `unavailable`), `switchboard_forward_auth_duration_seconds` (subrequests
only), and `switchboard_auth_failures_total` with `scheme` containing `ForwardAuth` and `reason` `denied`,
`timeout`, or `unavailable`. Analytics counters `AuthFailuresForwardAuth` and `ForwardAuthSubrequests`. Request
history records the denial's status and a message naming the outcome.

```json
"ForwardAuth": {
  "Enabled": true,
  "Url": "http://authelia:9091/api/verify",
  "RequestHeaders": [ "Authorization", "Cookie" ],
  "ResponseHeaders": [ "Remote-User", "Remote-Groups", "Remote-Email" ],
  "IdentityHeader": "Remote-User",
  "TimeoutMs": 3000,
  "CacheTtlSeconds": 15,
  "CacheKeyCookie": "authelia_session"
}
```

### IpFilter

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | bool | `false` | Enforce the filter |
| `Mode` | `Allow` \| `Deny` | `Allow` | `Allow` permits only listed clients; `Deny` rejects listed clients |
| `Cidrs` | string[] | `[]` | CIDR ranges (`10.0.0.0/8`, `2001:db8::/32`) or single addresses |

Evaluated against the resolved client IP, right after the endpoint is matched. A rejected client gets
`403 Forbidden`. An enabled `Allow` filter with no entries rejects everyone; an enabled `Deny` filter with no
entries permits everyone. IPv4-mapped IPv6 addresses compare as IPv4. For a listener-wide list, use Watson's
`AccessControl` on the listener (`Listeners.Http[].AccessControl`) in `sb.json`.

```json
"IpFilter": { "Enabled": true, "Mode": "Allow", "Cidrs": [ "10.0.0.0/8", "192.0.2.10" ] }
```

### Maintenance

While enabled, every request that matches the endpoint is answered immediately without contacting an
origin. CORS preflights are still answered so browsers can read the response.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Put the endpoint in maintenance |
| `StatusCode` | int | `503` | 200-599 (clamped) | Status returned |
| `ContentType` | string | `application/json` | | Body content type (used with `Body`) |
| `Body` | string | `null` | | Body with [template variables](#template-variables). `null` sends the standard error JSON (`Error: ServiceUnavailable`) with `StatusCode` as its status, or the [ErrorResponses](#errorresponses) template for that status |
| `RetryAfterSeconds` | int | `0` | 0-86,400 | `Retry-After` header; `0` omits it |

```json
"Maintenance": {
  "Enabled": true,
  "StatusCode": 503,
  "ContentType": "application/json",
  "Body": "{ \"status\": \"maintenance\", \"until\": \"02:00 UTC\", \"requestId\": \"{request_id}\" }",
  "RetryAfterSeconds": 600
}
```

### RetryPolicy

Refines the endpoint's `MaxRetries` (0-10) and `RetryOn5xx`. Retries go to an origin not yet tried for the
request and never happen after response bytes reached the client. Idempotent methods (GET, HEAD, OPTIONS, PUT,
DELETE, TRACE) are retried after a transport failure, a timeout, or a retryable status. Other methods (POST,
PATCH) are retried only when the failed attempt never reached the origin: the connection was refused, DNS
failed, the TLS handshake failed, or the connect timeout fired, and no request body had been sent yet. A
response from the origin to a POST, whatever its status, is always relayed, and a POST that may have reached
the origin (for example, the connection dropped while waiting for the response) is not replayed.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `RetryOnStatusCodes` | int[] | `[]` | 100-599 | Upstream statuses to retry. Empty keeps the v5 rule: any 5xx when `RetryOn5xx` is true |
| `BackoffBaseMs` | int | `0` | 0-60,000 | Delay before the first retry; doubles for each further retry. `0` retries immediately |
| `BackoffMaxMs` | int | `2000` | 0-60,000 | Cap on the backoff delay. Must be at least `BackoffBaseMs` |
| `Jitter` | bool | `true` | | Randomize each delay between half and all of its value ("equal jitter") |
| `BudgetPercent` | int | `0` | 0-100 | Retries may not exceed this percentage of requests in the window, plus `BudgetMinRetries`. `0` disables the budget |
| `BudgetMinRetries` | int | `3` | 0-10,000 | Retries always allowed per window |
| `BudgetWindowSeconds` | int | `10` | 1-3,600 | Sliding window for the budget |
| `RespectRetryAfter` | bool | `true` | | Honor an upstream `Retry-After` (seconds or HTTP date) on a retryable response |
| `MaxRetryAfterMs` | int | `2000` | 0-60,000 | Longest `Retry-After` honored. A longer one skips the retry and the response is forwarded to the client |
| `WaitForOriginMs` | int | `0` | 0-300,000 | 7.4.0. When no origin is available, hold the request up to this long (capped by the endpoint's `TimeoutMs`), selecting again every `WaitForOriginPollMs`, before the usual `502`/`503`. `0` turns it off |
| `WaitForOriginPollMs` | int | `250` | 10-10,000 | 7.4.0. How often a held request runs origin selection again |

Details:

- The delay before retry *n* is `min(BackoffBaseMs * 2^(n-1), BackoffMaxMs)`, jittered when `Jitter` is true,
  or the upstream `Retry-After`, whichever is longer.
- When the budget is exhausted the retry is skipped: a retryable upstream response is forwarded to the
  client as is, and a transport failure becomes `502` (or `504`). Each skip increments
  `switchboard_retry_budget_exhausted_total`.
- Streaming responses (SSE, chunked) are never deferred for a retry.
- Hold-until-available (7.4.0): with `WaitForOriginMs` above 0, a request whose first origin selection finds
  nothing available (every origin unhealthy, ejected, draining, or drained, or a `Reject` pinning rule's origin
  unavailable) waits instead of failing at once. Only that first selection waits, before anything was sent to an
  origin, so a request whose body already streamed to an origin is never held; retries do not wait. WebSocket
  upgrades wait too; stale-while-revalidate refreshes do not. A client that goes away ends the wait (`499` in
  analytics). Counted in `switchboard_origin_waits_total` and `switchboard_origin_wait_duration_seconds`, and in
  the analytics counters `OriginWaits` and `OriginWaitTimeouts`. See
  [Waiting for an origin](LOAD_BALANCING.md#waiting-for-an-origin).

```json
"MaxRetries": 2,
"RetryPolicy": {
  "RetryOnStatusCodes": [ 502, 503, 504 ],
  "BackoffBaseMs": 100,
  "BackoffMaxMs": 1000,
  "Jitter": true,
  "BudgetPercent": 20,
  "BudgetMinRetries": 3,
  "BudgetWindowSeconds": 10,
  "RespectRetryAfter": true,
  "MaxRetryAfterMs": 2000
}
```

### Timeouts

Phase-specific timeouts. The endpoint's `TimeoutMs` (default 60,000) still caps the wait for response
headers. Neither it nor `ResponseHeadersTimeoutMs` limits how long a large body takes to transfer: the timer
covers connecting, pauses while a streamed request body is sent, and resumes once the whole body has reached
the origin. A large response is relayed after its headers arrive, so the timer no longer applies. Use
`IdleTimeoutMs` to stop transfers that stall (see [Large bodies](#large-bodies)).

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `ConnectTimeoutMs` | int | `0` | 0-600,000 | Time to establish the TCP (and TLS) connection. `0` is bounded only by the overall timeout |
| `ResponseHeadersTimeoutMs` | int | `0` | 0-3,600,000 | Time from sending the request until response headers arrive. `0` uses `TimeoutMs`; when both are set, the smaller wins |
| `IdleTimeoutMs` | int | `0` | 0-3,600,000 | Longest gap between reads while relaying a streamed body (an SSE, chunked, or large response, or a chunked or large upload), and between frames on a WebSocket tunnel. `0` disables it |

A connect or response-headers timeout fails the attempt (and is retried when the retry policy allows). If the
last attempt timed out, the client gets `504 GatewayTimeout` with the description `Origin connect timeout` or
`Origin response headers timeout`. An idle timeout during a stream that already started cannot become a
`504`, so Switchboard aborts the stream. Every timeout increments `switchboard_timeouts_total` with phase
`connect`, `response_headers`, or `idle`.

```json
"Timeouts": { "ConnectTimeoutMs": 2000, "ResponseHeadersTimeoutMs": 10000, "IdleTimeoutMs": 60000 }
```

#### Large bodies

Since v6.0.1, a body is held in memory only when it is small, and everything larger is relayed as it arrives:

| Body | Held in memory | Relayed as it arrives |
|---|---|---|
| Request | `Content-Length` up to 1 MiB | `Content-Length` over 1 MiB, chunked uploads, gRPC |
| Response | `Content-Length` up to 1 MiB, or up to `Cache.MaxEntryBytes` when the response may be cached | `Content-Length` over that, chunked, unknown length, SSE, gRPC |

- A large body keeps its `Content-Length` in both directions. The gateway compresses a large response
  (`Compression`) as it streams, which turns it into a chunked one.
- `MaxRequestBodySize` is a 64-bit value; `0` means no limit. A declared `Content-Length` over the limit is
  answered with `413` before any of the body is read.
- A streamed request body is not retried on another origin once any of it was sent, because it cannot be read
  again. The first origin's answer (or a `502`) is returned. Bodies held in memory are retried as before, and
  so is a large response with a retryable status: it is discarded unread and the request goes to another
  origin.
- An origin whose body ends before its declared `Content-Length`, or that goes quiet for `IdleTimeoutMs`, has
  its response cut off. The client connection is closed so the client can tell the response is incomplete.
- Request history records the size of a large response and the placeholder `[streamed body: N bytes]` in
  place of its content. Request bodies that are streamed are not captured.

#### Origins that answer early

An origin may answer before it has read the whole request body, for example to refuse an upload with `401`, `404`, or
`413`. Since v7.6.1 the client gets that answer, whether the origin closes the connection or keeps it open:

- With a status of 400 or more, no more of the body is sent to the origin. With any other status the body goes on, because
  the origin may still be reading it, until the origin closes the connection or takes nothing for 10 seconds.
- The answer is an ordinary response: a `4xx` is neither retried nor counted against the origin, unless
  `RetryOnStatusCodes` names it; a `5xx` follows the [RetryPolicy](#retrypolicy) and passive health. A streamed body is not
  sent again.
- The HTTP/1.1 connection to the origin is closed, not used again.
- An HTTP/1.1 client that is still sending gets the response with `Connection: close`. Switchboard discards the rest of the
  body while it sends the response and up to 64 MiB or 5 seconds after it, then closes the connection. An HTTP/2 or HTTP/3
  client keeps its connection.
- An origin that closes the connection without answering is a failed origin, as before: `502`.

Two cases cannot be recovered. An origin that closes its connection with unread data can lose the part of its response that
its system has not yet sent, and the response is then cut off; a short response is not affected. And a client that sends
its whole body before it reads may see a reset when more than the 64 MiB or 5 seconds above is left to send.

gRPC calls are relayed as before: both sides may send at the same time.

### Compression

Compresses proxied responses for clients that accept it. Off by default. The gateway picks the encoding from
the request's `Accept-Encoding` header: the highest q-value wins, ties go to the order of `Encodings`, `*`
covers encodings the client does not name, `q=0` refuses one, and `x-gzip` counts as `gzip`.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Turn compression on |
| `Encodings` | string[] | `["Brotli", "Gzip"]` | `Brotli`, `Gzip`, `Deflate` | Encodings offered, in order of preference. Duplicates are dropped; null or empty restores the default |
| `Level` | string | `Fastest` | `Fastest`, `Optimal`, `SmallestSize` | CPU cost against size. `Fastest` keeps most of the savings at the lowest cost and suits a gateway |
| `MinSizeBytes` | int | `1024` | 0-10,485,760 | Buffered responses smaller than this are sent uncompressed. Not checked for chunked responses, whose size is unknown |
| `ContentTypes` | string[] | see below | at most 64 | Response types to compress: `type/subtype`, `type/*`, `type/*+suffix`, or `*/*`. Parameters such as `charset` are ignored. Null restores the default |
| `CompressStreaming` | bool | `true` | | Compress chunked responses as one stream, flushing after every chunk so each one still arrives as soon as the origin sends it |
| `DecompressRequests` | bool | `false` | | Decode compressed request bodies before forwarding them (see [Request bodies](#request-bodies)). Independent of `Enabled` |
| `MaxDecompressedRequestBytes` | long | `104857600` (100 MiB) | 0-2,147,483,647 | Largest decoded request body; `0` leaves only `MaxRequestBodySize` |

The default `ContentTypes` are `text/*`, `application/json`, `application/*+json`, `application/x-ndjson`,
`application/xml`, `application/*+xml`, `application/javascript`, `application/graphql-response+json`, and
`image/svg+xml`. Images, video, archives, and fonts are already compressed and are left out.

A response is sent unchanged, whatever the settings, when:

| Case | Skip reason (metric label) |
|---|---|
| The request is `HEAD`, or the status is 1xx, `204`, or `304` | `no_body` |
| The response is server-sent events (`text/event-stream`) | `event_stream` |
| The status is `206`, or the origin sent `Content-Range` | `range` |
| The origin already set a `Content-Encoding` other than `identity` | `already_encoded` |
| The origin sent `Cache-Control: no-transform` | `no_transform` |
| The `Content-Type` is not in `ContentTypes` | `content_type` |
| The response is chunked and `CompressStreaming` is false | `streaming` |
| A buffered body is smaller than `MinSizeBytes` | `too_small` |
| The client accepts none of the offered encodings | `not_accepted` |
| The response is gRPC | `grpc` |

When a response is compressible by type, Switchboard adds `Accept-Encoding` to `Vary` (even if this client
gets it uncompressed), so caches keep the variants apart. A compressed response gets `Content-Encoding`, loses
`Content-Length` (it no longer matches), and a strong `ETag` becomes weak (`W/"..."`), because the bytes
differ from the origin's. Request history shows the response's `Content-Encoding` as `<token> (applied by
gateway)`.

> **Security: BREACH.** Over HTTPS, compressing a response that reflects attacker-controlled input next to a
> secret (a CSRF token, for example) lets an attacker recover the secret from the compressed sizes. Leave
> compression off for such endpoints, or keep secrets out of compressed bodies. APIs that return only public
> data, or no secrets in the body, are not affected.

```json
"Compression": {
  "Enabled": true,
  "Encodings": [ "Brotli", "Gzip" ],
  "Level": "Fastest",
  "MinSizeBytes": 1024,
  "CompressStreaming": true,
  "DecompressRequests": true,
  "MaxDecompressedRequestBytes": 104857600
}
```

#### Request bodies

By default request bodies are forwarded exactly as the client sent them, `Content-Encoding` included. With
`DecompressRequests`, a body sent with `Content-Encoding` `gzip` (or `x-gzip`), `br`, or `deflate` (zlib, as HTTP
defines it), or a list of them such as `gzip, br`, is decoded first: the origin receives the decoded body with
no `Content-Encoding` and a matching `Content-Length` (or chunked, for a chunked upload). This is for origins that
cannot read compressed request bodies. It does not depend on `Enabled`, which compresses responses.

- **Other encodings** (`zstd`, for example, or a list with any coding the gateway does not decode) are forwarded
  unchanged, header included, so an origin that understands them still can.
- **Buffered bodies** (a `Content-Length` up to 1 MiB, and HTTP/2 and HTTP/3 bodies with no larger declared
  length) are decoded once, before an origin is chosen, so a retry sends the same decoded bytes. **Streamed
  bodies** (chunked uploads, and bodies that declare a `Content-Length` over 1 MiB) are decoded as they stream,
  and reach the origin chunked.
- **Size.** The decoded size is limited to the smaller of the endpoint's `MaxRequestBodySize` and
  `MaxDecompressedRequestBytes` (when set). A body that expands past it is answered with `413`
  (policy label `body_too_large`), before it reaches the origin for a buffered body, and before any of the
  excess does for a chunked one. This protects origins from compression bombs: a few kilobytes of gzip can
  expand to gigabytes. `MaxRequestBodySize` is also still checked against the compressed `Content-Length`.
- **Bad data.** A body that is not valid for its coding is answered with `400` (policy label
  `bad_content_encoding`). A compressed stream that simply ends early is not detected by .NET's decoders; the
  origin receives what could be decoded.
- **gRPC** calls are never decoded: gRPC compresses each message itself (`grpc-encoding`).
- Request history captures the decoded body. Each decoded request counts once in
  `switchboard_decompressed_requests_total` (by endpoint and encoding).
- A body read for the [decision hook](#request-bodies-in-the-hook) is decoded before the hook, so the hook sees
  the decoded bytes.

### Cache

Stores origin responses and answers later requests for the same URL from the store, as a shared cache under
[RFC 9111](https://www.rfc-editor.org/rfc/rfc9111). Off by default. What is stored, and for how long, follows
the origin's `Cache-Control`, `Expires`, `ETag`, `Last-Modified`, and `Vary`; the endpoint settings only add a
default lifetime, extra vary headers, and limits. The store is set globally in
[ResponseCache](#responsecache-store). [CACHING.md](CACHING.md) explains caching end to end.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Turn caching on |
| `MaxEntryBytes` | int | `1048576` (1 MiB) | 1-67,108,864 | Larger bodies are relayed but not stored |
| `DefaultTtlSeconds` | int | `0` | 0-31,536,000 | Lifetime of a response that has no `max-age`, `s-maxage`, or `Expires`. `0` stores such a response only when it has a validator, and then revalidates it on every use |
| `VaryHeaders` | string[] | `[]` | at most 16 | Request headers that select separate entries, in addition to the origin's `Vary` (for example a tenant header the origin does not name) |
| `CacheAuthenticated` | bool | `false` | | Use the cache for authenticated requests. Even then, a response to an authenticated request (an `Authorization` header, or a key that passed the endpoint's authentication) is stored only when it has `public`, `s-maxage`, or `must-revalidate` |
| `StaleRetentionSeconds` | int | `3600` | 0-604,800 | How long an entry with an `ETag` or `Last-Modified` is kept after it goes stale, so it can be revalidated with a `304` instead of fetched again |
| `CoalesceMisses` | bool | `true` | | Concurrent misses for one URL wait for the first one's response instead of all going to the origin |
| `StaleWhileRevalidateSeconds` | int | `0` | 0-604,800 | Seconds past expiry during which a stale entry is served at once (`X-Cache: STALE`) while one request refreshes it from the origin. The origin's `stale-while-revalidate` directive takes precedence. `0` is off |
| `StaleIfErrorSeconds` | int | `0` | 0-604,800 | Seconds past expiry during which a stale entry is served (`X-Cache: STALE`) instead of an error when the origin fails. The origin's `stale-if-error` directive takes precedence. `0` is off |

**What is cached.** `GET` responses with status 200, 203, 204, 300, 301, 308, 404, 405, 410, 414, or 501 and
a known size up to `MaxEntryBytes`. `HEAD` is answered from a `GET`'s entry. The key is the endpoint, the
host and scheme, the path and query as sent, and the values of the vary headers. The stored body is the
origin's; [Compression](#compression) is applied each time an entry is sent, so one entry serves every
`Accept-Encoding`.

Never stored (the reason is the `switchboard_cache_not_stored_total` label):

| Case | Reason |
|---|---|
| Status not in the list above | `status` |
| Body larger than `MaxEntryBytes` | `too_large` |
| Streamed response (chunked, SSE, or unknown length) | `streaming` |
| `Cache-Control: no-store` | `no_store` |
| `Cache-Control: private` | `private` |
| `Set-Cookie` in the response | `set_cookie` |
| `Vary: *` | `vary_star` |
| The request had `Authorization` and the response has no `public`, `s-maxage`, or `must-revalidate` | `authorization` |
| No lifetime and no validator | `not_fresh` |
| The store refused or failed the write (unreachable, full without an eviction policy, or larger than the memory store's cap) | `store_failed` |

**Requests that skip the cache** (`X-Cache: BYPASS`): `Cache-Control: no-store`, gRPC, and authenticated
requests (an `Authenticated` route, or any `Authorization` header) unless `CacheAuthenticated` is true.
Other methods never use the cache, and a successful (2xx or 3xx) `POST`, `PUT`, `PATCH`, or `DELETE` deletes
the cached responses for its URL on every caching endpoint before the response is sent.

**Request directives.** `no-cache`, `max-age=0`, and `Pragma: no-cache` (without `Cache-Control`) go to the
origin, revalidating when the entry has a validator. `max-age=N` refuses entries older than N seconds.
`only-if-cached` returns `504` when nothing fresh is cached, without asking the origin.

**Revalidation.** A stale entry with an `ETag` or `Last-Modified` is revalidated: the gateway sends
`If-None-Match` or `If-Modified-Since`, and on `304` refreshes the entry's headers and lifetime and sends the
stored body. The client's own conditional headers are not forwarded on a cacheable request; the gateway
answers them, from the entry or from the origin's full response, with `304` when they match.

**Stale entries.** With `StaleWhileRevalidateSeconds` (or the origin's `stale-while-revalidate`), an entry
that expired less than that long ago is sent at once and then refreshed from the origin, one refresh per entry
at a time. With `StaleIfErrorSeconds` (or `stale-if-error`), it is sent instead of an error when the origin
cannot answer (no origin, connection failure, timeout, `500`, `502`, `503`, `504`). Neither applies to
responses marked `must-revalidate`, `proxy-revalidate`, or `no-cache`. See
[CACHING.md](CACHING.md#serving-stale-entries).

**Response headers.** `X-Cache` on `GET` and `HEAD` responses from the cache or the origin (not on other methods, or on errors Switchboard
generates): `HIT` (from the cache), `MISS` (from
the origin), `REVALIDATED` (from the cache after a `304` from the origin), `STALE` (an expired entry, see
above), or `BYPASS`. A hit or stale answer also carries `Age`. CORS, rate limit, and response-phase [HeaderRules](#headerrules) are applied to hits as to origin
responses, and `x-sb-origin-id` names the origin that produced the entry. Remove `X-Cache` with a response
header rule if you do not want it exposed.

> **Security.** Only enable caching on endpoints whose responses are the same for everyone, or that say
> otherwise with `Vary`, `private`, or `no-store`. The cache trusts the origin's headers. `CacheAuthenticated`
> exists for APIs that mark shared responses `public`; with it, a response the origin wrongly marks `public`
> can be served to other users.

Entries can be listed in aggregate and purged through the management API: `GET /cache` and
`POST /cache/purge` (see [REST_API.md](REST_API.md#response-cache)). With the `Memory` store each Switchboard
instance has its own cache, so a purge (and the invalidation after a `POST`) clears only the instance that
handled it; use the `PepperX` or `Redis` store when several instances must share one cache and purge it
together.

```json
"Cache": {
  "Enabled": true,
  "DefaultTtlSeconds": 30,
  "VaryHeaders": [ "X-Tenant" ],
  "MaxEntryBytes": 1048576
}
```

### PinningRules

`PinningRule[]`, default `[]`. Explicit assignments of key values (users, tenants, devices) to an origin,
evaluated before every other selection step in list order. The first enabled rule that lists the request's
key value decides.

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | bool | `true` | Evaluate the rule |
| `Name` | string | `null` | Display name, used in logs |
| `KeySource` | [key source](#request-key-sources) | `Header` | Where the key comes from. `Global` is not allowed |
| `KeyName` | string | `null` | Name for `Header`, `Cookie`, `Query`, `RouteParameter` |
| `Values` | string[] | `[]` | Key values pinned by the rule (case-sensitive). At least one, none empty |
| `Origin` | string | required | Origin identifier. Must be bound to the endpoint |
| `Fallback` | `Pool` \| `Reject` | `Pool` | When the origin is unhealthy, ejected, drained, unbound, or already tried: `Pool` falls back to normal selection; `Reject` answers `503 ServiceUnavailable` |

Pinned requests increment `switchboard_pinned_requests_total`.

```json
"PinningRules": [
  { "Name": "acme to eu-1", "KeySource": "RouteParameter", "KeyName": "tenant", "Values": [ "acme", "globex" ], "Origin": "eu-1", "Fallback": "Pool" },
  { "Name": "regulated", "KeySource": "Header", "KeyName": "x-tenant", "Values": [ "bank-7" ], "Origin": "dedicated-1", "Fallback": "Reject" }
]
```

### History

`HistoryPolicy`, default `null` (inherit). How many of the endpoint's requests are written to request history.
`null` inherits the default, which records every request. The global `RequestHistory.Enable` setting still
turns all recording off, whatever this policy says.

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | bool | `true` | Record the endpoint's requests. `false` records nothing, errors included |
| `SampleRate` | number | `1.0` | Fraction of requests recorded, chosen at random per request. Clamped to 0.0 to 1.0 |
| `AlwaysRecordErrors` | bool | `true` | Record every response with a status from 400 to 599 whatever `SampleRate` says |
| `Redaction` | object | `null` | Redaction rules for this endpoint's records (v7.4.0); see [Redaction](#redaction). `null` uses only the global `RequestHistory.Redaction.Rules` |

Records are written off the request path: the gateway puts each record on a bounded queue
(`RequestHistory.QueueCapacity`, default 10000) and one background writer saves them, up to
`RequestHistory.BatchSize` records (default 100) per database transaction. The writer waits at most
`RequestHistory.BatchMaxWaitMs` (default 50) for a batch to fill, so a record is stored about that long after
the request ends. If the database rejects a batch, its records are stored one at a time and only the ones that
still fail are dropped. When the queue is full the record is dropped, never the request. `switchboard_history_records_total` counts each decision by
`outcome`: `written`, `sampled_out`, `disabled`, `dropped`.

```json
"History": { "Enabled": true, "SampleRate": 0.1, "AlwaysRecordErrors": true }
```

#### Redaction

`HistoryRedactionPolicy`, default `null`. Added in v7.4.0. Rules that remove or obscure parts of a request before
its history record is stored. The global rules are `RequestHistory.Redaction.Rules` in the settings; this policy adds
rules for one endpoint (or, on `Listeners.Http[].History`, for the endpoints of a listener that set no `History`).
The effective `History` policy is resolved as before (endpoint, then listener, then the default), and its rules run
after the global ones.

| Field | Type | Default | Description |
|---|---|---|---|
| `Rules` | array | `[]` | `RedactionRule` list, at most 32, run in order after the global rules |
| `ReplaceGlobalRules` | bool | `false` | Use only these rules, not `RequestHistory.Redaction.Rules` |

Each `RedactionRule`:

| Field | Type | Default | Description |
|---|---|---|---|
| `Target` | string | `RequestHeader` | `RequestHeader`, `ResponseHeader`, `QueryParameter`, `ClientIp`, `Path`, `RequestBody`, or `ResponseBody` |
| `Name` | string | `null` | Header or query parameter name, compared without regard to case. Headers, and query parameters, need `Name` or `NamePattern`; the other targets take neither |
| `NamePattern` | string | `null` | Regular expression matched against names, without regard to case. A rule with both matches either |
| `Action` | string | `Delete` | `Delete`, `Hash`, `Mask`, or `Replace` (below) |
| `Pattern` | string | `null` | `Replace` only: regular expression whose matches are replaced. `null` replaces the whole value |
| `Replacement` | string | `null` | `Replace` only: text written for each match (`$1` and the like refer to groups); `null` writes `[redacted]` |
| `IPv4PrefixLength` | int | `24` | `Mask` only: bits of an IPv4 address kept, 0 to 32 (clamped) |
| `IPv6PrefixLength` | int | `64` | `Mask` only: bits of an IPv6 address kept, 0 to 128 (clamped) |

| Action | Result |
|---|---|
| `Delete` | The header or query parameter is left out; a body or the client address is stored as null. Not allowed on `Path` |
| `Hash` | `hmac:` and the first 16 lowercase hex digits of HMAC-SHA256 of the value, so equal values still group together and the value cannot be read back. The key is `RequestHistory.Redaction.HashKey`; when that is not set, a key derived (HKDF-SHA256) from `Management.SecretEncryptionKey`, so hashes stay the same across restarts and on every instance sharing the settings |
| `Mask` | Each comma-separated IP address is cut to its prefix and written as a range (`203.0.113.0/24`, `2001:db8:1:2::/64`); a port is dropped, an IPv4-mapped IPv6 address counts as IPv4, and a value that is not an address becomes `[redacted]`. Headers, query parameters, and `ClientIp` only |
| `Replace` | Matches of `Pattern` (or the whole value) become `Replacement` |

Regular expressions use .NET's non-backtracking engine (no backreferences or lookarounds) with a 250 ms timeout; a
value whose match times out is stored as `[redacted]`. `Name`, `NamePattern`, `Pattern`, and `Replacement` are at most
1024 characters. Query parameter names are compared decoded; `Hash` and `Mask` work on the decoded value and
`Replace` on the encoded one.

Redaction runs once, when the record is built, so the original never reaches the database. The built-in credential
redaction (`Authorization`, `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, and the endpoint's API key
header and query parameter stored as `[redacted]`) runs first and is not affected by `ReplaceGlobalRules`. Each value
a rule changed is listed in the record's `Redactions` (`Target`, `Name`, `Action`); the built-in redaction adds no
entries. The same rules apply, whether or not history is recorded, to the slow request list and the client
breakdown of [analytics](ANALYTICS.md#privacy) (`ClientIp`, `Path`), and to the client address, path, query string,
and headers in Switchboard's gateway log lines, and to the `url.path` of the span Switchboard starts for a request it
rejects. The Watson web server's request spans (`client.address`, `network.peer.address`, `url.path`, `url.query`)
use the global rules only, since the web server records them without knowing the endpoint. Not covered: TCP endpoints (`Redaction` on a TCP
`History` is ignored), management history, and the request summaries and hook contexts handed to an embedding
application, which see the original values.

```json
"History": {
  "Redaction": {
    "Rules": [
      { "Target": "QueryParameter", "Name": "email", "Action": "Hash" },
      { "Target": "ClientIp", "Action": "Mask", "IPv4PrefixLength": 24, "IPv6PrefixLength": 48 },
      { "Target": "Path", "Action": "Replace", "Pattern": "/users/[^/]+", "Replacement": "/users/{id}" },
      { "Target": "RequestHeader", "NamePattern": "^x-internal-", "Action": "Delete" }
    ],
    "ReplaceGlobalRules": false
  }
}
```

The endpoint routes and `PUT /settings` refuse invalid rules with `400`; `/config/validate` reports them as
`InvalidEndpointPolicy`, `ListenerHistoryRedactionInvalid`, or `RequestHistoryRedactionInvalid`.

TCP endpoints (`TcpEndpoints[].History`) and TCP listeners (`Listeners.Tcp[].History`) take the same policy for
their connection log lines and [session history](ANALYTICS.md) records. `Enabled` false writes
no open or close line and no session record (`TcpSessionHistory.Enable` turns off the records only), `SampleRate` keeps that fraction of connections (decided once when the connection opens,
so a connection logs both lines or neither), and `AlwaysRecordErrors` keeps the close line of a connection that
ended with a reset even when it was sampled out. Resolution is the same: endpoint, then listener, then log every
connection. Metrics, spans, and the lines for rejected connections and failed origin connects are not affected,
and `RequestHistory.Enable` does not turn connection logs off. See [README.md](../README.md#tcp-proxy).

### Hooks

`EndpointHooksPolicy`, never null; the default names no hooks. Added in v7.1.0. Hooks are code that runs for an
endpoint: a [Python, JavaScript, or C# script](SCRIPTING.md) (v7.5.0; C# v7.6.0), or .NET code that an application embedding Switchboard
registers on `SwitchboardDaemon.Callbacks`. The policy never holds the code, only a key that names it, so the same
`policies_json` works in a standalone server and an embedded one. To run a script, set `DecisionHandler` to its name. A key
that names neither a script nor a registered handler gets the `HookHandlerNotRegistered` warning (see
[Validation](#validation)). The dashboard edits the script and `DecisionBodyLimitBytes`, and `ResponseModeRules` (v7.2.0);
it shows the other fields read-only. The management API and the settings file accept it like any other policy.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `DecisionHandler` | string | `null` | 1-64 of `A-Z a-z 0-9 _ - . :` | Name of a [script](SCRIPTING.md) (v7.5.0), or key of the decision handler. When set, the delegate registered under the key in `Callbacks.DecisionHandlers` (v7.2.0), else `Callbacks.DecideRequest`, runs for every route of the endpoint and receives the key. The key also selects the endpoint's entries in `Callbacks.ResponseTransforms`, `Callbacks.EventTransforms`, and `Callbacks.ChunkTransforms` (v7.2.0) |
| `DecisionTimeoutMs` | int | `null` | 100-60,000 | Time the hook gets per request; `null` uses `Callbacks.HookTimeoutMs` (default 5000) |
| `DecisionBodyLimitBytes` | long | `0` | 0-256 MiB | Largest request body read into memory so the hook can see and replace it. `0` reads nothing for the hook. See [Request bodies in the hook](#request-bodies-in-the-hook). The maximum was 16 MiB before v7.2.0 |
| `DecisionBodyBufferUnknownLength` | bool | `false` | | Also read a request body sent without `Content-Length` (chunked) for the hook, up to `DecisionBodyLimitBytes`; without it such a body is `Streamed`. v7.2.0 |
| `DecisionBodyRoutes` | object | `{}` | at most 64 patterns | HTTP method to route patterns (endpoint route syntax) whose bodies are read for the hook; empty means every route. Methods match without regard to case |
| `WebSocketInterceptor` | string | `null` | as `DecisionHandler` | Key of a WebSocket interceptor factory in `Callbacks.WebSocketInterceptors`. When set, WebSocket connections are relayed message by message through it; see [WebSocket interception](#websocket-interception) |
| `WebSocketMaxMessageBytes` | int | `1048576` | 1 KiB-256 MiB | Largest WebSocket message an interceptor is handed, after reassembly; a larger one closes the connection with `1009`. The maximum was 64 MiB before v7.2.0 |
| `RequestBodyFilter` | bool | `false` | | Allow the decision to run a [request body filter](#request-body-filters) over the request body (v7.3.0). Needs `DecisionHandler`. The filter is `Callbacks.RequestBodyFilters[key]`, else `Callbacks.FilterRequestBody` |
| `RequestBodyFilterRoutes` | object | `{}` | at most 64 patterns | HTTP method to route patterns (endpoint route syntax) on which a filter may run; empty means every route (v7.3.0) |
| `ResponseModeRules` | array | `[]` | at most 32 rules | Rules (`ContentType`, `Mode`) for a decision that asks for `ResponseMode` `ByContentType` without rules of its own; first match wins, and empty uses the defaults. See [Response transforms](#response-transforms). v7.2.0 |

Numbers outside their range are clamped. A malformed key, an invalid method, an invalid route pattern, or an invalid
response mode rule is rejected with `400` like other policy errors; `POST /config/validate` reports an invalid
rule with code `InvalidResponseModeRule`. Hook keys follow one rule everywhere (v7.1.0): 1 to 64 ASCII
letters, digits, `_`, `-`, `.`, or `:`, case-sensitive. The same rule applies to a TCP endpoint's `Handler`
([REST_API.md](REST_API.md)); both validators share `HookKeyRules.IsValid`.

The three inspection ceilings (`DecisionBodyLimitBytes`, `WebSocketMaxMessageBytes`, and a decision's
`ResponseBufferLimitBytes` and `StreamItemLimitBytes`) go up to 256 MiB since v7.2.0. Each is a per-request (or
per-message) limit, so many requests near the ceiling at once can hold a lot of memory. The hook buffer budget
bounds the total:

- `SwitchboardSettings.HookBuffers.MaxTotalBytes` (default `0`, no limit; at most 64 GiB) is the most bytes all
  hook buffers of one daemon may hold together: request bodies read for the decision hook, responses read for a
  `Buffered` transform (including `BufferUnknownLength`), the single pending event or line of an `EventStream` or
  `Lines` stream, and intercepted WebSocket messages being reassembled. It is read when the daemon starts (a change
  needs a restart), and each daemon in a process has its own budget.
- Space is reserved before bytes are read and released when the request, stream item, or message is done, whether
  it succeeded or not. A reservation that does not fit is refused, never waited for: a decision body is
  `OverBudget` (see [Request bodies in the hook](#request-bodies-in-the-hook)), a buffered response follows
  `OnUnbufferableResponse`, an event or line fails the stream as one over the item limit, and a WebSocket closes
  with `1013` (see [WebSocket interception](#websocket-interception)).
- Metrics: `switchboard_hook_buffer_bytes` (up-down counter, bytes reserved now) and
  `switchboard_hook_buffer_rejections_total` (counter, label `kind`: `decision_body`, `response`, `event`, `line`,
  `websocket`, and `request_filter` since v7.3.0).
- `POST /config/validate` warns with `LargeHookBuffer` when an endpoint's `DecisionBodyLimitBytes` (with a decision
  handler) or `WebSocketMaxMessageBytes` (with an interceptor) is above 64 MiB while `MaxTotalBytes` is `0`. A
  decision's own `ResponseBufferLimitBytes` is chosen per request in code and cannot be checked ahead of time.

```json
"Hooks": {
  "DecisionHandler": "tenant-gate",
  "DecisionTimeoutMs": 1500,
  "DecisionBodyLimitBytes": 65536,
  "DecisionBodyRoutes": { "POST": [ "/rpc", "/v1/{tenant}/batch" ] },
  "RequestBodyFilter": true,
  "RequestBodyFilterRoutes": { "PUT": [ "/v1/{tenant}/objects/{*key}" ] },
  "ResponseModeRules": [
    { "ContentType": "text/event-stream", "Mode": "EventStream" },
    { "ContentType": "application/x-ndjson", "Mode": "Stream" },
    { "ContentType": "*/*", "Mode": "Buffered" }
  ]
}
```

#### The decision hook

The decision hook runs at step 7a of the [evaluation order](#request-evaluation-order). IP filtering,
maintenance, the HTTP/1.0 block, and authentication have already run; rate limiting, the body size check, the
affinity cookie, the WebSocket upgrade, the cache, and origin selection have not. On routes in the
`Authenticated` group the legacy `AuthenticateAndAuthorize` callback runs first. A legacy denial ends the request
there, and the hook sees the allowed result in `LegacyAuth`. CORS preflights that Switchboard answers itself
never reach the hook; a proxied `OPTIONS` request does.

The hook returns a `GatewayDecision`, and Switchboard does one of two things with it:

- `Respond(status, contentType, body, headers)` answers the request with any status from 200 to 599 and never
  contacts an origin. `x-sb-request-id`, the CORS headers, the response-phase header rules, and compression are
  still applied, and the answer is recorded in history and analytics with response source `Hook`.
- `Continue()` lets the request through. The decision may add a `RewritePath` and `RewriteQuery` (applied after
  `RewriteUrls`), `SetHeaders` and `RemoveHeaders` (applied after the request header rules; a blocked header is
  still never sent), an `Identity` and `Claims` (they replace the authentication identity for rate limits,
  affinity, pinning, `{identity}`, and the `AuthContextHeader`), and an opaque `State` that later hooks receive.
  Rewrites apply to every retry attempt.
- On an endpoint with the [Cache](#cache) enabled, a `Continue` decision that sets `RewritePath`, `RewriteQuery`,
  `SetHeaders`, `RemoveHeaders`, or `ReplaceBody` bypasses the cache for that request (no lookup, no store, no
  stale-while-revalidate refresh, `X-Cache: BYPASS`), because the cache key is the client's URL and the rewrite may
  differ per caller. The decision opts back in by setting `CacheVaryKey` (1 to 256 characters, no control
  characters): the request is then cached under the URL plus that key, so only requests with the same key share
  entries. The key must determine everything the rewrite depends on (for example the tenant). See
  [CACHING.md](CACHING.md#decision-hooks-that-rewrite-requests).

Either kind can carry `HistoryTags` (up to 8 pairs, stored with the request's history record and filterable)
and `CaptureBodies = false`, which keeps that request's bodies out of history.

The hook fails closed. An exception, a null result, or a decision that fails validation (for example a
`RewritePath` with a `..` segment, or a `SetHeaders` entry for `Host`) answers `500`; a timeout answers `504`. An
endpoint that names a handler with no `DecisionHandlers` entry while `DecideRequest` is unassigned answers `503`. The log line carries the request
ID and never the headers, body, or state. A client that goes away while the hook runs cancels the hook's token and
ends the request as a client disconnect, like one that leaves while the origin answers: status `499` in history,
analytics, and the completion summary (error category `client_disconnected`), hook outcome `cancelled`, and no
hook error counted. [EMBEDDING.md](EMBEDDING.md) has the full callback reference and an
example.

A `Continue` decision can also ask for a [response transform](#response-transforms) with `ResponseMode`.

#### Request body filters

Since v7.3.0 a `Continue` decision can set `RequestBodyFilterMode` to `Inspect` or `Transform` on an endpoint with
`RequestBodyFilter`, on a route covered by `RequestBodyFilterRoutes`. The application's filter (a `Stream` that wraps
the client's body) then sees every byte before the origin does. It can hold bytes back, change them (`Transform`), or
refuse the body part way through by throwing `GatewayRequestBodyRejectedException`, which aborts the upstream request
(the origin never receives the end of the body) and answers the client with the exception's status, content type,
body, and headers. `Inspect` keeps the client's framing and must hand on exactly the bytes it read; `Transform`
output goes to the origin chunked. A body already in memory is filtered at step 9a, before any origin is contacted; any
other body as it is sent, at step 15, and is never retried once refused. Over HTTP/1.1 the rest of a refused body is
read and discarded (up to 64 MiB or 5 seconds) before the answer, so a client that writes its whole body first still
reads the response; over HTTP/2 and HTTP/3 only the request's stream is reset, with `NO_ERROR`. gRPC calls and
WebSocket upgrades cannot be filtered. [EMBEDDING.md](EMBEDDING.md#request-body-filters) has the full contract, the
failure table, and an example.

#### Request bodies in the hook

Request bodies stream past the hook by default. An endpoint lets the hook see them by setting
`DecisionBodyLimitBytes`, and can narrow that to some routes with `DecisionBodyRoutes`. The hook's context then
reports one of five `BodyState` values:

| `BodyState` | When | What happens to the body |
|---|---|---|
| `None` | The request has no body | |
| `Buffered` | The route is covered, the request is not gRPC, and its `Content-Length` (or, with `DecisionBodyBufferUnknownLength`, the whole chunked body) is within both `DecisionBodyLimitBytes` and `MaxRequestBodySize` | Read into memory before the hook and handed over in `Body`. It is sent to the origin from memory, with a `Content-Length`, and can be retried |
| `TooLarge` | As `Buffered`, but the length is over `DecisionBodyLimitBytes` or `MaxRequestBodySize`, a chunked body runs past the limit while it is read, or the decoded body is over `DecisionBodyLimitBytes` | Nothing more is read. It streams to the origin as usual (a chunked body with the bytes already read sent first, byte for byte), or is answered `413` at step 9 when over `MaxRequestBodySize` |
| `Streamed` | `DecisionBodyLimitBytes` is `0`, the route is outside `DecisionBodyRoutes`, a chunked upload without `DecisionBodyBufferUnknownLength`, or any gRPC call | Nothing is read. It streams to the origin as usual |
| `OverBudget` (v7.2.0) | As `Buffered`, but the [hook buffer budget](#hooks) cannot hold the body: refused before reading a `Content-Length` body, or once a chunked body passes it while being read | Nothing more is read. It streams to the origin as usual, like `TooLarge`. The hook may answer it itself, for example with `503` |

Notes:

- HTTP/2 and HTTP/3 bodies up to 1 MiB are already in memory when routing starts. The hook gets them without a
  second read. A larger one that declares its length is read once, here, when within the limit.
- With `Compression.DecompressRequests` and a `Content-Encoding` the gateway decodes, the body is decoded before
  the hook, and the hook sees the decoded bytes. A body that cannot be decoded gets `400`; one that decodes past
  the limit of [Request bodies](#request-bodies) gets `413`. Neither reaches the hook.
- `ReplaceBody(body, contentType)` sends a new body on every attempt, with its own `Content-Length`. Only a
  `Buffered` body can be replaced; replacing any other fails the request with `500`. A decoded body's replacement
  is sent without the client's `Content-Encoding`. Without decoding, the client's `Content-Encoding` is kept, so a
  hook that replaces an encoded body with plain bytes also removes that header with `RemoveHeaders`.
- A buffered body is retried under the usual [RetryPolicy](#retrypolicy) rules, including bodies over 1 MiB that
  would otherwise stream and not be retried.
- Request history captures a buffered body as received (decoded when decoded), not the replacement, under the
  endpoint's capture settings. `CaptureBodies = false` on the decision keeps it out.
- Reading the body takes as long as the client takes to send it, before the hook's timeout starts.
- With `DecisionBodyBufferUnknownLength` (v7.2.0), a chunked body is read as it arrives until it ends or passes
  the limit (the smaller of `DecisionBodyLimitBytes` and `MaxRequestBodySize`). One that ends within it is
  `Buffered` and sent to the origin from memory with a `Content-Length` instead of chunked. One that passes it is
  `TooLarge` and streams to the origin chunked, the bytes already read first, so the origin receives the client's
  bytes exactly. The reservation grows with each chunk the client sends, so it can pass the limit by up to one
  chunk before reading stops. A client that goes away while its body is read ends the request as a client
  disconnect (`499`) without running the hook. WebSocket upgrades are never read.
- A buffered body is reserved against the hook buffer budget from before it is read until the request ends. A body
  that was already in memory (an HTTP/2 or HTTP/3 body up to 1 MiB, or one the `AuthenticateAndAuthorize`
  callback read) is not counted, and neither is a decoded copy.

#### Response transforms

A decision can ask for the origin's response to pass through the application on its way back (v7.1.0), by setting
`ResponseMode` on a `Continue` decision. The decision chooses per request; the only endpoint setting is
`Hooks.ResponseModeRules`, used by `ByContentType`. Each callback below is the entry under the endpoint's handler
key in `ResponseTransforms`, `EventTransforms`, or `ChunkTransforms` when there is one (v7.2.0), else the single
delegate named. A decision whose callback is missing is answered `500` before the origin is contacted.

| `ResponseMode` | What the application sees | Callback |
|---|---|---|
| `None` (default) | Nothing; the response is relayed as before | |
| `HeadersOnly` | The status and headers; it may change the headers (for example rewrite `Location`). The body streams as usual | `TransformResponse` |
| `Buffered` | The status, headers, and whole body; it may change all three. Only for a response with a `Content-Length` up to `ResponseBufferLimitBytes` (default 1 MiB, at most 256 MiB since v7.2.0, 64 MiB before) | `TransformResponse` |
| `EventStream` | Each complete server-sent event of a `text/event-stream` response; it may forward, change, or drop each one, and add events before and after it. Events are parsed across reads, up to `StreamItemLimitBytes` (default `ResponseBufferLimitBytes`) per event | `TransformEvent` (and `TransformResponse`, if assigned, for the head) |
| `Stream` (v7.2.0) | The body as it arrives, one read (`ChunkFraming` `Raw`, up to 16 KiB) or one line (`Lines`, up to `StreamItemLimitBytes`) at a time; it may forward, replace, or drop each one, and add bytes before and after it. Sent chunked | `TransformChunk` (and `TransformResponse`, if assigned, for the head) |
| `ByContentType` (v7.2.0) | One of the four above, chosen when the origin's headers arrive by the first rule whose content type matches the origin's `Content-Type`: the decision's `ResponseModeRules`, else the endpoint's `Hooks.ResponseModeRules`, else the defaults (`text/event-stream` to `EventStream`, `application/x-ndjson` to `Stream`, `*/*` to `Buffered`). No match is `HeadersOnly` | Each mode's callback; every mode a rule names needs its own |

Rules:

- Order: the transform sees the final origin response after hop-by-hop headers are stripped and before step 16
  (`x-sb-*`, CORS, `RateLimit-*`, the affinity cookie, response header rules) and step 17 (compression), so it
  cannot remove what Switchboard adds and compression applies to what it returns. `Content-Length` is computed
  from the body it returns.
- For `Buffered`, `EventStream`, `Stream`, and `ByContentType`, the origin is asked for `Accept-Encoding:
  identity`. If the origin compresses anyway, a `Buffered` body in gzip, deflate, or br is decoded for the
  transform (and its `Content-Encoding` removed); a compressed event stream or streamed body cannot be parsed.
- A response `Buffered` cannot hold (no `Content-Length`, over the limit, more than the
  [hook buffer budget](#hooks) has left (v7.2.0), or an encoding it cannot decode), or a compressed stream, follows `OnUnbufferableResponse`: `PassThrough` (default) relays it untouched with
  `HeadersOnly` semantics, `Fail502` answers `502` `BadGateway` and counts policy `response_unbufferable`, and
  `Stream` (v7.2.0) sends it through `TransformEvent` (event streams) or `TransformChunk` (anything else) instead,
  answering `502` when that callback is missing or the body is compressed. A `Buffered` transform takes
  precedence over the 1 MiB large-response relay up to its own limit.
- With `BufferUnknownLength` (v7.2.0), a `Buffered` body without `Content-Length` is read into memory when it ends
  within `ResponseBufferLimitBytes`. A longer one follows `OnUnbufferableResponse`, with the bytes already read
  sent first, byte for byte. So does one that passes what the hook buffer budget has left while it is read.
- Streams are relayed strictly in turn: one read, one transform call, one write. Nothing is queued in between, so
  a slow client slows the origin through TCP flow control, and memory per stream is one read buffer plus at most
  one pending event or line.
- With `NotifyStreamEnd` (v7.2.0), the event or chunk transform is called once more when the origin's body ends
  normally, so it can add trailing data. Items a transform adds count against `StreamItemLimitBytes`.
- Responses without a body (`HEAD`, `204`, `304`) get `HeadersOnly` semantics in every mode: the transform's
  context has `Mode` `HeadersOnly` (and `RequestedMode` what the decision asked for), and it may change only the
  headers. gRPC responses, WebSocket upgrades, `Respond` answers, responses Switchboard generates, and cache hits
  are never transformed.
- `HEAD` with a `Buffered` or `EventStream` transform keeps the origin's `Content-Length`: the length of the
  untransformed body, not of what a `GET` would return after the transform. A `HEAD` has no body to transform, and
  the transform cannot know the transformed length without one. Clients that need the exact length of a
  transformed resource use `GET`. (Before v7.1.0 every proxied `HEAD` answered `Content-Length: 0`.)
- A request whose decision sets a `ResponseMode` other than `None` bypasses the [Cache](#cache): no lookup, no
  store (`X-Cache: BYPASS`). A response deferred for a [retry](#retrypolicy) is never transformed; the transform
  runs once, on the response that is sent.
- Server-sent events: an event the transform leaves unchanged is sent byte for byte. A changed event keeps its
  unchanged lines as they were and writes changed lines as `name: value` with the origin's line ending. Blank
  lines between events and a leading byte order mark pass through. An unfinished event at the end of the stream
  is dropped, as browsers drop it. An event over the limit fails the stream (`502` before any byte, reason
  `event_too_large`), and so does a line or added chunk over the limit in `Stream` mode (reason `item_too_large`).
  An event or line the hook buffer budget cannot hold fails the stream the same way (v7.2.0).
- Failures are closed. Before any byte is sent, an exception or an invalid result answers `500` and a timeout
  (`Callbacks.HookTimeoutMs`, per response, per event, or per chunk) answers `504`. Once an event stream or a
  streamed body has started, a failing event or chunk closes the client connection so the client sees the stream end early. The origin is not counted
  as failed for passive health checks.
- Request history records the response as sent to the client, after the transform.

#### WebSocket interception

An endpoint whose `Hooks.WebSocketInterceptor` names a key relays its WebSocket connections message by message
instead of byte by byte. The upgrade goes through the whole pipeline first, decision hook included, and the
factory registered under the key creates one interceptor per connection, after the origin has answered `101`.
The interceptor sees every complete text and binary message from either side, with fragments reassembled, and
forwards it, replaces it, drops it, answers the side it came from, or closes the connection. Ping, pong, and
close frames are handled by Switchboard and never reach it.

- The upgrade request reaches the origin without `Sec-WebSocket-Extensions`, so `permessage-deflate` is never
  negotiated and no compressed frames arrive. The subprotocol still passes through.
- A message larger than `WebSocketMaxMessageBytes` closes both sides with `1009`.
- A message the [hook buffer budget](#hooks) cannot hold while it is reassembled closes both sides with `1013`
  ("Try again later") instead (v7.2.0), and counts verdict `over_budget` in
  `switchboard_ws_messages_intercepted_total`. The first 4 KiB of each connection's buffer is not counted;
  growth beyond it is reserved before the bytes are read, and released when the buffer shrinks back after a large
  message and when the connection ends.
- An interceptor that throws, returns no verdict, or passes `Callbacks.HookTimeoutMs` closes both sides with
  `1011`. So does a factory that throws or returns null.
- A key with no factory registered answers the upgrade with `503` before anything reaches the origin.
- Shutdown closes intercepted connections with `1001` as soon as the listeners stop accepting, so clients
  reconnect elsewhere instead of holding the drain open.

[EMBEDDING.md](EMBEDDING.md#websocket-interception) has the API, the verdicts, and an example.

---

### LoadBalancingKey

`LoadBalancingKeyPolicy` (7.4.0), never null. The key for the `Hash` load-balancing mode (`LoadBalancingMode`
`Hash`): requests are mapped onto the active tier by weighted rendezvous hashing of this key, so a key keeps
reaching the same origin while it is available, and only the keys of an origin that leaves move (to the origin that
ranked next for them). Ignored for every other mode. See
[Hash load balancing](LOAD_BALANCING.md#hash-load-balancing).

| Field | Type | Default | Description |
|---|---|---|---|
| `KeySource` | [key source](#request-key-sources) | `ClientIp` | Where the key comes from. `Global` is not allowed |
| `KeyName` | string | `null` | Name for `Header`, `Cookie`, `Query`, `RouteParameter` (required for them) |
| `Fallback` | `LoadBalancingMode` | `RoundRobin` | Mode for requests whose key is missing or empty. Any mode but `Hash` |

Unlike [Affinity](#affinity) (sticky sessions), which runs before the mode and falls back to the client IP, the
hash is the mode itself: it runs after pinning rules, learned affinity, canary headers, priority tiers, the
affinity cookie, and sticky sessions, and a request without the key never falls back to the client IP.

```json
"LoadBalancing": "Hash",
"LoadBalancingKey": { "KeySource": "Cookie", "KeyName": "tenant", "Fallback": "LeastConnections" }
```

### Action, Respond, and Redirect

v7.4.0. What the endpoint does with a request once its policies pass. `Proxy` (the default) sends it to an origin
as before. `Respond` and `Redirect` answer it from the endpoint itself, with no origin: a `robots.txt`, a
`security.txt`, a `410 Gone` for a retired API version, or a redirect to moved documentation. These fields are part
of the endpoint's policy set (stored with the other policies; no database column).

| Field | Type | Default | Description |
|---|---|---|---|
| `Action` | `Proxy`, `Respond`, `Redirect` | `Proxy` | What the endpoint does |
| `Respond` | object or `null` | `null` | The answer for `Respond` (`null` answers an empty `200`) |
| `Redirect` | object or `null` | `null` | The redirect for `Redirect` (required for that action) |

`Respond` (`StaticResponse`, also used by [ResponseRules](#responserules)):

| Field | Type | Default | Description |
|---|---|---|---|
| `StatusCode` | int | `200` | Status, clamped to 200-599 |
| `ContentType` | string | `text/plain; charset=utf-8` | `Content-Type` of the body. One value, no line breaks |
| `Body` | string or `null` | `null` | Body template; at most 256 KiB. `null` sends no body |
| `Headers` | object | `{}` | Response headers, name to value template; at most 32. Not hop-by-hop or framing headers, not `Content-Type` (use `ContentType`) |

`Redirect` (`RedirectResponse`, also used by response rules):

| Field | Type | Default | Description |
|---|---|---|---|
| `StatusCode` | int | `302` | `301`, `302`, `303`, `307`, or `308` |
| `Location` | string | `/` | Location template: an absolute `http://`, `https://`, or `{scheme}://` URL, or a path that starts with one `/` |
| `PreserveQuery` | bool | `false` | Append the request's query string to the location (with `&` when the location has a query) |

A redirect has no body.

**Templates.** Bodies, header values, and locations use the [template variables](#template-variables), plus:

- A bare `{name}` is the route parameter `name` (the same as `{route:name}`), so `/docs/{*rest}` gives `{rest}`. A
  catch-all value has no leading `/`: `/docs/guide/intro` gives `guide/intro`. Built-in names win: a route parameter
  called `path` is reached only as `{route:path}`.
- `{status}` is the status being sent (for a response rule, the origin's status).

`/config/validate` warns (`TemplateRouteParameterUnknown`) when a bare name is not a parameter of any of the
endpoint's routes; at runtime it is sent as written (percent-encoded in a `Location`). `{route:name}` expands to an empty
string instead.

**Escaping.** Values are escaped for where they land, so a request cannot change the shape of the answer:

- Body with a `ContentType` that contains `json`: JSON string escaping (place variables inside quotes); `html` or
  `xml`: HTML encoding (`<`, `>`, `&`, `"`, `'`); anything else: inserted as is.
- Header values: control characters, carriage returns and line feeds included, are removed.
- `Location`: values are percent-encoded for the part of the URL they land in (path, query, or fragment), so they
  cannot add a query, a fragment, a line break, or a host. A `%` that starts a valid escape is kept. Values in the
  host part of an absolute location must expand to a host name or address with an optional port; anything else
  answers `500` (policy `redirect_invalid`). A relative location that expands to start with `//` is reduced to one
  `/`, so it never becomes a protocol-relative (open) redirect. The template itself cannot contain user information
  (`@`) or a backslash in the host part.

**Order.** The action runs after the IP filter, maintenance, `BlockHttp10`, authentication, the decision hook, the
rate limit, and the body size check (step 9b in the [evaluation order](#request-evaluation-order)), and before
request decompression, body filters, the affinity cookie, WebSockets, the response cache, and origin selection. The
answer is decorated like every response Switchboard generates: `x-sb-request-id`, CORS, `RateLimit-*` headers,
response-phase [HeaderRules](#headerrules), and [Compression](#compression). `HEAD` gets the headers and
`Content-Length` of the `GET`, without a body. `OPTIONS` is handled as for any endpoint: a CORS preflight is
answered from the policy; an `OPTIONS` request on one of the endpoint's `OPTIONS` routes gets the static answer;
otherwise `204` with `Allow`. An HTTP/1.1 request body that was not read is discarded and the connection is closed
after the answer, as for other early answers.

**Origins.** A `Respond` or `Redirect` endpoint must not have origins: the management API refuses to map an origin to
it (`400 InvalidEndpointAction`), and refuses to change an endpoint with mappings to one of these actions (delete
the mappings first). Settings that only concern origins are kept but have no effect, and `/config/validate` lists
them as `StaticEndpointIgnoredPolicy` warnings: `RetryPolicy.WaitForOriginMs`, `RetryPolicy.RetryOnStatusCodes`,
`Timeouts`, `Affinity`, `Cache`, `PinningRules`, `ResponseRules`, and `Hooks.ResponseModeRules`. Keeping them (rather
than refusing them) means an endpoint can be switched to `Respond` for a while and back without losing them. Such
endpoints are never reported as having no healthy origin.

**Recording.** Analytics source `Static`, counter `StaticResponses`; telemetry
`switchboard_static_responses_total{endpoint, action, status}`; request history tag `sb.action` (`Respond` or
`Redirect`) when the record has room for it. A static `4xx` or `5xx` is not counted as a rejection.

```json
{
  "Identifier": "robots",
  "Unauthenticated": { "ParameterizedUrls": { "GET": ["/robots.txt"], "HEAD": ["/robots.txt"] } },
  "Action": "Respond",
  "Respond": {
    "StatusCode": 200,
    "ContentType": "text/plain; charset=utf-8",
    "Body": "User-agent: *\nDisallow: /admin/\n",
    "Headers": { "Cache-Control": "public, max-age=86400" }
  }
}
```

```json
{
  "Identifier": "docs-moved",
  "Unauthenticated": { "ParameterizedUrls": { "GET": ["/docs/{*rest}"] } },
  "Action": "Redirect",
  "Redirect": { "StatusCode": 301, "Location": "https://example.com/docs/{rest}", "PreserveQuery": true }
}
```

### ResponseRules

v7.4.0. An ordered list of rules that replace an origin's response before any of its body is sent. The first rule
that matches applies; none matching leaves the response exactly as it was. At most 32 rules. Empty by default.

| Field | Type | Default | Description |
|---|---|---|---|
| `Name` | string or `null` | `null` | Label in telemetry and history; letters, digits, `_`, `-`, `.`; at most 64; unique within the endpoint. Unnamed rules are labeled `#1`, `#2`, ... |
| `Match` | object | | What the rule matches (below) |
| `Action` | `Respond`, `Redirect`, `Template`, `Forward` | `Respond` | What it does |
| `Respond` | `StaticResponse` | `null` | The answer for `Respond` (required; [fields](#action-respond-and-redirect)) |
| `Redirect` | `RedirectResponse` | `null` | The redirect for `Redirect` (required) |
| `Template` | object | `null` | For `Template`: `StatusCode` (`0`, the default, keeps the origin's status, and then `Match.StatusCodes` must be within 400-599; otherwise 400-599) |
| `Forward` | object | `null` | For `Forward` (required): `Origin` (identifier of an HTTP origin; it need not be mapped to the endpoint) and `Path` (path template starting with one `/`; `null` sends the request's own path and query) |

`Match`:

| Field | Type | Default | Description |
|---|---|---|---|
| `StatusCodes` | string | `404` | Status codes and ranges, for example `404`, `500-599`, `404,410,502-504` |
| `Header` | string or `null` | `null` | Optional response header the rule also requires |
| `Operator` | match operator | `Present` | `Present`, `Absent`, `Equals`, `NotEquals`, `Prefix`, `Suffix`, `Contains`, `Regex` ([MatchConditions](#matchconditions); `In` and `Cidr` are not allowed) |
| `Value` | string or `null` | `null` | The value to compare; required except for `Present` and `Absent`. A `Regex` must be supported by the non-backtracking engine |
| `IgnoreCase` | bool | `true` | Case-insensitive comparison |

Actions:

- `Respond`: the `StaticResponse`, templated as for a [Respond endpoint](#action-respond-and-redirect); `{status}` is
  the origin's status.
- `Redirect`: the `RedirectResponse`.
- `Template`: Switchboard's standard error body for the status (and any [ErrorResponses](#errorresponses) template
  for it), as if Switchboard had generated the error. Use it to hide an origin's own error pages.
- `Forward`: the request is sent once more, to the named origin, and that origin's response is relayed. A forward is
  a single attempt: no origin selection, no retries or failover, and no response rules on the forwarded response (so
  rules cannot loop). The forwarded response is not stored in the cache and nothing is learned from it for
  affinity. When the origin is unhealthy, ejected, or draining, or the forward fails, the answer is `502`, or `504` when it times out (policy
  `response_rule_forward_failed`), or a stale cache entry under stale-if-error. A `Forward` rule is skipped (the next
  rule may match) when the request body was streamed to the first origin and cannot be sent again (chunked uploads,
  bodies over 1 MiB, gRPC). Forwarding to a fixed fallback origin was chosen over re-running the endpoint's own origin
  selection because a second pass through selection, retries, and rules is hard to bound and easy to loop; for "try
  another origin of this endpoint", use `RetryPolicy.RetryOnStatusCodes`.

Interactions:

- **Retries and failover** run first. A rule sees only the final response: one that is not retried (retries
  exhausted, not retryable, or the last origin).
- **Stale-if-error** wins: when a stale cache entry will be served for a `500`, `502`, `503`, or `504`, no rule is
  applied.
- **Cache**: an intercepted response is never stored, and the cache's revalidation `304` is never intercepted. A
  background (stale-while-revalidate) refresh that gets a matching response stores nothing and keeps the stale entry.
- **Response transforms** (decision `ResponseMode`) do not run on a replaced response; they run on a forwarded one.
- **Learned affinity** is not learned from an intercepted response.
- **Passive health**: the origin's own status is recorded, so an intercepted `5xx` still counts toward ejection.
- **gRPC** requests and responses and **WebSocket** upgrades are never intercepted.
- **HEAD**: the replacement is sent with its headers and `Content-Length`, without a body.
- **Decorations**: `x-sb-request-id`, CORS, `RateLimit-*`, the affinity cookie, response-phase header rules, and
  compression apply to the replacement as to any generated response. `x-sb-origin-id` is not sent (except for
  `Forward`, which names the forward origin). Unsafe methods invalidate the cache as they would have.
- The origin's body is not read: the connection to the origin is closed rather than drained.

**Recording.** Analytics source `Intercepted`; counter `ResponseRuleMatches` (listener, endpoint, origin); telemetry
`switchboard_response_rules_total{endpoint, rule, action, origin_status}`; the proxy span gets
`switchboard.response_rule`, `switchboard.response_rule.action`, and `switchboard.response_rule.origin_status`; request
history tags `sb.response_rule`, `sb.rule_action`, and `sb.origin_status` when the record has room (at most 8 tags; a
decision hook's tags come first). The history record's status is the status sent.

```json
"ResponseRules": [
  {
    "Name": "friendly-404",
    "Match": { "StatusCodes": "404" },
    "Action": "Respond",
    "Respond": {
      "StatusCode": 404,
      "ContentType": "text/html; charset=utf-8",
      "Body": "<h1>Not found</h1><p>{path} does not exist.</p>"
    }
  },
  {
    "Name": "maintenance",
    "Match": { "StatusCodes": "503", "Header": "X-Maintenance", "Operator": "Present" },
    "Action": "Redirect",
    "Redirect": { "StatusCode": 302, "Location": "https://status.example.com/" }
  },
  { "Name": "hide-errors", "Match": { "StatusCodes": "500-599" }, "Action": "Template" }
]
```

## Origin policies

### HealthCheckRules

Extra criteria for the origin's active health check (`HealthCheckMethod` / `HealthCheckUrl`). With the
defaults, any 2xx after following redirects is healthy, as in v5.

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `ExpectedStatusCodes` | string | `null` | | Healthy statuses as codes and ranges, for example `200-299,301`. When set, redirects are not followed, so 3xx can be matched |
| `BodyContains` | string | `null` | | Text the body must contain (ordinal, first 64 KiB) |
| `Headers` | object | `{}` | | Extra request headers sent with each probe |
| `HostHeader` | string | `null` | | `Host` header for the probe, for origins that route by virtual host |
| `Port` | int | `0` | 0-65,535 | Probe this port instead of the traffic port. `0` uses the origin's port |
| `TimeoutMs` | int | `1000` | 100-60,000 | Probe timeout. Keep it at or below the origin's `HealthCheckIntervalMs`: a larger value is reported with the warning `HealthCheckTimeoutExceedsInterval` (v7.2.0) |

Origins that share a probe target (method, scheme, host, port, URL, and rules) share a single monitor, probed at
the smallest `HealthCheckIntervalMs` among them. The interval itself is an origin field (default 10000, minimum
250 since v7.2.0, 1000 before; a smaller value throws `ArgumentOutOfRangeException` in code and is refused with
`400` by the management API). A check never starts while the previous check of the same target is still running:
when a check takes longer than the interval, the next one starts as soon as it finishes. That is why a `TimeoutMs`
above the interval is worth a warning: a target that runs to the timeout is checked less often than configured.

```json
"HealthCheckMethod": "GET",
"HealthCheckUrl": "/healthz",
"HealthCheckRules": {
  "ExpectedStatusCodes": "200,204",
  "BodyContains": "\"status\":\"ok\"",
  "Headers": { "x-health-token": "s3cret" },
  "HostHeader": "orders.internal",
  "Port": 9090,
  "TimeoutMs": 2000
}
```

### Connection

Each origin gets a pooled, keep-alive connection set (`SocketsHttpHandler`).

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Protocol` | enum | `Http11` | `Http11`, `Http2`, `Http3`, `MatchClient` | HTTP version used for requests and health checks to this origin (see below) |
| `ProtocolFallback` | bool | `true` | | Use a lower version when the origin does not negotiate the chosen one (HTTP/2 over https, HTTP/3). When false the attempt fails instead |
| `DnsRefreshSeconds` | int | `300` | 0-86,400 | Maximum lifetime of a pooled connection; afterwards the hostname is re-resolved on the next connection. `0` keeps connections until they go idle |
| `IdleConnectionSeconds` | int | `90` | 1-3,600 | Idle time before a pooled connection is closed |
| `MaxConnections` | int | `0` | 0-100,000 | Maximum concurrent connections; `0` is unlimited (bounded in practice by `MaxParallelRequests`) |
| `ExpandAddresses` | bool | `false` | | Resolve the hostname every `DnsRefreshSeconds` and balance over one instance per A/AAAA address (`origin@address`), each with its own health, ejection, drain, and pool connected to its address (`Host` and TLS keep the hostname). Not with `Http3`. See [Origins expanded from DNS](LOAD_BALANCING.md#origins-expanded-from-dns) |
| `MaxAddresses` | int | `64` | 1-1,024 | Most instances kept when `ExpandAddresses` or `Srv` is on; the lowest addresses in ordinal order win (for `Srv`, the lowest SRV priority first) |
| `Srv` | object | `null` | | 7.4.0. Discover instances from DNS SRV records; see [Connection.Srv](#connectionsrv). Not with `ExpandAddresses` or `Http3` |

The proxy's HTTP client does not follow redirects (a 3xx from the origin is returned to the client) and does
not store cookies (`Set-Cookie` from the origin goes to the client; nothing is replayed on later requests).

`Protocol` values:

| Value | `Ssl: true` origin | `Ssl: false` origin |
|---|---|---|
| `Http11` | HTTP/1.1 | HTTP/1.1 |
| `Http2` | HTTP/2 negotiated with ALPN; HTTP/1.1 if the origin declines and `ProtocolFallback` is true | HTTP/2 with prior knowledge (h2c). There is no negotiation, so the origin must accept h2c; an HTTP/1.1-only origin fails with `502` |
| `Http3` | HTTP/3 over QUIC; lower versions if QUIC fails and `ProtocolFallback` is true. Needs QUIC support (libmsquic) on the host | Rejected by validation |
| `MatchClient` | The client's version (HTTP/1.0 maps to 1.1) | HTTP/1.1 |

Health checks use the same version (`MatchClient` probes with HTTP/1.1). The negotiated version is recorded as
the `protocol` label of `switchboard_origin_requests_total` (`1.1`, `2`, `3`, or `unknown` when no response
arrived) and as `network.protocol.version` on the proxy span. HTTP/3 needs libmsquic, which the Docker image
includes; on Windows 11 and Windows Server 2022 it is built in, and on macOS it is not available.

```json
"Connection": { "DnsRefreshSeconds": 60, "IdleConnectionSeconds": 90, "MaxConnections": 200, "Protocol": "Http2", "ProtocolFallback": true }
```

#### Connection.Srv

`OriginSrvSettings` (7.4.0), default `null` (off). The origin's instances come from the SRV records of `Name`: one
instance per target address and port (`origin@address:port`), each with its own health checks, ejection, drain,
and pool, connected to the SRV port (`Host` and TLS keep the origin's `Hostname`). SRV priority picks the active
group within the mapping's priority; SRV weight scales the instances' weights. See
[Origins discovered from DNS SRV](LOAD_BALANCING.md#origins-discovered-from-dns-srv).

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Name` | string | required | DNS name | SRV owner name, for example `_https._tcp.api.example.com` (trimmed; a trailing dot is removed) |
| `Resolvers` | string[] | `[]` | at most 8 | DNS servers to ask, in order: `address`, `address:port`, or `[IPv6]:port`. Empty uses the host's resolvers |
| `MinRefreshSeconds` | int | `5` | 1-3,600 | Shortest time between lookups, even when the record TTL is shorter |
| `MaxRefreshSeconds` | int | `300` | 1-86,400 | Longest time between lookups, even when the TTL is longer. Not less than `MinRefreshSeconds` |
| `TimeoutMs` | int | `2000` | 100-30,000 | Time each resolver has to answer one query |

```json
"Connection": { "Protocol": "Http2", "Srv": { "Name": "_https._tcp.api.internal.example.com", "Resolvers": [ "10.0.0.53" ] } }
```

#### Connection.Tls

TLS to an `Ssl: true` origin: proxied requests, WebSocket tunnels, and health checks. Ignored for http origins.

| Field | Type | Default | Description |
|---|---|---|---|
| `ValidateCertificate` | bool | `true` | The origin's certificate must chain to a trusted root and name the server. `false` accepts any certificate: the connection is still encrypted, but the origin is not authenticated. For development only |
| `TrustedCaCertificateFile` | string | `null` | A PEM file of CA certificates trusted for this origin in addition to the system's roots, for origins with certificates from a private CA. A certificate from another CA, or one that names another host, is still refused |
| `ServerName` | string | `null` | The name sent in SNI and checked against the certificate, when it differs from `Hostname` (an origin reached by IP address, or a front end that routes on SNI). It is also the `Host` header of requests and health checks to the origin, with the port when it is not 443 (a health check's `HostHeader` still wins). A request header rule that sets `Host`, or the endpoint's `PreserveHost`, changes the `Host` but not the SNI name: see [Origin Host header and PreserveHost](#origin-host-header-and-preservehost) |
| `ClientCertificateFile` | string | `null` | A client certificate presented to the origin (mutual TLS): a PEM certificate, with its key in `ClientKeyFile`, or a PKCS#12 (`.pfx`, `.p12`) file holding both. The key must not be password-protected; protect the file with permissions |
| `ClientKeyFile` | string | `null` | The PEM private key of a PEM `ClientCertificateFile`. Empty when the key is in the certificate file or the certificate is PKCS#12 |

Files are paths on the Switchboard host (mount them into the container). They are read when an origin's
connections are first made, so after replacing a file, save the origin again (or restart) to use it; saving an
https origin checks that its files can be read. A file that cannot be read fails that origin's requests with
`502` and its health checks, and is read again on the next request once it is fixed.

```json
"Connection": {
  "Protocol": "Http2",
  "Tls": {
    "TrustedCaCertificateFile": "/certs/internal-ca.pem",
    "ServerName": "orders.internal.example.com",
    "ClientCertificateFile": "/certs/gateway.pem",
    "ClientKeyFile": "/certs/gateway.key"
  }
}
```

---

## Credential API key scoping

`Credential.ApiKeyEndpoints` (`string[]`, default `[]`) lists the endpoint identifiers a credential may call
as an API key, or `*` for every endpoint. An empty list means the credential is not a gateway API key. The
endpoint must enable `Authentication.ApiKey` with `UseCredentialStore: true`, the credential must be active
and unexpired, and Switchboard must run with a database (the credential store lives there). The client sends
the credential's `BearerToken` in the API key header.

```json
POST /_sb/v1.0/credentials
{
  "UserGUID": "770e8400-e29b-41d4-a716-446655440002",
  "Name": "partner-acme",
  "Active": true,
  "IsReadOnly": true,
  "ApiKeyEndpoints": [ "orders-api", "catalog-api" ]
}
```

A credential with a non-empty `ApiKeyEndpoints` list is **gateway-only**: the management API rejects its
token with `401`. Credentials with an empty list are management API tokens and are never accepted as gateway
API keys. Keeping gateway keys under a dedicated user (one per partner or application) makes them easy to
find, rotate, and revoke together.

---

## Origin Host header and PreserveHost

Endpoint `PreserveHost` (bool, default `false`) sends the client's `Host` header (or the HTTP/2 and HTTP/3
`:authority`) to the origin unchanged. The `Host` sent to the origin is the first of:

1. The value of the last request-phase [HeaderRules](#headerrules) rule that sets or adds `Host`.
2. The client's `Host`, when `PreserveHost` is on.
3. The origin's `Connection.Tls.ServerName`, with the port when it is not 443.
4. The origin's `Hostname:Port`.

The same order applies to proxied requests, gRPC calls, and WebSocket upgrades. `X-Forwarded-Host` still
carries the client's host in every case.

A TLS origin keeps its own name for SNI and certificate validation when the `Host` comes from steps 1 or 2:
`Connection.Tls.ServerName`, else `Hostname`. HTTP/1.1 sends the `Host` header; HTTP/2 and HTTP/3 send it as
`:authority`.

- **The `Host` names the origin's own server** (its host name, ignoring the port and case, is the TLS name):
  the request uses the origin's usual connection pool, since SNI and the certificate check come out the same.
  Every `Connection.Protocol` works as usual, `Http3` included.
- **The `Host` names another server**: .NET's HTTP client takes the TLS server name from the `Host` header, so
  Switchboard opens these connections itself (TCP connect and TLS handshake with the origin's TLS settings, in
  a separate connection pool per origin) and sends the request over them. The request keeps its `https`
  scheme, so HTTP/2 requests carry `:scheme https`. HTTP/2 is negotiated with ALPN on that connection, and with
  `ProtocolFallback` an `Http2` origin that offers only `http/1.1` is reached over HTTP/1.1. Limits of this
  path:
  - `Connection.Protocol` `Http3` is sent as HTTP/2 (with `ProtocolFallback`, HTTP/2 or HTTP/1.1; without it,
    HTTP/2 is required). .NET opens QUIC connections itself, with no hook to make them, and takes their TLS
    server name (and `:authority`) from the `Host` header, so HTTP/3 cannot carry one name in `:authority` and
    another in SNI. Each such request is counted in `switchboard_origin_http3_downgrades_total{origin}`, and a
    warning is logged at most once an hour per origin. To keep HTTP/3, send a `Host` that names the origin's
    TLS server (set `Connection.Tls.ServerName` to the name clients use, if the origin's certificate covers it).
  - Connections are pooled per `Host` value, so with `PreserveHost` each distinct client host opens its own
    connections to the origin.

---

## Dot segments in paths: PreservePathDotSegments

Endpoint `PreservePathDotSegments` (bool, default `false`, v7.2.0) is for origins that treat the path after a
prefix as an opaque key, such as object stores, where `a/../b` and `./x` are legal key names.

By default (and in every version before v7.2.0) the gateway resolves `.` and `..` segments when it builds the
request to the origin, percent-encoded ones (`%2E%2E`) included: a request for `/b/a/../k` matches routes as
`/b/a/../k` but reaches the origin as `/b/k`. A decision hook's `RewritePath` with a `.` or `..` segment fails the
request with `500`. Static `RewriteUrls` results are resolved the same way.

With `PreservePathDotSegments` on:

- The path and query go to the origin exactly as received or rewritten (by `RewriteUrls` or a decision's
  `RewritePath`): dot segments and percent-encoding are kept. This applies to HTTP/1.1, HTTP/2, and HTTP/3
  requests to the origin and to WebSocket upgrades.
- A decision's `RewritePath` may contain `.` and `..` segments. It must still start with `/` and contain no `?`,
  `#`, or control characters (before or after percent-decoding). `GatewayDecisionContext.PreservePathDotSegments`
  tells the hook which rule applies.
- Nothing else changes: route matching, host and condition matching, the IP filter, authentication, rate limits,
  and every other path-based policy still see the path as received.

**Security.** Keep it off for origins that resolve dot segments themselves. For such an origin a path such as
`/public/../admin` matches a `/public/{*rest}` route (and its policies) and is then served as `/admin`. The
configuration check reports the warning `PreservePathDotSegmentsWithPrefixPolicy` for an endpoint with the flag
whose routes include a prefix (catch-all) route and span both the unauthenticated and the authenticated group.

```json
{
  "Identifier": "objects",
  "PreservePathDotSegments": true,
  "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/bucket/{*key}" ] } },
  "OriginServers": [ "object-store" ]
}
```

---

## WebSocket proxying

No configuration is needed. A `GET` request with `Upgrade: websocket` that matches an endpoint route runs
the full pipeline (host and condition matching, IP filter, maintenance, authentication, rate limit, origin
selection including pinning, sticky keys, and the affinity cookie) and is then tunneled to the chosen origin:

- The upgrade request is sent to the origin with the same forwarding headers, API key stripping, JWT claim
  headers, and request-phase header rules as any request. `Sec-WebSocket-*` headers, including the
  subprotocol, pass through.
- The origin's `101` response is relayed with `x-sb-origin-id`, `x-sb-request-id`, the affinity
  `Set-Cookie`, and response-phase header rules; frames are then relayed in both directions until either
  side closes.
- Learned affinity, the origin's `RateLimitRequestsThreshold`, retry backoff, and the retry budget do not apply to upgrades.
- Response-phase header rules act only on the headers Switchboard adds to the `101`. They cannot change or remove the
  origin's, and no CORS or `RateLimit-*` headers are added.
- Connect failures are retried against another origin up to `MaxRetries`; a timeout on the last attempt
  returns `504`, other failures `502`. `Timeouts.ConnectTimeoutMs` bounds the connect (default: `TimeoutMs`,
  else 10 seconds), `ResponseHeadersTimeoutMs`/`TimeoutMs` bound the handshake (default 30 seconds), and
  `IdleTimeoutMs` closes a tunnel with no traffic.
- If the origin answers the upgrade with a non-`101` status, that response (including a chunked or
  close-delimited body) is relayed to the client.
- WebSocket upgrades are supported over HTTP/1.1 only; an upgrade over HTTP/2 or HTTP/3 receives `400`.
- With `Hooks.WebSocketInterceptor` (v7.1.0), messages instead of bytes are relayed after the `101`, and an
  application interceptor decides what happens to each one; extensions are not offered to the origin. See
  [WebSocket interception](#websocket-interception).
- Request history records the handshake, not the frames. Metrics:
  `switchboard_websocket_connections_total`, `switchboard_websocket_connections_active`, and
  `switchboard_websocket_bytes_total` (direction `client_to_origin` / `origin_to_client`).
- Watson's own `WebSockets` setting on a listener is unrelated and stays disabled.

---

## gRPC proxying

gRPC needs HTTP/2 to the origin, and HTTP/2 (or HTTP/3, for clients that use it) from the client. Turn on HTTP/2 for the listener (`Protocols.EnableHttp2` on its
`Listeners.Http` entry, plus
`EnableHttp2Cleartext` for plaintext h2c, or TLS) and set the origin's [`Connection.Protocol`](#connection) to
`Http2`. Routes are the gRPC method paths, for example `POST /my.package.Service/{method}` or `POST /{*rest}`.
A request is treated as gRPC when it arrives over HTTP/2 or HTTP/3 with `Content-Type: application/grpc` (or
`application/grpc+proto` and similar); no other setting is needed.

- **Supported:** unary, server-streaming, client-streaming, and bidirectional calls. Messages are relayed in
  both directions as they are sent: a request message reaches the origin while the client's stream is still
  open, and a reply reaches the client while the origin's stream is open. The origin's trailers
  (`grpc-status`, `grpc-message`, and custom trailers) reach the client, as does a Trailers-Only response. The
  client's `TE: trailers` is sent on to the origin, and `grpc-timeout` and other metadata are forwarded like any
  header.
- **Not supported:** gRPC-Web is not translated. [Response rules](#responserules), response transforms, request body filters,
  and the [cache](#cache) do not apply to gRPC calls. A [decision hook](#the-decision-hook) or [script](SCRIPTING.md) runs for
  the request, without its body, and not for the response.
- **Request bodies are not captured or logged** for gRPC calls (they are streamed, so they can be read only
  once). An endpoint's `MaxRequestBodySize` is enforced as the messages stream: when the bytes received pass
  it, the call ends with `RESOURCE_EXHAUSTED` and nothing past the limit reaches the origin. Request trailers
  from the client are not forwarded (.NET's HTTP client cannot send them; gRPC clients do not use them).
- **Timeouts** apply to gRPC streams like any response: a long-lived stream that can stay quiet for longer than the
  endpoint's idle timeout needs a larger one. `TimeoutMs` and `ResponseHeadersTimeoutMs` run from the start of the call until
  the origin's response headers, also while the client is still sending. Raise them for client-streaming calls that take
  longer than that before the origin answers.
- **Gateway errors become gRPC statuses.** gRPC clients ignore the HTTP status, so on a gRPC call every error
  Switchboard generates is sent as HTTP `200` with `grpc-status` and `grpc-message` (percent-encoded) in the
  headers and no body, using the gRPC HTTP mapping:

  | Switchboard status | gRPC status |
  |---|---|
  | `400` (no matching endpoint) | `INTERNAL` (13) |
  | `401` | `UNAUTHENTICATED` (16) |
  | `403` | `PERMISSION_DENIED` (7) |
  | `404` | `UNIMPLEMENTED` (12) |
  | `413` (body over `MaxRequestBodySize`) | `RESOURCE_EXHAUSTED` (8) |
  | `429`, `502`, `503`, `504` | `UNAVAILABLE` (14) |
  | anything else | `UNKNOWN` (2) |

  `ErrorResponses` body templates do not apply to gRPC calls. An answer you define yourself, with a `Respond` or `Redirect`
  [endpoint](#action-respond-and-redirect), a `Maintenance` policy with its own `Body`, a decision hook, or a script, is sent as the plain HTTP response you gave, and gRPC
  clients derive a status from its HTTP status.
- **Never compressed** by the gateway (gRPC compresses messages itself), even when `application/grpc` is in
  `Compression.ContentTypes`; the skip reason is `grpc`.
- Retries follow the usual rules: gRPC calls are POSTs, so they fail over only when the origin never
  received them. Request history records the call; the response body is shown as a stream.
- Over HTTP/2, a streamed response (gRPC, SSE, or chunked) is sent without `Content-Length`.

---

## Listener protocols: HTTP/2, HTTP/3, and mTLS

Each entry in `Listeners.Http` is Watson's `WebserverSettings` plus an `Id`. Its protocol and TLS options apply
to that client-facing listener only, so one listener can offer HTTP/3 while another stays on HTTP/1.1. The
version used to reach each origin is the origin's [`Connection.Protocol`](#connection) (HTTP/1.1 by default).
The management listener takes its TLS from `Management.Ssl`.

```json
"Listeners": { "Http": [ {
  "Id": "default",
  "Hostname": "*",
  "Port": 8443,
  "Ssl": {
    "Enable": true,
    "PfxCertificateFile": "./certs/server.pfx",
    "PfxCertificatePassword": "changeit",
    "MutuallyAuthenticate": false,
    "AcceptInvalidAcertificates": false
  },
  "Protocols": {
    "EnableHttp1": true,
    "EnableHttp2": true,
    "EnableHttp2Cleartext": false,
    "EnableHttp3": false,
    "MaxConcurrentStreams": 100,
    "IdleTimeoutMs": 120000
  },
  "AltSvc": {
    "Enabled": false,
    "Port": 0,
    "Http3Alpn": "h3",
    "MaxAgeSeconds": 86400
  }
} ] }
```

| Setting | Default | Description |
|---|---|---|
| `Protocols.EnableHttp1` | `true` | HTTP/1.1 |
| `Protocols.EnableHttp2` | `false` | HTTP/2 over TLS, negotiated with ALPN (`h2`); use with `Ssl.Enable`. Verified by tests, including SSE and chunked responses |
| `Protocols.EnableHttp2Cleartext` | `false` | HTTP/2 with prior knowledge (h2c) on a plain-text listener. Verified by tests |
| `Protocols.EnableHttp3` | `false` | HTTP/3 over QUIC; requires TLS and QUIC support from the runtime (`System.Net.Quic`, which needs libmsquic on Linux). When QUIC is unavailable, Watson turns HTTP/3 and `Alt-Svc` off at startup. Not covered by Switchboard's tests |
| `Protocols.MaxConcurrentStreams` | `100` | Streams per HTTP/2 or HTTP/3 connection |
| `Protocols.IdleTimeoutMs` | `120000` | Idle connection timeout |
| `AltSvc.Enabled` | `false` | Advertise HTTP/3 to HTTP/1.1 and HTTP/2 clients with an `Alt-Svc` header |
| `Ssl.MutuallyAuthenticate` | `false` | Require a client certificate (mTLS). Watson 8.1.0 installs no custom validation callback, so the client certificate must chain to a CA trusted by the host operating system |
| `Ssl.AcceptInvalidAcertificates` | `true` | Does not make self-signed or untrusted client certificates work with `MutuallyAuthenticate`; install the issuing CA in the host's trust store instead |

Protocol and TLS settings require a restart. WebSocket upgrades work on HTTP/1.1 connections only.

For mTLS, set `MutuallyAuthenticate: true` and make sure the client certificates' issuing CA is trusted by the
host operating system (for example, installed in the container's CA store). Watson 8.1.0 requires a client
certificate but performs only the platform's default chain validation; there is no setting for a custom CA
bundle or for accepting self-signed client certificates.

---

## Listener certificates: Certificates

7.4.0. `Certificates` (a global settings section, restart required) chooses the certificate of every TLS listener
(and the management listener with `Management.Ssl`) per handshake from the server name the client sends (SNI):
a certificate stored for the exact name, then a wildcard for its parent (one label), then one issued on demand,
then the listener's own certificate (`PfxCertificateFile`, the `Acme` certificate, or an internal-CA default for
`localhost`, `127.0.0.1`, `::1`, and the listener's host name). Off by default: without host names, on-demand TLS,
or the internal CA, nothing changes. Certificates are stored in the `tls_certificates` table with their keys
encrypted, so every instance on the database serves them. The how-to for every path (Let's Encrypt, DNS-01,
on-demand TLS, the internal CA, trusting its root) is [CERTIFICATES.md](CERTIFICATES.md).

```json
"Certificates": {
  "HostNames": [ "shop.example.com", "*.apps.example.com", "localhost" ],
  "Issuer": "Acme",
  "IssuerRules": [ { "Pattern": "localhost", "Issuer": "Internal" }, { "Pattern": "IP", "Issuer": "Internal" } ],
  "MaxCertificates": 10000,
  "CheckIntervalSeconds": 300,
  "OnDemand": {
    "Enable": true,
    "AskUrl": "http://tenants.internal:8080/tls/allowed",
    "AskTimeoutMs": 5000,
    "AllowedNames": [],
    "HandshakeTimeoutMs": 10000,
    "MaxIssuancesPerMinute": 10,
    "MaxConcurrentIssuances": 2,
    "RefusedCacheSeconds": 300,
    "FailureCacheSeconds": 600
  },
  "InternalCa": {
    "Enable": true,
    "Name": "Switchboard Internal CA",
    "RootValidityDays": 3650,
    "IntermediateValidityDays": 365,
    "LeafValidityDays": 30,
    "PermittedNames": [ "localhost", "example.internal" ]
  }
}
```

| Field | Default | Notes |
|---|---|---|
| `HostNames` | `[]` | Names that get a certificate of their own, issued at startup when missing: host names, wildcards (ACME with DNS-01, or the internal CA), and with the internal CA, IP addresses and single labels. At most 1,000 |
| `Issuer` | `Acme` | `Acme` (the ACME service in `Acme`, with its challenge type; needs `Acme.Enable`) or `Internal` (needs `InternalCa.Enable`) for names no rule matches |
| `IssuerRules` | `[]` | `{ "Pattern", "Issuer" }` (`Issuer` defaults to `Internal`), first match wins. A pattern is an exact name, `*.suffix` (any depth below the suffix, not the suffix itself), `IP` (any IP address), an IP address, or a CIDR block |
| `MaxCertificates` | `0` | 0 to 1,000,000; 0 is no limit. A new on-demand certificate over the limit deletes the on-demand certificate used least recently; configured names are never deleted, and with only them left, on-demand names are refused |
| `CheckIntervalSeconds` | `300` | 10 to 86400. Renewal check, and reload of certificates other instances stored |
| `OnDemand.Enable` | `false` | Issue a certificate during the handshake for a name with none stored |
| `OnDemand.AskUrl` | none | `GET {AskUrl}?domain={name}`; only `200` allows. Errors and timeouts refuse |
| `OnDemand.AskTimeoutMs` | `5000` | 100 to 60000 |
| `OnDemand.AllowedNames` | `[]` | Patterns (as in `IssuerRules`) a name must match |
| `OnDemand.HandshakeTimeoutMs` | `10000` | 500 to 25000. How long a handshake waits; then it gets the listener's own certificate and the issuance goes on |
| `OnDemand.MaxIssuancesPerMinute` | `10` | 1 to 1000, per instance |
| `OnDemand.MaxConcurrentIssuances` | `2` | 1 to 64 |
| `OnDemand.RefusedCacheSeconds` | `300` | 0 to 86400. A refused name is not asked about again for this long |
| `OnDemand.FailureCacheSeconds` | `600` | 0 to 86400. A failed issuance is not retried for this long |
| `InternalCa.Enable` | `false` | Create (once, stored in the database) and use the internal CA |
| `InternalCa.Name` | `Switchboard Internal CA` | Root common name, at most 60 characters; the intermediate adds ` Intermediate {date}` |
| `InternalCa.RootValidityDays` | `3650` | 365 to 36500, when the root is created |
| `InternalCa.IntermediateValidityDays` | `365` | 7 to 3650; renewed with a third left |
| `InternalCa.LeafValidityDays` | `30` | 1 to 397; renewed with a third left |
| `InternalCa.PermittedNames` | `[]` | Critical name constraints on the intermediate: DNS names (covering everything below) and IP addresses or CIDR blocks |

The gate for on-demand names: every one configured of `AllowedNames`, `AskUrl`, and the embedding hook
`SwitchboardHostOptions.OnDemandTlsAllowed` must allow the name. With none configured, only names an issuer
rule sends to `Internal` are issued (never a public CA), with the warning `OnDemandTlsWithoutGate`. Concurrent
handshakes for one name share one issuance. Names are normalized (lowercase, no trailing dot; IPv4-mapped IPv6
as IPv4).

Validation (`ConfigurationValidator`: startup log, `POST /config/validate`, `switchboard validate`, and `PUT
/settings`, which refuses errors): `InvalidCertificateSettings` (an invalid name, pattern, ask URL, permitted
name, or CA name, or a configured internal-CA name outside `InternalCa.PermittedNames`; error), `CertificateInternalCaDisabled` (configured names go to `Internal` with the CA off:
error; on-demand rules that do: warning), `CertificateAcmeDisabled` (names go to ACME with `Acme.Enable` off:
warning), `CertificateNameNotCertifiable` (an IP address or single label to ACME, or a wildcard with HTTP-01;
warning), and `OnDemandTlsWithoutGate`
(warning).

Management routes: `GET /tls`, `GET /tls/root-ca`, `GET /tls/certificates` (and `POST .../enumerate`),
`GET`/`DELETE /tls/certificates/{name}`, `POST /tls/certificates/{name}/renew`
([REST_API.md](REST_API.md#per-name-certificates-tls)). Metrics are in [Metrics](#metrics).

## Response headers Switchboard adds or removes

On proxied responses:

- **Removed:** hop-by-hop headers from the origin (`connection`, `keep-alive`, `proxy-authenticate`,
  `proxy-connection`, `te`, `trailer`, `upgrade`). Request-only headers (`Accept`, `Accept-Language`,
  `Accept-Charset`, `Host`) are never added to responses, including the ones Switchboard generates, and no
  `Cache-Control` is added to proxied responses: caching is whatever the origin said. (Management API,
  `/openapi.json`, and `/swagger` responses carry `Cache-Control: no-cache`.)
- **Added:** `x-sb-origin-id` (the origin identifier; remove it with a response header rule) and
  `x-sb-request-id`.
- **CORS:** replaced from the effective policy when it is enabled; untouched when it is disabled.
- **Rate limit:** `RateLimit-Limit`, `RateLimit-Remaining`, `RateLimit-Reset` when `IncludeHeaders` is true.
- **Affinity:** `Set-Cookie` for the affinity cookie when the origin changes.
- **Header rules:** response-phase rules.
- **Compression:** `Content-Encoding`, `Vary: Accept-Encoding`, no `Content-Length`, and a weakened `ETag`,
  when [Compression](#compression) applies.
- **Cache:** `X-Cache` on `GET` and `HEAD`, and `Age` on hits, on endpoints with [Cache](#cache) enabled.

Content headers from the origin (`Content-Type` with its parameters, `Content-Encoding`, `Content-Range`,
`Content-Disposition`, `Content-Language`, `Last-Modified`, `Expires`) are relayed as the origin sent them.
Header values are relayed raw, so a value with spaces (`Server: BaseHTTP Python/3.15.2`) stays one header.

**HEAD responses.** A proxied `HEAD` carries the `Content-Length` of the origin's `HEAD` response (the length
of the body a `GET` would return, RFC 9110 section 9.3.2) and no body, on HTTP/1.1, HTTP/2, and HTTP/3. HEAD is
never compressed, so with [Compression](#compression) on, a `HEAD` reports the origin's uncompressed length
without `Content-Encoding`, while the matching `GET` may arrive compressed with another length (or chunked). An
origin `HEAD` response without a `Content-Length` is answered with `Content-Length: 0`. A `HEAD` answered from
the [Cache](#cache) carries the length of the stored `GET` body. (v7.0.1 and earlier answered every proxied
`HEAD` with `Content-Length: 0`.)

**Streaming responses.** A response that is server-sent events (`text/event-stream`), chunked, or has no
`Content-Length` is relayed to the client as a chunked body: each read from the origin is sent on as soon as
it completes, with nothing held back and the bytes unchanged. SSE fields (`id:`, `event:`, `retry:`,
multi-line `data:`, `: comment` heartbeats) and binary payloads arrive exactly as the origin wrote them, and the
stream ends with a proper terminating chunk. The origin may speak HTTP/1.1 or HTTP/2 to Switchboard, and the
client may use HTTP/1.1 or HTTP/2, in any combination.

---

## Validation

Lists have a maximum size, and a longer one is an error: 64 for `Hosts`, `MatchConditions`, `PinningRules` (256 `Values`
each), `RetryOnStatusCodes`, JWT list entries, health check headers, and `Listeners`; 128 for `HeaderRules` and for each CORS
list; 256 for API keys, `Cidrs`, and `ApiKeyEndpoints`; 200 for `ErrorResponses`.

`PolicyValidator` checks policies wherever they enter the system:

| Where | Problem handling |
|---|---|
| `POST`/`PUT /endpoints`, `POST`/`PUT /origins` | `400 BadRequest`, description `Invalid endpoint policies: ...` / `Invalid origin policies: ...` (problems joined with `; `) |
| `PUT /settings` | `400 BadRequest`, description `Invalid settings: ...` (forwarding, global CORS, error templates) |
| `POST /config/validate` | Errors with codes `InvalidEndpointPolicy`, `InvalidMatchExpression` (v7.4.0), and `InvalidOriginPolicy`; warning `SharedStateNotShared` for a `Shared` rate limit or learned affinity with the `Memory` shared state store; warning `HookHandlerNotRegistered` for an endpoint whose `Hooks.DecisionHandler` or `Hooks.WebSocketInterceptor` this process cannot resolve; warning `HealthCheckTimeoutExceedsInterval` for an origin whose `HealthCheckRules.TimeoutMs` is greater than its `HealthCheckIntervalMs` (v7.2.0); warning `PreservePathDotSegmentsWithPrefixPolicy` for an endpoint with `PreservePathDotSegments`, a prefix route, and routes in both authentication groups (v7.2.0) |
| Startup and configuration reload | Logged as warnings. `HookHandlerNotRegistered` is also logged when the daemon starts (`StartAsync`, or the constructor with `AutoStart`), for decision handlers, WebSocket interceptors, and TCP session handlers, and each time `SwitchboardDaemon.Callbacks` is assigned after that; `ApplyConfigurationAsync` returns it like `POST /config/validate` |

Checks performed:

- Hosts: an exact name, `*`, or `*.name`.
- Match conditions: a value unless the operator is `Present`/`Absent`; regexes compile; `Cidr` values are
  addresses or CIDR ranges; header names are valid tokens.
- Match expressions (v7.4.0): every node sets exactly one of `All`, `Any`, `Not`, `Condition`; groups are not
  empty; at most 8 levels and 128 nodes; conditions as above, with regexes the non-backtracking engine
  supports. Code `InvalidMatchExpression` in `/config/validate`.
- Header rules: valid header names, not a protected hop-by-hop or framing header, known template
  variables, no line breaks.
- Key sources: `KeyName` present (and a valid header or cookie name) for `Header`, `Cookie`, `Query`, and
  `RouteParameter`; `Global` rejected for affinity, pinning, and `LoadBalancingKey`.
- `LoadBalancingKey`: `Fallback` is not `Hash`.
- `Connection.Srv`: `Name` present and a valid DNS name (labels of 1-63 letters, digits, `-`, `_`; at most 253
  characters); not with `ExpandAddresses` or `Protocol` `Http3`; `MaxRefreshSeconds` at least `MinRefreshSeconds`;
  at most 8 `Resolvers`, each an IP address, `address:port`, or `[IPv6]:port`.
- CORS: origins include a scheme; at most one leading-label wildcard; no empty entries; `*` not combined with
  `AllowCredentials`.
- Affinity cookie: a valid cookie name. `LearnFromResponseHeader`: a valid header name.
- API keys: valid header name; each key has `Key` (16+ characters) or a 64-hex `KeySha256`; at least one
  key or the credential store.
- JWT: `JwksUrl` or `SigningKey`; `JwksUrl` absolute http(s); `SigningKey` valid and at least 32 bytes;
  `none` not allowed; `ForwardClaims` header names valid and not protected.
- Basic (v7.4.0, when enabled): at least one user, at most 256; user names unique, non-empty, without colons or
  control characters; each `PasswordHash` in the `pbkdf2-sha256$<iterations>$<salt>$<hash>` format; `Realm` at most
  128 characters without quotes, backslashes, or control characters.
- Forward authentication (v7.4.0, when enabled): `Url` absolute http(s) without user information; `Method` `GET`,
  `HEAD`, or `POST`; header names valid; `ResponseHeaders` not hop-by-hop, framing, or `Host`; `CacheTtlSeconds`
  needs `CacheKeyHeader` or `CacheKeyCookie`; `Tls` as for an origin (certificate files readable for an https
  `Url`). The header lists hold at most 64 entries each, enabled or not.
- IP filter and trusted proxies: valid addresses or CIDRs.
- Maintenance body and error templates: known template variables; one template per status code.
- Retry: status codes 100-599; `BackoffMaxMs` at least `BackoffBaseMs`.
- Pinning rules: at least one value, no empty values, origin bound to the endpoint.
- Compression: each content type is `type/subtype`, `type/*`, `type/*+suffix`, or `*/*`; at most 64; not
  empty while enabled.
- Cache: `VaryHeaders` are valid header names; at most 16.
- Health checks: `ExpectedStatusCodes` parses; valid header names; `HostHeader` non-empty without spaces.
- Endpoint action (v7.4.0): `Redirect` set for `Action` `Redirect`; redirect status `301`, `302`, `303`, `307`, or
  `308`; `Location` absolute http(s) (or `{scheme}://`) with a host and no `@` or `\` in it, or a path starting with one
  `/`; no whitespace; `Respond` headers valid, not protected, values without line breaks, at most 32; `ContentType` one
  value; body at most 256 KiB; template variables known; no origins mapped. Code `InvalidEndpointAction` in
  `/config/validate`, warnings `StaticEndpointIgnoredPolicy` and `TemplateRouteParameterUnknown`.
- Response rules (v7.4.0): at most 32; names valid and unique; `StatusCodes` parses; a valid `Header` name; `Value`
  for operators other than `Present`/`Absent`; `In` and `Cidr` refused; regexes supported by the non-backtracking
  engine; the action's settings present and valid as above; `Forward.Origin` names an HTTP origin (`400
  ResponseRuleOriginNotFound` from the management API, error `ResponseRuleOriginNotFound` in `/config/validate`).
  Code `InvalidResponseRule`.
- Hooks: keys are 1 to 64 letters, digits, `_`, `-`, `.`, or `:` (the TCP `Handler` rule too); `DecisionBodyRoutes` and
  `RequestBodyFilterRoutes` methods are valid tokens and their patterns start with `/` and parse as endpoint routes; at
  most 64 patterns each; `RequestBodyFilter` needs a `DecisionHandler`.

Example `400`:

```json
{
  "Error": "BadRequest",
  "Message": "We were unable to discern your request.  Please check your URL, query, and request body.",
  "StatusCode": 400,
  "Description": "Invalid endpoint policies: IP filter entry '10.0.0.0/33' is not a valid address or CIDR range.; CORS AllowCredentials cannot be combined with the '*' origin; list the permitted origins explicitly."
}
```

---

## Metrics

New OpenTelemetry instruments in v6.0.0 (all counters unless noted):

| Metric | Labels | Meaning |
|---|---|---|
| `switchboard_rate_limited_total` | endpoint, key_source | Requests rejected by the endpoint rate limit |
| `switchboard_tls_certificate_selections_total` | result (`exact`, `wildcard`, `on_demand`, `default`) | TLS handshakes by how the certificate was chosen ([Certificates](#listener-certificates-certificates), v7.4.0) |
| `switchboard_tls_on_demand_total` | result (`issued`, `refused`, `negative_cache`, `rate_limited`, `failed`, `timeout`, `limit_reached`) | On-demand TLS decisions (v7.4.0) |
| `switchboard_tls_certificate_issuances_total` | issuer (`acme`, `internal`), result (`success`, `failure`) | Per-name certificates obtained or renewed (v7.4.0) |
| `switchboard_retry_budget_exhausted_total` | endpoint | Retries skipped because the retry budget was exhausted |
| `switchboard_auth_failures_total` | endpoint, method and scheme (`ApiKey`, `Jwt`, `Basic`, `ForwardAuth`, or the enabled methods joined with `+`, for example `ApiKey+Jwt`), reason | Requests rejected by built-in authentication |
| `switchboard_forward_auth_total` | endpoint, outcome (`allowed`, `cached`, `denied`, `timeout`, `unavailable`) | Forward authentication checks (v7.4.0) |
| `switchboard_forward_auth_duration_seconds` | endpoint, outcome | Forward authentication subrequest time; cached answers are not sampled (v7.4.0) |
| `switchboard_timeouts_total` | endpoint, phase (`connect`, `response_headers`, `idle`) | Proxy attempts that timed out |
| `switchboard_pinned_requests_total` | endpoint, origin | Requests routed by a pinning rule |
| `switchboard_websocket_connections_total` | endpoint, origin, result (`upgraded`, `rejected_by_origin`, `error`, `policy_denied`) | WebSocket upgrade attempts by result |
| `switchboard_websocket_connections_active` (up-down counter) | endpoint, origin | WebSocket connections currently open |
| `switchboard_websocket_bytes_total` | endpoint, direction | Bytes relayed over WebSocket tunnels |
| `switchboard_compressed_responses_total` | endpoint, encoding (`br`, `gzip`, `deflate`) | Responses compressed by the gateway |
| `switchboard_compression_bytes_total` | endpoint, encoding, stage (`original`, `compressed`) | Body bytes before and after compression; the ratio is the savings |
| `switchboard_compression_skipped_total` | endpoint, reason | Responses sent uncompressed on an endpoint with compression on (see [Compression](#compression) for reasons) |
| `switchboard_decompressed_requests_total` | endpoint, encoding (the client's `Content-Encoding`, such as `gzip`) | Request bodies decoded before forwarding ([Request bodies](#request-bodies)) |
| `switchboard_cache_requests_total` | endpoint, result (`hit`, `miss`, `revalidated`, `stale`, `bypass`, `unavailable`) | Requests on endpoints with [Cache](#cache) enabled; `unavailable` is an `only-if-cached` miss |
| `switchboard_cache_bytes_served_total` | endpoint | Body bytes sent from the cache |
| `switchboard_cache_stores_total` | endpoint | Responses stored |
| `switchboard_cache_not_stored_total` | endpoint, reason | Cacheable-method responses not stored (see [Cache](#cache) for reasons) |
| `switchboard_cache_purged_total` | reason (`purge`, `invalidation`) | Keys deleted by the purge API or by unsafe requests |
| `switchboard_history_records_total` | outcome (`written`, `sampled_out`, `disabled`, `dropped`) | Request history decisions ([History](#history)), v7.0.0 |

Added in v7.0.0:

| Metric | Labels | Meaning |
|---|---|---|
| `switchboard_shared_state_operations_total` | store, operation (`get`, `set`, `setnx`, `incr`, `del`, `expire`, `ping`; `expire` since v7.4.1), outcome (`success`, `failure`, `cancelled`) | [Shared state store](#sharedstate-store) operations |
| `switchboard_shared_state_operation_duration_seconds` (histogram) | store, operation | Shared state store operation latency |
| `switchboard_shared_state_up` (gauge) | store | 1 while the shared state store is connected (Memory: always), else 0 |
| `switchboard_rate_limit_store_failures_total` | endpoint, action (`local_fallback`, `fail_open`) | `Shared` rate limit requests decided by [`OnStoreFailure`](#shared-scope) |
| `switchboard_affinity_learned_total` | endpoint | Values recorded by [learned affinity](#learned-affinity) |
| `switchboard_affinity_learned_hits_total` | endpoint, outcome (`hit`, `miss`, `origin_unavailable`, `local_fallback`) | Requests carrying a learned affinity value, by result. `local_fallback` (7.2.0): the store failed and this instance's memory routed the request |

Shared state operations are traced as spans named `{store} sharedstate.{operation}`, for example
`redis sharedstate.incr`.

Added in v7.1.0:

| Metric | Labels | Meaning |
|---|---|---|
| `switchboard_hook_invocations_total` | hook (`decision`, `response`, `event`, `chunk`, `websocket`, `tcp_session`, `request_completed`, `tcp_session_completed`), outcome (`continue`, `respond`, `transform`, `unbufferable`, `forward`, `replace`, `drop`, `reply`, `close`, `ok`, `error`, `timeout`, `cancelled`, `not_registered`; `cancelled` is a decision hook whose client went away, not an error) | [Decision hook](#hooks) calls, [response transform](#response-transforms) calls (one per response, one per server-sent event for `event`, and one per chunk or line for `chunk`), [WebSocket interceptor](#websocket-interception) calls (one per message), TCP session handler runs (one per connection; see [EMBEDDING.md](EMBEDDING.md#tcp-session-handlers)), and [completion callback](EMBEDDING.md#completion-callbacks) calls (one per summary) by result |
| `switchboard_hook_duration_seconds` (histogram) | hook | Time spent in the hook (not recorded for `tcp_session`) |
| `switchboard_hook_errors_total` | hook, reason (`exception`, `invalid_decision`, `invalid_response`, `event_too_large`, `item_too_large`, `invalid_verdict`, `timeout`, `not_registered`, `cancelled`) | Requests, streams, and WebSocket connections a hook failed closed, and completion callbacks that threw |
| `switchboard_script_invocations_total` | script, language (`Python`, `JavaScript`, `CSharp`), stage (`request`, `response`), outcome (`ok`, `error`, `timeout`, `invalid_result`, or `cancelled` when the client left first) | Calls of [scripts](SCRIPTING.md) (v7.5.0). The hook metrics count them too |
| `switchboard_script_duration_seconds` (histogram) | script, language, stage | Time of a script call, including the wait for a free interpreter process (v7.5.0) |
| `switchboard_response_mode_resolved_total` | endpoint, requested (the decision's `ResponseMode`, for example `ByContentType`), resolved (`HeadersOnly`, `Buffered`, `EventStream`, `Stream`, or `Unbufferable` when answered with `502`) | Origin responses to requests whose decision asked for a [response transform](#response-transforms), by the mode they went through (v7.2.0) |
| `switchboard_ws_messages_intercepted_total` | direction (`client_to_origin`, `origin_to_client`), verdict (`forward`, `replace`, `drop`, `reply`, `close`, `error`, `too_large`, `over_budget` (v7.2.0)) | Messages on intercepted WebSocket connections |
| `switchboard_completion_dropped_total` | kind (`request`, `tcp_session`) | Completion summaries dropped because the completion queue was full or the daemon had stopped |

Labels never carry an endpoint, identity, tenant, or handler key. Each call is traced as a child span named
`hook decision`, `hook response`, `hook event`, or, once per intercepted WebSocket message, `hook websocket`, whose
status is set to Ok or Error. A `Respond` answer with a status of 400 or more is also counted in
`switchboard_gateway_rejections_total` with policy `hook_respond`, and hook and transform failures with
`hook_error`, `hook_timeout`, or `hook_not_registered` (also used for a WebSocket upgrade refused because no
interceptor is registered); a response a transform could not buffer under `Fail502` counts with
`response_unbufferable`. A `Respond` answer below 400 is not a rejection: it is counted as a completed request,
with response source `Hook` in analytics.

Added in v7.2.0: `switchboard_gateway_rejections_total` policy `affinity_store_unavailable` counts requests carrying a
learned key that were answered `503` because the store failed and the endpoint's
[`LearnedOnStoreFailure`](#learned-affinity) is `Reject503`, and `switchboard_affinity_learned_hits_total` has the
outcome `local_fallback`. The [buffer budget](#hooks) adds `switchboard_hook_buffer_bytes` (bytes held now for
hooks and transforms) and `switchboard_hook_buffer_rejections_total` (label `kind`), and an intercepted WebSocket
message refused by the budget counts with verdict `over_budget`.

Added in v7.4.0:

| Metric | Labels | Meaning |
|---|---|---|
| `switchboard_origin_waits_total` | endpoint, outcome (`available`, `timeout`, `client_disconnected`) | Requests held because no origin was available ([`WaitForOriginMs`](#retrypolicy)) |
| `switchboard_origin_wait_duration_seconds` (histogram) | endpoint, outcome | Time those requests were held |
| `switchboard_static_responses_total` | endpoint, action (`Respond`, `Redirect`), status | Requests an endpoint answered by itself ([Action](#action-respond-and-redirect)) |
| `switchboard_response_rules_total` | endpoint, rule, action, origin_status | Origin responses replaced or forwarded by a [response rule](#responserules) |

SRV lookups count in `switchboard_dns_resolutions_total` and `switchboard_dns_resolution_duration_seconds` like
A/AAAA expansion (the span carries `dns.question.type` `SRV`).

Rejections also continue to count in `switchboard_gateway_rejections_total` by status code.

---

## Complete example

An endpoint for a multi-tenant API on its own host name: JWT or API key authentication, per-identity rate
limit, credentialed CORS for the web app, tenant pinning, cookie affinity, retries with backoff and a budget,
granular timeouts, and response compression.

```json
{
  "Listeners": { "Http": [ { "Id": "public", "Hostname": "*", "Port": 8000 } ] },
  "Origins": [
    { "Identifier": "orders-1", "Hostname": "10.0.0.11", "Port": 8080 },
    { "Identifier": "orders-2", "Hostname": "10.0.0.12", "Port": 8080 },
    { "Identifier": "orders-eu", "Hostname": "10.0.1.11", "Port": 8080 }
  ],
  "Forwarding": { "TrustedProxies": [ "10.0.0.0/8" ] },
  "AffinityCookieSecret": "replace-with-a-long-random-secret",
  "ErrorResponses": [
    { "StatusCode": 429, "ContentType": "application/json", "Body": "{ \"error\": \"{error}\", \"detail\": \"{description}\", \"requestId\": \"{request_id}\" }" }
  ],
  "Endpoints": [
    {
      "Identifier": "orders-api",
      "LoadBalancing": "LeastConnections",
      "TimeoutMs": 30000,
      "MaxRetries": 2,
      "StickySessionEnabled": true,
      "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/health" ] } },
      "Authenticated": { "ParameterizedUrls": { "GET": [ "/t/{tenant}/{*rest}" ], "POST": [ "/t/{tenant}/{*rest}" ] } },
      "OriginServers": [ "orders-1", "orders-2", "orders-eu" ],
      "Hosts": [ "orders.example.com" ],
      "HeaderRules": [
        { "Phase": "Request", "Action": "Set", "Name": "x-tenant", "Value": "{route:tenant}" },
        { "Phase": "Response", "Action": "Remove", "Name": "x-sb-origin-id" }
      ],
      "RateLimit": { "Enabled": true, "PermitLimit": 300, "WindowSeconds": 60, "KeySource": "AuthIdentity" },
      "Cors": {
        "Enabled": true,
        "AllowedOrigins": [ "https://app.example.com" ],
        "AllowCredentials": true,
        "ExposedHeaders": [ "RateLimit-Remaining" ]
      },
      "Affinity": { "KeySource": "AuthIdentity", "Cookie": { "Enabled": true, "Secure": true } },
      "Authentication": {
        "ApiKey": { "Enabled": true, "UseCredentialStore": true },
        "Jwt": {
          "Enabled": true,
          "JwksUrl": "https://login.example.com/.well-known/jwks.json",
          "ValidAudiences": [ "orders-api" ],
          "ForwardClaims": { "sub": "x-user-id" }
        }
      },
      "RetryPolicy": { "RetryOnStatusCodes": [ 502, 503 ], "BackoffBaseMs": 100, "BudgetPercent": 20 },
      "Timeouts": { "ConnectTimeoutMs": 2000, "ResponseHeadersTimeoutMs": 10000, "IdleTimeoutMs": 60000 },
      "Compression": { "Enabled": true },
      "PinningRules": [
        { "Name": "EU tenants", "KeySource": "RouteParameter", "KeyName": "tenant", "Values": [ "acme" ], "Origin": "orders-eu" }
      ]
    }
  ]
}
```
