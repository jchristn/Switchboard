# Response Caching

Switchboard can answer repeated requests from a cache instead of sending them to your origins. It is a
shared HTTP cache under [RFC 9111](https://www.rfc-editor.org/rfc/rfc9111): what is stored, and for how
long, follows the origin's `Cache-Control`, `Expires`, `ETag`, `Last-Modified`, and `Vary` headers. Caching is
off by default and is turned on per endpoint.

The cache keeps its entries in one of three **stores**, chosen once for the whole instance:

| Store | Where entries live | Shared between instances | Survives a Switchboard restart | Survives a store restart |
|---|---|---|---|---|
| `Memory` (default) | This Switchboard process | No | No | n/a |
| `PepperX`, [Durable mode](#pepperx-durable-mode) | A PepperX cluster: PostgreSQL and extent files on disk | Yes | Yes | Yes |
| `PepperX`, [Memory mode](#pepperx-memory-mode) | One PepperX node's memory | Yes | Yes | No |
| `Redis` | A [Redis](#redis) server, or any server that speaks the Redis protocol | Yes | Yes | Only with Redis persistence on |
| `Redis`, pointed at [PepperX's RESP port](#redis-protocol-on-pepperx) | PepperX, either mode, over RESP | Yes | Yes | As the PepperX mode above |

Every row in this table is covered by automated tests against PepperX v0.2.0 (both modes) and Redis
8.12.1 ([Testing](#testing)).

Response caching shipped in v6.0.0. v7.0.0 adds a second store, `SharedState`, for rate limit counters and
learned affinity; it is configured separately and described in [Shared state store](#shared-state-store).

---

## Contents

- [Quick start](#quick-start)
- [Turning caching on for an endpoint](#turning-caching-on-for-an-endpoint)
- [What is cached](#what-is-cached)
  - [Decision hooks that rewrite requests](#decision-hooks-that-rewrite-requests)
- [How a request is answered](#how-a-request-is-answered)
- [Serving stale entries](#serving-stale-entries)
- [Invalidation and purging](#invalidation-and-purging)
- [Choosing a store](#choosing-a-store)
- [The memory store](#the-memory-store)
- [PepperX](#pepperx)
  - [PepperX Durable mode](#pepperx-durable-mode)
  - [PepperX Memory mode](#pepperx-memory-mode)
- [Redis](#redis)
  - [Redis protocol on PepperX](#redis-protocol-on-pepperx)
- [When the store is unavailable](#when-the-store-is-unavailable)
- [Running several Switchboard instances](#running-several-switchboard-instances)
- [Shared state store](#shared-state-store)
  - [Choosing Redis or PepperX for shared state](#choosing-redis-or-pepperx-for-shared-state)
- [Keys and what the store holds](#keys-and-what-the-store-holds)
- [Management API and dashboard](#management-api-and-dashboard)
- [Metrics, logs, and Grafana](#metrics-logs-and-grafana)
- [Docker Compose](#docker-compose)
- [Security](#security)
- [Troubleshooting](#troubleshooting)
- [Testing](#testing)

---

## Quick start

1. Turn caching on for an endpoint, in `sb.json` or through the dashboard (the endpoint's **Cache** section):

   ```json
   "Cache": { "Enabled": true, "DefaultTtlSeconds": 30 }
   ```

2. Send a request twice. The first response carries `X-Cache: MISS`, the second `X-Cache: HIT` and an `Age`
   header.

That uses the in-process memory store. To share the cache between instances, keep it across restarts, or
give it more room than one process should hold, pick a store in `sb.json` and restart:

```json
"ResponseCache": { "Store": "Redis", "Redis": { "Endpoint": "redis:6379" } }
```

```json
"ResponseCache": { "Store": "PepperX", "PepperX": { "Url": "http://pepperx:8000" } }
```

The store is read at startup. Changing it through the management API (`PUT /settings`) or the dashboard
(**Settings**, **Response cache store**) saves it, and it takes effect after a restart.

---

## Turning caching on for an endpoint

The `Cache` policy of an endpoint:

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Enabled` | bool | `false` | | Turn caching on |
| `MaxEntryBytes` | int | `1048576` (1 MiB) | 1-67,108,864 | Larger bodies are relayed but not stored |
| `DefaultTtlSeconds` | int | `0` | 0-31,536,000 | Lifetime of a response that has no `max-age`, `s-maxage`, or `Expires`. `0` stores such a response only when it has a validator, and then revalidates it on every use |
| `VaryHeaders` | string[] | `[]` | at most 16 | Request headers that select separate entries, in addition to the origin's `Vary` (for example a tenant header the origin does not name) |
| `CacheAuthenticated` | bool | `false` | | Use the cache for authenticated requests. Even then, a response to an authenticated request is stored only when it has `public`, `s-maxage`, or `must-revalidate` |
| `StaleRetentionSeconds` | int | `3600` | 0-604,800 | How long an entry with an `ETag` or `Last-Modified` is kept after it goes stale, so it can be revalidated with a `304` instead of fetched again |
| `CoalesceMisses` | bool | `true` | | Concurrent misses for one URL wait for the first one's response instead of all going to the origin |
| `StaleWhileRevalidateSeconds` | int | `0` | 0-604,800 | Seconds past expiry during which a stale entry is served at once (`X-Cache: STALE`) while one request refreshes it from the origin. The origin's `stale-while-revalidate` directive takes precedence. `0` is off |
| `StaleIfErrorSeconds` | int | `0` | 0-604,800 | Seconds past expiry during which a stale entry is served (`X-Cache: STALE`) instead of an error when the origin fails. The origin's `stale-if-error` directive takes precedence. `0` is off |

```json
"Cache": {
  "Enabled": true,
  "DefaultTtlSeconds": 30,
  "VaryHeaders": [ "X-Tenant" ],
  "MaxEntryBytes": 1048576
}
```

Numbers out of range are clamped. [POLICIES.md](POLICIES.md#cache) is the field reference for every policy;
this document explains how caching behaves.

---

## What is cached

`GET` responses with status 200, 203, 204, 300, 301, 308, 404, 405, 410, 414, or 501 and a known size up to
`MaxEntryBytes`. `HEAD` is answered from a `GET`'s entry, with that entry's `Content-Length` and no body; a `HEAD`
miss goes to the origin as `HEAD` and is not stored. The stored body is the origin's, uncompressed;
[Compression](POLICIES.md#compression) is applied each time an entry is sent, so one entry serves every
`Accept-Encoding`.

How long an entry is fresh: `s-maxage`, else `max-age`, else `Expires` minus `Date`, else
`DefaultTtlSeconds`. An entry with a validator (`ETag` or `Last-Modified`) is kept for its freshness plus
`StaleRetentionSeconds`, so it can be revalidated after it goes stale; one without a validator is kept only
while fresh. Either is kept longer when its [stale-while-revalidate or stale-if-error
window](#serving-stale-entries) is longer. The store is told this lifetime and removes the entry itself when it
ends.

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
| The store refused or failed the write | `store_failed` |

`store_failed` covers a store that cannot be reached, an entry larger than the memory store's cap, and a full
PepperX Memory-mode node or Redis server that refuses writes (see [PepperX Memory mode](#pepperx-memory-mode)
and [Redis](#redis)).

**Requests that skip the cache** (`X-Cache: BYPASS`): `Cache-Control: no-store`, gRPC, and authenticated requests (an `Authenticated` route, or any `Authorization` header) unless
`CacheAuthenticated` is true. Methods other than `GET` and `HEAD` never use the cache. A request whose
[decision hook](POLICIES.md#hooks) (an embedding application's, or a [script](SCRIPTING.md)) asks for a
[response transform](POLICIES.md#response-transforms) (`ResponseMode` other than `None`) also bypasses the cache:
it is not answered from the cache, and its response, transformed or not, is not stored, so one client's
transformed response is never served to another. So does a request whose decision rewrites what the origin is
sent, unless the decision names a cache partition; see [Decision hooks that rewrite requests](#decision-hooks-that-rewrite-requests).

### Decision hooks that rewrite requests

The cache key is the URL the client sent (see [Keys and what the store holds](#keys-and-what-the-store-holds)). A
[decision hook](POLICIES.md#hooks) or a [script](SCRIPTING.md) can change what the origin is sent, per caller:
`RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, or `ReplaceBody`. Two tenants can then send the same
URL (`GET /v1/projects/mine`) and get different answers (`/v1/projects/p-acme` and `/v1/projects/p-globex` at the
origin). If those answers were stored under the client's URL, the second tenant would be served the first tenant's
data.

So a `Continue` decision that sets any of those five rewrites bypasses the cache for that request
(`X-Cache: BYPASS`):

- the request is not looked up, so it is never answered from another request's entry;
- its response is not stored;
- it never joins miss coalescing and never starts a stale-while-revalidate refresh, which would otherwise replay
  one caller's rewritten request into an entry other callers read.

A decision that changes only the identity, claims, history tags, or body capture is not a rewrite and is cached as
before (with `CacheAuthenticated` deciding for authenticated requests, as usual).

To cache rewritten requests safely, the decision sets `GatewayDecision.CacheVaryKey` (1 to 256 characters, no
control characters; an invalid key fails the request closed with 500 like any invalid decision). The request is then
looked up and stored under the URL's key plus that key, so it shares entries only with requests whose decision gave
the same `CacheVaryKey`:

```csharp
GatewayDecision d = GatewayDecision.Continue();
d.RewritePath = "/v1/projects/p-" + tenant;
d.CacheVaryKey = "tenant:" + tenant;   // one cache partition per tenant
return d;
```

Rules for the key:

- **It must determine the rewrite.** Two requests with the same URL and the same `CacheVaryKey` may be answered from
  the same entry, and a stale-while-revalidate refresh sends whichever request triggered it. Use the value the
  rewrite depends on (the tenant, the plan), never something broader.
- **It is part of the cache key, not a secret store.** It is never logged, but it is written to the cache store in
  the key (`...|vary={key}|#{hash}`); do not put tokens or personal data in it.
- **Partitions follow the URL.** Purging the URL, its path prefix, or the endpoint, and the invalidation after an
  unsafe request, remove every partition of that URL.
- A decision may also set `CacheVaryKey` without a rewrite, to keep its callers' entries apart.
- A decision that asks for a response transform still bypasses the cache, whatever `CacheVaryKey` says.

---

## How a request is answered

The cache runs after the endpoint's other checks (IP filter, maintenance, authentication, rate limit) and
before an origin is chosen, so a hit still counts against the rate limit and still needs credentials.

1. **Lookup.** The key is the endpoint, the scheme and host, the path and query as sent, and the values of
   the vary headers (see [Keys](#keys-and-what-the-store-holds)).
2. **Fresh entry:** sent from the cache with `X-Cache: HIT` and `Age`. The origin is not contacted.
3. **Stale entry within its stale-while-revalidate window:** sent at once with `X-Cache: STALE`, and the
   request then refreshes the entry from the origin (see [Serving stale entries](#serving-stale-entries)).
4. **Stale entry with a validator:** the gateway sends `If-None-Match` or `If-Modified-Since` to the origin.
   On `304` it refreshes the entry's headers and lifetime and sends the stored body (`X-Cache: REVALIDATED`);
   otherwise it sends, and stores, the new response (`X-Cache: MISS`).
5. **Nothing usable:** the request goes to the origin (`X-Cache: MISS`) and the response is stored when
   allowed. With `CoalesceMisses`, concurrent misses for the same URL on one instance wait for the first
   response instead of all reaching the origin.
6. **The origin fails** (no origin available, a connection failure or timeout, or `500`, `502`, `503`, or
   `504`) **and a stale entry is within its stale-if-error window:** the entry is sent with `X-Cache: STALE`
   instead of the error.

**Request directives.** `no-cache`, `max-age=0`, and `Pragma: no-cache` (without `Cache-Control`) go to the
origin, revalidating when the entry has a validator. `max-age=N` refuses entries older than N seconds.
`only-if-cached` returns `504` when nothing fresh is cached, without asking the origin.

**Conditional requests.** The client's own `If-None-Match` and `If-Modified-Since` are not forwarded on a
cacheable request; the gateway answers them, from the entry or from the origin's full response, with `304`
when they match.

**Response headers.** `X-Cache` on `GET` and `HEAD` responses from the cache or the origin (not on other methods, or on errors
Switchboard generates): `HIT`, `MISS`, `REVALIDATED`,
`STALE`, or `BYPASS`. A hit or stale answer also carries `Age`. CORS, rate limit, and response-phase
[HeaderRules](POLICIES.md#headerrules) are applied to hits as to origin responses, and `x-sb-origin-id` names
the origin that produced the entry. Remove `X-Cache` with a response header rule if you do not want it
exposed.

---

## Serving stale entries

Two settings let an expired entry be served without the origin, after RFC 5861. Both are off by default; each
is set on the endpoint's `Cache` policy, and the origin can set or override it per response with the
`Cache-Control` directive of the same name.

| Policy field | Directive | When the stale entry is served |
|---|---|---|
| `StaleWhileRevalidateSeconds` | `stale-while-revalidate=N` | Always within the window: the client is answered at once, and the entry is refreshed from the origin |
| `StaleIfErrorSeconds` | `stale-if-error=N` | Only when the origin fails: no origin available, a connection failure or timeout, or `500`, `502`, `503`, or `504` |

The window starts when the entry expires. The origin's directive takes precedence over the policy, so
`stale-if-error=0` turns it off for one response. Neither ever applies to a response marked `must-revalidate`,
`proxy-revalidate`, or `no-cache`, and stale-while-revalidate does not apply to a request with
`Cache-Control: no-cache` or a `max-age=N` the entry is older than. Stale answers carry `X-Cache: STALE` and
`Age`, and count as `stale` in the statistics and in `switchboard_cache_requests_total`.

**stale-while-revalidate.** The request that finds the stale entry is answered from it, then (on the same
request handler, after the response has gone) sends the origin a request to refresh it: conditional when the
entry has a validator (a `304` makes it fresh again), otherwise a full `GET` whose response replaces it. Only
one refresh per entry runs at a time on an instance; other requests meanwhile get the stale entry too. The
refresh is not cancelled when the client disconnects, and a refresh that fails leaves the entry as it was. A
`HEAD` is answered stale but never starts a refresh. Over HTTP/1.1 keep-alive, the next request on the same
connection waits for the refresh to finish.

**stale-if-error.** The request goes to the origin as usual (with retries, if the endpoint allows them). If
every attempt fails, the client gets the stale entry instead of `502`, `503`, or `504`; an error status from
the origin is replaced only for `500`, `502`, `503`, and `504`. Other statuses (`404`, `429`) are relayed.

Entries are kept for the longer of their stale windows, so an entry without a validator is still there to
serve stale. Windows are capped at 604,800 seconds (seven days).

```json
"Cache": {
  "Enabled": true,
  "DefaultTtlSeconds": 30,
  "StaleWhileRevalidateSeconds": 30,
  "StaleIfErrorSeconds": 86400
}
```

---

## Invalidation and purging

- **Unsafe requests.** A successful (2xx or 3xx) `POST`, `PUT`, `PATCH`, or `DELETE` deletes the cached
  responses for its URL, on every caching endpoint, before the response is sent. With a shared store this
  clears every instance's view.
- **Expiry.** Each entry is written with its lifetime; the store drops it when that ends.
- **Purge API.** `POST /_sb/v1.0/cache/purge` deletes one path, every path under a prefix, one endpoint's
  entries, or everything ([Management API](#management-api-and-dashboard)). The dashboard's **Response
  cache** panel calls it.
- **Changing an endpoint.** Entries are keyed by endpoint identifier, so renaming an endpoint leaves the old
  entries to expire; purge them if they must go at once.

A purge that cannot complete (the store is unreachable or fails part way) returns `503` with the number of
keys deleted before the failure. A purge never reports success without having happened.

---

## Choosing a store

| You need | Use |
|---|---|
| One instance, a small hot set, nothing to run | `Memory` |
| Several instances that should share hits and purges | `PepperX` or `Redis` |
| Cached responses that survive restarts of everything, or more than memory holds | `PepperX` in Durable mode |
| A fast shared cache, with REST, S3, and dashboard access to the entries, no database | `PepperX` in Memory mode |
| You already run Redis, or a managed Redis service | `Redis` |
| PepperX, but over the Redis protocol | `Redis` pointed at PepperX's RESP port |

Only `ResponseCache.Store` changes between them; endpoint policies, behavior, headers, and metrics are the
same for every store.

For a short guide to running Redis or PepperX and configuring each for the response cache and for shared state, see
[docs/REDIS_AND_PEPPERX.md](REDIS_AND_PEPPERX.md).

---

## The memory store

```json
"ResponseCache": { "Store": "Memory", "MemoryMaxBytes": 67108864 }
```

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `MemoryMaxBytes` | long | `67108864` (64 MiB) | 1 MiB-16 GiB | Size cap (bodies, headers, and keys). Past it the least recently used entries are dropped |

Entries live in the Switchboard process: each instance has its own cache, it is empty after a restart, and a
purge or an invalidation clears only the instance that handled it. An entry larger than the cap is not
stored (`store_failed`). `GET /cache` reports the entry count and bytes held.

---

## PepperX

[PepperX](https://github.com/jchristn/PepperX) is an object and key-value server with REST, S3, WebSockets,
MCP, and Redis (RESP) interfaces. Switchboard's `PepperX` store uses its REST API: each entry is an object
in one container, written with `x-pepperx-ttl-seconds` so PepperX expires it, and purges enumerate the
container by key prefix and delete what they find.

```json
"ResponseCache": {
  "Store": "PepperX",
  "PepperX": { "Url": "http://pepperx:8000", "Container": "switchboard-cache", "TimeoutMs": 2000 }
}
```

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `PepperX.Url` | string | `http://localhost:8100` | | Base URL of the PepperX REST API |
| `PepperX.Container` | string | `switchboard-cache` | | Container that holds the entries; created on first use (and again if it disappears) |
| `PepperX.TimeoutMs` | int | `2000` | 100-60,000 | Timeout for each PepperX call. A call that fails or times out is a miss or a skipped write |

The settings are the same for both PepperX modes; the mode is chosen on the PepperX node. Use a separate
`Container` per Switchboard deployment that shares a node, so a purge in one does not clear the other. PepperX
v0.2.0 is the version tested; it is alpha software.

### PepperX Durable mode

The PepperX default. Metadata is in PostgreSQL and payloads are extent files on disk, so cached responses
survive restarts of Switchboard and of PepperX, several PepperX nodes can serve the same data, and capacity is
disk rather than memory. Expiry follows PostgreSQL's clock: an expired entry is invisible at once, and the
sweeper removes it later.

Durable mode is selected by `"Database": { "Type": "Postgresql" }` and `"Storage": { "Driver": "Disk" }` in
the PepperX settings, or `PEPPERX_MODE=Durable`. `Docker/compose.pepperx-disk.yaml` runs one
([Docker Compose](#docker-compose)).

### PepperX Memory mode

New in PepperX v0.2.0: one node that keeps everything in process memory, with no PostgreSQL and no extent
volume. It is faster than Durable mode, and **everything is lost when the node restarts**. For a response
cache that is usually acceptable: after a restart Switchboard misses, fills the cache again from the origins,
and recreates its container on the first write (that first write is skipped).

Select it with `PEPPERX_MODE=Memory`, or with both `"Database": { "Type": "Memory" }` and
`"Storage": { "Driver": "Memory" }`. A mixed pair stops the node at startup.

**Set an eviction policy.** PepperX enforces a memory limit (`Storage.Memory.MaxMemoryBytes` or
`PEPPERX_MEMORY_MAX_BYTES`; `0` means 75% of available memory, the minimum is 16 MiB) with Redis's eviction
policies, and its default is `noeviction`: when the node is full it refuses writes with
`507 Insufficient Storage`. Switchboard then serves every new response from the origin without caching it
(`store_failed`), while the entries already cached keep being served. For a node that only holds cached
responses, set a policy that evicts:

| Policy | Effect for Switchboard |
|---|---|
| `allkeys-lru` (recommended for a node used only as a cache) | The least recently used entries make room |
| `allkeys-lfu` | The least frequently used entries make room; a small hot set stays |
| `volatile-lru`, `volatile-lfu`, `volatile-ttl`, `volatile-random` | Same, among keys with an expiry. Every Switchboard entry has one, so these also work, and they protect other data on the node that has no expiry |
| `noeviction` (PepperX's default) | Writes refused when full; nothing new is cached until entries expire |

```bash
PEPPERX_MODE=Memory
PEPPERX_MEMORY_MAX_BYTES=536870912
PEPPERX_MEMORY_EVICTION_POLICY=allkeys-lru
```

The limit and policy can also be changed on a running node (`PUT /v1.0/admin/memory` or `CONFIG SET`).
PepperX counts each entry as its value plus 96 bytes plus twice the key length, so allow for keys when
sizing; give the container about twice the data limit in memory for the runtime. Memory mode is a single
node and refuses backups and rehydration. See PepperX's `MEMORY_MODE.md` for the details.

### Redis protocol on PepperX

PepperX also serves the Redis protocol (port 6379 in its container), in both modes. Switchboard's `Redis`
store works against it unchanged, and the entries are plain string keys:

```json
"ResponseCache": { "Store": "Redis", "Redis": { "Endpoint": "pepperx:6379" } }
```

Use this when you prefer the Redis store's behavior (one connection, `SET ... PX`, `SCAN` purges) or want to
switch between PepperX and Redis by changing only the endpoint. Over RESP, PepperX keeps the keys in its
`resp` containers rather than in `PepperX.Container`.

---

## Redis

The `Redis` store keeps each entry as a string key on a Redis server, written with `SET ... PX` so Redis
expires it. It uses one multiplexed connection ([StackExchange.Redis](https://stackexchange.github.io/StackExchange.Redis/)),
opened on the first cache request and re-established in the background if it drops.

```json
"ResponseCache": {
  "Store": "Redis",
  "Redis": {
    "Endpoint": "redis:6379",
    "Password": null,
    "Database": 0,
    "KeyPrefix": "switchboard-cache:",
    "TimeoutMs": 2000
  }
}
```

| Field | Type | Default | Range | Description |
|---|---|---|---|---|
| `Redis.Endpoint` | string | `localhost:6379` | | `host:port`. StackExchange.Redis options may follow, separated by commas: `ssl=true` for TLS, `user=name` for an ACL user, `sslHost=name` for the certificate's name, or several `host:port` entries for a cluster |
| `Redis.Password` | string | `null` | | Password (`AUTH`). Masked as `********` by `GET /settings`; sending the mask back keeps it. Put it here, not in `Endpoint`, which is not masked |
| `Redis.Database` | int | `0` | 0-255 | Database number. Redis Cluster has only database 0 |
| `Redis.KeyPrefix` | string | `switchboard-cache:` | | Prefix of every key Switchboard writes. Purges delete only keys under it, so the server can hold other data or other Switchboard deployments (give each its own prefix) |
| `Redis.TimeoutMs` | int | `2000` | 100-60,000 | Timeout for connecting and for each command. A command that fails or times out is a miss or a skipped write |

**Configure Redis as a cache.** Without a memory limit Redis grows until the machine runs out of memory;
with `maxmemory` and the default `noeviction` it refuses writes when full (`store_failed`, as with PepperX
Memory mode above). Set both:

```
maxmemory 512mb
maxmemory-policy allkeys-lru
```

Use a `volatile-*` policy instead when the same Redis holds data that must not be evicted; every Switchboard
key has an expiry. Persistence (RDB or AOF) is optional: without it the cache is empty after Redis restarts,
which only costs origin requests.

**Purges** scan every primary for `KeyPrefix` plus the purge prefix (`SCAN ... MATCH`, with `*`, `?`, `[`, `]`,
and `\` in URLs escaped so they match only themselves) and delete what they find, one key per command,
pipelined, so keys in different cluster slots never share a command (Redis Cluster itself is not tested). A large cache takes a moment to purge; reads and writes are not
blocked meanwhile.

**Managed services and TLS.** Most managed Redis services require TLS and a password:

```json
"Redis": { "Endpoint": "my-cache.example.com:6380,ssl=true", "Password": "..." }
```

Add `user=name` for an ACL user. Redis 8.12.1 and PepperX's RESP port are the servers tested; other servers
that implement the same commands (`GET`, `SET` with `PX`, `DEL`, `SCAN`) are expected to work but are not
tested.

---

## When the store is unavailable

Caching never makes a request fail:

- A lookup that fails or times out is a miss; the request goes to the origin.
- A write that fails is skipped (`store_failed`); the response is still sent.
- The invalidation after a `POST`, `PUT`, `PATCH`, or `DELETE` is attempted, and the request succeeds even
  when it fails (stale entries then live until they expire or are purged).
- A purge returns `503` and says it did not complete.
- A warning is logged at most once a minute per store, naming the server but never credentials.

How long a request waits depends on the failure:

| Failure | Wait per cache operation |
|---|---|
| Redis refuses connections or is disconnected | None: commands fail at once while the store reconnects in the background |
| PepperX refuses connections | None beyond the refused connection |
| The server accepts connections but does not answer | Up to `TimeoutMs` |

Keep `TimeoutMs` low (the default 2,000 ms, or less on a local network): a slow cache is worse than none.

---

## Running several Switchboard instances

With a shared store (`PepperX` or `Redis`), every instance that points at the same server and container (or
key prefix) shares entries: a response cached by one is a hit on the others, and an invalidation or a purge on
any instance clears it for all. Request counters (`GET /cache` and the metrics) are per instance; sum them
across instances.

Miss coalescing works within an instance: two instances missing the same URL at the same moment can each
ask the origin once.

With the `Memory` store each instance has its own cache. A purge reaches only the instance that receives it,
so behind a load balancer some instances may keep serving the old entry until it expires. Use a shared store
when purges must take effect everywhere.

---

## Shared state store

Next to the response cache store, v7.0.0 adds a second global store, `SharedState`, for small values that
instances must agree on: counters for rate limits with `"Scope": "Shared"` and entries for learned affinity
(`Affinity.LearnFromResponseHeader`). It is configured separately from `ResponseCache`, and it is created
once at startup, so a change needs a restart.

| Store | Shared between instances | Notes |
|---|---|---|
| `Memory` (default) | No | Correct for one instance. `/config/validate` warns when a shared rate limit or learned affinity uses it |
| `Redis` | Yes | Any Redis server |
| `PepperX` | Yes | A PepperX node's RESP port (Memory or Durable mode) |
| Host store (7.2.0) | As the store reports (`IsShared`) | An `ISharedStateStore` an embedding application passes in `SwitchboardHostOptions.SharedStateStore` (or `LearnedAffinityStore` for learned affinity only). Overrides `SharedState.Store`; reported as `host:<Name>`. See [EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host) |

How the two stores relate:

| | `ResponseCache` | `SharedState` |
|---|---|---|
| Holds | Cached responses (vary records and entries) | Shared rate limit counters, learned affinity entries |
| Used by | Endpoints with `Cache` enabled | Endpoints with `RateLimit.Scope: Shared` or `Affinity.LearnFromResponseHeader` |
| Stores | `Memory`, `PepperX` (REST), `Redis` | `Memory`, `PepperX` (RESP), `Redis` |
| Default `KeyPrefix` | `switchboard-cache:` (Redis) | `switchboard-state:` |
| Default `TimeoutMs` | 2000 | 500 |
| When unreachable | Lookups miss, writes are skipped | `OnStoreFailure` for rate limits; `Affinity.LearnedOnStoreFailure` for learned affinity (default: normal selection) |
| Applies after | Restart | Restart |

Neither store depends on the other: an instance can share its cache and keep shared state in memory, or the
other way round. The settings database (SQLite or PostgreSQL) holds neither.

PepperX is reached over RESP for shared state, not over REST, because the store needs atomic increments and
set-if-absent with an expiry. Both server stores use the same StackExchange.Redis connection code as the
`Redis` cache store (lazy connect, fail fast while disconnected, reconnect in the background). No scripts
are used. The data commands are `GET`, `SET` with `NX` and `EX` or `PX`, `SETEX` or `PSETEX`, `INCR`,
`INCRBY`, `DECR`, `EXPIRE` or `PEXPIRE`, `UNLINK`, `SELECT`, and `MULTI`/`EXEC`; at connect time the client library also sends
`HELLO`, `CLIENT SETNAME`/`SETINFO`/`ID`, `ECHO`, `INFO`, `CONFIG GET`, `PING`, `SUBSCRIBE`, and probes for
`CLUSTER` and `SENTINEL`, whose "unknown command" replies it ignores (a standalone Redis refuses them too).
PepperX v0.2.0 supports every one of the others in both modes.

### Choosing Redis or PepperX for shared state

Both are supported, and the same tests run against Redis and against PepperX in both modes: the store
contract, one shared rate limit across two gateways, and learned affinity across two gateways (with expiry,
`DELETE`, and origin failover). A paused Redis and a restarted Memory-mode PepperX are tested too.

| | Redis | PepperX, Memory mode | PepperX, Durable mode |
|---|---|---|---|
| Authentication | `Password`, or an ACL user (`user=` in `Endpoint`) | None. A `Password` is not checked; Switchboard warns at startup when one is set | None |
| TLS | `ssl=true` in `Endpoint` | None on the RESP port | None on the RESP port |
| After a store restart | Empty unless persistence is on | Empty | Kept |
| Latency per command | Memory | Memory | A PostgreSQL transaction |

Which to use:

- **Redis** when the store is reached over a network you do not fully trust, when you need a password or
  TLS, or when you already run Redis.
- **PepperX in Memory mode** when you already run PepperX (for example as the response cache store) and
  the RESP port stays on a private network, such as a compose network or a private subnet. One server then
  holds the cache and the shared state, under different `KeyPrefix` values.
- **PepperX in Durable mode** works too, but every shared rate limit check waits for a PostgreSQL
  transaction. Shared state is short-lived, so keeping it across restarts gains little; prefer Memory mode.

Losing the store's contents, as a Memory-mode PepperX or a Redis without persistence does on restart, is
safe: rate limit counters start again from zero (so right after the restart a key can be admitted up to its
`PermitLimit` again, even if it had used it up), and sessions with a learned origin go through normal origin selection until they are learned again. While
the store is restarting, requests are still served as described below.

PepperX in Memory mode as the shared state store, with Docker:

```bash
docker run -d --name pepperx -p 127.0.0.1:6379:6379 \
  -e PEPPERX_MODE=Memory \
  -e PEPPERX_MEMORY_MAX_BYTES=268435456 \
  -e PEPPERX_MEMORY_EVICTION_POLICY=allkeys-lru \
  jchristn77/pepperx-server:v0.2.0
```

```json
"SharedState": {
  "Store": "PepperX",
  "PepperX": { "Endpoint": "pepperx-host:6379", "KeyPrefix": "switchboard-state:", "TimeoutMs": 500 }
}
```

Redis, with Docker:

```bash
docker run -d --name redis -p 127.0.0.1:6379:6379 redis:8.12.1 \
  redis-server --maxmemory 256mb --maxmemory-policy allkeys-lru --save "" --appendonly no --requirepass "<password>"
```

```json
"SharedState": {
  "Store": "Redis",
  "Redis": { "Endpoint": "redis-host:6379", "Password": "<password>", "KeyPrefix": "switchboard-state:", "TimeoutMs": 500 }
}
```

In Compose, put the store on the same network as every Switchboard instance and use its service name as the
host. `Docker/compose.pepperx-ram-resp.yaml` (PepperX in Memory mode) and `Docker/compose.redis.yaml` (Redis)
already do this for both the response cache and shared state; see [Docker Compose](#docker-compose). The
part that matters for shared state:

```yaml
services:
  switchboard:
    image: 'jchristn77/switchboard:v7.6.0'
    volumes:
      - ./sb.json:/app/sb.json   # with "SharedState": { "Store": "PepperX", "PepperX": { "Endpoint": "pepperx:6379" } }
    depends_on:
      pepperx:
        condition: service_healthy

  pepperx:
    image: 'jchristn77/pepperx-server:v0.2.0'
    environment:
      - PEPPERX_MODE=Memory
      - PEPPERX_MEMORY_MAX_BYTES=268435456
      - PEPPERX_MEMORY_EVICTION_POLICY=allkeys-lru
    healthcheck:
      test: ["CMD", "curl", "--fail", "--silent", "http://127.0.0.1:8000/v1.0/api/health"]
      interval: 5s
      timeout: 5s
      start_period: 20s
      retries: 2
```

Every Switchboard instance must use the same `Endpoint`, `Database`, and `KeyPrefix`.

The cache and the shared state can use the same server; keep their `KeyPrefix` values different so a cache
purge never touches shared state. The default `TimeoutMs` is 500, shorter than the cache's, because a shared
rate limit waits for the store on every request. Keys are `{KeyPrefix}rl|...` for rate limit counters and
`{KeyPrefix}aff|...` for learned affinity, with every client value replaced by a SHA-256 digest. A Memory-mode
PepperX node or Redis needs an eviction policy that removes keys with an expiry first (`volatile-lru` or
`allkeys-lru`); every shared state key has one.

When the store cannot be reached, a shared rate limit follows its `OnStoreFailure` (`LocalFallback` counts per instance,
`FailOpen` allows), and learned affinity follows `Affinity.LearnedOnStoreFailure`: normal origin selection by default, or
`503` with `Reject503`. `switchboard_shared_state_up` is 0 while the store is disconnected, and
`switchboard_shared_state_operations_total` counts each operation by outcome. Every field is in
[POLICIES.md](POLICIES.md#sharedstate-store).

A command that times out is not withdrawn: if the server is slow rather than down, a command Switchboard
already sent can still run once the server catches up. For a shared rate limit, a late increment counts a
request that `OnStoreFailure` already decided, so the limit is briefly stricter (never looser) until the
window's counter expires; see [POLICIES.md](POLICIES.md#shared-scope). For learned affinity, a late write
still records the origin that served the session, and a late delete still removes the entry. Commands not yet
sent when the connection drops fail at once and are never sent later, and Switchboard does not retry shared
state commands.

---

## Keys and what the store holds

Each URL has one small **vary record** and one **entry** per variant:

```
{endpoint}|{path and query}|{scheme}://{host}|~        vary record: the JSON list of vary header names
{endpoint}|{path and query}|{scheme}://{host}|#{hash}  entry: one variant (hash of the vary header values)
```

A request whose decision hook set `CacheVaryKey` uses `{endpoint}|{path and query}|{scheme}://{host}|vary={key}|`
in place of the URL's prefix, with the same `~` and `#{hash}` suffixes (see
[Decision hooks that rewrite requests](#decision-hooks-that-rewrite-requests)).

`%` and `|` inside a part are escaped, so a purge by path or prefix is a key prefix delete. The vary record
is kept at least an hour. The `Redis` store adds `KeyPrefix` in front; the `PepperX` store uses the key as the
object key in its container.

An entry is the status, content type, end-to-end headers, the origin's body, and the times needed for `Age`,
in a compact binary form (`SBC1`). Entries are not encrypted; see [Security](#security).

---

## Management API and dashboard

```
GET  /_sb/v1.0/cache          statistics
POST /_sb/v1.0/cache/purge    delete entries
```

Both are served on the management listener (`Management.Port`, default 9000), not on the gateway ports:

```bash
curl -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/cache
```

```json
{
  "store": "redis",
  "hits": 1200,
  "misses": 87,
  "revalidations": 12,
  "stale": 4,
  "bypasses": 30,
  "stores": 90,
  "endpoints": [ "catalog" ]
}
```

`store` is `memory`, `pepperx`, or `redis`. `entries` and `bytes` are reported for the memory store only:
PepperX's counts include expired objects until its sweeper runs, and a Redis database's key count covers
more than this cache. The counters are since startup, for this instance.

Purge body (every field optional; an empty body deletes everything):

```json
{ "EndpointIdentifier": "catalog", "Prefix": "/api/items/" }
```

`Path` deletes one path and query (every host and variant); `Prefix` every path starting with it. The reply
is `{ "deletedKeys": 6 }`. Purging needs a credential that is not read-only. Full details:
[REST_API.md](REST_API.md#response-cache).

In the dashboard, an endpoint's **Cache** section edits its policy, the **Response cache** panel shows the
statistics and purges, and **Settings**, **Response cache store** chooses the store (restart required). The Redis
password field shows that a password is set without revealing it.

---

## Metrics, logs, and Grafana

| Metric | Labels | Meaning |
|---|---|---|
| `switchboard_cache_requests_total` | endpoint, result (`hit`, `miss`, `revalidated`, `stale`, `bypass`, `unavailable`) | Requests on caching endpoints; `stale` is an answer from an expired entry, `unavailable` an `only-if-cached` miss |
| `switchboard_cache_bytes_served_total` | endpoint | Body bytes sent from the cache |
| `switchboard_cache_stores_total` | endpoint | Responses stored |
| `switchboard_cache_not_stored_total` | endpoint, reason | Responses not stored, by [reason](#what-is-cached) |
| `switchboard_cache_purged_total` | reason (`purge`, `invalidation`) | Keys deleted by the purge API or by unsafe requests |

A rising `store_failed` count means the store is down, full, or too slow for `TimeoutMs`. The startup log
names the store (`response cache store: redis`), and the Redis store logs when it connects.

The **Switchboard / Response Cache** Grafana dashboard shows the hit ratio, results, what was stored and why
not, bytes served from the cache, and purges. When PepperX runs in the compose stack, Grafana's **PepperX**
folder adds its own dashboards, including **PepperX - Memory** (used bytes, limit, evictions, OOM refusals,
keyspace hits) for a Memory-mode node.

---

## Docker Compose

`Docker/compose.yaml` (and `compose.sqlite.yaml`, `compose.postgres.yaml`) use the memory store. One compose
file per shared store runs the same stack (SQLite, dashboard, observability) plus the store, already
configured:

| File | Store | Store service (on the compose network) | `ResponseCache` in its `sb.json` |
|---|---|---|---|
| `compose.redis.yaml` | Redis 8.12.1 (512 MB, `allkeys-lru`, no persistence) | `redis:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "redis:6379" } }` |
| `compose.pepperx-ram.yaml` | PepperX v0.2.0, Memory mode (512 MiB, `allkeys-lru`; lost when PepperX restarts) | `pepperx:8000` | `{ "Store": "PepperX", "PepperX": { "Url": "http://pepperx:8000" } }` |
| `compose.pepperx-disk.yaml` | PepperX v0.2.0, Durable mode (PostgreSQL and disk; survives PepperX restarts) | `pepperx:8000` | `{ "Store": "PepperX", "PepperX": { "Url": "http://pepperx:8000" } }` |
| `compose.pepperx-ram-resp.yaml` | PepperX v0.2.0, Memory mode, over the Redis protocol | `pepperx:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "pepperx:6379" } }` |
| `compose.pepperx-disk-resp.yaml` | PepperX v0.2.0, Durable mode, over the Redis protocol | `pepperx:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "pepperx:6379" } }` |

```bash
cd Docker
docker compose -f compose.redis.yaml up -d
```

Each file mounts its own settings from `Docker/cache/<name>/sb.json` (the same as `Docker/sb.json` apart
from `ResponseCache`, and `SharedState` in two of them); `Docker/cache/pepperx-disk/pepperx.json` is the Durable node's settings. Endpoints and
origins live in `Docker/data/` as with `compose.yaml`, so switching files keeps them. Stop one stack
(`docker compose -f <file> down`) before starting another: they use the same container names and ports.

The store's ports are published on `127.0.0.1` only, for inspection: PepperX REST on `8100`, and Redis or
PepperX RESP on `6379`. PepperX sends its telemetry to the stack's collector.

To use a Redis or PepperX you already run, start `compose.yaml` and set `ResponseCache` in `Docker/sb.json`
(or in the dashboard), then `docker compose restart switchboard`.

Two files also keep shared rate limits and learned affinity in their store: `compose.redis.yaml`
(`"SharedState": { "Store": "Redis", "Redis": { "Endpoint": "redis:6379" } }`) and
`compose.pepperx-ram-resp.yaml` (`"SharedState": { "Store": "PepperX", "PepperX": { "Endpoint": "pepperx:6379" } }`),
both with `KeyPrefix` `switchboard-state:`. The other files keep them in the memory store. To share them
through the store another PepperX file runs, add
`"SharedState": { "Store": "PepperX", "PepperX": { "Endpoint": "pepperx:6379" } }` to its `sb.json` and
restart Switchboard.

---

## Security

- **Only cache what is the same for everyone**, or what says otherwise with `Vary`, `private`, or
  `no-store`. The cache trusts the origin's headers. `CacheAuthenticated` is for APIs that mark shared
  responses `public`; with it, a response the origin wrongly marks `public` can be served to other users.
- **Protect the store.** Anyone who can write to it can serve content to your users through Switchboard, and
  anyone who can read it sees cached responses. PepperX has no authentication: keep its ports on a private
  network (the compose files publish them on `127.0.0.1` only). For Redis, use a password or an ACL user,
  TLS across untrusted networks, and a `KeyPrefix` per deployment.
- **Credentials.** The Redis password is masked by the management API and never logged; the logs name only
  the server's host and port.

---

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Every response is `X-Cache: MISS` | The response is not storable: check `switchboard_cache_not_stored_total` by reason (often `not_fresh`: no `max-age` and `DefaultTtlSeconds` is `0`, or `set_cookie`) |
| `BYPASS` on every request | An `Authorization` header or an `Authenticated` route without `CacheAuthenticated`, the client sends `Cache-Control: no-store`, or a decision hook or script handles the response, or rewrites the request without a `CacheVaryKey` (`cacheVaryKey` in a script) |
| `store_failed` rising, `MISS` after a while | The store is full and refuses writes: set an eviction policy (PepperX Memory mode, Redis `maxmemory-policy`) |
| `store_failed` and a warning every minute | The store is unreachable or slower than `TimeoutMs`: check the address from inside the Switchboard container |
| Hits on one instance only | `Memory` store, or instances pointing at different containers, key prefixes, or databases |
| Purge returns `503` | The store could not be reached; nothing (or only part) was deleted |
| Empty cache after restarting the store | Expected for PepperX Memory mode and for Redis without persistence |
| The store setting does not change | It is read at startup: restart Switchboard |

---

## Testing

Caching is covered by the suites in `src/Test.Shared/Suites/V6CacheSuites*.cs`:

- **Rules and stores (unit):** freshness, what may be stored, vary hashing, the memory store's LRU and expiry,
  miss coalescing, the PepperX protocol against a fake, and the Redis store's settings, factory, and glob
  escaping.
- **Gateway (integration):** hits, misses, revalidation, request directives, invalidation, purges,
  authentication, compression, metrics, and unreachable PepperX and Redis stores.
- **Stale serving (`V6Unit_CacheStale`, `V6Int_CacheStale`):** the windows (directive over policy, forbidden by
  `must-revalidate` and `no-cache`, ends on time); stale-while-revalidate answering at once, one refresh for
  concurrent requests, conditional refreshes, and a refresh that outlives its client; stale-if-error for `503`
  and an unreachable origin, but not `404`.
- **Live stores (`V6Int_CacheStores`, Docker):** for each of Memory, Redis 8.12.1, PepperX v0.2.0 Memory
  mode and Durable mode over REST, and the `Redis` store against PepperX's RESP port in both modes: the store
  contract (binary values, overwrite, expiry, prefix purges with glob characters, other scopes untouched),
  the gateway end to end, and two Switchboard instances sharing one store. Plus: a PepperX Memory-mode
  restart loses entries and caching resumes; a Durable-mode restart keeps them; a full Memory-mode node under
  `noeviction` refuses writes without failing requests, and evicts under `allkeys-lru`; Redis that stops
  answering costs at most `TimeoutMs` and caching resumes.

The live suite starts its servers in Docker and removes them when the run ends; it is skipped when Docker is
missing or `SWITCHBOARD_SKIP_DOCKER_TESTS=1`.

The shared state store is covered by `src/Test.Shared/Suites/V7SharedStateSuites*.cs`: unit suites for the
memory store, the sliding window, and learned affinity; `V7Int_SharedState` for the gateway (learned affinity,
failover, expiry, `DELETE`, and both `OnStoreFailure` behaviors against an unreachable store); and
`V7Int_SharedStateStores` (Docker, same fixture) for the store contract, two gateways enforcing one limit, and
learned affinity across two gateways (with expiry and failover), against Redis and PepperX Memory and Durable
mode over RESP, plus a Redis that stops answering and a Memory-mode PepperX that restarts.
`V7Int_SharedStatePepperX` runs the same per-store cases against a PepperX node you already run: set
`SWITCHBOARD_TEST_PEPPERX` to the `host:port` of its RESP port (it is skipped when the variable is not set):

```bash
docker run -d --rm --name sb-pepperx -p 127.0.0.1:16379:6379 -e PEPPERX_MODE=Memory jchristn77/pepperx-server:v0.2.0
SWITCHBOARD_TEST_PEPPERX=127.0.0.1:16379 dotnet run --project src/Test.Automated -- --suite V7Int_SharedStatePepperX
docker rm -f sb-pepperx
```
