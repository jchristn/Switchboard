# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

### Build
```bash
# From the src/ directory
dotnet build Switchboard.sln
```

### Run Tests

Tests use the [Touchstone](https://github.com/jchristn/touchstone) runner-agnostic descriptor
framework. All test cases live once in **Test.Shared** and are executed through three runners:

```bash
# Console runner (colored, tabular output; optional JSON export)
dotnet run --project Test.Automated
dotnet run --project Test.Automated -- --results results.json
dotnet run --project Test.Automated -- --unit      # network-free suites only (fast)

# xUnit runner (fact-style + per-case theory rows)
dotnet test Test.Xunit

# NUnit runner (fact-style + TestCaseSource rows)
dotnet test Test.Nunit
```

Integration suites bind real loopback TCP ports (each harness allocates random free ports for the
proxy and its origins), and runner parallelization is disabled. The `--unit` flag runs only the
network-free suites (models, settings, routing and route matching, telemetry units, settings import,
configuration reload, client CRUD, and request-history capture).

Database provider: the suites run against SQLite by default. `--provider postgresql` runs the same suites
against PostgreSQL; the `SWITCHBOARD_TEST_POSTGRES` environment variable holds a connection string whose user
may create databases (the xUnit and NUnit hosts read the provider from `SWITCHBOARD_TEST_PROVIDER` instead).
Every `TempDatabase` and `ProxyHarness` creates its own `sbtest_<guid>` database and drops it afterwards
(leftovers are dropped when the process exits). A missing variable, an unknown provider, or a server that
cannot create a database exits with code 3 instead of falling back to SQLite. Locally:

```bash
docker run -d --rm --name sb-pg -e POSTGRES_PASSWORD=sbtest -p 127.0.0.1:55432:5432 postgres:17
export SWITCHBOARD_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Password=sbtest;Database=postgres"
dotnet run --project Test.Automated -- --provider postgresql
docker rm -f sb-pg
```

Tests that need a database go through the provider: `TempDatabase` (or `TestDatabaseLease` for a database
with no driver open yet), and `ProxyHarness.Database` for the daemon's database (`CreateDriver`,
`OpenDriverAsync`, and the `database:` constructor argument to share one database between two harnesses).
Raw SQL that bypasses the driver uses `ExecuteRawAsync`, `ScalarRawAsync`, `CountColumnsAsync`, and
`CountTablesAsync`, which pick the provider's catalog. A case that can only run on SQLite (pragmas, the SQLite
orphan-row repair) sets `skipReason: TestDatabaseProvider.SqliteOnly("why")`. CI runs the suites once per
provider: the `test` job on SQLite and the `Provider matrix (postgresql)` job with a PostgreSQL service container.

Test conventions:

- Suites live in `Test.Shared/Suites/` as `public static class XxxSuites` exposing
  `IReadOnlyList<TestSuiteDescriptor> All`, and are registered in `Test.Shared/SwitchboardSuites.cs`. Suite
  ids must be unique, and case ids unique within a suite (duplicates throw).
- v6 policy coverage lives in `Test.Shared/Suites/V6*.cs` (one file per area, network-free unit suites and
  integration suites kept separate). Shared helpers for policy tests are in `Suites/PolicyTestKit.cs`
  (`Case`, `AsyncCase`, `Nvc`, `Facts`, `ManualClock`); assertions are in `Check.cs`.
- Integration tests boot a real daemon through `Test.Shared/Harness/ProxyHarness` with `OriginHost` origins
  on ports from `TestPorts.Next()`. The harness has one HTTP listener (`default`, `Url`) and the management API on
  its own port (`ManagementUrl`; `UrlForPath` picks the listener a path is served on). Use generous timing
  margins; no tight timing assertions.
- The `Compat` suite (`Suites/CompatSuites.cs`, goldens in `Suites/CompatGoldens.cs`) is the compatibility contract
  of the 7.1.0 work (D1 and E0 in `archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md`). `Harness/CompatHarness` runs one daemon with a
  7.0.1 configuration: one endpoint per policy area on its own `/c/<area>/` prefix, an h2c listener for gRPC, and two
  TCP endpoints (one with PROXY v2). `CompatRecordingOrigin` records each request as parsed from the wire and answers
  with fixed bytes; `CompatRawClient` writes exact request bytes and parses the response; `CompatWire` compares heads
  (start line and every header in wire order, case included) and bodies with the goldens. Normalized, and only
  these: the values of `Date`, `x-sb-request-id`, `traceparent`, and `tracestate`, chunk boundaries (bodies compared
  decoded), and the values a case names (rate limit waits, cache `Age`, the affinity cookie value, gzip
  `Content-Length`, gRPC header order). Every 7.1 item reruns it unchanged. Never assign a hook or set a post-7.0.1
  setting in it; a golden changes only for an approved change of behavior, with the reason in the commit. To cover
  another 7.0.1 area, add an endpoint in `CompatHarness.BuildEndpoints` and a case, and record its golden from a
  7.0.1 run.

### Run Switchboard Server (Standalone)
```bash
# Build first
dotnet build Switchboard.Server/Switchboard.Server.csproj

# Run from output directory
cd Switchboard.Server/bin/Debug/net10.0
dotnet Switchboard.Server.dll

# Server reads configuration from sb.json in the current directory
```

Command line (7.4.0, `Switchboard.Server`): `ServerCommandLine.Parse` picks the command; no arguments or
`--settings=<path>` / `--settings <path>` run from the file as before (unknown arguments are ignored with a note).
`proxy --from <[host]:port> --to <url> [...] [--management[=port]] [--lb <mode>]` runs `QuickProxy.BuildSettings`
(one listener, endpoint `quick-proxy` with `/{*path}` for every method, origins `origin-N` health checked every 5 s
with `ExpectedStatusCodes` `200-499`, SQLite `:memory:`, no log file) with `QuickProxy.BuildHostOptions` (no settings
file, secrets not persisted). `validate [path] [--json]` is `ValidateCommand.Run`: `SettingsFileLoader.Load` (exit 2
when the file cannot be read or parsed), then `SwitchboardSettingsValidator.Validate` (Core, public: legacy sections as
`DeprecatedSetting` warnings, `ConfigurationProjection.CheckIdentifiers`, `ConfigurationValidator.Validate` with the
settings, `InvalidGlobalPolicy`, `InvalidAcmeSettings`; no port probe, no database), exit 1 on errors. All printing is
in the Server project. `Test.Shared` references the Server project (`InternalsVisibleTo`); tests `V74Unit_Cli`,
`V74Int_Cli` (`Suites/V74CliSuites.cs`).

### Package for NuGet (Switchboard.Core and Switchboard.Scripting)
```bash
# From the repository root: clean Release build, pack to artifacts/nuget/<version>/, check the package
scripts/pack-release.sh          # refuses uncommitted changes; --ci skips that check
```
Never use `dotnet pack --no-build` and never upload from `Switchboard.Core/bin/Release`: the 7.2.0 package shipped
the 7.1.0 assembly that way. `scripts/check-package.py` checks the package (assembly versions and commit, API
markers from `scripts/package-api-markers.json`, documentation members, PDB id). A release that adds public API adds
markers for its version in the same commit as the version change. Release steps: `docs/CONTRIBUTING.md`, Releasing.

### Docker
```bash
# Local image, from src/:
docker build -f Switchboard.Server/Dockerfile -t switchboard:dev .
# Release images, from the repository root: these PUSH the tag and `latest` to Docker Hub
./build-server.sh v7.6.1      # also build-dashboard.sh, build-all.sh

# Run with Docker Compose (from Docker/ directory)
compose-up.bat    # Windows
compose-up.sh     # Linux/Mac

# Stop Docker Compose
compose-down.bat  # Windows
compose-down.sh   # Linux/Mac

# Shared response cache store variants (full stack plus the store; settings in Docker/cache/<name>/)
docker compose -f compose.redis.yaml up -d            # Redis
docker compose -f compose.pepperx-ram.yaml up -d      # PepperX Memory mode (REST)
docker compose -f compose.pepperx-disk.yaml up -d     # PepperX Durable mode (REST)
docker compose -f compose.pepperx-ram-resp.yaml up -d # PepperX Memory mode via the Redis store
docker compose -f compose.pepperx-disk-resp.yaml up -d
```

## Architecture

Switchboard is a lightweight application proxy that combines reverse proxy and API gateway functionality with a Layer 4 TCP proxy. The solution is structured as follows:

### Core Components

- **Switchboard.Core**: The main library containing all proxy logic, designed to be embedded in applications or used standalone
- **Switchboard.Server**: A standalone executable server that uses Switchboard.Core
- **Switchboard.Scripting**: Python, JavaScript, and C# (v7.6.0) decision hooks from script files (v7.5.0), a separate NuGet package so the core has no interpreter dependencies
- **Test.Benchmark**, **Test.BenchmarkHost**: the benchmark harness and the daemon its hook arms run
- **LoadGenerator**: sends traffic to a running gateway
- **Test.Shared**: All test suite descriptors (Touchstone.Core only) plus the integration harness (proxy daemon + origin hosts). Single source of truth for coverage.
- **Test.Automated**: Console test runner using Touchstone.Cli
- **Test.Xunit**: xUnit host over the shared descriptors (Touchstone xUnit adapter)
- **Test.Nunit**: NUnit host over the shared descriptors (Touchstone NUnit adapter)
- **SampleApplication**: The minimal embedding example: a daemon built from a settings object, with load-balanced routes over three Watson origins
- **SampleGateway**: The full embedding example (v7.1.0): a multi-tenant gateway with its own origins that uses every hook (decision with 401/403 and rewrites, request body rewrite, JSON response and SSE event transforms, WebSocket interceptor, TCP session handler with `TcpRelay.PumpAsync`, completion callbacks, in-process drain). `docs/EMBEDDING.md` quotes its code between `// guide:begin <name>` and `// guide:end <name>` markers; `scripts/check-embedding-guide.py` (CI `api-docs` job) fails when a guide block after an `<!-- example: <name> -->` comment differs from its region, a region is unused, or a marker is unmatched. Change a region and the guide in the same commit. `Test.Shared` references the project; `V71Unit_EmbeddingGuide` and `V71Int_EmbeddingGuide` (`Suites/V71EmbeddingGuideSuites.cs`) run it end to end on loopback ports

### Key Classes

- **SwitchboardDaemon**: Main entry point: validates listeners, starts one `GatewayListener` per `Listeners.Http` entry
  and the management listener (`ManagementWebserver`), and stops them on dispose. `StopAsync` is the graceful
  shutdown: `InstanceReadiness.BeginShutdown`, wait `Shutdown.ReadinessGraceMs`, `StopAccepting` on every
  gateway listener and every `Drainables` entry, then wait up to `Shutdown.DrainTimeoutMs` for them to be idle.
  `Dispose` does the same without the grace period. `Switchboard.Server` calls `StopAsync` on SIGTERM and Ctrl+C.
  Lifecycle (7.1.0 E1): `SwitchboardDaemon(settings)` is `SwitchboardDaemon(settings, new SwitchboardHostOptions())`.
  The constructor runs `InitializeGlobals` (logging, the E1.5 `AdminTokenRequired` check, listener validation and
  port probe, database and schema, analytics recorder and flush objects, the secret key, default admin, settings
  import, `ConfigurationReloadService` and its first reload, endpoint and TCP endpoint warnings, the
  `OriginExpansion` object). With `AutoStart` (default) it then runs `StartServicesAsync`; otherwise `StartAsync`
  does (once; it probes the ports again first). `StartServicesAsync` is everything that binds or runs in the
  background, in the 7.0.1 order: analytics flush start (only when `Analytics.Enable`), telemetry, health checks, reload monitor, gateway (then `ApplyCallbacks`, the `HookHandlerNotRegistered` check, and the gateway's `Completion`), DNS
  expansion pass and loop, response cache, shared state, OpenAPI, request history, management service and history,
  ACME, HTTP listeners, TCP session writer, TCP proxy (its `Completion`, then `ApplyCallbacks`) and listeners, analytics query, management listener,
  healthcheck file, ACME listener and loop, gauge sampler and storage, then `_Started` and `Readiness.MarkStarted`.
  A new service with a background loop or a socket goes in `StartServicesAsync`; one the host must reach before
  `StartAsync` goes in `InitializeGlobals` and must not start anything. `StartAsync` failing disposes the daemon.
  Host options: `SeedDefaultAdmin`, `PersistGeneratedSecrets` (the path given to `SecretEncryptionKeyLoader`), and
  `SettingsFilePath` (passed to `ManagementService`; null sets `ManagementService.SettingsFileDisabled`, so
  `PUT /settings` is `409 SettingsFileDisabled`). `SettingsImportService` still runs with a null path: it copies the
  settings object, not a file. Tests: `V71Unit_Embedding`, `V71Int_Embedding` (`ProxyHarness` takes `hostOptions`
  and `beforeStart`)
- **Configuration in code (7.1.0 E2)**: `SwitchboardDaemon.ApplyConfigurationAsync(SwitchboardConfiguration)` projects
  the configuration to rows (`ConfigurationProjection.ToRows`, the same mapping as `SettingsImportService`), checks it
  (`ConfigurationProjection.CheckIdentifiers` plus `ConfigurationValidator.Validate`, the code behind
  `POST /config/validate`; each `ConfigurationIssue` keeps the route's item in `Detail`, so that response is
  unchanged), throws `SwitchboardConfigurationException` on any error, then calls
  `ConfigurationReloadService.ReplaceAsync`: `IDatabaseDriver.ReplaceConfigurationAsync` (one transaction in
  `DatabaseDriverBase`, per-driver `ConfigurationColumnValues`; origins keep `created_utc` and their drain; every row
  marked `settings_file`) and then the baseline swap (kept origins reuse their runtime object) and a reload, all under
  `_ReloadGate`, which `ReloadAsync` also takes. `ReplaceAsync` returns the exception of a reload that failed after
  the commit (test seam `AfterReplaceCommitted`) instead of throwing; it clears `_LastSignature` so the next poll
  retries, and the daemon turns it into a `ConfigurationReloadPending` warning. Applied resources are the new baseline, so `IsSettingsFile*` reports
  them as settings-file resources. In memory: `Database.Filename` `:memory:` (`DatabaseSettings.InMemoryFilename`);
  `SqliteDatabaseDriver` renames it to a private shared-cache memory database `sb-<guid>` held open by the driver's
  one connection (`IsInMemory`; both checks use `DatabaseSettings.IsInMemoryDataSource`, trimmed, any case). Loops of what is off do not run (`SwitchboardDaemon.StartLoopsInUse`, at start and
  from `ManagementService.SettingsApplied` after `PUT /settings`): analytics flush and sampler only with
  `Analytics.Enable`, storage measurement with analytics or any history on, TCP session and management history
  writers and cleanup lazily (`EnsureStarted`, also on the first `Submit`); each service has `IsRunning`. Tests:
  `V71Unit_Configuration`, `V71Int_Configuration`
- **SwitchboardOrigins (7.1.0 E10)**: `SwitchboardDaemon.Origins`, created in `InitializeGlobals`: `List`,
  `GetDrainStatusAsync`, `DrainAsync`, `UndrainAsync`, `WaitForIdleAsync`. `ManagementService.Drain.cs` resolves
  `{guid}` and calls its internal `FindTargetAsync`, `SetDrainAsync`, and `Describe` (the daemon assigns
  `ManagementService.Origins`), so the routes and the methods cannot diverge. Tests: `V71Int_Origins`
- **InstanceReadiness** (`Services/InstanceReadiness.cs`): `Starting`, `Ready`, `Drained`, `ShuttingDown`
  (`InstanceStateEnum`); answers `/_sb/ready` (`Constants.ReadinessPath`) on every listener. Drain and undrain via
  `ManagementService.Listeners.cs` (`/instance`, `/instance/drain`, `/instance/undrain`)
- **DrainableRegistry** (`SwitchboardDaemon.Drainables`): `IDrainable` (`StopAccepting`, `ActiveCount`,
  `WaitForIdleAsync`) entries stopped and awaited at shutdown. `IListenerHost` (an `IDrainable` with
  `ListenerId`, `IsBound`, `EndpointCount`) is how a TCP listener host reports to the listener API
  (`ManagementService.DescribeListeners`, `/listeners`)
- **GatewayListener** (`Services/GatewayListener.cs`): one Watson server for one HTTP listener (pre-routing ACME
  challenge answer and body buffering, liveness, readiness, then `GatewayService.InitializeRoutes(server, listener)`),
  with an in-flight request count for graceful shutdown (`IDrainable`). Its Watson server runs on a token the
  listener owns: once stopped and idle (`WaitForIdleAsync`) or disposed it cancels it, closing idle keep-alive
  connections (`Webserver.Stop` alone leaves them open). While drained or shutting down, or after `StopAccepting`,
  requests get `ctx.Request.Keepalive = false` (Watson then sends `Connection: close` and closes after the
  response). The management listener does the same at shutdown (`_ManagementConnections`, closed after the drain wait)
- **ListenerValidator** (`Settings/ListenerValidator.cs`): listener and management-port rules (one code per rule,
  `ListenerValidationIssue`); `ListenerConfigurationException` stops startup
- **SwitchboardSettings**: Configuration object containing endpoints, TCP endpoints, origin servers, listeners, and the management listener settings
- **SwitchboardCallbacks**: Hooks for custom authentication, authorization, and request processing. Since 7.1.0: `DecideRequest` (the decision hook, run for endpoints whose `Hooks.DecisionHandler` names a key), `DecideUnmatchedRequests`, `LegacyDenialStatus`, `TransformResponse` and `TransformEvent` (response transforms a decision asks for with `ResponseMode`), `HookTimeoutMs`, `WebSocketInterceptors` (factories by `Hooks.WebSocketInterceptor` key; an unresolved key answers the upgrade with 503), `TcpSessionHandlers` (TCP session handler factories by key, for TCP endpoints whose `Handler` names the key), `RequestCompleted` and `TcpSessionCompleted` (completion callbacks with `GatewayRequestSummary` and `TcpSessionSummary`, off the request path through a bounded queue), `CompletionQueueCapacity`. Endpoints name hooks by key in the `Hooks` policy (`EndpointHooksPolicy`); a key the process cannot resolve answers 503 and is reported as `HookHandlerNotRegistered` (`HookHandlerValidator`) in the start step (`StartServicesAsync`, `WarnUnresolvedHooks`: decision handlers, WebSocket interceptors, TCP keys), on `Callbacks` assignment after the start, and by `ConfigurationValidator` (`/config/validate` and `ApplyConfigurationAsync`). See `docs/EMBEDDING.md`.
  `SwitchboardDaemon.Callbacks` can be replaced after construction: the setter (under `_CallbacksLock`) calls
  `ApplyCallbacks`, which pushes the instance to `GatewayService.SetCallbacks` (HTTP and WebSocket upgrades) and
  `TcpProxyService.Callbacks` (TCP session handlers and the TCP completion callback). The start path calls
  `ApplyCallbacks` again right after it creates the gateway and the TCP proxy, so callbacks assigned before
  `StartAsync` reach both. Consumers read it once per use into a local, so an assignment applies to requests and
  connections that start after it. Null installs an empty instance. Library code never writes to standard output (the
  first-start admin notice is one log warning
  without the password or token; `V7Int_Embedding` checks it)
- **ApiEndpoint**: Defines API routes with authentication requirements and URL rewriting rules
- **OriginServer**: Backend server configuration with health checking and rate limiting
- **GatewayService**: The request pipeline (`DefaultRoute`, `OptionsRoute`, `ProxyRequest`, `ProxyWebSocketAsync`)
- **RouteMatcher**: Parses route/rewrite patterns (cached `UrlPattern`s from UrlMatcher) and picks the endpoint for a request: host tier and match conditions (`FindEndpoint(endpoints, method, url, facts)`; an endpoint has conditions when `MatchConditions` is non-empty or `Match` is set, and both must hold through `MatchExpressionEvaluator.Matches`), then catch-all (`{*name}`) precedence
- **OriginSelector**: The origin selection pipeline (pinning, canary, availability, priority, cookie, sticky rendezvous hash, mode)
- **HealthCheckService**: Monitors origin server availability (with `HealthProbeEvaluator` for `HealthCheckRules`); the daemon disposes it in `StopAsync` and `Dispose` (`StopHealthChecks`), so probes stop with the daemon
- **ManagementService**: The management REST API, including policy validation (`400`) and settings hot-apply

### Listeners and the management listener (v7)

Gateway traffic and the management API are served by separate sockets. `README.md` (Listeners) and
`docs/V6_TO_V7_MIGRATION.md` describe the user-facing rules; the code is the spec.

- `Listeners.Http`: one `GatewayListener` (one Watson server) per entry. Endpoints name the listeners they serve in
  `ApiEndpoint.Listeners`; an empty list serves every HTTP listener. An endpoint whose listeners are all absent on
  this instance is inactive here, not invalid (`EndpointListenerNotFound` is a `/config/validate` warning), so
  instances with different listener sets can share one database.
- `Listeners.Tcp`: one `Tcp/TcpListenerHost` per entry, each served by exactly one `TcpEndpoint`.
- The management listener (`Management.Hostname`, `Port` 9000, `Ssl`; `SwitchboardDaemon.ManagementWebserver`)
  carries the management API under `Management.BasePath`, the management OpenAPI document, the gateway OpenAPI
  document, and Swagger UI. None of these paths are reserved on gateway listeners. A legacy `Webserver` section is
  read as the management bind settings with a deprecation warning (`ApplyLegacyWebserver`).
- `/_sb/health` and `/_sb/ready` answer on every HTTP listener and on the management listener. ACME HTTP-01
  challenges are answered on every plain-HTTP listener before routing.
- `ListenerValidator` rules, each with its own code: `ListenerIdRequired`, `ListenerIdInvalid`,
  `ListenerIdDuplicate`, `ListenerPortInvalid`, `ListenerAddressConflict`, `ManagementPortInvalid`,
  `ManagementPortConflict` (the management port cannot be a gateway port), `HttpListenersRequired` (endpoints exist
  but `Listeners.Http` is empty: startup stops with a message pointing at `V6_TO_V7_MIGRATION.md`), and the
  warnings `ListenerWithoutEndpoints`, `EndpointListenerNotFound`, and `EndpointListenersNotFound`.
- `ListenerPortInUse` (startup only, `SwitchboardDaemon.CheckPortsNotInUse` after validation and before any bind):
  `Settings/ListenerPortProbe` connects to each HTTP, TCP, and management listener's address on its port (127.0.0.1
  and ::1 for a wildcard or `localhost`); an answer is another process, reported as a bind-style
  `ListenerConfigurationException` naming the listener. macOS and Windows would let a specific address bind beside
  a wildcard one.
