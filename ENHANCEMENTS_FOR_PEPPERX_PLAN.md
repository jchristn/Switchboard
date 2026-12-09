# Switchboard Enhancements: Programmable Gateway Hooks and Embedding

Status: **Approved scope, not started** (drafted 2026-12-08, revised 2026-12-08). Nothing in this plan has started
except E1.4 and part of E1.3, which shipped early in v7.0.1 (see [Already shipped](#already-shipped-in-v701)).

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
| E0 | Compatibility contract and baseline | all | | Not started |
| E1 | Embedded host lifecycle | every embedder | E0 | Done on `feature/v7.1-embed`, pending the Compat run after merge |
| E2 | Configuration without a database server | embedders that keep their own config | E1 | Done on `feature/v7.1-embed`, pending the Compat run after merge |
| E3 | Request decision hook | custom auth, policy engines, multi-tenant gateways | E0 | Not started |
| E4 | Bounded request body access in the decision hook | JSON and RPC APIs whose body decides the action | E3 | Not started |
| E5 | Response transform hook | facades, redaction, name mapping | E3 | Not started |
| E6 | Request and session completion callbacks | metering, billing, audit | E3 | Not started |
| E7 | WebSocket message interception | per-message authorization | E3 | Not started |
| E8 | TCP session handlers | protocol-aware TCP gateways | E0 | Not started |
| E9 | Inbound PROXY protocol v2 on TCP listeners | layered deployments, anyone behind an L4 balancer | E0 | Not started |
| E10 | Programmatic origin status and drain | embedders without the management API | E1 | Done on `feature/v7.1-embed`, pending the Compat run after merge |
| E11 | Sample application and embedding guide | every embedder | E1 to E10 | Not started |
| E12 | Benchmarks for hook overhead | all | E3 to E9 | Not started |
| E13 | Release | all | E0 to E12 | Not started |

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

Status: Not started · Serves: all · Depends on: none

- [ ] E0.1 Record the 7.0.1 baseline: full test suite results on both providers, and benchmark round results for
      HTTP and TCP from `benchmarks/run-baseline.sh`, stored under `benchmarks/baselines/`.
- [ ] E0.2 Add a `Compat` suite that drives a 7.0.1 configuration (no new hooks, no new settings) through every
      endpoint policy, WebSocket upgrades, SSE, gRPC, and a TCP endpoint, and asserts byte-identical requests at a
      recording origin and byte-identical responses at the client. This suite runs on every later item.
- [x] E0.3 Add a test that embeds `SwitchboardDaemon` and asserts library code writes nothing sensitive to standard
      output on first start (`V7Int_Embedding`, shipped in v7.0.1). Extend it in E1 to assert
      nothing at all is written when console logging is off.

Product surface: tests, CI (`tests.yaml` runs `Compat` in `test` and `providers`), benchmarks.

Acceptance criteria: the Compat suite passes on 7.0.1 and is wired into `.github/workflows/tests.yaml`.

Log:

## Phase 1: Embedding

### E1. Embedded host lifecycle

Status: Done on `feature/v7.1-embed`, pending the Compat run after merge · Serves: every embedder · Depends on: E0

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

### E2. Configuration without a database server

Status: Done on `feature/v7.1-embed`, pending the Compat run after merge · Serves: embedders that keep their own configuration · Depends on: E1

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

## Phase 2: HTTP decisions and transforms

### E3. Request decision hook

Status: Not started · Serves: custom authentication, policy engines, multi-tenant gateways · Depends on: E0

The hook is where an embedding host authenticates, resolves the caller, authorizes, and rewrites. It must see
which endpoint matched, must be able to answer with any status code, and must be able to change the request before
it leaves.

- [ ] E3.1 Add `Callbacks.DecideRequest` with `GatewayDecisionContext` and `GatewayDecision` as sketched in
      [Target API](#target-api). The context carries the matched endpoint, listener, handler key, route
      parameters, the resolved client address (after `Forwarding.TrustedProxies`), the request ID, and the trace
      ID.
- [ ] E3.2 Pipeline position: after IP filter, maintenance, and the HTTP/1.0 block; after built-in and legacy
      authentication when they apply (D3); before rate limiting, body size checks, the affinity cookie, the
      WebSocket upgrade, cache lookup, and origin selection. CORS preflights that Switchboard answers itself
      (`OptionsRoute`) do not run the hook; proxied `OPTIONS` requests do. Update the order table in
      `docs/POLICIES.md` and the Request Flow in `src/CLAUDE.md`.
- [ ] E3.3 Endpoint opt-in: `Hooks.DecisionHandler` (D7). When the hook is assigned and the endpoint names a key,
      the hook runs for every route on that endpoint, in the `Authenticated` and `Unauthenticated` groups alike,
      and receives the key so one delegate can serve several endpoints. An endpoint with a key but no assigned
      `DecideRequest` fails closed (D2).
- [ ] E3.4 `GatewayDecision.Respond(status, contentType, body, headers)` sends that response and never contacts an
      origin. Any status from 200 to 599 is allowed (101 is not). The endpoint's CORS policy, `x-sb-request-id`, and
      response `HeaderRules` still apply; compression applies; the response is recorded in history, telemetry, and
      analytics (response source `Hook`).
- [ ] E3.5 Rewrites: `RewritePath` and `RewriteQuery` replace what is sent to the origin and are applied after the
      endpoint's static `RewriteUrls`. `SetHeaders` and `RemoveHeaders` apply after `HeaderRules` and before
      `BlockedHeaders`, so blocked headers still win. A rewritten path is validated (absolute, no control
      characters, no `..` segments after decoding); an invalid one fails closed with 500. Rewrites apply to every
      retry attempt.
- [ ] E3.6 `Identity` and `Claims` populate `RequestFacts.Identity` and the request's `AuthContext`, which feed rate
      limits (`KeySource = AuthIdentity`), sticky affinity, pinning rules, the `{identity}` header template, and the
      `AuthContextHeader`. `State` is stored on the request and handed to E5, E6, and E7 hooks unchanged.
- [ ] E3.7 `HistoryTags`: up to 8 key/value pairs (keys 1 to 32 characters `[A-Za-z0-9_.-]`, values up to 128)
      stored in a new child table `request_history_tags` (typed columns, both drivers) and filterable in the
      request history enumeration (a typed `Tags` filter on the existing `EnumerationQuery` subclass). Deleted with
      their history rows by retention cleanup, `MaxRecords`, the `cleanup` route, and single-record delete.
- [ ] E3.8 Legacy status fix (opt-in): `Callbacks.LegacyDenialStatus` (`AlwaysUnauthorized` default,
      `DistinguishForbidden`). With `DistinguishForbidden`, a legacy result with authentication `Success` and
      authorization `Denied` returns 403 `Forbidden`.
- [ ] E3.9 Q1: with `DecideUnmatchedRequests = true`, a request that matches no endpoint is handed to the hook with
      `EndpointId = null`. `Continue()` on an unmatched request falls through to the existing 400 (or the 404 that
      names the management port).
- [ ] E3.10 `/config/validate` warning `HookHandlerNotRegistered` and the startup warning (D2).
- [ ] E3.11 Tests: every status code path; rewrite of path, query, and headers verified at a recording origin;
      blocked headers beat `SetHeaders`; rewrites survive a retry; the hook runs on `Unauthenticated` routes when
      the endpoint opts in; exceptions and timeouts fail closed (D4); identity drives a shared rate limit; CORS on
      `Respond`; history tags persist, filter, and are removed by cleanup; legacy behavior unchanged unless
      `DistinguishForbidden`; HTTP/1.1, HTTP/2, and HTTP/3 where available.

Product surface: library; management API and OpenAPI (`Hooks` policy, history `Tags` filter and response field);
database (`request_history_tags`, cleanup, storage sizing); dashboard (endpoint form shows `Hooks` read-only with
the hint, validation warning, request history shows tags and filters by them, 14 locales, tests); Postman (history
enumeration with tags); telemetry; analytics (`Hook` source); docs (`docs/POLICIES.md`, `docs/REST_API.md`,
`docs/DASHBOARD-GUIDE.md`, `docs/ANALYTICS.md`, `docs/EMBEDDING.md`, `src/CLAUDE.md`); changelog.

Acceptance criteria: a test host answers `403` with a JSON body for one caller, rewrites
`/v1.0/projects/images` to `/v1.0/projects/p-0abc123def456` for another, and the origin sees exactly the rewritten
request.

Log:

### E4. Bounded request body access in the decision hook

Status: Not started · Serves: JSON, RPC, and command APIs whose body decides the action · Depends on: E3

JSON-RPC calls, GraphQL operations, batch and command endpoints, and search queries are small, and their body
decides what the request does. File uploads are not small.

- [ ] E4.1 `Hooks.DecisionBodyLimitBytes` (default 0, maximum 16 MiB). When greater than 0 and the request has a
      `Content-Length` no larger than the limit, the body is read fully before the hook and exposed as
      `GatewayDecisionContext.Body` with `BodyState = Buffered`. A body read this way is marked buffered for the
      rest of the pipeline (`IsRequestBodyBuffered`), so it is sent from memory and never streamed twice. HTTP/2
      and HTTP/3 bodies that pre-routing already buffered (`BufferRequestBodyAsync`, up to
      `Constants.BufferedBodyLimit`) are exposed without a second read.
- [ ] E4.2 Larger or chunked bodies report `BodyState = TooLarge` or `Streamed` with no body, and gRPC is always
      `Streamed` (D5). The hook decides: `Continue()` streams as today; `Respond(413, ...)` rejects. Nothing is read
      from the stream before the hook returns, and `ctx.Request.DataAsBytes` is never touched on a streamed body.
- [ ] E4.3 `Hooks.DecisionBodyRoutes` (method and path patterns, same syntax as endpoint routes) so only matching
      routes are buffered. Uploads on other routes keep streaming.
- [ ] E4.4 `GatewayDecision.ReplaceBody(byte[] body, string? contentType)` replaces a buffered body and rewrites
      `Content-Length`. Replacing a streamed body fails closed (D4). With `Compression.DecompressRequests`, the hook
      sees the decoded body and a replaced body is sent without the client's `Content-Encoding`.
- [ ] E4.5 A buffered body makes the request eligible for retries under the existing `RetryPolicy` rules for
      buffered bodies.
- [ ] E4.6 Tests: limit boundaries (limit minus one, limit, limit plus one); chunked request reports `Streamed`;
      gRPC reports `Streamed`; replaced body arrives byte-exact with the right `Content-Length`; compressed request
      body; a 1 GiB upload on a non-buffered route still streams with flat memory.

Product surface: library; management API and OpenAPI (`Hooks` fields); dashboard (read-only fields, 14 locales);
docs (`docs/POLICIES.md`, `docs/EMBEDDING.md`); changelog; tests.

Acceptance criteria: a test host reads a JSON body, rewrites an identifier inside it, and the origin receives the
rewritten body. A concurrent 1 GiB upload on the same endpoint keeps memory flat.

Log:

### E5. Response transform hook

Status: Not started · Serves: API facades, redaction, identifier mapping · Depends on: E3

A gateway that renames or hides things on the way in must usually do the same on the way out: lists, XML
documents, error bodies, RPC results, and server-sent events.

- [ ] E5.1 `GatewayDecision.ResponseMode`:
  - `None` (default): today's behavior;
  - `HeadersOnly`: `TransformResponse` sees status and headers and may change headers (for example `Location`);
  - `Buffered`: when the origin response has a `Content-Length` no larger than `ResponseBufferLimitBytes`
    (default 1 MiB, maximum 64 MiB), the hook sees and may replace status, headers, and body. A buffered transform
    takes precedence over the large-response relay (`KnownLengthRelayStream`), which today applies above
    `Constants.BufferedBodyLimit`;
  - `EventStream`: for `text/event-stream` responses, `TransformEvent` is called once per complete event (fields,
    data, id, retry, comments preserved) and may forward, replace, or drop it. Events are parsed across chunk
    boundaries, up to `ResponseBufferLimitBytes` per event (a larger event fails the stream).
- [ ] E5.2 When a response cannot be buffered (no length, too large), `OnUnbufferableResponse` decides:
      `PassThrough` relays it untouched with `HeadersOnly` applied, `Fail502` sends 502 with
      `ApiErrorEnum.BadGateway`. Responses without a body (HEAD, 204, 304) get `HeadersOnly` semantics. gRPC responses
      ignore `ResponseMode` (D5).
- [ ] E5.3 Order: the transform sees the origin response after hop-by-hop headers are stripped and before
      Switchboard's own additions (`x-sb-*`, CORS, `RateLimit-*`, affinity cookie, learned affinity), response
      `HeaderRules`, and compression, so a transform cannot remove them. While a transform is active, ask the origin
      for identity encoding (strip `Accept-Encoding` on the outbound request), then apply the endpoint's compression
      policy after the transform.
- [ ] E5.4 Q4: a request whose decision sets `ResponseMode` other than `None` bypasses the response cache for lookup
      and store. Stale-while-revalidate refreshes never run transforms.
- [ ] E5.5 Responses produced by `Respond` in E3 skip the transform.
- [ ] E5.6 Tests: JSON and XML bodies rewritten with the correct `Content-Length`; compression applied after the
      transform; SSE events dropped and rewritten across chunk boundaries; `Fail502` and `PassThrough`; HEAD and 304;
      cache bypass; a 1 GiB download on `None` keeps memory flat; a 32 MiB buffered transform with a raised limit.

Product surface: library; telemetry; docs (`docs/POLICIES.md` response order, `docs/CACHING.md` bypass rule,
`docs/EMBEDDING.md`); changelog; tests. Management API, dashboard, Postman: N/A (decision-only settings).

Acceptance criteria: a test host renames identifiers in a JSON list, in an XML document, and in a stream of SSE
events, and the client sees only the renamed values.

Log:

### E6. Request and session completion callbacks

Status: Not started · Serves: metering, billing, audit, per-tenant history · Depends on: E3

Hosts that keep their own request history, audit trail, or usage records need to know how each proxied request
and TCP session ended.

- [ ] E6.1 `Callbacks.RequestCompleted(GatewayRequestSummary)`: request ID, trace ID, listener, endpoint, origin,
      method, path as received and as sent, status, `DurationMs`, time to first byte, bytes in and out, client
      address, response source, error category, `HistoryTags`, and the decision `State`. Called once per request
      after the response finishes or fails, including requests answered by `Respond`, rejected by a policy, and
      WebSocket upgrades (after the tunnel closes, with the tunnel duration). No headers or bodies.
- [ ] E6.2 `Callbacks.TcpSessionCompleted(TcpSessionSummary)`: connection ID, listener, endpoint, origin, client
      address (after E9), bytes each way, duration, close reason, and the session `State` from E8.
- [ ] E6.3 Both callbacks run off the request path on a bounded queue (`Callbacks.CompletionQueueCapacity`). When the
      queue is full, summaries are dropped and counted (`switchboard_completion_dropped_total{kind}`). A throwing
      callback is logged and counted, never retried. Graceful shutdown drains the queue for up to
      `Shutdown.DrainTimeoutMs`.
- [ ] E6.4 Tests: one summary per request on success, origin failure, client abort, `Respond`, policy rejection,
      and timeout; queue overflow drops and counts; WebSocket summaries include the tunnel duration; shutdown drains.

Product surface: library; telemetry (drop counter panel); docs (`docs/EMBEDDING.md`); changelog; tests.

Acceptance criteria: under a 10,000 requests per second test load, every request yields exactly one summary or one
counted drop.

Log:

## Phase 3: Message-aware tunnels

### E7. WebSocket message interception

Status: Not started · Serves: per-message authorization and rewriting on WebSockets · Depends on: E3

JSON-RPC, GraphQL subscriptions, chat, and event APIs over WebSockets carry an operation and a target in every
message. A gateway must authorize each message, rewrite fields both ways, and drop events the caller may not see.

- [ ] E7.1 `Hooks.WebSocketInterceptor` (string key). When set and a factory is registered under that key, the
      upgrade runs through the decision hook as any request does, then the tunnel switches from the byte relay
      (`UpgradeTunnel`) to a message relay.
- [ ] E7.2 Message relay: after the 101 exchange, wrap the client stream with
      `WebSocket.CreateFromStream(stream, isServer: true, subProtocol, keepAlive)` and the origin stream with
      `isServer: false`, and relay messages between them. .NET then handles framing, masking, fragmentation,
      control frames, and close handshakes; Switchboard does not write a frame parser. Messages larger than
      `Hooks.WebSocketMaxMessageBytes` close with 1009. Ping and pong are answered by each side's `WebSocket` and
      are not seen by the interceptor; the negotiated subprotocol is passed through.
- [ ] E7.3 The interceptor is created per connection with the decision `State` from the upgrade. It sees each
      complete text or binary message from either side and returns a `WebSocketVerdict`: forward unchanged,
      forward replaced, drop, reply to the client, or close with a code and reason. Verdicts for one direction are
      applied in order.
- [ ] E7.4 Remove `Sec-WebSocket-Extensions` from the upgrade request when an interceptor is attached (Q3), so no
      compressed frames arrive.
- [ ] E7.5 `IWebSocketConnectionHandle.CloseAsync(code, reason)` lets the host end a connection later (for example
      when a session is revoked). Handles are listed per endpoint through the daemon. Drain and shutdown close
      intercepted connections with 1001.
- [ ] E7.6 Tests: echo origin through an interceptor; replaced payloads in both directions; fragmented messages;
      oversize close; close initiated by client, origin, and host; drain; 1,000 concurrent intercepted connections;
      the byte relay is unchanged for endpoints without an interceptor (Compat).

Product surface: library; management API and OpenAPI (`Hooks` fields); dashboard (read-only fields, 14 locales);
telemetry; analytics (open tunnel counts include intercepted tunnels); docs (`docs/POLICIES.md` WebSockets,
`docs/EMBEDDING.md`); changelog; tests.

Acceptance criteria: a test interceptor rewrites a field in client messages and origin events for an hour of mixed
traffic with no protocol errors reported by the client library or the origin.

Log:

### E8. TCP session handlers

Status: Not started · Serves: protocol-aware TCP gateways · Depends on: E0

Redis-compatible (RESP), PostgreSQL, MQTT, SMTP, and line-oriented protocols need a protocol-aware session in the
middle that authenticates, checks commands, rewrites where needed, and relays replies. Switchboard keeps what it
already does well: listening, connection limits, IP filtering, origin choice, health, PROXY v2 toward origins,
draining, history, analytics, and telemetry.

- [ ] E8.1 Add `TcpEndpoint.Handler` (string key, null by default; typed column `handler` in `tcp_endpoints`, both
      drivers, the `*Config` model, management API, OpenAPI, settings import and composer, dashboard field read-only
      with the hint, 14 locales).
- [ ] E8.2 When `Handler` is set and a factory is registered, each accepted connection that passes `IpFilter` and
      the connection caps calls `ITcpSessionHandler.RunAsync(TcpSessionContext, CancellationToken)` instead of the
      byte relay. The context exposes the client stream, the PROXY-resolved client endpoint (E9), the listener and
      endpoint, a drain token and deadline, a mutable `State`, and `DialOriginAsync`.
- [ ] E8.3 SNI: with `CaptureSni`, the client stream handed to the handler is wrapped so `TlsSniCapture` sees the
      handler's first reads (read-only, as today), and `TcpSessionContext.Sni` is filled when known.
- [ ] E8.4 `DialOriginAsync` chooses an origin with the endpoint's load balancing, health, ejection, and drain rules,
      connects with `ConnectTimeoutMs`, sends PROXY v2 when the endpoint has `ProxyProtocol = V2` (carrying the
      real client address), fails over to the next origin on connect failure, and records connect results for
      passive ejection. A handler may dial again after losing an origin; each dial is counted in the session's
      `ConnectAttempts`.
- [ ] E8.5 Byte counters, idle timeout, lifetime limit, connection caps, `MaxParallelRequests` per origin, drain,
      session history, analytics, and telemetry keep working: the library wraps both streams to count bytes and
      enforce limits. Close reasons `HandlerClosed` and `HandlerError` are added (see Conventions, Analytics).
- [ ] E8.6 `TcpRelay.PumpAsync(Stream client, Stream origin, CancellationToken)` so a handler can fall back to the
      plain relay (same FIN and reset semantics as `RelayAsync`) after a handshake.
- [ ] E8.7 Unknown handler key: the connection is closed at accept and counted (D2). A handler exception closes both
      sockets with a reset (D4).
- [ ] E8.8 Tests: a test handler that requires a password line and then relays; failover on dial; drain notifies the
      handler and closes at the deadline; idle and lifetime limits; byte counts and close reasons in session
      history; SNI captured through a handler; 1,000 concurrent handler sessions.

Product surface: library; database (both drivers, migration); management API and OpenAPI; settings import and
composer; dashboard (TCP endpoint field read-only, close reason labels, 14 locales, tests); Postman (TCP endpoint
bodies); telemetry; analytics (close reasons); docs (README TCP section, `docs/REST_API.md`, `docs/ANALYTICS.md`,
`docs/DASHBOARD-GUIDE.md`, `docs/EMBEDDING.md`, `src/CLAUDE.md`); changelog; tests.

Acceptance criteria: a RESP-aware test handler authenticates with `AUTH`, relays `SET` and `GET`, keeps a
`SUBSCRIBE` session alive for an hour against a Redis container, and reconnects to a surviving origin when its
origin stops.

Log:

### E9. Inbound PROXY protocol v2 on TCP listeners

Status: Not started · Serves: layered deployments, anyone behind an L4 load balancer · Depends on: E0

When Switchboard runs behind an L4 load balancer (AWS NLB, HAProxy, another Switchboard), its TCP listeners must
learn the real client address from the balancer's PROXY v2 header for IP filtering, audit, rate decisions, and the
PROXY v2 header it sends on to origins.

- [ ] E9.1 Add to `TcpListenerSettings`: `AcceptProxyProtocol` (`None` default, `V2`, `V2Optional`),
      `TrustedProxies` (addresses or CIDRs; required, non-empty, when `AcceptProxyProtocol` is not `None`), and
      `ProxyHeaderTimeoutMs` (default 3000, minimum 100, maximum 30000). New `ListenerValidator` codes:
      `ProxyProtocolTrustedProxiesRequired`, `ProxyProtocolTrustedProxyInvalid`.
- [ ] E9.2 With `V2`, a connection from a trusted peer must start with a valid PROXY v2 header or is closed; a
      connection from an untrusted peer is closed. With `V2Optional`, a header is accepted from trusted peers and
      absent headers are allowed; a header from an untrusted peer is never honored. `LOCAL` commands (health probes)
      are accepted and use the peer address. Parse with a reader beside the existing writer in
      `Tcp/ProxyProtocolV2.cs`, rejecting unknown versions, bad lengths, and headers over 64 KiB.
- [ ] E9.3 The header is consumed before SNI capture and before the first relayed byte. The resolved client address
      feeds `IpFilter`, session history (new fields `peer_address` and `proxy_protocol_received`, typed columns),
      analytics, telemetry spans, E8's context, and the outbound PROXY v2 header, so the original client survives
      two hops. Inbound TLVs are not forwarded; the outbound header carries this listener's own `0xE0` TLV as today.
- [ ] E9.4 Persist the settings (typed columns), expose them in the management API, OpenAPI, settings import and
      composer, and the dashboard listener view (14 locales). Listener changes remain restart-required.
- [ ] E9.5 Tests: valid, truncated, oversized, slow, and spoofed headers; untrusted peers; `LOCAL`; IPv4 and IPv6;
      `V2Optional` with and without a header; a two-hop chain (Switchboard to Switchboard to a recording TCP origin
      that parses the PROXY header) preserves the client's address and port.

Product surface: library; database (both drivers, migration, session history columns); management API, OpenAPI,
`/listeners` description; settings import and composer; dashboard (listener form and TCP session detail, 14
locales, tests); Postman (settings and TCP sessions); telemetry; docs (README Listeners, `docs/HIGH_AVAILABILITY.md`,
`docs/REST_API.md`, `docs/ANALYTICS.md` session fields, `docs/DASHBOARD-GUIDE.md`, `src/CLAUDE.md`); changelog; tests.

Acceptance criteria: through the two-hop chain, the recording origin sees the test client's real address and port.

Log:

### E10. Programmatic origin status and drain

Status: Done on `feature/v7.1-embed`, pending the Compat run after merge · Serves: embedders that disable the management API · Depends on: E1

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

Status: Not started · Depends on: E1 to E10

- [ ] E11.1 Extend `src/SampleApplication` (or add `src/SampleGateway`) with a small multi-tenant gateway: a static
      token table, a decision hook that answers 401 and 403, a path rewrite, a JSON response transform, a WebSocket
      interceptor that renames a field, and a TCP handler that requires a password line.
- [ ] E11.2 Write `docs/EMBEDDING.md`: lifecycle, hook order, every hook's contract and failure behavior, body and
      response limits, cache and compression interplay, multiple instances (D9), and the security checklist for
      embedding hosts (disable management or set a real token, no default admin, history redaction, `State` never
      logged).
- [ ] E11.3 Update `README.md` (an "Embedding" section linking the guide), `docs/POLICIES.md` (pipeline order),
      `docs/HIGH_AVAILABILITY.md` (inbound PROXY, D9), `docs/DOCKERHUB_README.md` (inbound PROXY only),
      `src/CLAUDE.md`, `src/SampleApplication/README.md`, and the Postman collection for the new management fields.

Acceptance criteria: a developer can build the sample from the guide alone, and every guide example compiles in a
test.

Log:

### E12. Benchmarks for hook overhead

Status: Not started · Depends on: E3 to E9

- [ ] E12.1 Add arms to the benchmark harness: no hooks (must match the E0 baseline within noise), an empty
      decision hook, a buffered body plus response transform at 4 KiB, a WebSocket interceptor that forwards
      unchanged, a TCP handler that relays unchanged, and inbound PROXY v2 on.
- [ ] E12.2 Record hypotheses before round 0 in `docs/BENCHMARKING.md`: no-hook arm within 2 percent of baseline
      throughput; empty decision hook adds under 50 microseconds at p50; pass-through TCP handler within 10 percent
      of the byte relay.
- [ ] E12.3 Run rounds, store results in `benchmarks/results/` and `benchmarks/RESULTS.md`, and add the no-hook arm
      to `benchmarks/ci-gate.sh` (CI `bench-gate`) as a regression gate.

Acceptance criteria: results recorded with provenance; the no-hook arm shows no regression.

Log:

### E13. Release

Status: Not started · Depends on: E0 to E12 (every item; there is one release)

- [ ] E13.1 **[HUMAN]** Confirm every item is Done, Deferred, or Dropped and approve the release of 7.1.0 (the
      version was decided on 2026-12-08).
- [ ] E13.2 On `feature/v7.1`, set 7.1.0 everywhere the current version is named (as v7.0.1 did):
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
- [ ] E13.7 Archive this plan to `archive/` with `git mv` when every item is Done, Deferred, or Dropped, and fix
      links to it.

Acceptance criteria: the package is on NuGet, the Compat suite passes against it, and the sample gateway builds
against the package.

Log:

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

- 2026-12-08, E1.3 and E1.4: shipped early in v7.0.1 instead of 7.1.0, because the banner exposed secrets and the
  ignored assignment was a defect.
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
