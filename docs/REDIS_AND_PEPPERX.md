# Using Redis or PepperX with Switchboard

Switchboard can keep two kinds of data in an external store, so that several Switchboard instances share it and it
outlives a Switchboard restart:

| Setting | Holds | Used by |
|---|---|---|
| `ResponseCache` | Cached responses | Endpoints with [Cache](../POLICIES.md#cache) enabled |
| `SharedState` | Shared rate limit counters and learned affinity entries | Endpoints with `RateLimit.Scope` `Shared` or `Affinity.LearnFromResponseHeader` |

Both default to `Memory`: kept inside each Switchboard process, per instance, and empty after a restart. That is
correct for a single instance. With several instances, point both at [Redis](https://redis.io) or at
[PepperX](https://github.com/jchristn/pepperx). The two settings are independent: each can use a different store,
or both can use the same server with different key prefixes.

This guide shows how to run each store and what to put in `sb.json`. Every field, default, and range is in
[CACHING.md](../CACHING.md) (response cache) and [POLICIES.md](../POLICIES.md#sharedstate-store) (shared state).
Both settings are read at startup, so a change needs a restart.

## Contents

- [Which store to use](#which-store-to-use)
- [Redis](#redis)
- [PepperX](#pepperx)
- [PepperX over the Redis protocol](#pepperx-over-the-redis-protocol)
- [Docker Compose files](#docker-compose-files)
- [When the store is down](#when-the-store-is-down)
- [Security](#security)
- [Checking that it works](#checking-that-it-works)

## Which store to use

| You need | Response cache | Shared state |
|---|---|---|
| One Switchboard instance | `Memory` | `Memory` |
| Several instances, and you already run Redis or a managed Redis service | `Redis` | `Redis` |
| A password or TLS between Switchboard and the store | `Redis` | `Redis` |
| Several instances on a private network, and you run (or want) PepperX | `PepperX` (Memory or Durable mode) | `PepperX` (Memory mode) |
| Cached responses that survive a restart of everything, or more than memory holds | `PepperX` in Durable mode | |

PepperX runs in one of two modes, chosen on the PepperX node, not in Switchboard:

- **Memory mode**: everything in process memory, no database. Fast; everything is lost when the node restarts.
- **Durable mode**: metadata in PostgreSQL and payloads on disk. Survives restarts and can span several nodes.

For shared state, prefer Memory mode: the values are short-lived, and in Durable mode every shared rate limit check
waits for a PostgreSQL transaction.

Redis 8.12.1 and PepperX v0.2.0 are the versions tested. PepperX is alpha software.

## Redis

### Run Redis

Give Redis a memory limit and an eviction policy. Without them it grows until the machine runs out of memory, or,
with a limit but the default `noeviction`, it refuses writes when full.

```bash
docker run -d --name redis -p 127.0.0.1:6379:6379 redis:8.12.1 \
  redis-server --maxmemory 512mb --maxmemory-policy allkeys-lru --requirepass "<password>"
```

Use a `volatile-*` policy instead of `allkeys-lru` when the same Redis holds data that must never be evicted: every
key Switchboard writes has an expiry. Persistence (RDB or AOF) is optional; without it the store is empty after
Redis restarts, which costs only origin requests and resets rate limit counters.

### Configure Switchboard

```json
"ResponseCache": {
  "Store": "Redis",
  "Redis": {
    "Endpoint": "redis-host:6379",
    "Password": "<password>",
    "Database": 0,
    "KeyPrefix": "switchboard-cache:",
    "TimeoutMs": 2000
  }
},
"SharedState": {
  "Store": "Redis",
  "Redis": {
    "Endpoint": "redis-host:6379",
    "Password": "<password>",
    "Database": 0,
    "KeyPrefix": "switchboard-state:",
    "TimeoutMs": 500
  }
}
```

- `Endpoint` is `host:port`. StackExchange.Redis options may follow, separated by commas: `ssl=true` for TLS,
  `user=name` for an ACL user, `sslHost=name` for the certificate's name.
- `Password` is masked by `GET /settings`. Put it here, not in `Endpoint`, which is not masked.
- Keep the two `KeyPrefix` values different, so a cache purge never touches shared state.
- Every Switchboard instance must use the same `Endpoint`, `Database`, and `KeyPrefix` for each setting.

A managed Redis service usually needs TLS and a password:

```json
"Redis": { "Endpoint": "my-cache.example.com:6380,ssl=true", "Password": "<password>" }
```

## PepperX

[PepperX](https://github.com/jchristn/pepperx) is an object and key-value server with REST, S3, WebSocket, MCP, and
Redis protocol (RESP) interfaces. Switchboard uses its REST API for the response cache and its RESP port for shared
state.

### Run PepperX in Memory mode

```bash
docker run -d --name pepperx \
  -p 127.0.0.1:8100:8000 -p 127.0.0.1:6379:6379 \
  -e PEPPERX_MODE=Memory \
  -e PEPPERX_MEMORY_MAX_BYTES=536870912 \
  -e PEPPERX_MEMORY_EVICTION_POLICY=allkeys-lru \
  jchristn77/pepperx-server:v0.2.0
```

Port 8000 in the container is the REST API, and 6379 is RESP. Set an eviction policy: PepperX's default is
`noeviction`, so a full node refuses writes, and Switchboard then stops caching new responses until entries expire.
`PEPPERX_MEMORY_MAX_BYTES` `0` means 75% of available memory; the minimum is 16 MiB. Give the container about twice
the data limit in memory for the runtime.

### Run PepperX in Durable mode

Durable mode is PepperX's default and needs PostgreSQL and a volume for payloads. `Docker/compose.pepperx-disk.yaml`
runs one; see PepperX's own documentation for running it elsewhere.

### Configure Switchboard

```json
"ResponseCache": {
  "Store": "PepperX",
  "PepperX": { "Url": "http://pepperx-host:8100", "Container": "switchboard-cache", "TimeoutMs": 2000 }
},
"SharedState": {
  "Store": "PepperX",
  "PepperX": { "Endpoint": "pepperx-host:6379", "Database": 0, "KeyPrefix": "switchboard-state:", "TimeoutMs": 500 }
}
```

- `ResponseCache.PepperX.Url` is the REST API's base URL. `Container` is created on first use; give each Switchboard
  deployment that shares a PepperX node its own container, so a purge in one does not clear the other.
- `SharedState.PepperX.Endpoint` is the RESP port, `host:port`.
- PepperX's RESP port has no authentication and no TLS. A `Password` set for PepperX is not checked, and Switchboard
  logs a warning at startup when one is set. Keep the port on a private network (see [Security](#security)).

## PepperX over the Redis protocol

The response cache can also reach PepperX through its RESP port with Switchboard's `Redis` store, in either PepperX
mode. Use this to switch between PepperX and Redis by changing only the endpoint:

```json
"ResponseCache": { "Store": "Redis", "Redis": { "Endpoint": "pepperx-host:6379", "KeyPrefix": "switchboard-cache:" } }
```

Shared state already uses RESP when `Store` is `PepperX`, so `"Store": "PepperX"` and `"Store": "Redis"` pointed at
PepperX's RESP port behave the same there; use `PepperX` so the startup password warning applies.

## Docker Compose files

The `Docker/` folder has one compose file per store. Each runs Switchboard, the dashboard, the observability stack,
and the store, with Switchboard already pointed at it. Settings are in `Docker/cache/<name>/sb.json`.

| File | Store | `ResponseCache` | `SharedState` |
|---|---|---|---|
| `compose.redis.yaml` | Redis 8.12.1 (512 MB, `allkeys-lru`, no persistence) | `Redis`, `redis:6379` | `Redis`, `redis:6379` |
| `compose.pepperx-ram-resp.yaml` | PepperX, Memory mode | `Redis`, `pepperx:6379` | `PepperX`, `pepperx:6379` |
| `compose.pepperx-ram.yaml` | PepperX, Memory mode | `PepperX`, `http://pepperx:8000` | `Memory` |
| `compose.pepperx-disk.yaml` | PepperX, Durable mode | `PepperX`, `http://pepperx:8000` | `Memory` |
| `compose.pepperx-disk-resp.yaml` | PepperX, Durable mode | `Redis`, `pepperx:6379` | `Memory` |

```bash
cd Docker
docker compose -f compose.redis.yaml up -d
```

The store's ports are published on `127.0.0.1` only. To use shared state with a file whose `SharedState` is
`Memory`, add a `SharedState` section like the ones above to its `sb.json` and restart Switchboard.

## When the store is down

A store problem never fails a request:

| | Response cache | Shared state |
|---|---|---|
| Lookup or read fails | A miss: the request goes to the origin | Rate limits follow `RateLimit.OnStoreFailure` (`LocalFallback` counts per instance, `FailOpen` allows); learned affinity falls back to normal origin selection |
| Write fails | Skipped; the response is still sent | Skipped |
| Purge | Returns `503` and says it did not complete | |

Switchboard logs a warning at most once a minute per store, naming the server but never credentials, and reconnects
on its own. `switchboard_shared_state_up` is 0 while the shared state store is disconnected. A store that loses its
contents on restart (PepperX in Memory mode, Redis without persistence) is safe: the cache refills from the origins,
rate limit counters start from zero, and learned sessions are learned again.

Keep `TimeoutMs` low: a slow store is worse than none. The defaults are 2,000 ms for the cache and 500 ms for shared
state, which a shared rate limit waits for on every request.

## Security

- Publish the store's ports only on a private network: a compose network, a private subnet, or `127.0.0.1`.
- Redis: set a password (`--requirepass`, or an ACL user), and use TLS (`ssl=true`) across any network you do not
  fully trust.
- PepperX: its REST and RESP ports have no authentication or TLS in v0.2.0. Use Redis when you need either.
- Keys never contain client values: shared state keys use a SHA-256 digest of the client value.

## Checking that it works

- **Response cache**: request a cacheable URL twice; the second response has `X-Cache: HIT`. `GET /_sb/v1.0/cache`
  on the management port shows the store and its counters. See [CACHING.md](../CACHING.md#troubleshooting).
- **Shared state**: set a shared rate limit with a small `PermitLimit` on an endpoint, send requests through two
  instances, and the limit holds across both (`429` on either once it is used up).
- **Grafana**: the compose files include the **Switchboard / Response Cache** dashboard, and the shared state
  metrics `switchboard_shared_state_up` and `switchboard_shared_state_operations_total` are in Prometheus.
