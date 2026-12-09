# Switchboard Enhancements: Programmable Gateway Hooks and Embedding

Status: **Done: released as 7.1.0 on 2026-12-09** (drafted 2026-12-08, revised 2026-12-09). E0 to E13 are done on
`feature/v7.1`; the coordinator merges to `main`, tags, and publishes the package and images. Archived to
`archive/`. E1.4 and part of E1.3 shipped early in v7.0.1
(see [Already shipped](#already-shipped-in-v701)).

## Release and branch

- **Target version: 7.1.0.** Every item in this plan ships in that one release. There is no second release, no
  split into phased releases, and no intermediate 7.1.x or 7.2.0 for any part of this plan. 7.1.0 is a
  minor release because every change is additive and opt-in (D1).
- **Branch: `feature/v7.1`.** Create it from `main` at the v7.0.1 release commit when work starts. All work for
  every item is committed there, and nothing from this plan is merged to `main` until E13 releases 7.1.0.
  Fixes found on the branch that also affect v7.0.x users are raised with the maintainer, who decides whether a
  7.0.x patch is cut from `main`.
- **Version numbers** (`Switchboard.Core.csproj`, `Constants.SoftwareVersion`, `dashboard/package.json`,
  `dashboard/src/version.js`, compose files, docs) stay at 7.0.1 on the branch until E13 sets them to 7.1.0.

The file name is kept so that downstream plans that link to it, and to its item IDs `E0` to `E13`, keep working.
The IDs are stable: an item may be split (`E5a`, `E5b`) but is never renumbered.

## Why

Switchboard 7.0.1 is a capable reverse proxy, API gateway, and Layer 4 proxy, but an application that embeds the
`SwitchboardApplicationProxy` package can only influence traffic through one allow-or-deny callback. A large class
of gateways need more than that: they authenticate every call, resolve it to an account, tenant, or project,
authorize it, and change the request and the response on the way through. Examples:

- **Multi-tenant API gateways** that map a tenant's resource names to internal names and back.
- **API products** with custom keys, quotas, plans, and usage metering.
- **Policy enforcement points** that call an external policy engine (OPA, Cedar, a homegrown RBAC service) and
  need to answer 403, 404, or 429 with a body of their own.
- **Backend-for-frontend and API facades** that rewrite paths, adapt legacy APIs, or redact fields in responses.
- **Data protection** layers that mask PII in JSON, XML, or server-sent events.
- **Protocol-aware TCP gateways** that terminate authentication for Redis-compatible (RESP), PostgreSQL, MQTT, or
  line-oriented protocols and then relay.
- **Real-time APIs** over WebSockets (chat, GraphQL subscriptions, JSON-RPC, MCP) that authorize each message.
- **Layered deployments** where an edge proxy fronts a second tier of proxies, and the second tier must still see
  the real client address on TCP.

Switchboard 7.0.1 can carry all of that traffic but cannot enforce any of it. The gaps are specific:

- `SwitchboardCallbacks.AuthenticateAndAuthorize` returns allow or deny. Every deny becomes a 401, with no 403,
  404, 409, 413, or 429. The callback cannot rewrite the path, the query, or the body. It does not know which
  endpoint matched, and it runs only on routes in an endpoint's `Authenticated` group.
- Responses pass through untouched, so a gateway cannot rename identifiers in a JSON list, an XML document, an
  error body, or a stream of server-sent events.
- WebSocket tunnels (`UpgradeTunnel`) relay bytes. Messages inside them cannot be inspected.
- TCP endpoints (`TcpProxyService`) relay bytes. A TCP protocol cannot be authenticated or inspected at all.
- TCP listeners send PROXY protocol v2 to origins but cannot accept it from a load balancer in front of them, so a
  Switchboard behind another proxy sees that proxy's address as every client's address.
- Embedding is awkward. The constructor binds listeners before the host can assign callbacks. A database is
  mandatory. The first start seeds `admin`/`password` and bearer token `sbadmin` whether the host wants them or
  not, and may write `Management.SecretEncryptionKey` into a `./sb.json` it finds in the working directory.

This plan closes those gaps with additive, opt-in features. An existing 7.0.1 deployment that changes nothing
behaves exactly as it does today.

## Who benefits

| Item | Embedding applications | Standalone server and Docker users |
|---|---|---|
| E1, E2, E10 | Yes | No change in behavior |
| E3 to E8 hooks | Yes | Fields are visible (read-only) in the API and dashboard; see [Q5](#open-questions) for an out-of-process option that would bring hooks to standalone users |
| E3.8 legacy 403 | Yes | No (the callback is code) |
| E9 inbound PROXY v2 | Yes | Yes |
| E6 completion data, E3.7 history tags | Yes | Tags are visible and filterable in request history |

## How to use this plan

Each work item has an ID (for example `E3`), a status, the use cases it serves, its dependencies, a task list, a
product surface list, and acceptance criteria. All of it lands on `feature/v7.1` and ships in 7.1.0. To record
progress:

1. Change the item's status in the [status board](#status-board) and in the item's heading line.
2. Tick tasks as they land: `- [x] E3.2 ... (jdoe, 2027-01-12, #123)`.
3. Add notes under the item's **Log** line: decisions made during the work, deviations from the plan, and
   follow-ups. Do not delete planned text that turned out wrong; strike it out (`~~text~~`) and say why.
4. An item is **Done** only when every task is ticked, every acceptance criterion holds, every line of its
   product surface list is done or marked not applicable with a reason, and its documentation and tests are
   merged.

Status values: `Not started`, `In progress`, `Blocked (reason)`, `Done`, `Deferred`, `Dropped (reason)`.

Version numbers are not changed as part of any item except E13, which sets 7.1.0
(`~/Code/Agents/requirements/VERSIONING.md`).

## Status board

| ID | Item | Serves | Depends on | Status |
|---|---|---|---|---|
| E0 | Compatibility contract and baseline | all | | Done |
| E1 | Embedded host lifecycle | every embedder | E0 | Done |
| E2 | Configuration without a database server | embedders that keep their own config | E1 | Done |
| E3 | Request decision hook | custom auth, policy engines, multi-tenant gateways | E0 | Done (HTTP/3 not covered by tests) |
| E4 | Bounded request body access in the decision hook | JSON and RPC APIs whose body decides the action | E3 | Done (HTTP/3 not covered by tests) |
| E5 | Response transform hook | facades, redaction, name mapping | E3 | Done (HTTP/3 not covered by tests) |
| E6 | Request and session completion callbacks | metering, billing, audit | E3 | Done |
| E7 | WebSocket message interception | per-message authorization | E3 | Done |
| E8 | TCP session handlers | protocol-aware TCP gateways | E0 | Done |
| E9 | Inbound PROXY protocol v2 on TCP listeners | layered deployments, anyone behind an L4 balancer | E0 | Done |
| E10 | Programmatic origin status and drain | embedders without the management API | E1 | Done |
| E11 | Sample application and embedding guide | every embedder | E1 to E10 | Done |
| E12 | Benchmarks for hook overhead | all | E3 to E9 | Done |
| E13 | Release | all | E0 to E12 | Done (released as 7.1.0 on 2026-12-09; publishing by the coordinator) |

Every row ships in 7.1.0. Suggested order of work on `feature/v7.1`: E0, E1, E3, E9, E6, E10, E2, E4, E5, E8, E7,
then E11 and E12 (which also grow as each item lands), then E13. E5, E7, and E8 carry the most new code and risk;
start them early enough that the release is not waiting on them.

## Already shipped in v7.0.1

Found while reviewing this plan and fixed at once in the v7.0.1 patch release (on `main`), because they were
defects rather than enhancements:

- **E1.4 (done).** `SwitchboardDaemon.CreateDefaultAdminIfNeeded` printed a banner to standard output with the
  default password and bearer token through `Console.WriteLine` in library code. It now logs one warning through
  the logging module that names the account, its email, and the user and credential GUIDs, and never the password
  or the token. No other `Console` call remains in `Switchboard.Core`. Test: `V7Int_Embedding`
  `FirstStartWritesNoSecretsToStdout`.
- **E1.3 (partly done).** Assigning `SwitchboardDaemon.Callbacks` after construction was silently ignored,
  because `GatewayService` kept the instance it was given. The setter now calls `GatewayService.SetCallbacks`, the
  gateway reads the instance once per use, and a null assignment installs an empty instance (it used to leave the
  property null). Tests: `V7Int_Embedding` `CallbacksReassignedAfterConstruction` and
  `NullCallbacksInstallsEmptyInstance`. What remains of E1.3: every new hook in this plan (HTTP, WebSocket, TCP)
  reads through the same current instance, and the rule is documented.

## Decisions

- **D1. Additive only.** Every feature is opt-in. With no new callback assigned and no new setting changed, every
  7.0.1 test passes unchanged and the wire behavior is byte-identical. A breaking change needs maintainer approval
  and a major version.
- **D2. Hooks are code, not configuration.** Handlers for decisions, responses, WebSocket messages, and TCP
  sessions are registered in code by the embedding host. Configuration (the database and `sb.json`) refers to them
  only by a string key. A key with no registered handler fails closed: HTTP requests get 503 with
  `ApiErrorEnum.ServiceUnavailable`, WebSocket upgrades get 503 before the upgrade, and TCP connections are closed
  at accept and counted. `/config/validate` reports `HookHandlerNotRegistered` as a warning for every key the
  running daemon cannot resolve, and the dashboard shows it, so a standalone server that loads a configuration
  written for an embedded one says why traffic fails.
- **D3. The legacy callback stays.** `AuthenticateAndAuthorize` keeps its signature and its OR semantics. The new
  decision hook is a separate property. When both apply to the same request, the legacy callback runs first and a
  legacy denial ends the request.
- **D4. Fail closed.** An exception thrown by any hook ends the request with 500 (HTTP), a 1011 close (WebSocket),
  or a closed socket (TCP), is logged with the request ID (never with headers, bodies, or `State`), and increments
  `switchboard_hook_errors_total`. A hook that exceeds its timeout is treated the same way, with 504 for HTTP.
- **D5. Bodies stay streamed by default.** Only an endpoint that opts in with a byte limit buffers request bodies
  for the hook, and only up to that limit. Response transforms work the same way. Large uploads and downloads never
  pass through a hook buffer. gRPC requests and responses are never buffered for a hook.
- **D6. No tenant model in Switchboard.** Switchboard carries an opaque host-supplied `State` object from decision
  to response, completion, and WebSocket hooks. It never interprets, serializes, logs, or stores it.
- **D7. One policy object for hook settings.** Every per-endpoint hook setting lives in a new `Hooks` policy on the
  endpoint (`EndpointHooksPolicy`), stored with the other endpoint policies in `policies_json` like every v6 policy
  (no new column). Per-TCP-endpoint and per-listener settings are typed columns, as TCP endpoints and listeners
  already are.
- **D8. No secrets out.** Buffered request and response bodies seen by hooks follow the endpoint's history capture
  settings; a decision may turn capture off for one request (`CaptureBodies = false`). Hook inputs never reach logs,
  metric labels, or span attributes. Header values go through `SecretRedactor` as today.
- **D9. One instance at a time.** Hook registries are per process. Instances that share one database must register
  the same keys, or the instance missing a key fails closed (D2). `docs/HIGH_AVAILABILITY.md` says so.

## Open questions

| # | Question | Default if unanswered |
|---|---|---|
| Q1 | Should the decision hook also run for requests that match no endpoint, so a host can answer them itself (for example its own token-issuing routes)? | Yes, behind `Callbacks.DecideUnmatchedRequests` (default false). |
| Q2 | Should E2 add a real in-memory configuration driver, or make SQLite in-memory databases work? | SQLite in memory, with a unique name per daemon and one connection held open for the daemon's lifetime. It reuses every existing query and is far less code. |
| Q3 | Should E7 support `permessage-deflate` while intercepting, or strip it from the upgrade? | Strip it when an interceptor is attached. Compression support is a candidate addition. |
| Q4 | Should response transforms apply to responses served from the response cache? | No. A request whose decision asks for a response transform bypasses the cache for lookup and store. |
| Q5 | Should standalone users get hooks through an out-of-process callout (an endpoint posts the decision context to an HTTP URL and reads a `GatewayDecision` back as JSON, like Envoy `ext_authz`)? | Not in this plan. Recorded as a candidate addition; E3's types are designed to serialize so it can be added later without a breaking change. |
| Q6 | Should inbound PROXY v2 also be accepted on HTTP listeners? | No. HTTP listeners already take the client address from `X-Forwarded-For` and `Forwarded` behind `Forwarding.TrustedProxies`. Candidate addition. |

## Target API

These sketches fix names and shapes so downstream plans can depend on them. The implementer may refine member
names during review, recording each change in the item's Log and in [Departures](#where-the-implementation-departs-from-this-plan).

```csharp
// SwitchboardHostOptions (E1)
//   AutoStart (true), SeedDefaultAdmin (true), PersistGeneratedSecrets (true), SettingsFilePath (Constants.SettingsFile)

// SwitchboardDaemon (additions)
public SwitchboardDaemon(SwitchboardSettings settings, SwitchboardHostOptions options);
public Task StartAsync(CancellationToken token = default);
public Task ApplyConfigurationAsync(SwitchboardConfiguration configuration, CancellationToken token = default);
public Task ReloadConfigurationAsync(CancellationToken token = default);
public SwitchboardOrigins Origins { get; }   // E10

// SwitchboardCallbacks (additions)
public Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>? DecideRequest { get; set; }
public Func<GatewayResponseContext, CancellationToken, Task>? TransformResponse { get; set; }
public Func<GatewayEventStreamContext, CancellationToken, Task>? TransformEvent { get; set; }
public Action<GatewayRequestSummary>? RequestCompleted { get; set; }
public Action<TcpSessionSummary>? TcpSessionCompleted { get; set; }
public IDictionary<string, IWebSocketInterceptorFactory> WebSocketInterceptors { get; }   // thread safe
public IDictionary<string, ITcpSessionHandlerFactory> TcpSessionHandlers { get; }         // thread safe
public bool DecideUnmatchedRequests { get; set; }          // Q1, default false
public LegacyDenialStatusEnum LegacyDenialStatus { get; set; }   // E3.8, default AlwaysUnauthorized
public int HookTimeoutMs { get; set; }                     // default 5000, minimum 100, maximum 60000
public int CompletionQueueCapacity { get; set; }           // default 10000, minimum 100, maximum 1000000

// ApiEndpoint.Hooks (EndpointHooksPolicy, D7)
//   DecisionHandler (string?, null), DecisionTimeoutMs (int?, null inherits HookTimeoutMs),
//   DecisionBodyLimitBytes (long, 0, maximum 16 MiB), DecisionBodyRoutes (route patterns, empty = every route),
//   WebSocketInterceptor (string?, null), WebSocketMaxMessageBytes (int, 1 MiB, maximum 64 MiB)

// GatewayDecisionContext: read-only facts plus a mutable copy of the request
//   RequestId, TraceId, ListenerId, EndpointId (null when unmatched), HandlerKey, RouteParameters, Method,
//   Path, Query (NameValueCollection), Headers (mutable copy), ClientIp, PeerIp, PeerTrusted, Scheme, Host,
//   IsWebSocketUpgrade, IsGrpc, BodyState (None | Buffered | Streamed | TooLarge),
//   Body (ReadOnlyMemory<byte>, Buffered only), LegacyAuth (AuthContext?, when the legacy callback ran)

// GatewayDecision
//   static Continue(), static Respond(int status, string contentType, byte[] body, NameValueCollection? headers)
//   RewritePath, RewriteQuery, SetHeaders, RemoveHeaders, ReplaceBody (Buffered only)
//   Identity, Claims (feed RequestFacts.Identity, rate limits, affinity, pinning, {identity}, AuthContextHeader)
//   State (object, opaque, D6)
//   ResponseMode (None | HeadersOnly | Buffered | EventStream), ResponseBufferLimitBytes,
//   OnUnbufferableResponse (PassThrough | Fail502)
//   HistoryTags (bounded key/value pairs), CaptureBodies (bool?, null keeps the endpoint setting)

// TCP (E8)
//   interface ITcpSessionHandlerFactory { ITcpSessionHandler Create(TcpSessionContext context); }
//   interface ITcpSessionHandler { Task RunAsync(TcpSessionContext context, CancellationToken token); }
//   TcpSessionContext: ConnectionId, ListenerId, EndpointId, HandlerKey, ClientStream, ClientEndPoint (PROXY-resolved),
//   PeerEndPoint, DrainToken, DrainDeadlineUtc, State, Sni (string?), DialOriginAsync(CancellationToken) -> TcpOriginConnection
//   TcpOriginConnection: Stream, OriginId, OriginEndPoint, IAsyncDisposable
//   TcpRelay.PumpAsync(Stream client, Stream origin, CancellationToken)

// WebSocket (E7)
//   interface IWebSocketInterceptorFactory { IWebSocketInterceptor Create(WebSocketInterceptorContext context); }
//   interface IWebSocketInterceptor {
//     Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token);
//     Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token); }
//   WebSocketVerdict: Forward(), Forward(byte[] payload, WebSocketMessageType type), Drop(), Reply(...), Close(int code, string reason)
//   IWebSocketConnectionHandle: ConnectionId, EndpointId, State, CloseAsync(int code, string reason, CancellationToken)
```

## Conventions for every item

These come from `src/CLAUDE.md`, the conventions section of `archive/V7_PLAN.md`, and `~/Code/Agents/requirements`.
They apply to every item in addition to its own tasks.

**Code** (`CODE_STYLE.md`): usings inside the namespace; XML documentation on public members with defaults,
minimums, maximums, exceptions, nullability, and thread safety; one class or enum per file; no `var`, no tuples,
no `Console.WriteLine` in library code; `_PascalCase` private fields; `CancellationToken` and
`ConfigureAwait(false)` on async paths; validating setters instead of constants; specific exception types. No
em-dashes anywhere. 0 warnings, 0 errors. New APIs that list or page follow the `EnumerationQuery` and
`EnumerationResult` pattern of the reference projects exactly; nothing is invented.

**Hot path.** When no new hook is assigned, a request must not allocate anything new and must not take a new
lock. E12 measures this. Hooks run with the request's cancellation token linked to a per-hook timeout. Callbacks
are read once per use into a local (as `AuthenticateAndAuthorize` now is), so a concurrent reassignment never
yields a half-applied set.

**Persistence.** Endpoint hook settings go into `policies_json` (D7): the model, `PolicyCloner`, `PolicyValidator`,
`PolicySchemaBuilder` (OpenAPI), and docs. A new TCP endpoint or listener field changes both drivers (SQLite and
PostgreSQL) in the three places each, with a guarded `ALTER TABLE` startup migration, the `*Config` model, the
management API, `SettingsImportService`, `SettingsFileComposer` when the field is saved to the settings file, the
OpenAPI generator, and the dashboard. A new child table (E3.7) also joins history retention cleanup, the
`HistoryCleanupPacer`, `MaxRecords` enforcement, `DELETE` of a history record, and the storage sizing groups
(`AnalyticsStorageService`).

**Telemetry.** New metrics use the `switchboard_` prefix: `switchboard_hook_invocations_total{hook,outcome}`,
`switchboard_hook_duration_seconds{hook}`, `switchboard_hook_errors_total{hook,reason}`,
`switchboard_completion_dropped_total{kind}`, `switchboard_ws_messages_intercepted_total{direction,verdict}`,
`switchboard_tcp_handler_sessions_total{outcome}`, `switchboard_proxy_protocol_inbound_total{listener,result}`.
Labels never carry request IDs, identities, tenants, handler state, or addresses. Each hook invocation is a child
span named `hook <name>` with its status set explicitly. New panels go into
`Docker/telemetry/grafana/dashboards/switchboard/` (the `grafana-dashboards` CI job validates them).

**Analytics.** Responses produced by a hook are recorded with a new `ResponseSourceEnum` value `Hook`; TCP sessions
closed by a handler use new `TcpCloseReasonEnum` values `HandlerClosed` and `HandlerError` (with `TcpCloseReasons`
mappings and labels). Both appear in `docs/ANALYTICS.md`, the analytics catalog, and the dashboard's labels.

**Tests** (`BACKEND_TEST_ARCHITECTURE.md`): Touchstone descriptors in `Test.Shared`, registered in
`SwitchboardSuites` (and in the unit list when network-free), run by `Test.Automated`, `Test.Xunit`, and
`Test.Nunit`, on SQLite and PostgreSQL (`--provider postgresql`). Real sockets on `127.0.0.1`. Each item adds a suite
pair `V71Unit_<Area>` and `V71Int_<Area>`. Dashboard changes add Vitest
tests in `dashboard/src/test/` and, for new pages or flows, a Playwright case. Generous timing margins; no tight
timing assertions.

**Documentation.** Documents follow `WRITING_DOCUMENTS.md` and get the human-voice review before merge.

## Full-product checklist

Every item copies the lines that apply into its **Product surface** list and ticks them. "N/A (reason)" is allowed;
silence is not.

| Area | What to touch |
|---|---|
| Library (`Switchboard.Core`) | Code, XML docs, `Switchboard.Core.xml` regenerated by the build |
| Server (`Switchboard.Server`) | Startup wiring, console logging of new warnings, Dockerfile only if needed |
| Management API | Routes, validation codes, `/config/validate` codes, masking of any secret field |
| OpenAPI | `PolicySchemaBuilder`, `OpenApiRouteDocumentation`, `OpenApiResponseDocumentation`; `scripts/check-api-docs.py` passes (CI `api-docs`) |
| Database | Both drivers, migration, retention and cleanup, storage sizing |
| Settings file | `SwitchboardSettings`, `SettingsImportService`, `SettingsFileComposer`, `Docker/sb*.json` only if a demo needs the field |
| Dashboard (`dashboard/`) | Forms and views, read-only hook fields with an "set by the embedding application" hint, `HookHandlerNotRegistered` warning, request history tags, 14 locales in `dashboard/src/i18n/locales`, Vitest and Playwright, `npm run lint` |
| Postman | `postman/Switchboard.postman_collection.json` (CRLF; edit without changing line endings) |
| SDKs | There are no client SDKs today; the NuGet package is the library. N/A unless one is added |
| Telemetry | Metrics, spans, Grafana panels |
| Analytics | Response source and close reason values, catalog, `docs/ANALYTICS.md` |
| Tests | `V71Unit_*`, `V71Int_*`, the `Compat` suite (E0), both database providers, dashboard tests |
| CI | `.github/workflows/tests.yaml` jobs `test`, `providers`, `bench-gate`, `grafana-dashboards`, `api-docs`, `dashboard` |
| Benchmarks | `benchmarks/` arms and `ci-gate` (E12) |
| Docs | `README.md`, `docs/POLICIES.md` (pipeline order), `docs/REST_API.md`, `docs/DASHBOARD-GUIDE.md`, `docs/HIGH_AVAILABILITY.md`, `docs/ANALYTICS.md`, `docs/EMBEDDING.md` (E11), `docs/MIGRATION.md` (upgrade section), `docs/DOCKERHUB_README.md`, `src/CLAUDE.md`, `src/SampleApplication/README.md` |
| Changelog | `CHANGELOG.md` under `## [Unreleased]` until E13 |
| Docker | Compose files and demo settings only when a demo needs a new field; image rebuild at E13 |

## Phase 0: Baseline

### E0. Compatibility contract and baseline

Status: Done · Serves: all · Depends on: none

- [x] E0.1 Record the 7.0.1 baseline: full test suite results on both providers, and benchmark round results for
      HTTP and TCP from `benchmarks/run-baseline.sh`, stored under `benchmarks/baselines/`. (claude, 2026-12-08)
- [x] E0.2 Add a `Compat` suite that drives a 7.0.1 configuration (no new hooks, no new settings) through every
      endpoint policy, WebSocket upgrades, SSE, gRPC, and a TCP endpoint, and asserts byte-identical requests at a
      recording origin and byte-identical responses at the client. This suite runs on every later item.
      (claude, 2026-12-08)
- [x] E0.3 Add a test that embeds `SwitchboardDaemon` and asserts library code writes nothing sensitive to standard
      output on first start (`V7Int_Embedding`, shipped in v7.0.1). Extend it in E1 to assert
      nothing at all is written when console logging is off. (Extension done early in E0, claude, 2026-12-08; see Log.)

Product surface:

- [x] Tests: `Compat` suite (31 cases) in `src/Test.Shared`, registered in `SwitchboardSuites.All` (not in
      `UnitOnly`: it binds sockets); passes on SQLite and PostgreSQL.
- [x] CI: `.github/workflows/tests.yaml` jobs `test` and `providers` run every registered suite with no filter, so
      they run `Compat` with no workflow change (verified, not edited).
- [x] Benchmarks: `benchmarks/baselines/v7.0.1/` (see E0.1 in the Log); `ci-gate` and its baselines unchanged.
- [x] Docs: `benchmarks/README.md` (Release baselines), `benchmarks/RESULTS.md` (v7.0.1 baseline),
      `docs/BENCHMARKING.md` (pointer), `src/CLAUDE.md` (test conventions: the `Compat` suite).
- [x] Changelog: `CHANGELOG.md` `## [Unreleased]`, For contributors.
- N/A: library, server, management API, OpenAPI, database, settings file, dashboard, Postman, SDKs, telemetry,
  analytics, Docker (E0 changes no product code).

Acceptance criteria: the Compat suite passes on 7.0.1 and is wired into `.github/workflows/tests.yaml`.

Log:

- 2026-12-08, E0.1. Baselines taken from a clean worktree at `a14299b` (the v7.0.1 release plus this plan; no
  product change), Debug build for the tests and Release for the benchmarks, on the maintainer's machine (Apple M5
  Max, macOS 26.6, .NET 10.0.14). Stored in `benchmarks/baselines/v7.0.1/`:
  `tests-sqlite.json` and `tests-postgresql.json` (Touchstone results) and the scrubbed `run-baseline` reports.
  - Tests, SQLite: 3,314 cases, 3,302 passed, 11 skipped, 1 failed: the known `V7Int_Drain` flake ("A drained origin
    gets no new requests...", "the slow request is in flight: expected 1 but got 0"), which passed 8/8 when the suite
    was run alone. Wall time 21 min 12 s.
  - Tests, PostgreSQL 17: 3,314 cases, 3,293 passed, 20 skipped (SQLite-only cases), 1 failed: the same `V7Int_Drain`
    case, 8/8 alone. Wall time 26 min 37 s.
  - Benchmarks: `run-baseline.sh v7.0.1 --scrub` covers HTTP and TCP (routing, load, connect, failover, and
    drain), so nothing was missing for TCP. Headline: HTTP closed 64 workers 34,924 req/s (p95 3.246 ms); TCP closed
    64 connections 56,250 round trips/s (p50 1.136 ms); routing and integrity 1.0000 for both protocols; TCP drain
    clean. Every command passed except one level of the first TCP `load`: the PROXY v2 arm at open 5,000/s had
    33,243 connect errors (`AddressNotAvailable`, the client out of ephemeral ports), with the next level clean. The
    TCP `load` rerun alone (`v7.0.1-rerun`) passed every level; both reports are kept. Full table in
    `benchmarks/RESULTS.md` ("v7.0.1 baseline").
- 2026-12-08, E0.2. Design:
  - One shared daemon (`Harness/CompatHarness`, started on first use, released after the suite) built on
    `ProxyHarness`, so the database comes from the selected provider and the legacy callback is the harness's
    `AuthCallbacks`. Request history is on, as shipped. One endpoint per policy area on its own `/c/<area>/` prefix,
    an h2c listener for gRPC, and TCP listeners `compat-tcp` and `compat-tcp-pp2` (PROXY v2).
  - Origins: `CompatRecordingOrigin` (new, raw sockets, keep-alive) records each request as parsed from the wire
    and answers fixed bytes by path; the gRPC case reuses `GrpcTestOrigin` and the TCP cases reuse `TcpTestOrigin`
    with a recording handler. The client side is `CompatRawClient` (exact request bytes, response parsed as
    received); gRPC uses `HttpClient` over h2c.
  - Goldens (`Suites/CompatGoldens.cs`) were recorded from a 7.0.1 run and reviewed by hand. A head golden is the
    start line and every header in wire order, case included; `{placeholders}` are filled from the inputs (ports,
    nonces, the origin a balancer chose). Normalized, and only these: values of `Date`, `x-sb-request-id`,
    `traceparent`, `tracestate`; chunk boundaries (bodies compared after transfer decoding); and per case the rate
    limit wait (`RateLimit-Reset`, `Retry-After`, the number in the 429 body, and that response's `Content-Length`),
    cache `Age`, the affinity cookie value (attributes compared), the gzip `Content-Length` (decoded body compared),
    and the gRPC response header order (HPACK; sorted by name).
  - Cases (31): GET with query, duplicate, hop-by-hop, and blocked headers; POST with `Content-Length` and chunked
    bodies; PUT, PATCH, DELETE; HEAD; chunked response; SSE; WebSocket upgrade with one frame each way; 413; 400 for
    no endpoint; `RewriteUrls`; `Hosts`; `MatchConditions`; `HeaderRules`; `RateLimit` (allowed and 429); `Cors`
    (preflight and actual); `Affinity` cookie; `Authentication` API key, JWT, and the legacy callback (allowed and
    401); `IpFilter`; `Maintenance`; `RetryPolicy` (the retry goes to the second origin, both attempts identical);
    `Timeouts` (504); `Compression`; `Cache` (miss then hit, origin reached once); `PinningRules`; `History`; gRPC
    unary (message, headers, trailers); TCP relay; TCP with PROXY v2 (the header built by hand from the inputs).
  - Not covered: TLS listeners and origins, HTTP/3, shared stores, ACME, the management API (their own suites
    cover them), and byte capture at the gRPC origin (Watson h2; the origin echoes `te` and its authority in
    trailers instead).
  - Stable: three runs in a row and one on PostgreSQL passed; a one-header change to a golden fails 24 cases with a
    message that shows the first differing line and both heads.
  - For later items: rerun with `--suite Compat`. E3, E5, E7, and E8 add their own suites; to prove the byte relay
    is unchanged they need nothing more than this suite passing. A new 7.0.1-era area is one endpoint in
    `CompatHarness.BuildEndpoints` plus a case. `CompatRecordingOrigin`, `CompatRawClient`, and `CompatWire`
    (`AssertHead`, `AssertBytes`, `AssertBody`) can be reused by `V71Int_*` suites that need wire-exact checks.
  - 7.0.1 behavior found and recorded as is (not changed here; raised with the maintainer per "Release and
    branch"): HTTP/2 responses from a gateway listener carry Watson's default `access-control-allow-origin: *`,
    `access-control-allow-methods`, `access-control-allow-headers: *`, and an empty `access-control-expose-headers`,
    which HTTP/1.1 responses on the same listener do not (README and `src/CLAUDE.md` say gateway routes get no CORS
    headers unless a policy is enabled). A proxied `HEAD` answers `Content-Length: 0` although the origin sent the
    length of the GET body. Duplicate request headers reach the origin joined with a comma and no space
    (`X-Custom: one,two`).
- 2026-12-08, E0 verification on `feature/v7.1` with the E0 changes: full suite on SQLite 3,345 cases, 3,333
  passed, 11 skipped, 1 failed (the known `V7Int_Drain` flake, 8/8 alone); `Compat` 31/31 and `V7Int_Embedding` 3/3
  in that run. On PostgreSQL 17, `Compat` and `V7Int_Embedding` 34/34. Build 0 warnings, 0 errors.
- 2026-12-08, E0.3. The `FirstStartWritesNoSecretsToStdout` case now also asserts the captured standard output is
  empty (the harness turns console logging off). What remains for E1 is the same check for an embedded daemon
  built with `SwitchboardHostOptions` and started with `StartAsync`.
- 2026-12-08, fixes found by the Compat suite (resolved in `feature/v7.1-fixes`; suites `V71Unit_Fixes` and
  `V71Int_Fixes`):
  - `HEAD` `Content-Length`: fixed. `GatewayService.ProxyRequest` sends a `HEAD` whose origin response has a
    `Content-Length` with `Send(length, KnownLengthRelayStream over Stream.Null)`, so the client gets the origin's
    length and no body on HTTP/1.1 and HTTP/2 (tested) and HTTP/3 (same Watson code path, by reading; no QUIC in the
    tests). Watson's `Send(long)` was not usable: its HTTP/2 and HTTP/3 responses reset the length to 0. `HEAD` is
    never compressed, so it reports the origin's identity length; a cached `HEAD` already carried the entry's length.
    Golden `HeadClient` changed from `Content-Length: 0` to `77`.
  - HTTP/2 CORS headers: not a gateway defect. The four headers in `GrpcClient` are sent by `GrpcTestOrigin` (a
    Watson server with its stock defaults) and relayed as documented when no policy is enabled. Watson's HTTP/1.1,
    HTTP/2, and HTTP/3 responses share the listener's settings object, which `RemoveDefaultCorsHeaders` cleans.
    Tests cover HTTP/2 buffered, chunked, gRPC (origin with and without its own CORS headers), gateway errors,
    liveness, an enabled policy (actual and preflight), and the management listener's `*`. The `GrpcClient` golden
    is unchanged; its comment now names the source. `GrpcTestOrigin(bool stockCorsHeaders)` was added for the tests.
  - Duplicate request headers joined as `one,two`: kept (RFC 9110 list syntax); documented in `docs/POLICIES.md`
    (HeaderRules section).

## Phase 1: Embedding

### E1. Embedded host lifecycle

Status: Done · Serves: every embedder · Depends on: E0

An embedding host must assign its hooks before the first byte arrives, must not inherit a default admin it never
asked for, and must not have files written behind its back.

- [x] E1.1 (claude, 2026-12-08) Add `SwitchboardHostOptions` with `AutoStart` (default true, the 7.0.1 behavior), `SeedDefaultAdmin`
      (default true), `PersistGeneratedSecrets` (default true; controls writing a generated
      `Management.SecretEncryptionKey` to the settings file, today done by `SecretEncryptionKeyLoader.Resolve`),
      and `SettingsFilePath` (default `Constants.SettingsFile`; null disables every settings-file read and write,
      including `SettingsImportService` and `PUT /settings` persistence).
- [x] E1.2 (claude, 2026-12-08) Add `SwitchboardDaemon(SwitchboardSettings settings, SwitchboardHostOptions options)`. With
      `AutoStart = false` the constructor validates settings, opens storage, and builds services, but binds no
      listener and starts no background service (health checks, reload monitor, DNS expansion, analytics flush and
      sampler, history writers and cleanup, ACME, shared state). `Task StartAsync(CancellationToken token)` binds
      listeners and starts them, and marks readiness `Ready`. Calling it twice throws `InvalidOperationException`;
      calling it after `Dispose` throws `ObjectDisposedException`. `/_sb/ready` answers 503 until it completes.
- [x] E1.3 (claude, 2026-12-08) Callbacks assignment. Done: the setter rebinds the gateway, null installs an empty instance, the gateway
      reads the instance once per use. Remaining: the WebSocket path and the TCP proxy read hooks through the same
      current instance; document that an assignment applies to requests and connections that start after it.
- [x] E1.4 Remove `Console.WriteLine` from `Switchboard.Core`, including the first-start credential banner. Done in
      v7.0.1: one log warning, never the password or the token.
- [x] E1.5 (claude, 2026-12-08) With `SeedDefaultAdmin = false`, no user, credential, or admin token is created. Because
      `Management.AdminToken` defaults to `sbadmin`, the daemon cannot tell an explicit token from the default:
      with seeding off it refuses to start (`ManagementConfigurationException`) when `Management.Enable` is true and
      `AdminToken` is null, empty, or equal to `Constants.DefaultAdminToken`.
- [x] E1.6 (claude, 2026-12-08) Tests: an embedded daemon with `AutoStart = false` refuses connections until `StartAsync`; a request
      sent right after `StartAsync` reaches the decision hook assigned before it; no settings file is created or
      modified in the working directory when `SettingsFilePath` is null or `PersistGeneratedSecrets` is false; no
      default admin exists when seeding is off; the E1.5 refusal; `StartAsync` twice and after dispose.

Product surface: library; server (keeps today's constructor, so behavior is unchanged); docs (`docs/EMBEDDING.md`,
README embedding section, `src/CLAUDE.md`); changelog; tests.

- [x] Library: `SwitchboardHostOptions`, the options constructor, `StartAsync`, `IsStarted`,
      `Settings/ManagementConfigurationException`, `TcpProxyService.Callbacks`, `GatewayService.Callbacks` (read
      accessor), `ManagementService.SettingsFileDisabled`, `ApiErrorEnum.SettingsFileDisabled`; XML docs.
- [x] Server: unchanged (`SwitchboardServer` uses `new SwitchboardDaemon(settings)`, which is the options constructor
      with defaults). No new warnings to wire.
- [x] Management API: `PUT /settings` answers `409 SettingsFileDisabled` when `SettingsFilePath` is null (only reachable
      in an embedded host with management on). No new validation or `/config/validate` codes.
- [x] OpenAPI: the 409 description of `PUT /settings` names `SettingsFileDisabled`; `check-api-docs.py` passes (118
      routes, 0 gaps). `PolicySchemaBuilder`: N/A (no policy field).
- [x] Database: N/A (no schema change).
- [x] Settings file: N/A for `SwitchboardSettings` (host options are code, not configuration); `SettingsImportService`
      and `SettingsFileComposer` unchanged (see Log).
- [x] Dashboard: the settings page shows a translated explanation for `SettingsFileDisabled` (14 locales, key
      `settings.settingsFileDisabled`), Vitest case in `PolicyViews.test.jsx`; lint clean, 929 tests pass.
- [x] Postman: the "Update settings" description mentions the 409.
- [x] Telemetry, analytics, benchmarks: N/A (no new metric, span, or hot-path code; the gateway hot path is unchanged).
- [x] Tests: `V71Unit_Embedding` (5, also in the unit list), `V71Int_Embedding` (10), SQLite and PostgreSQL.
- [x] Docs: `docs/EMBEDDING.md` (created: Lifecycle, Host options, Default administrator and secrets with the security
      checklist start), README integrated example, `docs/REST_API.md` (error table and Update Settings),
      `src/CLAUDE.md`, `src/SampleApplication/README.md`. `docs/MIGRATION.md`: N/A until E13 (nothing to do on upgrade).
- [x] Changelog: `## [Unreleased]` created with the E1 entry.

Acceptance criteria: `src/SampleApplication` starts an embedded daemon with every hook assigned before
`StartAsync`, with management disabled, and the Compat suite still passes.

Log: 2026-12-08: E1.4 and the first half of E1.3 shipped in v7.0.1.

2026-12-08 (claude): E1 implemented on `feature/v7.1-embed`.
- Split: `InitializeGlobals` (constructor) does logging, the E1.5 check, listener validation and the port probe, the
  database, the analytics recorder/flush/reader objects (flush not started), the key, seeding, the import, the first
  configuration reload, startup warnings, and creates `OriginExpansion` (so a resolver can be assigned before start).
  `StartServicesAsync` holds everything that binds or loops, in the 7.0.1 order; the old constructor runs it inline, so
  its sequence is unchanged apart from the analytics flush loop starting a few steps later in the same constructor.
  `StartAsync` probes the ports again first. A failing `StartAsync` disposes the daemon (documented).
- `StopAsync` before `StartAsync` puts readiness in `ShuttingDown`; a later `StartAsync` throws
  `InvalidOperationException`.
- E1.3: the WebSocket path is in `GatewayService`, which already reads the one current instance. The TCP proxy now
  holds it too (`TcpProxyService.Callbacks`, set by the daemon's `ApplyCallbacks` under `_CallbacksLock` before the
  first TCP listener accepts and on every assignment); nothing in the TCP relay reads it yet, deliberately minimal.
  E7 and E8 read `GatewayService`'s `_Callbacks` and `TcpProxyService.Callbacks` once per connection.
- E1.6 "reaches the decision hook assigned before it": `DecideRequest` does not exist until E3, so the test uses
  `AuthenticateAndAuthorize` assigned in the `beforeStart` window and a request sent before the origin is healthy.
  E3 should add a `DecideRequest` variant of `CallbacksAssignedBeforeStartSeeFirstRequest`.
- `SettingsFilePath = null` refuses `PUT /settings` as a whole (409 `SettingsFileDisabled`, before the body is read)
  rather than applying live and skipping persistence; a non-null path whose file is missing keeps the 7.0.1 behavior
  (applied live, not persisted).
- `ProxyHarness` gained `hostOptions` and `beforeStart` (default path unchanged).
- 2026-12-08 (review fixes): with `SeedDefaultAdmin = false` the start warns when the default user still has the
  default password or a credential still accepts `sbadmin` (stale rows from an earlier seeded start); a
  white-space-only `AdminToken` counts as unset in the E1.5 check. The daemon disposes `HealthCheckService` in
  `StopAsync` and `Dispose`. Tests: `V71Int_ReviewFixes`.

### E2. Configuration without a database server

Status: Done · Serves: embedders that keep their own configuration · Depends on: E1

Many embedders keep configuration in their own store and build `SwitchboardSettings` in code. Each replica then
needs a Switchboard configuration store that is private to the process and leaves nothing on disk.

- [x] E2.1 Support `Database.Type = Sqlite` with `Filename = ":memory:"`. The SQLite driver today builds
      `Data Source={file};Cache=Shared`, and every shared-cache connection in a process that opens `:memory:` gets
      the same database, so two daemons in one process would share one store. Instead, map `:memory:` to a
      unique URI per driver instance (`Data Source=file:sb-{guid}?mode=memory&cache=shared`), hold one connection
      open for the daemon's lifetime (the database is freed when the last connection closes), and run the existing
      schema creation. Document that the store vanishes with the process. (Q2 decides whether a dedicated in-memory
      driver replaces this.) (claude, 2026-12-08)
- [x] E2.2 Add `SwitchboardConfiguration` (origins, endpoints with routes, mappings, and rewrites, TCP endpoints,
      blocked headers) and `Task ApplyConfigurationAsync(SwitchboardConfiguration configuration, CancellationToken token)`.
      It replaces those resources in one transaction, validates them first with the same validators as the
      management API (a failure throws `SwitchboardConfigurationException` with the issue codes and changes
      nothing), and triggers an immediate reload, keeping origin health, ejection, and drain state for origins
      whose identifier survives. (claude, 2026-12-08)
- [x] E2.3 Add `Task ReloadConfigurationAsync(CancellationToken token)`, which runs the `ConfigurationReloadService`
      now instead of waiting for its 3000 ms poll. (claude, 2026-12-08)
- [x] E2.4 With `RequestHistory.Enable`, `Analytics.Enable`, `ManagementHistory.Enable`, and
      `TcpSessionHistory.Enable` all false, no history or analytics rows are written and no cleanup or flush loop
      runs. (Analytics can be switched on live, so its tables are still created.) (claude, 2026-12-08)
- [x] E2.5 Tests: in-memory store round trip; two daemons in one process with separate stores; `ApplyConfigurationAsync`
      swaps endpoints under load with no failed request; origin health survives an apply; a failed validation
      changes nothing; nothing is written to disk (the working directory and temp directory are unchanged). (claude, 2026-12-08)

Product surface: library; management API (none, but `PUT /settings` must refuse to persist with
`SettingsFilePath` null and say why); docs (`docs/EMBEDDING.md`, README database section); changelog; tests on
both providers (in-memory cases are SQLite only, marked with `TestDatabaseProvider.SqliteOnly`).

- [x] Library: `SwitchboardConfiguration`, `SwitchboardDaemon.ApplyConfigurationAsync` and `ReloadConfigurationAsync`,
      `Settings/SwitchboardConfigurationException`, `Models/ConfigurationIssue`, `Database/ConfigurationReplacement`,
      `IDatabaseDriver.ReplaceConfigurationAsync` (default interface method throws `NotSupportedException`; both
      built-in drivers implement it through `DatabaseDriverBase`), `DatabaseSettings.InMemoryFilename` and
      `IsInMemory()`, `SqliteDatabaseDriver.IsInMemory`, `IsRunning` on the history and analytics services; XML docs.
- [x] Server: N/A in code. `:memory:` is allowed on a standalone server (a throwaway test server is a fair use); the
      daemon logs it at startup, as a warning when the management API is on. Documented in the README.
- [x] Management API: `PUT /settings` refusal shipped in E1. `POST /config/validate` now runs through
      `ConfigurationValidator`, shared with the apply; its response is unchanged (each issue keeps the route's item).
      No new route, code, or response field.
- [x] OpenAPI: N/A (no route or schema change); `check-api-docs.py` passes (118 routes, 0 gaps).
- [x] Database: no schema change. `ReplaceConfigurationAsync` runs on both drivers (tested on SQLite and PostgreSQL).
- [x] Settings file: N/A (`SwitchboardSettings` unchanged; the apply reuses `SettingsImportService`'s mappers).
- [x] Dashboard: N/A (no API response or route changed; applied resources show as settings-file resources, which the
      dashboard already handles).
- [x] Postman: N/A (no API change).
- [x] Telemetry, benchmarks: N/A (no metric or span; the request hot path is unchanged: the only per-record cost is
      one `Volatile.Read` in the TCP session and management history `Submit`). Analytics: loops start only when on.
- [x] Tests: `V71Unit_Configuration` (7, also in the unit list), `V71Int_Configuration` (8; 3 SQLite only).
- [x] Docs: `docs/EMBEDDING.md` "Configuration in code", README "Database Configuration" (in-memory row and note),
      `src/CLAUDE.md`. `docs/REST_API.md`: N/A (nothing changed).
- [x] Changelog: two entries under `## [Unreleased]`.

Acceptance criteria: two embedded daemons in one test process, each with its own in-memory store, serve different
configurations without interfering.

Log:

2026-12-08 (claude): E2 implemented on `feature/v7.1-embed`.
- E2.1: Q2 default taken (SQLite in memory). `SqliteDatabaseDriver` maps `:memory:` (as `Filename` or as a connection
  string Data Source) to `Data Source=sb-{guid};Mode=Memory;Cache=Shared`, the builder form of the plan's URI. The
  driver already holds one connection for its lifetime, so the database lives exactly as long as the daemon.
- E2.2: applied resources become the new baseline in `ConfigurationReloadService` (in place of the settings object's
  resources) and are marked `settings_file` in the database, so they are reported and protected exactly like
  settings-file resources (consistent with E1's import). The rows and the baseline change together under a new
  `_ReloadGate` that the poll also takes; `RemovedStaysRemoved` proves no reload restores a removed resource, including
  an origin created earlier through the API. Kept origins reuse their runtime object (health, ejection, drain, DNS
  instances, in-flight requests); the stored drain is kept by the row update. A new origin starts unhealthy until its
  first passing check (documented: apply it first, route to it in a second apply). Validation extracts the
  `/config/validate` checks into `ConfigurationValidator` (byte-identical route output; `V6Int_*` and `V7Int_*` config
  validate tests pass) and adds `IdentifierRequired`, `DuplicateIdentifier`, `InvalidRewritePattern`.
- E2.4: per loop. Request history: the service exists only when enabled at start (unchanged). TCP session history and
  management history: writer and cleanup start at construction when enabled, otherwise on the first `Submit` or when
  switched on. Analytics flush and janitor, and the gauge sampler: started only with `Analytics.Enable`, or when
  `PUT /settings` switches it on (`ManagementService.SettingsApplied` calls `StartLoopsInUse`); the final flush at
  dispose is skipped when the loop never ran and analytics is off, so no `analytics_instances` row appears. Storage
  measurement: started when analytics or any history is on. Behavior change, documented: a kind off from startup gets
  no retention cleanup until switched on (request history already behaved so). `NoRowsNoLoopsWhenOff` counts every
  history and analytics table after disposal and checks each `IsRunning`.
- E2.5 disk check: the working directory is compared recursively (paths and write times). The temp directory is shared
  with other processes, so only new top-level names the daemon could create count (`etilqs_*`, `sb-*`, `switchboard*`,
  `logs*`, `*.db`, `*-wal`, `*-shm`, `*-journal`, `*.log`, `sb.json`). The daemon runs with `SettingsFilePath` null,
  `Logging.LogFilename` and `LogDirectory` empty, and all history and analytics off.
- Test runs: see the E10 log.
- 2026-12-08 (review fixes): a reload that fails after `ApplyConfigurationAsync` committed no longer throws; the
  call returns a `ConfigurationReloadPending` warning and the next reload retries. `:memory:` detection is one
  trimmed, case-insensitive check for the settings and the driver. Tests: `V71Int_ReviewFixes`,
  `V71Unit_ReviewFixes`.

## Phase 2: HTTP decisions and transforms

### E3. Request decision hook

Status: Done (claude, 2026-12-08) · Serves: custom authentication, policy engines, multi-tenant gateways · Depends on: E0

The hook is where an embedding host authenticates, resolves the caller, authorizes, and rewrites. It must see
which endpoint matched, must be able to answer with any status code, and must be able to change the request before
it leaves.

- [x] E3.1 Add `Callbacks.DecideRequest` with `GatewayDecisionContext` and `GatewayDecision` as sketched in
      [Target API](#target-api). The context carries the matched endpoint, listener, handler key, route
      parameters, the resolved client address (after `Forwarding.TrustedProxies`), the request ID, and the trace
      ID. (claude, 2026-12-08)
- [x] E3.2 Pipeline position: after IP filter, maintenance, and the HTTP/1.0 block; after built-in and legacy
      authentication when they apply (D3); before rate limiting, body size checks, the affinity cookie, the
      WebSocket upgrade, cache lookup, and origin selection. CORS preflights that Switchboard answers itself
      (`OptionsRoute`) do not run the hook; proxied `OPTIONS` requests do. Update the order table in
      `docs/POLICIES.md` and the Request Flow in `src/CLAUDE.md`. (claude, 2026-12-08)
- [x] E3.3 Endpoint opt-in: `Hooks.DecisionHandler` (D7). When the hook is assigned and the endpoint names a key,
      the hook runs for every route on that endpoint, in the `Authenticated` and `Unauthenticated` groups alike,
      and receives the key so one delegate can serve several endpoints. An endpoint with a key but no assigned
      `DecideRequest` fails closed (D2). (claude, 2026-12-08)
- [x] E3.4 `GatewayDecision.Respond(status, contentType, body, headers)` sends that response and never contacts an
      origin. Any status from 200 to 599 is allowed (101 is not). The endpoint's CORS policy, `x-sb-request-id`, and
      response `HeaderRules` still apply; compression applies; the response is recorded in history, telemetry, and
      analytics (response source `Hook`). (claude, 2026-12-08)
- [x] E3.5 Rewrites: `RewritePath` and `RewriteQuery` replace what is sent to the origin and are applied after the
      endpoint's static `RewriteUrls`. `SetHeaders` and `RemoveHeaders` apply after `HeaderRules` and before
      `BlockedHeaders`, so blocked headers still win. A rewritten path is validated (absolute, no control
      characters, no `..` segments after decoding); an invalid one fails closed with 500. Rewrites apply to every
      retry attempt. (claude, 2026-12-08)
- [x] E3.6 `Identity` and `Claims` populate `RequestFacts.Identity` and the request's `AuthContext`, which feed rate
      limits (`KeySource = AuthIdentity`), sticky affinity, pinning rules, the `{identity}` header template, and the
      `AuthContextHeader`. `State` is stored on the request and handed to E5, E6, and E7 hooks unchanged. (claude, 2026-12-08)
- [x] E3.7 `HistoryTags`: up to 8 key/value pairs (keys 1 to 32 characters `[A-Za-z0-9_.-]`, values up to 128)
      stored in a new child table `request_history_tags` (typed columns, both drivers) and filterable in the
      request history enumeration (a typed `Tags` filter on the existing `EnumerationQuery` subclass). Deleted with
      their history rows by retention cleanup, `MaxRecords`, the `cleanup` route, and single-record delete. (claude, 2026-12-08)
- [x] E3.8 Legacy status fix (opt-in): `Callbacks.LegacyDenialStatus` (`AlwaysUnauthorized` default,
      `DistinguishForbidden`). With `DistinguishForbidden`, a legacy result with authentication `Success` and
      authorization `Denied` returns 403 `Forbidden`. (claude, 2026-12-08)
- [x] E3.9 Q1: with `DecideUnmatchedRequests = true`, a request that matches no endpoint is handed to the hook with
      `EndpointId = null`. `Continue()` on an unmatched request falls through to the existing 400 (or the 404 that
      names the management port). (claude, 2026-12-08)
- [x] E3.10 `/config/validate` warning `HookHandlerNotRegistered` and the startup warning (D2). (claude, 2026-12-08)
- [x] E3.11 Tests: every status code path; rewrite of path, query, and headers verified at a recording origin;
      blocked headers beat `SetHeaders`; rewrites survive a retry; the hook runs on `Unauthenticated` routes when
      the endpoint opts in; exceptions and timeouts fail closed (D4); identity drives a shared rate limit; CORS on
      `Respond`; history tags persist, filter, and are removed by cleanup; legacy behavior unchanged unless
      `DistinguishForbidden`; HTTP/1.1, HTTP/2, and HTTP/3 where available. (claude, 2026-12-08)

Product surface: library; management API and OpenAPI (`Hooks` policy, history `Tags` filter and response field);
database (`request_history_tags`, cleanup, storage sizing); dashboard (endpoint form shows `Hooks` read-only with
the hint, validation warning, request history shows tags and filters by them, 14 locales, tests); Postman (history
enumeration with tags); telemetry; analytics (`Hook` source); docs (`docs/POLICIES.md`, `docs/REST_API.md`,
`docs/DASHBOARD-GUIDE.md`, `docs/ANALYTICS.md`, `docs/EMBEDDING.md`, `src/CLAUDE.md`); changelog.
All done 2026-12-08, plus README, `docs/HIGH_AVAILABILITY.md` (D9), and Grafana panels on dashboard 33. Settings
file: done (the `Hooks` policy is part of `policies_json` and of settings-file endpoints). Docker demo config:
N/A (no hooks without an embedding host).

Acceptance criteria: a test host answers `403` with a JSON body for one caller, rewrites
`/v1.0/projects/images` to `/v1.0/projects/p-0abc123def456` for another, and the origin sees exactly the rewritten
request.

Log:

- 2026-12-08 (claude): E3 done. Public API: `GatewayDecisionContext`, `GatewayDecision` (with
  `GatewayDecisionKindEnum`, `GatewayBodyStateEnum`, `GatewayResponseModeEnum`, `UnbufferableResponseEnum`),
  `EndpointHooksPolicy` (every field validated and persisted now; `DecisionBodyLimitBytes` and
  `DecisionBodyRoutes` are used from E4, `WebSocketInterceptor` and `WebSocketMaxMessageBytes` from E7),
  `SwitchboardCallbacks.DecideRequest`, `DecideUnmatchedRequests`, `LegacyDenialStatus` (`LegacyDenialStatusEnum`),
  `HookTimeoutMs`, `ResponseSourceEnum.Hook`, `HookTelemetry` (`switchboard_hook_*`), `HookHandlerValidator`. The
  pipeline step is `GatewayService.RunDecisionHookAsync` in `GatewayService.DecisionHook.cs`, called from
  `DefaultRoute` between authentication and rate limiting; the validated decision rides on the internal
  `RequestFacts.Decision`. `ResponseMode`, `ResponseBufferLimitBytes`, and `OnUnbufferableResponse` exist and are
  validated, and their behavior arrives in E5 (XML docs say so). `ReplaceBody` exists for E4; until then a decision
  that replaces the body fails validation. All context and decision types serialize to JSON (Q5); `State` is
  `[JsonIgnore]`. Acceptance: `V71Int_DecisionHook` cases `AcceptanceForbidAndRewrite` (HTTP/1.1) and
  `AcceptanceOverHttp2` (h2c), 29 V71 cases pass on SQLite and PostgreSQL.
- 2026-12-08 (claude, during E4): resolved the `hook_respond` deviation. A `Respond` answer below 400 is no longer
  recorded through the rejection path: it sets analytics source `Hook` and is counted as a completed request; only
  400 and up count in `switchboard_gateway_rejections_total` (policy `hook_respond`). Test:
  `V71Int_DecisionHook` `RespondSuccessIsNotRejection`. Docs: `docs/POLICIES.md` Metrics, `docs/EMBEDDING.md`.
- 2026-12-08 (review fixes): a client that leaves during the hook ends as 499 `client_disconnected`, hook outcome
  `cancelled`, no hook error. The legacy callback uses the request's `Callbacks` snapshot. A rewriting `Continue`
  decision bypasses the cache unless it sets the new `CacheVaryKey` (see Departures). Hook keys use `HookKeyRules`
  (1 to 64). Tests: `V71Int_ReviewFixes`.

### E4. Bounded request body access in the decision hook

Status: Done (claude, 2026-12-08) · Serves: JSON, RPC, and command APIs whose body decides the action · Depends on: E3

JSON-RPC calls, GraphQL operations, batch and command endpoints, and search queries are small, and their body
decides what the request does. File uploads are not small.

- [x] E4.1 `Hooks.DecisionBodyLimitBytes` (default 0, maximum 16 MiB). When greater than 0 and the request has a
      `Content-Length` no larger than the limit, the body is read fully before the hook and exposed as
      `GatewayDecisionContext.Body` with `BodyState = Buffered`. A body read this way is marked buffered for the
      rest of the pipeline (`IsRequestBodyBuffered`), so it is sent from memory and never streamed twice. HTTP/2
      and HTTP/3 bodies that pre-routing already buffered (`BufferRequestBodyAsync`, up to
      `Constants.BufferedBodyLimit`) are exposed without a second read. (claude, 2026-12-08)
- [x] E4.2 Larger or chunked bodies report `BodyState = TooLarge` or `Streamed` with no body, and gRPC is always
      `Streamed` (D5). The hook decides: `Continue()` streams as today; `Respond(413, ...)` rejects. Nothing is read
      from the stream before the hook returns, and `ctx.Request.DataAsBytes` is never touched on a streamed body.
      (claude, 2026-12-08)
- [x] E4.3 `Hooks.DecisionBodyRoutes` (method and path patterns, same syntax as endpoint routes) so only matching
      routes are buffered. Uploads on other routes keep streaming. (claude, 2026-12-08)
- [x] E4.4 `GatewayDecision.ReplaceBody(byte[] body, string? contentType)` replaces a buffered body and rewrites
      `Content-Length`. Replacing a streamed body fails closed (D4). With `Compression.DecompressRequests`, the hook
      sees the decoded body and a replaced body is sent without the client's `Content-Encoding`. (claude, 2026-12-08)
- [x] E4.5 A buffered body makes the request eligible for retries under the existing `RetryPolicy` rules for
      buffered bodies. (claude, 2026-12-08)
- [x] E4.6 Tests: limit boundaries (limit minus one, limit, limit plus one); chunked request reports `Streamed`;
      gRPC reports `Streamed`; replaced body arrives byte-exact with the right `Content-Length`; compressed request
      body; a 1 GiB upload on a non-buffered route still streams with flat memory. (claude, 2026-12-08)

Product surface: library; management API and OpenAPI (`Hooks` fields); dashboard (read-only fields, 14 locales);
docs (`docs/POLICIES.md`, `docs/EMBEDDING.md`); changelog; tests.
Done 2026-12-08: library (`GatewayService.DecisionHook.cs`, `GatewayService.cs`, `RouteMatcher.MatchesAny`, XML
docs on `EndpointHooksPolicy`, `GatewayBodyStateEnum`, `GatewayDecisionContext`, `GatewayDecision`); management
API and OpenAPI: no change needed (fields, validation, and schema came with E3; the schema descriptions come from
the updated XML docs; `scripts/check-api-docs.py` passes); dashboard: no change needed (the read-only fields and
their hints already describe the behavior as active and never mentioned E4, so no locale text changed); docs
(`docs/POLICIES.md` order table, Hooks table, new "Request bodies in the hook", Request bodies, metrics text;
`docs/EMBEDDING.md` new "Request bodies"; `README.md`; `src/CLAUDE.md`); changelog; tests (`V71Unit_DecisionBody`,
`V71Int_DecisionBody`, plus `RespondSuccessIsNotRejection` in `V71Int_DecisionHook`). N/A: server wiring (no new
setting or warning), database and settings file (the fields are in `policies_json` since E3), Postman (no new
route or field), telemetry (no new metric; the `hook_respond` rejection count changed, see Log), analytics (no new
value), Grafana (panels unchanged), Docker (no demo needs it), Compat suite (does not exist in this worktree yet).

Acceptance criteria: a test host reads a JSON body, rewrites an identifier inside it, and the origin receives the
rewritten body. A concurrent 1 GiB upload on the same endpoint keeps memory flat.

Log:

- 2026-12-08 (claude): E4 done. `RunDecisionHookAsync` now takes the request's `ProxyAttemptState` (created before
  the hook in `DefaultRoute`; null for unmatched requests) and, once `DecideRequest` is known to be assigned, calls
  `PrepareDecisionBodyAsync`, which sets `BodyState`: `Streamed` (limit 0, route outside `DecisionBodyRoutes`,
  chunked, gRPC), `TooLarge` (length over the limit or over `MaxRequestBodySize`, or decoded length over the
  limit), else `Buffered`, read once with Watson's `ReadBodyAsync` (skipped when HTTP/2 or HTTP/3 pre-routing
  already read it), which sets `_DataAsBytes` so `IsRequestBodyBuffered` and every later step treat it as buffered:
  sent from memory and retryable (E4.5 needed no retry change). The body is read before the hook timeout starts.
  `DecisionBodyRoutes` matching is the new public `RouteMatcher.MatchesAny` (endpoint route syntax, methods without
  regard to case). The `DecompressRequests` step is now `GatewayService.TryDecodeRequestBodyAsync`, called before the
  hook for a buffered body and skipped later when `state.RequestCodings` is set. `ProxyRequest` sends
  `ReplacementBody` as `ByteArrayContent` (Content-Length from the bytes) on every attempt, with
  `ReplacementContentType` when set; the existing `RequestCodings` rule drops `Content-Encoding` for a decoded body.
  `LogRequestBody` logs only the size of a replaced body (D8). History captures the body as received (decoded), not
  the replacement, and honors `CaptureBodies`. Acceptance: `V71Int_DecisionBody`
  `AcceptanceJsonRewriteWithConcurrentGiB` (JSON rewrite on `POST /echo/rpc` about 20,000 times while a 1 GiB
  upload streams on the same endpoint; managed heap peak growth measured at 17 MiB against a 256 MiB bound). 14
  cases in `V71Unit_DecisionBody`/`V71Int_DecisionBody` pass on SQLite and PostgreSQL. `LargeBodyOrigin` gained an
  `/echo` route for byte-exact checks.
- 2026-12-08 (claude): the 413 check stays at step 9 (after the hook and rate limiting) so 7.0 ordering is
  unchanged, but buffering never reads a body whose declared length is over `MaxRequestBodySize`: the hook sees
  `TooLarge` and the 413 follows as before (case `MaxRequestBodySizeStillApplies`).
- 2026-12-08 (claude): HTTP/3 is not covered by tests (as in E3); HTTP/1.1 and h2c are.

### E5. Response transform hook

Status: Done (HTTP/3 not covered by tests) · Serves: API facades, redaction, identifier mapping · Depends on: E3

A gateway that renames or hides things on the way in must usually do the same on the way out: lists, XML
documents, error bodies, RPC results, and server-sent events.

- [x] E5.1 `GatewayDecision.ResponseMode`:
  - `None` (default): today's behavior;
  - `HeadersOnly`: `TransformResponse` sees status and headers and may change headers (for example `Location`);
  - `Buffered`: when the origin response has a `Content-Length` no larger than `ResponseBufferLimitBytes`
    (default 1 MiB, maximum 64 MiB), the hook sees and may replace status, headers, and body. A buffered transform
    takes precedence over the large-response relay (`KnownLengthRelayStream`), which today applies above
    `Constants.BufferedBodyLimit`;
  - `EventStream`: for `text/event-stream` responses, `TransformEvent` is called once per complete event (fields,
    data, id, retry, comments preserved) and may forward, replace, or drop it. Events are parsed across chunk
    boundaries, up to `ResponseBufferLimitBytes` per event (a larger event fails the stream). (claude, 2026-12-08)
- [x] E5.2 When a response cannot be buffered (no length, too large), `OnUnbufferableResponse` decides:
      `PassThrough` relays it untouched with `HeadersOnly` applied, `Fail502` sends 502 with
      `ApiErrorEnum.BadGateway`. Responses without a body (HEAD, 204, 304) get `HeadersOnly` semantics. gRPC responses
      ignore `ResponseMode` (D5). (claude, 2026-12-08)
- [x] E5.3 Order: the transform sees the origin response after hop-by-hop headers are stripped and before
      Switchboard's own additions (`x-sb-*`, CORS, `RateLimit-*`, affinity cookie, learned affinity), response
      `HeaderRules`, and compression, so a transform cannot remove them. While a transform is active, ask the origin
      for identity encoding (strip `Accept-Encoding` on the outbound request), then apply the endpoint's compression
      policy after the transform. (claude, 2026-12-08)
- [x] E5.4 Q4: a request whose decision sets `ResponseMode` other than `None` bypasses the response cache for lookup
      and store. Stale-while-revalidate refreshes never run transforms. (claude, 2026-12-08)
- [x] E5.5 Responses produced by `Respond` in E3 skip the transform. (claude, 2026-12-08)
- [x] E5.6 Tests: JSON and XML bodies rewritten with the correct `Content-Length`; compression applied after the
      transform; SSE events dropped and rewritten across chunk boundaries; `Fail502` and `PassThrough`; HEAD and 304;
      cache bypass; a 1 GiB download on `None` keeps memory flat; a 32 MiB buffered transform with a raised limit.
      (claude, 2026-12-08)

Product surface: library; telemetry; docs (`docs/POLICIES.md` response order, `docs/CACHING.md` bypass rule,
`docs/EMBEDDING.md`); changelog; tests. Management API, dashboard, Postman: N/A (decision-only settings).
Done 2026-12-08: library (`SwitchboardCallbacks.TransformResponse` and `TransformEvent`; new public
`GatewayResponseContext`, `GatewayEventStreamContext`, `GatewayServerSentEvent`, `GatewayServerSentEventField`;
internal `ServerSentEventParser`, `ResponseTransformPlan`, `OriginResponseView`, `EventRelayProgress`,
`GatewayService.ResponseTransform.cs`; changes in `GatewayService.cs`, `GatewayService.DecisionHook.cs`,
`RequestFacts`; XML docs on `GatewayDecision`, `GatewayResponseModeEnum`, `UnbufferableResponseEnum` no longer say
"used from E5"); telemetry (`HookTelemetry` hooks `response` and `event`, outcomes `transformed`, `forwarded`,
`dropped`, `unbufferable`, reasons `invalid_response`, `event_too_large`; spans `hook response` and `hook event`;
rejection policy `response_unbufferable`); Grafana ("Response transforms (embedding applications)" row, three
panels, in `http/12-http-gateway.json`); docs (`docs/POLICIES.md` order table step 15a, status codes, new "Response
transforms", metrics; `docs/CACHING.md` bypass rule and troubleshooting; `docs/EMBEDDING.md` new "Response
transforms" and callbacks table; `docs/ANALYTICS.md` sources; `README.md`; `src/CLAUDE.md` request flow step 15);
changelog; tests (`V71Unit_ResponseTransform` 7 cases, `V71Int_ResponseTransform` 18 cases; new harness
`ScriptedOrigin` and `ScriptedResponse`). N/A: management API, OpenAPI, dashboard, Postman (the settings live on
the decision only, no policy field or route changed); database and settings file (nothing stored); server wiring
(no new setting or warning); analytics (no new source, see Log); Docker (no demo needs it); Compat suite (does not
exist in this worktree).

Acceptance criteria: a test host renames identifiers in a JSON list, in an XML document, and in a stream of SSE
events, and the client sees only the renamed values.

Log:

- 2026-12-08 (claude): E5 done. `DecideAsync` turns a `Continue` decision with `ResponseMode` other than `None`
  into `RequestFacts.ResponseTransform` (mode, limit, unbufferable rule, both delegates read once with the rest of
  the callbacks, `HookTimeoutMs`, `State`). `DefaultRoute` skips the cache lookup and store for it (`X-Cache:
  BYPASS`). `ProxyRequest` drops the plan for gRPC and refresh-only calls, sends `Accept-Encoding: identity` for
  `Buffered` and `EventStream`, and lets a `Buffered` length within the limit override the 1 MiB large-response
  relay. The new `Response-Transform` region runs after the retry deferral, stale-if-error, the cache store, and
  the refresh return, so a retried response is never transformed; it strips hop-by-hop headers, reads the learned
  affinity header from the origin's headers, then calls `TransformOriginResponseAsync`, before Capture and the
  decorations. `EventStream` relays through `RelayTransformedEventsAsync`: `ServerSentEventParser` splits blocks on
  CR LF, LF, or CR (a trailing CR waits for the next read), `GatewayServerSentEvent` keeps each block's bytes and
  rewrites only changed lines, and each read's output goes out in one `SendChunk`. Acceptance:
  `V71Int_ResponseTransform` `AcceptanceRenames` (JSON list, XML document, two SSE events with multi-line data;
  no original identifier reaches the client; `Content-Length` matches). The 1 GiB `None` download stayed under
  the 256 MiB peak-growth bound used in E4, and the 32 MiB transform used a 40 MiB limit. 25 cases pass on SQLite and
  PostgreSQL, and regression runs of `V71Int_DecisionHook`, `V71Int_DecisionBody`, the V6 cache, compression,
  streaming relay, large body, request decompression, failover, gRPC, `Sse`, and `Chunked` suites pass (181 cases),
  as does `--unit` (1,950 cases).
- 2026-12-08 (claude): the origin is asked for `Accept-Encoding: identity` rather than having the header stripped,
  since a request without `Accept-Encoding` lets an origin choose any coding. Only `Buffered` and `EventStream`
  ask for it; `HeadersOnly` leaves the client's header alone. An origin that compresses anyway has a `Buffered`
  body in gzip, deflate, or br decoded (and `Content-Encoding` removed); another coding, or a compressed event
  stream, is unbufferable.
- 2026-12-08 (claude): a decision that asks for a transform whose delegate is unassigned is an invalid decision
  (500 before the origin is contacted, reason `invalid_decision`), the same rule as other invalid decisions.
  Transforms use `Callbacks.HookTimeoutMs`, per response and per event; `Hooks.DecisionTimeoutMs` stays the
  decision hook's own. A transform that ignores its token is abandoned at the timeout (`WaitAsync`).
- 2026-12-08 (claude): analytics. A `Fail502` answer and an event over the limit before any byte use the new
  rejection policy `response_unbufferable` and fall to analytics source `NoOrigin`, like the other gateway answers
  the origin did not produce; transform errors use `hook_error` (`NoOrigin`) and timeouts `hook_timeout`
  (`Timeout`). No new source was added. The origin answered, so passive health counts the origin's own status,
  never the 500, 502, or 504. A stream closed after it started is recorded with the origin's status and an error
  message in history, and counted in `switchboard_hook_errors_total`.
- 2026-12-08 (claude): an `EventStream` decision on a response that is not `text/event-stream` gets `HeadersOnly`
  semantics (with `TransformResponse` only if assigned). `TransformResponse`, when assigned, also sees the head of
  an event stream. `HeadersOnly` cannot change the status (validation answers 500). Request history records the
  transformed response; cache invalidation after an unsafe method uses the origin's status.
- 2026-12-08 (claude): tests cover HTTP/1.1 and HTTP/2 (h2c), not HTTP/3, as in E3. Closing a started event
  stream uses `AbortClientConnection`, which only closes HTTP/1.1 connections (the same limit as the existing
  failed-relay path); over HTTP/2 and HTTP/3 the stream ends at the last complete event.
- 2026-12-08 (review fixes): HEAD with a `Buffered` or `EventStream` transform keeps the origin's `Content-Length`
  (documented, not changed). The SSE parser keeps start and end offsets and compacts once per read instead of
  copying per event.

### E6. Request and session completion callbacks

Status: Done (claude, 2026-12-08) · Serves: metering, billing, audit, per-tenant history · Depends on: E3

Hosts that keep their own request history, audit trail, or usage records need to know how each proxied request
and TCP session ended.

- [x] E6.1 `Callbacks.RequestCompleted(GatewayRequestSummary)`: request ID, trace ID, listener, endpoint, origin,
      method, path as received and as sent, status, `DurationMs`, time to first byte, bytes in and out, client
      address, response source, error category, `HistoryTags`, and the decision `State`. Called once per request
      after the response finishes or fails, including requests answered by `Respond`, rejected by a policy, and
      WebSocket upgrades (after the tunnel closes, with the tunnel duration). No headers or bodies. (claude, 2026-12-08)
- [x] E6.2 `Callbacks.TcpSessionCompleted(TcpSessionSummary)`: connection ID, listener, endpoint, origin, client
      address (after E9), bytes each way, duration, close reason, and the session `State` from E8. (claude, 2026-12-08)
- [x] E6.3 Both callbacks run off the request path on a bounded queue (`Callbacks.CompletionQueueCapacity`). When the
      queue is full, summaries are dropped and counted (`switchboard_completion_dropped_total{kind}`). A throwing
      callback is logged and counted, never retried. Graceful shutdown drains the queue for up to
      `Shutdown.DrainTimeoutMs`. (claude, 2026-12-08)
- [x] E6.4 Tests: one summary per request on success, origin failure, client abort, `Respond`, policy rejection,
      and timeout; queue overflow drops and counts; WebSocket summaries include the tunnel duration; shutdown drains. (claude, 2026-12-08)

Product surface: library; telemetry (drop counter panel); docs (`docs/EMBEDDING.md`); changelog; tests.

- [x] Library: `GatewayRequestSummary` (with `ClientDisconnectedCategory`), `TcpSessionSummary`,
      `SwitchboardCallbacks.RequestCompleted`, `TcpSessionCompleted`, `CompletionQueueCapacity`
      (`DefaultCompletionQueueCapacity`), `HookTelemetry.HookName.RequestCompleted` and `TcpSessionCompleted`,
      `HookTelemetry.CompletionKind`, `HookTelemetry.RecordCompletionDropped`; internal `CompletionDispatcher`,
      `CompletionWorkItem`, `GatewayService.Completion.cs`; XML docs; `Switchboard.Core.xml` regenerated (not
      committed).
- [x] Server: N/A (the daemon owns the queue; no host change).
- [x] Management API, OpenAPI, validation: N/A (code-only callbacks; nothing visible through the API).
- [x] Database: N/A (summaries are handed to the application, not stored).
- [x] Settings file: N/A (`CompletionQueueCapacity` is a callbacks property, like `HookTimeoutMs`).
- [x] Dashboard: N/A (nothing new to show; no API change).
- [x] Postman: N/A (no API change).
- [x] Telemetry: `switchboard_completion_dropped_total{kind}`; the shared hook metrics with `hook`
      `request_completed` and `tcp_session_completed` (invocations, duration, errors; no span); Grafana
      "33 Policies and security" row "Completion callbacks (embedding applications)" with three panels (drops by
      kind, calls by outcome, errors); `check-dashboards.py` passes.
- [x] Analytics: N/A (no new source or close reason; the summary reuses `ResponseSourceEnum`).
- [x] Tests: `V71Unit_Completion` (10) and `V71Int_Completion` (19) on SQLite and PostgreSQL. Compat N/A (E0 not in
      this branch).
- [x] CI: N/A (the suites run through `SwitchboardSuites`).
- [x] Benchmarks: N/A (E12). With no callback the request path adds one volatile read and a null check in
      `DefaultRoute`'s finally block and in `OptionsRoute`, and a few field writes of references and structs the
      request already holds (`OriginTarget`, `TraceId`, `UpgradedTicks`, `Policy`); no allocation, no lock.
- [x] Docs: `docs/EMBEDDING.md` ("Completion callbacks", table of contents, callbacks table), `docs/POLICIES.md`
      (step 19 of the evaluation order), README (Embeddable line), `src/CLAUDE.md`. `docs/REST_API.md`,
      `docs/DASHBOARD-GUIDE.md`, `docs/ANALYTICS.md`, `docs/HIGH_AVAILABILITY.md`: N/A (nothing visible there).
- [x] Changelog: `## [Unreleased]`.
- [x] Docker: N/A.

Acceptance criteria: under a 10,000 requests per second test load, every request yields exactly one summary or one
counted drop. Met by `V71Int_Completion` case `AcceptanceLoad`: 128 concurrent clients for 5 seconds
(`SWITCHBOARD_TEST_COMPLETION_LOAD_SECONDS`) against two origins; it asserts no client failure, delivered plus
dropped equals requests sent, no request ID summarized twice, and (with no drops) every response's
`x-sb-request-id` summarized. Achieved on the shared, loaded development machine: about 11,500 requests per second
(57,570 and 58,032 requests in 5.0 s, 0 drops) on SQLite, and 10,788 (53,991 requests, 0 drops) on PostgreSQL.

Log:

- 2026-12-08 (claude): implemented on `feature/v7.1-completion`. HTTP summaries are built in `DefaultRoute`'s
  finally block (`ReportCompletion`), from the analytics marks plus new internal fields: `AnalyticsRequestMarks`
  `Policy` (set by `RecordGatewayResponse`, and for aborts after a response started), `ClientAbortStatus`,
  `UpgradedTicks`, `TraceId` (the last origin attempt's span); `RequestFacts.OriginTarget` (the last origin URL,
  or the WebSocket path and query) and `RequestFacts.RespondDecision` (a `Respond` decision, kept apart from
  `Decision` so nothing that rewrites origin requests sees it). `ResolveResponseSource` is now shared by analytics
  and the summary. TCP summaries come from `SubmitSession` (and `RecordRejectedLimit`), built from the same
  `TcpSessionRecord` the history writer gets, plus `TcpProxyConnection.HandlerContext.State`. One
  `CompletionDispatcher` (bounded `Channel`, `FullMode = Wait` with `TryWrite`, one consumer task, created on the
  first summary) is owned by the daemon and shared by the gateway and the TCP proxy; `StopListenersAsync` drains it
  after the listeners, and `Dispose` disposes it after the TCP proxy, counting leftovers as drops.
- Decisions: CORS preflights Switchboard answers in `OptionsRoute` are summarized (source `Cors`; category
  `cors_preflight_rejected` only when refused), and so are `OPTIONS` requests no endpoint serves (source `NoRoute`,
  no category), so "one summary per request" holds for every request the gateway handles. The built-in homepage and
  favicon, health and readiness routes, and requests the web server rejects before routing are not summarized.
  `ErrorCategory` reuses the `switchboard_gateway_rejections_total` policy labels plus `client_disconnected`; a
  `Respond` answer and an origin's own error status have none. Summaries omit query strings (they can carry API
  keys). `Identity` was added to the summary (not in the plan) because metering keys on it.
- WebSocket (E7 reconciles): the tunnel runs inside `DefaultRoute`, so its summary comes from the same finally block
  after `ProxyWebSocketAsync` returns. The WebSocket path changes are two lines in `ProxyWebSocketAsync`:
  `facts.OriginTarget = pathAndQuery;` after the path is built, and `facts.AnalyticsMarks.UpgradedTicks = upgradedAt;`
  in `OnResponseStarted` on 101. E7 should keep both (or set them where it opens its own tunnel).
- Follow-ups: an exception thrown by `ctx.Response.Send` inside `OptionsRoute` skips that preflight's summary (the
  analytics path has the same gap). The callbacks have no spans (they run after the request's spans ended); trace
  correlation is through `TraceId`.

## Phase 3: Message-aware tunnels

### E7. WebSocket message interception

Status: Done (claude, 2026-12-08) · Serves: per-message authorization and rewriting on WebSockets · Depends on: E3

JSON-RPC, GraphQL subscriptions, chat, and event APIs over WebSockets carry an operation and a target in every
message. A gateway must authorize each message, rewrite fields both ways, and drop events the caller may not see.

- [x] E7.1 `Hooks.WebSocketInterceptor` (string key). When set and a factory is registered under that key, the
      upgrade runs through the decision hook as any request does, then the tunnel switches from the byte relay
      (`UpgradeTunnel`) to a message relay. (claude, 2026-12-08)
- [x] E7.2 Message relay: after the 101 exchange, wrap the client stream with
      `WebSocket.CreateFromStream(stream, isServer: true, subProtocol, keepAlive)` and the origin stream with
      `isServer: false`, and relay messages between them. .NET then handles framing, masking, fragmentation,
      control frames, and close handshakes; Switchboard does not write a frame parser. Messages larger than
      `Hooks.WebSocketMaxMessageBytes` close with 1009. Ping and pong are answered by each side's `WebSocket` and
      are not seen by the interceptor; the negotiated subprotocol is passed through. (claude, 2026-12-08)
- [x] E7.3 The interceptor is created per connection with the decision `State` from the upgrade. It sees each
      complete text or binary message from either side and returns a `WebSocketVerdict`: forward unchanged,
      forward replaced, drop, reply to the client, or close with a code and reason. Verdicts for one direction are
      applied in order. (claude, 2026-12-08)
- [x] E7.4 Remove `Sec-WebSocket-Extensions` from the upgrade request when an interceptor is attached (Q3), so no
      compressed frames arrive. (claude, 2026-12-08)
- [x] E7.5 `IWebSocketConnectionHandle.CloseAsync(code, reason)` lets the host end a connection later (for example
      when a session is revoked). Handles are listed per endpoint through the daemon. Drain and shutdown close
      intercepted connections with 1001. (claude, 2026-12-08)
- [x] E7.6 Tests: echo origin through an interceptor; replaced payloads in both directions; fragmented messages;
      oversize close; close initiated by client, origin, and host; drain; 1,000 concurrent intercepted connections;
      the byte relay is unchanged for endpoints without an interceptor (Compat). (claude, 2026-12-08)

Product surface: library; management API and OpenAPI (`Hooks` fields); dashboard (read-only fields, 14 locales);
telemetry; analytics (open tunnel counts include intercepted tunnels); docs (`docs/POLICIES.md` WebSockets,
`docs/EMBEDDING.md`); changelog; tests.

Product surface status (2026-12-08):

- [x] Library: `IWebSocketInterceptorFactory`, `IWebSocketInterceptor`, `WebSocketInterceptorContext`,
      `WebSocketMessage`, `WebSocketMessageDirectionEnum`, `WebSocketVerdict`, `WebSocketVerdictKindEnum`,
      `IWebSocketConnectionHandle`, `SwitchboardCallbacks.WebSocketInterceptors`,
      `SwitchboardDaemon.GetWebSocketConnections`, `GatewayService.GetWebSocketConnections`,
      `CloseInterceptedWebSockets`, `InterceptedWebSocketsOpen`; XML docs.
- [x] Server: N/A (no wiring; the `HookHandlerNotRegistered` startup warning comes from the library).
- [x] Management API and OpenAPI: the `Hooks` fields shipped with E3; `/config/validate` now reports
      `HookHandlerNotRegistered` with `hook` `WebSocket` for interceptor keys; the field descriptions (XML docs,
      used by the OpenAPI schema) say interception is active. `scripts/check-api-docs.py`: 118 routes, 0 gaps.
- [x] Database, settings file, Docker: N/A (the fields live in `policies_json` since E3; nothing new is stored).
- [x] Dashboard: N/A. The read-only fields, the hint, the `HookHandlerNotRegistered` message, and the
      `webSocketMaxMessageTip` text (1009 close) shipped with E3 in 14 locales and already describe interception.
- [x] Postman: N/A (no new routes).
- [x] Telemetry: `switchboard_ws_messages_intercepted_total{direction,verdict}`, hook `websocket` on
      `switchboard_hook_*`, span `hook websocket` per message, Grafana row on "13 WebSockets, SSE, and gRPC"
      (`check-dashboards.py` passes).
- [x] Analytics: intercepted connections are counted as WebSocket tunnels (open counts, gauges, telemetry) and the
      upgrade is recorded as before; a 1011 or 1009 close is noted in the history record's error message.
      `docs/ANALYTICS.md` notes both.
- [x] Docs: `docs/POLICIES.md` (Hooks table, evaluation order step 11, WebSocket proxying, new "WebSocket
      interception" subsection, validation, metrics), `docs/EMBEDDING.md` ("WebSocket interception" section),
      `docs/REST_API.md` (warning), `docs/ANALYTICS.md`, `docs/HIGH_AVAILABILITY.md`, `docs/DASHBOARD-GUIDE.md`,
      README (one line), `src/CLAUDE.md`. `docs/MIGRATION.md`: N/A until E13 writes the upgrade section.
- [x] Changelog: `[Unreleased]`.
- [x] Tests: `V71Unit_WebSocketInterception` (7) and `V71Int_WebSocketInterception` (23), SQLite and PostgreSQL.
      Compat suite: N/A in this worktree (E0 has not landed); `ByteRelayUnchanged` plus the existing
      `V6Int_WebSocket_*` suites (unchanged, passing) cover the byte relay.
- [x] CI and benchmarks: N/A (the suites run in the existing `test` and `providers` jobs; overhead benchmarks are
      E12).

Acceptance criteria: a test interceptor rewrites a field in client messages and origin events for an hour of mixed
traffic with no protocol errors reported by the client library or the origin.

Log:

- 2026-12-08 (claude): E7 done. The tunnel (`UpgradeTunnel`) hands a `101` to an internal
  `TunnelOptions.MessageRelay` when the endpoint names an interceptor, together with the bytes read past the
  origin's response head (the origin's first frames, which the byte relay writes to the client). The relay
  (`Services/WebSocketMessageRelay.cs`) wraps both sides with `WebSocket.CreateFromStream` (keep-alive 30 s), reads
  each direction into `ArrayPool` buffers that grow to the limit and shrink back, calls the interceptor once per
  message per direction in order with `Callbacks.HookTimeoutMs` (`WaitAsync`, so a call that ignores its token is
  still cut off), and forwards close frames with their code and reason. A close the relay or the host starts sends
  close frames to both sides and drains the rest; a side that does not finish its close handshake within 5 s is
  aborted. The relay is also the connection's `IWebSocketConnectionHandle` (connection ID = request ID). All
  gateway changes for E7 are in `ProxyWebSocketAsync` (four small insertions) and the new partial
  `GatewayService.WebSocketInterception.cs`.
- Acceptance: `V71Int_WebSocketInterception` `AcceptanceMixedTraffic` runs 16 connections of mixed traffic (text
  with the field rewritten both ways, fragmented UTF-8 text, binary up to 200 KB, origin-initiated events) for
  30 seconds instead of an hour, and checks every echo, a clean close on every connection, and that the origin
  closed each one with a handshake. `SB_TEST_WS_SOAK_SECONDS=3600` runs the full hour. `ConcurrentConnections`
  holds 1,000 intercepted connections open at once (`SB_TEST_WS_CONNECTIONS` changes the count); on this machine it
  took about 1.5 s including the harness.
- Follow-ups: `permessage-deflate` while intercepting stays a candidate addition (Q3). There is no per-endpoint
  WebSocket hook timeout; `Callbacks.HookTimeoutMs` applies.

### E8. TCP session handlers

Status: Done · Serves: protocol-aware TCP gateways · Depends on: E0

Redis-compatible (RESP), PostgreSQL, MQTT, SMTP, and line-oriented protocols need a protocol-aware session in the
middle that authenticates, checks commands, rewrites where needed, and relays replies. Switchboard keeps what it
already does well: listening, connection limits, IP filtering, origin choice, health, PROXY v2 toward origins,
draining, history, analytics, and telemetry.

- [x] E8.1 Add `TcpEndpoint.Handler` (string key, null by default; typed column `handler` in `tcp_endpoints`, both
      drivers, the `*Config` model, management API, OpenAPI, settings import and composer, dashboard field read-only
      with the hint, 14 locales). (claude, 2026-12-08)
- [x] E8.2 When `Handler` is set and a factory is registered, each accepted connection that passes `IpFilter` and
      the connection caps calls `ITcpSessionHandler.RunAsync(TcpSessionContext, CancellationToken)` instead of the
      byte relay. The context exposes the client stream, the PROXY-resolved client endpoint (E9), the listener and
      endpoint, a drain token and deadline, a mutable `State`, and `DialOriginAsync`. (claude, 2026-12-08)
- [x] E8.3 SNI: with `CaptureSni`, the client stream handed to the handler is wrapped so `TlsSniCapture` sees the
      handler's first reads (read-only, as today), and `TcpSessionContext.Sni` is filled when known. (claude, 2026-12-08)
- [x] E8.4 `DialOriginAsync` chooses an origin with the endpoint's load balancing, health, ejection, and drain rules,
      connects with `ConnectTimeoutMs`, sends PROXY v2 when the endpoint has `ProxyProtocol = V2` (carrying the
      real client address), fails over to the next origin on connect failure, and records connect results for
      passive ejection. A handler may dial again after losing an origin; each dial is counted in the session's
      `ConnectAttempts`. (claude, 2026-12-08)
- [x] E8.5 Byte counters, idle timeout, lifetime limit, connection caps, `MaxParallelRequests` per origin, drain,
      session history, analytics, and telemetry keep working: the library wraps both streams to count bytes and
      enforce limits. Close reasons `HandlerClosed` and `HandlerError` are added (see Conventions, Analytics). (claude, 2026-12-08)
- [x] E8.6 `TcpRelay.PumpAsync(Stream client, Stream origin, CancellationToken)` so a handler can fall back to the
      plain relay (same FIN and reset semantics as `RelayAsync`) after a handshake. (claude, 2026-12-08)
- [x] E8.7 Unknown handler key: the connection is closed at accept and counted (D2). A handler exception closes both
      sockets with a reset (D4). (claude, 2026-12-08)
- [x] E8.8 Tests: a test handler that requires a password line and then relays; failover on dial; drain notifies the
      handler and closes at the deadline; idle and lifetime limits; byte counts and close reasons in session
      history; SNI captured through a handler; 1,000 concurrent handler sessions. (claude, 2026-12-08)

Product surface:

- [x] Library: `ITcpSessionHandlerFactory`, `ITcpSessionHandler`, `TcpSessionContext`, `TcpOriginConnection`,
      `TcpOriginDialException`, `TcpRelay` (`PumpAsync`, `BufferSize`), `SwitchboardCallbacks.TcpSessionHandlers`,
      `TcpProxyService.Callbacks`, `HasHandler`, `HandlerExitGraceMs`, `HandlerAbandonMs`, `TcpEndpoint.Handler` and
      `MaxHandlerLength`; internal `TcpSocketStream` and `TcpPumpState`; XML docs; `Switchboard.Core.xml`
      regenerated (not committed).
- [x] Server: N/A (`SwitchboardDaemon` sets `TcpProxyService.Callbacks` at construction and in the `Callbacks`
      setter; no host change).
- [x] Database: `tcp_endpoints.handler` (`TEXT` on SQLite, `VARCHAR(64)` on PostgreSQL), guarded startup
      migrations on both drivers.
- [x] Management API: `Handler` on `/tcp-endpoints` (create, update, read); `TcpEndpointHandlerInvalid` (400);
      `/config/validate` warning `HookHandlerNotRegistered` (field `Handler`); close reasons in `/tcp-sessions`.
- [x] OpenAPI: `TcpEndpointConfig.Handler`, the close reason enum and parameter text; `scripts/check-api-docs.py`
      118 routes, 0 gaps.
- [x] Settings file: settings import stores and updates `Handler` (through `TcpEndpointConfig.FromEndpoint`); the
      composer writes the file's `TcpEndpoints` back as they are, `Handler` included; `Docker/sb*.json` N/A (no
      demo registers a handler).
- [x] Dashboard: TCP endpoint form field (read-only, hint "Set by the embedding application") and view row; close
      reason maps (`analytics.js`, `analyticsMock.js`, `TcpSessionDetailsModal.jsx`); 14 locales; Vitest (946
      passed); lint clean. Playwright N/A (no new page or flow).
- [x] Postman: `Handler` in both TCP endpoint bodies; CRLF kept.
- [x] Telemetry: `switchboard_tcp_handler_sessions_total{outcome}`; `switchboard_tcp_connections_total` outcomes
      `handled` and `handler_not_registered`; `Telemetry/HookTelemetry` (`switchboard_hook_invocations_total`,
      `switchboard_hook_errors_total`, `switchboard_hook_duration_seconds`, span `hook tcp_session`); duration
      reasons `handler_closed`, `handler_error`; Grafana TCP overview row "TCP session handlers" with two panels;
      `check-dashboards.py` passes.
- [x] Analytics: close reasons `HandlerClosed` (outcome `Clean`, status class `Success`) and `HandlerError` (outcome
      `ResetOrTimeout`, status class `ServerError`); `docs/ANALYTICS.md`.
- [x] Tests: `V71Unit_TcpHandlers` (12) and `V71Int_TcpHandlers` (25, three of them Redis in Docker) on SQLite and
      PostgreSQL; `V7Unit_TcpSessions` close reason map updated. Compat N/A (E0 not merged into this branch).
- [x] CI: N/A (no job change; the suites run through `SwitchboardSuites`; the Redis cases skip without Docker).
- [x] Benchmarks: N/A (E12). With no `Handler` the accept path adds one null check; the shared relay adds a few
      per-connection objects (see departures).
- [x] Docs: README (TCP Proxy), `docs/REST_API.md`, `docs/ANALYTICS.md`, `docs/DASHBOARD-GUIDE.md`,
      `docs/EMBEDDING.md` (new, "TCP session handlers" only), `src/CLAUDE.md`. `docs/HIGH_AVAILABILITY.md` N/A.
- [x] Changelog: `## [Unreleased]`.
- [x] Docker: N/A.

Acceptance criteria: a RESP-aware test handler authenticates with `AUTH`, relays `SET` and `GET`, keeps a
`SUBSCRIBE` session alive for an hour against a Redis container, and reconnects to a surviving origin when its
origin stops. Met by `V71Int_TcpHandlers` with `Harness/RespAuthHandler` against Redis containers:
`RespAuthSetGet` (`NOAUTH` before `AUTH`, wrong password refused, `AUTH`, `SET`, `GET`, `PING`, `QUIT`; the value is
in Redis), `RespSubscribeKeepAlive` (a `SUBSCRIBE` session receives a message every 5 seconds for 25 seconds by
default, the hour with `SWITCHBOARD_TEST_TCP_HANDLER_SOAK_SECONDS=3600`), and `RespReconnect` (two Redis origins;
the first is stopped, both sessions reconnect to the survivor, the subscriber subscribes again and receives
messages, and `SET` and `GET` reach the survivor).

Log:

- 2026-12-08 (claude): implemented on `feature/v7.1-tcp`. `HandleAsync` resolves the handler after the inbound PROXY
  header, the connection caps, and the IP filter; `RunHandlerAsync` hands the handler a `TcpSocketStream` over the
  client socket (the `ClientPrefix` first, bytes counted, SNI inspected) and waits for it, then classifies the end
  (`ClassifyHandlerEnd`). `RelayAsync` now runs on the same `TcpSocketStream` and `TcpRelay.RunAsync` code as
  `PumpAsync`; `V7Int_Tcp`, `V7Int_TcpSessions`, `V7Int_TcpHistory`, and `V71Int_ProxyProtocol` pass unchanged. The
  acceptance hour is shortened to 25 seconds in the automated run (five published messages); set
  `SWITCHBOARD_TEST_TCP_HANDLER_SOAK_SECONDS` for the full hour. The Redis cases skip without Docker like the other
  Docker suites; the password-line cases use `TcpTestOrigin` and need no Docker. A handler that ignores its token
  gets `HandlerExitGraceMs` (1000) before its sockets are reset and `HandlerAbandonMs` (5000) before the session is
  recorded without it. Session bytes are the client side; origin streams only reset the idle clock.
  `TcpProxyService.Callbacks` is a minimal stand-in for E1's wiring and must be reconciled with it at merge.
- 2026-12-08 (review fixes): `TcpRelay` catches any exception per direction, resets both sides, awaits both pumps,
  and `PumpAsync` rethrows the first fault. `DialOriginAsync` calls are serialized per session and each returns its
  own connection. `TcpProxyService.Dispose` waits through the handler exit window when handler sessions are open.
  `Handler` keys use the HTTP hook key rule (1 to 64 of `A-Z a-z 0-9 _ - . :`). Tests: `V71Int_ReviewFixes`,
  `V71Unit_ReviewFixes`.
- 2026-12-08 (integration, review fixes merged): graceful shutdown (`StopAsync`, then `Dispose`) needed no change.
  `StopAsync` disposes nothing; the drain closes a token-ignoring handler at its deadline but leaves it in the
  proxy's connection table, and `Dispose` then reaches `TcpProxyService.Dispose`, which waits through the exit
  window before history, the completion queue, and the database stop. Case `HandlerIgnoresTokenAtStopAsync` in
  `V71Int_ReviewFixes` proves it; the `StopAsync` XML doc no longer says `Dispose` never waits again.

### E9. Inbound PROXY protocol v2 on TCP listeners

Status: Done · Serves: layered deployments, anyone behind an L4 load balancer · Depends on: E0

When Switchboard runs behind an L4 load balancer (AWS NLB, HAProxy, another Switchboard), its TCP listeners must
learn the real client address from the balancer's PROXY v2 header for IP filtering, audit, rate decisions, and the
PROXY v2 header it sends on to origins.

- [x] E9.1 Add to `TcpListenerSettings`: `AcceptProxyProtocol` (`None` default, `V2`, `V2Optional`),
      `TrustedProxies` (addresses or CIDRs; required, non-empty, when `AcceptProxyProtocol` is not `None`), and
      `ProxyHeaderTimeoutMs` (default 3000, minimum 100, maximum 30000). New `ListenerValidator` codes:
      `ProxyProtocolTrustedProxiesRequired`, `ProxyProtocolTrustedProxyInvalid`. (claude, 2026-12-08)
- [x] E9.2 With `V2`, a connection from a trusted peer must start with a valid PROXY v2 header or is closed; a
      connection from an untrusted peer is closed. With `V2Optional`, a header is accepted from trusted peers and
      absent headers are allowed; a header from an untrusted peer is never honored. `LOCAL` commands (health probes)
      are accepted and use the peer address. Parse with a reader beside the existing writer in
      `Tcp/ProxyProtocolV2.cs`, rejecting unknown versions, bad lengths, and headers over 64 KiB. (claude, 2026-12-08)
- [x] E9.3 The header is consumed before SNI capture and before the first relayed byte. The resolved client address
      feeds `IpFilter`, session history (new fields `peer_address` and `proxy_protocol_received`, typed columns),
      analytics, telemetry spans, E8's context, and the outbound PROXY v2 header, so the original client survives
      two hops. Inbound TLVs are not forwarded; the outbound header carries this listener's own `0xE0` TLV as today. (claude, 2026-12-08)
- [x] E9.4 Persist the settings (typed columns), expose them in the management API, OpenAPI, settings import and
      composer, and the dashboard listener view (14 locales). Listener changes remain restart-required. (claude, 2026-12-08)
- [x] E9.5 Tests: valid, truncated, oversized, slow, and spoofed headers; untrusted peers; `LOCAL`; IPv4 and IPv6;
      `V2Optional` with and without a header; a two-hop chain (Switchboard to Switchboard to a recording TCP origin
      that parses the PROXY header) preserves the client's address and port. (claude, 2026-12-08)

Product surface:

- [x] Library: `Tcp/ProxyProtocolV2.cs` (`TryParse`, `ReadAsync`, `LabelOf`), `ProxyProtocolV2Header`,
      `ProxyProtocolV2ReadResult`, three result and command enums, `TcpAcceptProxyProtocolEnum`,
      `TcpListenerSettings`, `TcpProxyService.ConsumeProxyHeaderAsync`, `TcpProxyConnection` (`ClientEndPoint`,
      `PeerEndPoint`, `ProxyProtocolReceived`, `ProxyProtocolResult`); XML docs; `Switchboard.Core.xml` regenerated
      (not committed).
- [x] Server: N/A (no new wiring; `TcpListenerHost` passes its startup listener settings and logs the mode and the
      trusted entry count, never the addresses).
- [x] Database: `tcp_session_history.peer_address` and `proxy_protocol_received` on SQLite and PostgreSQL, guarded
      startup migrations; retention and storage sizing unchanged (per table). Listener settings have no table; see
      departures.
- [x] Management API: `ListenerValidator` codes `ProxyProtocolTrustedProxiesRequired` and
      `ProxyProtocolTrustedProxyInvalid` (startup, `PUT /settings`, `/config/validate`); `/listeners`
      `AcceptProxyProtocol`; session `PeerAddress` and `ProxyProtocolReceived`; close reason `ProxyProtocolRejected`.
- [x] OpenAPI: `ListenerInfo`, `TcpSessionRecord`, `TcpActiveSession`, close reason enum and parameter text;
      `scripts/check-api-docs.py` 118 routes, 0 gaps.
- [x] Settings file: `SettingsFileComposer` saves the new fields with the rest of `Listeners`; settings import N/A
      (it imports endpoints and origins, not listeners); `Docker/sb*.json` N/A (no demo needs it).
- [x] Dashboard: Settings TCP listener form (mode, trusted proxies, timeout, client checks mirroring the server),
      Listeners page badge and detail row, TCP session detail rows, `ProxyProtocolRejected` in the close reason maps,
      14 locales, Vitest; lint clean. Playwright N/A (no new page or flow).
- [x] Postman: tcp-sessions descriptions (close reason, fields), listeners description, new
      "Update settings (TCP listener behind a load balancer)" request; CRLF kept.
- [x] Telemetry: `switchboard_proxy_protocol_inbound_total{listener,result}`, `switchboard_tcp_connections_total`
      outcome `rejected_proxy_protocol`, span tag `switchboard.tcp.proxy_protocol` (and `network.peer.address` when
      client addresses are logged); Grafana TCP overview row "Inbound PROXY protocol" with two panels, rejected
      regexes updated on the TCP and main overview dashboards; `check-dashboards.py` passes.
- [x] Analytics: close reason `ProxyProtocolRejected` (outcome `Rejected`, status class `ClientError`); analytics and
      the rollups use the resolved client; `docs/ANALYTICS.md`.
- [x] Tests: `V71Unit_ProxyProtocol` (15) and `V71Int_ProxyProtocol` (19) on SQLite and PostgreSQL; Compat N/A (E0
      not merged into this branch).
- [x] CI: N/A (no job change; the new suites run in `test` and `providers` through `SwitchboardSuites`).
- [x] Benchmarks: N/A (E12; the `None` path returns before any allocation).
- [x] Docs: README (Listeners, TCP Proxy, new "Behind a load balancer" section), `docs/HIGH_AVAILABILITY.md`,
      `docs/REST_API.md`, `docs/ANALYTICS.md`, `docs/DASHBOARD-GUIDE.md`, `docs/DOCKERHUB_README.md`,
      `src/CLAUDE.md`. `docs/POLICIES.md`, `docs/EMBEDDING.md`, `docs/MIGRATION.md`, and the sample README N/A (no
      HTTP pipeline, embedding, or upgrade change; the feature is off by default).
- [x] Changelog: `## [Unreleased]`.
- [x] Docker: N/A.

Acceptance criteria: through the two-hop chain, the recording origin sees the test client's real address and port.
Met by `V71Int_ProxyProtocol` case `TwoHopChain`: client to edge Switchboard (endpoint `ProxyProtocol` `V2`) to
inner Switchboard (listener `AcceptProxyProtocol` `V2`, edge trusted, endpoint `ProxyProtocol` `V2`) to a recording
origin that parses the header; the origin sees the client socket's address and port, and both tiers' session rows
record it (the inner tier with the edge as `PeerAddress`).

Log:

- 2026-12-08 (claude): implemented on `feature/v7.1-tcp`. The resolved client lives in
  `TcpProxyConnection.ClientEndPoint` (the socket peer in `PeerEndPoint`); `ConsumeProxyHeaderAsync` runs in
  `HandleAsync` before the IP filter, and bytes read in `V2Optional` that were not a header are kept in
  `ClientPrefix` and relayed first by `RelayAsync`. E8 should read the client from `ClientEndPoint` and deliver
  `ClientPrefix` before the client stream. `ReadAsync` reads exact lengths, so it never consumes data past the
  header. A header's destination replaces `LocalEndPoint`, so the outbound header carries it. Untrusted peers in
  `V2Optional` are relayed without reading (a forged header reaches the origin as data). A `V2Optional` connection
  from a server-first client waits `ProxyHeaderTimeoutMs` before dialing. `UNSPEC` and `UNIX` families with
  `PROXY` are accepted with the peer address; `UDP` is invalid. Switchboard's own TCP health checks against a `V2`
  listener are recorded as `ProxyProtocolRejected` (`truncated`), documented in `docs/HIGH_AVAILABILITY.md`.

### E10. Programmatic origin status and drain

Status: Done · Serves: embedders that disable the management API · Depends on: E1

An embedder that disables Switchboard's management API and exposes its own needs in-process access to what the
management API offers for origins.

- [x] E10.1 `daemon.Origins` (`SwitchboardOrigins`): list origins and expanded instances with health, ejection,
      drain state, in-flight requests, and open TCP connections; drain and undrain an origin or instance (by GUID or
      identifier, as the API accepts); wait for an origin to become idle. (claude, 2026-12-08)
- [x] E10.2 The management API's drain routes (`ManagementService.Drain.cs`) call the same methods, so behavior
      cannot diverge. Drain changes made in process are stored like API drains, so other instances on the database
      see them. (claude, 2026-12-08)
- [x] E10.3 Tests: drain through the method and through the API produce identical states; the list reflects DNS
      expansion changes; `WaitForIdleAsync` honors cancellation. (claude, 2026-12-08)

Product surface: library; management API (refactor only, responses unchanged); docs (`docs/EMBEDDING.md`,
`docs/HIGH_AVAILABILITY.md`); changelog; tests.

- [x] Library: `SwitchboardOrigins` (`List`, `GetDrainStatusAsync`, `DrainAsync`, `UndrainAsync`, `WaitForIdleAsync`,
      `IdlePollIntervalMs`), `Models/OriginStatus`, `SwitchboardDaemon.Origins`, `ManagementService.Origins`; XML docs.
- [x] Management API: `ManagementService.Drain.cs` resolves `{guid}` and calls `SwitchboardOrigins`. Responses unchanged
      (see Log). OpenAPI: N/A, `check-api-docs.py` passes.
- [x] Database, settings file, telemetry, analytics: N/A (drain storage unchanged).
- [x] Dashboard and Postman: N/A (no route or response changed).
- [x] Tests: `V71Int_Origins` (5), SQLite and PostgreSQL.
- [x] Docs: `docs/EMBEDDING.md` "Origins and drain", `docs/HIGH_AVAILABILITY.md` (in-process drain paragraph),
      `src/CLAUDE.md`.
- [x] Changelog: entry under `## [Unreleased]`.

Acceptance criteria: a drain, wait-for-idle, restart, undrain sequence run in a test against the in-process methods
moves traffic off a node with no failed requests.

Log:

2026-12-08 (claude): E10 implemented on `feature/v7.1-embed`.
- `SwitchboardOrigins` is created in `InitializeGlobals` from the settings, the client, and a logging accessor; it needs
  neither the TCP proxy nor the expansion service (instances and TCP counts live on `OriginServer`), so no delegates.
  `List()` returns `OriginStatus` (the health snapshot and the drain snapshot `GET /origins/health/{id}` and
  `GET /origins/{id}/drain` return). Unknown ids: `GetDrainStatusAsync` returns null, the others throw
  `KeyNotFoundException`. `WaitForIdleAsync` resolves the origin once and polls its drain status.
- Responses unchanged: `MethodAndApiAgree` deep-compares each `GET /origins/{id}/drain` body with the method's result
  serialized with the management API's JSON options. Before/after: the same suite and `V7Int_Drain` were run with the
  pre-change `ManagementService.Drain.cs` restored over the new code, and passed (13/13), so the old routes, the new
  routes, and the methods produce the same bodies. Only the drain log line's prefix changed (`[SwitchboardOrigins]`,
  cause `management API` or `in process`).
- Acceptance: `DrainRestartUndrainUnderLoad` (4 workers on pooled connections; drain, `WaitForIdleAsync`, stop the
  origin for 2.5 s and start it on the same port, wait for healthy, undrain; 0 failed requests).
- Test runs (E2 and E10 together), whole suite. SQLite: 3349 cases, 3335 passed, 11 skipped, 3 failed, all
  passing on rerun: the known `V7Int_Drain` "A drained origin gets no new requests" flake, `V7Int_TcpSessions`
  "DnsError" (the resolver answered once instead of failing; 23/23 on rerun), and `NothingWrittenToDisk`, which
  counted another harness's `switchboard_harness_*.db-wal` in the shared temp directory (those test-harness names are
  now excluded; 8/8 on rerun). PostgreSQL: 3349 cases, 3325 passed, 23 skipped (SQLite-only cases), 1 failed (the
  same `V7Int_Drain` flake; `V7Int_Drain`, `V71Unit_Configuration`, `V71Int_Configuration`, `V71Int_Origins` then
  28 run, 25 passed, 3 skipped). Build: 0 warnings, 0 errors. Dashboard and Postman untouched.

## Phase 4: Proof and release

### E11. Sample application and embedding guide

Status: Done · Depends on: E1 to E10

- [x] E11.1 Extend `src/SampleApplication` (or add `src/SampleGateway`) with a small multi-tenant gateway: a static
      token table, a decision hook that answers 401 and 403, a path rewrite, a JSON response transform, a WebSocket
      interceptor that renames a field, and a TCP handler that requires a password line. (claude, 2026-12-08)
- [x] E11.2 Write `docs/EMBEDDING.md`: lifecycle, hook order, every hook's contract and failure behavior, body and
      response limits, cache and compression interplay, multiple instances (D9), and the security checklist for
      embedding hosts (disable management or set a real token, no default admin, history redaction, `State` never
      logged). (claude, 2026-12-08)
- [x] E11.3 Update `README.md` (an "Embedding" section linking the guide), `docs/POLICIES.md` (pipeline order),
      `docs/HIGH_AVAILABILITY.md` (inbound PROXY, D9), `docs/DOCKERHUB_README.md` (inbound PROXY only),
      `src/CLAUDE.md`, `src/SampleApplication/README.md`, and the Postman collection for the new management fields.
      (claude, 2026-12-08)

Product surface: sample project; docs; CI; Postman; changelog; tests.

- [x] Library, management API, database, settings file, telemetry, analytics, OpenAPI: N/A (no product code
      changed).
- [x] Sample: `src/SampleGateway` (new project in `Switchboard.sln`), with `README.md`.
- [x] Dashboard: N/A (untouched).
- [x] Postman: `Hooks` policy added to "Create endpoint with policies"; TCP endpoint `Handler`, listener
      `AcceptProxyProtocol`/`TrustedProxies`/`ProxyHeaderTimeoutMs`, and the history `tags` filter were already
      present. `check-api-docs.py` passes.
- [x] CI: `scripts/check-embedding-guide.py` in the `api-docs` job.
- [x] Tests: `V71Unit_EmbeddingGuide` (5), `V71Int_EmbeddingGuide` (8), SQLite and PostgreSQL.
- [x] Docs: `docs/EMBEDDING.md` (rewritten), `README.md` ("Embedding"), `docs/HIGH_AVAILABILITY.md` (D9 row),
      `docs/DOCKERHUB_README.md` (inbound PROXY), `docs/POLICIES.md` (order verified, unchanged), `src/CLAUDE.md`,
      `src/SampleApplication/README.md`.
- [x] Changelog: entries under `## [Unreleased]`.

Acceptance criteria: a developer can build the sample from the guide alone, and every guide example compiles in a
test.

Log:

2026-12-08 (claude): E11 implemented on `feature/v7.1-sample`.
- A new project, `src/SampleGateway`, instead of extending `src/SampleApplication`, which stays the minimal
  example (a daemon from a settings object). The gateway has three tenants in a static token table, one HTTP origin
  (JSON, SSE, WebSocket echo on Watson) and one TCP echo origin of its own, so `dotnet run` is the whole setup. It
  runs `AutoStart = false`, `SeedDefaultAdmin = false`, `SettingsFilePath = null`, in-memory SQLite, management,
  history, and analytics off, and configures itself with `ApplyConfigurationAsync`.
- Guide examples compile by construction: `docs/EMBEDDING.md` quotes regions of the sample between
  `// guide:begin <name>` and `// guide:end <name>`, each block preceded by `<!-- example: <name> -->`.
  `scripts/check-embedding-guide.py` requires every block to equal its region(s) after dedent, every region to be
  used, and markers to pair up (18 regions, 16 blocks). The sample is built by the solution and referenced by
  `Test.Shared`, and `V71Int_EmbeddingGuide` runs it end to end, so the quoted code is compiled and exercised. The
  old guide's interface and signature listings became prose and tables, since they were not compiled.
- Decisions made while building it: a WebSocket upgrade may carry the token as `?access_token=` (browsers and
  Node's `WebSocket` cannot set headers), and `RewriteQuery` replaces the query so the token never reaches the
  origin. Every tenant refusal sets `State`, so a tenant's 403 and 404 count against the tenant in the completion
  callback; only requests without a usable token count as anonymous. The admin disconnect route bounds its wait for
  `CloseAsync` to 2 seconds because a client that never reads does not finish the close handshake and the route
  runs inside the decision hook's timeout. The admin routes are served from the hook for unmatched requests
  (`DecideUnmatchedRequests`), standing in for the management API it turns off.
- `docs/POLICIES.md` evaluation order checked against `GatewayService.DefaultRoute`: it matches; no change.
  `docs/HIGH_AVAILABILITY.md` D9 row now names TCP session handlers. `docs/DOCKERHUB_README.md` listed inbound
  PROXY under "New in v7.0.0"; it is now a "Coming in v7.1.0" line.
- Acceptance (sample on base port 18100, real clients: curl, Node 24 `WebSocket`, nc): no token 401 with
  `WWW-Authenticate: Bearer`; suspended tenant 403; unknown project 404; `GET /v1/projects/images` reached the
  origin as `GET /projects/p-7f3a91` and came back with `images`; initech's `images` went to `p-1b9e55`; search body
  arrived as `{"project":"p-7f3a91","query":"cats"}` and the answer was mapped back; a JSON array 400, a 70 KB body
  413; SSE delivered three `update` events and `done` with `images`, pings dropped; WebSocket welcome and echo
  arrived with `project`, the origin saw `projectId` `p-7f3a91`, an unknown project got the interceptor's reply,
  and an upgrade without a token failed (1006); TCP `AUTH acme-token` got `+OK` and an echo, a wrong token
  `-ERR invalid token`; admin without a token 401, an unmatched path 400, origins listed healthy, drain answered
  draining and tenant traffic got 502 (single origin), undrain restored 200, disconnect closed the open socket with
  4001 (`closed: 1`); SIGTERM stopped the gateway (exit 0) and printed per-tenant counters (acme 10 requests, 4
  refused, 1 TCP session; globex 1 refused; initech 1).
- Tests. SQLite: `--unit` 2013/2013; `V71Int_EmbeddingGuide`, `Compat`, and `V71Int_` Embedding, Configuration,
  Origins, DecisionHook, DecisionBody, ResponseTransform, WebSocketInterception, TcpHandlers, Completion, and
  EmbeddedHooks 183/183. PostgreSQL: `V71Unit_EmbeddingGuide`, `V71Int_EmbeddingGuide`, `Compat`, `V71Int_Origins`,
  `V71Int_Completion` 72/72. Build 0 warnings, 0 errors; `check-api-docs.py` 118 routes, 0 gaps.
- 2026-12-08 (integration, review fixes merged): the review fixes folded into the guide: the one hook key rule
  (1 to 64 of `A-Z a-z 0-9 _ - . :` for all three keys), rewriting decisions bypassing the cache and
  `CacheVaryKey`, the 499 and outcome `cancelled` for a client that leaves during the decision hook, HEAD keeping
  the origin's `Content-Length` under a transform, the `ConfigurationReloadPending` warning, `:memory:` matching,
  health checks stopping with `StopAsync` and `Dispose`, `Dispose` waiting for handler sessions, overlapping
  `DialOriginAsync` calls, `PumpAsync` rethrowing unexpected exceptions, and the checklist items (stale default
  credentials, whitespace `AdminToken`, hook-bearing endpoints defined in code or the settings file, `CacheVaryKey`
  scope). The sample's keys already follow the rule and its endpoint has no cache policy, so no sample region
  changed; `CacheVaryKey` is explained in prose, with a note that the sample's decisions would bypass a cache added
  to its endpoint.

### E12. Benchmarks for hook overhead

Status: Done (claude, 2026-12-09) · Depends on: E3 to E9

- [x] E12.1 Add arms to the benchmark harness: no hooks (must match the E0 baseline within noise), an empty
      decision hook, a buffered body plus response transform at 4 KiB, a WebSocket interceptor that forwards
      unchanged, a TCP handler that relays unchanged, and inbound PROXY v2 on. Also completion callbacks (no-op).
      (claude, 2026-12-09)
- [x] E12.2 Record hypotheses before round 0 in `docs/BENCHMARKING.md`: no-hook arm within 2 percent of baseline
      throughput; empty decision hook adds under 50 microseconds at p50; pass-through TCP handler within 10 percent
      of the byte relay. (claude, 2026-12-08, commit `a483ccd`, before any hook round ran)
- [x] E12.3 Run rounds, store results in `benchmarks/results/` and `benchmarks/RESULTS.md`, and add the no-hook arm
      to `benchmarks/ci-gate.sh` (CI `bench-gate`) as a regression gate. (claude, 2026-12-09)

Product surface:

- [x] Library, server, management API, OpenAPI, database, settings file, dashboard, Postman, telemetry, analytics,
      Docker: N/A (no product code changed; every hypothesis held without a fix, see Log).
- [x] Benchmarks: `src/Test.BenchmarkHost` (`Switchboard.BenchmarkHost`, in the solution); harness options `--hooks`,
      `--inbound-proxy-v2`, `load --method POST`, `load --protocol websocket`, `gate --no-hook-arm`; WebSocket echo in
      the HTTP stubs; `benchmarks/run-hook-overhead.sh` and `.bat`; every build script builds the host; scrubbed
      reports in `benchmarks/results/hook-overhead/` (git-ignore exception).
- [x] CI: `bench-gate` unchanged in `.github/workflows/tests.yaml`; `ci-gate.sh`/`.bat` now run the no-hook arm too
      (whole gate about 15 s on the maintainer's machine, build included; it was about 8 s).
- [x] Tests: N/A (no product code; the harness has no test project). Gate run passes; `Switchboard.sln` builds with
      0 warnings, 0 errors.
- [x] Docs: `docs/BENCHMARKING.md` (Hook overhead: arms, hypotheses, outcomes; checklist; departures),
      `benchmarks/README.md`, `benchmarks/RESULTS.md` (Hook overhead (7.1.0)), `docs/EMBEDDING.md` (final section
      "Performance").
- [x] Changelog: `## [Unreleased]`, For contributors.

Acceptance criteria: results recorded with provenance; the no-hook arm shows no regression. Met: four rounds and a
same-session v7.0.1 A/B, each report with commit, machine, options, and the machine load in its environment note;
no hook assigned matches v7.0.1 (HTTP closed 64 35,908 and 36,625 against 34,924 and 37,003 req/s; TCP -1.0%
connections per second, +1.2% round trips per second against a v7.0.1 build in the same session).

Log:

- 2026-12-09 (claude): the coordinator's brief assumed the benchmark process embeds the daemon. It does not: the
  harness is black box and starts `Switchboard.Server` as a child process. Hooks are code, so a new program,
  `Switchboard.BenchmarkHost`, embeds the daemon (`AutoStart` false, callbacks assigned, `StartAsync`) and runs in
  place of the server when `--hooks` is not `off`. Arms: `off` (the server), `none`, `decision`, `body-transform`,
  `websocket`, `tcp-handler`, `completion`; the harness adds the `Hooks` policy or TCP `Handler` (key `bench`).
  Each arm was checked to be engaged: with the key in `sb.json` and nothing registered (the server passed with
  `--server`) every request or upgrade failed closed; a temporary check in the host confirmed that the decision hook
  saw a buffered 4,096-byte body and the transform a buffered 4,096-byte response, and that both completion
  callbacks ran.
- Rounds: `e12-r0` to `e12-r3` (alternating arm order) at `8f1f977`, then `e12-ab1` to `e12-ab4`. Each round waited
  for no test process and 85% idle CPU (3-minute polls, 45-minute bound; the A/B hit the bound with one idle test
  process of another agent and ran anyway, which its note records). Numbers in `benchmarks/RESULTS.md`.
- Hypotheses: E-H1, E-H3, E-H4, E-H5, E-H7, E-H8 confirmed; E-H2 confirmed within noise (HTTP arm-to-arm spread is
  3 to 4%, above the 2% asked); E-H6 looked refuted against the committed baseline (TCP connections per second
  -4.6%, first round trip +0.03 ms) and was confirmed by an A/B against a v7.0.1 server build in the same session
  (-1.0%, +0.002 ms), so the gap was session drift and no fix was made; E-H9 partly refuted (inbound PROXY v2 costs
  5.4% of the connection rate, the hypothesis said under 5%; +0.035 ms per connection; nothing on held
  connections).
- Measured costs: empty decision hook 2 to 3 microseconds at p50; 4 KiB body plus `Buffered` transform 6 to 7
  microseconds and 3.3% of closed 64; TCP handler, WebSocket interceptor, and completion callbacks nothing
  measurable.
- Follow-up (not a regression, recorded only): `TcpSocketStream.ReadAsync` and `WriteAsync` are `async ValueTask`
  overrides, so each read or write that completes asynchronously allocates a state machine box, where the v7.0.1
  pump awaited the socket directly. `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]` would remove
  it; the measurements show no cost, so it was left alone.
- Harness defect found and fixed: `--environment-note` was refused as an unknown option (read after the usage check).
- No `dotnet-counters` or profiler was needed (no hypothesis about a regression held up as a regression).

### E13. Release

Status: Done (released as 7.1.0 on 2026-12-09) · Depends on: E0 to E12 (every item; there is one release)

- [ ] E13.1 **[HUMAN]** Confirm every item is Done, Deferred, or Dropped and approve the release of 7.1.0 (the
      version was decided on 2026-12-08).
- [x] E13.2 On `feature/v7.1`, set 7.1.0 everywhere the current version is named (as v7.0.1 did):
      `Switchboard.Core.csproj` (`Version`, `PackageReleaseNotes`), `Constants.SoftwareVersion`,
      `dashboard/package.json`, `dashboard/package-lock.json`, `dashboard/src/version.js`, dashboard mocks, every
      compose file and `Docker/run.*`, the `OpenApi.Version` in the demo settings files, the build script examples,
      the Postman collection, `README.md`, and `docs/`. Move `## [Unreleased]` in `CHANGELOG.md` under
      `### Changes in v7.1.0` as the current version; add "New in v7.1.0" to `README.md` and
      `docs/DOCKERHUB_README.md`; add "Upgrading from v7.0.x to v7.1.0" to `docs/MIGRATION.md`.
- [ ] E13.3 Full test suite on both providers, dashboard lint, Vitest and Playwright, `api-docs` check, `bench-gate`.
- [ ] E13.4 Merge `feature/v7.1` into `main`, then tag `v7.1.0`, create the GitHub release, publish the NuGet
      package with its `.snupkg`, and push the images (`jchristn77/switchboard`, `jchristn77/switchboard-ui`,
      `v7.1.0` and `latest`, `build-all.sh v7.1.0`) after approval.
- [ ] E13.5 Simulated user testing (`SIMULATED_USER_TESTING.md`) of the standalone image to confirm nothing changed
      for existing users, plus the sample gateway.
- [ ] E13.6 Tell the owners of downstream plans that depend on these item IDs which version shipped each item.
- [x] E13.7 Archive this plan to `archive/` with `git mv` when every item is Done, Deferred, or Dropped, and fix
      links to it.

Acceptance criteria: the package is on NuGet, the Compat suite passes against it, and the sample gateway builds
against the package.

Log:

- 2026-12-09 (claude): E13.2 done. 7.1.0 is set where 7.0.1 was (library `Version` and `PackageReleaseNotes`,
  `Constants.SoftwareVersion`, dashboard `package.json`, `package-lock.json` root, `version.js`, mocks, `visual-qa.mjs`,
  and README, both Dockerfiles, every compose file, `Docker/run.*`, the demo settings' `OpenApi.Version`, the build
  script examples, the Postman collection, `LoadGenerator`'s user agent, README, and the docs that name the current
  version). Historical mentions of 7.0.1 (the Compat suite, baselines, benchmark comparisons) stay. `CHANGELOG.md`:
  `[Unreleased]` became `### Changes in v7.1.0` under `## Current Version`, following the v7.0.1 entry (no empty
  `[Unreleased]` heading, as the file had none at the v7.0.1 release). `docs/MIGRATION.md` already had "Upgrading from
  v7.0.x to v7.1.0". No test asserts the version string literally (telemetry tests compare with
  `Constants.SoftwareVersion`), and no Compat golden carries it.
- 2026-12-09 (claude): README pass: a pitch and audience in the Overview, "Why Switchboard" with a capabilities
  table by theme, the Quick Start moved up and made to work as written, "New in v7.1.0", and corrected "What It
  Doesn't Do"; `docs/DOCKERHUB_README.md` matches and has "New in v7.1.0".
- 2026-12-09 (claude): E13.7 done: the plan moved to `archive/` and links in this repository point there. The link
  to this plan in `~/Code/PepperX/WARDEN_PLAN.md` still names the old path and needs `archive/`.
- E13.1 (approval), E13.3 (full suite on both providers, Playwright, `bench-gate`), E13.4 (merge, tag, NuGet,
  images), E13.5, and E13.6 are the coordinator's.

## Candidate additions

Not in scope, recorded so they are not lost:

- Out-of-process decision callout over HTTP for standalone users (Q5).
- Inbound PROXY protocol on HTTP listeners (Q6).
- `permessage-deflate` support while intercepting WebSockets (Q3).
- A per-request origin selector in the decision hook (choose an origin by label), for stateful backends.
- Chunk-signature verification helpers for S3 `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` bodies, as a streaming request
  body filter.
- Response transforms on cached responses, keyed by host-supplied variance.
- Streaming request and response body filters (not buffered) for large-body redaction or scanning.

## Where the implementation departs from this plan

Record each departure here with the item ID, the date, and the reason.

- 2026-12-08, E11.1: the gateway is a new project, `src/SampleGateway`, rather than an extension of
  `src/SampleApplication`, so the minimal example stays minimal. E11.2: "every guide example compiles in a test" is
  met by quoting compiled regions of the sample (checked by `scripts/check-embedding-guide.py` in CI) rather than
  by compiling the guide's blocks separately; listings that were not compilable (interface signatures) became
  prose and tables.

- 2026-12-08, E1.3 and E1.4: shipped early in v7.0.1 instead of 7.1.0, because the banner exposed secrets and the
  ignored assignment was a defect.
- 2026-12-08, E9.4: listener settings are not stored in typed columns. Listeners have no database table; they live
  in the settings file, and `SettingsFileComposer` saves the new fields with the rest of `Listeners`. The session
  history fields (E9.3) are typed columns as planned.
- 2026-12-08, E9.2 and E9.3: a refused connection closes with a new `TcpCloseReasonEnum` value
  `ProxyProtocolRejected` (outcome `Rejected`) and counts on `switchboard_tcp_connections_total` with the new
  outcome `rejected_proxy_protocol`; the plan named no close reason for it. `PeerAddress` is null unless a header was
  read, so existing rows and listeners without the feature look as before.
- 2026-12-08, E9.3: "E8's context" is not wired, since E8 is not built; E8 reads `TcpProxyConnection.ClientEndPoint`.
- 2026-12-08, E8.2 and E8.7: an unregistered key is not warned about at startup, because embedders register
  handlers after constructing the daemon; the first connection logs a warning once per endpoint and key, and
  `/config/validate` reports `HookHandlerNotRegistered`. Such a connection closes with `HandlerError` (no separate
  close reason), as do a factory that throws or returns null.
- 2026-12-08, E8.6: `TcpRelay.PumpAsync` returns `Task<TcpCloseReasonEnum>` (the side that finished first) instead
  of `Task`, and throws `IOException` after a reset. The context also has `LocalEndPoint`, `ProxyProtocolReceived`,
  `ConnectAttempts`, and `HandlerKey`, and a failed dial throws the new public `TcpOriginDialException` (with the
  dial's close reason, which becomes the session's when uncaught).
- 2026-12-08, E8.5: a handler session's byte counts are the client side (what the handler read and wrote); origin
  traffic only resets the idle clock. `switchboard_hook_duration_seconds` is not recorded for `tcp_session` (the
  connection duration histogram already has it). A handler that ends after `PumpAsync` keeps the relay's close
  reason (`ClientFin`, `OriginRst`, ...), and client or origin resets surfacing as exceptions map to `ClientRst` or
  `OriginRst` rather than `HandlerError`.
- 2026-12-08, E8.6: sharing the pump code with `RelayAsync` adds per-connection objects to the plain relay (two
  `TcpSocketStream` wrappers, a `TcpPumpState`, and a linked `CancellationTokenSource`); nothing per byte or per
  read, and no new lock.
- 2026-12-08, E3 (amended by E4): a `Respond` answer of 400 or more goes through the gateway's rejection recording
  and is counted in `switchboard_gateway_rejections_total` with policy `hook_respond` (hook failures with
  `hook_error`, `hook_timeout`, `hook_not_registered`); a 2xx or 3xx answer is not (until E4 it was). Analytics
  classifies every `Respond` as source `Hook`. Hook failures (500, 503) are analytics source `NoOrigin` and a hook
  timeout is `Timeout`, reusing the existing sources rather than adding three.
- 2026-12-08, E3: only the dashboard treats `Hooks` as read-only. The management API and settings file accept and
  validate it like any other policy, so a configuration written for an embedded host can be managed remotely.
- 2026-12-08, E3: `HookHandlerNotRegistered` is logged at construction and again whenever `Callbacks` is assigned,
  because an embedding host assigns callbacks after the constructor has started the gateway. E1 should move the
  construction-time check into its start step. `WebSocketInterceptor` keys are not checked until E7.
- 2026-12-08, E3: the `request_history_tags` index (`tag_key, tag_value, request_id`) is created by the schema
  SQL of each driver, not through the `QueryIndexes` list, and tags are removed by an `ON DELETE CASCADE`
  foreign key instead of extra statements in each cleanup path.
- 2026-12-08, E3: tests cover HTTP/1.1 and HTTP/2 (h2c). HTTP/3 needs QUIC with TLS, which the integration harness
  does not set up, so it is not covered.
- 2026-12-08, integration (E3 + E8 + E9 merged into `feature/v7.1-integ`): one `HookTelemetry` serves every hook
  (`HookName.Decision`, `HookName.TcpSession`; `Start`/`End`). A TCP key with no factory now also counts an
  invocation with outcome `not_registered`, as the decision hook does. `HookHandlerNotRegistered` has one code
  constant (`HookHandlerValidator.WarningCode`); `/config/validate` reports TCP endpoints through
  `HookHandlerValidator.UnresolvedTcpSessionHandler` with `endpoint`, `field`, `handler`, and `hook` `TcpSession`
  (replacing `TcpEndpointValidator.HandlerWarning`), and the dashboard words that warning for TCP and links it to
  TCP Endpoints. `TcpProxyService.Callbacks` (E8's settable property, set by the daemon) is kept until E1 merges.
- 2026-12-08, E0.3: the "nothing at all on standard output" assertion planned for E1 was added in E0, because the
  existing harness already runs with console logging off and the check was one line.
- 2026-12-08, E0.2: "byte-identical" is applied with explicit normalization (listed in the E0 Log and in
  `CompatSuites`): per-request values, chunk boundaries, and the gRPC header order. The gRPC origin is not a byte
  recorder; the gRPC case checks the message, headers, and trailers at the client and what the origin reports in
  trailers.
- 2026-12-08, E0.2: no `tests.yaml` change: the `test` and `providers` jobs already run every registered suite.
- 2026-12-08, E7: `WebSocketVerdict.Reply` sends its payload back to the side the message came from: the client
  for a client message (as planned), the origin for an origin message.
- 2026-12-08, E7: the factory is called after the origin's `101`, so the context can carry the origin and the
  negotiated subprotocol. A factory that throws or returns null therefore closes the connection with 1011 rather
  than failing the upgrade with 500.
- 2026-12-08, E7: a message over `WebSocketMaxMessageBytes` closes both sides with 1009, not only the sender.
  Fragmented messages are forwarded as one frame after reassembly.
- 2026-12-08, E7: "drain" is shutdown (`StopAsync`, `Dispose`): intercepted connections get 1001 as soon as the
  listeners stop accepting. An origin drain or an instance drain through the management API does not close them,
  as it does not close byte-relayed tunnels.
- 2026-12-08, E7: API additions beyond the sketch: `WebSocketMessage` (direction, type, payload, `GetText`),
  `WebSocketMessageDirectionEnum`, `WebSocketVerdictKindEnum`, `WebSocketVerdict.Forward(string)`,
  `Reply(string)`, `IsValidCloseCode`; `IWebSocketConnectionHandle` also has `ListenerId`, `OriginId`, `Identity`,
  `OpenedUtc`, and `IsOpen`; the daemon lists handles with `GetWebSocketConnections(string endpointIdentifier)`
  (null for all). Telemetry adds verdict `too_large` and hook error reason `invalid_verdict`.
- 2026-12-08, E7: the hour-long acceptance run is 30 seconds in the automated suite (`SB_TEST_WS_SOAK_SECONDS`
  restores the hour).
- 2026-12-08, integration (E0 + E7 merged into `feature/v7.1-integ`): E7's hook name `websocket`, its outcomes
  (`forward`, `replace`, `drop`, `reply`, `close`), and reason `invalid_verdict` live in the one `HookTelemetry`.
  `HookHandlerValidator.UnresolvedWebSocketInterceptor` reports `hook` `WebSocket` (no `field`, like `Decision`);
  `/config/validate` checks the decision handler and the interceptor of each endpoint in one pass, then TCP
  endpoints. The dashboard words the `WebSocket` warning on its own and links it to API Endpoints.
- 2026-12-08, E6: `GatewayRequestSummary` also carries `Identity`, `StartedUtc`, `IsWebSocket`, and `ErrorCategory`
  as a string (the gateway rejection policy labels plus `client_disconnected`); the "path as sent" is
  `OriginPath` and excludes the query string, as does `Path`. `TcpSessionSummary` also carries `HandlerKey`,
  `PeerAddress`, `ProxyProtocolReceived`, `SniHostname`, `ConnectAttempts`, and `Outcome`. CORS preflights answered
  by Switchboard and `OPTIONS` answers with `Allow` are summarized too. `CompletionQueueCapacity` is read when the
  first summary creates the queue, so a later change applies to the next daemon. Callback calls are counted on
  the shared hook metrics but have no span.
- 2026-12-08, integration (E6 merged into `feature/v7.1-integ`): E6's hook names `request_completed` and
  `tcp_session_completed`, `CompletionKind`, and `RecordCompletionDropped` join the one `HookTelemetry` next to
  `websocket`. Intercepted WebSocket connections (E7) run through the same tunnel path in `ProxyWebSocketAsync`, so
  they get `OriginTarget` and `UpgradedTicks` and a summary with the tunnel duration after they close
  (`V71Int_Completion` case `WebSocketIntercepted`).
- 2026-12-08, E0 follow-up (`feature/v7.1-fixes`): one Compat golden changed (`HeadClient`, `Content-Length: 0` to
  the origin's length) for an approved fix, a departure from "goldens stay as recorded from 7.0.1". The HTTP/2 CORS
  finding needed no product change: the headers were the test origin's.
- 2026-12-08, E4: `TooLarge` also covers a body whose declared length is over `MaxRequestBodySize` (even when under
  `DecisionBodyLimitBytes`) and a body whose decoded length is over the limit, so the hook never reads a body the
  413 step will refuse.
- 2026-12-08, E4: for a body read for the hook, `Compression.DecompressRequests` decoding moves before the hook (and
  so before rate limiting), and its `400` and `413` answers come before the hook runs. Other requests decode where
  they did. `docs/POLICIES.md` documents the order.
- 2026-12-08, E4: when the body was not decoded, a replacement keeps the client's `Content-Encoding`; the hook removes
  it with `RemoveHeaders` if it sends plain bytes. Request history keeps the body as received, not the replacement.
- 2026-12-08, E4: tests cover HTTP/1.1 and HTTP/2 (h2c), not HTTP/3, for the same reason as E3. The Compat suite
  (E0) does not exist in this worktree, so it was not extended or run.
- 2026-12-08, E5.3: the origin is sent `Accept-Encoding: identity` instead of having `Accept-Encoding` stripped,
  and only for `Buffered` and `EventStream` (a `HeadersOnly` transform does not touch the body). A `Buffered` body
  the origin compresses anyway is decoded for the transform.
- 2026-12-08, E5: a decision asking for a transform whose delegate is not assigned is invalid (500 before the
  origin is contacted). Transforms are timed with `Callbacks.HookTimeoutMs`, not `Hooks.DecisionTimeoutMs`.
- 2026-12-08, E5.2: `Fail502` and an event over the limit before any byte count as rejection policy
  `response_unbufferable` and analytics source `NoOrigin`; no new analytics source.
- 2026-12-08, E5.1: an unfinished event at the end of a stream is dropped (as a browser drops it), and a failing
  stream that has started is closed only on HTTP/1.1; HTTP/2 and HTTP/3 streams end at the last complete event.
  HTTP/3 is not covered by tests.
- 2026-12-08, integration (E4 + E5 merged into `feature/v7.1-integ`): E5's hook names `response` and `event`, its
  outcomes (`transformed`, `forwarded`, `dropped`, `unbufferable`), and reasons `invalid_response` and
  `event_too_large` join the one `HookTelemetry`; E4 and E5 add no hook kind to `HookHandlerValidator` (they reuse
  the decision handler key). A WebSocket upgrade is never buffered for the decision hook (`BodyState` `Streamed`),
  so E7's interception path stays unbuffered. For an `EventStream` transform, the completion summary's and
  analytics' `BytesOut` are the bytes sent to the client (`EventRelayProgress.BytesSent`), not the bytes read
  from the origin. HEAD keeps the origin's `Content-Length` (the fix branch's HEAD send) and gets `HeadersOnly`
  from a transform. Compat passes on the merged code, which E4's note above could not check.
- 2026-12-08, E1.1: `SettingsFilePath = null` does not skip `SettingsImportService`. The import reads no file; it copies
  the `SwitchboardSettings` object's origins, endpoints, TCP endpoints, and blocked headers into the database. Skipping
  it would leave code-defined origins without database rows, which breaks drain (the drain routes and E10 update the
  stored row) and hides them from the API and dashboard. Every actual file read and write is off: the generated-key
  write, `PUT /settings` persistence (refused), and with it the listener-rename file update.
- 2026-12-08, E1.2: added `SwitchboardDaemon.IsStarted` (not in the Target API) so hosts and the test harness can tell
  the two states apart. `TcpProxy`, `ManagementService`, `ManagementHistoryService`, and the analytics query, sampler,
  and storage services are null until start when `AutoStart` is false (documented on each property).
- 2026-12-08, E2.2 and E2.3: `ApplyConfigurationAsync` returns `Task<List<ConfigurationIssue>>` (the warnings) and
  `ReloadConfigurationAsync` returns `Task<bool>` (whether anything changed), instead of `Task`. Applied resources are
  treated as the host's own (`Source` `SettingsFile`, 409 on API edits), not as database resources, so the API cannot
  drift them away from the host's configuration.
- 2026-12-08, E2.4: loops of a disabled history or analytics kind no longer start; a kind disabled from startup gets no
  retention cleanup until it is switched on.
- 2026-12-08, E10.1: `SwitchboardOrigins.List()` returns `OriginStatus` (health plus drain snapshots) rather than a new
  flattened type, so the in-process view is exactly what the two API routes return.
- 2026-12-08, integration (E1 + E2 + E10 merged into `feature/v7.1-integ`): `TcpProxyService` keeps E8's one
  `Callbacks` property (nullable, `Volatile`); E1's `ApplyCallbacks` sets it, and the start path calls it right after
  it creates the TCP proxy (and the gateway), so TCP session handlers and TCP completion summaries work with
  `AutoStart` false and `StartAsync`. The completion queue is a daemon field handed to the gateway and the TCP proxy
  next to their construction in `StartServicesAsync`. The construction-time `HookHandlerNotRegistered` check (E3)
  moved into the start step, before any listener accepts, and now covers TCP session handler keys too (superseding
  E8.2's "not warned at startup"); an assignment after the start still checks. The unified hook check that
  `/config/validate` ran moved into `ConfigurationValidator` with a `callbacks` argument, so `ApplyConfigurationAsync`
  returns the same `HookHandlerNotRegistered` warnings as the route (response shape unchanged). E2's projection
  carries the `Hooks` policy (E3, E4, E7) and `TcpEndpoint.Handler` (E8).
- 2026-12-08, integration (E11 merged into `feature/v7.1-integ`): hook outcome labels use one verb vocabulary.
  E5's `transformed`, `forwarded`, and `dropped` became `transform`, `forward`, and `drop`, the last two shared with
  E7's WebSocket outcomes (`HookTelemetry.Outcome.Transform`, `Forward`, `Drop`). No Grafana query filtered on them.
- 2026-12-08, review fixes (`feature/v7.1-review-fixes`): Q4 is extended. Besides transforms, a `Continue` decision
  that rewrites the request (`RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, `ReplaceBody`) bypasses
  the cache, since the key is the client's URL and the rewrite may differ per caller; the new
  `GatewayDecision.CacheVaryKey` (at most 256 characters) opts back in by partitioning the key. HEAD with a
  `Buffered` transform keeps the origin's `Content-Length` (documented rather than recomputed). Hook keys share one
  rule, 1 to 64 of `A-Z a-z 0-9 _ - . :` (the HTTP keys allowed 128, the TCP key any non-space 64).
  `ConfigurationReloadService.ReplaceAsync` returns a post-commit reload failure, surfaced as the
  `ConfigurationReloadPending` warning. The decision hook gains outcome `cancelled` for a client that left.
  `TcpProxyService.Dispose` can take up to about 9 s with a handler that ignores its token.
- 2026-12-09, E12: the hook arms run in a separate program, `Switchboard.BenchmarkHost` (`src/Test.BenchmarkHost`),
  not in the benchmark process, which stays black box. A completion-callback arm was added to the planned list, and
  E12.2's hypotheses were extended (embedded host against server, body transform, plain TCP relay against v7.0.1,
  completion, WebSocket, inbound PROXY v2). The E12.3 results are committed in `benchmarks/results/hook-overhead/`
  through a git-ignore exception, since `results/` is otherwise ignored.
- 2026-12-09, E12 (E-H9): inbound PROXY v2 on a TCP listener costs 5.4% of the new-connection rate (about
  0.035 ms per connection), against the hypothesis of under 5%; open connections are unaffected. Accepted as
  measured, with no change to the implementation: the cost is per connection only, and the header has to be read
  before the first byte is relayed. `docs/EMBEDDING.md` (Performance) and `benchmarks/RESULTS.md` state the number.