- Listeners are read at startup; a change needs a restart. `PUT /settings` accepts listener changes (saved for the
  next start; `Ssl.PfxCertificatePassword` is masked in `GET /settings` and kept by listener `Id`). The listener
  API (`ManagementService.Listeners.cs`, `/listeners`) describes what is bound now.
- Renames (L4.4c): `PUT /settings` `ListenerRenames` changes stored endpoint and TCP endpoint references in one
  transaction (`IDatabaseDriver.RenameListenerReferencesAsync`), then records the rename in the daemon's
  `ListenerAliasMap` (`SwitchboardDaemon.ListenerAliases`, shared with `GatewayService` and `TcpProxyService`): the
  running listener answers to its new Id too (`RequestFacts.ListenerAlias` in `RouteMatcher`, alias lookup in
  `TcpProxyService.FindEndpoint` and its drain sweep) until a restart binds it under the new Id. `ListenerId` in
  facts, history, telemetry, and analytics stays the running Id. Settings-file endpoints and TCP endpoints that name
  the listener are renamed in the file in the same write (`SettingsFileComposer`); the `409`
  `ListenerRenameSettingsFileReference` remains only without a settings file on disk. `DescribeListeners` resolves a
  configured Id to its running listener through `ListenerAliasMap.RunningIdFor` (`ListenerInfo.RenamedFrom`, `Bound`
  from the running listener), and `GET /listeners/{id}/references?to=` reports `RenameConflicts` for the dashboard hint.

### Policies (`Switchboard.Core/Policies`, namespace `Switchboard.Core.Policies`)

v6 request policies. The source files are the spec; `docs/POLICIES.md` documents every field.

- Endpoint policy surface: `IEndpointPolicies` (implemented by `ApiEndpoint` and `ApiEndpointConfig`):
  `Hosts`, `MatchConditions`, `Match` (7.4.0), `HeaderRules`, `RateLimit`, `Cors` (null inherits `SwitchboardSettings.Cors`),
  `Affinity`, `Authentication` (`ApiKey`, `Jwt`, `Basic`, `ForwardAuth`, `InvokeCallback`), `IpFilter`, `Maintenance`, `RetryPolicy`,
  `Timeouts`, `Compression`, `Cache`, `PinningRules`, `History` (null inherits; resolved by
  `HistoryPolicyResolver.Resolve(endpoint, listenerDefault)`), `LoadBalancingKey` (7.4.0, `LoadBalancingKeyPolicy`, the
  key of the `Hash` mode), `Action`/`Respond`/`Redirect` and `ResponseRules` (7.4.0, see Request Flow 9b and 15b).
  Origin surface: `IOriginPolicies` (`HealthCheckRules`, `Connection`; `Connection.Srv` is
  `OriginSrvSettings`, 7.4.0).
- Copying between runtime and config objects goes through `PolicyCloner`; persistence serializes the whole
  set through `EndpointPolicySet` / `OriginPolicySet` into one `policies_json` column. `Credential.ApiKeyEndpoints`
  is stored in `api_key_endpoints`. A new policy field therefore needs no new DB column, only the model,
  `PolicyCloner`, `PolicyValidator`, `PolicySchemaBuilder` (OpenAPI), and docs.
- Match expressions (7.4.0): `ApiEndpoint.Match` (`MatchExpression`: exactly one of `All`, `Any`, `Not`, `Condition`)
  is evaluated by `MatchExpressionEvaluator` (short-circuits; an invalid node is false; recursion capped at
  `PolicyValidator.MaxMatchExpressionDepth` 8, so a cycle built in code is safe) and validated by
  `PolicyValidator.ValidateMatchExpression` (depth, `MaxMatchExpressionNodes` 128, empty groups, conditions; every
  message starts with `Match.` or `Match:`, which `ConfigurationValidator` maps to `InvalidMatchExpression`). Leaves
  are `MatchCondition`s, which gained the sources `Method`, `Path`, `Host`, `ClientIp` (no name;
  `MatchConditionEvaluator.UsesName`) and the operator `Cidr` (`IpAddressMatcher`, cached per value). Regexes are
  cached per pattern and built with `RegexOptions.NonBacktracking` when the pattern allows; flat `MatchConditions`
  fall back to the backtracking engine (100 ms timeout) for patterns it does not support, while expressions reject
  them (`IsValidRegex(pattern, requireNonBacktracking: true, ...)`). Only endpoint routing uses conditions. Tests:
  `V74Unit_MatchExpressions`, `V74Int_MatchExpressions` (`Suites/V74MatchExpressionSuites.cs`)
- Evaluators are stateless static classes (`HostMatcher`, `MatchConditionEvaluator`, `MatchExpressionEvaluator`, `HeaderRuleApplier`,
  `HeaderTemplate`, `CorsEvaluator`, `ClientAddressResolver`, `IpAddressMatcher`, `RequestKeyResolver`,
  `RendezvousHasher`, `ErrorResponseRenderer`, `HealthProbeEvaluator`, `ApiKeyAuthenticator`). Stateful,
  thread-safe services: `RateLimiter`, `RetryBudget`, `JwtAuthenticator` (JWKS cache), `BasicAuthenticator`
  (verification cache), `ForwardAuthenticator` (subrequest pools, success cache), `CachedCredentialLookup`,
  `OriginHttpClientCache` (pooled `SocketsHttpHandler` per origin, no redirects, no cookies), `AffinityCookieCodec`.
  `OriginTls` applies origin `Connection.Tls` (validation, private CA, server name, client certificate) to the
  proxy handler, the health check handler, and WebSocket tunnels; `ServerName` is also sent as `Host`, because
  the handler takes SNI from the Host header. When the origin `Host` differs (a request `HeaderRules` Host rule,
  else endpoint `PreserveHost`; `GatewayService.OriginHostOverride`, also used by WebSocket tunnels) and does not
  name the origin's own server (`OriginTls.HostNamesServer`; when it does, the default pool is used, HTTP/3
  included), an https origin goes through `OriginHttpClientCache.GetOwnTls`: a separate pool whose
  `ConnectCallback` does the TLS handshake with the origin's own name (`OriginTls.ServerName`) and returns the
  `SslStream`, which the handler uses as is for the `https` URI (so HTTP/2 sends `:scheme https`; ALPN decides h2
  or http/1.1; the handler pools per `Host`). HTTP/3 becomes HTTP/2 there (`OriginProtocolSelector.FitOwnTls`;
  .NET makes QUIC connections with no callback and takes their SNI and `:authority` from `Host`), counted in
  `switchboard_origin_http3_downgrades_total` with a warning at most hourly per origin. Test origin: `SchemeEchoHttp2Origin`.
  The default pool's `ConnectCallback` also makes the TLS connection for https requests (same options, server name
  from `SslOptions.TargetHost`, else the `Host` header, else the URI; ALPN as the handler would), so analytics times
  `originTls` (`OriginConnectObserver`); `Analytics/OriginQueueTimeListener` reads .NET's
  `http.client.request.time_in_queue` for the request named in its `AsyncLocal` around `SendAsync` and adds it to
  `originPoolWait`. `ClientBodyContent` enforces endpoint `MaxRequestBodySize` (a `long`;
  0 is no limit) on streamed bodies (`RequestBodyTooLargeException`; the gateway answers 413, `RESOURCE_EXHAUSTED`
  on gRPC); with a known length it sends `Content-Length`, and `OnStarted`/`OnCompleted` pause and restart the
  response headers timer around a streamed upload (not gRPC).
  `RequestDecompressor` decodes request bodies for `Compression.DecompressRequests`: buffered bodies once, early in
  `DefaultRoute` (`ProxyAttemptState.DecodedRequestBody`), chunked ones while streaming (wrapping the
  `ClientBodyContent` reader; `ClientBodyContent.Malformed` leads to 400). The client's `Content-Encoding` is not
  forwarded when `ProxyAttemptState.RequestCodings` is set.
- Origin TLS tests (`V6OriginTlsSuites`) mint a CA per run. Watson rejects client certificates the OS does not
  trust, so the mutual TLS origin is a small `SslStream` server. HTTP/3 cases skip without QUIC (macOS); run them
  on Linux with libmsquic (the SDK image plus `apt-get install libmsquic` from packages.microsoft.com).
- `RequestFacts` is the per-request view (resolved client IP, peer IP, scheme, host, port, headers, query,
  cookies, route parameters, endpoint, origin, identity, listener ID) used by templates (`{listener}`), key sources,
  and conditions.
- `PolicyValidator` validates endpoint, origin, and global policies (management API `400`, `/config/validate`
  codes `InvalidEndpointPolicy` / `InvalidOriginPolicy`, warnings at startup and reload). Numeric fields are
  clamped in their setters, not validated.
- `UpgradeTunnel` implements the WebSocket tunnel (raw HTTP/1.1 upgrade relay). With `TunnelOptions.MessageRelay`
  (internal, set for `Hooks.WebSocketInterceptor` endpoints since 7.1.0) a `101` is handed to that relay instead of
  the byte pump, with the bytes read past the origin's response head (the origin's first frames, never written to the
  client).
- Request history: the gateway calls `RequestHistoryCaptureService.Submit(context, listenerDefault)` in
  `DefaultRoute`'s finally block, with the request's `HttpListenerSettings.History` as the listener default, and
  records `ListenerId` (`request_history.listener_id`, filter `listener`). It decides with `HistoryPolicyResolver.Decide` (sampling, errors kept) and
  queues the record on a bounded channel (`RequestHistory.QueueCapacity`) read by one background writer; a
  full queue drops the record. The writer takes up to `BatchSize` records (waiting up to `BatchMaxWaitMs`),
  reads endpoint and origin configs once per batch (`ConfigLookup`), and stores them with
  `IRequestHistoryMethods.CreateManyAsync` (`IDatabaseDriver.InsertRequestHistoryBatchAsync`: one transaction;
  SQLite reuses one prepared statement, PostgreSQL sends an `NpgsqlBatch`); a failed batch is retried per record. `FlushAsync` waits for the queue to drain (tests). `EndCaptureAsync` still
  writes directly. Outcomes go to `switchboard_history_records_total`.
