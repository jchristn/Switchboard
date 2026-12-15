# Load Balancing and Routing in Switchboard

Switchboard picks an origin for each request with a short, fixed pipeline. A request arrives and matches an
endpoint, and the gateway then asks, in order: is the request pinned to an origin, does it belong to a learned
session, is it an explicit canary, which origins are usable right now, which priority tier is in play, does
the client carry an affinity cookie or a sticky key, and which of the remaining origins the endpoint's
load-balancing mode prefers. Every feature in this document is one step in that sequence, so they combine
freely. Weighted routing with sticky sessions and passive ejection is three steps turned on at once.

The configuration lives in three places. An **origin server** owns properties of the backend itself: how
quickly to eject it when it misbehaves and how long to ramp it after it recovers. An **endpoint** owns the
routing policy for a group of routes: the load-balancing mode, sticky sessions, pinning rules, retries, and
timeouts. An **endpoint-origin mapping** owns the relationship between the two: this origin's weight and
priority *for this endpoint*, and any canary header that should send traffic to it. Weight and priority sit on
the mapping so that the same backend can be a full-weight member of one endpoint and a 5%-weight canary of
another.

TCP endpoints (v7) choose an origin once per connection with a much shorter pipeline; see
[TCP selection](#tcp-selection).

## The selection pipeline

For every request (and every retry attempt) the gateway runs `OriginSelector` over the endpoint's origins,
in this order. The first step that picks an origin wins.

0. **Pinning rules.** The endpoint's `PinningRules` are checked in list order; the first enabled rule whose
   key value (from a header, cookie, query parameter, route parameter, the client IP, or the authenticated
   identity) appears in its `Values` decides, and the request goes to that rule's origin. If the origin is
   unavailable (unhealthy, ejected, drained, not mapped to the endpoint, or already tried during this
   request), the rule's `Fallback` applies: `Pool` continues with the steps below, `Reject` answers
   `503 Service Unavailable`. See [Pinning rules](#pinning-rules).
1. **Learned affinity.** If the endpoint sets `Affinity.LearnFromResponseHeader` and the request carries a
   value that an origin returned earlier (for example an `MCP-Session-Id`), the origin recorded for that value
   is chosen while it is available. When it is not, the entry is removed and selection continues below. The
   entries live in the shared state store. See
   [POLICIES.md](POLICIES.md#learned-affinity).
2. **Canary header match.** If any origin bound to the endpoint declares a `CanaryHeader`/`CanaryValue`
   and the incoming request carries that header with that value, routing is restricted to the matching
   origins. This is how you send a specific request (from a QA client, an internal tester, or a header
   injected upstream) to a specific build. If the matched origin happens to be unavailable, the request falls
   through to the normal pool rather than failing, so a canary target going down never takes traffic with it.
3. **Availability filter.** Origins are dropped if they are not `Http` origins (see
   [Origin type](#origin-type)), failing active health checks, currently ejected by passive health checking,
   drained (`Weight` of 0), draining (see [Draining an origin](#draining-an-origin)), or already tried earlier
   in this same request during a retry. For an origin with a `HealthFrom`, the health, ejection, and drain
   checked are its source's (see [Shared health with HealthFrom](#shared-health-with-healthfrom)). What
   remains is the set of origins that can actually serve the request right now. Sticky hashing only chooses
   among these, so it never sends a request to a draining origin. The one exception is a session already pinned
   to a draining origin by a learned entry or an affinity cookie, which keeps reaching it until the endpoint's
   `Affinity.DrainTimeoutMs` (see [Draining an origin](#draining-an-origin)).
4. **Priority tier.** Among the available origins, only the lowest `Priority` number present is kept.
   Priority 0 is the primary tier; higher numbers are backups that see no traffic until the entire tier
   below them is gone. This gives you cold-standby and active/passive topologies without a separate feature.
   Instances discovered from DNS SRV records add their SRV priority below the mapping's priority (see
   [Origins discovered from DNS SRV](#origins-discovered-from-dns-srv)). If one origin is left, it is chosen.
5. **Affinity cookie.** If the endpoint enables `Affinity.Cookie` and the request carries a valid, signed
   affinity cookie naming an origin in the active tier, that origin is chosen.
6. **Sticky-session affinity.** If the endpoint enables sticky sessions, the gateway derives an affinity key
   (see [Affinity keys](#affinity-keys)) and maps it onto the tier with weighted rendezvous hashing, using
   each origin's effective weight. The same key lands on the same origin as long as that origin stays
   available, and the choice overrides the base mode.
7. **Load-balancing mode.** Finally, the endpoint's mode chooses among what's left, using each origin's
   *effective weight*: its configured weight scaled by its slow-start ramp (and, for SRV instances, by the
   SRV weight). `Hash` and `FirstAvailable` (7.4.0) are modes too, so they run here, last, after every layer
   above.

Reading the pipeline top to bottom also tells you how features interact. Slow start doesn't fight with
weighted routing; it feeds it a smaller effective weight. Ejection doesn't fight with priority tiers; it
removes an origin before the tier is even computed. Nothing later in the list can resurrect an origin that
an earlier layer removed. Pinning rules and learned affinity are the two layers that can reach past priority tiers, because a pinned
origin only needs to be available, not in the lowest tier.

Before the pipeline runs, the endpoint has already been matched (by host, match conditions, and path) and
the request has passed the IP filter, maintenance check, authentication, and per-client rate limit; see
[POLICIES.md](POLICIES.md#request-evaluation-order).

## Load-balancing modes

Eight modes are available per endpoint. `RoundRobin`, `Random`, `LatencyBased`, and `FirstAvailable` ignore
weight, so slow start has no effect in them; the rest are weight-aware.

| Mode | Behavior | Reach for it when |
|------|----------|-------------------|
| `RoundRobin` | Rotates through the tier in order. | You want simple, even distribution and your backends are interchangeable. |
| `Random` | Uniform random pick. | You want statelessness and don't care about perfectly even spread. |
| `LeastConnections` | Picks the origin with the fewest in-flight requests, divided by its effective weight. | Requests vary a lot in duration and you want to avoid piling onto a backend that's still working. |
| `PowerOfTwoChoices` | Samples two origins at random and takes the less-busy one (load ÷ effective weight). | You want most of least-connections' benefit without its herd effect or full scan. This is Envoy's default for good reason. |
| `Weighted` | Random pick with probability proportional to effective weight. | Backends have different capacity, or you're splitting traffic for a canary. |
| `LatencyBased` | Picks the lowest exponentially-weighted moving average of response latency; origins with no samples yet are tried first so they gather data. | Latency matters more than connection count and your backends differ in speed. |
| `Hash` (7.4.0) | Weighted rendezvous hash of a request key (`LoadBalancingKey`); requests without the key use `LoadBalancingKey.Fallback`. | The same tenant, user, or object should keep reaching the same backend (caches, shards, per-tenant state) without cookies or shared state. See [Hash load balancing](#hash-load-balancing). |
| `FirstAvailable` (7.4.0) | The first available origin in the endpoint's list order, within the active priority tier. | Active-passive: one primary takes everything and the next one in the list takes over only while it is down. |

Least-connections and power-of-two-choices read the same live counters the rate limiter uses, so they cost
almost nothing. Latency-based maintains one number per origin, updated on every successful response with a
fixed smoothing factor of 0.3.

### Hash load balancing

`Hash` (7.4.0) maps a key taken from each request onto the active tier with the same weighted rendezvous hashing
sticky sessions use (see [Rendezvous hashing](#rendezvous-hashing)). The key comes from the endpoint's
`LoadBalancingKey`:

| Field | Default | Meaning |
|---|---|---|
| `KeySource` | `ClientIp` | `ClientIp`, `Header`, `Cookie`, `Query`, `RouteParameter`, `AuthIdentity`, or `Path` (the request path without the query, before rewrites). `Global` is rejected: one key would send everything to one origin. |
| `KeyName` | `null` | The header, cookie, query parameter, or route parameter name, for those sources. |
| `Fallback` | `RoundRobin` | The mode for requests whose key is missing or empty. Any mode but `Hash`. |

```json
"LoadBalancing": "Hash",
"LoadBalancingKey": { "KeySource": "Header", "KeyName": "x-tenant-id", "Fallback": "RoundRobin" }
```

Properties:

- **Stable.** The same key picks the same origin on every request and on every Switchboard instance, with no
  shared state.
- **Minimal movement.** When an origin becomes unhealthy, is ejected, drains, or is removed, only its keys move,
  each to the origin that ranked next for it; they come back when it returns. Adding an origin moves only the
  keys it now wins.
- **Weighted.** The mapping's `Weight` (with slow start, and the SRV weight for SRV instances) sets each origin's
  share of keys; weight 0 takes an origin out.
- **Last in the pipeline.** Pinning rules, learned affinity, canary headers, the availability filter, priority
  tiers, the affinity cookie, and sticky sessions all run first. A pinned or sticky request is not hashed.

How it differs from sticky sessions (`StickySessionEnabled` with `Affinity`): sticky sessions are an affinity
layer on top of any mode, and a request without a key falls back to the client IP. `Hash` is the mode itself:
it has its own key, and a request without the key is balanced by `Fallback`, never by the client IP. Use sticky
sessions to keep a client on its backend; use `Hash` to partition work by a key (a tenant, a cache key, a path).

On TCP endpoints `Hash` uses the client address (the PROXY v2 source when the listener accepts PROXY headers) and
orders the whole failover list by rendezvous rank, so a failed connect moves to the origin that ranked next.

## Weight, priority, and drain

Weight is a relative number, not a percentage. Two origins at weights 1 and 3 split roughly 25/75; the same
split comes from 10 and 30. A weight of **0 drains** the origin for that endpoint: it is still health-checked but receives no
traffic, which takes a backend out of rotation without deleting its configuration. To take an origin out of
every endpoint at once, and let work in flight finish, use [the drain API](#draining-an-origin).

Priority builds tiers. Give your main pool priority 0 and a standby priority 1, and the standby stays idle
until every priority-0 origin is unhealthy or ejected. Because both weight and priority live on the mapping,
one origin can be priority 0 for the endpoint that owns it and priority 1 (a backup) for a neighboring
endpoint that borrows it.

In a settings file (`sb.json`), an `OriginServers` entry can be an identifier (weight 100, priority 0) or an
object carrying the mapping fields. This is the way to set up a primary and standby without the management API:

```json
"OriginServers": [
  "conductor-primary",
  { "Identifier": "conductor-standby", "Priority": 1 },
  { "Identifier": "conductor-canary", "Weight": 5, "CanaryHeader": "X-Canary", "CanaryValue": "on" }
]
```

`Identifier` is required in an object; `Weight`, `Priority`, `CanaryHeader`, and `CanaryValue` are optional.
Endpoints defined in the settings file are applied at startup and on every reload, and their mappings replace
the stored ones, so priority set here wins. Saving settings writes plain identifiers back as strings and
customized entries as objects.

## Weighted canary and header routing

There are two ways to run a canary, and they answer different questions.

**Weighted splitting** answers "what fraction of traffic?" Bind the new build with a small weight next to the
stable build at a large weight, set the endpoint to `Weighted`, and roughly that fraction of requests goes to
the canary. Raise the weight to widen the rollout; drop it to 0 to drain instantly.

**Header routing** answers "which specific requests?" Set a `CanaryHeader` and `CanaryValue` on the canary
mapping, and any request carrying that header is pinned to the canary regardless of weight. This is the tool
for blue-green cutovers driven by a routing header, or for letting an internal client opt into the new build
while everyone else stays on stable. The two compose: you can run a 5% weighted canary *and* let anyone with
`X-Canary: on` reach it directly.

The management API that takes this body listens on the management port (default 9000), for example
`http://localhost:9000/_sb/v1.0/mappings`.

```json
POST /_sb/v1.0/mappings
{ "EndpointIdentifier": "checkout", "OriginIdentifier": "checkout-v2",
  "Weight": 5, "Priority": 0, "CanaryHeader": "X-Canary", "CanaryValue": "on" }
```

Field names are PascalCase and case-sensitive: the management API ignores any other spelling. The mapping's
`EndpointGUID` and `OriginGUID` are filled in from the identifiers.

## Sticky sessions

Enable `StickySessionEnabled` on an endpoint and every client is pinned to one origin by a key. Sticky
sessions sit above the load-balancing mode in the pipeline, so they work with any mode. The mode still
governs any request that can't produce an affinity key.

### Rendezvous hashing

Since v6.0.0 the key is mapped to an origin with **weighted rendezvous (highest random weight) hashing**.
Each origin in the active tier scores `-weight / ln(u)`, where `u` is a uniform value derived from a stable
64-bit FNV-1a hash of the key and the origin identifier, and the highest score wins. Two properties follow:

- **Minimal movement.** When an origin is ejected, drained, removed, added, or ramps through slow start, only
  the keys that belong to (or move to) that origin change hands. Clients on healthy origins stay put. The
  v5 algorithm mapped the hash onto cumulative weight ranges, so a single health flap could remap about half
  of all sessions.
- **No shared state.** The result depends only on the key, the origin identifiers, and their weights, so
  every Switchboard instance makes the same choice, before and after restarts.

Upgrading from v5 changes the key-to-origin mapping, so sticky clients may move once.

### Affinity keys

`Affinity.KeySource` chooses where the key comes from. It is used only when `StickySessionEnabled` is true:

| `KeySource` | Key |
|---|---|
| `null` (default) | v5 behavior: the `StickySessionHeader` value when that header is configured (a request without it is not sticky and is placed by the load-balancing mode), else the client IP |
| `ClientIp` | Resolved client IP (honors `Forwarding.TrustedProxies`) |
| `Header`, `Cookie`, `Query`, `RouteParameter` | The value named by `Affinity.KeyName` |
| `AuthIdentity` | The identity from built-in authentication (API key, JWT, Basic, forward authentication), the auth callback, or the decision hook |

When a `KeySource` is set and yields no value, the client IP is used. The client IP is only meaningful behind other proxies
when those proxies are listed in `Forwarding.TrustedProxies`; otherwise every client behind one load
balancer shares the load balancer's address.

Sticky hashing needs no shared state. [Learned affinity](POLICIES.md#learned-affinity) does: an origin-issued
session (for example `Mcp-Session-Id`) is routed by an entry in the shared state store, so behind several
Switchboard instances that store must be shared (Redis, PepperX, or, in an embedding application, a store the host
supplies; see [EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host)). `Affinity.LearnedOnStoreFailure` decides
what happens while the store fails (7.2.0).

### Affinity cookies

`Affinity.Cookie` makes Switchboard issue its own cookie (default name `sb-affinity`) naming the origin that
served the client. The value is HMAC-SHA256 signed with the global `AffinityCookieSecret` and bound to the
endpoint, so tampered cookies and cookies from other endpoints are ignored. On later requests a valid cookie
routes straight to that origin while it is available in the active tier; otherwise normal selection runs and
a new cookie is issued. `Set-Cookie` is sent only when the origin changes, and the cookie is marked `Secure`
when `Secure` is set, the client request is HTTPS, or `SameSite` is `None`. Cookie affinity works with or
without `StickySessionEnabled` and takes precedence over the hash. Without sticky sessions, clients that have
no valid cookie are placed by the load-balancing mode; `Affinity.KeySource` does not affect cookies.

```json
"StickySessionEnabled": true,
"Affinity": {
  "KeySource": "AuthIdentity",
  "Cookie": { "Enabled": true, "Name": "sb-affinity", "TtlSeconds": 3600, "Secure": true, "HttpOnly": true, "SameSite": "Lax" }
}
```

Set the same `AffinityCookieSecret` on every instance. Without it, each process generates a random secret and
cookies stop working after a restart or on another instance.
[docs/HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) lists the other settings that must match when you run
several Switchboard instances, and how to put one address in front of them.

## Pinning rules

Canary bindings pin one header value per origin. Pinning rules generalize that into a table: "tenants acme and
globex always go to `eu-1`", "device 42 goes to `lab-1`".

```json
"PinningRules": [
  { "Name": "EU tenants", "KeySource": "RouteParameter", "KeyName": "tenant", "Values": [ "acme", "globex" ], "Origin": "eu-1", "Fallback": "Pool" },
  { "Name": "regulated", "KeySource": "Header", "KeyName": "x-tenant", "Values": [ "bank-7" ], "Origin": "dedicated-1", "Fallback": "Reject" }
]
```

Rules run before every other step, in order, and values compare case-sensitively. The target must be mapped to
the endpoint; the management API rejects a rule that names an unmapped origin. `Fallback: Pool` sends the
request through normal selection when the target is unavailable, while `Reject` returns `503` so pinned data
never lands on the wrong backend. Pinned requests are counted in `switchboard_pinned_requests_total`.

## Slow start

A backend that just passed its health check is often still cold: the JIT has not warmed up, caches are empty,
and connection pools are unfilled. Slow start protects it. Set `SlowStartMs` on the origin and, over that
window after it becomes healthy (or returns early from passive ejection), its effective weight ramps from a small floor up to full. In weight-aware
modes that means it receives a growing trickle instead of its full share the instant it recovers. Once the
window elapses the origin carries normal weight. Leave `SlowStartMs` at 0 and there's no ramp at all.

## Active health checks

Each origin is probed every `HealthCheckIntervalMs` (default 10000, minimum 250 since v7.2.0; 1000 before). An
origin goes unhealthy after `UnhealthyThreshold` failed checks in a row and healthy again after `HealthyThreshold`
passing checks, so detection takes about `threshold x HealthCheckIntervalMs`: with 250 ms and a threshold of 2,
about half a second, which suits fast failover on a local network. A value below 250 is refused: assigning it in
code throws `ArgumentOutOfRangeException` ("HealthCheckIntervalMs must be at least 250 (was 100)."), and the
management API answers `400`. Values are not clamped.

Checks of one target never overlap. The next check starts one interval after the previous one started, or at
once when the previous one took longer than the interval. A `HealthCheckRules.TimeoutMs` (default 1000) greater
than the interval therefore makes a slow origin be checked less often than configured, and the configuration
check reports it with the warning `HealthCheckTimeoutExceedsInterval` (`POST /config/validate`,
`ApplyConfigurationAsync`). See [POLICIES.md](POLICIES.md#healthcheckrules) for the other rules.

## Passive health checks and outlier ejection

Active health checks catch a backend that fails its probe. They miss the more common failure: a backend that
answers `GET /` with a 200 while returning 500s on real traffic. Passive health checking closes that
gap. The gateway watches the outcome of every proxied request, and after `MaxFailures` consecutive failures
(a transport error or a 5xx) it **ejects** the origin, removing it from routing for `EjectionDurationMs`,
then lets it back in to try again. A single success resets the counter, so a flaky origin that recovers on
its own is never ejected.

Ejection is deliberately per-origin config, because tolerance is a property of the backend. A critical
payments origin might eject after two failures; a best-effort analytics origin might tolerate fifty. Set
`MaxFailures` to 0 to turn passive ejection off for an origin entirely.

### Early return

An ejected origin does not always sit out the whole `EjectionDurationMs`. Once its active health check passes
`HealthyThreshold` checks in a row, counting only checks that began after the ejection, the ejection ends and
the origin takes traffic again. With `SlowStartMs` set it ramps up through slow start, as it does after it
becomes healthy. A restarted backend is therefore back within a few health check intervals rather than after
the full window (with the defaults, about two 10-second intervals instead of 30 seconds). A failed check starts
the count again.

Only the active health check ends an ejection early. Without passing checks, the origin stays out for the
whole window. For an origin with a `HealthFrom`, the source's check decides, and an early return brings back
the source and all its followers (see [Shared health with HealthFrom](#shared-health-with-healthfrom)).

### Backoff

An origin that keeps failing as soon as it returns is ejected for longer each time. When an origin is ejected
again within `EjectionBackoffWindowMs` (default 60000) of returning, from an early return or at the end of the
window, its ejection time is twice the previous one, up to `MaxEjectionDurationMs` (default 300000). An ejection
after the window starts again at `EjectionDurationMs`. Set `EjectionBackoffWindowMs` to 0 to turn backoff off.
With the defaults, an origin that fails each time it returns is ejected for 30, 60, 120, 240, then 300 seconds.
Failures of requests already in flight while the origin is out renew the ejection without doubling it.

Ejections, early returns, and backoffs are logged and counted: `switchboard_origin_ejections_total`,
`switchboard_origin_ejection_early_returns_total`, and `switchboard_origin_ejection_backoffs_total`, by origin
(with the origin's labels). The ejection log line names the ejection time and says when backoff applied.

## Draining an origin

Draining takes an origin out of rotation without cutting the work it is doing: it gets no new requests, and
requests (and WebSocket tunnels) already in flight run to completion. It is the step before restarting or
patching a backend. Since 7.2.0 a drain can also end that work by one deadline: see
[One deadline for everything](#one-deadline-for-everything).

```
POST /_sb/v1.0/origins/{id}/drain      start draining (admin only)
POST /_sb/v1.0/origins/{id}/undrain    take new requests again (admin only)
GET  /_sb/v1.0/origins/{id}/drain      drain state and work in flight
```

These routes, like every management route, are served on the management listener (`Management.Port`, default
9000), not on the gateway ports:

```bash
curl -X POST -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/origins/api-1/drain
curl -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/origins/api-1/drain
```

`{id}` is the origin's GUID or its identifier (URL-encoded). The GET answer, `OriginDrainStatus`, carries
`Draining`, `DrainStartedUtc`, `InFlightRequests`, `TcpConnections`, `WebSocketConnections` (also counted in
`InFlightRequests`), `DeadlineUtc` (the drain's deadline, null without one), `AffinityPinsUntilUtc` (the end of the
affinity hold below; null when no endpoint using the origin has learned or cookie affinity), and `Idle` (true when
both counts are 0 and `AffinityPinsUntilUtc` is null or has passed).
The counts are this Switchboard instance's own, so a script polls every instance it runs. `TcpConnections`
counts open connections relayed by the TCP proxy; a draining origin's TCP connections get the TCP endpoint's
`DrainTimeoutMs` (counted from `DrainStartedUtc`) and are then closed gracefully (see [TCP selection](#tcp-selection)).

- The state is stored with the origin (`draining` and `drain_started_utc` columns), so it survives a restart,
  and other Switchboard instances sharing the database apply it on their next configuration reload (the
  database is polled every 3 seconds). Origins defined in the settings file are drained the same way.
- Draining an origin that is already draining keeps the original start time. An origin update through the
  management API keeps the drain; creating an origin always starts undrained. `Draining` is read-only in
  origin bodies.
- `HealthFrom` followers drain with their source, and the instances of an origin expanded from DNS drain with
  it (see [Origins expanded from DNS](#origins-expanded-from-dns)).
- Affinity (decision D23): requests already pinned to the draining origin by a learned entry
  (`Affinity.LearnFromResponseHeader`, for example `MCP-Session-Id`) or an affinity cookie still reach it until the
  endpoint's `Affinity.DrainTimeoutMs` (default 30000) has passed since the drain started, so sessions held in
  the origin's memory can finish. No new learned entry or cookie ever names a draining origin, so new sessions go
  elsewhere at once. After the timeout, the remaining pins move to another origin. Sticky hashing keeps no record
  of sessions and moves at once. A pinning rule naming the origin falls back: `Pool` continues with normal
  selection and `Reject` answers `503`, the same as for an unhealthy origin. See
  [POLICIES.md](POLICIES.md#affinity-while-an-origin-drains).
- A drain is logged when it starts (with the requests in flight) and when it ends, and the
  `switchboard_origin_draining` gauge is 1 for a draining origin, its followers, and its instances.

Compared with a `Weight` of 0: weight is per endpoint mapping and is configuration, while a drain is per origin,
applies to every endpoint at once, and is meant to be turned on and off by automation.

### One deadline for everything

Without options a drain is governed by three timers that belong to the endpoints, not to the drain: affinity pins
hold for each HTTP endpoint's `Affinity.DrainTimeoutMs`, TCP sessions close after each TCP endpoint's
`DrainTimeoutMs`, and WebSockets are never closed, so a long-lived subscription keeps the origin from ever going
idle. Since 7.2.0 the drain request can carry one deadline for all of them:

```bash
curl -X POST -H "Authorization: Bearer sbadmin" -H "Content-Type: application/json" \
  -d '{"DeadlineMs": 60000, "CloseWebSockets": true}' \
  http://127.0.0.1:9000/_sb/v1.0/origins/api-1/drain
```

| Member | Default | Effect |
|---|---|---|
| `DeadlineMs` | null | At `DrainStartedUtc` plus this many milliseconds, pins move and TCP sessions close, whatever `Affinity.DrainTimeoutMs` and the TCP endpoint's `DrainTimeoutMs` say. 0 to 3600000, clamped. Null keeps the per-endpoint timers |
| `CloseWebSockets` | false | Close the WebSockets on the origin, its DNS instances, and its `HealthFrom` followers at the deadline: an intercepted connection (`Hooks.WebSocketInterceptor`) gets a close frame with `WebSocketCloseCode`, a tunnel is closed on both sides. Without `DeadlineMs`, at the WebSocket endpoint's `Affinity.DrainTimeoutMs` |
| `WebSocketCloseCode` | 1001 | Close code for intercepted connections (1001 is "going away", so clients reconnect to another origin). 1000 to 4999, clamped; 1004 to 1006 and 1012 to 2999 are rejected with `400` |

- The options are stored with the drain (`drain_deadline_ms`, `drain_close_websockets`,
  `drain_websocket_close_code`), so every Switchboard instance on the database applies the same deadline, counted
  from the same stored start time. A drain of a DNS instance is not stored and holds only on the instance that
  made it.
- They apply when the drain starts: draining a draining origin changes nothing. Undrain and drain again to change
  them. An undrain before the deadline cancels the closes still pending (TCP sessions and WebSockets stay open).
- WebSockets count in `InFlightRequests`, so with `CloseWebSockets` the origin goes `Idle` once they are closed, and
  a restart script that waits for `Idle` finishes by the deadline. Without it, a WebSocket keeps the origin busy for
  as long as it is open (7.1.0 behavior).
- No body, or `{}`, is the 7.1.0 drain. Embedding hosts call `SwitchboardOrigins.DrainAsync(id, options)`.
- Process shutdown has its own budget, `Shutdown.DrainTimeoutMs`. Set `Shutdown.CloseWebSocketsAtDrainTimeout` to
  close the WebSockets still open when it ends instead of leaving them to the end of the process.

### Rolling restart

Drain one origin, wait until it is idle, restart it, wait until it is healthy, undrain it, and move on:

```bash
#!/usr/bin/env bash
set -euo pipefail
SB="${SB:-http://localhost:9000}/_sb/v1.0"
AUTH="Authorization: Bearer ${SB_TOKEN:?set SB_TOKEN to an admin bearer token}"

for origin in backend-1 backend-2 backend-3; do
  # One 2 minute deadline for pins, TCP sessions, and WebSockets on every Switchboard instance.
  curl -fsS -X POST -H "$AUTH" -H "Content-Type: application/json" \
    -d '{"DeadlineMs": 120000, "CloseWebSockets": true}' "$SB/origins/$origin/drain" > /dev/null
  echo "$origin: draining"

  # Wait until nothing is in flight and affinity pins have moved (at most 5 minutes).
  for _ in $(seq 1 300); do
    idle=$(curl -fsS -H "$AUTH" "$SB/origins/$origin/drain" | jq -r '.Idle')
    [ "$idle" = "true" ] && break
    sleep 1
  done

  ./restart-backend.sh "$origin"     # your own restart step, returning once the backend answers again

  # Wait until a health check made after the restart passes. A fast restart can finish between two checks,
  # so IsHealthy alone may still describe the old process.
  since=$(date -u +%Y-%m-%dT%H:%M:%S)
  until curl -fsS -H "$AUTH" "$SB/origins/$origin/health" \
      | jq -e --arg since "$since" '.IsHealthy and (.LastCheckUtc[0:19] > $since)' > /dev/null; do
    sleep 2
  done

  curl -fsS -X POST -H "$AUTH" "$SB/origins/$origin/undrain" > /dev/null
  echo "$origin: back in rotation"
done
```

With several Switchboard instances, wait for the reload interval after the drain before polling, and poll
each instance's `GET .../drain`.

## Shared health with HealthFrom

Some origins are the same machine reached in different ways: an HTTP port and a TCP port on one node, or two
virtual hosts on one server. Probing each separately wastes checks and lets them disagree. Set `HealthFrom` on
an origin to the identifier of another origin (its source) and the follower shares the source's state:

- The follower runs no health check of its own. It is up exactly while the source is up.
- Passive ejection is shared. A failure proxied to the follower counts toward the source's `MaxFailures`, and
  the ejection (for the source's `EjectionDurationMs`) takes the source and all its followers out of rotation.
  The EWMA latency used by `LatencyBased` stays per origin.
- Drain state is shared too: draining the source drains its followers. A follower can also be drained on its
  own, which leaves the source in rotation.
- The health API and the dashboard show the source's state for the follower, with `HealthFrom` naming the
  source; the `switchboard_origin_up`, `_ejected`, and `_uptime_ratio` gauges of the follower report the
  source's state.

Only one level is allowed: the source must exist, must not be the origin itself, and must not have a
`HealthFrom` of its own (nor can an origin that others follow take a `HealthFrom`). The management API rejects
anything else with `InvalidHealthFrom`, and refuses to delete a source while followers exist (`409`,
`OriginHasHealthFollowers`). A settings file that breaks the rule is reported at startup and reload, and the
origin keeps its own health check until it is fixed. In code, read health, ejection, and drain state through
`OriginServer.StateOwner`, which is the source for a follower and the origin itself otherwise.

## Origin type

`Type` is `Http` (the default) or `Tcp`. HTTP endpoints only ever select `Http` origins: mapping a `Tcp` origin
to an HTTP endpoint is rejected by the management API with `HttpEndpointRequiresHttpOrigin`, and a settings
file that does it is reported at startup and the origin is skipped by selection. TCP endpoints take only `Tcp`
origins (`TcpEndpointRequiresTcpOrigin`). The default health check
follows the type: an HTTP request for `Http`, a TCP connect to `Hostname:Port` for `Tcp`. A TCP connect check
uses `HealthCheckRules.TimeoutMs` as its connect timeout; the other `HealthCheckRules` apply to HTTP checks
only, and a `Tcp` origin's `HealthCheckUrl` and `HealthCheckMethod` are ignored.

## TCP selection

TCP endpoints (v7, `TcpEndpoints`; see [TCP Proxy](../README.md#tcp-proxy) in the README) pick an origin once per
connection, from their `OriginServers` list of `Tcp` origins (1 to 64). The pipeline is much shorter than HTTP's: no pinning, canary,
affinity, priority tiers, weights, or slow start.

1. **Candidates**: each listed origin of `Type` `Tcp` (an origin expanded from DNS contributes its instances), in
   list order, keeping only those that are healthy, not ejected, not draining (all read through the
   `HealthFrom` source), and below `MaxParallelRequests` open TCP connections.
2. **Order** by `LoadBalancing`:

| Mode | Behavior |
|------|----------|
| `RoundRobin` (default) | Rotates the candidate list one step per connection. |
| `Random` | Shuffles the candidates. |
| `LeastConnections` | Sorts by open TCP connections (this instance's count), rotating among ties. |
| `FirstAvailable` (7.4.0) | Keeps the list order, so the first available origin takes every connection and the next ones are the failover order. |
| `Hash` (7.4.0) | Orders by the weighted rendezvous rank of the client address (the PROXY v2 source address when the listener accepts PROXY headers), so a client keeps reaching the same origin and fails over to the one that ranked next. |

`PowerOfTwoChoices`, `Weighted`, and `LatencyBased` are rejected for TCP endpoints
(`TcpEndpointLoadBalancingUnsupported`). Instances discovered from DNS SRV are grouped by SRV priority: the lowest
priority's instances come first, ordered by the mode, then the next priority's, so the SRV priority is the failover
order.
3. **Connect** to each candidate in order with `ConnectTimeoutMs` (default 5000). A refused, timed-out, or
   failed connect is a passive health failure on the origin (counting toward `MaxFailures` and ejection) and
   fails over to the next candidate. A success resets the failure count. When none connects, the client is
   closed and `switchboard_tcp_connections_total` counts `no_origin`.

The connection slot on the origin is taken before connecting, so `MaxParallelRequests` is a hard cap on open
TCP connections per origin (and per instance of an expanded origin); a failed connect gives it back. Once
relayed, a connection stays on its origin until it closes, hits `IdleTimeoutMs` or `MaxConnectionLifetimeMs`,
or is drained.

Draining a `Tcp` origin (or its `HealthFrom` source) stops new connections to it at once. Connections already
open keep relaying until the TCP endpoint's `DrainTimeoutMs` (default 30000, 0 to 3600000) has passed since
the drain started, and are then closed gracefully: Switchboard ends both streams with a FIN, so the client reads
end of stream rather than a reset, and a side that has not closed its end within 1 second after that is reset. A
client that reconnects lands on another origin. The same hold applies when the
TCP endpoint is deleted or moved to another listener, or when the origin is removed from its list. At shutdown,
the hold is capped at `Shutdown.DrainTimeoutMs`. Set `DrainTimeoutMs` to the longest a client session may need
to finish, for example 300000 for long-lived RESP connections.

TCP endpoint fields that affect selection: `LoadBalancing` (default `RoundRobin`), `ConnectTimeoutMs` (default
5000, 100 to 300000), `IdleTimeoutMs` (default 0, off), `MaxConnectionLifetimeMs` (default 0, off), and
`DrainTimeoutMs`. The origin's `MaxParallelRequests` (default 10) caps its open connections, so raise it for
TCP origins that hold many long-lived connections.

## Retries and failover

Ejection helps future requests. Retries help *this* one. When an attempt fails before any bytes have been
sent to the client, Switchboard can try another origin (for POST and PATCH, only when the origin never received
the request; see below). `MaxRetries`
on the endpoint caps the extra attempts (0-10). Each retry runs the full selection pipeline again but
excludes the origins already tried, so a request never bounces back onto the backend that just failed it.

What counts as a failure:

- Transport errors and timeouts are always retryable.
- Upstream status codes are retryable when `RetryPolicy.RetryOnStatusCodes` lists them. When that list is
  empty (the default), any 5xx is retryable if `RetryOn5xx` is true, as in v5.

`RetryPolicy` adds three refinements:

- **Backoff with jitter.** `BackoffBaseMs` delays the first retry, doubling for each further retry up to
  `BackoffMaxMs`. With `Jitter` (default on) each delay is randomized between half and all of its value, so
  clients that failed together do not retry together.
- **`Retry-After`.** With `RespectRetryAfter` (default on), a retryable response that carries `Retry-After`
  (seconds or an HTTP date) delays the retry by that long, up to `MaxRetryAfterMs`. If the origin asks for
  longer, Switchboard does not retry and forwards that response to the client. The wait is the longer of
  the backoff and `Retry-After`.
- **Retry budget.** `BudgetPercent` caps retries at that percentage of the endpoint's requests over the last
  `BudgetWindowSeconds`, plus `BudgetMinRetries` that are always allowed. When a pool is struggling, a budget
  stops retries from multiplying the load. A skipped retry forwards the retryable response (or returns
  `502`/`504` for a transport failure) and increments `switchboard_retry_budget_exhausted_total`.

```json
"MaxRetries": 2,
"RetryPolicy": {
  "RetryOnStatusCodes": [ 502, 503, 504 ],
  "BackoffBaseMs": 100, "BackoffMaxMs": 1000, "Jitter": true,
  "BudgetPercent": 20, "BudgetMinRetries": 3, "BudgetWindowSeconds": 10,
  "RespectRetryAfter": true, "MaxRetryAfterMs": 2000
}
```

Two rules keep this safe. Idempotent methods (GET, HEAD, OPTIONS, PUT, DELETE, TRACE) are retried after any
failure; POST and PATCH are retried only when the failed attempt provably never reached the origin (connection
refused, DNS failure, TLS handshake failure, or the connect timeout, before any request body was sent), so a
dead primary fails over to the standby but a request the origin may have processed is never re-sent. A
response to a POST is always relayed, never held back for a retry. A response that has already begun streaming to the client (server-sent events or chunked transfer) can't be
retried, because the client has already seen bytes. In
that case the request fails rather than double-delivering. Likewise, a request whose body is streamed (a chunked
upload, or a `Content-Length` over 1 MiB) is not retried once any of its body was sent to an origin, since
the gateway no longer has those bytes. WebSocket upgrades retry only the connection to
the origin, before the handshake completes.

### Waiting for an origin

By default a request that finds no available origin (every one unhealthy, ejected, draining, or drained) is
answered at once with `502` (or `503` for a `Reject` pinning rule). `RetryPolicy.WaitForOriginMs` (7.4.0, default
0, off; up to 300000) holds such a request instead: selection runs again every `WaitForOriginPollMs` (default 250,
10 to 10000) until an origin is available, and the request then proceeds as usual. When the wait runs out the
request gets the same `502` or `503` it would have had.

```json
"RetryPolicy": { "WaitForOriginMs": 10000, "WaitForOriginPollMs": 250 }
```

- Only the first selection waits, before anything was sent to an origin, so a request whose body already
  streamed to an origin is never held; retries and failover after a failed attempt do not wait.
- The wait is capped by the endpoint's `TimeoutMs`, and ends when the client goes away (`499` in analytics, no
  response).
- WebSocket upgrades wait the same way; a stale-while-revalidate cache refresh does not.
- It suits rolling restarts and cold starts of a single backend, where the gap is seconds. Each held request
  keeps its client connection open, so keep the window short for endpoints with heavy traffic.
- Counted in `switchboard_origin_waits_total` (`endpoint`, `outcome`: `available`, `timeout`,
  `client_disconnected`) and timed in `switchboard_origin_wait_duration_seconds`; analytics counts `OriginWaits`
  and `OriginWaitTimeouts`.

TCP connections do not wait: a TCP endpoint with no available origin closes the client connection at once.

## Timeouts

The endpoint's `TimeoutMs` (default 60000) caps the wait for an origin's response headers. It does not cover
the time spent sending a large request body or relaying a large response; `IdleTimeoutMs` covers those.
`Timeouts` splits it into phases:

| Field | Default | Meaning |
|---|---|---|
| `ConnectTimeoutMs` | 0 (bounded by `TimeoutMs`) | Time to open the TCP and TLS connection |
| `ResponseHeadersTimeoutMs` | 0 (uses `TimeoutMs`) | Time from sending the request to receiving response headers; the smaller of this and `TimeoutMs` applies |
| `IdleTimeoutMs` | 0 (off) | Longest gap between reads of a streamed body (SSE, chunked, or large response; chunked or large upload), or between frames on a WebSocket |

A connect or response-headers timeout fails the attempt like any transport error, so it is retried when the
policy allows and counts toward passive ejection. If the last attempt timed out, the client receives
`504 Gateway Timeout` (`Origin connect timeout` or `Origin response headers timeout`); other failures return
`502 Bad Gateway`. An idle timeout during a stream that already started aborts the stream. Every timeout is
counted in `switchboard_timeouts_total` by phase.

## Connections and DNS

Each origin has its own pool of keep-alive connections. `Connection.DnsRefreshSeconds` (default 300) is the
longest a pooled connection lives, so an origin host name that moves to new addresses is re-resolved without
a restart. `IdleConnectionSeconds` and `MaxConnections` bound idle and total connections. The pooled client
does not follow redirects and does not keep cookies: both are returned to the client.

## Origins expanded from DNS

A host name that resolves to several addresses (a headless Kubernetes service, a DNS round-robin pool) is one
origin to the connection pool, which spreads nothing and checks only one address. Set
`Connection.ExpandAddresses` to true and Switchboard resolves the host name itself and keeps one instance per
A/AAAA address, named `<origin>@<address>` (for example `api@10.0.0.7` or `api@fd00::7`):

- Each instance has its own health check, passive ejection, drain state, request and connection counts, slow
  start, and connection pool. Its connections go to its address, while the `Host` header and the TLS server
  name stay the origin's host name, so virtual hosts and certificates work unchanged.
- Endpoints still name the origin. Each instance is bound with the mapping's `Weight`, `Priority`, and canary
  values, so the instances are peers that split the origin's place in the pool. Cookie affinity and sticky
  hashing work on instance names, so a client sticks to one address. A pinning rule naming the origin matches
  any of its instances.
- The host name is resolved every `Connection.DnsRefreshSeconds` (with 0, once, and again when the host
  name changes). A new
  address starts unhealthy, joins when its checks pass, and ramps through `SlowStartMs`. An address that
  disappears drains: it gets no new requests and is removed once nothing is in flight. If it comes back first,
  it returns to rotation. A failed or empty answer keeps the current instances, logged once, and is retried
  within 10 seconds.
- `Connection.MaxAddresses` (default 64, 1 to 1024) caps the instances; the lowest addresses in ordinal order
  are kept.
- `HealthFrom` between two expanded origins pairs instances by address: `redis-tcp@10.0.0.7` follows
  `redis-http@10.0.0.7`. An instance without a partner runs its own check. When only the source is expanded,
  the follower follows the source's summary (healthy while any instance is).
- Draining the origin drains every instance. An instance can be drained by its own name
  (`POST /origins/api%4010.0.0.7/drain`); that drain is held by this Switchboard instance only and is not
  stored, because instances themselves are never stored. Draining an instance drains the follower instances paired
  with it by address; its drain status lists them in `Followers` and counts their connections in
  `TcpConnections`.
- An address leaves the answer only when the name server drops it. Docker's DNS (a compose service name resolves
  to every replica) and a headless Kubernetes service drop an address once its container is stopping or gone, so
  by then there is nothing left to drain: requests sent to the stopping node in the meantime fail, and the
  endpoint's retry policy decides whether they are retried. For a scale-down with no failed attempts, drain the
  instance by name first, wait until its drain status shows `InFlightRequests` 0 and `AffinityPinsUntilUtc` has
  passed, then remove the node. Long-lived TCP connections to it are cut when the node stops (or by the TCP
  endpoint's `DrainTimeoutMs`, if that comes first), and their clients reconnect to another instance. With Docker
  Compose, set `DnsRefreshSeconds` low (5 to 10) so a new replica joins within seconds; the default 300 can delay it
  by up to 5 minutes. `Docker/pepperx-ha` shows the whole setup.
- The health API returns the origin with its instances in `Instances` (the origin is healthy while any
  instance is), and the dashboard shows the instance count in the health cell and lists each instance (health,
  `HealthFrom` partner, drain state) in the origin's health details. Origin metrics use the
  instance names, carry the origin's labels, and `switchboard_origin_instances` counts the instances.
  Resolutions are counted in `switchboard_dns_resolutions_total` and timed in
  `switchboard_dns_resolution_duration_seconds`; instance changes in `switchboard_origin_instance_changes_total`.
- `ExpandAddresses` cannot be combined with `Protocol` `Http3`.

In tests and embedding applications, `SwitchboardDaemon.OriginExpansion.Resolver` accepts any
`IOriginAddressResolver`.

## Origins discovered from DNS SRV

`Connection.Srv` (7.4.0) builds an origin's instances from DNS SRV records instead of the A/AAAA addresses of its
host name. Each SRV record names a target host and port; Switchboard resolves each target to its addresses and
keeps one instance per address and port, named `<origin>@<address>:<port>` (for example `api@10.0.0.7:8443`,
`api@[fd00::7]:8443`). Everything in [Origins expanded from DNS](#origins-expanded-from-dns) applies to these
instances (own health checks and ejection, drain on removal, `MaxAddresses`, the health API, metrics), with these
differences:

```json
"Hostname": "api.internal.example.com",
"Connection": {
  "Srv": {
    "Name": "_https._tcp.api.internal.example.com",
    "Resolvers": [ "10.0.0.53", "10.0.0.54:5353" ],
    "MinRefreshSeconds": 5,
    "MaxRefreshSeconds": 300,
    "TimeoutMs": 2000
  }
}
```

- **Port.** An instance connects to its address on the SRV record's port; the origin's `Port` is not used for
  them. Health checks go to the same address and port (or `HealthCheckRules.Port` when set). `Host` and the TLS
  server name stay the origin's `Hostname`.
- **Priority.** SRV priority becomes a sub-tier below the mapping's `Priority`: within the mapping's tier, only the
  lowest SRV priority with an available instance takes traffic, and the next SRV priority takes over while it has
  none. A lower mapping `Priority` on another origin still comes first. On TCP endpoints the SRV priority orders
  the failover list.
- **Weight.** SRV weight scales each instance's share in the weight-aware modes (`Weighted`, `LeastConnections`,
  `PowerOfTwoChoices`, `Hash`, and sticky hashing): within one SRV priority, an instance's effective weight is the
  mapping weight times its SRV weight's share of the priority group, normalized so the group's total equals the
  mapping weight times its instance count. A target with several addresses splits its record's weight among them.
  Weight 0 records get a small share (1/100 of the smallest positive weight), as RFC 2782 asks, and when every
  weight in a priority is 0 they share equally. `RoundRobin`, `Random`, `FirstAvailable`, and `LatencyBased`
  ignore it.
- **Refresh.** The record is looked up again when its TTL (the lowest TTL among the SRV records and the address
  records used) runs out, but never sooner than `MinRefreshSeconds` (default 5, 1 to 3600) nor later than
  `MaxRefreshSeconds` (default 300, 1 to 86400); `DnsRefreshSeconds` is not used for the lookup. A failed lookup,
  an empty answer, or an answer whose targets do not resolve keeps the current instances, logged once, and is
  retried after 10 seconds (`MinRefreshSeconds` when that is longer, `MaxRefreshSeconds` when that is shorter). Changing `Name` drains every old instance.
- **Resolvers.** Switchboard asks the DNS servers itself (UDP, then TCP when an answer is truncated), so it can read
  SRV records. `Resolvers` (at most 8; `address`, `address:port`, or `[IPv6]:port`) are tried in order, each with
  `TimeoutMs` (default 2000, 100 to 30000); empty uses the host's resolvers (the network interfaces' DNS servers,
  else `/etc/resolv.conf`). Targets come from the answer's additional section when present, else from A and AAAA
  queries to the same resolvers, else from the system resolver.
- `Srv` cannot be combined with `ExpandAddresses` or `Protocol` `Http3`. A target of `.` (service not available)
  is ignored.
- The health API lists each instance with `SrvTarget`, `SrvPriority`, and `SrvWeight`, and the dashboard shows them
  in the instance list.

`SwitchboardDaemon.OriginExpansion.SrvResolver` accepts any `IOriginSrvResolver` in tests and embedding
applications.

## Configuration reference

Every field is exposed through the management API, `sb.json`, and the OpenAPI document, and all of them
survive a live configuration reload without a restart. Field names are PascalCase, in `sb.json` and in management
API bodies alike, and case-sensitive: any other spelling is ignored. The homes:

**Origin server** (`origin_servers`): `HealthCheckIntervalMs` (default 10000, minimum 250, refused below it rather
than clamped), `UnhealthyThreshold` and `HealthyThreshold`, `SlowStartMs` (default 0), `MaxFailures` (default 5, 0 disables),
`EjectionDurationMs` (default 30000), `MaxEjectionDurationMs` (`max_ejection_duration_ms` column, default 300000),
`EjectionBackoffWindowMs` (`ejection_backoff_window_ms` column, default 60000, 0 disables backoff), `Connection` (`DnsRefreshSeconds` 300, `IdleConnectionSeconds` 90,
`MaxConnections` 0, `Protocol` `Http11`, `ProtocolFallback` true, `ExpandAddresses` false, `MaxAddresses` 64,
`Srv` null),
`HealthCheckRules` for the active probe, `Type` (`type` column, default `Http`), `HealthFrom` (`health_from`
column, default null), `Labels` (`origin_labels` table, telemetry only), and the drain state (`draining` and
`drain_started_utc` columns, changed only through the drain routes).

**Endpoint** (`api_endpoints`): `LoadBalancingMode` (`LoadBalancing` in `sb.json`, default `RoundRobin`),
`LoadBalancingKey` (for `Hash`: `KeySource` `ClientIp`, `KeyName` null, `Fallback` `RoundRobin`),
`StickySessionEnabled` (default false), `StickySessionHeader` (default null, which means the client IP),
`Affinity` (key source, cookie, `LearnFromResponseHeader`, `LearnedTtlSeconds` default 300, and
`DrainTimeoutMs` default 30000), `PinningRules`, `MaxRetries` (default 0), `RetryOn5xx` (default true),
`RetryPolicy` (including `WaitForOriginMs` and `WaitForOriginPollMs`), `TimeoutMs` (default 60000), and `Timeouts`.

**Endpoint-origin mapping** (`endpoint_origin_mappings`): `Weight` (default 100, 0 drains),
`Priority` (default 0), `CanaryHeader` and `CanaryValue` (default null). In `sb.json`, set them with object
entries in the endpoint's `OriginServers` list.

**TCP endpoint** (`tcp_endpoints`): `LoadBalancing` (`RoundRobin`, `Random`, `LeastConnections`, `FirstAvailable`,
or `Hash`),
`ConnectTimeoutMs`, `IdleTimeoutMs`, `MaxConnectionLifetimeMs`, and `DrainTimeoutMs`; see
[TCP selection](#tcp-selection).

**Global**: `AffinityCookieSecret` (default null, which means a random secret per process),
`Forwarding.TrustedProxies` (which decides the client IP used by `ClientIp` keys), and `SharedState` (where
learned affinity entries are kept; see [POLICIES.md](POLICIES.md#sharedstate-store)).

Most numeric fields clamp to their range. `HealthCheckIntervalMs`, the two health thresholds, `Port`,
`MaxParallelRequests`, `RateLimitRequestsThreshold`, `TimeoutMs`, and `MaxRequestBodySize` are refused when out of range. The v6 endpoint and origin
policies are stored in a `policies_json` column added to existing databases by idempotent startup
migrations on SQLite and PostgreSQL. [POLICIES.md](POLICIES.md) lists every field
with its range.

## Putting it together

A realistic checkout endpoint might run latency-based routing across three same-region origins at equal
weight, keep a fourth in a distant region at priority 1 as a cold standby, eject any origin that throws five
consecutive 5xx for thirty seconds, retry failed reads once with backoff and a retry budget, keep
logged-in users on their origin with a signed affinity cookie, and pin one regulated tenant to a dedicated
origin. Each of those is one step of the same pipeline, and the steps always run in the same order.

Start simple. Round-robin with health checks is enough for interchangeable backends. Add weights when
capacity differs, priority when you want standbys, ejection and retries when reliability matters more than
simplicity, sticky sessions or affinity cookies when the backend holds per-client state, pinning rules when
specific tenants belong on specific backends, and canary controls when you're shipping something you want to
watch before it carries everyone.
