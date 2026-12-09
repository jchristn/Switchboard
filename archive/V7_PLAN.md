# Switchboard v7 Plan

Status: **v7.0.0 released 2026-12-08** (started 2026-12-07; tag `v7.0.0` on `main` at b463074). Plan closed and archived 2026-12-08 at the
maintainer's instruction. B1 (repeat runs and TCP measurements) and P1.5 (PepperX accepting PROXY v2) were left
open and are not tracked further here.

v7 turns Switchboard into an application delivery controller that can front a multiprotocol service such as
PepperX (`~/Code/PepperX`, see its `HA_PLAN.md`). PepperX exposes four HTTP surfaces and two raw TCP surfaces on
six ports per node, and expects a load balancer to keep that port layout. v7 adds what that needs:

- several HTTP listeners, with endpoints bound to the listeners they serve;
- a management API on a port of its own, which makes this a breaking release;
- a Layer 4 TCP proxy;
- origin draining through the API, with health and drain state shared between related origins;
- affinity learned from a response header (`MCP-Session-Id`);
- rate limits shared across Switchboard instances;
- origins expanded from DNS.

Large request and response bodies (PepperX `E7`) shipped in v6.0.1 and are not repeated here.

## How to use this plan

Each work item has an ID (for example `L3`), a status, the PepperX enhancement it serves (`E1` to `E13` in
PepperX's `HA_PLAN.md`), its dependencies, a task list, and acceptance criteria. To record progress:

1. Change the item's status in the [status board](#status-board) and in the item's heading line.
2. Tick tasks as they land: `- [x] L3.2 ... (jdoe, 2027-01-12, #123)`.
3. Add notes under the item's **Log** line: decisions made during the work, deviations from the plan, and
   follow-ups. Do not delete planned text that turned out wrong; strike it out (`~~text~~`) and say why.
4. An item is **Done** only when every task is ticked, every acceptance criterion holds, and its documentation
   and tests are merged.

Status values: `Not started`, `In progress`, `Blocked (reason)`, `Done`, `Deferred`, `Dropped (reason)`.

Version numbers are not changed as part of any item. The version moves to 7.0.0 only in [R5](#r5-version-and-artifacts),
and only when the maintainer asks for it (`~/Code/Agents/requirements/VERSIONING.md`).

## Status board

| ID | Item | PepperX | Depends on | Status |
|---|---|---|---|---|
| C1 | CI and repository baseline | | | Done (2026-12-07, 61dc550; C1.5 20d1e31) |
| M1 | Management API on its own listener | | | Done (2026-12-07, bf4ae74) |
| L1 | Listener settings model and validation | E1 | M1 | Done (2026-12-07, bf4ae74) |
| L2 | One web server per HTTP listener | E1 | L1 | Done (2026-12-07, bf4ae74) |
| L3 | Endpoints bound to listeners | E1 | L2 | Done (2026-12-07, bf4ae74; L3.6 174f090; L3.7 2aea2c9) |
| L4 | Listeners in the API, dashboard, and telemetry | E1 | L3 | Done (2026-12-07, 1dc84f4; L4.4b 4444911; L4.4c 1b32dab) |
| O1 | Origin `Type` | E2 | | Done (2026-12-07, 45163c0) |
| O2 | Shared health and drain state (`HealthFrom`) | E2, E6 | O1 | Done (2026-12-07, 45163c0) |
| O3 | Origin draining through the API | E6 | O2 | Done (2026-12-07, 89e8296) |
| T1 | TCP listeners | E2 | L1 | Done (2026-12-07, v7-tcp) |
| T2 | TCP endpoints (entity, storage, API) | E2 | T1, O1 | Done (2026-12-07, v7-tcp) |
| T3 | TCP relay | E2 | T2, O2 | Done (2026-12-07, v7-tcp) |
| T4 | TCP draining, limits, and filtering | E2, E6 | T3, O3 | Done (2026-12-07, v7-tcp) |
| T5 | TCP telemetry | E2 | T3 | Done (2026-12-07, v7-tcp) |
| T6 | TCP in the dashboard | E2 | T2 | Done (2026-12-07, v7-tcp); column selector via U1 |
| S1 | Shared state store | E3, E9 | | Done (2026-12-07, 744ab34; S1.5 documented) |
| S2 | Distributed rate limits | E9 | S1 | Done (2026-12-07, 744ab34) |
| A1 | Affinity learned from a response header | E3 | S1 | Done (2026-12-07, 744ab34) |
| D1 | Origins expanded from DNS | E4 | O2 | Done (2026-12-07, 5d0ec4e) |
| R1 | `V6_TO_V7_MIGRATION.md` | | M1, L3 | Done (2026-12-08; R1.5 cf8d97f) |
| R2 | Documentation | | all | Done (2026-12-08; 294def5) |
| R3 | PepperX validation | E1, E2 | L4, T6 | Done (2026-12-08; 96a868b; D1 scale-out ec57895) |
| G1 | Readiness and graceful shutdown | E6, E13 | L2 | Done (2026-12-07) |
| H1 | Keep the client's `Host` header | E12 | | Done (2026-12-07; H1.6 74b62ff) |
| H2 | Request history volume controls | | L2 (for H2.2 only) | Done (2026-12-07, a136051) |
| O4 | Origin labels in telemetry | E10 | | Done (2026-12-07, 45163c0) |
| P1 | PROXY protocol v2 to origins | E5 | T3 | In progress: TCP part done (P1.1, P1.3, P1.4); P1.2 Deferred (D28); P1.5 blocked on PepperX accepting PROXY v2 |
| R6 | High availability guide for Switchboard itself | E13 | | Done |
| U1 | Dashboard data table compliance | | | Done (2026-12-07; U1.5 4444911) |
| K1 | Defaults from benchmark round 0 | E1, E6 | B1 | Done (2026-12-07; acceptance in B1 round 1) |
| C2 | Enumeration compliance audit | | | Done (2026-12-07; C2.10 2aea2c9) |
| AN | Analytics across every listener and protocol ([`archive/V7_ANALYTICS_PLAN.md`](V7_ANALYTICS_PLAN.md)) | E1, E2 | L4, T5 | Done (a5ac01d); plan archived 2026-12-08 |
| B1 | Networking benchmarks | E1, E2 | L2, T3 | In progress: rounds 1 and 2 recorded; failure evidence harness merged (3dcd8de); repeat runs and TCP measurements next |
| R4 | Simulated user testing | | R1, R2 | Done (2026-12-08; report 3d9dc9a, fixes merged) |
| R5 | Version and artifacts | | all | Done (2026-12-08; v7.0.0 released) |

Suggested order: C1 first, so every later push runs the full suite. Then M1 and L1 to L4, which carry the
breaking change and which every later item builds on. O1 to O3 next, then T1 to T6. S1, S2, A1, and D1 do
not depend on TCP and can run alongside it. H1, H2, O4, and R6 are small and can be picked up at any time. P1
follows the TCP relay. B1 starts once there is a relay to measure.

## Decisions

Decisions already made. Change one only by recording the new decision, its date, and the reason here.

| # | Decision | Date |
|---|---|---|
| D1 | Proxied traffic is served by listeners in a new `Listeners` section, with `Http` and `Tcp` lists. The HTTP list is called `Http`, not `Rest`, because it carries S3, WebSockets, SSE, and gRPC as well. | 2026-12-07 |
| D2 | A listener describes a socket only: `Id`, address, port, TLS, protocol options, and connection limits. Routing and policy stay on endpoints. | 2026-12-07 |
| D3 | CORS is not a listener setting. It stays global and per endpoint, as in v6. | 2026-12-07 |
| D4 | Endpoints name their listeners (`"Listeners": ["s3"]`); listeners do not list endpoints. An empty or missing list means every HTTP listener. | 2026-12-07 |
| D5 | The management API, dashboard backend, management OpenAPI document, and Swagger UI move to a listener of their own, configured in the existing `Management` section (`Hostname`, `Port`, `Ssl`). The `/_sb/v1.0/`, `/openapi.json`, and `/swagger` paths are no longer reserved on gateway listeners. | 2026-12-07 |
| D6 | A `Webserver` section is still read in v7 as the management listener's bind settings, with a deprecation warning at startup. It no longer carries gateway traffic. | 2026-12-07 |
| D7 | If endpoints are configured and `Listeners.Http` is empty, Switchboard refuses to start, with an error that points to `V6_TO_V7_MIGRATION.md`. It never starts up and proxies nothing without saying so. | 2026-12-07 |
| D8 | The liveness path (`/_sb/health`) answers on every HTTP listener and on the management listener. | 2026-12-07 |
| D9 | The management listener cannot share a port with a gateway listener. | 2026-12-07 |
| D10 | Raw TCP is routed by a new entity, the TCP endpoint (one per TCP listener), stored in the database and managed through the API and the dashboard like HTTP endpoints. | 2026-12-07 |
| D11 | Origins gain a `Type` (`Http` default, `Tcp`), used for validation and for the default health check. Routing comes from the endpoint that references the origin. | 2026-12-07 |
| D12 | Origins gain `HealthFrom`: an origin that names another origin takes its health and drain state. A PepperX node is six origins; five of them follow the node's REST origin. | 2026-12-07 |
| D13 | Listeners are read from the settings file at startup. Adding or changing a listener needs a restart in v7.0. Endpoints, TCP endpoints, and origins reload from the database as today. | 2026-12-07 |
| D14 | The release is v7.0.0 under Semantic Versioning, with its upgrade guide in `V6_TO_V7_MIGRATION.md`. | 2026-12-07 |
| D15 | Endpoints from the settings file are synced to the database (answer to Q9), so every instance sharing a database sees every endpoint. An endpoint that names a listener this instance does not have is inactive on this instance, not an error. `/config/validate` reports it as a warning, so instances with different listener sets can share one database. | 2026-12-07 |
| D17 | Q1: the gateway OpenAPI document and Swagger UI are served on the management listener only in v7.0. | 2026-12-07 |
| D18 | Q2: when ACME is enabled, HTTP-01 challenges (`/.well-known/acme-challenge/`) are answered on every HTTP listener without TLS, before routing. | 2026-12-07 |
| D19 | Q5: an endpoint with an empty or missing `Listeners` list serves on every HTTP listener (as D4 says), so single-listener setups need no change to endpoints. | 2026-12-07 |
| D20 | Q8: when the shared store is unreachable, shared rate limits fall back to per-instance limits by default (`RateLimit.OnStoreFailure`: `LocalFallback`, or `FailOpen`), with a metric and a warning. | 2026-12-07 |
| D21 | Q7: PepperX MCP Streamable HTTP sessions live only in the issuing node's memory (Voltaic 2.4.1 `McpHttpServer._Sessions`, no shared store in Memory or Durable mode). A request with the session ID on another node gets 404 `SessionNotFound` for POST, GET (SSE), and DELETE alike. Affinity by `MCP-Session-Id` is needed for correctness, not only for streaming, so A1 is high priority. Sessions end after 300 s idle or on node restart. Stateless `2026-07-28` requests and MCP over TCP need no affinity. | 2026-12-07 |
| D22 | Q6: learned affinity is kept in the shared state store (S1). Without one, it is kept in memory per instance, which is correct for a single Switchboard instance; `/config/validate` warns when learned affinity is used with the `Memory` store. | 2026-12-07 |
| D23 | Q4: a draining origin keeps receiving requests already pinned to it by affinity (cookie, header, or learned `MCP-Session-Id`) until the drain timeout, so MCP sessions held in a node's memory (D21) survive a rolling restart. No new affinity entry ever points at a draining origin. When the drain timeout passes, the remaining pins move to another origin. | 2026-12-07 |
| D24 | Q11: `IO.EnableKeepAlive` defaults to true on HTTP listeners in v7 and stays configurable per listener (`Listeners.Http[].IO.EnableKeepAlive`). Setting it to false restores the v6 behavior (`Connection: close` after each response). Draining and shutdown close idle keep-alive connections. Listed as a behavior change in `V6_TO_V7_MIGRATION.md`. | 2026-12-07 |
| D25 | Q12: an origin under passive ejection returns early once its active health check passes the healthy threshold of consecutive checks. Only origins with an active health check return early. An origin ejected again soon after returning has its ejection window doubled each time, up to a cap. | 2026-12-07 |
| D26 | L3.6: settings-file endpoints stay the source of truth. The management API refuses to change or delete them with 409 and the message "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API." (it never names the file). The dashboard shows them read-only with a badge. | 2026-12-07 |
| D27 | The D23 drain hold for HTTP is the endpoint policy `Affinity.DrainTimeoutMs` (default 30000, 0 to 3600000), next to the other affinity settings and mirroring the TCP endpoint's `DrainTimeoutMs`. | 2026-12-07 |
| D28 | Q10: PROXY protocol v2 is for TCP origins only in v7.0; P1.2 is Deferred. HTTP origins get the client address from `X-Forwarded-For` / `Forwarded`. Revisit as an opt-in origin setting with a connection pool per client address if a PROXY-only HTTP origin has to be fronted. | 2026-12-07 |
| D29 | H1.6: when the `Host` names another server, an `Http3` origin is sent the request as HTTP/2 even with `ProtocolFallback: false`, because the endpoint explicitly asked for that `Host`; counted in `switchboard_origin_http3_downgrades_total` and warned at most hourly per origin. | 2026-12-07 |
| D30 | C2.7: more than 100 `Acme.HostNames` in the settings file is a startup warning, and the first 100 in name order are used; `PUT /settings` refuses it with 400. | 2026-12-07 |
| D31 | v7.0 includes built-in analytics across every listener, protocol, endpoint, and origin, modeled on PepperX's Analytics page, planned in `archive/V7_ANALYTICS_PLAN.md` (item AN). | 2026-12-07 |
| D32 | TCP gets a per-connection session history table with a live table of open connections (`archive/V7_ANALYTICS_PLAN.md` F11, AD11). This supersedes Q3; the H2.4 TCP history policy now governs session rows as well as log lines. The Grafana dashboards are reorganized by protocol (F13). | 2026-12-07 |
| D16 | PepperX additions accepted into v7: keep the client's `Host` (H1), request history volume controls (H2), PROXY protocol v2 (P1), origin labels in telemetry (O4), and a high availability guide for Switchboard itself (R6). | 2026-12-07 |

## Open questions

Each question records who answered it, when, and the answer, then moves to [Decisions](#decisions).

| # | Question | Blocks | Answer |
|---|---|---|---|
| Q1 | Is the gateway OpenAPI document (`OpenApi` section) served on the management listener only, or on chosen gateway listeners too? | L3 || Decided 2026-12-07, see D17. |
| Q2 | Does the HTTP-01 challenge responder for ACME run on every HTTP listener, or only on a listener bound to port 80? | L2 || Decided 2026-12-07, see D18. |
| Q3 | Are TCP connections recorded anywhere besides metrics and logs (a connection history table, like request history)? | T5 || ~~Decided 2026-12-07: metrics and logs only in v7.0 (T5 log).~~ Superseded 2026-12-07 by D32: a TCP session history table. |
| Q4 | Does a draining HTTP origin still receive requests pinned to it by affinity until the drain timeout? | O3 | Decided 2026-12-07, see D23. |
| Q5 | Does the default for an endpoint's `Listeners` stay "every HTTP listener", or does an endpoint with no listeners serve nothing? | L3 || Decided 2026-12-07, see D19. |
| Q6 | Which store holds learned affinity when no shared store is configured: memory (per instance) or the database? | A1 || Decided 2026-12-07, see D22. |
| Q7 | Are PepperX's MCP Streamable HTTP sessions held in node memory? (PepperX `HA_PLAN.md` §6.) The answer sets the priority of A1. | A1 || Decided 2026-12-07, see D21. |
| Q8 | When the shared store is unreachable, do distributed rate limits fail open, or fall back to per-instance limits? | S2 || Decided 2026-12-07, see D20. |
| Q9 | Should settings-file endpoints be written to the database? (PepperX `HA_PLAN.md` §6.) Matters once several Switchboard instances with different listeners share a database. | L3 | They are already synced (maintainer, 2026-12-07). See D15. |
| Q10 | PROXY protocol on HTTP origins: a pooled origin connection carries requests from many clients, but a PROXY header names one client per connection. Use one connection pool per client address, disable pooling for such origins, or support TCP origins only? | P1 | Decided 2026-12-07, see D28. |
| Q11 | Should `IO.EnableKeepAlive` default to true in v7 (a behavior change for clients, 3x throughput and no port exhaustion under load)? | Lead | Decided 2026-12-07, see D24. |
| Q12 | Should passing health checks end a passive ejection early, so a restarted origin returns in seconds rather than after the 30 s window? | Lead | Decided 2026-12-07, see D25. |

## Target configuration

`sb.json` for PepperX with two nodes:

```json
{
  "Management": {
    "Enable": true,
    "Hostname": "*",
    "Port": 9000,
    "Ssl": { "Enable": false },
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "sbadmin",
    "RequireAuthentication": true,
    "SessionLifetimeMinutes": 480,
    "SecretEncryptionKey": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
  },
  "Listeners": {
    "Http": [
      { "Id": "rest", "Hostname": "*", "Port": 8000, "Ssl": { "Enable": false } },
      { "Id": "s3",   "Hostname": "*", "Port": 8001, "Ssl": { "Enable": false } },
      { "Id": "ws",   "Hostname": "*", "Port": 8002, "Ssl": { "Enable": false } },
      { "Id": "mcp",  "Hostname": "*", "Port": 8003, "Ssl": { "Enable": false } }
    ],
    "Tcp": [
      { "Id": "mcp-tcp", "IpAddress": "0.0.0.0", "Port": 8004, "MaxConnections": 10000, "KeepAlive": true },
      { "Id": "resp",    "IpAddress": "0.0.0.0", "Port": 6379, "MaxConnections": 10000, "KeepAlive": true }
    ]
  }
}
```

Origins (database or API). node2 repeats node1 with `pepperx-node2` and `pepperx2-*`:

```json
[
  { "Identifier": "pepperx1-rest",    "Type": "Http", "Hostname": "pepperx-node1", "Port": 8000,
    "HealthCheckMethod": "GET", "HealthCheckUrl": "/v1.0/api/health", "HealthCheckIntervalMs": 2000 },
  { "Identifier": "pepperx1-s3",      "Type": "Http", "Hostname": "pepperx-node1", "Port": 8001, "HealthFrom": "pepperx1-rest" },
  { "Identifier": "pepperx1-ws",      "Type": "Http", "Hostname": "pepperx-node1", "Port": 8002, "HealthFrom": "pepperx1-rest" },
  { "Identifier": "pepperx1-mcp",     "Type": "Http", "Hostname": "pepperx-node1", "Port": 8003, "HealthFrom": "pepperx1-rest" },
  { "Identifier": "pepperx1-mcp-tcp", "Type": "Tcp",  "Hostname": "pepperx-node1", "Port": 8004, "HealthFrom": "pepperx1-rest" },
  { "Identifier": "pepperx1-resp",    "Type": "Tcp",  "Hostname": "pepperx-node1", "Port": 6379, "HealthFrom": "pepperx1-rest" }
]
```

HTTP endpoints (v6 model plus `Listeners`):

```json
[
  { "Identifier": "pepperx-rest", "Listeners": [ "rest" ],
    "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/{*path}" ], "POST": [ "/{*path}" ], "PUT": [ "/{*path}" ], "DELETE": [ "/{*path}" ] } },
    "OriginServers": [ "pepperx1-rest", "pepperx2-rest" ], "LoadBalancing": "RoundRobin" },

  { "Identifier": "pepperx-s3", "Listeners": [ "s3" ],
    "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/{*path}" ], "HEAD": [ "/{*path}" ], "PUT": [ "/{*path}" ], "POST": [ "/{*path}" ], "DELETE": [ "/{*path}" ] } },
    "OriginServers": [ "pepperx1-s3", "pepperx2-s3" ], "LoadBalancing": "RoundRobin",
    "MaxRequestBodySize": 0, "Timeouts": { "IdleTimeoutMs": 60000 } },

  { "Identifier": "pepperx-ws", "Listeners": [ "ws" ],
    "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/{*path}" ] } },
    "OriginServers": [ "pepperx1-ws", "pepperx2-ws" ], "LoadBalancing": "RoundRobin" },

  { "Identifier": "pepperx-mcp", "Listeners": [ "mcp" ],
    "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/{*path}" ], "POST": [ "/{*path}" ], "DELETE": [ "/{*path}" ] } },
    "OriginServers": [ "pepperx1-mcp", "pepperx2-mcp" ], "LoadBalancing": "RoundRobin",
    "Affinity": { "KeySource": "Header", "KeyName": "MCP-Session-Id", "LearnFromResponseHeader": "MCP-Session-Id", "LearnedTtlSeconds": 3600 } }
]
```

TCP endpoints (new):

```json
[
  { "Identifier": "pepperx-resp", "Listener": "resp",
    "OriginServers": [ "pepperx1-resp", "pepperx2-resp" ], "LoadBalancing": "LeastConnections",
    "ConnectTimeoutMs": 5000, "IdleTimeoutMs": 0, "DrainTimeoutMs": 300000, "ProxyProtocol": "None" },

  { "Identifier": "pepperx-mcp-tcp", "Listener": "mcp-tcp",
    "OriginServers": [ "pepperx1-mcp-tcp", "pepperx2-mcp-tcp" ], "LoadBalancing": "LeastConnections",
    "ConnectTimeoutMs": 5000, "IdleTimeoutMs": 0, "DrainTimeoutMs": 300000, "ProxyProtocol": "None" }
]
```

Field names in these examples are proposals. The names that ship are the ones in the merged code and in
`REST_API.md`; record any rename in the item's log.

## Conventions for every item

These apply to every item below, in addition to its own tasks. They come from `src/CLAUDE.md`, the v6
conventions in `V6_PLAN.md` §4, and `~/Code/Agents/requirements`.

**Code** (`CODE_STYLE.md`)
- Usings go inside the namespace. Public members have XML documentation, with defaults, minimums, maximums,
  thrown exceptions, nullability, and thread safety.
- One class or enum per file. No `var`, no tuples, no `Console.WriteLine` in library code.
- Private fields are named `_PascalCase`. Async methods take a `CancellationToken` and use `ConfigureAwait(false)`.
- Settings use public properties with validating backing fields, not constants.
- Use specific exception types with messages that give context.
- No em-dashes in code, comments, documentation, or the Postman collection.
- The solution builds with 0 warnings and 0 errors.

**Persistence**
- A new persisted field changes three places in each database driver (SQLite and PostgreSQL), plus a guarded
  `ALTER TABLE` startup migration.
- It also needs the matching `*Config` model property, management API support, `SettingsImportService` support,
  OpenAPI schema (`SwitchboardOpenApiDocumentGenerator`), a dashboard field, and translations in all 14 locales.

**API** (`REPOSITORY_REQUIREMENTS.md` 13, `BACKEND_ARCHITECTURE.md` Retrieval and Enumeration)
- Every new collection route returns an `EnumerationResult<T>`. It is offered as `GET` with query parameters and
  as `POST .../enumerate` with a JSON body, and supports `maxResults`, `skip`, `continuationToken`, `ordering`,
  `createdAfterUtc`, `createdBeforeUtc`, and `search`. No route returns an unbounded list.
- Collection responses keep the `EnumerationResult` member order (`Success`, `MaxResults`, `Skip`,
  `ContinuationToken`, `EndOfResults`, `TotalRecords`, `RecordsRemaining`, `TotalMs`, `Objects`). They are
  registered in OpenAPI as `EnumerationResult<T>`, and paging happens in SQL, not in memory.
- A model that embeds a child list states the list's cap in its XML documentation and in `REST_API.md`.
- Every new route is admin-only unless stated otherwise, is mapped in the one place that maps routes to
  permissions, and returns errors in the existing error shape with explicit status codes
  (`AUTHENTICATION.md` Operation Scope Mapping). Drain, TCP endpoint, and settings routes never fall back to
  unauthenticated access.
- Fixed request and response contracts are typed classes, not `JsonElement`.
- Every new route is in `REST_API.md`, in the Postman collection (described at the folder and request level,
  with variables and paging requests), and in the management OpenAPI document.
- Settings that need a restart (`Listeners`, the management bind settings) are marked as such in the settings
  API and in the dashboard's settings page.

**Telemetry** (`TELEMETRY_REQUIREMENTS.md`)
- New metrics use the `switchboard_` prefix and the existing naming pattern (`_total` for counters, `_seconds`
  and `_bytes` units).
- Labels have bounded cardinality: identifiers of configured objects only, never client addresses or session
  keys. New metrics go into the Grafana dashboards under `Docker/telemetry/grafana/dashboards/switchboard/`.
- Every new code path has a meter and a span: TCP accept, origin connect, half-close, idle timeout, drain, DNS
  refresh, and every shared store call. Span names follow `<component> <operation>` (for example
  `redis ratelimit.incr`) and set their status explicitly. Connection IDs, client addresses, and session keys go
  on spans, never on metric labels.
- Each outbound integration (Redis, PepperX, DNS) gets a counter by operation and outcome, a latency histogram,
  and a span.
- Instrumentation is best-effort: a failed metric or span never affects traffic.
- Logs never contain tokens, passwords, keys, or session identifiers in clear text.

**Tests** (`BACKEND_TEST_ARCHITECTURE.md`)
- Unit and integration cases are Touchstone descriptors in `Test.Shared`, registered in `SwitchboardSuites`, so
  `Test.Automated`, `Test.Xunit`, and `Test.Nunit` all run them.
- Test servers and clients bind to `127.0.0.1`, never `localhost`. TCP and listener tests use real sockets.
- Every new collection route gets the enumeration tests: page size clamped at 1000, three pages through `skip`
  and through `continuationToken`, `GET` and `POST .../enumerate` returning the same page, every `Ordering`
  value, and an empty collection.
- A test that cannot run in some environment (HTTP/3 without QUIC, for example) skips with a `skipReason` that
  names the reason, rather than being excluded.
- The full suite passes before an item is marked Done, and `.github/workflows/tests.yaml` runs the new suites.

**Dashboard** (`DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`, `I18N.md`)
- New list views follow the data table rules:
  - server-side paging, with the pager above the table ("Showing 1-25 of N", first, previous, jump, next,
    last, page size, refresh);
  - a column selector with pinned columns;
  - a row menu with View, Edit, View JSON, Duplicate, and Delete, and a row click that opens Edit;
  - an `+ Add` button that opens a purpose-built form, not raw JSON;
  - destructive actions (delete, drain) confirmed in the app's own dialog, never the browser's `confirm`.
- Write the route inventory for new views before building them.
- Every string goes through i18n in all 14 locales, including `aria-label` and `title` text, enum display
  names (origin `Type`, drain state), and formatters, which take an explicit locale. The missing-key,
  orphan-key, and hard-coded-string checks pass.
- Visual QA with Playwright at 1280, 768, and 390 px wide, in light and dark themes.
- `npm test` and `npm run lint` pass.

**Documentation**
- Each item updates `README.md`, the topic documents it touches (`POLICIES.md`, `LOAD_BALANCING.md`,
  `CACHING.md`), `REST_API.md`, the Postman collection, `CHANGELOG.md`, `src/CLAUDE.md`, and the upgrade guide
  ([R1](#r1-v6_to_v7_migrationmd)) when behavior changes for existing users.
- Documents follow `WRITING_DOCUMENTS.md`. There are no em-dashes anywhere, including commit messages, and new
  prose gets a human-voice review (the `humanizer` skill, then a manual read) before merge. The existing
  documents contain em-dashes (README, LOAD_BALANCING, CHANGELOG, REST_API, DOCKERHUB_README, V6_PLAN).
  Remove them from any paragraph an item edits, and do not copy them into new text.

## Requirements compliance and standing divergences

`~/Code/Agents/requirements` says to meet the stricter requirement or name the conflict. Switchboard diverges
from these requirements on purpose, and v7 keeps each divergence. New v7 code must not widen any of them.

| Requirement | Switchboard | v7 position |
|---|---|---|
| Four database providers named `Sqlite`, `Mysql`, `Postgresql`, `SqlServer` (`BACKEND_ARCHITECTURE.md` Database Type Naming) | SQLite and PostgreSQL only, since v6.0.0 | Kept. New tables and columns are written for both supported drivers. |
| Versioned `SchemaMigration` records in a `schema_migrations` table (Migrations) | `schema_version`, plus guarded `ALTER TABLE` statements at startup | Kept for v7. Each v7 schema change is one guarded, idempotent step, listed in the item's log with the version it belongs to. Changing the migration framework is a separate decision. |
| No catch-all JSON columns (Structured Persistence Rule) | Endpoint policies live in `policies_json` | New v7 entities (`tcp_endpoints`, origin `type`, `health_from`, drain state, endpoint listeners) use typed columns. Policy objects on HTTP endpoints stay in `policies_json`. |
| Prefixed, K-sortable IDs from an `IdGenerator` (Identifier Strategy) | `Identifier` strings chosen by the operator, and a `GUID` derived from them | Kept, so TCP endpoints match HTTP endpoints and origins. |
| `/api/v1/...` paths (API Rules) | `/_sb/v1.0/...` | Kept. The prefix keeps management routes from colliding with proxied paths. With M1 it is used only on the management listener. |
| Tenant-scoped data (Multi-Tenancy) | Not multi-tenant | Kept. Nothing in v7 adds tenant assumptions. |
| `src/Test.Benchmark` and `benchmarks/` (`BENCHMARKING.md` Repository Layout) | `src/LoadGenerator` | B1 adds the benchmark harness in the required layout. `LoadGenerator` stays as a demo tool. |
| Unknown or invalid configuration refuses to start (`SIMULATED_USER_TESTING.md` Configuration) | v6 ignores unknown sections | M1.6 makes the main v6-to-v7 mistake an error (D7). A `Webserver` section only warns (D6), because v7 still reads it with a defined meaning. |

## Phase 0: Baseline

### C1. CI and repository baseline

Status: Done (2026-12-07, 61dc550) · Depends on: none

Gaps against `REPOSITORY_REQUIREMENTS.md` 15 and `BACKEND_TEST_ARCHITECTURE.md` (Continuous Integration) that
v7 work should not be built on top of.

- [x] C1.1 `.github/workflows/tests.yaml`:
  - run on `push` to every branch (no branch filter) and on `pull_request`;
  - run `Test.Automated` rather than the xUnit and NUnit hosts;
  - upload results with `if: always()`;
  - ~~add a PostgreSQL provider job~~ moved to C1.4: the shared suites are fixed to SQLite.
- [x] C1.2 Decide whether Switchboard supports native AOT, and record it under an `AOT support` heading in the
      README. If it does, add `Test.Aot` and run it on Linux, Windows, and macOS.
- [x] C1.3 Add the dashboard's i18n checks (missing keys, orphan keys, hard-coded strings, pseudo-locale) to CI.

- [x] C1.4 A PostgreSQL provider job. Needs a `--provider` switch in `Test.Automated`, `TempDatabase`, and
      `ProxyHarness`, and about 50 places in the suites that open SQLite files or run SQLite-only SQL.

- [x] C1.5 Make timestamp kinds agree between drivers. The SQLite driver reads most timestamps back as local
      time and the PostgreSQL driver as unspecified (history, ACME, and drain start are already UTC), so API
      responses can differ by provider. Read every timestamp as UTC in both drivers and add a provider-run
      case that compares them.

Acceptance criteria: a push to `feature/v7.0` runs the full backend and dashboard suites.

Log:
- 2026-12-07: C1.1 to C1.3 merged (bdd63dd). The workflow runs on every push and pull request, runs `Test.Automated`
  (the xUnit and NUnit hosts still build but no longer run), uploads results with `if: always()`, and runs the
  dashboard's lint, `i18n:check`, tests, and build on Node 22. AOT verdict: not supported. A trial publish gave
  181 trim and AOT warnings, nearly all from `System.Text.Json` without source generation, plus reflection in
  `GatewayService` and `PolicySchemaBuilder`; the native binary fails on its first JSON write. Recorded under
  `AOT support` in the README; no `Test.Aot`. i18n: `npm run i18n:check` (key parity, placeholders, unused keys),
  an ESLint rule for hard-coded JSX text, and `en-XA` and `ar-XB` pseudo-locales in dev and test builds. 41
  unused keys and two dead components were removed. Windows and macOS CI runs are a follow-up.
- 2026-12-07: C1.4 merged (61dc550). `Test.Automated --provider sqlite|postgresql` (other runners read
  `SWITCHBOARD_TEST_PROVIDER`); PostgreSQL needs `SWITCHBOARD_TEST_POSTGRES`, a connection string whose user can
  create databases. Every `TempDatabase` and `ProxyHarness` gets its own `sbtest_<guid>` database, dropped
  afterwards. A missing setting or unreachable server exits with code 3 rather than falling back to SQLite. 15
  suite files moved to the provider-aware `TestDatabaseLease`. New CI job `Provider matrix (postgresql)` on a
  `postgres:17` service container (about 22 minutes). PostgreSQL 17: 2894 passed, 0 failed, 11 skipped (8
  SQLite-only foreign key and orphan cases, 3 HTTP/3 on macOS). Three PostgreSQL driver bugs fixed: history
  `GUID` was regenerated on every read, history `TimestampUtc` was not marked UTC, and on a server not in UTC
  every timestamp was stored and filtered as local time (the session now sets `Timezone=UTC` unless the
  connection string picks one). Follow-up: C1.5.
- 2026-12-07: C1.5 done (20d1e31). Both drivers read every timestamp back as `DateTimeKind.Utc` (SQLite returned
  most as local time, PostgreSQL as unspecified), and both store local values converted to UTC and no-zone values
  as UTC, so API timestamps end in `Z` on either provider (noted in `V6_TO_V7_MIGRATION.md`). New
  `V6Unit_PersistenceFix` cases `TimestampsReadAsUtc` and `TimestampsMatchSqlite` cover all 16 stored timestamp
  fields. SQLite `--unit` 1748/1748; PostgreSQL 17 `--unit` 1740 passed, 8 skipped (SQLite only).

## Phase 1: Listeners and the management split

### M1. Management API on its own listener

Status: Done · Depends on: none

The management API, dashboard backend, management OpenAPI document, and Swagger UI move off the gateway port
(D5, D6, D8, D9). This is the breaking change in v7.

- [x] M1.1 Add `Hostname`, `Port`, and `Ssl` to `ManagementSettings`, with documented defaults (`*`, `9000`, TLS
      off) and validation (port 1 to 65535).
- [x] M1.2 Read a `Webserver` section, when present, as the management bind settings. Log one deprecation
      warning at startup that names the replacement. If both sections set a port, `Management` wins and the
      warning says so.
- [x] M1.3 Start a dedicated web server for the management listener in `SwitchboardDaemon`. Register only
      management routes, the management OpenAPI and Swagger routes, and liveness on it.
- [x] M1.4 Remove the management and infrastructure paths from gateway route handling: `IsInfrastructurePath`,
      the infrastructure branch in `PreRoutingAsync` (including `BufferRequestBodyAsync(ctx, !infrastructure)`),
      and the permissive CORS for infrastructure paths on gateway ports. Management CORS applies on the
      management listener only.
- [x] M1.5 Serve liveness (`Constants.LivenessPath`) on every listener (D8).
- [x] M1.6 Startup validation (D7, D9): refuse to start when endpoints exist and `Listeners.Http` is empty, or when
      the management port equals a listener port. The error names the setting and the upgrade guide.
- [x] M1.7 `Management.Enable = false` starts no management listener; the gateway listeners still run.
- [x] M1.11 Configuration reload from the database runs whether or not `Management.Enable` is true. Today the
      3-second poll only runs with management enabled, so a gateway-only instance never sees changes.
- [x] M1.8 Dashboard: the server URL defaults to the management port. Update the first-run and connection
      screens, `dashboard/README.md`, and the dashboard image's defaults.
- [x] M1.9 Docker: expose the management port in both Dockerfiles, every compose file, `run.sh`, and `run.bat`.
      Point the server container's healthcheck at liveness on `127.0.0.1` with `interval: 5s`, `retries: 2`
      (`REPOSITORY_REQUIREMENTS.md` 11). Update all `Docker/sb*.json` files and `Docker/factory`.
- [x] M1.10 Tests: the management API is not reachable on a gateway port; a gateway route on `/_sb/v1.0/x`,
      `/openapi.json`, and `/swagger` reaches the origin; liveness answers on both; the `Webserver` alias works
      and warns; each startup error in M1.6 fires.

Acceptance criteria:
- A v6 `sb.json` with only `Webserver` and no endpoints starts, serves the management API on `Webserver.Port`,
  and logs the deprecation warning.
- A v6 `sb.json` with endpoints and no `Listeners` refuses to start with an error that names
  `V6_TO_V7_MIGRATION.md`.
- No gateway listener answers a management route.

Log:
- 2026-12-07: merged (bf4ae74). `Management.Hostname`, `Port` (default 9000), `Ssl`. A `Webserver` section fills
  each of Hostname, Port, and Ssl into `Management` only where `Management` does not set it; differing ports log
  that `Management.Port` is used. The management listener answers unknown paths with 404, keeps permissive CORS,
  and answers ACME challenges when its TLS is off. The Docker health check file points at the management
  listener's liveness (or the first gateway listener when management is off), on 127.0.0.1. M1.11 test:
  `GatewayOnlyPollsDatabase`. The dashboard's Settings page replaces the Webserver section (which had the
  HTTP/2, HTTP/3, and h2c toggles) with a Management listener section; gateway listeners are listed read-only.
  Upgrade guide started: `docs/V6_TO_V7_MIGRATION.md` (R1).

### L1. Listener settings model and validation

Status: Done · Depends on: M1

- [x] L1.1 `ListenersSettings` with `Http` (`List<HttpListenerSettings>`) and `Tcp` (`List<TcpListenerSettings>`),
      one class per file, in `Switchboard.Core/Settings`.
- [x] L1.2 `HttpListenerSettings` with `Id`, `Hostname`, `Port`, and `Ssl`, plus the Watson protocol options v6
      already exposes through `Webserver` (HTTP/2, HTTP/3, mutual TLS, IO settings). Settings that
      Watson's own server settings already carry should be passed through, not copied field by field.
- [x] L1.3 `TcpListenerSettings` with `Id`, `IpAddress`, `Port`, `Backlog`, `MaxConnections`, `KeepAlive`
      (with time and interval), and `NoDelay`, with documented defaults and ranges.
- [x] L1.4 Validation at startup and in `/config/validate`:
  - an `Id` is required and unique across both lists (letters, digits, `-`, `_`);
  - no two listeners, and not the management listener, share an address and port;
  - the port is in range.
  Each failure has its own error code.
- [x] L1.5 Unit tests for every validation rule and for JSON round trips.

Acceptance criteria: an invalid listener configuration never reaches socket binding, and the error names the
listener `Id` and the field.

Log:
- 2026-12-07: merged (bf4ae74). `Listeners.Http[]` are Watson settings plus `Id`. `Listeners.Tcp[]`: `Id`,
  `IpAddress`, `Port`, `Backlog`, `MaxConnections`, `KeepAlive`, `KeepAliveTimeSeconds`, `KeepAliveIntervalSeconds`,
  `KeepAliveRetryCount`, `NoDelay` (validated; served by T1). Error codes `ListenerIdRequired`, `ListenerIdInvalid`,
  `ListenerIdDuplicate`, `ListenerPortInvalid`, `ListenerAddressConflict`, `ManagementPortInvalid`,
  `ManagementPortConflict`, `HttpListenersRequired`. Suites `V7_ListenerValidation`, `V7_ListenerModel`.

### L2. One web server per HTTP listener

Status: Done · Depends on: L1

- [x] L2.1 `SwitchboardDaemon` starts and stops one Watson server per HTTP listener. Each server has the same
      gateway route handlers, and knows its listener `Id`.
- [x] L2.2 Expose the listener `Id` on the request context (`RequestFacts.ListenerId`), so routing, templates,
      match conditions, logging, and telemetry can use it.
- [x] L2.3 Per-listener TLS, including ACME-managed certificates. Resolve Q2, then serve HTTP-01 challenges as
      decided.
- [x] L2.4 If one listener fails to bind, stop the listeners that already started, and report which listener
      failed and why.
- [x] L2.5 Shutdown stops accepting on every listener first, then waits for in-flight requests up to the
      existing shutdown timeout.
- [x] L2.6 Integration tests: two listeners on two ports serve independently; one listener with TLS and one
      without; a bind failure is reported with the listener `Id`.

Acceptance criteria: four HTTP listeners run in one process, and stopping the daemon closes all of them.

Log:
- 2026-12-07: merged (bf4ae74). New setting `Listeners.ShutdownTimeoutMs` (default 10000, 0 to 300000) for the
  in-flight wait (L2.5). ACME no longer turns TLS on by itself: the certificate goes to every HTTP listener with
  `Ssl.Enable` true and no `PfxCertificateFile`, and to the management listener on the same terms
  (`Docker/sb.acme.json` updated; R1 must cover it). New template variable `{listener}`. Suite `V7Int_HttpListeners`.

### L3. Endpoints bound to listeners

Status: Done · Depends on: L2

- [x] L3.1 Add `Listeners` (`List<string>`) to `ApiEndpoint` and `ApiEndpointConfig`. Store it in both database
      drivers with a guarded migration; existing rows get an empty list. Support it in `SettingsImportService`,
      the OpenAPI schema, and `PolicyValidator`. A listener ID this instance does not have is not an error (D15).
- [x] L3.2 Route matching considers only endpoints bound to the request's listener, before host and path
      matching. Precedence rules (README "Precedence") apply within a listener.
- [x] L3.3 Resolve Q5, and implement the default for an empty `Listeners` list.
- [x] L3.4 `/config/validate` warns about an endpoint none of whose listeners exist on this instance, and about a
      listener with no endpoints. Two instances with different listener sets on one database both start and
      each serves only its own listeners' endpoints (D15); add an integration test for it. Note that an instance
      keeps its own `sb.json` origins and endpoints over the database copy (found in R6); decide whether that
      still holds for v7 and record it.
- [x] L3.5 Integration tests: the same path on two listeners reaches different origins; an endpoint bound to
      `s3` does not answer on `rest`; an empty list follows the Q5 decision; host routing still works within a
      listener.
- [x] L3.6 Apply D26: the management API refuses to update or delete a settings-file endpoint with 409 and the
      message "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via
      the API."; the endpoint read model says where it came from; the dashboard shows such endpoints read-only
      with a badge. Tests for the API refusal and the message text.
- [x] L3.7 Extend D26 to the other settings-file entities that have the same stored-and-ignored problem: origins
      (refuse `PUT` and `DELETE` with their own error and message; drain and undrain keep working), routes,
      mappings, and URL rewrites attached to a settings-file endpoint, and settings-file TCP endpoints. Dashboard
      read-only handling for each.

Acceptance criteria: the PepperX endpoints in [Target configuration](#target-configuration) route by port with
no path rules.

Log:
- 2026-12-07: merged (bf4ae74). Column `api_endpoints.listeners`. Error `InvalidEndpointListeners` (more than 64,
  bad IDs, duplicates); warnings `EndpointListenersNotFound`, `EndpointListenerNotFound`,
  `ListenerWithoutEndpoints`. The endpoint form's listener picker reads `Listeners.Http` from `GET /settings` and
  falls back to typed IDs when that call fails, so L4.1 was not needed yet. Bug found and fixed: the reload
  service's change check ignored `Listeners`. Settings-file endpoints keep their file definition at runtime, so
  editing their `Listeners` through the API is stored but has no live effect (true of every field since v6;
  see the R6 finding). Test harness gained `ManagementUrl` and `UrlForPath`; tests that call management routes
  must use them. Suites `V7_EndpointListeners`, `V7Int_ManagementListener`, `V7Int_EndpointListeners`.
- Follow-up L3.6: decide whether settings-file endpoints should still override the database copy in v7 (an
  instance with a different `sb.json` cannot be changed from the dashboard). Ties to D15.
- 2026-12-07: L3.6 done (174f090). PUT and DELETE on a settings-file endpoint return 409 `SettingsFileEndpoint`
  with the D26 message. `ApiEndpointConfig.Source` (`Database` or `SettingsFile`, not stored) comes from the reload
  service's settings-file baseline, per instance (D15); no new column. Dashboard: Configuration file badge, View
  instead of Edit, no Delete, read-only detail; Duplicate kept so an editable copy can be made. Suites
  `V7Unit_SettingsFileEndpoints`, `V7Int_SettingsFileEndpoints`. Same problem found, not fixed: settings-file
  origins, routes, mappings, and rewrites of settings-file endpoints, and settings-file TCP endpoints (L3.7).
2026-12-07: L3.7 done (9c15d3e, merged 2aea2c9). D26 extended with a 409 code and message per resource: SettingsFileOrigin (PUT/DELETE; drain still works), SettingsFileTcpEndpoint, SettingsFileBlockedHeader (DELETE), and SettingsFileRoute, SettingsFileMapping, SettingsFileRewrite for children of settings-file endpoints (create, update, delete, move onto). 400 validation first. Unstored `Source` field on the six models. Dashboard: badge, View instead of Edit, no Delete. Suites V7Unit_SettingsFileResources, V7Int_SettingsFileResources; four existing cases moved to database resources.


### L4. Listeners in the API, dashboard, and telemetry

Status: Done · Depends on: L3

- [x] L4.1 Read-only API: `GET /_sb/v1.0/listeners` and `POST /_sb/v1.0/listeners/enumerate`
      (`EnumerationResult`), and `GET /_sb/v1.0/listeners/{id}`. Each entry shows type, address, port, TLS,
      whether it is bound, and its endpoint count.
- [x] L4.4b Editing listeners in the dashboard's Settings page (today read-only; edited in `sb.json`).
- [x] L4.4c Listener form follow-ups: `IO.EnableKeepAlive` (K1) in the form; renaming a listener does not rename
      it in the endpoints that name it (the field's tooltip says so; decide whether to rename them or refuse).
- [x] L4.2 Dashboard: a Listeners view (read only, labeled as coming from the settings file) and a listener picker
      on the endpoint form.
- [x] L4.3 Telemetry: add a `listener` label to `switchboard_requests_total`,
      `switchboard_request_duration_seconds`, and the request body and response body histograms. Add a
      `switchboard.listener.id` attribute to server spans. Add a `listener` panel filter in Grafana.
- [x] L4.4 Request history: add a `listener_id` column (both drivers, with a migration), a filter in the API,
      and a column in the dashboard.
- [x] L4.5 Tests for the API (paging with `skip` and `continuationToken`), the history filter, and the dashboard
      components.

Acceptance criteria: an operator can see from the dashboard which listener served a request and which endpoints
each listener serves.

Log:
- 2026-12-07: merged (1dc84f4). Routes `GET /_sb/v1.0/listeners`, `POST /listeners/enumerate`, `GET /listeners/{id}`.
  Listeners come from the settings file and have no created time: every ordering sorts by `Id` (descending
  orderings reverse it), the created filters are ignored, and the continuation token is the last `Id` on the page
  (an unknown `Id` gives 400). A TCP listener reports `Bound`, `EndpointCount`, and `InFlight` only when its host
  registers as an `IListenerHost` in `SwitchboardDaemon.Drainables` (T1). `listener` label (value `none` without a
  listener) on `switchboard_requests_total`, `switchboard_request_duration_seconds`, and the body histograms;
  `switchboard.listener.id` on server spans; Grafana listener filter. Column `request_history.listener_id` with an
  index; history filter `listener` / `ListenerId`. Dashboard: read-only Listeners page under Provision, Listener
  column and filter in history, and the endpoint form's picker reads `/listeners`. Suites `V7Unit_ListenerApi`,
  `V7Int_ListenerApi`.
- 2026-12-07: L4.4b (4444911, merged 0bbc44e). The Settings page's gateway listeners section is a form (HTTP: ID,
  address, port, TLS, certificate file and password, mutual TLS; TCP: ID, address, port, max connections; other
  options kept), restart required, remove behind an in-app confirm. The client mirrors `ListenerValidator`
  (`utils/listeners.js`). `PUT /settings` returns listener issues in the error `Context` (`code`, `message`,
  `listener`, `field`), rejects an empty `Listeners.Http` while endpoints exist (`HttpListenersRequired`), and adds
  `ListenerPasswordUnknown`. Security fix: `GET /settings` returned `Ssl.PfxCertificatePassword` in plain text for
  the management listener, `Webserver`, and every HTTP listener; it is now masked, and the mask sent back keeps the
  stored password, matched by listener ID. Tests in `V7Int_ListenerApi` (13).
- 2026-12-08: L4.4c done (v7-l44c 38879a8, 200f472; merged 1b32dab). Renaming a listener renames HTTP endpoint and TCP endpoint references in one database transaction committed after the settings file write (`PUT /settings` `ListenerRenames`; 409 for settings-file references and TCP endpoint conflicts; `GET /listeners/{id}/references` for the counts). The running listener answers to its new Id until restart (ListenerAliasMap), so renamed endpoints keep serving; history and analytics keep the running Id until restart; other instances sharing the database need the same settings-file rename. Keep-alive (`IO.EnableKeepAlive`) switch in the listener form; rename hint and confirm dialog with counts. Fixed: the dashboard sent listener `Id`/`IO` as `ID`/`Io` in `PUT /settings`, so a save with listeners was rejected and keep-alive dropped.


## Phase 2: Origins

### O1. Origin `Type`

Status: Done · Depends on: none

- [x] O1.1 Add `OriginTypeEnum` (`Http`, `Tcp`) and `OriginServer.Type` (default `Http`). Store it in both
      drivers with a migration, and add it to the API, OpenAPI, import, the dashboard, and translations.
- [x] O1.2 Validation: an HTTP endpoint may only use `Http` origins, and a TCP endpoint only `Tcp` origins.
      Each mismatch has its own error code.
- [x] O1.3 The default health check follows the type: HTTP request for `Http`, TCP connect for `Tcp`.
      `HealthCheckRules` apply to HTTP checks only.
- [x] O1.4 Tests for validation and both default checks.

Acceptance criteria: a `Tcp` origin with no `HealthFrom` is marked down when its port refuses connections.

Log:
- 2026-12-07: merged (45163c0). `OriginTypeEnum`, column `origin_servers.type` (default `Http`). Error codes
  `HttpEndpointRequiresHttpOrigin` and `TcpEndpointRequiresTcpOrigin` (for T2), from `Policies/OriginValidator.cs`
  (`CheckEndpointOrigin`). A TCP health check is a connect bounded by `HealthCheckRules.TimeoutMs`. Suites
  `V7Unit_Origins` and `V7Int_Origins` (shared with O2 and O4). PostgreSQL persistence of the new columns is not
  covered by tests (C1.4).

### O2. Shared health and drain state (`HealthFrom`)

Status: Done · Depends on: O1

- [x] O2.1 Add `OriginServer.HealthFrom` (an origin identifier or null), stored and exposed like O1.1.
- [x] O2.2 An origin with `HealthFrom` runs no health check of its own. Its health, ejection, and drain state are
      the source origin's, read live, not copied.
- [x] O2.3 Validation: the source exists, is not the origin itself, and has no `HealthFrom` of its own (one
      level only, so no cycles).
- [x] O2.4 The health API and dashboard show "health from: `<id>`" for such origins.
- [x] O2.5 Tests: the source going down marks its followers down; recovery restores them; passive ejection of a
      follower; the validation rules.

Acceptance criteria: stopping one PepperX node's REST port takes all six of that node's origins out of
rotation within one health check interval plus the unhealthy threshold.

- [x] O2.6 Dashboard: make "Health from" a picker of existing origins instead of free text.

Log:
- 2026-12-07: merged (45163c0). Column `origin_servers.health_from`. `OriginServer.StateOwner` (set by
  `OriginStateResolver` at startup and on each reload) is the extension point for O3: keep drain state on the
  owner and read it through `origin.StateOwner`, as `OriginSelector` does for health and ejection. Decisions:
  - a follower's passive failures count toward the source's `MaxFailures`, and an ejection removes the whole
    group; latency averaging (EWMA) stays per origin;
  - an origin that others follow cannot have a `HealthFrom` itself, and deleting it returns 409
    `OriginHasHealthFollowers`;
  - an unresolvable `HealthFrom` from a settings file keeps the origin's own health check and reports a warning.

### O3. Origin draining through the API

Status: Done · Depends on: O2

- [x] O3.1 A persisted `Draining` state on the origin, with `DrainStartedUtc`. Routes:
      `POST /_sb/v1.0/origins/{id}/drain` and `POST /_sb/v1.0/origins/{id}/undrain`. Instances sharing a
      database pick up the state on their next configuration reload.
- [x] O3.2 A draining origin gets no new HTTP requests and no new TCP connections. Requests in flight finish.
      Followers (O2) drain with their source. Affinity-pinned requests follow D23.
- [x] O3.3 `GET /_sb/v1.0/origins/{id}/drain` returns the drain state, the requests in flight, and the open TCP
      connections, so a script can wait until the origin is idle before restarting it.
- [x] O3.4 Dashboard: drain and undrain actions with a confirmation dialog, and a draining badge in the origin
      list.
- [x] O3.5 Telemetry: `switchboard_origin_draining` gauge, and a log entry at the start and end of a drain.
- [x] O3.6 Document a rolling-restart script (drain, wait, restart, undrain) in `LOAD_BALANCING.md`.
- [x] O3.7 Tests: no new requests reach a draining origin, requests in flight complete, the state is shared
      between two instances on one database, and undrain restores traffic.

Acceptance criteria: a PepperX node restarts under steady load with no failed HTTP requests, using only the API.

Log:
- 2026-12-07: verified and D23 implemented (b7f0ea4, aba9444; merged 89e8296). The 93bff64 merge blocked pinned
  requests too (test `Q4AffinityFallsBack`); D23 replaces that. New endpoint policy `Affinity.DrainTimeoutMs`
  (default 30000, 0 to 3600000, in `policies_json`, mirrors TCP `DrainTimeoutMs`): learned and cookie pins reach a
  draining origin until that long after the drain source's `DrainStartedUtc`, while healthy and not ejected; no
  cookie or learned entry is created for a draining origin; afterwards pins move. Sticky hashing and pinning rules
  still skip draining origins (no record of past sessions). `OriginDrainStatus.AffinityPinsUntilUtc`; `Idle`
  stays false until it passes, so the rolling-restart script waits for pinned sessions. Dashboard "Drain hold"
  field and drain dialog text. Tests `D23*` in `V7Unit_Drain` and `V7Int_Drain`, `TwoGatewaysShareDrain`, dashboard
  drain actions. Follow-ups: drain suites on PostgreSQL; a log-capture test for drain start and end lines; the 13
  non-English strings need review (R4).


## Phase 3: TCP proxy

### T1. TCP listeners

Status: Done · Depends on: L1

- [x] T1.1 A `TcpListenerHost` per `Listeners.Tcp` entry: it binds, accepts with the configured backlog, enforces
      `MaxConnections` (new connections over the limit are closed immediately and counted), and sets keepalive
      and `NoDelay` on accepted sockets.
- [x] T1.2 Start and stop with the daemon; a bind failure is handled as in L2.4.
- [x] T1.3 Unit and integration tests for binding, the connection limit, and shutdown.

Log:

### T2. TCP endpoints (entity, storage, API)

Status: Done · Depends on: T1, O1

- [x] T2.1 Model `TcpEndpoint` and `TcpEndpointConfig` with `Identifier`, `Name`, `Listener`, `OriginServers`,
      `LoadBalancing`, `ConnectTimeoutMs`, `IdleTimeoutMs` (0 is none), `MaxConnectionLifetimeMs` (0 is none),
      `DrainTimeoutMs`, `IpFilter`, `ProxyProtocol` (`None` in v7.0; values reserved for PepperX `E5`), and the
      standard created and modified timestamps.
- [x] T2.2 New `tcp_endpoints` table in both drivers, created by a startup migration. Configuration reload
      picks up changes as for HTTP endpoints.
- [x] T2.3 API:
  - `GET`/`POST` on `/_sb/v1.0/tcp-endpoints` (enumeration and create), `POST .../enumerate`;
  - `GET`/`PUT`/`DELETE` on `/_sb/v1.0/tcp-endpoints/{id}`;
  - validation errors in the existing error shape.
- [x] T2.4 Validation: the listener exists and is a TCP listener, at most one TCP endpoint per listener, and
      origins are of type `Tcp` (O1.2).
- [x] T2.5 `SettingsImportService`, the OpenAPI schema, `REST_API.md`, and a Postman folder with paging requests.
- [x] T2.6 Tests for create, read, update, delete, enumeration and paging, validation, and reload.

Log:
- 2026-12-07: merged (v7-tcp). `TcpEndpoints[]` in settings (synced to the database like HTTP endpoints; deleting a
  settings-file endpoint's database copy takes effect after a restart). Tables `tcp_endpoints`,
  `tcp_endpoint_origins`, `tcp_endpoint_cidrs` (typed, no JSON column). Routes `/tcp-endpoints` (list, enumerate,
  create), `/tcp-endpoints/{id}` (GUID or identifier; get, update, delete), `/tcp-endpoints/status` and
  `/status/enumerate` (`TcpEndpointStatus`). Deleting an origin a TCP endpoint uses returns 409
  `OriginInUseByTcpEndpoint`; changing it to `Http` returns 400 `TcpEndpointRequiresTcpOrigin`.
  `/config/validate` reports a missing listener as the warning `TcpEndpointListenerNotFound` (D15).

### T3. TCP relay

Status: Done · Depends on: T2, O2

- [x] T3.1 For each accepted connection, choose an origin once with the endpoint's load-balancing mode. Support
      `RoundRobin`, `Random`, and `LeastConnections`, counting open connections. Modes that do not apply to
      connections are rejected by validation.
- [x] T3.2 Connect with `ConnectTimeoutMs`. On failure, try the next eligible origin (connect-time failover),
      counting the failure toward passive ejection. If none can be reached, close the client connection.
- [x] T3.3 Relay both directions with pooled buffers. On end of stream from one side, shut down sending on the
      other side and keep relaying the other direction (half-close). Close both sockets when both directions
      are done or either side resets.
- [x] T3.4 Apply `IdleTimeoutMs` across both directions (no bytes either way) and `MaxConnectionLifetimeMs`.
      Both default to none, for pub/sub subscribers and blocking commands.
- [x] T3.5 Per-origin connection counts feed `MaxParallelRequests` (as a connection cap) and LeastConnections.
- [x] T3.6 Tests with a test origin that echoes, sends without reading, half-closes, resets, and stays idle for
      longer than the HTTP timeouts:
  - byte-exact relay of 1 GiB both ways;
  - half-close in each direction;
  - failover when the first origin refuses;
  - least-connections spread;
  - idle and lifetime limits;
  - 1,000 concurrent connections.

Acceptance criteria: a RESP client runs `SUBSCRIBE` and `BLPOP` through Switchboard for an hour without being
disconnected, and reconnects to the surviving node when its node stops.

Log:
- 2026-12-07: merged (v7-tcp). Half-close: a FIN from one side shuts down sending on the other socket and the
  other direction keeps relaying; a reset or error resets both (linger 0). `MaxParallelRequests` is a hard cap on
  open connections per origin (and per DNS instance), taken before connecting. A 200 ms sweep applies idle,
  lifetime, and drain limits. `OriginServer.TcpConnectionOpened/Closed` feed LeastConnections, the drain status,
  and `OriginServerHealthStatus.TcpConnections`. Suites `V7Unit_Tcp` (22), `V7Int_Tcp` (24).

### T4. TCP draining, limits, and filtering

Status: Done · Depends on: T3, O3

- [x] T4.1 A draining origin (O3) gets no new connections. Its open connections close after the endpoint's
      `DrainTimeoutMs`. Deleting a TCP endpoint or stopping the daemon drains in the same way.
- [x] T4.2 `IpFilter` (the existing `IpFilterPolicy`) is checked before an origin is chosen; a rejected
      connection is closed and counted.
- [x] T4.3 Tests for each behavior.

Log:
- 2026-12-07: merged (v7-tcp). Draining origins (read through `StateOwner`) get no new connections; open ones close
  `DrainTimeoutMs` after `DrainStartedUtc`. `TcpListenerHost` is an `IListenerHost` in `SwitchboardDaemon.Drainables`;
  shutdown drains each listener at the endpoint's `DrainTimeoutMs`, capped by `Shutdown.DrainTimeoutMs`.

### T5. TCP telemetry

Status: Done · Depends on: T3

- [x] T5.1 Metrics, labeled by `listener`, `endpoint`, and `origin` as applicable:
  - `switchboard_tcp_connections_total` (with `outcome`: `relayed`, `rejected_limit`, `rejected_filter`,
    `no_origin`, `drained`);
  - `switchboard_tcp_active_connections`;
  - `switchboard_tcp_connection_duration_seconds`;
  - `switchboard_tcp_bytes_total` (with `direction`);
  - `switchboard_tcp_connect_failures_total`.
- [x] T5.2 Logs for connection open and close (endpoint, origin, duration, bytes), with client addresses
      governed by the same setting as request history.
- [x] T5.3 Resolve Q3, and implement connection history if it is accepted.
- [x] T5.4 A TCP row in the Switchboard Grafana dashboard.
- [x] T5.5 Tests that the metrics are recorded (using the existing telemetry test pattern).

Log:
- 2026-12-07: merged (v7-tcp). Q3 decided: no connection history table in v7.0, metrics and logs only; the
  client address appears in logs and spans only when `RequestHistory.Enable` is true. Outcomes add `no_endpoint`;
  `switchboard_tcp_connection_duration_seconds` has `reason` (completed, reset, idle_timeout, lifetime, drained);
  `switchboard_tcp_connect_failures_total` has `reason` (refused, timeout, dns_error, error). Grafana "TCP proxy"
  row in `02-traffic-endpoints.json`.

### T6. TCP in the dashboard

Status: Done · Depends on: T2

- [x] T6.1 TCP endpoints list, detail, and form, following the HTTP endpoints view. Origin pickers show only
      `Tcp` origins.
- [x] T6.2 Active connection counts per TCP endpoint and per origin on the health view.
- [x] T6.3 Translations in all 14 locales. Component tests for the list, the form, and its validation.

Log:
- 2026-12-07: merged (v7-tcp). TCP Endpoints page (admin only), TCP connections column on Origins, active and
  draining counts per endpoint, Duplicate through the `entityActions` extra hook. No column selector (U1 adds it).
- Follow-up T6.4: a server-side `type` filter on `/origins`, so the Tcp-only origin picker pages correctly.
- Follow-up T3.7: remove the unused `TcpProxyService.BeginShutdown`.

## Phase 4: Shared state

### S1. Shared state store

Status: Done · Depends on: none

Learned affinity (A1) and distributed rate limits (S2) need state that every Switchboard instance sees. The
response cache already connects to PepperX and Redis (`IResponseCacheStore`). Reuse those connections rather
than adding another integration.

- [x] S1.1 A `SharedState` settings section (`Memory`, `PepperX`, `Redis`). It may point at the same store as
      `ResponseCache`. Document what the default `Memory` mode does and does not share.
- [x] S1.2 An `ISharedStateStore` with atomic operations: get, set with TTL, set-if-absent with TTL,
      increment with TTL, and delete. Implement it for memory, Redis, and PepperX (RESP mode).
- [x] S1.3 Timeouts, reconnection, and a health signal per store. Telemetry:
      `switchboard_shared_state_operations_total` (with `operation` and `outcome`) and
      `switchboard_shared_state_up`.
- [x] S1.4 Tests for each store, run against containers in the same way as `V6Int_CacheStores`.

Log:
- 2026-12-07: S1.5 decided: documented, no code change. Unsent commands already fail fast and nothing retries, so
  a late increment is the request's only one; idempotency markers would not help and PepperX has no scripting.
  Effect: a temporary over-count (stricter, never looser) for requests waiting when the store stalled, gone when
  the window expires. POLICIES.md ("Shared scope"), CACHING.md.
- 2026-12-07: merged (744ab34). `SharedState { Store (Memory, PepperX, Redis), MemoryMaxEntries (1,000,000),
  PepperX/Redis { Endpoint, Password, Database, KeyPrefix ("switchboard-state:"), TimeoutMs (500) } }`; passwords
  masked, restart required. PepperX is used over RESP only and has no scripting, so increment is a transaction
  (set-if-absent with TTL, then increment). Redis connection code moved to `Caching/RedisConnection.cs` and is
  shared with the cache store. After a store failure the store is skipped for 1 second. Metrics
  `switchboard_shared_state_operations_total`, `switchboard_shared_state_operation_duration_seconds`,
  `switchboard_shared_state_up` (connection state, one ping at startup); spans like `redis sharedstate.incr`.
  `V7Int_SharedStateStores` ran 13/13 against Redis 8.12.1 and PepperX v0.2.0 (Memory and Durable).
- Follow-up S1.5: a Redis command that times out can still run when the server recovers, briefly skewing a shared
  counter. Document it, or make increments idempotent.

### S2. Distributed rate limits

Status: Done · Depends on: S1

- [x] S2.1 `RateLimit.Scope`: `Instance` (default, as in v6) or `Shared`. `Shared` counts in the shared store
      with a fixed or sliding window. Record the algorithm in `POLICIES.md`, including how it differs from the
      per-instance token bucket.
- [x] S2.2 Resolve Q8, and implement the behavior when the store is unreachable, with a metric and a warning
      log.
- [x] S2.3 `RateLimit-*` and `Retry-After` headers stay correct in `Shared` scope.
- [x] S2.4 Tests: two gateway instances on one store enforce one limit; store failure behaves as decided in Q8.

Log:
- 2026-12-07: merged (744ab34). `Shared` scope is a sliding window aligned to the Unix epoch, not a token bucket;
  `Burst` is ignored, and a rejected request is counted back out so retries do not use up the limit.
  `RateLimit-Remaining` is the limit minus the current estimate, `RateLimit-Reset` the time to the window end;
  with `FailOpen` no `RateLimit-*` headers are sent. Metric `switchboard_rate_limit_store_failures_total`.

## Phase 5: Affinity and discovery

### A1. Affinity learned from a response header

Status: Done · Depends on: S1

- [x] A1.1 `Affinity.LearnFromResponseHeader` and `Affinity.LearnedTtlSeconds`. When an origin's response
      carries the header, record value → origin in the shared store (Q6), keyed by endpoint.
- [x] A1.2 A later request carrying that value (taken from `KeySource`) goes to the recorded origin while it
      is available. If it is not available, fall back to normal selection, and record the new origin only when
      that response issues a new value.
- [x] A1.6 When the recorded origin is unavailable, PepperX answers the session with 404 on any other node, and the
      client starts a new session (D21). Remove the entry when its origin goes down, so the new `initialize`
      is recorded against the new origin. Default `LearnedTtlSeconds` to 300, matching Voltaic's idle timeout.
- [x] A1.3 Each use refreshes the TTL. A `DELETE` that ends the session (MCP `DELETE` with the session header)
      removes the entry.
- [x] A1.4 Never log learned values. Telemetry: `switchboard_affinity_learned_total` and
      `switchboard_affinity_learned_hits_total` (with `outcome`: `hit`, `miss`, `origin_unavailable`).
- [x] A1.5 Tests: MCP `initialize`, then calls landing on the issuing origin, across two gateway instances with a
      shared store; failover when that origin stops; TTL expiry; delete.

Acceptance criteria: MCP Streamable HTTP sessions spread across both PepperX nodes and each session stays on
its node, with no `ClientIp` affinity.

Log:
- 2026-12-07: merged (744ab34). Learned affinity runs in `OriginSelector` right after pinning rules and before
  canary, priority, cookie, and hashing, and does not need `StickySessionEnabled`. The request's value comes from
  `KeySource`/`KeyName`, else the request header named by `LearnFromResponseHeader`; no client IP fallback.
  Store keys hold a SHA-256 digest of the value, never the value. `/config/validate` warning
  `SharedStateNotShared` (also logged at startup) when learned affinity or shared rate limits use the Memory
  store. Metrics `switchboard_affinity_learned_total`, `switchboard_affinity_learned_hits_total`. The 13
  non-English translations for S1, S2, and A1 were machine-written and need review (R4).

### D1. Origins expanded from DNS

Status: Done · Depends on: O2

Completes the part of v6 item 21 that was deferred.

- [x] D1.1 `Connection.ExpandAddresses` on an origin: on each DNS refresh (`DnsRefreshSeconds`), one virtual
      instance per A/AAAA address, named `<origin>@<address>`. Each instance has its own health, ejection,
      drain, and connection counts.
- [x] D1.2 `HealthFrom` between expanded origins pairs instances by address, so a node's RESP instance follows
      the same node's REST instance.
- [x] D1.3 Addresses that disappear drain (O3) instead of being cut. New addresses start in slow start.
- [x] D1.4 The health API and dashboard list instances under their origin. Telemetry labels use the instance
      name.
- [x] D1.5 Tests with a test DNS resolver: scale up, scale down, address change, and `HealthFrom` pairing.

Acceptance criteria: `docker compose up --scale node=3` in PepperX adds the third node to every endpoint
with no Switchboard configuration change.

Log:
- 2026-12-07: verified (ecfe1a7, merged 5d0ec4e). The 93bff64 code meets D1.1 to D1.4. Added tests for the refresh
  interval, new-address slow start, and TCP `HealthFrom` pairing by address; health details in the dashboard list
  each instance with health, `HealthFrom` partner, and drain state. Follow-ups: an expanded origin's own
  `LastHealthyUtc` is never set, so a non-expanded follower of it gets no slow start, and a new instance paired
  with a long-healthy source skips slow start; `DnsRefreshSeconds` defaults to 300, so PepperX scale-up takes up
  to 5 minutes unless lowered (R3 should set it); the `--scale node=3` acceptance run belongs to R3.
- 2026-12-08: acceptance run done (v7-d1-scale d6e946e, merged ec57895). `Docker/pepperx-ha` nodes are one compose service `node` (2 replicas); six origins on host `node` with `ExpandAddresses`, `DnsRefreshSeconds` 5, and `HealthFrom` pairing. `--scale node=3` with no Switchboard change: every origin listed 3 instances after 1 to 5 s and all were healthy within 6 s; the third node served REST, S3, WebSocket, MCP over HTTP and TCP, and RESP. 0 failed HTTP requests under load during scale-up (about 8.4k), plain scale-down (about 6.3k, 4 retried), drain-first scale-down (about 7.8k, no retries), rolling restart, and node stop. TCP connections on a removed node are closed by PepperX at stop and clients reconnect; Docker drops the address only once the container is stopping, so drain the instance first (documented). Fix: an instance's drain status lists its paired follower instances. Follow-ups: paired followers lose drain state when their source instance is removed, until their own next refresh; analytics cannot break down by expanded instance (Prometheus can).


## Phase 5b: PepperX additions

### G1. Readiness and graceful shutdown

Status: Done · Depends on: L2 · PepperX: E6, E13

Found while writing the HA guide (R6): liveness always answers 200, and SIGTERM drains nothing, so a load
balancer or Kubernetes in front of Switchboard cannot take an instance out of rotation before it stops.

- [x] G1.1 A readiness path (`/_sb/ready`) on every listener that answers 503 while the instance is starting,
      draining, or shutting down, and 200 otherwise. Liveness keeps answering 200 while the process is up.
- [x] G1.2 On SIGTERM (and `SwitchboardDaemon.StopAsync`): report not ready, keep serving for
      `Shutdown.ReadinessGraceMs` so load balancers notice, stop accepting, then wait for HTTP requests and TCP
      connections up to `Shutdown.DrainTimeoutMs`.
- [x] G1.3 A management route to drain the instance itself without stopping it (`POST /_sb/v1.0/instance/drain`
      and `/undrain`), for active and standby switchover.
- [x] G1.4 Docker healthchecks and the Kubernetes example in `docs/HIGH_AVAILABILITY.md` use readiness.
- [x] G1.5 Tests: readiness flips during shutdown, in-flight requests complete, new connections are refused after
      the grace period.
- [x] G1.6 Dashboard: drain and undrain buttons for the instance. Compose `stop_grace_period` guidance when
      `ReadinessGraceMs` is set.

Log:
- 2026-12-07: G1.6 merged (03ae240). Settings shows instance readiness with Drain and Undrain (in-app confirm;
  disabled for read-only users and during shutdown) and a Shutdown section that prints the minimum Docker
  `stop_grace_period` and Kubernetes `terminationGracePeriodSeconds` when a grace period is set.
- 2026-12-07: merged (1dc84f4). `/_sb/ready` on every listener: 200 `Ready`, or 503 with `Starting`, `Drained`, or
  `ShuttingDown`. Routes `GET /_sb/v1.0/instance`, `POST /instance/drain`, `POST /instance/undrain` (write access;
  409 once shutdown has started). Settings: `Shutdown.ReadinessGraceMs` (default 0) and `Shutdown.DrainTimeoutMs`
  (default 10000), editable through `PUT /settings` without a restart. `Listeners.ShutdownTimeoutMs` from L2 is now a
  deprecated alias that fills `Shutdown.DrainTimeoutMs` when that is unset, with a warning (R1 must say so).
  `StopAsync` runs the full sequence; `Dispose` drains without the grace period. TCP hosts register in
  `SwitchboardDaemon.Drainables` (`IDrainable`, `IListenerHost`). Docker healthchecks stay on liveness; the
  keepalived script in `docs/HIGH_AVAILABILITY.md` probes readiness, so draining an instance moves the address.
  Suites `V7Unit_Readiness`, `V7Int_Readiness`.



### H1. Keep the client's `Host` header

Status: Done (core); follow-ups open · Depends on: none · PepperX: E12

v6 sends the origin's `hostname:port` as `Host`. PepperX would reject SigV4 signatures once it verifies them, and
a PepperX listener bound to a specific host name answers 404.

- [x] H1.1 Endpoint `PreserveHost` (default `false`). When true, the client's `Host` (or `:authority`) is sent to
      the origin unchanged. Store it in both drivers, and add it to the API, OpenAPI, import, the dashboard, and
      translations.
- [x] H1.2 TLS origins: the handler takes SNI from the `Host` header (`src/CLAUDE.md`, `OriginTls`). With
      `PreserveHost`, SNI must still be the origin's `Connection.Tls.ServerName` or host name, set explicitly
      rather than through `Host`. Certificate validation uses the same name.
- [x] H1.3 `X-Forwarded-Host` stays correct either way. Header rules that set `Host` still win over
      `PreserveHost`; document the order.
- [x] H1.4 Tests: the origin sees the client's `Host` over HTTP/1.1 and HTTP/2; a TLS origin with `PreserveHost`
      still validates its certificate by its own name; WebSocket tunnels honor the setting.
- [x] H1.5 Send `:scheme https` on the own-TLS HTTP/2 path (today it sends `http`, which Watson accepts but
      Kestrel without `AllowAlternateSchemes` rejects).
- [x] H1.6 HTTP/3 together with `PreserveHost` or a `Host` rule (today such an `Http3` origin is reached over
      HTTP/2, with no protocol fallback).

Log:
- 2026-12-07: H1.5 merged (v7-followups). The own-TLS path returns an SslStream from the ConnectCallback and keeps
  the https URI, so HTTP/2 sends `:scheme https`; SNI and certificate checks use the origin's name, and
  `ProtocolFallback` to HTTP/1.1 now works there. Cost: one connection pool per `Host` value, so `PreserveHost`
  opens connections per distinct client host. Tests `TlsHttp2SchemePreserveHost`, `TlsHttp2SchemeDefault`,
  `TlsHttp2FallbackToHttp11` (`SchemeEchoHttp2Origin`).
- 2026-12-07: merged (beeeb9f). `PreserveHost` is an endpoint column (`preserve_host`, both drivers). Host sent to
  the origin, in order: the last request header rule that sets or adds `Host`, the client's `Host` or
  `:authority` with `PreserveHost`, `Connection.Tls.ServerName` (with the port unless 443), then
  `Hostname:Port`; one function (`GatewayService.OriginHostOverride`) serves requests, gRPC, and WebSocket
  tunnels. **Behavior change:** a request rule that sets `Host` used to be ignored and now applies (v6 test
  `ReqHostRuleIgnored` updated; CHANGELOG, POLICIES.md, and R1 must say so). .NET takes SNI from `Host` with no
  way to turn that off, so when the `Host` differs on an https origin the request uses a separate pool
  (`OriginHttpClientCache.GetOwnTls`) that opens its own TCP and TLS connection by `ServerName` or `Hostname`.
  Suites `V7Unit_PreserveHost`, `V7Int_PreserveHost`.
- 2026-12-07: H1.6 merged (74b62ff). A `Host` (rule or `PreserveHost`) whose host name is the origin's TLS name
  (`Tls.ServerName`, else `Hostname`; port, case, and brackets ignored) uses the origin's default pool, so an `Http3`
  origin is reached over HTTP/3 with that `Host` as `:authority`. Any other `Host` cannot use HTTP/3: .NET opens
  QUIC connections with no callback and takes both SNI and `:authority` from `Host` (checked in the .NET 10
  source). Those requests go as HTTP/2 (HTTP/1.1 too with `ProtocolFallback`), counted in
  `switchboard_origin_http3_downgrades_total{origin}` and warned at most hourly per origin. With
  `ProtocolFallback: false` they are still sent as HTTP/2 rather than refused (documented in `POLICIES.md`). The
  three QUIC cases pass on Linux with libmsquic and skip on macOS. Follow-ups for R2: the metric in the README
  telemetry paragraph.


### H2. Request history volume controls

Status: Done · Depends on: L2

One history row per proxied request, written to a database PepperX shares, is too much for S3 traffic.

- [x] H2.1 Endpoint `History` policy: `Enabled` (default `true`), `SampleRate` (0.0 to 1.0, default 1.0), and
      `AlwaysRecordErrors` (default `true`, keeps 4xx and 5xx regardless of sampling). Stored in the endpoint's
      policies, with the API, OpenAPI, import, dashboard, and translations.
- [x] H2.2 Listener-level default (`Listeners.Http[].History`) that endpoints inherit when they do not set their
      own. Resolve inheritance order: endpoint, then listener, then the global `RequestHistory` section.
- [x] H2.3 Writes are batched off the request path, if they are not already, and a full queue drops records
      rather than slowing requests. Metric: `switchboard_history_records_total` (with `outcome`: `written`,
      `sampled_out`, `disabled`, `dropped`).
- [x] H2.4 TCP connections follow the Q3 decision with the same controls.
- [x] H2.5 Tests: sampling rate within tolerance over 10,000 requests, errors always kept, disabled endpoint
      writes nothing, listener default inherited (the listener part waits for H2.2).
- [x] H2.6 Batch history inserts. Each record still costs two database lookups and one insert.

Log:
- 2026-12-07: H2.6 merged (v7-followups). `RequestHistory.BatchSize` (100, 1 to 1000) and `BatchMaxWaitMs` (50, 0 to
  10000), restart. One transaction per batch, config lookups once per batch, a rejected batch is retried record by
  record. 10,000 records: SQLite 1.1 to 1.8 s down to 0.18 s; PostgreSQL 17 11.4 to 13.4 s down to 0.55 s.
  Timestamps are still set at insert, up to `BatchMaxWaitMs` late. PostgreSQL batch path tested by C1.4.
- 2026-12-07: H2.2 merged (1dc84f4): `Listeners.Http[].History`, resolved endpoint, then listener, then global.
- 2026-12-07: H2.1, H2.3, H2.5 merged (beeeb9f). `HistoryPolicy { Enabled, SampleRate, AlwaysRecordErrors }` in the
  endpoint policies (null inherits). Records go through a bounded channel to one background writer
  (`RequestHistory.QueueCapacity`, default 10000, read at startup); a full queue drops the record. Metric
  `switchboard_history_records_total`. Extension point for H2.2:
  `HistoryPolicyResolver.Resolve(endpointPolicy, listenerDefault)`, and `RequestHistoryCaptureService.Submit`
  takes the listener default; the gateway passes `null` today. Suites `V7Unit_History`, `V7Int_History`.
- 2026-12-07: H2.4 done (242dc93, merged a136051). Q3 stands (no connection history table). `TcpEndpoints[].History`,
  then `Listeners.Tcp[].History`, then log everything, govern the TCP connection open and close lines: `Enabled`,
  `SampleRate` (one roll per connection, both lines or neither), `AlwaysRecordErrors` (a reset keeps its close
  line). Metrics, spans, and rejection lines are unaffected. Columns `tcp_endpoints.history_enabled`,
  `history_sample_rate`, `history_always_record_errors` (NULL inherits). Listener API reports TCP `History`;
  dashboard form section. Suites `V7Unit_TcpHistory`, `V7Int_TcpHistory`. Follow-ups for R2: Postman TCP examples
  lack `History`; listener detail tooltips still say "requests".


### O4. Origin labels in telemetry

Status: Done · Depends on: none · PepperX: E10

- [x] O4.1 Origin `Labels`: up to 4 key and value pairs. Keys must match `^[a-z][a-z0-9_]{0,31}$` and may not
      shadow existing attribute names. Values are at most 64 characters. Stored as typed data, with the API,
      OpenAPI, import, dashboard, and translations.
- [x] O4.2 Labels are added as attributes to the origin metrics (`switchboard_origin_*`, `switchboard_lb_*`,
      `switchboard_failovers_total`, and later `switchboard_tcp_*`) and to origin spans. Document the
      cardinality cost in `README.md`'s telemetry section.
- [x] O4.3 A Grafana variable for each documented label (for PepperX, `node_id`) on the origin panels.
- [x] O4.4 Tests: validation limits, and labels present on the recorded metrics.

Log:
- 2026-12-07: merged (45163c0). Typed child table `origin_labels` (deleted with its origin, included in orphan
  cleanup). Error code `InvalidOriginLabels`. Labels are metric attributes as planned, and span attributes named
  `switchboard.origin.label.<key>`; `switchboard_failovers_total` carries the failed origin's labels. Telemetry
  skips invalid or reserved keys from a settings file. Grafana Origins and Origin Detail dashboards have a
  *Node* variable (`node_id`) whose "All" also matches unlabeled origins. The dashboard API client now passes
  label keys through without case conversion.

### P1. PROXY protocol v2 to origins

Status: Not started · Depends on: T3 · PepperX: E5 (PepperX must accept the header first)

- [x] P1.1 TCP endpoints: `ProxyProtocol` `None` or `V2`. With `V2`, write the binary v2 header (TCP over IPv4
      or IPv6, source and destination address and port) before the first relayed byte.
- [ ] ~~P1.2~~ Deferred (D28). P1.2 Resolve Q10 for HTTP origins, then implement the chosen design behind an origin
      `Connection.ProxyProtocol` setting.
- [x] P1.3 Optional TLV for the listener `Id` (a custom type in the 0xE0 to 0xEF range), documented.
- [x] P1.4 Tests with an origin that parses the header: IPv4, IPv6, header bytes exactly per the specification,
      and an origin that expects no header is never sent one.
- [ ] P1.5 Coordinate with PepperX: a matching item in its plan, and R3 covers `CLIENT LIST` showing real client
      addresses.

Log:
- 2026-12-07: P1.1, P1.3, P1.4 merged (v7-tcp). TLV `0xE0` carries the listener `Id` in UTF-8.
- 2026-12-08: P1.5: matching item H-08 added to PepperX's HA_PLAN.md (branch `switchboard-v7-coordination` 66e5db6). The `CLIENT LIST` check is blocked on PepperX: v0.2.0 closes a RESP connection that starts with a PROXY v2 header, so `CLIENT LIST` shows Switchboard's address. Stays open until PepperX accepts PROXY v2.


### U1. Dashboard data table compliance

Status: Done · Depends on: none

Found while building L4: the dashboard has no column selector on any table, which the data table rules in
[Conventions](#conventions-for-every-item) require (`DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`).

- [x] U1.1 Audit every list view against the rules: server-side paging with the pager above the table, column
      selector with pinned columns, row menu (View, Edit, View JSON, Duplicate, Delete), row click opens Edit,
      purpose-built add forms, in-app confirm dialogs.
- [x] U1.2 A shared table component that provides these, and move every list view to it.
- [x] U1.3 Playwright visual QA at 1280, 768, and 390 px in light and dark themes.
- [x] U1.5 At 390 px the endpoint detail tabs overflow the dialog, and long origin names are cut off so similar
      names look the same: make the tabs fit and wrap origin names.

Log:
- 2026-12-07: U1.4, T6.4, T3.7 merged (v7-followups-2). TCP Endpoints page on `ServerDataTable`; unused
  `ConfirmModal`/`Modal` removed. `GET /origins?type=Tcp|Http` and `Type` in `POST /origins/enumerate`
  (`OriginEnumerationQuery`, filtered and counted in SQL in the shared driver base; bad values 400); the TCP origin
  picker uses it. `TcpProxyService.BeginShutdown` removed.
- 2026-12-07: merged (03ae240). Audit before the change: every list was server-paged with the pager above, none had
  a column selector, Duplicate existed nowhere, routes and origin mappings had thin row menus; no view used the
  browser's confirm. `ServerDataTable` now backs origins, endpoints, routes, origin mappings, rewrites, blocked
  headers, users, credentials, listeners, and history (Columns selector with pinned columns, choice kept in
  localStorage). Duplicate on origins, endpoints, rewrites, routes (not users or credentials). `npm run qa:visual`
  (Playwright, build plus preview with mocked API) saves 114 screenshots to `dashboard/qa/` (gitignored); it found
  and fixed the 390 px top bar overflow, an unnamed Columns button on phones, and an off-screen row menu.
  Mappings have no update route, so weight and priority change by detach and re-attach.
- 2026-12-07: U1.5 (4444911, merged 0bbc44e). Endpoint detail tabs become a two-column grid at 640 px and below;
  origin names wrap in the shared `EntityLookup` picker (every page) and in the mapped origins Name column.
  `qa:visual` checks tab overflow and adds `endpoint-mappings-table` and `endpoint-origin-picker` (144
  screenshots, 0 findings).
2026-12-07: Type-aware origin form, view, and list for Tcp origins (fields checked against the server code; Ssl and Http3 reset when switching to Tcp); sign-in defaults to port 9000 on the dashboard's host, a one-time migration of saved pre-v7 :8000 URLs with a notice, and a management-port hint on network errors (907edc3, merged 347d9af). Open: the server validates TLS files and builds a TLS probe client for Tcp origins with Ssl true, which it should skip.
- 2026-12-08: Maintainer review fixes. Chart share menu on every chart (copy and download CSV and PNG; v7-chart-share af36b07, merged e211852). One Config pill with a per-kind tooltip for settings-file resources (6acd220, merged 22936a0). Analytics layout pass (v7-an-ux 6e945aa, merged 9825ccb): chart actions top right, controls row, footer links, one partial-window note per page, equal-height pairs, compact empty charts, KPI rows of at most six tiles with the view's own first, selector regrouped History/Traffic/HTTP/TCP/Origins/Operations, per-view filters, management sign-ins on Security. Instances counts ready among reporting instances only (ce5fcfe, merged 4ed0d59). Query performance (v7-query-perf e3aa4a8, merged 0fd6592): history, TCP session, and management time series aggregated in SQL instead of paged per row (a day of request history 192 s to 46 ms on a 1.1 GB copy), composite history indexes ending in the sort tie-break (built at first start, about 5 s on that copy), identical in-flight dashboard GETs shared. On the review stack every Analytics view loads in 0.3 to 1.1 s. Open: TCP session day series about 1 s under live write load on SQLite; request history MaxRecords cleanup deletes row by row; Traffic view has one chart (maintainer's call).
- 2026-12-08: v7-ui-small 89684c1 (merged): Traffic latency card draws p50, p95, p99, p99.9, and average (AD10), shared with the Latency view's query and line styles; GitHub and Discord move into the account menu at 560 px and narrower (user decisions; dark-theme tooltip contrast left as is).
- 2026-12-08: history cleanup no longer starves the history writers (v7-cleanup-yield 7b9fbdb, e31e98b; merged 63f9c11). On the live review stack the chunked cleanup from 0404aa9 dropped about 62% of history for 11 minutes: on SQLite each 5,000-row delete held the shared connection about 1.4 s on a Docker Desktop bind mount, so the writer stored about 60 of 300 records a second. Now one shared `HistoryCleanupPacer`: statements sized to about 75 ms (50 to 5,000 rows), at least 2x the statement time between statements, no statement while any writer queue is over 25% full (one 50-row chunk after 10 s of waiting). Repro at 300 req/s plus 20 TCP sessions/s, bind-mounted SQLite: 140,610 drops before, 0 over 1.46M written after; a 2M-row backlog trims in about 68 min (was 10.5); server HTTP p99 unchanged. Follow-ups: TCP session p99 still rises during a trim (unverified suspect: per-connection log writes on the same disk); about 700 rows/s cleanup rate on that disk.


### K1. Defaults from benchmark round 0

Status: Done · Depends on: B1 (round 0)

B1 round 0 found that the shipped defaults cost throughput and slow failback. Decisions D24 and D25.

- [x] K1.1 `IO.EnableKeepAlive` defaults to true on every HTTP listener (and on the management listener), and
      stays configurable per listener. A settings file that sets it keeps its value.
- [x] K1.2 Draining (G1, O3) and shutdown close idle keep-alive connections, and a connection that was open
      before a drain does not keep a draining instance from stopping.
- [x] K1.3 Early return from passive ejection: once the active health check passes the healthy threshold, the
      origin returns (through slow start when configured). Only origins with an active health check. A repeat
      ejection within a window doubles the ejection time each time, up to a cap; the settings names and defaults
      are recorded in the log.
- [x] K1.4 Telemetry and logs: an early return and a backoff are logged, and counted in a metric.
- [x] K1.5 Tests: keep-alive reuse and the `false` opt-out (`Connection: close`); idle connections closed on
      drain and shutdown; early return after the threshold; no early return without an active check; backoff
      doubling and its cap.
- [x] K1.6 `V6_TO_V7_MIGRATION.md` lists the keep-alive default as a behavior change, with `false` as the way
      back to v6 behavior; `LOAD_BALANCING.md` describes early return and backoff.

Acceptance criteria: a B1 rerun with default settings shows no client port exhaustion, and a restarted origin
returns within a few health check intervals.

Log:
- 2026-12-07: K1.3, K1.4 (a670f78, merged f0d1029). An ejected origin returns after `HealthyThreshold` consecutive
  passing active checks begun after the ejection, through `SlowStartMs` when set. Backoff settings per origin:
  `MaxEjectionDurationMs` (default 300000, 1000 to 3600000) and `EjectionBackoffWindowMs` (default 60000, 0
  disables); columns `max_ejection_duration_ms`, `ejection_backoff_window_ms`. With defaults an origin failing each
  return is out 30, 60, 120, 240, then 300 s. State on `StateOwner`; HTTP and TCP share `PassiveEjection`. Metrics
  `switchboard_origin_ejection_early_returns_total`, `switchboard_origin_ejection_backoffs_total`. Suites
  `V7Unit_Ejection` (14), `V7Int_Ejection` (ejected origin back in 2 to 3 s instead of 60).
- 2026-12-07: K1.1, K1.2 (2ea20a7, merged f92a70b). `IO.EnableKeepAlive` true on HTTP and management listeners;
  `HttpListenerSettings.IO` is populated in place from JSON so a partial `IO` section keeps the default and an
  explicit false survives; a legacy `Webserver` section is taken as written. Bug found and fixed: Watson's `Stop`
  left idle keep-alive connections open for up to 120 s (its loops use the `Start` token); listeners now run on
  their own token, cancelled once stopped and idle. Drained or stopping instances answer with `Connection: close`.
  Limit: during an instance drain without shutdown, a silent connection stays open until Watson's idle timeout;
  HTTP/2 gets no GOAWAY. All Docker `sb*.json` set keep-alive explicitly; the benchmark harness defaults to true.
  Suites `V7Unit_KeepAlive`, `V7Int_KeepAlive`. Remaining: the B1 rerun for the acceptance criteria;
  `benchmarks/run-baseline` still runs an extra keep-alive pass that now repeats the default.
- 2026-12-07: acceptance met in B1 round 1 at c72ddc4 (`benchmarks/results/*round1-c72ddc4*`). With shipped
  defaults: 36,697 req/s at 64 workers, 0 errors, no client port exhaustion (round 0 with keep-alive off: 13,642
  req/s and exhaustion). Failover: an origin stopped and restarted mid-run was back in rotation after 1,352 ms with
  retries (1,842 ms without), against the 30 s ejection window before K1.3.


### C2. Enumeration compliance audit

Status: Done · Depends on: none

Audit on 2026-12-07 against `BACKEND_ARCHITECTURE.md` Retrieval and Enumeration (no unbounded collection in any
response, SDK method, or driver method). Compliant: all 13 collection routes (`GET` and `POST .../enumerate`) return
`EnumerationResult<T>`; the driver interface enumerates only through `EnumerateAsync`, and its two dictionary reads
are keyed by a caller's page of identifiers; the SDK exposes only paged calls plus the client-side
`EnumerationPager`; the dashboard pages; embedded child lists are capped by validation (policy lists, labels 4,
endpoint listeners 64, TCP origins 64, listener endpoints 100 with a full count, health history 200 samples, DNS
instances by `MaxAddresses`); `/history/timeseries` caps buckets at 1000.

- [x] C2.1 `GET /settings` and the `PUT /settings` response: `SettingsResponse` derives from `SwitchboardSettings`
      and returns every settings-file `Endpoints`, `Origins`, `TcpEndpoints`, `BlockedHeaders`, and
      `ErrorResponses` entry, with no cap. Leave the entity lists out of the view (they have their own
      enumeration routes, with `Source`), or replace them with counts; bound any list that stays.
- [x] C2.2 `POST /config/validate`: `errors` and `warnings` grow with the number of stored entities. Cap each,
      and return the full counts and a truncated flag.
- [x] C2.3 `GET /acme`: `HostNames`, `SkippedHostNames`, and `DnsNames` are collected from every endpoint's
      `Hosts` with no cap. Bound them (ACME CAs also limit names per certificate, 100 at Let's Encrypt), report
      the excess with a count, and decide what happens to names past the limit.
- [x] C2.4 `GET /origins/{id}/drain`: `Followers` has one entry per `HealthFrom` follower with no fixed cap. Cap
      it in the response with a full count, or cap followers per source in validation.
- [x] C2.5 `/tcp-endpoints/status`: loads every TCP endpoint and pages in memory. Page in the database, then join
      the runtime state. (`/origins/health` and `/listeners` page runtime state in memory, which has no table.)
- [x] C2.6 Tests for each cap, and `REST_API.md` documents every cap.
- [x] C2.7 ACME with more than 100 names: every wanted name goes into one order, which Let's Encrypt rejects, so
      issuance fails and retries forever while the old or placeholder certificate is served. Take at most 100
      names (`Acme.HostNames` first, then endpoint hosts), warn about the rest and report them in `/acme`, and
      have `PUT /settings` and startup validation reject more than 100 `Acme.HostNames`.
- [x] C2.8 `OriginDrainStatus.Instances` (and the health equivalent): bounded by `MaxAddresses` (up to 1024) plus
      instances still draining after leaving DNS. Cap the response list with a full count.
- [x] C2.9 409 messages on `DELETE /origins/{id}` join every `HealthFrom` follower and TCP endpoint user into one
      string. Name at most a few, then the count.
- [x] C2.10 Dashboard: show `ExcludedHostNames` in the ACME panel, and check the 100-name limit on `Acme.HostNames`
      in the Settings form before saving.

Log:
- 2026-12-07: C2.1 to C2.6 done (5f06b31, merged with the O3 drain changes). C2.1 was already met: the settings
  view leaves out `Endpoints`, `Origins`, `BlockedHeaders`, and `TcpEndpoints`, and `PUT /settings` does not wipe
  them (now tested); `ErrorResponses` capped at 200 (`PolicyValidator.MaxErrorResponses`, one per status 400 to
  599). `/config/validate` `errors` and `warnings` capped at 1000 with `errorCount`, `warningCount`, `truncated`
  (`DuplicateOriginAddress` lists 100 origins with `originCount`). `/acme` name lists capped at 100 with counts.
  Drain `Followers` capped at 100 with `FollowerCount`. Second pass: `GET /cache` `endpoints` capped at 100 with
  `endpointCount`. `/tcp-endpoints/status` pages in the database; its Created orderings now sort by creation time.
  OpenAPI now documents `/config/validate` and `maxItems`. Suites `V7Unit_EnumerationCaps`, `V7Int_EnumerationCaps`.
  Left as is: settings-view configuration lists (`Acme.HostNames`, `Logging.Servers`, `OpenApi.Servers`, `Tags`,
  `Listeners`) are bounded only by the settings file; the gateway `/openapi.json` is a document that grows with
  the configuration; `LoadAllAsync` walks pages into memory for reload and validation and is never returned.
- 2026-12-07: C2.7 to C2.9 done (a8d3998). An ACME order takes at most 100 names (`AcmeSettings.MaxHostNames`):
  `Acme.HostNames` first, then endpoint hosts, each in name order; the rest are warned about once per change and
  reported in `/acme` as `ExcludedHostNames` with `ExcludedHostNameCount`. `PUT /settings` answers 400 above 100
  `Acme.HostNames`; startup logs a settings warning and uses the first 100 rather than refusing to start (only
  listener checks stop startup today). Drain and health `Instances` capped at 100 by identifier with
  `InstanceCount`; dashboard health details use it. `DELETE /origins/{id}` 409 messages and the `HealthFrom`
  validation message name at most 10, then "and N more". Pebble suites not run.
2026-12-07: C2.10 done (9c15d3e, merged 2aea2c9). ACME panel lists ExcludedHostNames with the count; Settings refuses to save more than 100 Acme.HostNames with a message.


## Phase 6: Release

### R1. `V6_TO_V7_MIGRATION.md`

Status: Not started · Depends on: M1, L3

A standalone upgrade guide at `docs/V6_TO_V7_MIGRATION.md`, linked from `docs/MIGRATION.md`, `README.md`,
`DOCKERHUB_README.md`, and `CHANGELOG.md`.

- [x] R1.1 Breaking changes, each with what breaks, how you notice it (the exact startup error or symptom), and
      the fix:
  - gateway traffic moves from `Webserver` to `Listeners`;
  - the management API moves to its own port;
  - the management paths are freed on gateway ports;
  - the dashboard and Docker port changes;
  - library API changes for embedders.
- [x] R1.2 A before and after `sb.json` for the common single-port v6 setup, and for a v6 setup with TLS and
      ACME.
- [x] R1.3 Upgrade steps in order (settings file, Docker ports, dashboard URL, scripts calling the management
      API, firewall rules), plus how to roll back to v6.0.1. Say whether the database schema remains readable
      by v6 after the v7 migrations run.
- [x] R1.4 New settings reference for every field added in v7.
- [x] R1.5 Check every step against a real v6.0.1 Docker installation, upgraded to the v7 image.

Log:
- 2026-12-07: merged (1b9ed07). Ten breaking changes documented with their exact startup errors, including two found
  while writing: an endpoint created only in the database also triggers `HttpListenersRequired`, and the
  library's `SwitchboardSettings.Webserver` is now null by default and `SwitchboardDaemon.Webserver` is renamed
  `ManagementWebserver`. Rollback verdict: v6.0.1 can open a v7-migrated database (v7 only adds nullable or
  defaulted columns and new tables; v6 reads rows by column name), but ignores v7 fields and drops v7 policy
  fields if an endpoint is edited under v6; the v7 migration runs even when v7 then refuses to start, so back
  up first. The server now exits with a one-line error and code 1 on invalid listener configuration
  (`SwitchboardServer.Main`), and the `AcmeSettings.HttpsRedirectPort` doc no longer names `Webserver.Port`.
  Open: R1.5 (a real v6.0.1 Docker install upgraded to v7), and the Docker Hub link points at `main` until release.
- 2026-12-08: R1.5 done (v7-r15 1a226ca, merged cf8d97f). Followed the guide on real v6.0.1 Docker installs (published images, v6.0.1 compose and sb.json from 88bf506; there is no v6.0.1 tag), SQLite and PostgreSQL, with settings-file and database endpoints, policies, users, credentials, and history; upgraded to v7, rolled back to v6.0.1, upgraded again. Every step works with the guide corrected: SQLite backup needs the WAL and SHM files (a copy of the .db alone lost 76 of 317 history rows); HttpListenersRequired exits with code 1 and a message; pull the dashboard image; database Host rules; validate may warn (DuplicateOriginAddress) on a clean v6 config; rollback restores the compose file and the dashboard URL by hand; two missing columns in the list; index build 5.2 s on a Docker Desktop bind mount for 200k rows. Product fix: the dashboard's nginx sent index.html without Cache-Control, so browsers kept running the cached previous dashboard after an upgrade; now no-cache (hashed bundles stay cached). Not exercised: firewall, ACME.


### R2. Documentation

Status: Not started · Depends on: all

- [x] R2.1 `README.md`:
  - a listeners section and a TCP proxy section;
  - remove "Layer 4 (TCP/UDP) proxying" from "What It Doesn't Do" (UDP stays);
  - an `AOT support` heading (`REPOSITORY_REQUIREMENTS.md` 15).
- [x] R2.2 `LOAD_BALANCING.md` (TCP selection, `HealthFrom`, draining, DNS expansion), `POLICIES.md` (shared
      rate limits, learned affinity), and `CACHING.md` (shared state next to the cache store).
- [x] R2.3 `REST_API.md`, the Postman collection, and the management OpenAPI document cover every new route and
      model.
- [x] R2.4 `DOCKERHUB_README.md`, `docs/DASHBOARD-GUIDE.md`, and `src/CLAUDE.md` (request flow, listener
      model, TCP relay).
- [x] R2.5 `CHANGELOG.md` v7.0.0 entry with breaking changes first.
- [x] R2.6 A writing review of every changed document: no em-dashes, a `humanizer` pass, then a manual read.
- [x] R2.7 Mark this plan's items Done or Deferred, and record the date at the top.

Log:
- 2026-12-08: R2.1 to R2.6 (v7-r2-docs 13a48c6, merged 294def5). README v7 overview, TCP row in the comparison table, no em-dashes; LOAD_BALANCING and POLICIES gain learned affinity in the selection order, TCP draining, shared rate limits, CACHING shared state; `scripts/check-api-docs.py` compares registered routes and OpenAPI schemas with REST_API.md, Postman, and `/openapi.json` (117 routes, 0 gaps after adding 4 OpenAPI routes, 5 Postman routes, 45 schema entries); DOCKERHUB_README rewritten; DASHBOARD-GUIDE and src/CLAUDE.md current; CHANGELOG v7.0.0 restructured with breaking changes first. Open: the script is not in CI; the migration guide's `#tcp-proxy-in-progress` link (R1.5 agent); Postman info and README banner version at R5.
- 2026-12-08: `scripts/check-api-docs.py` runs in CI (api-docs job in tests.yaml, v7-r5-prep 0b96610); V7_ANALYTICS_PLAN.md references point to archive/ (52 files).
- 2026-12-08: R2.7 done at release. Status board current; date at the top. Open after release: B1 (repeat runs, TCP measurements) and P1.5 (PepperX). Documentation moved to `docs/` (b463074).


### R3. PepperX validation

Status: Not started · Depends on: L4, T6

Run PepperX's `HA_PLAN.md` H-05 smoke tests through v7, with listeners matching PepperX's port layout (its
H-07).

- [x] R3.1 A compose stack: two PepperX nodes (Durable mode), Switchboard v7 with the
      [target configuration](#target-configuration), the shared PostgreSQL, and the telemetry stack.
- [x] R3.2 REST CRUD, S3 single and multipart uploads of at least 1 GiB, a WebSocket round trip, MCP over HTTP
      (`initialize`, then `tools/call`), MCP over TCP, and RESP (`SET`/`GET`, `SUBSCRIBE`, `BLPOP`).
- [x] R3.3 Stop a node during the run: confirm failover on every surface, and reconnection for TCP clients.
- [x] R3.4 Rolling restart of both nodes through the drain API, with no failed HTTP requests.
- [x] R3.5 Record the results in this plan's log, and give PepperX the compose file and `sb.json` for its H-07.

Log:
- 2026-12-08: R3.1 to R3.5 done (v7-r3 6445ada, 9c2022a; merged 96a868b). `Docker/pepperx-ha/` (compose, sb.json, `smoke/smoke.py`, `rolling-restart.sh`, README): two Durable PepperX v0.2.0 nodes, Switchboard on 8000-8004, 6379 and 9000, shared PostgreSQL, telemetry. Smoke: every surface ok (REST CRUD, 1 GiB REST PUT and 1 GiB S3 multipart verified by SHA-256, S3 single at 128 MiB because PepperX caps single PutObject there, WebSocket, MCP over HTTP and TCP, RESP SET/GET, SUBSCRIBE, BLPOP). Stopping either node: 0 failed HTTP requests over about 5.6k operations each; RESP and MCP TCP clients reconnected through Switchboard. Rolling restart through the drain API: 0 failed HTTP requests over 9.8k after two fixes (origin health route accepts the identifier; the restart script waits for a check after the restart, `LastCheckUtc`); the first run had 142 failures. Target configuration: `MaxRetries` 1 on HTTP endpoints, origins `MaxParallelRequests` 256, `HealthyThreshold` 2, labels. PepperX findings recorded in its HA_PLAN.md H-08 (branch `switchboard-v7-coordination` 66e5db6, not pushed). Follow-ups: settings-file rows go stale in the database (fix in progress); D1's `--scale node=3` run with `ExpandAddresses`.
- 2026-12-08: R3 follow-up (v7-settings-sync fdaee1b, merged 3f54093): the stored copy of settings-file origins, endpoints (routes, mappings, rewrites), TCP endpoints, and blocked headers is refreshed from the file at every start (GUID, created time, drain state kept; differing field names warned, never values; last starter wins on a shared database; each instance runs its own file). Rows dropped from the file stay as API-managed with a warning (`settings_file` column, both drivers). Not on reload: the reload polls the database and never re-reads the file, and a reload-time sync between instances with different files would loop. Tests: `SettingsImport` 31, `V7Int_SettingsSync` 3, both providers.


### B1. Networking benchmarks

Status: Not started · Depends on: L2, T3

Follows `BENCHMARKING.md`: a plan in a root `BENCHMARKING.md`, the harness in `src/Test.Benchmark` (process
name `Switchboard.Benchmark`), scripts and results in `benchmarks/`, and findings in `IMPROVEMENTS.md`.

- [ ] B1.1 Write `BENCHMARKING.md` with hypotheses, phases, a status checklist, and a "Where the implementation
      departs from this plan" section.
- [ ] B1.2 Stub origins (HTTP and TCP) and a reference run that connects to the stubs directly, so the proxy's
      own cost is measured.
- [ ] B1.3 Run both open-loop and closed-loop. Measure:
  - the correct-route rate across listeners;
  - payload checksum integrity;
  - connection setup time and connections per second;
  - failover time;
  - memory per TCP connection;
  - p50, p95, and p99 latency for HTTP requests.
- [ ] B1.4 `benchmarks/ci-gate.sh` and `ci-gate.bat`: the deterministic checks (routing correctness and
      payload integrity) run on every push. Latency regressions (`--latency-tolerance`) are compared on the
      same machine only.
- [ ] B1.5 Record the v7 baseline numbers in this plan's log.

Log:
- 2026-12-07: HTTP harness merged (1ce33a3): `src/Test.Benchmark` (`Switchboard.Benchmark`: routing, load, connect,
  failover, compare, gate, stub), `BENCHMARKING.md`, `IMPROVEMENTS.md`, `benchmarks/` (ci-gate, run-baseline,
  RESULTS.md), CI job `bench-gate` (routing and integrity only; about 4 s after build). Round 0 on an M5 Max at
  11486b9: integrity 1.0 through 4 listeners and 10 stubs including 4 MiB streamed bodies; keep-alive on, 64
  workers: 41,108 req/s through Switchboard vs 146,559 direct, p99 3.1 ms; 1 worker p50 0.131 ms vs 0.030 ms.
  With the shipped `IO.EnableKeepAlive` false: 13,642 req/s and client port exhaustion under load. Findings for a
  decision (see Q11, Q12): keep-alive off by default, a restarted origin stays ejected for the full 30 s window
  even when health checks pass, request history costs 24% of throughput at 64 workers, unmatched paths answer
  400 rather than 404. TCP scenarios (8) listed in BENCHMARKING.md as TODO.
- 2026-12-07: a full suite run during the load test failed 13 cache, gRPC, and ACME tests with "Can't assign
  requested address"; the same suites rerun alone: 93/93. Do not run load tests next to the full suite.
- 2026-12-07: TCP harness merged (75305b2, bfa02cd; merge c832afc). TCP stub that greets with its origin, group, and
  the PROXY v2 header it read; direct arm; `--protocol tcp` on routing, load, connect, and failover; a
  `switchboard-pp2` arm for the PROXY v2 cost; a `drain` command; TCP routing and integrity (1 B to 64 MiB echo,
  half-close, checksums, negative probe) in the CI gate with baseline `routing-multilistener-tcp` (HTTP baseline
  regenerated for the new topology hash; probes unchanged). `run-baseline` now runs the TCP round after HTTP. Smoke
  runs only, all 0 errors. Bug found and fixed in T3: TCP `RoundRobin` (and `LeastConnections` ties) sent every
  connection to the first origin, because selection ran on a cloned endpoint; `V7Int_Tcp` `RoundRobinSpread`.
  Benchmark endpoints use `DrainTimeoutMs` 5000 (departure listed). Open: the TCP measurement round on a quiet
  machine (record in `benchmarks/RESULTS.md`, fill T-H2 to T-H7), and the K1 acceptance rerun; the failover smoke
  saw `connect` take about 28 s to reach a restarted origin, run on a base without K1.3.
- 2026-12-07: round 1 HTTP at c72ddc4 (`benchmarks/results/*round1-c72ddc4*`): 64 workers 36,697 req/s (default,
  now keep-alive) and 37,778 req/s (`--keepalive`, the same setting), p99 5.5 and 4.4 ms; direct 150,237 req/s.
  Round 0 was 41,108 req/s and p99 3.1 ms on the same machine with fewer listeners; about 8% lower, to be checked
  for a regression in round 2. Connect: first request p50 0.236 ms, 16,332 connections per second, 62.8 KiB per held
  connection. Failover recovery 1,352 ms with retries, 0 errors. The TCP round did not run: `run-baseline.sh` had
  its TCP commands above the shebang, before `BENCH` was set (fixed in 9e768dd); TCP round started separately.
- 2026-12-07: TCP round 1 at 9e768dd, recorded in `benchmarks/RESULTS.md`. Routing and integrity 80/80. Held
  connections at 64: 57,103 round trips/s through Switchboard (p99 1.29 ms) against 147,912 direct; PROXY v2 costs
  about 1%. Connect p50 0.038 ms, 8,771 parallel connections/s, 54.2 KiB per held connection. Failover recovery
  1.1 to 1.9 s with no connection to the stopped origin; drain held 10/10 to the timeout and sent 0 of 242 new
  connections to the drained origin. Open: fill in T-H2 to T-H7 in `BENCHMARKING.md`; round 2 to check the 8% HTTP
  gap.
- 2026-12-08: Round 2 at d7050f2 (analytics merged). HTTP routing 208/208; closed 64 36,435 req/s (round 1 36,697, round 0 41,108 with HTTP listeners only), so the gap is unchanged since round 1 and not from analytics (analytics on against off: -1.1%). Open 1,000 and 10,000 clean, but open 5,000 failed in both passes (shipped: 13,768 errors, 9,341 of them 502, p99 3.7 s; keep-alive: 7,928 errors, p99 13.3 s). TCP routing 80/80, closed 64 55,105 round trips/s, failover and drain pass. Investigating the 5,000 step (v7-b1-stall), with the SNI cost measurement.
- 2026-12-08: Round 2 open 5,000 failure explained: macOS idle sleep on battery (1 min timer) during that level in both passes, not Switchboard. Harness fix (5729368, merged e437fb0): a sleep assertion for every command (`caffeinate` on macOS), and a watcher that marks a report incomplete and exits 3 when it spans a sleep or freeze. Reruns: four HTTP passes, open 1,000/5,000/10,000 clean in three (p99 0.3/0.8/1.2 ms); one pass failed at open 10,000 (50,946 errors, every origin marked unhealthy at once, no sleep logged), not reproduced in eight further runs. Benchmark origins are health checked every 1 s with a 1 s timeout and two failures, so any 2 s stall in the gateway or the harness (which hosts the stubs) ejects every origin together. SNI capture cost: none measurable (56,299 against 55,934 round trips/s, first round trip p50 0.246 against 0.274 ms). Open: the open 10,000 failure; keep server data after a failed level and repeat until it recurs. Note: stray traffic generators were running during round 2 (see `V7_ANALYTICS_PLAN.md` F9 log).
- 2026-12-08: Failure evidence for HTTP load (v7-b1-prep 87b77c3, merged): per-second timeline of client, gateway (liveness, in flight, health check results), stubs (health check arrivals matched to the gateway's results, so probe latency per origin), and harness (GC pause, thread pool queue, tick lag); a level with errors keeps the timeline, the server's data and logs, and the pmset log under results/<report>/failed-.../; `benchmarks/repeat-until-failure.sh`/`.bat`. Smoke: a 2.5 s harness pause reproduces the open 10,000 failure shape and is attributed to the harness; a 2.5 s server pause to the gateway (the sleep check only flags pauses over 3 s). TCP outcomes T-H2 to T-H7 filled (T-H3, T-H5 refuted); T-H8 to T-H16 and S-H1 to S-H4 written with commands. Open: repeat runs and TCP measurements on a quiet machine (about 15 to 30 minutes for the repeats, about 1 hour for TCP).


### R6. High availability guide for Switchboard itself

Status: Done · Depends on: none (revise once S1 and O3 land) · PepperX: E13

Documentation only. Several Switchboard instances on one database already stay in sync. What a deployment adds
is a shared address in front of them.

- [x] R6.1 `docs/HIGH_AVAILABILITY.md`:
  - running several instances on one database;
  - what must match across instances (`AffinityCookieSecret`, `SecretEncryptionKey`, the shared state store
    from S1);
  - what stays per instance (in-memory rate limits without S2, active connections, health check timing);
  - draining an instance before a restart.
- [x] R6.2 Active and standby with a floating address, using keepalived (VRRP) on hosts or VMs. Include a
      reference `keepalived.conf` and a health script that calls liveness. Note that Docker Compose cannot float
      an address, and what to use instead (two entry ports, or DNS with health checks).
- [x] R6.3 Kubernetes: a Service in front of several replicas, readiness on liveness, and a `preStop` drain.
- [x] R6.4 Link from `README.md`, `DOCKERHUB_README.md`, and `LOAD_BALANCING.md`.
- [x] R6.5 Revise the guide once S1, O3, and G1 merge, and remove the "(v7.0)" markers for shipped features.

Log:
- 2026-12-07: R6.1 to R6.4 merged (bdd63dd). Checking v6 behavior against the code found these, now warned about
  in the guide:
  - the 3-second database poll runs only when `Management.Enable` is true (now task M1.11);
  - an instance keeps its own `sb.json` origins and endpoints over the database copy;
  - `PUT /settings` writes only the local settings file;
  - dashboard sessions are held in memory per instance;
  - liveness always answers 200, and SIGTERM drains nothing (now item G1).
- 2026-12-08: R6.5 done (v7-r5-prep 68874a9). (v7.0) markers removed; settings-file sync at every start (last starter wins for the stored copy, each instance runs its own file, 409 on API edits), reload without Management.Enable (M1.11), listener renames across instances (alias until restart; the same `PUT /settings` `ListenerRenames` or file rename on the others), per-instance drain of DNS-expanded instances, `ExpandAddresses` and drain-first scale-down, R3 and D1 results from Docker/pepperx-ha; checklist updated.


### R4. Simulated user testing

Status: Done · Depends on: R1, R2

Follows `SIMULATED_USER_TESTING.md`.

- [x] R4.1 A simulated session covering every new surface:
  - listeners;
  - the management port;
  - TCP endpoints;
  - drain and undrain;
  - learned affinity;
  - shared rate limits;
  - DNS expansion.
- [x] R4.2 An operator who follows `V6_TO_V7_MIGRATION.md` exactly as written, from a v6.0.1 installation,
      including the settings change and the restart.
- [x] R4.3 A ranked findings report at `user-testing/<date>-v7.md`. Fixes are made only with the
      maintainer's approval, and each accepted fix is recorded in the affected item's log.

Log:
- 2026-12-08: R4 report merged (v7-r4 66e7ccc, 3d9dc9a): user-testing/2026-12-08-v7.md, 24 findings (S1 1, S2 2, S3 5, S4 16). Maintainer decisions: fix before release UT-01 (a Settings save writes only the settings it owns; the file's own Origins, Endpoints, TcpEndpoints, BlockedHeaders are written back as they were, and a rename updates references inside them), UT-02 (renamed listener shown Listening with a rename note), UT-03 (Instances table separates HTTP and TCP), UT-04 (Attention lists drained instance, draining origins, validation warnings; header shows Draining), UT-06, UT-07 (404 naming the management port), UT-15 (remove the storage forecast), UT-16 (fail startup on a port taken on another address), UT-18 (FIN on TCP drain), UT-08 to UT-14, UT-17, guide wording UT-M1, M2, M4, M5. UT-05 left as is (health stays healthy while the shared store is down); the maintainer asked that PepperX in memory mode be a supported shared state store alongside Redis (validation running). UT-M3 fixed in the report commit; UT-M6 fixed by R5.1.
- 2026-12-08: UT-18 and UT-16 fixed (v7-r4-net 0ff368d, merged e452ea2): TCP drain and shutdown closes send a FIN and wait for the peer to close (reset after 1 s, `GracefulCloseTimeoutMs`), so clients read end of stream instead of "connection reset"; errors, idle and lifetime limits still reset. Startup checks each HTTP, TCP, and management listener's port on loopback before binding and stops with `ListenerPortInUse` when another process answers.
- 2026-12-08: PepperX Memory mode verified as a shared state store alongside Redis (v7-pepperx-store 62079de, merged): two instances against pepperx-server:v0.2.0, shared limit, learned affinity, TTL, stop and restart with LocalFallback, every RESP command checked. Startup warning for a PepperX `Password` (PepperX does not check it); failure logs name PepperX; opt-in `V7Int_SharedStatePepperX` (`SWITCHBOARD_TEST_PEPPERX`); CACHING.md "Choosing Redis or PepperX for shared state"; compose.redis and compose.pepperx-ram-resp share state. UT-05 (health stays healthy while the store is down) left as is.
- 2026-12-08: found by that run and fixed (10be00d): a SQLite `Filename` in a folder that does not exist stopped startup with SQLite error 14; the driver creates the folder.
- 2026-12-08: R4 API fixes (v7-r4-api ea1c0b6, 6bd2edc; merged): UT-07 a gateway answers 404 naming the management port for unmatched management, OpenAPI, and Swagger paths (400 kept when management is disabled); UT-10 origin and endpoint GET/PUT/DELETE accept the identifier like TCP endpoints (unknown 404; an identifier literally `health` or `enumerate` is shadowed by those routes); UT-09 an expanded origin's health summarizes its instances (`HealthyInstanceCount`, merged history, no parent consecutive counters) and the dashboard health details show healthy instances X of Y; UT-M1, M2, M4, M5 upgrade guide wording.
- 2026-12-08: R4 settings fixes (v7-r4-settings 18ace12, merged): UT-01 a settings save writes only the settings it owns; the file's own Origins, Endpoints, TcpEndpoints, and BlockedHeaders are written back as they were (`SettingsFileComposer`), and a listener rename updates the file's endpoint and TCP endpoint references in the same write (409 `ListenerRenameSettingsFileReference` only without a settings file). A BlockedHeaders change in `PUT /settings` lasts until restart (store blocked headers through `/headers`; the dashboard already does). A settings file already filled by an earlier save is cleaned by hand (CHANGELOG). UT-02 a renamed listener is reported bound with `RenamedFrom`; `GET /listeners/{old}` answers until restart. UT-06 `LogFilename` kept as configured; a doubled value repaired at startup. UT-11 references take `?to=` and return `RenameConflicts` for the form hint. UT-17 `ListenerInfo.KeepAlive`. Tests on SQLite and PostgreSQL. Follow-up: the new strings in 13 locales are machine-written.
- 2026-12-08: R4 UI fixes (v7-r4-ui 8036f11, merged; e8f7a41): UT-03 the Instances table counts HTTP only for requests, errors, and latency, with TCP connections and TCP session p99 in their own columns; UT-04 Overview Attention lists a drained instance, draining origins and addresses, and config validation issues, and the header shows Draining; UT-15 the storage forecast is gone from the dashboard and the startup log (API fields kept), with a measured `LowFreeDisk` warning; UT-08 DNS refresh help when expansion is on; UT-12 attach field labels; UT-13 em dashes; UT-14 one empty state for success rate. All approved R4 fixes are merged; R4.1 to R4.3 done.


### R5. Version and artifacts

Status: Done (2026-12-08) · Depends on: all

Only on the maintainer's instruction (`VERSIONING.md`).

- [x] R5.1 Change 6.0.1 to 7.0.0 in every place v6.0.1 used:
  - `Constants.SoftwareVersion` and the `.csproj`;
  - the dashboard `package.json`, `package-lock.json`, and `version.js`;
  - the Dockerfiles, compose tags, and `sb*.json` OpenAPI versions;
  - the build scripts, the Postman collection, the LoadGenerator user agent, and the documentation.
- [x] R5.2 Full test suite green: `Test.Automated` and the dashboard's `npm test` and `npm run lint`.
- [x] R5.3 `build-all v7.0.0`, then a container smoke test of the server and dashboard images.
- [x] R5.4 Merge `feature/v7.0` to `main`. Tag, create the GitHub release, and publish to NuGet when the
      maintainer asks.

Log:
- 2026-12-07: at the maintainer's request, the `Docker/compose*.yaml` files use the `v7.0.0` image tags, and
  test images `jchristn77/switchboard:v7.0.0` and `switchboard-ui:v7.0.0` are rebuilt from `feature/v7.0`
  periodically. They are pushed **without** `latest`, so `latest` stays v6.0.1 until release. The software
  version inside the images stays 6.0.1 until R5.1.
- 2026-12-08: R5.1 done at the maintainer's instruction (v7-r5-prep eeeb1c3, merged 209aa95). 6.0.1 to 7.0.0 in Constants, Switchboard.Core.csproj, dashboard package.json, package-lock.json (root), version.js, Docker sb*.json OpenAPI versions, Dockerfile comments, run.sh/run.bat, build scripts, Postman, LoadGenerator user agent, README banner, REST_API.md health example, dashboard/README; compose tags already v7.0.0. CHANGELOG v7.0.0 is the Current Version, v6.0.1 under Previous Versions. Verified: banner, /_sb/v1.0/health "7.0.0", /openapi.json info.version, sidebar test, built bundle. Remaining 6.0.1 mentions are history, upgrade and rollback docs, third-party lockfile entries, and recorded fixtures. Open: PackageReleaseNotes needs v7.0.0 notes before NuGet.
- 2026-12-08: R5.2 to R5.4 done; v7.0.0 released. Full suite on 6767de2: SQLite 3297 of 3311 (11 skipped; ExcludePathsAndOff race fixed 7f27768; CacheStale refresh and Drain in-flight passed 3 of 3 alone, load flakes), PostgreSQL all but ExcludePathsAndOff; dashboard 928 tests and lint; unit 1928 of 1928 on b463074. `./build-all.sh v7.0.0` pushed `v7.0.0` and `latest` (server sha256:0be6c532, dashboard sha256:e07a2e06). Smoke test with Docker/sb.json: health and ready 200 on both ports, Docker healthcheck healthy, management API 404 on the gateway port naming port 9000, login and management reads 200, dashboard serves. Tag v7.0.0 on `main` (b463074), merged branches deleted; GitHub release v7.0.0; NuGet SwitchboardApplicationProxy 7.0.0 with symbols. PackageReleaseNotes added (a395469).


## Candidate additions

Items from PepperX's `HA_PLAN.md` that are not yet in v7. To accept one, give it an ID and a section above, and
add it to the [status board](#status-board).

| PepperX | Item | Notes |
|---|---|---|
| E8 | Health from PepperX's cluster view | Partly covered: v6 `HealthCheckRules` can match the health response body. A "node dead in `pepperx_nodes`" check would be new. |
| E11 | S3 virtual-host to path-style rewrite | A host-to-path rewrite rule on the endpoint. |
| | `Location` and absolute URL rewriting in responses | PepperX `HA_PLAN.md` §6 asks whether responses leak node host names. Response `HeaderRules` may already cover `Location`. Verify first. |
| | Listener changes without a restart | Deferred by D13. |
| | UDP proxying | Not needed by PepperX. |

## Where the implementation departs from this plan

Record each departure here as it happens: the item, what the plan said, what was done instead, why, and the
date. Example: `T2.1, 2027-01-20: ProxyProtocol renamed OriginProxyProtocol to avoid a clash with ... (#140)`.

| Item | Date | Planned | Done instead | Why |
|---|---|---|---|---|