- Request history redaction (7.4.0): `Policies/HistoryRedactor` applies `RedactionRule`s (`Target` RequestHeader,
  ResponseHeader, QueryParameter, ClientIp, Path, RequestBody, ResponseBody; `Action` Delete, Hash, Mask, Replace)
  from `RequestHistory.Redaction.Rules` (`Settings/RequestHistoryRedactionSettings`, with the masked `HashKey`) and
  then the effective `HistoryPolicy.Redaction` (`HistoryRedactionPolicy`; `ReplaceGlobalRules` drops the global
  rules). `SecretRedactor` still runs first inside `RedactHeaders`/`RedactQuery`/`RedactUrl`. `BuildRecordAsync`
  builds one redactor per record (`RequestCaptureContext.Policy` carries the resolved policy) and stores the marks
  as JSON in `request_history.redactions` (`DatabaseDriverBase.SerializeRedactions`; added by a guarded migration in
  both drivers) and `RequestHistory.Redactions`. Hash is `hmac:` + 16 hex of HMAC-SHA256; the key is `HashKey`, else
  HKDF from `Management.SecretEncryptionKey` (`RequestHistoryCaptureService.HashSecretSource`), else per process
  (startup warning). Regexes are NonBacktracking with a 250 ms timeout and cached. The gateway applies the same
  rules (`GatewayService.RedactorFor`, cached per endpoint in `RequestFacts.Redactor`) to log lines with client
  addresses, paths, or URLs (`DescribeRequestForLog`), the rejection span's `url.path`, slow requests, and the
  `ClientIp` sketch; `Telemetry/RedactingActivityProcessor` rewrites Watson's server spans with the global rules.
  Validation: `HistoryRedactor.Validate` from `PolicyValidator.ValidateEndpoint` and
  `ListenerValidator.ValidateHistoryRedaction` (`RequestHistoryRedactionInvalid`, `ListenerHistoryRedactionInvalid`;
  not part of the startup `Validate`, so bad rules only warn at startup). `PUT /settings` replaces
  `RequestHistory.Redaction` only when the body names it. TCP history ignores `Redaction`. Tests:
  `V74RedactionSuites.cs` (`V74Unit_Redaction`, `V74Int_Redaction`).
- Large bodies (v6.0.1): `Constants.BufferedBodyLimit` (1 MiB). `GatewayService.IsStreamedRequestBody` is true for
  gRPC, chunked uploads, and a declared `Content-Length` over the limit, unless the body was already read
  (`IsRequestBodyBuffered` inspects Watson's private `_DataAsBytes`, since reading `DataAsBytes` would read the
  body). Never touch `ctx.Request.DataAsBytes` on a streamed body. A body the decision hook buffered (E4, up to
  256 MiB since 7.2.0) counts as read, so it is not streamed. A chunked body read for the hook
  (`DecisionBodyBufferUnknownLength`, SB-5) lives in `ProxyAttemptState.HookRequestBody` (complete, sent from memory)
  or `HookRequestPrefix` (replayed before the rest of the chunks), never in Watson's request. Hook buffers reserve
  against the per-daemon `HookBufferBudget` through a `HookBufferLease` that is disposed in a `finally`. `ProxyRequest` streams such bodies
  (`DeclaredLengthReader`/`WithIdleTimeout`), and a request whose streamed body `Started` is never retried
  (`DefaultRoute`) or deferred for a retry. Responses with a `Content-Length` over the limit (or over
  `Cache.MaxEntryBytes` when cacheable) are `largeResponse`: not read, retried unread on a retryable status,
  relayed with `ctx.Response.Send(length, KnownLengthRelayStream)` (or chunked through `StreamingCompressor`
  when compressed). `KnownLengthRelayStream` reports `CanSeek` so Watson's HTTP/2 and HTTP/3 responses stream it
  instead of reading it in full, applies the idle timeout, fails on an early end, and records `OriginFailure`
  (Watson's HTTP/1.1 `Send` returns false for any failure).
- Request body filters (7.3.0 SB-12): `Hooks.RequestBodyFilter` (+ `RequestBodyFilterRoutes`) on the endpoint, a
  `Continue` decision with `RequestBodyFilterMode` `Inspect` or `Transform`, and a delegate from
  `SwitchboardCallbacks.ResolveRequestBodyFilter` (`RequestBodyFilters[key]`, else `FilterRequestBody`).
  `RunDecisionHookAsync` checks the combination (`CheckRequestBodyFilter`; problems are `invalid_decision` 500) and
  stores a `RequestBodyFilterPlan` on `RequestFacts.RequestBodyFilter` when the request has a body.
  `GatewayService.RequestBodyFilter.cs`: `TryFilterBufferedBodyAsync` (region Request-Body-Filter, after request
  decompression) runs the filter over a body in memory before the cache and origin selection, under the hook timeout,
  and keeps the output in `ProxyAttemptState.FilteredRequestBody` (a lease of kind `request_filter`); a streamed body
  gets `ClientBodyContent.Filter` (a `RequestBodyFilterRun`) in `ProxyRequest`, and `SerializeToStreamAsync` runs
  `RequestBodyFilterRun.RunAsync` over a `RequestBodyFilterInput` (the chunk reader, with the size and malformed
  accounting as before). A failed run aborts the upstream request by throwing out of `SerializeToStreamAsync`; the
  retry loop answers through `SendRequestBodyFilterFailureAsync` (never retried, no passive health record), which for
  HTTP/1.1 first drains the rest of the client's body (`LingerOnRequestBodyAsync`, 64 MiB or 5 s) because Watson
  closes the connection as soon as the response is written when the body was not read to its end. `Inspect` output
  is checked against the input length (`invalid_length`). An exception from the client's stream is kept in
  `RequestBodyFilterInput.Failure` and passes through as outcome `cancelled`. Leases are released in the request's
  `finally`. Tests: `V73Unit_RequestBodyFilter`, `V73Int_RequestBodyFilter`, `V71Int_EmbeddingGuide` (blob route).
- HEAD (7.1.0 fix): a proxied `HEAD` whose origin response has a `Content-Length` is sent with
  `ctx.Response.Send(length, KnownLengthRelayStream over Stream.Null)`, so the client gets that length and no body.
  Do not use `Send(long)`: Watson's HTTP/2 and HTTP/3 responses reset its length to 0. HEAD is never compressed
  (`ResponseCompressor.Decide`); a cached HEAD is `Send(entry.Body)`, which Watson frames without a body.

### Response cache (`Switchboard.Core/Caching`, namespace `Switchboard.Core.Caching`)

RFC 9111 shared cache for endpoints with `Cache.Enabled` (`CachePolicy`); the store is global
`SwitchboardSettings.ResponseCache` (`Memory`, `PepperX`, or `Redis`), created once at startup. `docs/CACHING.md`
documents it end to end.

- `HttpCacheRules` (static): Cache-Control parsing, freshness, age, what may be stored (`DecideStore`, with
  the `not_stored` reason labels), conditional matching, vary hashing, and the key layout:
  `{endpoint}|{pathAndQuery}|{scheme}://{host}|` plus `~` for the URL's vary record (JSON list of header
  names) or `#{hash}` for one variant. Key parts escape `%` and `|` (`KeyPart`), so purges are prefix deletes
  (`UrlPrefix`, `PathPrefix`).
- `CachedResponse`: status, content type, end-to-end headers, the origin's (uncompressed) body, and the times
  for age; serialized as `SBC1` + length + JSON header block + body.
- `IResponseCacheStore`: `MemoryResponseCacheStore` (LRU with a byte cap), `PepperXResponseCacheStore`
  (PepperX REST; failures are misses, warned at most once a minute), and `RedisResponseCacheStore`
  (StackExchange.Redis, lazy connect, `BacklogPolicy.FailFast`, `KeyPrefix`, `SCAN` purges with `GlobEscape`;
  also used against PepperX's RESP port). `RedisCacheSettings.Password` is masked by `ManagementService`.
- Live store tests: `V6Int_CacheStores` (`V6CacheSuites.Stores.cs`) with `Harness/CacheStoreFixture` (Redis,
  PepperX Memory and Durable nodes in Docker, shared per process; skipped without Docker).
- `ResponseCacheService`: lookup, store, purge, counters, and miss coalescing (`JoinFillAsync` returns a
  `FillTicket`; the leader's disposal releases waiters). `TryBeginRefresh` hands out one stale-while-revalidate
  refresh lease per key.
- Stale serving: `HttpCacheRules.StaleWhileRevalidateSeconds`/`StaleIfErrorSeconds` (directive over policy, 0
  for must-revalidate, proxy-revalidate, no-cache). A stale-while-revalidate hit is sent by
  `TryServeFromCacheAsync`, which then returns false with `CacheRequestState.RefreshOnly`: the rest of the
  pipeline runs as a cache refresh (`ProxyRequest` uses no client token and returns after storing; errors are
  dropped; `SendErrorAsync` does nothing once a response was sent). stale-if-error keeps the entry in
  `CacheRequestState.Fallback`; `TryServeStaleOnErrorAsync` serves it before 502/503/504, and `ProxyRequest`
  returns `Failed` (setting `ProxyAttemptState.StaleOnErrorStatus`) for a 500/502/503/504 when a fallback
  exists.
- `GatewayService`: `TryServeFromCacheAsync` runs after the WebSocket check and before origin selection
  (`ServeCachedAsync` sends a hit with `Age`, decorations, conditional `304`, and compression). In
  `ProxyRequest`, the client's conditionals are replaced by the stored validators (`ApplyCacheConditionals`),
  a `304` on a stale entry becomes `REVALIDATED`, responses are stored (`StoreResponseAsync`), and `X-Cache`
  is set. `InvalidateAfterUnsafeRequestAsync` runs before the response is sent.
- Management: `ManagementService.Cache.cs` (`GET /cache`, `POST /cache/purge`).

### Shared state (`Switchboard.Core/SharedState`, namespace `Switchboard.Core.SharedState`)

v7 state shared between instances; the store is global `SwitchboardSettings.SharedState` (`Memory`, `PepperX`,
or `Redis`; PepperX is reached over RESP), created once at startup by `SharedStateBootstrap.Start` (wired in
`SwitchboardDaemon`), which sets `GatewayService.SharedRateLimiter` and `GatewayService.LearnedAffinity`.

- `ISharedStateStore`: get, set with TTL, set-if-absent with TTL, increment with TTL, TTL refresh (`RefreshAsync`, 7.4.1), delete; failures throw
  `SharedStateStoreException` (never carries keys). `MemorySharedStateStore` (injectable clock, entry cap),
  `RedisSharedStateStore` (Redis and PepperX; increment is one `MULTI` of `SET NX PX` plus `INCRBY`, since PepperX
  has no scripting), `InstrumentedSharedStateStore` (spans `{store} sharedstate.{op}`, counter, histogram).
  `Caching/RedisConnection` is the multiplexer code shared with `RedisResponseCacheStore`.
- `SharedStateKeys`: `rl|{endpoint}|{windowSeconds}|{digest}|{windowIndex}` and `aff|{endpoint}|{digest}`; client values only as
  truncated SHA-256 digests. Never log keys or learned values.
- `SharedRateLimiter`: `RateLimit.Scope = Shared`; sliding window counter (epoch-aligned windows, rejected
  requests decremented back, `Burst` ignored). On a store failure, `OnStoreFailure` (`LocalFallback` uses the
  per-instance `RateLimiter`; `FailOpen` returns `RateLimitDecision.Enforced = false`, so no headers), and the store
  is skipped for `RetryAfterFailureMs`. A timed-out increment already sent can still run later (over-count, strict
  only, until the window's counter expires); this is documented (S1.5, POLICIES.md "Shared scope") rather than
  prevented: there are no retries, so an idempotency marker would not help, and PepperX has no scripting.
- `LearnedAffinityService`: `Affinity.LearnFromResponseHeader`. Lookup before `FindOriginServer` (step 0b in
  `OriginSelector`, after pinning), `OnSelectedAsync` after the first selection (hit refreshes the TTL, an
  unavailable origin deletes the entry), `LearnAsync` in `ProxyRequest` before the response headers are set,
  `ForgetAsync` after a proxied `DELETE`. Store failures are misses.
- `SharedStateValidator`: `/config/validate` warning `SharedStateNotShared` (and a startup warning) for shared
  limits or learned affinity on the `Memory` store; `StoreWarnings` (startup only) for a PepperX `Password`, which
  PepperX does not check (it has no authentication and no TLS on RESP).
- Tests: `V7SharedStateSuites` (`.cs` unit, `.Integration.cs`, `.Stores.cs` live against Docker through
  `CacheStoreFixture`, and `V7Int_SharedStatePepperX` against a running PepperX named by
  `SWITCHBOARD_TEST_PEPPERX=host:port`, skipped when unset), `Harness/FaultySharedStateStore`.

### Automatic TLS (`Switchboard.Core/Acme`, namespace `Switchboard.Core.Acme`)

In-house RFC 8555 client for `SwitchboardSettings.Acme` (`AcmeSettings`), created once at startup.

- `AcmeClient`: directory, nonces (badNonce retried), account (ToS, contact, EAB via `AcmeJws`), order,
  authorizations, finalize, and the PEM chain download. `AcmeJws` builds flattened ES256 JWS. Authorizations are
  batched: present every challenge, `IAcmeChallengeProvider.WaitUntilReadyAsync` once (DNS propagation), respond to
  all, poll each, clean up all. The DNS-01 order deadline adds `Dns.PropagationTimeoutSeconds`. 7.4.0:
  `OrderCertificateAsync(..., replaces, ...)` sends the ARI `replaces` (retried once without it if refused) and
  `GetRenewalInfoAsync` reads the ARI window (`AcmeRenewalInfo`, certID = base64url(AKI) "." base64url(serial)).
- `IAcmeChallengeProvider`: `HttpChallengeProvider` (pending challenges live in memory and in `AcmeStore`, so
  any instance sharing the database can answer them) and `DnsChallengeProvider` (7.4.0, `dns-01`; TXT value =
  base64url(SHA-256(key authorization)) at `_acme-challenge.{name}`, wildcard prefix dropped; follows a CNAME;
  waits with `Dns/DnsPropagationChecker`). It drives an `IDnsProvider` (public; host-supplied via
  `SwitchboardHostOptions.DnsProvider`, else `Dns/DnsProviderFactory` from `Acme.Dns`).
- `Acme/Dns` (internal, no NuGet deps): `CloudflareDnsProvider`, `Route53DnsProvider` (+ `AwsSigV4Signer`),
  `Rfc2136DnsProvider` (+ `DnsUpdateMessage`, `DnsTsig`), `WebhookDnsProvider` (lego httpreq format), and a small
  DNS client (`DnsMessage`, `DnsWireWriter`, `DnsClient`: UDP then TCP on truncation). Tests drive the HTTP
  providers through an `HttpMessageHandler`, and RFC 2136 and propagation against `Harness/FakeDnsServer`.
- `AcmeChallengeListener`: a second Watson server on `HttpChallengePort` that answers
  `/.well-known/acme-challenge/{token}` and redirects the rest to HTTPS (or 404). Not started when a plain-HTTP
  listener (gateway or management) already uses that port: every plain-HTTP listener answers challenges in
  pre-routing (`AcmeChallengeListener.TryAnswerChallengeAsync`).
- `AcmeStore`: the `acme_records` table (`AcmeRecord`), values encrypted with the `TokenCipher`; the ARI record
  `renewal-info` (`AcmeStoredRenewalInfo`: window, chosen time, next poll) is plain JSON and shared by instances.
- `AcmeCertificateService`: desired names (`HostNames` + endpoint hosts; IPs/single labels skipped, wildcards
  skipped unless `ChallengeType` is `Dns01`), placeholder certificate until issuance, the renewal loop
  (`RenewalDue`, or with `UseRenewalInfo` `EffectiveRenewalDue` from the stored ARI window, refreshed by
  `RefreshRenewalInfoAsync` when its `Retry-After` passes; a past window renews at once), and `Apply`, which assigns
  `SslCertificate` and `SslCertificateChain` (the PEM chain's intermediates, a new collection each time) back to
  back on every target (`SelectTargets`: each HTTP listener with `Ssl.Enable` and no `PfxCertificateFile`, and
  `Management.Ssl` on the same terms). Watson reads both per handshake, so they hot-swap.
- Management: `ManagementService.Acme.cs` (`GET /acme`, `POST /acme/renew`; DNS provider secrets masked in
  `GET /settings` and restored on `PUT` there). Validation: `PolicyValidator.ValidateAcmeDns`. Tests:
  `V6AcmeSuites` and `V74AcmeDnsSuites` (unit, plus integration against Pebble in Docker via
  `Harness/PebbleFixture`, which also publishes challtestsrv's DNS and management ports for DNS-01 and Pebble's
  `set-renewal-info`; skipped without Docker or with `SWITCHBOARD_SKIP_DOCKER_TESTS=1`).
- No OCSP stapling: certificate contexts are built with `offline: true` (Watson's `ServerCertificateProvider` for the
  listener certificate, `CertificateManager` for per-name ones). Watson 8.1.0's `SslSettings.CertificateSelector`
  returns a caller-built `SslStreamCertificateContext`, so stapling (`offline: false`) is now possible but not built.

### Per-name certificates (`Switchboard.Core/Certificates`, namespace `Switchboard.Core.Certificates`, 7.4.0)

`SwitchboardSettings.Certificates` (`CertificatesSettings`: `HostNames`, `Issuer`, `IssuerRules`, `MaxCertificates`,
`CheckIntervalSeconds`, `OnDemand` = `OnDemandTlsSettings`, `InternalCa` = `InternalCaSettings`; `IsActive`, not
serialized). User guide: `docs/CERTIFICATES.md`; local stack: `Docker/tls-local/`.

- `CertificateManager` (`SwitchboardDaemon.Certificates`, created in `InitializeGlobals` after ACME when
  `Certificates.IsActive`, `InitializeAsync` there, `Start` with the ACME loop, disposed before ACME; it needs the
  `TokenCipher`). `InitializeAsync`: load or create the internal CA (`internal-ca:root` and
  `internal-ca:intermediate` in `acme_records`, insert-if-absent so instances agree on one root), load
  `tls_certificates`, issue missing configured names, give TLS targets without `PfxCertificateFile` or ACME an
  internal default leaf (localhost, loopback, the listener host name; a placeholder without the CA), then set
  Watson 8.1's `SslSettings.CertificateSelector` on every target (`SelectTargets`: `Ssl.Enable` listeners and
  `Management.Ssl`). `SelectAsync(sni, localAddress, token)`: exact name (or the local IP without SNI), wildcard
  one label up, then on demand, else null (Watson serves `SslCertificate`/`SslCertificateChain`). Contexts are
  built once per certificate (`SslStreamCertificateContext.Create(leaf, intermediates, offline: true)`). On demand:
  database lookup first (another instance may have issued it), then `OnDemandTlsGate.CheckAsync`, the rate slot,
  `EnforceLimitAsync` (evicts the least recently used on-demand record), and one coalesced issuance per name
  (`_InFlight` lazy tasks on the manager's stop token; the handshake waits `HandshakeTimeoutMs`). Renewal loop every
  `CheckIntervalSeconds`: reload changed records, rotate the intermediate with a third left, renew due records
  (internal: a third left; ACME: `RenewBeforeDays` or the ARI time via `AcmeCertificateService.GetRenewalInfoAsync`),
  backoff `max(60, Acme.RetryAfterFailureSeconds)` from `LastAttemptUtc`. `RenewAsync` (throws
  `CertificateIssuanceException`), `DeleteAsync`, `RootCertificatePem`, `Status` (`TlsStatus`). ACME issuance goes
  through `AcmeCertificateService.OrderPfxAsync(names, replaces, token)` (same account, challenge type, and
  challenge providers). Keys are encrypted with `TokenCipher` under id `tls:` + name. `LastUsedUtc` is written at
  most hourly.
- `OnDemandTlsGate` (internal): `AllowedNames` AND `AskUrl` (`GET ?domain=`, only 200) AND the host hook
  (`SwitchboardHostOptions.OnDemandTlsAllowed`); with none, only names an `IssuerRules` entry sends to `Internal`.
  Fails closed; per-minute window; concurrency semaphore; negative cache (refusals and failures, capped at
  `MaxNegativeEntries`).
- `InternalCertificateAuthority` (public static): root (P-384, path length 1), intermediate (P-256, path length
  0, EKU serverAuth, critical name constraints from `PermittedNames`, DER built with `System.Formats.Asn1`), server
  leaf (P-256, SAN DNS and IP, 16-byte serial, backdated 5 minutes, never past the intermediate; PKCS#12 with the
  intermediate), `Permits` (RFC 5280 semantics), `RenewalDue` (a third left).
- `CertificateNames` (public static): normalization, `IsValidCertificateName`, wildcard for a name, the pattern
  syntax (`*.suffix` any depth, `IP`, IP, CIDR), `IssuerFor`.
- `CertificatesSettingsValidator.Validate(certificates, acme, hostGate)` (`ListenerValidationIssue`s), used by
  `ConfigurationValidator`, the daemon's startup log, and `PUT /settings` (errors refuse). Codes
  `InvalidCertificateSettings`, `CertificateInternalCaDisabled`, `CertificateAcmeDisabled`,
  `CertificateNameNotCertifiable`, `OnDemandTlsWithoutGate`.
- Storage: `tls_certificates` (both drivers, `CREATE TABLE IF NOT EXISTS`; `TlsCertificateRecord`, key `name`,
  `EncryptedPfx` never serialized), `EnumerationTable` entry with `issuer`/`source` filters
  (`TlsCertificateEnumerationQuery`); client `SwitchboardClient.TlsCertificates` (`ITlsCertificateMethods`).
- Watson's `SslSettings` has no `[JsonIgnore]` on `CertificateSelector`: every serializer of settings registers
  `Settings/CertificateSelectorJsonConverter` (writes null, skips on read): management `_JsonOptions` and
  `CreateSerializer`, Server `SettingsFileLoader`, Test.Shared `SettingsFileFixture`, Test.BenchmarkHost.
- Management: `ManagementService.Certificates.cs` (`GET /tls`, `GET /tls/root-ca` PEM or 409, `GET /tls/certificates`
  and `POST .../enumerate`, `GET`/`DELETE /tls/certificates/{name}`, `POST .../{name}/renew`; reads need
  authentication, renew and delete an administrator). `PUT /settings` replaces `Certificates` only when the body
  names it (restart required). OpenAPI: `SwitchboardOpenApiDocumentGenerator.Certificates.cs`.
- Telemetry: `switchboard_tls_certificate_selections_total{result}`, `switchboard_tls_on_demand_total{result}`,
  `switchboard_tls_certificate_issuances_total{issuer,result}` (`TelemetryLabels.TlsSelection`, `TlsOnDemand`).
- Tests: `V74CertificateSuites.cs` (`V74Unit_Certificates`: names, patterns, CA chain and constraints, the gate,
  the manager on a `TempDatabase` with a movable clock) and `.Integration.cs` (`V74Int_Certificates`: `SslStream`
  probes with SNI against real listeners, on-demand through the internal CA and through Pebble, the ask URL, two
  instances on one database, HTTP/2, the routes).

**OpenAPI documentation (v7.4.1)** - `OpenApiDocumentation` is an endpoint policy (`IEndpointPolicies`, stored in
`policies_json`, in the reload signature). `OpenApiService` builds the gateway document on request and caches it;
`InvalidateDocument` is called on reload and settings changes. `Schema` (media type, parameter) and `OpenApi.Schemas` are
`JsonObject` values written to the document verbatim; `OpenApiSchemaReader` rejects duplicate properties.
`OpenApiDocumentationValidator` raises the warnings `OpenApiRouteNotFound` and `OpenApiSchemaNotFound`. In the dashboard,
documentation and schemas bypass key camel-casing and keep exact numbers (`src/utils/exactJson.js`, opaque paths in
`src/utils/api.js`). Suites: `V741Unit_OpenApi`, `V741Int_OpenApi`.

**Early origin responses (v7.6.1)** - `SocketsHttpHandler` reads no HTTP/1.1 response until the whole request body is
written. `OriginHttpClientCache.CreateHandler` therefore wraps every HTTP/1.x origin connection in `EarlyResponseStream`
(`PlaintextStreamFilter`), which reads while a body is written. `OriginUpload.Current`, an `AsyncLocal` set around
`SendAsync`, tells the connection which body it carries (none for gRPC). A final status of 400 or more stops the body:
later writes are discarded, `Connection: close` is added to the response so the connection is never pooled, and
`ClientBodyContent` fills a declared length with zeros that never leave the process. Below 400 the body goes on until a
write fails or stalls. `RequestBodyLinger` discards the rest of an HTTP/1.1 client's body, concurrently with the response
and within `LingerOnRequestBodyAsync`'s bounds after it; `KeepOpenForLinger` keeps Watson from closing the client
connection in `Send`, and `FinishRequestBodyAsync` (last in `DefaultRoute`) ends every read before the context is reused.
Suites: `V761Unit_EarlyResponseStream`, `V761Int_EarlyResponse`, `V761Int_EarlyResponseAccounting` (raw-socket
`EarlyResponseOrigin`).

### Scripting (`Switchboard.Scripting`, 7.5.0)

Python, JavaScript, and C# (7.6.0) scripts as decision handlers and response transforms (docs/SCRIPTING.md). Core holds only the
settings (`Settings/ScriptingSettings` and its parts, `ScriptingSettingsValidator`), the `IScriptHost` interface and status
models (`Scripting/`), `ScriptTelemetry`, and `GET /scripts`; it has no interpreter dependency.

- `ScriptHost.AttachAsync(daemon, settings)` runs between the daemon's construction (`AutoStart = false`) and `StartAsync`. It
  starts one `IScriptRunner` per language in use (`ScriptRunnerFactory`; PythonSharp, JavaScriptSharp, and Inception in worker mode),
  registers each script under its name in `Callbacks.DecisionHandlers` and `Callbacks.ResponseTransforms`, and sets
  `daemon.ScriptHost`. A script with a configuration error is left out; its endpoints answer `503`.
- `ScriptInput` builds the JSON a script gets, `ScriptOutput` checks what it returns (unknown fields fail), and
  `ScriptException.Outcome` (`error`, `timeout`, `invalid_result`) feeds the metrics (`cancelled` when the client left, which is no failure). `OnFailure` decides between `500` and going on.
- The `Scripting` section changes only in the settings file: `PUT /settings` answers `400` when it differs, and the values of
  `EnvironmentVariables` are masked. Never add a way to set scripts or interpreters over the API.
- To add a language: a `ScriptLanguageEnum` value, a settings class and `ScriptingSettings.ForLanguage`, a runner, and the
  cases in `V75ScriptingSuites`, which run every integration case once per language.
- Suites: `V75Unit_Scripting`, `V75Int_Scripting` (skipped with a reason when the interpreter is missing).

### Configuration

Settings are configured via JSON files (typically `sb.json`) or programmatically via `SwitchboardSettings`.

Settings-file resources: the file is the source of truth for the origins, endpoints (with routes, mappings, and
rewrites), TCP endpoints, and blocked headers it defines. `SettingsImportService.ImportAsync` runs at every start
(not on the database-polling reload, which never re-reads the file): it creates missing rows, updates rows whose
stored copy differs (compared field by field through `PolicyCloner.JsonOptions`; child rows replaced; GUID, created
time, and origin drain state kept) with a warning naming the fields, then records the file's rows in the
`settings_file` column (`MarkSettingsFileAsync` on the four clients, `IDatabaseDriver.MarkSettingsFileRowsAsync`)
and warns about rows that lost the mark (kept as API-managed). The runtime baseline and the `409` refusals come
from `ConfigurationReloadService.IsSettingsFile*` (this instance's file), not from the column. A settings save
(`PUT /settings`, `ManagementService.PersistSettings`) never writes the live merged lists: `SettingsFileComposer`
writes the settings the save owns and copies `Origins`, `Endpoints`, `TcpEndpoints`, and `BlockedHeaders` from the
file on disk as they are (absent stays absent), applying `ListenerRenames` to the references inside them in the same
write. Every new path that writes the settings file must go through it. `Logging.LogFilename` stays as configured
(`LoggingSettings.ResolveLogFilename` joins the directory for the logger; `RepairLogFilename` collapses copies of the
directory that pre-fix saves prepended). Tests: `SettingsImport` (unit), `V7Int_SettingsSync` (restart, drain,
removal, two instances on one database, a settings save leaving the file's resources alone; `SettingsFileFixture`
gives a harness a settings file on disk), and `V7Unit_ListenerRename` (`ComposeSettingsFile`).

Key configuration areas:

- **Endpoints**: API route definitions with authentication groups and URL rewriting
- **Origins**: Backend server definitions with health check and rate limiting parameters
- **Listeners** (`Settings/ListenersSettings.cs`): `Http` (`HttpListenerSettings`: Watson `WebserverSettings` plus
  `Id`; SSL/mTLS, `Protocols`, headers, access control per listener; `IO.EnableKeepAlive` defaults to true, set in
  the constructors, and `IO` is redeclared with `JsonObjectCreationHandling.Populate` so JSON fills the existing
  object and an explicit false survives; `BuildManagementWebserverSettings` sets it true unless a legacy `Webserver`
  section is present), `Tcp` (`TcpListenerSettings`, served by
  `Tcp/TcpListenerHost`), `Http[].History` (listener history default), `Tcp[].History` (listener connection log
  default); restart required. `ShutdownTimeoutMs` is a deprecated nullable alias applied to
  `Shutdown.DrainTimeoutMs` by `SwitchboardSettings.ApplyLegacyShutdownTimeout()`
- **Shutdown** (`Settings/ShutdownSettings.cs`): `ReadinessGraceMs` (0), `DrainTimeoutMs` (10000); applies
  immediately
- **TcpEndpoints**: TCP endpoints (`TcpEndpoint`); see TCP proxy below
- **TcpSessionHistory** (`Settings/TcpSessionHistorySettings.cs`): `Enable` (true), `RetentionDays` (7, 0-3650);
  applies immediately (runtime-editable in `PUT /settings`)
- **Management**: the management API and its listener (`Hostname` `*`, `Port` 9000, `Ssl`); the deprecated
  `Webserver` section is applied to it by `SwitchboardSettings.ApplyLegacyWebserver()` (fields `Management` sets win)
- **Logging**: Syslog and file logging configuration
- **Forwarding**: Trusted proxies and `X-Forwarded-*` handling
- **Cors**: Global default CORS policy (disabled by default)
- **ErrorResponses**: Body templates for responses Switchboard generates
- **AffinityCookieSecret**: HMAC secret for affinity cookies (masked by the management API)
- **SharedState**: shared state store (`Memory` with `MemoryMaxEntries`, or `PepperX`/`Redis` with `Endpoint`,
  `Password`, `Database`, `KeyPrefix`, `TimeoutMs`); restart required
- **ResponseCache**: response cache store (`Memory` with `MemoryMaxBytes`, `PepperX` with `Url`, `Container`,
  `TimeoutMs`, or `Redis` with `Endpoint`, `Password`, `Database`, `KeyPrefix`, `TimeoutMs`); restart required
- **Acme**: automatic TLS (`Enable`, `DirectoryUrl`, `AcceptTermsOfService`, `HostNames`, ...); restart required
- **Certificates** (7.4.0): per-name certificates chosen by SNI, on-demand TLS, and the internal CA; restart required
- **RequestHistory**: capture switches and body limits, `RetentionDays`, `MaxRecords`, `CleanupIntervalSeconds`,
  `QueueCapacity`, `BatchSize`, `BatchMaxWaitMs`
- **ManagementHistory** (`Settings/ManagementHistorySettings.cs`): management API call history; applies immediately
- **Analytics** (`Settings/AnalyticsSettings.cs`): `Enable` (true), `InstanceId`, `FlushIntervalSeconds`,
  `SampleIntervalSeconds`, the four tier retentions, `MaxSeries`, `RecorderStripes`, `ExcludePaths`, slow request
  settings, `CaptureClients`, `LargeBodyThresholdBytes`. `InstanceId` and `RecorderStripes` need a restart; the
  rest apply immediately

### Load Balancing

Origin selection is a layered pipeline in `OriginSelector.SelectOrigin` (pinning rules → learned affinity → canary header →
availability/ejection → priority tier → affinity cookie → sticky affinity via weighted rendezvous hashing
(`RendezvousHasher`) → mode), invoked by `GatewayService.FindOriginServer`. It returns an `OriginSelection`
(origin, `SelectionReasonEnum`, matched pinning rule, `Rejected` for a `Reject` pinning fallback). The `LoadBalancingMode` enum has
`RoundRobin`, `Random`, `LeastConnections`, `PowerOfTwoChoices`, `Weighted`, `LatencyBased`, and (7.4.0) `Hash` and
`FirstAvailable`. Both run in `SelectByMode`, the last step: `Hash` ranks the tier with `RendezvousHasher.Rank` on the
key from `LoadBalancingKey` (`RequestKeyResolver`; `RequestKeySourceEnum.Path` added in 7.4.0) and uses
`LoadBalancingKey.Fallback` when the key is missing; `FirstAvailable` takes the first candidate in binding order. The
tier key is `OriginBinding.TierKey` (`Priority << 32 | SubPriority`, the SRV priority rank), and `EffectiveWeight`
multiplies by `WeightScale` (the SRV weight share). Hold-until-available: `GatewayService.WaitForOriginAsync` runs when
the first selection (attempt 0, also in `ProxyWebSocketAsync`) finds no origin or is `Rejected` and
`RetryPolicy.WaitForOriginMs` > 0 (not for cache refreshes); it re-runs `FindOriginServer` every `WaitForOriginPollMs`
on the client token, bounded by `TimeoutMs`, and records `SwitchboardTelemetry.RecordOriginWait` and the
`OriginWaits`/`OriginWaitTimeouts` counters. Tests: `V74HashLoadBalancingSuites.cs`, `V74HoldUntilAvailableSuites.cs`. Weight and
priority are per endpoint-origin mapping; sticky/affinity/pinning/retry/timeouts are per endpoint; slow-start/ejection/connection settings are per origin.
Passive ejection and EWMA latency are recorded in `GatewayService.RecordProxyOutcome` (TCP:
`TcpOriginSelector.RecordConnectResult`); the ejection state changes live in `PassiveEjection` (called under the
state owner's `Lock`): ejection with backoff (`MaxEjectionDurationMs`, `EjectionBackoffWindowMs`), and early return,
which `HealthCheckService` triggers after `HealthyThreshold` passing checks begun after the ejection (K1); retries/failover
(with `RetryPolicy` backoff, `Retry-After`, and the `RetryBudget`) live in `DefaultRoute`. New DB columns require the three-location change in each of the two drivers (SQLite and PostgreSQL) plus a guarded
`ALTER TABLE` startup migration. See `docs/LOAD_BALANCING.md` for the full design.

### Health Checking

Automatic health monitoring of origin servers with configurable:
- Check intervals, URLs, and HTTP methods
- Healthy/unhealthy thresholds
- `HealthCheckRules`: expected status codes (disables redirect following), body match, headers, `Host`, port, timeout

### Origin Type, HealthFrom, and Labels (v7)

- `OriginServer.Type` (`OriginTypeEnum`: `Http` default, `Tcp`). HTTP endpoints select only `Http` origins
  (`OriginSelector` skips the rest). A `Tcp` origin's check is a TCP connect (`HealthCheckService.ProbeTcpAsync`,
  `HealthCheckRules.TimeoutMs` only). Endpoint/origin type rules live in `Policies/OriginValidator`
  (`CheckEndpointOrigin`, with `HttpEndpointRequiresHttpOrigin` and `TcpEndpointRequiresTcpOrigin` codes), used by
  the management API, `/config/validate`, and `ConfigurationReloadService.FindPolicyProblems`.
- `OriginServer.HealthFrom`: a follower runs no check. `OriginStateResolver.Resolve` (called by
  `HealthCheckService.Reconcile` on start and every reload) sets the internal `HealthSource`; read health,
  ejection, and drain state through `origin.StateOwner` (the source, or the origin itself). Passive ejection in
  `GatewayService.RecordProxyOutcome` uses the owner; EWMA stays per origin. One level only.
- `OriginServer.Labels`: at most 4, validated by `OriginValidator.ValidateLabels`, stored in the `origin_labels`
  child table (`IDatabaseDriver.ReadOriginLabelsAsync`/`ReplaceOriginLabelsAsync`, loaded by
  `OriginServerMethods`). `SwitchboardTelemetry` adds them to origin, lb, and failover metrics and spans via
  `OriginLabelIndex` (looked up by origin identifier from the settings).
- Tests: `Test.Shared/Suites/V7OriginSuites.cs` (`V7Unit_Origins`, `V7Int_Origins`).

Switchboard's own liveness: `GET`/`HEAD /_sb/health` (`Constants.LivenessPath`, `SwitchboardDaemon.LivenessRouteAsync`),
registered on every listener (gateway and management) before other routes, never proxied. Readiness:
`GET`/`HEAD /_sb/ready` (`Constants.ReadinessPath`, `InstanceReadiness.RouteAsync`), registered the same way, `503`
while starting, drained, or shutting down. At startup the daemon
writes `LivenessUrl` of the management listener (or the first gateway listener when management is off) to the file in
`SWITCHBOARD_HEALTHCHECK_FILE` (the Docker image sets it; its HEALTHCHECK reads it).

### Origin draining and DNS expansion (v7)

- Drain: `OriginServer.ApplyDrain` (internal) sets `Draining`/`DrainStartedUtc`; `IsDraining`/`DrainSource` look at
  the origin, its `Parent`, its `StateOwner`, and their parents. `OriginSelector.IsAvailable` skips draining
  origins, so sticky hashing and pinning rules never reach them (a `Reject` pinning rule answers 503). Learned
  affinity and the affinity cookie use `IsAvailableForPin` instead (D23): a draining origin stays available to an
  existing pin until the endpoint's `Affinity.DrainTimeoutMs` from `DrainSource.DrainStartedUtc`. The gateway never
  issues a cookie or learns a value for a draining origin. `OriginDrainStatus.AffinityPinsUntilUtc` (from the
  endpoints) holds `Idle` false until then.
  Stored in `origin_servers.draining`/`drain_started_utc`; `ConfigurationReloadService` applies the stored
  state to every runtime origin (settings-file ones too) and logs changes (`LogDrainChange`). Routes live in
  `ManagementService.Drain.cs` (`{guid}` accepts a GUID or identifier; drain and undrain use
  `RequireAdminAsync`); the response is `OriginDrainStatus`. The TCP proxy reports connections through
  `OriginServer.TcpConnectionOpened`/`TcpConnectionClosed`, which feed `OriginDrainStatus.TcpConnections`.
- DNS expansion: `OriginAddressExpansionService` (`SwitchboardDaemon.OriginExpansion`, resolver
  `IOriginAddressResolver`) keeps `OriginServer.Instances` for origins with `Connection.ExpandAddresses`. An
  instance (`CreateInstance`) copies the parent's settings, has `Parent` and `Address`, and its own state and
  identifier (`origin@address`). `OriginSelector` expands an origin's binding into one binding per instance;
  `HealthCheckService.Reconcile` checks instances instead of the parent (HTTP pinned with
  `OriginHttpClientCache.PinAddress`, TCP to the address); `OriginStateResolver.ResolveInstances` pairs
  `HealthFrom` instances by address; `OriginHttpClientCache` pins each instance's pool to its address
  (`ConnectCallback`), and `UpgradeTunnel` uses `TunnelOptions.ConnectAddress`. Telemetry gauges iterate
  instances in place of expanded parents. Instances are never stored.
- DNS SRV discovery (7.4.0): `Connection.Srv` (`OriginSrvSettings`; `Connection.Expands` is true for it or
  `ExpandAddresses`). `OriginAddressExpansionService.RefreshSrvOriginAsync` asks `SrvResolver`
  (`IOriginSrvResolver`, default `DnsOriginSrvResolver`) for a `SrvLookupResult` and keeps one instance per
  address:port (`origin@address:port`, `OriginServer.SrvTarget`/`SrvPriority`/`SrvWeight`, with `SrvPriorityRank` and
  `SrvWeightScale` computed per priority group); the next refresh follows the lowest TTL clamped to
  `MinRefreshSeconds`/`MaxRefreshSeconds`. `Switchboard.Core.Dns` is the in-house client: `DnsMessageCodec` (encode,
  decode with name compression), `DnsClient` (UDP, TCP on truncation, resolvers tried in order), `DnsServerDiscovery`
  (`NetworkInterface` DNS servers, then `/etc/resolv.conf`; `Srv.Resolvers` overrides). TCP orders failover by
  `SrvPriorityRank` (`TcpOriginSelector.Candidates`).
- Tests: `V7DrainSuites.cs` (`V7Unit_Drain`, `V7Int_Drain`), `V7DnsExpansionSuites.cs`
  (`V7Unit_DnsExpansion`, `V7Int_DnsExpansion`, which serves one host name on 127.0.0.1 and ::1), and
  `V74SrvDiscoverySuites.cs` (`V74Unit_SrvDiscovery`, `V74Int_SrvDiscovery` against `Harness/TestDnsServer`, an
  in-process UDP and TCP DNS server on loopback).

### TCP proxy (`Switchboard.Core/Tcp`, v7)

Layer 4 relay from `Listeners.Tcp` to origins of `Type` `Tcp`, one `TcpEndpoint` per TCP listener.

- `TcpEndpoint` (runtime, `SwitchboardSettings.TcpEndpoints`) and `Models/TcpEndpointConfig` (API and storage):
  `Listener`, `OriginServers` (identifiers), `LoadBalancing` (`RoundRobin`, `Random`, `LeastConnections`, and since
  7.4.0 `FirstAvailable` and `Hash` on the client address, after PROXY v2; others rejected),
  `ConnectTimeoutMs`, `IdleTimeoutMs`, `MaxConnectionLifetimeMs`, `DrainTimeoutMs`, `IpFilter`, `ProxyProtocol`
  (`TcpProxyProtocolEnum`: `None`, `V2`). Stored in `tcp_endpoints` with typed child tables
  `tcp_endpoint_origins` and `tcp_endpoint_cidrs` (no JSON, no FK to `origin_servers`;
  `IDatabaseDriver.ReadTcpEndpointListsAsync`/`ReplaceTcpEndpointListsAsync`), unique index on `listener_id`.
  Client: `SwitchboardClient.TcpEndpoints` (`ITcpEndpointMethods`, paging in SQL through `EnumerationTable`).
  `ConfigurationReloadService` reloads them (settings-file endpoints are the baseline, like HTTP endpoints);
  `SettingsImportService.ImportTcpEndpointAsync` syncs the settings file to the database (see Configuration).
- `Policies/TcpEndpointValidator`: one code per rule (`TcpEndpointListenerNotFound`, `TcpEndpointListenerNotTcp`,
  `TcpEndpointListenerInUse`, `TcpEndpointOriginNotFound`, `TcpEndpointLoadBalancingUnsupported`,
  `TcpEndpointIpFilterInvalid`, `TcpEndpointHandlerInvalid`, ...); origin types through `OriginValidator.CheckEndpointOrigin`. Used by the
  API, `/config/validate`, and startup warnings. Deleting an origin in use is `409 OriginInUseByTcpEndpoint`.
- `TcpListenerHost`: one `Socket` listener per `Listeners.Tcp` entry (backlog, `MaxConnections` excess closed and
  counted, keepalive, `NoDelay`). An `IListenerHost` registered in `SwitchboardDaemon.Drainables`: `StopAccepting`
  closes the socket and calls `TcpProxyService.DrainListener`, so graceful shutdown and the listener API cover it.
  A bind failure is a `ListenerConfigurationException` naming the listener.
- `TcpProxyService` (`SwitchboardDaemon.TcpProxy`): finds the endpoint for a listener, applies `IpFilter`
  (`IpAddressMatcher`) before origin choice, selects with `TcpOriginSelector` (skips unhealthy, ejected, and
  draining origins through `StateOwner`; expands DNS instances; `LeastConnections` by
  `OriginServer.TcpConnections`), connects with `ConnectTimeoutMs` and fails over, records passive ejection on
  the owner. `OriginServer.TcpConnectionOpened` is called before connect, so `MaxParallelRequests` is a hard cap
  on open connections (given back on failure). A 200 ms sweep applies idle and lifetime limits and drains
  (endpoint deleted or moved, origin removed or draining from `DrainStartedUtc`, listener stopped, capped by
  `Shutdown.DrainTimeoutMs`). `TcpEndpointStatus` reports per-endpoint counts.
- Relay (`TcpProxyService.RelayAsync`, state in `TcpProxyConnection`): both sockets wrapped in `TcpSocketStream`
  (internal; counts bytes, notes FIN, activity, and SNI, turns socket errors into `IOException` kept on the
  connection as `LastClientStreamError`/`LastOriginStreamError`), then `TcpRelay.RunAsync`, the same code as the
  public `TcpRelay.PumpAsync`: one pump per direction with `ArrayPool` buffers, the side whose FIN came first
  recorded in `TcpPumpState`. A FIN on one side shuts down sending on the other and the opposite direction
  continues; a reset or error resets both (linger 0). Connect results go to `TcpOriginSelector.RecordConnectResult`.
- TCP session handlers (E8, v7.1.0): `TcpEndpoint.Handler` (key, trimmed; `Policies.HookKeyRules`: 1 to 64 of
  `A-Z a-z 0-9 _ - . :`, the rule `EndpointHooksPolicy` keys use too; column `tcp_endpoints.handler`, migrated on both drivers) names an `ITcpSessionHandlerFactory` in
  `SwitchboardCallbacks.TcpSessionHandlers` (ordinal `ConcurrentDictionary`). `TcpProxyService.Callbacks` is set by
  `SwitchboardDaemon` (construction and the `Callbacks` setter). `HandleAsync` resolves the key after the IP
  filter: none registered closes with RST and `HandlerError` (connections outcome `handler_not_registered`, warned
  once per endpoint and key); otherwise `RunHandlerAsync` builds a `TcpSessionContext` (client stream with the
  `ClientPrefix` first, addresses, `DrainToken` from `TcpProxyConnection.CreateDrainToken`, `State`) and runs
  `factory.Create(ctx).RunAsync(ctx, connection.Token)`. `DialOriginAsync` goes through
  `TcpProxyService.DialForHandlerAsync` (same selector, failover, PROXY header, origin slot; failure throws
  `TcpOriginDialException` with the dial's close reason) and returns a `TcpOriginConnection` (origin set as
  `TcpProxyConnection.HandlerOrigin` for the drain sweep). A handler that ignores cancellation gets
  `HandlerExitGraceMs` (1000) before its sockets are aborted and `HandlerAbandonMs` (5000) before it is abandoned.
  `TcpProxyService.Dispose` waits that whole window (plus the graceful close) when handler sessions are open, so a
  session row and summary are written before history and the completion queue stop. `DialOriginAsync` calls are
  serialized per session (`_DialGate`); `ConnectAsync` returns the `TcpDialAttempt` (socket, origin) and sets
  `connection.OriginSocket` only for relay sessions. `TcpRelay.RunAsync` catches any exception per direction
  (`TcpPumpState.NoteFault`), resets both sides, awaits both pumps, and `PumpAsync` rethrows the first fault.
  `ClassifyHandlerEnd`: a proxy-requested close keeps its reason; a clean return keeps the relay's
  `ObservedReason`, else `HandlerClosed`; a dial exception keeps its reason; client or origin stream errors are
  `ClientRst`/`OriginRst`; anything else is `HandlerError`. `HandlerClosed` and `Drained` close gracefully (FIN,
  then wait for the peer's), other `Clean` reasons with a plain close, the rest with RST. Telemetry: `switchboard_tcp_handler_sessions_total` (`outcome`, `TcpTelemetry.HandlerOutcome`),
  `Telemetry/HookTelemetry` (shared with the decision hook: `switchboard_hook_invocations_total`,
  `switchboard_hook_errors_total` with `hook="tcp_session"`, span `hook tcp_session`; no duration sample, the
  connection duration has it). Validation: `TcpEndpointHandlerInvalid` (error), `HookHandlerNotRegistered` (warning
  from `/config/validate` through `HookHandlerValidator.UnresolvedTcpSessionHandler`, hook `TcpSession`). Tests: `V71TcpHandlerSuites.cs` (`V71Unit_TcpHandlers`) and
  `V71TcpHandlerSuites.Integration.cs` (`V71Int_TcpHandlers`; the Redis cases use `Harness/RedisContainer` and
  `Harness/RespAuthHandler`, skipped without Docker; `SWITCHBOARD_TEST_TCP_HANDLER_SOAK_SECONDS` lengthens the
  SUBSCRIBE case). Embedding guide: `docs/EMBEDDING.md`.
- `ProxyProtocolV2`: binary PROXY v2 header (`PROXY`, `TCP4`/`TCP6`) plus TLV `0xE0` with the listener Id, sent
  from `ClientEndPoint` and `LocalEndPoint`. Inbound (E9): `TryParse` (pure, span-based; `ProxyProtocolV2ParseResultEnum`,
  `ProxyProtocolV2Header`; at most `MaxHeaderBytes` 64 KiB) and `ReadAsync` (exact-length reads, so nothing past the
  header is consumed; optional mode keeps the bytes it read as `ProxyProtocolV2ReadResult.Prefix`).
  `TcpListenerSettings.AcceptProxyProtocol` (`TcpAcceptProxyProtocolEnum` `None`/`V2`/`V2Optional`),
  `TrustedProxies`, `ProxyHeaderTimeoutMs` (100-30000, default 3000); validated by `ListenerValidator`
  (`ProxyProtocolTrustedProxiesRequired`, `ProxyProtocolTrustedProxyInvalid`). Restart-required:
  `TcpListenerHost` passes its startup `TcpListenerSettings` to `TcpProxyService.Accept`. `HandleAsync` calls
  `ConsumeProxyHeaderAsync` before the IP filter and SNI (returns at once for `None`; trusted peers matched with a
  cached `IpAddressMatcher`); a header sets `TcpProxyConnection.ClientEndPoint` (and `LocalEndPoint` to its
  destination), keeps the socket peer in `PeerEndPoint`, and sets `ProxyProtocolReceived`/`ProxyProtocolResult`.
  Rejections close with `TcpCloseReasonEnum.ProxyProtocolRejected` (outcome `rejected_proxy_protocol`).
  `ClientPrefix` (V2Optional bytes that were not a header) is relayed first in `RelayAsync`. Metric
  `switchboard_proxy_protocol_inbound_total` (`listener`, `result` = `ProxyProtocolV2.LabelOf`). Session columns
  `peer_address`, `proxy_protocol_received`. Tests: `V71ProxyProtocolSuites.cs` (`V71Unit_ProxyProtocol`) and
  `V71ProxyProtocolSuites.Integration.cs` (`V71Int_ProxyProtocol`, including the two-hop chain).
- Close reasons (`Models/Analytics/TcpCloseReasonEnum`, 18 values with `HandlerClosed` and `HandlerError`, and
  `TcpOutcomeEnum` groups through `TcpCloseReasons.ToOutcome`): the relay classifies each pump (`TcpPumpResultEnum`;
  `TcpRelay.Classify`), the side whose
  FIN was read first (`TcpProxyConnection.NoteFin`, recorded before the FIN is passed on) decides `ClientFin` or
  `OriginFin`, and a close the proxy asks for keeps its reason (`RequestClose(reason)`: idle, lifetime, drain
  `DrainReason`, `ShutDown`). Sockets close with RST unless the outcome is `Clean` or `Drained`: a drain or shutdown
  closes gracefully (`TcpProxyConnection.CloseGracefullyAsync`: send FIN, read and discard until the peer's FIN, reset
  a side still open after `TcpProxyService.GracefulCloseTimeoutMs`, 1000 ms). Dial phases (`TcpDialAttempt`:
  DNS, TCP connect; then the PROXY header) and `ConnectAttempts` are kept on the connection.
- `Telemetry/TcpTelemetry`: `switchboard_tcp_connections_total` (`outcome`, once per accepted connection when its
  fate is decided at accept; closes only on the duration histogram by `reason`), `switchboard_tcp_active_connections`,
  `switchboard_tcp_connection_duration_seconds` (`reason` = `TcpCloseReasons.LabelOf`: `client_fin` ...
  `shut_down`), `switchboard_tcp_connect_duration_seconds` (`outcome` `connected` or a dial failure label),
  `switchboard_tcp_bytes_total` and `switchboard_tcp_connection_bytes` (`direction`; the latter has power-of-two
  buckets, `SwitchboardTelemetry.ConnectionBytesHistogramNames`), `switchboard_tcp_connect_failures_total`
  (`reason`), `switchboard_tcp_failovers_total` (`from_origin`, `to_origin`), with origin labels; accept and
  connect spans. The client address goes into logs and spans only when `RequestHistory.Enable` is true.
- TCP session history (F11; contract in `ANALYTICS.md`): `TcpProxyService.HandleAsync` submits one
  `TcpSessionRecord` per connection (rejections and dial failures too) to `TcpSessionCaptureService`
  (`TcpProxyService.Sessions`; bounded queue and batched writer using the `RequestHistory` batch settings,
  retention cleanup from `TcpSessionHistory.RetentionDays`, `Enabled` is the live `TcpSessionHistory.Enable`).
  Stored in `tcp_session_history` (`IDatabaseDriver.InsertTcpSessionBatchAsync`, enumeration through
  `EnumerationTable` with the filters in `DatabaseDriverBase`), read through `SwitchboardClient.TcpSessions`.
  Routes in `ManagementService.TcpSessions.cs` (`/tcp-sessions`, `{id}` GUID or numeric Id, `stats`,
  `timeseries` via `TcpSessionTimeSeriesAggregator`, `cleanup`, and `active`, paged in memory from
  `TcpProxyService.ActiveSessions()`). Nullable record fields are always serialized (`JsonIgnoreCondition.Never`).
- SNI (`Listeners.Tcp[].CaptureSni`, default true): the client-to-origin pump shows its first reads to
  `TlsSniCapture` (a read-only copy; at most `MaxBytes` 16389 within `TimeoutMs` 250 of accept), which runs
  `TlsClientHelloParser.TryReadServerName`. Nothing is held back or changed, so server-first protocols are not
  delayed.
- Connection log volume (H2.4): `TcpEndpoint.History` (stored in `tcp_endpoints.history_enabled`,
  `history_sample_rate`, `history_always_record_errors`, all NULL to inherit), then `TcpListenerSettings.History`,
  resolved by `HistoryPolicyResolver.Resolve` in `TcpProxyService`. One roll per connection decides the
  open and close Info lines and the TCP session row (`Decide(policy, error, roll)`); every outcome other than
  `Clean` counts as an error (`TcpCloseReasons.IsError`), so `AlwaysRecordErrors` keeps it. Counters `ConnectionLogsWritten`, `ConnectionLogsSampledOut`, `ConnectionLogsDisabled`.
  Tests: `V7TcpHistorySuites.cs` (`V7Unit_TcpHistory`, `V7Int_TcpHistory`).
- Management: `ManagementService.TcpEndpoints.cs` (`/tcp-endpoints` CRUD and enumerate, `/tcp-endpoints/status`;
  admin only, `{id}` accepts a GUID or identifier). `OriginServerHealthStatus.TcpConnections`.
- Tests: `V7TcpSuites.cs` (`V7Unit_Tcp`) and `V7TcpSuites.Integration.cs` (`V7Int_Tcp`, real sockets through
  `Harness/TcpProxyHarness` and `Harness/TcpTestOrigin`); `V7TcpSessionSuites.cs` (`V7Unit_TcpSessions`: the
  ClientHello parser on real captures, `Harness/HelloCaptureStream`, mappings, storage) and
  `V7TcpSessionSuites.Integration.cs` (`V7Int_TcpSessions`: every close reason over real sockets, the routes).

### Analytics (`Switchboard.Core/Analytics`, v7)

Built-in analytics for every listener, protocol, endpoint, TCP endpoint, and origin, stored in the configuration
database. `docs/ANALYTICS.md` is the contract (what is recorded, tiers, the REST API, storage sizing);
`archive/V7_ANALYTICS_PLAN.md` is the finished plan with the F and AN item IDs used in comments.

- Recording: `AnalyticsRecorder` (`SwitchboardDaemon.AnalyticsRecorder`, set on `GatewayService.Analytics` and the
  TCP proxy) is created even when `Analytics.Enable` is off, so it can be switched on live; off, a record is one
  volatile read. The gateway notes times and outcomes in `RequestFacts.AnalyticsMarks` (`AnalyticsRequestMarks`, an
  inline struct) and calls `GatewayService.RecordAnalytics` once per request when it ends; `TcpProxyService`
  records once per connection. A record lands in a per-series handle keyed by `AnalyticsSeriesKey` (listener,
  protocol, client HTTP version, endpoint, TCP endpoint, origin, origin protocol, status class and code, response
  source, close reason) and is added with `Interlocked` to an `AnalyticsStripe` (log-linear `AnalyticsHistogram`
  buckets plus totals). Past `Analytics.MaxSeries` a new series folds into `(other)`. Connection setup phases
  (`AnalyticsSetupKey`: DNS, connect, TLS, pool wait; `OriginConnectObserver`, `OriginQueueTimeListener`), named
  counters (`AnalyticsCounterNames`), dimension counts kept in bounded `AnalyticsSketch`es (hosts, and clients with
  `Analytics.CaptureClients`), open counts (`AnalyticsOpenTracker`: connections, tunnels, SSE streams, requests in
  flight), and slow requests (`AnalyticsSlowRequestRing`, capped per minute) are kept beside the series. Nothing on
  the request path touches the database. `Analytics.ExcludePaths` (`AnalyticsPathFilter`) skips paths.
- Storage: `AnalyticsFlushService` drains the recorder every `Analytics.FlushIntervalSeconds` (5 to 60, default 15)
  and at each minute boundary into four tiers (`AnalyticsTiers`: 1, 15, 60, and 360-minute buckets, each with its
  own retention setting) and writes this instance's open buckets whole, in one transaction, to
  `analytics_rollups`, `analytics_setup_rollups`, `analytics_counters`, and `analytics_dimension_counts`, with its
  last flush in `analytics_instances`. The first write to a bucket after a start reads its own stored rows back, so
  a restart neither drops nor double counts; a failed write retries with the next flush. A janitor deletes buckets
  past their tier's retention every ten minutes. `AnalyticsGaugeSampler` samples gauges (`AnalyticsGaugeCollector`,
  `AnalyticsGaugeNames`) every `Analytics.SampleIntervalSeconds` into `analytics_samples`; `Shared` gauges (such as
  `DatabaseBytes`) are sampled only by the live instance with the lowest identifier. Slow requests go to
  `analytics_slow_requests`. Table access for both drivers is in `Database/AnalyticsTableAccess.cs`.
- Instances: each instance writes under `Analytics.InstanceId` (when unset, the machine name and the management
  port; `ResolveInstanceId`). An instance is alive when it flushed within two of its flush intervals.
- Reading: `AnalyticsReader` merges every instance's stored buckets with this instance's unwritten records
  (histograms add bucket by bucket, so a p99 covers every instance); `AnalyticsQueryService` answers the API.
  Routes in `ManagementService.Analytics.cs`: `GET /analytics/series`, `breakdown`, `histogram`, `gauges`,
  `catalog`, `live` (this instance's memory only, `AnalyticsLiveRate`), `storage`, and `DELETE /analytics` (reset);
  `ManagementService.SlowRequests.cs`: `GET /analytics/slow-requests` and `POST /analytics/slow-requests/enumerate`.
- Storage sizing: `AnalyticsStorageService` measures table groups in short statements (row counts over ranges of
  about 50,000 rows, sampled row sizes; `Database/StorageTableAccess.cs`), in the background at most every five
  minutes, and `AnalyticsStorageProjection` builds `GET /analytics/storage` (steady state at the configured
  retention, warnings, tips) from the last measurement and the live settings. On SQLite without `dbstat` the split
  over tables is estimated (`Estimated: true`).
- Self-telemetry: `Telemetry/AnalyticsTelemetry` (recorder series, stored and recorder bytes, flush outcomes).
- Tests: `V7Unit_Analytics`, `V7Unit_AnalyticsApi`, `V7Unit_AnalyticsCounters`, `V7Unit_AnalyticsGauges`,
  `V7Unit_Storage`, and the matching `V7Int_*` suites (`V7Int_AnalyticsStorage`, `V7Int_AnalyticsRecordPoints`,
  `V7Int_Storage`, ...).

### Prometheus scrape endpoint (7.4.0)

`Telemetry.Metrics.Prometheus` (`Settings/PrometheusSettings`: `Enable` false, `Path` `/metrics`, `RequireAuthentication`
true). `TelemetryService` is created when `Telemetry.Enable` or `Prometheus.Enable` is on; it builds one meter provider
(Switchboard's and Watson's meters, the bucket views) with the OTLP exporter only when `Telemetry.Enable` and
`Metrics.Enable` are on, and `Telemetry/PrometheusMetricReader` (a `BaseExportingMetricReader` over the pull-only
`PrometheusMetricExporter`, `IPullMetricExporter`: a pull-only reader collects only through the exporter's `Collect`
delegate) when Prometheus is on; traces only with `Telemetry.Enable`. `Scrape` runs one cumulative collection under a
lock and renders text format 0.0.4 (`PrometheusTextFormat`): names as the Collector's Prometheus exporter with
`add_metric_suffixes: false` (non `[a-zA-Z0-9_:]` to `_`, no `_total` or unit suffix added), counters `counter`, up-down
counters and gauges `gauge`, histograms cumulative `_bucket{le}` plus `_sum`/`_count`, resource labels `service_name`,
`service_version`, `service_instance_id` on every sample (as `resource_to_telemetry_conversion`), instruments that
sanitize to one name merged into one family. `SwitchboardDaemon.ConfigurePrometheusRoute` (before
`ManagementService.InitializeRoutes`) validates with `Settings/PrometheusSettingsValidator` (`PrometheusPathInvalid`,
`PrometheusPathConflict`, warning `PrometheusManagementDisabled`; errors at startup are logged and leave the route off)
and sets `ManagementService.PrometheusPath`/`PrometheusScrape`; `ManagementService.Prometheus.cs` registers the root
route (outside the base path; `scripts/check-api-docs.py` `ROOT_ROUTES` finds it by `InitializePrometheusRoute`),
answers 401 through `AuthenticateRequest` while `RequireAuthentication` (read live), and `RecordManagementRequestAsync`
skips it. `PUT /settings` refuses path errors; `ConfigurationValidator` reports all three. `Enable`/`Path` are
restart-required, `RequireAuthentication` runtime-editable. `SwitchboardDaemon.GetPrometheusMetrics()` returns the same
text in process. Tests: `V74PrometheusSuites.cs` (`V74Unit_Prometheus`, `V74Int_Prometheus`).

### History tables and cleanup

Three history tables, each written by a bounded queue and one batched background writer, so the request path never
waits on the database:

- `request_history` (`RequestHistoryCaptureService`; `RequestHistory` settings, and the endpoint and listener
  `HistoryPolicy` for sampling, see Policies above). Its child table `request_history_tags` (v7.1.0; request ID,
  key, value; at most 8 per record from `GatewayDecision.HistoryTags`) is written in the same transaction by both
  drivers' `InsertBatchAsync`, read by `ReadRequestHistoryTagsAsync` (attached in `RequestHistoryMethods`), filtered
  by `RequestHistoryEnumerationQuery.Tags`, and deleted with its record by a foreign key cascade, so retention,
  `MaxRecords`, `cleanup`, and single deletes need no extra statement. Storage sizing counts it with the
  `RequestHistory` group.
- `tcp_session_history` (`TcpSessionCaptureService`, see TCP proxy above; `TcpSessionHistory` settings).
- `management_history` (`ManagementHistoryCaptureService`; `ManagementHistory` settings: `Enable`,
  `RetentionDays`, `ExcludePaths`, `CaptureWriteRequestBodies`, `MaxRequestBodySize`). The management listener
  submits each finished call; request bodies are masked (`ManagementBodyMasker`). Routes in
  `ManagementService.ManagementHistory.cs` (`/management-history`, `enumerate`, `stats`, `timeseries`, `breakdown`,
  `cleanup`, `{id}`).

Cleanup: every history cleanup first runs 60 to 90 seconds after startup (`HistoryCleanupSchedule.FirstDelay`,
jittered and capped by the interval), then every `RequestHistory.CleanupIntervalSeconds` (management history:
hourly). Retention deletes and the `cleanup` routes delete in short statements paced by one shared
`HistoryCleanupPacer` (`Database/`): each statement is sized to take about 75 ms (50 to 5,000 rows, adapting to the
measured rate), the pacer waits at least twice the statement's time before the next, and starts none while any
history writer queue (`QueueFill`) is over 25% full (after 10 s it runs one 50-row chunk anyway). The three
cleanups share the daemon's pacer, so they take turns and the writers sharing the SQLite connection keep writing
(the driver delete methods take the pacer). `RequestHistory.MaxRecords` is enforced by
`IRequestHistoryMethods.DeleteOldestBeyondAsync(keep, pacer)`: one indexed read finds the oldest record to
keep (time, then request ID, on `idx_history_time`) and everything before it is deleted in chunks. On PostgreSQL
each chunk deletes by `= ANY(ARRAY(...))`. Tests: `V7Unit_History`, `V7Int_History`.

### Client Disconnects

`GatewayService.ProxyRequest` links every origin wait (the `MaxParallelRequests` slot, response headers, each body
read) to `ctx.Token`, which Watson cancels when the client disconnects (HTTP/1.1, polled every 50 ms) or resets its
stream (HTTP/2/3), and treats a `false` from `SendChunk` as a disconnect. The result is `ProxyOutcome.ClientDisconnected`:
no retry or failover, no passive-health failure, the origin response disposed. `OriginHttpClientCache` sets
`MaxResponseDrainSize = 0` so disposing an unfinished response closes the origin connection immediately.

### Rate Limiting

Two independent limits:
- Per-client token bucket per endpoint (`RateLimit`, `Policies/RateLimiter.cs`), keyed by client IP, header,
  cookie, query, route parameter, identity, or a global key; `429` with `Retry-After` and `RateLimit-*` headers.
  In-memory, per instance, unless `RateLimit.Scope` is `Shared` (`SharedRateLimiter`, sliding window in the
  shared state store).
- Per-origin concurrency (`MaxParallelRequests`, `RateLimitRequestsThreshold`); `429` when exceeded.

### Authentication/Authorization

Built-in API key (`ApiKeyAuthenticator`, static keys or credential-store credentials scoped by
`ApiKeyEndpoints`), JWT (`JwtAuthenticator`, HMAC or JWKS), HTTP Basic (7.4.0, `BasicAuthenticator`), and forward
authentication (7.4.0, `ForwardAuthenticator`) per endpoint, tried in that order for routes in the `Authenticated`
group (`GatewayService.AuthenticateAsync`); the first success wins. When none is enabled
(`EndpointAuthenticationPolicy.AnyBuiltInEnabled`), the `AuthenticateAndAuthorize` callback in
`SwitchboardCallbacks` decides, as before; with `InvokeCallback` it runs after built-in authentication too.
`AuthContext.Identity`/`Method`/`Claims` carry the result. Credentials with non-empty `ApiKeyEndpoints` are
gateway-only (the management API rejects them); credential/user changes through the management API call
`ManagementService.CredentialsChanged` → `GatewayService.ClearCredentialCache()`.
- Basic: `Users[]` with `PasswordHash` in the `PasswordHasher` format (`pbkdf2-sha256$iter$salt$hash`, the same as
  management users; `PasswordHasher.IsWellFormed` for validation). `BasicAuthenticator` caches results (success and
  failure) under an HMAC (random per-instance key) of user, password, and stored hash, bounded by
  `CacheMaxEntries` (emptied when full); unknown users cost a `VerifyDummy`. Failures carry
  `BasicAuthenticator.Challenge(realm)`; with JWT also enabled the 401 carries both challenges. A Basic success with
  `StripFromRequest` sets the internal `RequestFacts.StripAuthorization`, read by `BuildOutgoingHeaders`.
  `POST /auth/basic/hash` (`ManagementService.Auth.cs`, write access) returns `BasicAuthenticator.HashPassword`.
- Forward auth: `ForwardAuthenticator.AuthenticateAsync` (from `GatewayService.RunForwardAuthAsync`) builds the
  subrequest (`BuildRequest`: allow-listed `RequestHeaders`, then `X-Forwarded-Method/Proto/Host/Uri/For` and
  `x-sb-request-id` from the facts) and sends it through a pooled client per scheme, authority, `OriginTls.Key`, and
  timeout (`OriginHttpClientCache.CreateHandler`, so no redirects and no cookies). `2xx` → `Allowed` with
  `CopyHeaders` (`SelectCopiedHeaders`; `IsCopyable` refuses hop-by-hop, framing, and Host) stored on the internal
  `RequestFacts.ForwardAuthHeaders` and set by `BuildOutgoingHeaders` after the client copy loop, which drops every
  `ProtectedRequestHeaders` name (copied headers and `IdentityHeader`) on every request to the endpoint. Other
  statuses → `Denied`, relayed by `SendForwardAuthDenialAsync` (status, body up to 64 KiB, `RelayedResponseHeaders`;
  gRPC gets `SendErrorAsync`). Timeout → 504, unreachable → 503 (fail closed, policy `auth`). The success cache is
  keyed by endpoint, URL, and a SHA-256 of `CacheKeyHeader`/`CacheKeyCookie`. Telemetry
  `switchboard_forward_auth_total`, `switchboard_forward_auth_duration_seconds`, auth failure reasons `denied`,
  `timeout`, `unavailable`; analytics `AuthFailuresBasic`, `AuthFailuresForwardAuth`, `ForwardAuthSubrequests`.
  `SecretRedactor` treats an enabled `CacheKeyHeader` as a credential.
- Tests: `V74Unit_BasicAuth`, `V74Unit_ForwardAuth`, `V74Int_BasicAuth`, `V74Int_ForwardAuth`
  (`Suites/V74AuthenticationSuites*.cs`; the auth service is a `ScriptedOrigin`).

### Request Flow

1. **Request Reception**: the `GatewayListener` for one `Listeners.Http` entry receives the request (the
   management API, `/openapi.json`, and `/swagger` are on the separate management listener and never reach the
   gateway). Pre-routing answers ACME HTTP-01 challenges on plain-HTTP listeners and buffers non-gRPC HTTP/2 and
   HTTP/3 bodies. `GatewayService.BuildFacts()` sets `RequestFacts.ListenerId` and resolves the client IP, scheme,
   host, and port with `ClientAddressResolver` (forwarding headers trusted only from `Forwarding.TrustedProxies`)
2. **OPTIONS**: `GatewayService.OptionsRoute()` handles every OPTIONS request. A gateway CORS preflight is
   answered (204) from the effective `CorsPolicy` (endpoint `Cors` or global `Cors`) when enabled; otherwise an
   OPTIONS that matches an endpoint OPTIONS route is proxied, else 204 with `Allow` and no CORS headers
3. **Endpoint Matching**: `RouteMatcher.FindEndpoint(endpoints, method, url, facts)`: only endpoints that serve
   `facts.ListenerId` (`ApiEndpoint.ServesListener`: empty `Listeners` serves every listener), then host tiers (exact,
   wildcard, any; endpoints with `MatchConditions` or a `Match` expression first within a tier), then path precedence (non-catch-all
   in configuration order, then the most specific catch-all). No match → 400, or 404 naming `Management.Port` for a
   path under `Management.BasePath`, `/openapi.json`, or `/swagger...` while management is on (`ManagementPortFor`).
   With `Callbacks.DecideUnmatchedRequests` and `DecideRequest` assigned, the decision hook sees an unmatched request
   first (`EndpointId` null); its `Respond` answers, `Continue` falls through to the 400/404
4. **IP Filter** → 403 `Forbidden`
5. **Maintenance** → `Maintenance.StatusCode` (default 503) with optional templated body and `Retry-After`
6. **BlockHttp10** → 505
7. **Authentication** (authenticated routes): API key, then JWT, then Basic, then forward auth (7.4.0), then the
   optional callback; or the callback alone. Failure → 401 `AuthenticationFailed` / `TokenExpired` (with
   `WWW-Authenticate` for JWT and Basic); with forward auth enabled its answer instead (relayed denial, 503
   unreachable, 504 timeout); the callback's authentication
   and authorization must both be Success; authentication Success with authorization Denied → 403 `Forbidden` with
   `Callbacks.LegacyDenialStatus` `DistinguishForbidden`, 401 with the default `AlwaysUnauthorized`
7a. **Decision hook** (v7.1.0, `GatewayService.DecisionHook.cs`): when the endpoint's `Hooks.DecisionHandler` names a
   key, `RunDecisionHookAsync` builds a `GatewayDecisionContext` (copies of headers, query, route parameters) and calls
   `Callbacks.DecideRequest` with the request token linked to the hook timeout (`Hooks.DecisionTimeoutMs`, else
   `Callbacks.HookTimeoutMs`). `Respond` → `SendDecisionResponseAsync` (any 200-599, `x-sb-request-id`, CORS,
   response `HeaderRules`, compression, analytics source `Hook`). `Continue` → `ApplyContinueDecision` stores the
   validated decision in the internal `RequestFacts.Decision` (path, query, and header rewrites are read from it
   on every attempt; `State` rides along for later hooks) and applies `Identity`/`Claims` to `facts.Identity` and a
   new `AuthContext`. Fail closed: no `DecideRequest` → 503, exception, null, or invalid decision → 500, timeout →
   504; logs carry the request ID and exception type only. `HistoryTags` and `CaptureBodies` go to the
   `RequestCaptureContext`. Telemetry: `HookTelemetry` (`switchboard_hook_*`, span `hook decision`). A `Respond`
   below 400 sets analytics source `Hook` only; 400 and up also go through `RecordGatewayResponse` (`hook_respond`).
   E4 body access: before the context is built, `PrepareDecisionBodyAsync` (only with `DecideRequest` assigned and an
   endpoint) decides `BodyState`: `Streamed` (limit 0, route outside `Hooks.DecisionBodyRoutes` via
   `RouteMatcher.MatchesAny`, chunked, gRPC, WebSocket upgrade), `TooLarge` (length over `DecisionBodyLimitBytes` or
   `MaxRequestBodySize`, or decoded length over the limit), else `Buffered`: reads with `ctx.Request.ReadBodyAsync`
   unless `IsRequestBodyBuffered` (HTTP/2 and HTTP/3 pre-buffered), which marks it buffered for the rest of the
   pipeline (sent from memory, retryable), then `TryDecodeRequestBodyAsync` (the shared `DecompressRequests` step;
   the later Request-Decompression region skips when `state.RequestCodings` is set). `ProxyAttemptState` is created
   before the hook for this. `ProxyRequest` sends `facts.Decision.ReplacementBody` (and `ReplacementContentType`) as
   `ByteArrayContent` on every attempt
8. **Rate Limit** → 429 `SlowDown`
9. **Body size** → 413
9b. **Endpoint action** (7.4.0, `GatewayService.EndpointActions.cs`): `Action` `Respond` or `Redirect` →
   `SendEndpointActionAsync` (`StaticResponseRenderer`: bare `{name}` route parameters and `{status}` beside the
   `HeaderTemplate` variables, values JSON- or HTML-escaped by body content type, control characters stripped from
   header values, `TryBuildLocation` percent-encodes per URL part, refuses a host part that is not a host[:port], and
   collapses a leading `//`; an unbuildable location is 500 `redirect_invalid`). `SendGeneratedAsync` sends it with
   `x-sb-request-id`, `ApplyResponseDecorations`, compression, capture, and HEAD framing; analytics source `Static`,
   counter `StaticResponses`, `switchboard_static_responses_total`, history tag `sb.action`. Runs before request
   decompression, body filters, the affinity cookie, WebSockets, the cache, and origin selection. Such endpoints take
   no origins (`PolicyValidator` `InvalidEndpointAction` with bound origins; `ManagementService.CreateMappingAsync`
   refuses); origin-only policies are `StaticEndpointIgnoredPolicy` warnings (`PolicyValidator.FindIgnoredForAction`)
10. **Affinity cookie** decoded and verified (`AffinityCookieCodec`)
11. **WebSocket**: an upgrade request is tunneled by `ProxyWebSocketAsync()` (`UpgradeTunnel`), HTTP/1.1 only.
    With `Hooks.WebSocketInterceptor` (v7.1.0, `GatewayService.WebSocketInterception.cs`) the factory is resolved
    from `Callbacks.WebSocketInterceptors` first (none → 503 before the origin), `Sec-WebSocket-Extensions` is
    removed from the upgrade, and after the `101` a `WebSocketMessageRelay` wraps both streams with
    `WebSocket.CreateFromStream` (client side as server) and relays complete messages through the interceptor:
    ArrayPool buffers up to `WebSocketMaxMessageBytes` (over → 1009 both sides), one call per message per
    direction in order, `Callbacks.HookTimeoutMs` per call, exception/null/timeout → 1011 (D4), close handshakes
    forwarded, abort after 5 s. Open relays are listed by `SwitchboardDaemon.GetWebSocketConnections` and closed
    with 1001 by `StopListenersAsync`. They are still counted as WebSocket tunnels (analytics, telemetry).
    Telemetry: `WebSocketInterceptionTelemetry` (`switchboard_ws_messages_intercepted_total{direction,verdict}`)
    and `HookTelemetry` hook `websocket` (span `hook websocket` per message)
    - **Response cache** (`Cache.Enabled`, GET/HEAD): a fresh entry is sent from the cache (`X-Cache: HIT`);
      `only-if-cached` with nothing cached → 504; concurrent misses coalesce behind one origin request. Skipped
      (`CacheRequestState.Bypass`, no lookup and no store) when `facts.ResponseTransform` is set (E5, plan Q4),
      and when a `Continue` decision rewrites the request (`GatewayDecision.RewritesRequest`: path, query, set or
      removed headers, replacement body) without `CacheVaryKey`; with `CacheVaryKey` the base key gets
      `vary={key}|` (`HttpCacheRules.BaseKey` five-argument overload), so purges by URL still cover it
12. **Origin Selection and retry loop**: `FindOriginServer()` → `OriginSelector`; with `RetryPolicy.WaitForOriginMs`
    the first selection waits for an origin (`WaitForOriginAsync`); a `Reject` pinning rule with
    an unavailable origin → 503. Per-origin concurrency check → 429. Idempotent methods retry up to
    `MaxRetries` with backoff, `Retry-After`, and the retry budget; other methods (POST, PATCH) retry only when
    the failed attempt never reached the origin (`ProxyAttemptState.RequestNotSent`: connect, DNS, or TLS failure)
13. **URL Rewriting**: `UrlTools.RewriteUrl()` applies any configured URL transformations (method-specific rules before any-method rules; within each, non-catch-all before the most specific catch-all)
14. **Proxy Request**: `GatewayService.ProxyRequest()` forwards with the origin's pooled
    `HttpClient` (`OriginHttpClientCache`) directly, not RestWrapper: `HttpRequestMessage` with the version from
    `OriginProtocolSelector` (origin `Connection.Protocol`), `HttpCompletionOption.ResponseHeadersRead`, chunked
    client uploads and bodies over `Constants.BufferedBodyLimit` streamed through `ClientBodyContent`. Outgoing headers: `X-Forwarded-*` (client values replaced),
    `Forwarded` stripped from untrusted peers, API key stripped, `Authorization` stripped after Basic, forward-auth
    headers (client copies dropped, the service's values set), JWT claims forwarded, request `HeaderRules`, then the
    decision's `RemoveHeaders`/`SetHeaders` (`ApplyDecisionHeaders`; blocked headers win either way). The path and query
    come from `BuildOriginPathAndQuery`: `RewriteUrls`, then the decision's `RewritePath`/`RewriteQuery`. Timeouts → 504 `GatewayTimeout` (`connect`, `response_headers`); idle timeout aborts
    a stream. No successful origin → 502
15. **Response Transform** (E5, `GatewayService.ResponseTransform.cs`): `RunDecisionHookAsync` turns a `Continue` decision with
    `ResponseMode` != `None` into `facts.ResponseTransform` (`ResponseTransformPlan`: mode, limit, unbufferable rule,
    the delegates read once, `HookTimeoutMs`, State); a missing delegate is an invalid decision (500 before the origin).
    In `ProxyRequest` it is null for gRPC and stale-while-revalidate refreshes; `Buffered`/`EventStream`/`Stream`/`ByContentType` send
    `Accept-Encoding: identity`, and a `Buffered` length within `ResponseBufferLimitBytes` overrides the 1 MiB
    large-response relay. The `Response-Transform` region runs after the retry-deferral check, stale-if-error, the
    cache store, and the refresh return, before Capture, `LearnAsync` (which reads the origin's header captured
    before), and decorations: `StripHopByHop`, then `TransformOriginResponseAsync` (no body, i.e. HEAD/204/304 →
    HeadersOnly; `Buffered` needs the body in memory, decodes gzip/deflate/br via `RequestDecompressor`, else
    `OnUnbufferableResponse`: PassThrough → HeadersOnly, Fail502 → 502 policy `response_unbufferable`). `EventStream`
    on a `text/event-stream` body sets `transformEvents`, and the chunk relay calls `RelayTransformedEventsAsync`
    (`ServerSentEventParser` → `GatewayServerSentEvent` → `TransformEvent` per event, one `SendChunk` per read).
    Failures: before any byte `SendTransformErrorAsync` (500 `hook_error`, 504 `hook_timeout`, 502 for unbufferable and
    `event_too_large`); after bytes, `AbortClientConnection`. Cache invalidation uses the origin's status. Telemetry
    `HookTelemetry` hooks `response`/`event`, spans `hook response`/`hook event`. HEAD: the transform gets HeadersOnly
    and the send uses the HEAD branch (origin `Content-Length`, no body) between the compressed and buffered sends. The completion
    summary's status is the transformed one and `BytesOut` the body sent (for `EventStream`, `EventRelayProgress.BytesSent`)
    7.2.0 (SB-2): `Stream` (`TransformChunk`/`ChunkTransforms`, `RelayTransformedChunksAsync`, `Raw` reads or `Lines`
    via `StreamLineFramer`) and `ByContentType` (`GatewayResponseModeRule`; decision rules, else endpoint
    `Hooks.ResponseModeRules`, else `Defaults()`; every rule's delegate checked at decision time). `ProxyRequest` calls
    `ResponseTransformPlan.Resolve(hasBody, contentType)` when headers arrive (sets `EffectiveMode`; no match → HeadersOnly).
    Events and chunks may `EmitBefore`/`EmitAfter`; `NotifyStreamEnd` adds an `IsEndOfStream` call; emitted items over
    `ItemLimitBytes` (`StreamItemLimitBytes` ?? `ResponseBufferLimitBytes`) fail with `event_too_large`/`item_too_large`.
    `BufferUnknownLength` reads a length-less body through `UnknownLengthBody` (the one place it is allocated; up to
    limit+1, `Replay()` prefixes the read bytes). Relays are strictly serial (read, transform, write), no queue.
    `OnUnbufferableResponse.Stream` falls back to EventStream/Stream. Counter `switchboard_response_mode_resolved_total`,
    hook `chunk`, span `hook chunk`.
15b. **Response rules** (7.4.0, `ResponseRules`, `ResponseRuleEvaluator`): in `ProxyRequest`, region `Response-Rules`,
    after the retry deferral and stale-if-error and before the cache store, `FindResponseRule` picks the first rule
    matching the status (`StatusCodeSet`) and optional header (`MatchConditionEvaluator`; Content-Type included). Not
    for gRPC, forwarded requests (`ProxyAttemptState.Forwarded`), or the cache's revalidation 304; a `Forward` rule is
    skipped when the request body was streamed. A refresh-only request returns without storing. `Respond`/`Redirect`/
    `Template` → `SendResponseRuleAsync` (source `Intercepted`; Template renders `ErrorResponseRenderer` with the origin's
    status or `Template.StatusCode`); `Forward` sets `state.PendingForward` and returns `Completed`, and `DefaultRoute`
    calls `ForwardForResponseRuleAsync`: one `ProxyRequest` to the rule's HTTP origin
    (`OriginSelector.AvailableForwardTarget`, first available instance), path from `Forward.Path`
    (`StaticResponseRenderer.TryBuildPath`, `state.ForwardPathAndQuery`), cache bypassed, no learning, no rules; failure
    502 `response_rule_forward_failed` (stale-if-error first). The origin response is disposed unread (connection
    closed); `RecordProxyOutcome` still records the origin's status. `NoteResponseRuleMatch`: counter
    `ResponseRuleMatches`, `switchboard_response_rules_total`, span tags, history tags `sb.response_rule`,
    `sb.rule_action`, `sb.origin_status` (only with room under `GatewayDecision.MaxHistoryTags`). Tests:
    `V74EndpointActionSuites.cs` (`V74Unit_StaticEndpoints`, `V74Unit_ResponseRules`) and `.Integration.cs`
    (`V74Int_StaticEndpoints`, `V74Int_ResponseRules`)
16. **Response Handling**: hop-by-hop headers stripped, `x-sb-origin-id` and `x-sb-request-id` added, CORS
    applied (replacing upstream CORS headers only when the policy is enabled), `RateLimit-*` headers, affinity
    `Set-Cookie`, then response `HeaderRules`, then `Compression` (`ResponseCompressor.Decide`; chunked bodies
    through `StreamingCompressor`, never SSE). Streamed responses (chunked, SSE, or unknown length) are relayed as raw bytes, chunk by chunk as each read completes, nothing held back and nothing re-framed. Responses with a `Content-Length` over the buffered limit are relayed as they arrive with that `Content-Length`. Every error Switchboard
    generates goes through `ErrorResponseRenderer` with `SwitchboardSettings.ErrorResponses`
17. **Recording**: `DefaultRoute`'s finally block records the request metrics (`SwitchboardTelemetry.RecordRequest`,
    with the listener label), the analytics record (`RecordAnalytics`; `OptionsRoute` also records a rejected CORS
    preflight), and queues the history record (`RequestHistoryCaptureService.Submit`). With `Callbacks.RequestCompleted`
    assigned (E6, v7.1.0), it also builds a `GatewayRequestSummary` (`GatewayService.Completion.cs`, `ReportCompletion`)
    from `facts.AnalyticsMarks` (`Policy` is the error category, `ClientAbortStatus`, `UpgradedTicks`, `TraceId`),
    `facts.OriginTarget` (the last origin URL; `OriginPath`), and `facts.Decision ?? facts.RespondDecision` (`State`,
    `HistoryTags`), and hands it to `CompletionDispatcher`; `OptionsRoute` reports the preflights and `Allow` answers it
    produces. With no callback nothing is built or queued

A TCP connection takes a shorter path: `TcpListenerHost` accepts it (closing the excess over `MaxConnections`),
`TcpProxyService` reads the inbound PROXY v2 header when the listener accepts one, finds the listener's TCP
endpoint, applies its `IpFilter`, selects and dials an origin (with
failover and the optional PROXY v2 header), relays both directions until a close, then records telemetry,
analytics, the TCP session row, and the connection log lines. `SubmitSession` (every connection ends there once,
and `RecordRejectedLimit` for `MaxConnections` refusals) also queues a `TcpSessionSummary` for
`Callbacks.TcpSessionCompleted` when one is assigned, built from the session record plus the handler's
`TcpSessionContext.State` (`TcpProxyConnection.HandlerContext`).

Completion queue (E6): `Services/CompletionDispatcher` is one bounded `Channel` (capacity
`Callbacks.CompletionQueueCapacity`, read when the first summary creates it) with one consumer task, shared by the
gateway and the TCP proxy (`GatewayService.Completion`, `TcpProxyService.Completion`; the daemon's `_Completion`, a
field created with the daemon and handed to each consumer in `StartServicesAsync` next to its construction).
A full queue, or a summary after disposal, is dropped and counted (`switchboard_completion_dropped_total{kind}`); a
callback exception is logged with the ID and type only and counted under `hook` `request_completed` or
`tcp_session_completed`, never retried. `StopListenersAsync` stops accepting, closes intercepted WebSockets with
1001 (E7), waits for idle, then drains it for up to `Shutdown.DrainTimeoutMs`; `Dispose` disposes it after the TCP
proxy with the same budget and counts what is left as dropped. A daemon that never started has no queue, so both
return at once.
Tests: `V71CompletionSuites.cs` (`V71Unit_Completion`) and `V71CompletionSuites.Integration.cs` (`V71Int_Completion`,
including `AcceptanceLoad`, whose length is `SWITCHBOARD_TEST_COMPLETION_LOAD_SECONDS`, default 5).

### Special Request Types

- **Chunked Transfer Encoding**: chunked client uploads stream to the origin through `ClientBodyContent` (in
  v6.0.0 they were in fact read in full through `DataAsBytes` first); chunked
  or unknown-length responses are relayed as raw bytes with `ctx.Response.SendChunk` as each read completes
- **Server-Sent Events (SSE)**: detected by content-type `text/event-stream` and relayed the same way, as raw
  bytes (never parsed or re-serialized, so `id:`/`event:`/`retry:`/comments survive), except under an `EventStream`
  response transform (step 15), where events are parsed and unchanged events are still sent byte for byte
- **WebSockets**: `GET` with `Upgrade: websocket` on a matched route, tunneled after the normal policy checks;
  relayed as messages through an application interceptor when the endpoint names `Hooks.WebSocketInterceptor`
- **gRPC**: HTTP/2+ with `application/grpc` (`GrpcProtocol`). Always streamed, trailers relayed (`RelayTrailers`),
  `TE: trailers` re-added for the origin, gateway errors sent as Trailers-Only `grpc-status` by `SendErrorAsync`.
  All four call types: `StreamRequestBodies` is always on, gRPC request bodies are relayed through
  `ClientBodyContent` as they arrive, and `BufferRequestBodyAsync` (pre-routing and `OptionsRoute`) reads every
  other HTTP/2 and HTTP/3 body in full first, so the rest of the pipeline sees a buffered body, except one that
  declares a `Content-Length` over `Constants.BufferedBodyLimit` on a gateway route (streamed like HTTP/1.1)
- **OPTIONS Requests**: Handled by `GatewayService.OptionsRoute()` (see Request Flow step 2)

### CORS

Breaking in v6: gateway routes get no CORS headers unless a `CorsPolicy` is enabled (endpoint `Cors`, else
global `SwitchboardSettings.Cors`, disabled by default). `SwitchboardDaemon.RemoveDefaultCorsHeaders` strips
Watson's stock `Access-Control-*` default headers (Watson's HTTP/1.1, HTTP/2, and HTTP/3 responses all read the
listener's one `WebserverSettings.Headers.DefaultHeaders`, so every protocol is covered; `V71Int_Fixes`). With no
enabled policy an origin's own CORS headers are relayed unchanged; management API and OpenAPI responses (on the management listener)
still receive `Access-Control-Allow-Origin: *` through its pre-routing hook (`ManagementPreRoutingAsync`, which also
answers ACME challenges when its TLS is off and buffers request bodies). Unknown paths there are `404`.

## Coding Standards

### Namespace and Using Statements
- Namespace declaration must be at the top
- Using statements must be contained INSIDE the namespace block
- Microsoft and standard system library usings first, in alphabetical order
- Other using statements follow, in alphabetical order

### Documentation
- All public members, constructors, and public methods must have XML documentation
- No documentation for private members or private methods
- Document default values, minimum/maximum values where appropriate
- Document thread safety guarantees
- Document nullability in XML comments
- Document exceptions using /// <exception> tags

### Naming Conventions
- Private class member variables start with underscore, then Pascal case: `_FooBar` not `_fooBar`
- Use explicit types, never `var`
- One class or one enum per file

### Properties and Members
- Public members must have explicit getters/setters with backing variables for validation
- Avoid constants for configurable values - use public members with backing private members
- Use nullable reference types (`<Nullable>enable</Nullable>`)

### Async and Threading
- Async methods must accept CancellationToken parameter (unless class has CancellationToken member)
- Use `.ConfigureAwait(false)` where appropriate
- Check cancellation at appropriate places
- Document thread safety guarantees
- Use Interlocked for simple atomic operations
- Prefer ReaderWriterLockSlim over lock for read-heavy scenarios

### Error Handling
- Use specific exception types, not generic Exception
- Include meaningful error messages with context
- Consider custom exception types for domain-specific errors
- Use exception filters when appropriate: `catch (SqlException ex) when (ex.Number == 2601)`
- Validate input parameters with guard clauses
- Use `ArgumentNullException.ThrowIfNull()` for .NET 6+
- Proactively eliminate null exception scenarios

### Resource Management
- Implement IDisposable/IAsyncDisposable for unmanaged resources
- Use 'using' statements or declarations for IDisposable objects
- Follow full Dispose pattern with `protected virtual void Dispose(bool disposing)`
- Always call `base.Dispose()` in derived classes

### LINQ and Collections
- Prefer LINQ methods over manual loops when readable
- Use `.Any()` instead of `.Count() > 0`
- Use `.FirstOrDefault()` with null checks rather than `.First()`
- Be aware of multiple enumeration - consider `.ToList()` when needed
- When implementing IEnumerable methods, create async variants with CancellationToken

### Restrictions
- Avoid tuples unless absolutely necessary
- No `Console.WriteLine` statements in library code
- No assumptions about opaque class members/methods - ask for implementations

## Framework

- .NET 10.0 (net10.0 only)
- Uses Watson webserver framework for HTTP handling
- SerializationHelper for JSON configuration
- SyslogLogging for logging infrastructure
- `HttpClient` over a pooled `SocketsHttpHandler` per origin for proxying (RestWrapper is still used elsewhere)
- Microsoft.IdentityModel.JsonWebTokens for JWT validation

## Configuration File Structure (sb.json)

Configuration files follow this structure:

```json
{
  "Logging": {
    "Servers": [],           // Syslog servers for logging
    "LogDirectory": "./logs/",
    "LogFilename": "./switchboard.log",
    "ConsoleLogging": true,
    "MinimumSeverity": 1     // 0=Debug, 1=Info, 2=Warn, 3=Error, 4=Alert
  },
  "Endpoints": [
    {
      "Identifier": "unique-id",
      "Name": "Display Name",
      "LoadBalancing": "RoundRobin",  // RoundRobin, Random, LeastConnections, PowerOfTwoChoices, Weighted, LatencyBased, Hash, FirstAvailable
      "TimeoutMs": 60000,
      "BlockHttp10": false,
      "MaxRequestBodySize": 536870912,
      "AuthContextHeader": "x-sb-auth-context",
      "IncludeAuthContextHeader": true,
      "Unauthenticated": {
        "ParameterizedUrls": {
          "GET": ["/public", "/api/users/{id}"],
          "POST": ["/api/signup"]
        }
      },
      "Authenticated": {
        "ParameterizedUrls": {
          "GET": ["/secure", "/api/profile/{id}"],
          "POST": ["/api/secure"]
        }
      },
      "RewriteUrls": {
        "GET": {
          "/api/users/{id}": "/users/{id}"  // Rewrite before forwarding
        }
      },
      "OriginServers": ["server1", { "Identifier": "server2", "Priority": 1 }],  // strings or mapping objects
      "Listeners": [],                 // HTTP listener IDs; empty serves every HTTP listener
      // v6 policies (all optional; see POLICIES.md)
      "Hosts": [],
      "MatchConditions": [],
      "Match": null,                   // 7.4.0: { "All" | "Any": [...] } or { "Not": {...} } or { "Condition": {...} }
      "HeaderRules": [],
      "RateLimit": { "Enabled": false },
      "Cors": null,                    // null inherits the global Cors
      "Affinity": { "KeySource": null, "Cookie": { "Enabled": false } },
      "Authentication": { "ApiKey": { "Enabled": false }, "Jwt": { "Enabled": false }, "Basic": { "Enabled": false }, "ForwardAuth": { "Enabled": false }, "InvokeCallback": false },
      "IpFilter": { "Enabled": false, "Mode": "Allow", "Cidrs": [] },
      "Maintenance": { "Enabled": false },
      "RetryPolicy": { "RetryOnStatusCodes": [] },
      "Timeouts": { "ConnectTimeoutMs": 0, "ResponseHeadersTimeoutMs": 0, "IdleTimeoutMs": 0 },
      "Compression": { "Enabled": false },
      "Cache": { "Enabled": false, "DefaultTtlSeconds": 0, "VaryHeaders": [] },
      "PinningRules": []
    }
  ],
  "Origins": [
    {
      "Identifier": "server1",
      "Name": "Origin Server 1",
      "Hostname": "localhost",
      "Port": 8001,
      "Ssl": false,
      "HealthCheckIntervalMs": 10000,
      "HealthCheckMethod": "GET",
      "HealthCheckUrl": "/",
      "UnhealthyThreshold": 2,
      "HealthyThreshold": 2,
      "MaxParallelRequests": 10,
      "RateLimitRequestsThreshold": 30,
      "HealthCheckRules": { "ExpectedStatusCodes": null, "TimeoutMs": 1000 },
      "Connection": { "DnsRefreshSeconds": 300, "IdleConnectionSeconds": 90, "MaxConnections": 0, "Protocol": "Http11", "ProtocolFallback": true }
    }
  ],
  "BlockedHeaders": ["connection", "host"],  // Global blocked headers
  "Listeners": {
    "Http": [ { "Id": "default", "Hostname": "localhost", "Port": 8000, "Ssl": { "Enable": false } } ],
    "Tcp": []
  },
  "Shutdown": { "ReadinessGraceMs": 0, "DrainTimeoutMs": 10000 },
  "Management": { "Enable": true, "Hostname": "localhost", "Port": 9000, "Ssl": { "Enable": false } },
  // "Webserver" (v6) is deprecated: applied to the Management bind settings with a warning
  "Forwarding": { "TrustedProxies": [] },
  "Cors": { "Enabled": false },
  "ErrorResponses": [],
  "AffinityCookieSecret": null,
  "ResponseCache": { "Store": "Memory", "MemoryMaxBytes": 67108864 },
  "SharedState": { "Store": "Memory" },
  "TcpEndpoints": [],                // { "Identifier", "Listener", "OriginServers", "LoadBalancing", ... }
  "Analytics": { "Enable": true },
  "TcpSessionHistory": { "Enable": true, "RetentionDays": 7 },
  "ManagementHistory": { "Enable": true }
}
```

## Important Implementation Details

### Thread Safety
- `OriginServer` uses `lock (Lock)` for health status synchronization
- `ApiEndpoint` uses `lock (Lock)` for load balancer index updates
- Origin request counters use `Interlocked` operations
- Semaphore limits parallel requests per origin server

### Error Responses
Switchboard returns structured error responses using `ApiErrorResponse`:
- **400 Bad Request**: No matching API endpoint found; WebSocket upgrade over HTTP/2 (the management API also returns 400 for an invalid route or rewrite pattern and for invalid policies)
- **401 Unauthorized**: Authentication failed (`AuthenticationFailed`, or `TokenExpired` for an expired JWT)
- **403 Forbidden**: Endpoint IP filter rejected the client
- **413 Payload Too Large**: Request body over `MaxRequestBodySize`
- **429 Too Many Requests**: Endpoint per-client rate limit, or the origin's concurrency threshold
- **502 Bad Gateway**: No origin available, or every attempt failed
- **503 Service Unavailable**: Endpoint in maintenance (status configurable), a `Reject` pinning rule's origin is unavailable, or the forward authentication service is unreachable
- **504 Gateway Timeout**: Connect or response-headers timeout on the last attempt, or the forward authentication service timed out
- **505 HTTP Version Not Supported**: HTTP/1.0 blocked (if configured)

Bodies can be replaced per status with `SwitchboardSettings.ErrorResponses` (`ErrorResponseRenderer`).

### Health Check Behavior
- Health checks run continuously in background thread (`HealthCheckService`)
- Origin marked unhealthy after `UnhealthyThreshold` consecutive failures
- Origin marked healthy after `HealthyThreshold` consecutive successes
- Load balancer only selects from healthy origins
- If all origins unhealthy, returns 502 Bad Gateway