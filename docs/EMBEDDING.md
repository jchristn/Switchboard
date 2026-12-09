# Embedding Switchboard

Switchboard ships as a NuGet package (`SwitchboardApplicationProxy`) as well as a server, and an application can
run the whole gateway in its own process: listeners, routing, health checks, the TCP proxy, history, and
analytics. This guide is for that application. It starts with the parts every embedder meets on the first day:
how the daemon starts and stops, what it writes and what it creates in the database, configuration built in code,
and origin drain without the management API.

The rest covers the callbacks: in-process code that can answer, rewrite, or tag each request before it reaches an
origin (with its body) and change the response on the way back, code that takes over the TCP sessions of a TCP
endpoint, code that sees every message of a WebSocket connection, and callbacks that hear how every request and
TCP session ended. All of it arrived in v7.1.0.

`src/SampleApplication` is a complete, runnable host that follows every recommendation below.

- [Lifecycle](#lifecycle)
  - [Assigning callbacks](#assigning-callbacks)
- [Host options](#host-options)
- [Default administrator and secrets](#default-administrator-and-secrets)
  - [Security checklist](#security-checklist)
- [Configuration in code](#configuration-in-code)
  - [Applying a configuration](#applying-a-configuration)
  - [History and analytics switched off](#history-and-analytics-switched-off)
- [Origins and drain](#origins-and-drain)
- [Callbacks](#callbacks)
- [The decision hook](#the-decision-hook)
  - [Naming a handler](#naming-a-handler)
  - [Where it runs](#where-it-runs)
  - [What the hook sees](#what-the-hook-sees)
  - [What the hook returns](#what-the-hook-returns)
  - [Request bodies](#request-bodies)
  - [Failures](#failures)
  - [Requests that match no endpoint](#requests-that-match-no-endpoint)
  - [Telling 401 from 403 in the legacy callback](#telling-401-from-403-in-the-legacy-callback)
  - [Observing the hook](#observing-the-hook)
  - [Several instances](#several-instances)
  - [Example](#example)
- [Response transforms](#response-transforms)
  - [Asking for a transform](#asking-for-a-transform)
  - [Transforming a response](#transforming-a-response)
  - [Transforming server-sent events](#transforming-server-sent-events)
  - [What is never transformed](#what-is-never-transformed)
  - [Order of operations](#order-of-operations)
  - [Transform failures](#transform-failures)
  - [Observing transforms](#observing-transforms)
  - [Transform example](#transform-example)
- [TCP session handlers](#tcp-session-handlers)
  - [Wiring](#wiring)
  - [The factory and the handler](#the-factory-and-the-handler)
  - [TcpSessionContext](#tcpsessioncontext)
  - [Dialing origins](#dialing-origins)
  - [Relaying with TcpRelay.PumpAsync](#relaying-with-tcprelaypumpasync)
  - [Example: a password line, then relay](#example-a-password-line-then-relay)
  - [What still applies](#what-still-applies)
- [WebSocket interception](#websocket-interception)
  - [Registering an interceptor](#registering-an-interceptor)
  - [Messages and verdicts](#messages-and-verdicts)
  - [Closing a connection from the application](#closing-a-connection-from-the-application)
  - [WebSocket failures](#websocket-failures)
  - [Observing interception](#observing-interception)
  - [WebSocket example](#websocket-example)
- [Completion callbacks](#completion-callbacks)
  - [Which requests get a summary](#which-requests-get-a-summary)
  - [GatewayRequestSummary](#gatewayrequestsummary)
  - [TcpSessionSummary](#tcpsessionsummary)
  - [The queue, drops, and failures](#the-queue-drops-and-failures)
  - [Shutdown](#shutdown)
  - [Example: metering by tenant](#example-metering-by-tenant)

## Lifecycle

A standalone server can afford to start everything in its constructor. An embedding application usually cannot,
because it has work to do between building the gateway and opening it to traffic: assigning callbacks, seeding
its own records through `SwitchboardDaemon.Client`, or replacing the DNS resolver in tests. Since 7.1.0 the
constructor and the start are separate steps when the host asks for it.

```csharp
SwitchboardHostOptions options = new SwitchboardHostOptions
{
    AutoStart = false,
    SeedDefaultAdmin = false,
    SettingsFilePath = null
};

using (SwitchboardDaemon daemon = new SwitchboardDaemon(settings, options))
{
    daemon.Callbacks = myCallbacks;          // in place before the first byte arrives
    await daemon.StartAsync(token);          // binds listeners, starts background services, readiness 200

    // ... run until the host decides to stop ...

    await daemon.StopAsync(token);           // graceful: readiness 503, grace period, drain
}                                            // Dispose releases the database and the logger
```

With `AutoStart = false` the constructor validates the settings (listeners, the management port, the admin
token rule below), opens the database and creates its schema, resolves the secret encryption key, seeds the
default administrator if asked to, and copies the settings' origins, endpoints, TCP endpoints, and blocked headers
into the database. Then it stops. No socket is bound, so a client trying the gateway port gets a refused
connection, and no background loop runs: no health checks, no configuration reload polling, no DNS expansion, no
analytics flush or sampling, no history writers or cleanup, no ACME renewal, no shared state store, no telemetry
export. `daemon.Client` works, and so does `daemon.OriginExpansion` (assign its `Resolver` here if you need to).
`daemon.TcpProxy`, `daemon.ManagementService`, `daemon.AnalyticsQuery`, `daemon.AnalyticsSampler`, and
`daemon.AnalyticsStorage` stay null until the start.

`StartAsync` first probes the configured ports again, since another process may have taken one after
construction. Then it does the rest in the order a standalone server does it, and marks readiness ready once every
listener is up, so `/_sb/ready` answers 200 from then on (before that, nothing is listening to answer). Calls made
at the wrong time throw:

| Call | Result |
|---|---|
| `StartAsync` a second time | `InvalidOperationException`; the running daemon is not affected |
| `StartAsync` on a daemon the constructor started (`AutoStart = true`) | `InvalidOperationException` |
| `StartAsync` after `StopAsync` | `InvalidOperationException`; build a new daemon |
| `StartAsync` after `Dispose` | `ObjectDisposedException` |
| `StartAsync` fails (a port cannot bind, the token is cancelled) | the exception is thrown, and whatever it started is stopped and the daemon disposed |
| `StopAsync` or `Dispose` on a daemon never started | works; nothing to drain |

`StopAsync` reports not ready, keeps serving for `Shutdown.ReadinessGraceMs`, then stops accepting on every
listener, closes [intercepted WebSocket connections](#websocket-interception) with `1001`, waits up to
`Shutdown.DrainTimeoutMs` for requests and TCP connections in flight, and finally delivers the
[completion summaries](#completion-callbacks) still queued, with the same budget. `Dispose` does the same without
the grace period, and works whether or not the daemon was started.

`IsStarted` tells the host which state it is in. `StartAsync` must not run at the same time as `StopAsync` or
`Dispose`.

The old constructor, `new SwitchboardDaemon(settings)`, is unchanged. It is the options constructor with every
option at its default, so it still starts everything before it returns, seeds the default administrator, and
reads and writes `./sb.json` (`Constants.SettingsFile`). `Switchboard.Server` uses it.

### Assigning callbacks

`SwitchboardDaemon.Callbacks` can be assigned at any time, and the rule is the same everywhere: the HTTP gateway
(which also handles WebSocket upgrades) and the TCP proxy all read the one current instance, once per request or
connection, into a local. An assignment therefore applies to requests and connections that start after it. A
request already past the point where it read the callbacks finishes with the instance it read, so it never sees
half of one set and half of another. Assigning `null` installs an empty `SwitchboardCallbacks`; the property is
never null.

Assigning before `StartAsync` is the only way to be sure the very first request goes through your code. With
`AutoStart = true` the listeners are already accepting when the constructor returns, so a request can arrive
before your assignment does.

The HTTP gateway reads `AuthenticateAndAuthorize`, the [decision hook](#the-decision-hook), the
[response transforms](#response-transforms), the [WebSocket interceptors](#websocket-interception), and
`RequestCompleted` from it. The TCP proxy holds the same instance (`daemon.TcpProxy.Callbacks`, set when the proxy
is created at the start and again at every assignment) and reads [`TcpSessionHandlers`](#tcp-session-handlers) and
`TcpSessionCompleted` from it, under the same rule. The [Callbacks](#callbacks) table lists every member.

When the daemon starts (in `StartAsync`, or in the constructor with `AutoStart = true`), it logs a
`HookHandlerNotRegistered` warning for every decision handler, WebSocket interceptor, and TCP session handler key
that the configuration names and the callbacks cannot resolve, before any listener accepts. An assignment after
the start checks the new instance again. With `AutoStart = true` the check runs before your code had a chance to
register anything, so expect the warning there; construct with `AutoStart = false` to have it mean something.

## Host options

`SwitchboardHostOptions` holds four settings. The defaults reproduce a standalone server exactly, so a host
changes only what it needs. The daemon copies the options when it is constructed; changing the instance afterwards
has no effect.

| Option | Default | What it does |
|---|---|---|
| `AutoStart` | `true` | `false` stops the constructor before anything binds or runs in the background; call `StartAsync` |
| `SeedDefaultAdmin` | `true` | `false` creates no user, no credential, and no bearer token, even in an empty database |
| `PersistGeneratedSecrets` | `true` | `false` keeps a generated `Management.SecretEncryptionKey` in memory instead of writing it into the settings file |
| `SettingsFilePath` | `Constants.SettingsFile` (`./sb.json`) | the one settings file the daemon may read or write; `null` turns every settings-file read and write off |

`SettingsFilePath = null` is the right choice for any host that builds `SwitchboardSettings` in code. Nothing is
read from or written to a settings file, including a `sb.json` that happens to sit in the working directory. The
management API refuses `PUT /settings` with `409 SettingsFileDisabled` before it changes anything: the changes
could not survive a restart, and the host would reapply its own settings at the next start anyway. `GET /settings`
still answers. The origins, endpoints, TCP endpoints, and blocked headers in the settings object are still copied
into the database at construction (that copy reads no file), so drain, the management API, and the dashboard see
them as configuration-file resources: listed, drainable, and not editable through the API.

A host that keeps a settings file but does not want the daemon writing to it can leave `SettingsFilePath` set and
turn `PersistGeneratedSecrets` off. The only write the daemon then makes to that file is a `PUT /settings` through
the management API.

## Default administrator and secrets

On a first start against an empty database, a standalone server creates user `admin` with password `password` and
a credential with bearer token `sbadmin`, and logs one warning naming them (never the password or the token). Someone
is about to log in to that server, so the account is useful there. Inside another application's process it is an
account nobody asked for with a password everybody knows, so a host can set `SeedDefaultAdmin = false` and no user,
credential, or token is created.

With seeding off, the management API needs a token of its own. `Management.AdminToken` defaults to `sbadmin`, and
the daemon cannot tell a token the host chose from the default it never changed. So when `SeedDefaultAdmin` is
false and `Management.Enable` is true, the constructor refuses to build the daemon unless `AdminToken` is set to
something other than `sbadmin`. It throws `ManagementConfigurationException` with `Code` `AdminTokenRequired`
before it opens the database or binds anything. Set a token of your own, or turn the management API off if your
application exposes its own administration.

The secret encryption key (`Management.SecretEncryptionKey`) protects credential tokens and ACME keys stored in the
database. When none is configured and the management API or ACME is on, the daemon generates one. With the
defaults it then writes the key into the settings file, if one exists at `SettingsFilePath`, so stored tokens can
still be revealed after a restart. With `PersistGeneratedSecrets = false` or `SettingsFilePath = null` the key lives
only in memory and a warning says so; tokens stored under it cannot be revealed after the process exits. A host
that needs them to survive should generate a key once, keep it in its own secret store, and set
`Management.SecretEncryptionKey` before constructing the daemon.

### Security checklist

Before an embedding application ships, go through this list.

- Turn the management API off (`Management.Enable = false`), or set `Management.AdminToken` to a secret of your
  own. With `SeedDefaultAdmin = false` the daemon enforces this.
- Construct with `SeedDefaultAdmin = false` unless you want the `admin`/`password` user and the `sbadmin` token in
  your database.
- Construct with `SettingsFilePath = null` when your configuration lives in code, so nothing reads a stray
  `sb.json` from the working directory or writes one.
- Provide `Management.SecretEncryptionKey` from your own secret store if credential tokens must stay revealable
  across restarts; never use the all-zero demo key from the sample settings files.
- Assign every callback, and register every decision handler, WebSocket interceptor, and TCP session handler key
  your configuration names, before `StartAsync`. Treat a `HookHandlerNotRegistered` warning at start, from
  `ApplyConfigurationAsync`, or from `POST /config/validate` as a defect: such an endpoint answers 503 (or closes TCP
  connections at accept) until the key is registered.
- Keep hooks fast and bounded. Each has a timeout (`HookTimeoutMs`, `Hooks.DecisionTimeoutMs`), and a hook that
  fails closes the request or connection; a completion callback that blocks fills its queue and summaries are
  dropped.
- Switchboard never logs hook `State`, request or response bodies, or identities from a hook; keep your own hook
  code to the same rule.
- Turn `Logging.ConsoleLogging` off if your process owns standard output. Library code writes nothing to standard
  output itself; with console logging off, nothing at all reaches it.
- Decide what request history may keep. `RequestHistory` captures headers and, when enabled, bodies; header values
  pass through the secret redactor, bodies do not.

## Configuration in code

A host that owns its configuration usually has no use for a database server, or even a database file. Set the
SQLite filename to `:memory:` and the daemon keeps everything in memory:

```csharp
settings.Database.Type = DatabaseTypeEnum.Sqlite;
settings.Database.Filename = DatabaseSettings.InMemoryFilename;   // ":memory:"
```

A connection string with `Data Source=:memory:` works the same way. Each daemon gets a private database of its own
(named `sb-` and a GUID), opened at construction and held open until `Dispose`, so two daemons in one process
never see each other's rows, and nothing survives the daemon. That covers more than origins and endpoints: users,
credentials, request and TCP session history, and analytics all live there too. The daemon logs the choice when it
starts. With the management API on it logs a warning instead, because changes made through the API look saved and
are gone at the next start.

All of it takes memory. Request history with bodies grows with traffic until retention trims it, so a host that
does not read history should turn it off. PostgreSQL has no in-memory mode; the setting applies to
SQLite only.

### Applying a configuration

`ApplyConfigurationAsync` replaces the running configuration with one built in code:

```csharp
SwitchboardConfiguration config = new SwitchboardConfiguration
{
    Origins = new List<OriginServer> { nodeA, nodeB },
    Endpoints = new List<ApiEndpoint> { api },
    TcpEndpoints = new List<TcpEndpoint>(),
    BlockedHeaders = new List<string> { "x-internal-token" }
};

List<ConfigurationIssue> warnings = await daemon.ApplyConfigurationAsync(config, token);
```

The types are the ones `SwitchboardSettings` uses, so code that builds settings today builds a configuration the
same way (`SwitchboardConfiguration.FromSettings` copies the four lists from a settings object). Everything an
endpoint carries is applied, including its `Hooks` policy (decision handler, body limits, WebSocket interceptor),
and so is a TCP endpoint's `Handler`. The configuration
is always the whole set. An apply does not merge: every origin, endpoint, TCP endpoint, and blocked header that is
not in it is removed, including ones created earlier through the management API.

Validation comes first, with the checks behind `POST /config/validate` (`OriginNotFound`, `NoRoutes`,
`InvalidRoutePattern`, `InvalidEndpointPolicy`, `InvalidOriginPolicy`, the TCP endpoint and listener codes, and the
rest) plus three that the API reports one resource at a time: `IdentifierRequired`, `DuplicateIdentifier`, and
`InvalidRewritePattern`. Any error throws `SwitchboardConfigurationException` before a single row is written; its
`Issues` list every problem with its code, message, and the endpoint, origin, or listener involved. Warnings (such
as `DuplicateOriginAddress`, or `HookHandlerNotRegistered` for a hook key the current `Callbacks` cannot resolve)
do not stop the apply. They are logged and returned, and match what `POST /config/validate` reports for the same
configuration. Assign callbacks before applying so the hook check sees them.

When the configuration is valid, the database rows are replaced in one transaction and the running configuration
follows in the same step, under the lock the background reload also takes, so a reload a moment later never
brings back something the apply removed. Applied resources count as the host's own,
exactly like resources from a settings file: the management API and the dashboard list them with `Source`
`SettingsFile` and refuse to change or delete them (`409`), and drain and undrain still work on them.

An origin whose identifier was already running keeps its runtime object. Its health, ejection state, drain, DNS
instances, and the requests in flight on it carry over, and its new settings (a different `MaxParallelRequests`,
say) apply to that same object. A drain survives the apply as well. A new origin starts unhealthy and takes traffic
after its first passing health check, as it would at startup. To move traffic onto a
new origin with no gap, apply it first, wait until `daemon.Origins.List()` shows it healthy, then apply again with
the endpoints pointing at it.

`ApplyConfigurationAsync` works before `StartAsync`, which is the natural place for a host to load its
configuration; health checks begin once the daemon starts. `ReloadConfigurationAsync` reads the stored
configuration at once instead of at the next poll, for a host that changed rows some other way. Both are thread
safe and run one at a time.

### History and analytics switched off

With `RequestHistory`, `TcpSessionHistory`, `ManagementHistory`, and `Analytics` all disabled, the daemon writes no
history or analytics rows and runs none of their background loops: no history writers or retention cleanup, no
analytics flush, janitor, or gauge sampling, and no storage measurement. A host that turns one of them on later
through `PUT /settings` gets its loops started then. A kind that was off at startup also gets no retention
cleanup until it is switched on, so rows an earlier run left behind stay until then.

An in-memory daemon with `SettingsFilePath = null`, no log file (`Logging.LogFilename` empty), and these four off
writes nothing to disk at all.

## Origins and drain

A host that turns the management API off still needs what it offered for origins, usually to restart a backend
without failing requests. `daemon.Origins` provides it in process:

| Member | What it does |
|---|---|
| `List()` | Every running origin with its health snapshot and its drain snapshot (in-flight requests, open TCP connections, idle), DNS instances included |
| `GetDrainStatusAsync(id)` | The body of `GET /origins/{id}/drain`; null when there is no such origin |
| `DrainAsync(id)` / `UndrainAsync(id)` | The same as `POST /origins/{id}/drain` and `/undrain`; `KeyNotFoundException` when there is no such origin |
| `WaitForIdleAsync(id, token)` | Returns once nothing is in flight on the origin; polls every `IdlePollIntervalMs` (default 100, 10 to 10000) |

An `id` is whatever the API accepts: the origin's GUID, its identifier, or the identifier of an instance expanded
from DNS (`origin@address`). The management API's drain routes call these same methods, so the two never disagree.
A drain made in process is stored in the database exactly like one made through the API, so every Switchboard
instance on that database applies it on its next reload. An instance expanded from DNS is never stored, and its
drain holds only on the daemon that made it.

A rolling restart of one node looks like this:

```csharp
await daemon.Origins.DrainAsync("node-a", token);

using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    limit.CancelAfter(TimeSpan.FromMinutes(2));
    await daemon.Origins.WaitForIdleAsync("node-a", limit.Token);   // OperationCanceledException on timeout
}

await RestartNodeAsync("node-a");
await daemon.Origins.UndrainAsync("node-a", token);
```

`WaitForIdleAsync` does not drain anything by itself. Call `DrainAsync` first, or new requests keep the origin
busy for as long as traffic lasts. It counts what this daemon has in flight, so with several Switchboard
instances in front of the node, wait on each. Undraining a node that has not passed a health check since its
restart is safe: an unhealthy origin gets no traffic, drained or not, and it rejoins once its checks pass.

## Callbacks

All members of `SwitchboardCallbacks` are optional. With none assigned, Switchboard behaves exactly like the
standalone server.

| Member | Type | Default | Purpose |
|---|---|---|---|
| `AuthenticateAndAuthorize` | `Func<HttpContextBase, Task<AuthContext>>` | `null` | The legacy authentication callback, for routes in an endpoint's `Authenticated` group. Unchanged |
| `DecideRequest` | `Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>` | `null` | The [decision hook](#the-decision-hook) (v7.1.0) |
| `DecideUnmatchedRequests` | bool | `false` | Also hand requests that match no endpoint to `DecideRequest` |
| `LegacyDenialStatus` | `LegacyDenialStatusEnum` | `AlwaysUnauthorized` | How a denial from `AuthenticateAndAuthorize` is answered; see [below](#telling-401-from-403-in-the-legacy-callback) |
| `TransformResponse` | `Func<GatewayResponseContext, CancellationToken, Task>` | `null` | The [response transform](#response-transforms) for `HeadersOnly` and `Buffered` decisions, and the head of an `EventStream` response (v7.1.0) |
| `TransformEvent` | `Func<GatewayEventStreamContext, CancellationToken, Task>` | `null` | The [event transform](#transforming-server-sent-events), once per server-sent event, for `EventStream` decisions (v7.1.0) |
| `HookTimeoutMs` | int | `5000` | Time the decision hook gets per request (an endpoint can override it), a WebSocket interceptor per message, the response transform per response, and the event transform per event, from 100 to 60,000 |
| `WebSocketInterceptors` | `IDictionary<string, IWebSocketInterceptorFactory>` | empty | [WebSocket interceptor](#websocket-interception) factories by key, for endpoints whose `Hooks.WebSocketInterceptor` names the key (v7.1.0) |
| `TcpSessionHandlers` | `IDictionary<string, ITcpSessionHandlerFactory>` | empty | [TCP session handler](#tcp-session-handlers) factories by key, for TCP endpoints whose `Handler` names the key (v7.1.0) |
| `RequestCompleted` | `Action<GatewayRequestSummary>` | `null` | Called once per HTTP request after it ended; see [Completion callbacks](#completion-callbacks) (v7.1.0) |
| `TcpSessionCompleted` | `Action<TcpSessionSummary>` | `null` | Called once per TCP connection after it closed (v7.1.0) |
| `CompletionQueueCapacity` | int | `10000` | Summaries that may wait for the two completion callbacks, from 100 to 1,000,000 |

## The decision hook

### Naming a handler

Configuration never holds code. An endpoint names a handler by key in its `Hooks` policy, and the application
registers the code:

```json
{
  "Identifier": "projects-api",
  "Hooks": { "DecisionHandler": "tenant-gate", "DecisionTimeoutMs": 1500 }
}
```

A key is 1 to 128 letters, digits, `_`, `-`, `.`, or `:`. One delegate serves every endpoint and reads the key
from `GatewayDecisionContext.HandlerKey`, so an application with several policies switches on the key. Every
`Hooks` field, including the ones later items use, is listed in [POLICIES.md, Hooks](POLICIES.md#hooks).

Endpoints without a `DecisionHandler` never call the hook and cost nothing extra per request.

### Where it runs

| Step | Runs before the hook | Runs after the hook |
|---|---|---|
| Endpoint match, IP filter, maintenance, HTTP/1.0 block | Yes | |
| Authentication (built-in API key and JWT, then `AuthenticateAndAuthorize`), `Authenticated` routes only | Yes | |
| Rate limit, body size, request decompression, affinity cookie | | Yes |
| WebSocket upgrade, response cache, origin selection, retries | | Yes |
| URL rewrite (`RewriteUrls`), request header rules | | Yes, and the decision's rewrites apply after them |

The full order is in [POLICIES.md, Request evaluation order](POLICIES.md#request-evaluation-order). A request
that authentication denies never reaches the hook. A CORS preflight that Switchboard answers itself never reaches
it either.

### What the hook sees

`GatewayDecisionContext` is a plain object, safe to keep after the call and serializable to JSON.

| Property | Meaning |
|---|---|
| `RequestId` | Switchboard's request ID, also sent as `x-sb-request-id` |
| `TraceId` | W3C trace ID, or null when tracing is off |
| `ListenerId` | ID of the HTTP listener that received the request |
| `EndpointId`, `HandlerKey` | The matched endpoint and its handler key; null for an [unmatched request](#requests-that-match-no-endpoint) |
| `RouteParameters` | Route parameter values, such as `id` for `/users/{id}` |
| `Method`, `Path`, `QueryString`, `Query` | The request as received, before any rewrite; `QueryString` has no leading `?` |
| `Headers` | The request headers. A copy: changing it changes nothing. It holds credentials, so never log it |
| `ClientIp`, `PeerIp`, `PeerTrusted` | The client address resolved through trusted proxies, the connecting peer, and whether that peer is trusted |
| `Scheme`, `Host`, `HttpVersion` | Client-facing scheme and host, and the client's HTTP version |
| `ContentLength` | Declared body length, or -1 |
| `IsWebSocketUpgrade`, `IsGrpc` | Request kind |
| `BodyState`, `Body` | `None`, `Buffered`, `Streamed`, or `TooLarge`; `Body` holds the bytes only when `Buffered`. See [Request bodies](#request-bodies) |
| `LegacyAuth` | The allowed authentication result on `Authenticated` routes, otherwise null |

The cancellation token is the request's, linked to the timeout. Pass it to any I/O the hook does.

### What the hook returns

A `GatewayDecision` is either `Respond` or `Continue`.

`GatewayDecision.Respond(status, contentType, body, headers)` answers the request without contacting an origin.
The status can be anything from 200 to 599, so a hook can serve a whole route itself as well as refuse one.
Switchboard still adds `x-sb-request-id`, CORS headers, the endpoint's response header rules, and compression.
Response header names in `headers` must be valid and cannot be `Content-Type` (use the `contentType` argument),
framing headers, or hop-by-hop headers. The answer is recorded in request history and in analytics with
response source `Hook`. For a WebSocket upgrade request, `Respond` refuses the upgrade.

`GatewayDecision.Continue()` lets the request go on. It can also carry the following:

| Member | Effect |
|---|---|
| `RewritePath` | Path sent to the origin, applied after `RewriteUrls` and on every retry. Absolute, without `?`, `#`, control characters, or `.` and `..` segments (checked after decoding) |
| `RewriteQuery` | Query sent to the origin, with or without a leading `?`; an empty string removes it. A stripped API key query parameter stays stripped |
| `ReplaceBody(body, contentType)` | A new request body for the origin, sent on every attempt with its own `Content-Length`. Only a `Buffered` body can be replaced; see [Request bodies](#request-bodies) |
| `SetHeaders`, `RemoveHeaders` (`SetHeader`, `RemoveHeader`) | Request headers for the origin. Removes run first, then sets, after the endpoint's request header rules. `Host` and the framing and hop-by-hop headers cannot be set; a header on the blocked headers list is never sent |
| `Identity`, `Claims` | Replace the authenticated identity for `AuthIdentity` rate limits, sticky affinity, pinning, the `{identity}` template variable, and the auth context header. Up to 1,024 characters. The request counts as authenticated in history |
| `State` | Any object. Never serialized or logged; later hooks for the same request receive it |
| `ResponseMode`, `ResponseBufferLimitBytes`, `OnUnbufferableResponse` | Ask for a [response transform](#response-transforms) of this request's origin response |

Both kinds can carry the following:

- `HistoryTags` (`AddHistoryTag`): up to 8 pairs stored with the request's history record. Keys are 1 to 32
  letters, digits, `_`, `.`, or `-`; values are at most 128 characters. They are searchable with
  `GET /history?tags=tenant:acme` ([REST_API.md](REST_API.md#list-request-history)) and in the dashboard.
- `CaptureBodies = false`, which keeps this request's bodies out of history even when the endpoint captures
  them. Use it for requests that carry personal data.

### Request bodies

Bodies stream past the hook unless the endpoint asks for them. JSON-RPC calls, GraphQL operations, and batch
commands are small, and their body decides what the request does; uploads are not small. So an endpoint opts in
with a byte limit, and can name the routes it applies to:

```json
"Hooks": {
  "DecisionHandler": "rpc-gate",
  "DecisionBodyLimitBytes": 65536,
  "DecisionBodyRoutes": { "POST": [ "/rpc", "/v1/{tenant}/batch" ] }
}
```

`DecisionBodyLimitBytes` goes up to 16 MiB. `DecisionBodyRoutes` uses the endpoint route syntax; leave it empty
to cover every route. The hook then sees one of these:

| `BodyState` | Meaning |
|---|---|
| `None` | No body |
| `Buffered` | The body is in `Body`. Its `Content-Length` was within the limit and within `MaxRequestBodySize` |
| `TooLarge` | The body is over the limit, or over `MaxRequestBodySize`. Nothing more was read; the request streams on, or gets `413` when over `MaxRequestBodySize` |
| `Streamed` | No limit set, a route outside `DecisionBodyRoutes`, a chunked upload, or gRPC (never buffered). Nothing was read |

The hook decides what a `TooLarge` or `Streamed` body means: `Continue()` streams it as usual, and
`Respond(413, ...)` refuses it. Switchboard never reads such a body before the hook returns, so a 1 GiB upload on
an endpoint with a 64 KiB limit streams exactly as it would without a hook.

Things to know about a `Buffered` body:

- The body is read before the hook's timeout starts, so a slow client does not use up the hook's time.
- HTTP/2 and HTTP/3 bodies up to 1 MiB are already in memory when routing starts and are handed over without a
  second read.
- With the endpoint's `Compression.DecompressRequests` and a `Content-Encoding` Switchboard decodes, `Body` holds
  the decoded bytes. Without it, `Body` holds the bytes as sent, and `Headers` shows the `Content-Encoding`.
- `Body` shares memory with what is sent to the origin. Read it; do not change it. Use `ReplaceBody` instead.
- A replaced body goes to the origin with a new `Content-Length`, on every retry. A decoded body's replacement is
  sent without the client's `Content-Encoding`. When the body was not decoded the client's `Content-Encoding` is
  kept, so remove it with `RemoveHeader("Content-Encoding")` when the replacement is plain bytes.
- `ReplaceBody` on any other `BodyState` fails the request with `500`.
- A buffered request is retried under the endpoint's retry rules, even a body over 1 MiB, which would otherwise
  stream and never be retried.
- History records the body as received, not the replacement, when the endpoint captures request bodies, and
  `CaptureBodies = false` keeps it out. `Body` is never logged.

A hook that maps a tenant's names in a JSON-RPC call:

```csharp
sb.Callbacks.DecideRequest = (GatewayDecisionContext ctx, CancellationToken token) =>
{
    if (ctx.BodyState == GatewayBodyStateEnum.TooLarge)
        return Task.FromResult(GatewayDecision.Respond(413, "application/json", "{\"error\":\"request too large\"}"));
    if (ctx.BodyState != GatewayBodyStateEnum.Buffered)
        return Task.FromResult(GatewayDecision.Continue());

    JsonNode? call = JsonNode.Parse(ctx.Body.Span);
    string? project = call?["params"]?["project"]?.GetValue<string>();
    if (project == "images") call!["params"]!["project"] = "p-0abc123def456";
    return Task.FromResult(GatewayDecision.Continue().ReplaceBody(Encoding.UTF8.GetBytes(call!.ToJsonString()), "application/json"));
};
```

### Failures

The hook fails closed, so a broken hook never lets a request through.

| What happened | Response | `switchboard_hook_errors_total` reason |
|---|---|---|
| The hook threw | `500` `InternalError` | `exception` |
| The hook returned null, or a decision that failed validation | `500` `InternalError` | `invalid_decision` |
| The hook ran past its timeout | `504` `GatewayTimeout` | `timeout` |
| The endpoint names a handler and `DecideRequest` is unassigned | `503` `ServiceUnavailable` | `not_registered` |
| The client went away while the hook ran | none reaches the client | `cancelled` |

The error bodies use the gateway's error templates. The log line names the request ID and endpoint, plus the
exception type or the names of the decision members that failed validation. It never includes headers, the
body, the state, the values in the decision, or the exception message, which could hold any of them.

A standalone server that loads a configuration written for an embedded one has no hooks, so every endpoint with a
`DecisionHandler` answers 503. Switchboard logs a `HookHandlerNotRegistered` warning for each such endpoint when
it starts and whenever `Callbacks` is assigned after that (see [Assigning callbacks](#assigning-callbacks)),
`POST /config/validate` and `ApplyConfigurationAsync` return the same warning, and the dashboard overview shows it.

### Requests that match no endpoint

With `DecideUnmatchedRequests = true`, a request that matches no endpoint goes to `DecideRequest` with
`EndpointId` and `HandlerKey` null. `Respond` answers it, which lets the application serve paths it owns.
`Continue()` falls through to the usual 400 (or the 404 that points at the management port). Rewrites,
identity, and headers on that `Continue` are ignored, since there is no origin to send them to.

### Telling 401 from 403 in the legacy callback

`AuthenticateAndAuthorize` returns both an authentication and an authorization result, and by default any failure
is answered 401. With `LegacyDenialStatus = LegacyDenialStatusEnum.DistinguishForbidden`, a result whose
authentication succeeded and whose authorization was denied is answered 403 `Forbidden`. Every other failure
stays 401.

### Observing the hook

| Signal | Detail |
|---|---|
| `switchboard_hook_invocations_total{hook,outcome}` | Outcomes `continue`, `respond`, `error`, `timeout`, `not_registered` |
| `switchboard_hook_duration_seconds{hook}` | Time in the hook |
| `switchboard_hook_errors_total{hook,reason}` | Reasons as in [Failures](#failures) |
| Span `hook decision` | Child of the request span, status Ok or Error |
| Analytics source `Hook` | Requests the hook answered |
| `switchboard_gateway_rejections_total{policy="hook_respond"}` | `Respond` answers with a status of 400 or more; a 2xx or 3xx answer is a completed request, not a rejection |
| History tags | Whatever the hook chose to record |

The three metrics are shared by every hook: TCP session handlers count on them with `hook="tcp_session"` (see
[What still applies](#what-still-applies)) and WebSocket interceptors with `hook="websocket"` (see
[Observing interception](#observing-interception)). Labels never carry the endpoint, identity, tenant, or handler
key. The "33 Policies and security" Grafana dashboard has a row for the hook.

### Several instances

Hooks are code, so each process registers its own. Instances that share one database share endpoints and their
handler keys, and every instance must register every key, or the one missing a key answers 503 for that
endpoint. [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#what-stays-per-instance) lists the hook registry with the
other per-instance state.

### Example

A multi-tenant API puts its tenants behind one endpoint. Suspended tenants get a 403 with a JSON body, the
shared `/v1.0/projects/images` route is rewritten to the tenant's own project, and the tenant becomes the
identity for rate limits and is recorded as a history tag.

```csharp
sb.Callbacks.HookTimeoutMs = 2000;
sb.Callbacks.DecideRequest = async (GatewayDecisionContext ctx, CancellationToken token) =>
{
    if (ctx.HandlerKey != "tenant-gate") return GatewayDecision.Continue();

    string? apiKey = ctx.Headers.Get("x-api-key");
    Tenant? tenant = await tenants.FindByKeyAsync(apiKey, token).ConfigureAwait(false);

    if (tenant == null || tenant.Suspended)
    {
        return GatewayDecision.Respond(403, "application/json", "{\"error\":\"tenant not allowed\"}");
    }

    GatewayDecision decision = GatewayDecision.Continue();
    if (ctx.Path == "/v1.0/projects/images")
    {
        decision.RewritePath = "/v1.0/projects/" + tenant.ProjectId;
    }

    decision.Identity = tenant.Id;
    decision.RemoveHeader("x-api-key");
    decision.SetHeader("x-tenant-id", tenant.Id);
    decision.AddHistoryTag("tenant", tenant.Id);
    return decision;
};
```

The origin sees `GET /v1.0/projects/p-0abc123def456` with `x-tenant-id` and without `x-api-key`. A suspended
tenant gets the 403 and nothing reaches the origin.

## Response transforms

A decision can ask to see the origin's response on its way back to the client, and change it. A multi-tenant
facade uses this to rename internal identifiers in JSON and XML bodies, rewrite `Location` headers, and rename
values in a stream of server-sent events, so clients never see the names the origin uses.

### Asking for a transform

The decision hook chooses per request, on a `Continue` decision:

| Member | Default | Meaning |
|---|---|---|
| `ResponseMode` | `None` | `None` runs no transform. `HeadersOnly`, `Buffered`, and `EventStream` are described below |
| `ResponseBufferLimitBytes` | 1 MiB | Largest body (`Buffered`) or single event (`EventStream`) held in memory, from 1 KiB to 64 MiB; clamped |
| `OnUnbufferableResponse` | `PassThrough` | What happens to a response `Buffered` cannot hold: `PassThrough` relays it untouched with `HeadersOnly` semantics; `Fail502` answers `502` `BadGateway` |

The matching delegate must be assigned: `TransformResponse` for `HeadersOnly` and `Buffered`, `TransformEvent` for
`EventStream`. A decision that asks for a transform whose delegate is null is invalid and is answered `500`
before the origin is contacted. `State` from the decision reaches every transform of the request.

A request that asks for any transform bypasses the response cache: it is not answered from the cache and its
response is not stored (`X-Cache: BYPASS`), so a response transformed for one client is never served to another.

### Transforming a response

`TransformResponse` receives a `GatewayResponseContext`:

| Member | Meaning |
|---|---|
| `RequestId`, `TraceId`, `ListenerId`, `EndpointId`, `HandlerKey`, `OriginId`, `Method`, `Path` | The request, the endpoint, and the origin that answered |
| `State` | The decision's `State`. Never serialized or logged |
| `RequestedMode`, `Mode` | What the decision asked for, and what the transform got: `HeadersOnly` or `Buffered` |
| `OriginStatusCode`, `OriginContentLength` | The origin's status and declared length, for reference |
| `StatusCode` | Status sent to the client. Only `Buffered` may change it (200 to 599) |
| `ContentType` | `Content-Type` sent to the client |
| `Headers` | The origin's response headers, hop-by-hop headers already removed. Change them in place |
| `Body`, `GetBodyText()`, `ReplaceBody(body, contentType)`, `ReplaceBodyText(text, contentType)` | The body, in `Buffered` mode only; `null` in `HeadersOnly` |

The transform changes the context and returns. In detail:

- `HeadersOnly` changes headers only. The body streams as it would without a transform. Changing `StatusCode`
  or `Body` in this mode is invalid.
- `Buffered` applies to a response with a `Content-Length` up to `ResponseBufferLimitBytes`, which is read into
  memory first (above 1 MiB too, up to the limit). `Content-Length` is computed from the body the transform
  leaves, so a longer or shorter body needs no header changes. The origin is sent `Accept-Encoding: identity`; if
  it compresses anyway with gzip, deflate, or br, the body is decoded before the transform and its
  `Content-Encoding` removed. A response without a length, over the limit, or in another encoding follows
  `OnUnbufferableResponse`, and under `PassThrough` the transform still runs, with `Mode` `HeadersOnly`.
- A response without a body (`HEAD`, `204`, `304`) is `HeadersOnly` whatever the decision asked for.
- `Headers` cannot be left holding `Content-Length`, `Transfer-Encoding`, `Connection` or another hop-by-hop
  header, or `Content-Type` (use `ContentType`), and values cannot contain CR, LF, or NUL. A response that fails
  these checks is answered `500`.
- When the body changes, an origin `ETag`, `Content-MD5`, or `Digest` no longer matches it. Remove or replace
  them in the transform.

### Transforming server-sent events

With `ResponseMode = EventStream` and a `text/event-stream` response, `TransformEvent` is called once per
complete event, in order, while the stream is relayed. Events are parsed across reads, so an event split over
any number of network reads arrives whole, and CR LF, LF, and CR line endings are all recognized.
`TransformResponse`, if assigned, first sees the head of the response as in `HeadersOnly`. A response that is not
an event stream gets `HeadersOnly` semantics.

`GatewayEventStreamContext` carries the request members above, `State`, a `Sequence` number from 0, and `Event`,
a `GatewayServerSentEvent`:

| Member | Meaning |
|---|---|
| `Fields` | Every line of the event in order, as `GatewayServerSentEventField` (`Name`, `Value`, `IsComment`) |
| `Data` | The `data` lines joined with `\n`. Setting it replaces them, one line per line of the value; `null` removes them |
| `EventType`, `Id`, `Retry` | The `event`, `id`, and `retry` lines; setting `null` removes them |
| `Comments`, `AddComment(text)` | Comment lines (`: text`) |
| `LineEnding` | The event's line ending, used for lines the transform changes or adds |
| `GatewayServerSentEvent.Create(data, eventType, id)` | A new event, for a transform that builds its own |

`context.Drop()` removes the event from the stream; `Forward()` undoes it. An event the transform leaves
unchanged is sent byte for byte. In a changed event, unchanged lines keep their bytes and changed lines are
written as `name: value`. Blank lines between events and a leading byte order mark pass through untouched. An
unfinished event at the end of the stream is dropped, as a browser would drop it. An event larger than
`ResponseBufferLimitBytes` fails the stream. The origin is asked for `Accept-Encoding: identity`; a compressed
stream cannot be parsed and follows `OnUnbufferableResponse`. Field names cannot contain `:` or line breaks and
values cannot contain line breaks; an invalid event fails the stream.

### What is never transformed

- A response that is retried. A response deferred for a [retry](POLICIES.md#retrypolicy) is discarded; the
  transform runs once, on the response that is sent, and `OriginId` names the origin that sent it.
- gRPC calls, which ignore `ResponseMode`, and WebSocket upgrades.
- `Respond` answers, cache hits, and responses Switchboard generates itself (errors, rejections).
- Background stale-while-revalidate refreshes, which store an origin response in the cache; the request that
  asks for a transform bypasses the cache anyway.

### Order of operations

1. The origin's final response arrives; retries and stale-if-error are settled.
2. Hop-by-hop headers are removed and learned affinity reads `Affinity.LearnFromResponseHeader` from the origin's
   headers, so a transform can hide that header from the client.
3. The transform runs.
4. Switchboard adds `x-sb-origin-id`, `x-sb-request-id`, CORS, `RateLimit-*`, and the affinity `Set-Cookie`, then
   applies the endpoint's response header rules. A transform cannot remove these.
5. Compression applies to the transformed body, when the client accepts it.
6. Request history records the response as sent. Cache invalidation after an unsafe method uses the origin's
   status.

### Transform failures

Transforms fail closed, so a broken transform never sends the origin's untransformed response.

| What happened | Response | `switchboard_hook_errors_total` reason |
|---|---|---|
| A transform threw, before any byte was sent | `500` `InternalError` | `exception` |
| The response or event failed validation, before any byte was sent | `500` `InternalError` | `invalid_response` |
| A transform ran past `HookTimeoutMs`, before any byte was sent | `504` `GatewayTimeout` | `timeout` |
| An event was over `ResponseBufferLimitBytes`, before any byte was sent | `502` `BadGateway` | `event_too_large` |
| Any of these after an event stream started | The client connection is closed | as above |
| The client went away | none reaches the client | `cancelled` |
| `Fail502` and a response that cannot be buffered | `502` `BadGateway` | none; outcome `unbufferable` |

A stream closed early ends without the final chunk, so the client sees an error, never a clean end. The log line
names the request ID and the exception type, never the body, headers, event, or state. The origin is not
counted as failed for passive health checks; it answered. An answer sent before any byte counts in
`switchboard_gateway_rejections_total` with policy `hook_error` (500), `hook_timeout` (504), or
`response_unbufferable` (502, for `Fail502` and an event over the limit), and analytics records it as
Switchboard's own answer: response source `Timeout` for a timeout and `NoOrigin` for the others, as for the
other gateway errors. A stream closed after it started is recorded with the origin's status and an error message
in request history. Closing an event stream that has started is supported on HTTP/1.1; over HTTP/2 and HTTP/3 the
stream ends at the last complete event.

### Observing transforms

| Signal | Detail |
|---|---|
| `switchboard_hook_invocations_total{hook,outcome}` | Hooks `response` and `event`. Outcomes `transformed` (response), `forwarded` and `dropped` (event), `unbufferable`, `error`, `timeout` |
| `switchboard_hook_duration_seconds{hook}` | Time in each transform call |
| `switchboard_hook_errors_total{hook,reason}` | Reasons as in [Transform failures](#transform-failures) |
| Spans `hook response`, `hook event` | Children of the request span, status Ok or Error |

The "12 HTTP gateway" Grafana dashboard has a "Response transforms" row with these counts and errors. Labels
never carry the endpoint, identity, tenant, or handler key.

### Transform example

The facade from the [decision hook example](#example) renames the tenant's project back to the public name in
JSON lists, XML documents, `Location` headers, and events.

```csharp
sb.Callbacks.DecideRequest = async (GatewayDecisionContext ctx, CancellationToken token) =>
{
    Tenant? tenant = await tenants.FindByKeyAsync(ctx.Headers.Get("x-api-key"), token).ConfigureAwait(false);
    if (tenant == null) return GatewayDecision.Respond(403, "application/json", "{\"error\":\"tenant not allowed\"}");

    GatewayDecision decision = GatewayDecision.Continue();
    decision.RewritePath = ctx.Path.Replace("/projects/images", "/projects/" + tenant.ProjectId);
    decision.State = tenant;
    decision.ResponseMode = ctx.Path.EndsWith("/events")
        ? GatewayResponseModeEnum.EventStream
        : GatewayResponseModeEnum.Buffered;
    return decision;
};

sb.Callbacks.TransformResponse = (GatewayResponseContext ctx, CancellationToken token) =>
{
    Tenant tenant = (Tenant)ctx.State!;
    string? location = ctx.Headers.Get("Location");
    if (location != null) ctx.Headers.Set("Location", location.Replace(tenant.ProjectId, "images"));

    if (ctx.Mode == GatewayResponseModeEnum.Buffered)
    {
        string? text = ctx.GetBodyText();
        if (text != null) ctx.ReplaceBodyText(text.Replace(tenant.ProjectId, "images"));
        ctx.Headers.Remove("ETag");
    }
    return Task.CompletedTask;
};

sb.Callbacks.TransformEvent = (GatewayEventStreamContext ctx, CancellationToken token) =>
{
    Tenant tenant = (Tenant)ctx.State!;
    if (ctx.Event.Data != null) ctx.Event.Data = ctx.Event.Data.Replace(tenant.ProjectId, "images");
    return Task.CompletedTask;
};
```

## TCP session handlers

By default a TCP endpoint relays bytes: Switchboard picks an origin when a client connects and copies bytes both
ways until one side closes. A TCP session handler (v7.1.0) takes over each connection of a TCP endpoint instead.
It reads and writes the client itself, decides when to open origin connections and how many, can reconnect when
an origin goes away, and can hand the rest of the session to the relay. Typical uses: answer a protocol's login
(a Redis `AUTH`, a password line) at the gateway and use the gateway's own credentials toward the origin, or keep a
long-lived subscription alive across an origin failure.

### Wiring

1. Implement `ITcpSessionHandlerFactory` and `ITcpSessionHandler` (namespace `Switchboard.Core.Tcp`).
2. Register the factory under a key in `SwitchboardCallbacks.TcpSessionHandlers`.
3. Set the TCP endpoint's `Handler` to that key (in `sb.json`, `PUT /tcp-endpoints/{id}`, or code).

```csharp
using (SwitchboardDaemon sb = new SwitchboardDaemon(settings))
{
    sb.Callbacks.TcpSessionHandlers["resp-auth"] = new RespAuthFactory(password);
    // ... run until shutdown
}
```

```json
"TcpEndpoints": [
  { "Identifier": "resp", "Listener": "resp", "OriginServers": [ "redis-1", "redis-2" ], "Handler": "resp-auth" }
]
```

- **Keys** are case-sensitive, up to 64 characters, with no white space (`TcpEndpointHandlerInvalid` otherwise).
  `Handler` null (the default) keeps the plain relay.
- **Registration** may happen at any time: `TcpSessionHandlers` is a thread-safe dictionary, read when each
  connection is accepted. Adding, replacing, or removing a factory, or assigning a new `SwitchboardDaemon.Callbacks`,
  applies to the next connection. Sessions already running keep their handler.
- **Fail closed**: when an endpoint's key has no registered factory, each connection is reset at accept and
  recorded with the close reason `HandlerError` (connections outcome `handler_not_registered`). The first such
  connection logs a warning naming the endpoint and key. The start step (and an assignment of `Callbacks` after it)
  logs `HookHandlerNotRegistered` for the endpoint, and `POST /config/validate` and `ApplyConfigurationAsync` report
  it (field `Handler`, hook `TcpSession`). A factory that throws or returns null, and a handler that throws, also reset the
  client with `HandlerError`.
- The dashboard shows the key read-only on the TCP endpoint form, with the hint "Set by the embedding application".

### The factory and the handler

```csharp
public interface ITcpSessionHandlerFactory
{
    ITcpSessionHandler Create(TcpSessionContext context);
}

public interface ITcpSessionHandler
{
    Task RunAsync(TcpSessionContext context, CancellationToken token);
}
```

`Create` is called once per accepted connection, possibly from many threads at once, after the inbound PROXY
header (when the listener accepts one), the endpoint's IP filter, and the listener's connection limit. The session
lasts as long as `RunAsync`. A handler that also implements `IAsyncDisposable` or `IDisposable` is disposed after
`RunAsync` ends.

`token` is cancelled when the proxy closes the connection: the endpoint's `IdleTimeoutMs` (no byte in either
direction on the client or any origin stream) or `MaxConnectionLifetimeMs`, a drain deadline, or shutdown. Return
promptly when it is cancelled. A handler still running one second later has its sockets reset so its reads and
writes fail, and after five more seconds the session is recorded without waiting for it.

### TcpSessionContext

| Member | Description |
|---|---|
| `ConnectionId` | The connection's GUID, the `ConnectionGUID` of its TCP session record |
| `ListenerId`, `EndpointId`, `HandlerKey` | The TCP listener, the TCP endpoint, and the key the factory is registered under |
| `ClientStream` | The client connection. Bytes a `V2Optional` listener read while looking for a PROXY header come first. Reads and writes are counted as the session's bytes from and to the client |
| `ClientEndPoint` | The client: the address in the load balancer's PROXY header when one was read, else the socket peer |
| `PeerEndPoint` | The socket peer (the load balancer when a PROXY header was read) |
| `LocalEndPoint` | The address the client connected to (the header's destination when one was read) |
| `ProxyProtocolReceived` | True when the listener read a PROXY v2 header from a trusted peer |
| `Sni` | The TLS server name of the client's ClientHello, when `Listeners.Tcp[].CaptureSni` is on and the handler has read it |
| `DrainToken` | Cancelled when a drain of the endpoint, an origin of this session, or the listener starts, before the connection is closed |
| `DrainDeadlineUtc` | When a started drain will close the connection; null otherwise |
| `ConnectAttempts` | Origins dialed so far, failover included |
| `State` | Free for the handler (for example the authenticated user). Switchboard never reads, logs, or stores it |
| `DialOriginAsync(token)` | Open a connection to an origin of the endpoint (below) |

### Dialing origins

`DialOriginAsync` picks an origin the way the relay does: the endpoint's `LoadBalancing`, skipping unhealthy,
ejected, draining, and full (`MaxParallelRequests`) origins, `ConnectTimeoutMs` per origin with failover to the
next, and passive ejection on failures. When the endpoint's `ProxyProtocol` is `V2`, the PROXY header (with the
client from `ClientEndPoint`) is sent before the connection is returned. It may be called as many times as the
handler needs, for example to reconnect after an origin stops.

It returns a `TcpOriginConnection`: `Stream`, `OriginId`, `OriginEndPoint`, and `IsClosed`. Dispose it to close the
origin connection and give back the origin's connection slot; connections still open when the session ends are
closed for the handler. When no origin can be reached it throws `TcpOriginDialException`, whose `Reason` is the
close reason (`ConnectRefused`, `ConnectTimeout`, `DnsError`, or `NoHealthyOrigin`). A handler that lets it escape
ends the session with that reason. After the session ends, `DialOriginAsync` throws `ObjectDisposedException`.

### Relaying with TcpRelay.PumpAsync

```csharp
public static Task<TcpCloseReasonEnum> PumpAsync(Stream client, Stream origin, CancellationToken token = default);
```

Copies both directions until both have ended, with the same code the plain relay uses: when one side finishes
sending (FIN), the other side's sending is shut down and the opposite direction continues; a reset or error on
either side aborts both. It returns `ClientFin` or `OriginFin` (the side that finished first) after a clean end,
and throws `IOException` after a reset (`OperationCanceledException` when `token` is cancelled). It works on any
pair of streams; on `ClientStream` and a `TcpOriginConnection.Stream` the session records the relay's end as its
close reason.

### Example: a password line, then relay

```csharp
public sealed class PasswordFactory : ITcpSessionHandlerFactory
{
    public ITcpSessionHandler Create(TcpSessionContext context) => new PasswordHandler();
}

public sealed class PasswordHandler : ITcpSessionHandler
{
    public async Task RunAsync(TcpSessionContext ctx, CancellationToken token)
    {
        string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
        if (line != "PASSWORD " + Expected)
        {
            await ctx.ClientStream.WriteAsync(Encoding.ASCII.GetBytes("-ERR\n"), token).ConfigureAwait(false);
            return; // HandlerClosed; the client reads the reply, then end of stream
        }

        await ctx.ClientStream.WriteAsync(Encoding.ASCII.GetBytes("+OK\n"), token).ConfigureAwait(false);
        await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token).ConfigureAwait(false))
        {
            await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token).ConfigureAwait(false);
        }
    }
}
```

The test suite has a fuller example: `src/Test.Shared/Harness/RespAuthHandler.cs` and `RespAuthSession.cs` answer
Redis `AUTH` at the gateway, relay every other command, track `SUBSCRIBE` channels, and on an origin failure dial
the next origin and subscribe again.

### What still applies

The listener's `MaxConnections`, inbound PROXY header, and SNI capture; the endpoint's `IpFilter`, idle and
lifetime limits, and draining (the connection closes with a FIN at the drain deadline, `Drained`); TCP session
history and its sampling (`History`); and the TCP metrics. For a handler session:

- **History**: `BytesFromClient` and `BytesToClient` count what the handler read from and wrote to `ClientStream`;
  `OriginIdentifier` is the last origin dialed; `ConnectAttempts` counts every dial. The close reason is the
  relay's end when the handler finished with `PumpAsync`, `HandlerClosed` when it returned on its own (outcome
  `Clean`), `HandlerError` when it failed (`ResetOrTimeout`), `ClientRst` or `OriginRst` when a stream it used was
  reset, the dial's reason when a dial failure escaped, or the proxy's reason (`IdleTimeout`, `LifetimeExceeded`,
  `Drained`, `ShutDown`).
- **Metrics**: `switchboard_tcp_connections_total` counts the connection as `handled`.
  `switchboard_tcp_handler_sessions_total` (`outcome`: `closed`, `error`, `reset`, `no_origin`, `stopped`,
  `not_registered`) counts each session when it ends. The shared hook metrics count handler runs and failures with
  `hook="tcp_session"`: `switchboard_hook_invocations_total` (`outcome` `ok`, `error`, or `not_registered`) and
  `switchboard_hook_errors_total` (`reason` `exception` or `not_registered`). `switchboard_hook_duration_seconds`
  is not recorded for sessions; their time is on `switchboard_tcp_connection_duration_seconds`. `switchboard_tcp_bytes_total` counts the client stream's bytes (without an `origin` label,
  since a session may use several origins); dials record the connect duration, connect failures, and failovers as
  for a relayed connection; the connection duration has the close reason and the last origin.
- **Tracing**: each session has a `hook tcp_session` span (listener, endpoint, connection GUID, close reason,
  handler outcome, and last origin) under the accept span. Exceptions are logged with their type only; the client stream, `State`, and anything the handler reads
  are never logged.
- **Draining**: watch `DrainToken` to tell the client to reconnect elsewhere (for example a protocol's redirect or
  goodbye message) and return before `DrainDeadlineUtc`; a handler that returns ends with `HandlerClosed` and a
  FIN. A handler that ignores it is closed at the deadline.

## WebSocket interception

Without an interceptor, Switchboard relays a WebSocket connection as bytes after the `101`. An endpoint can
instead hand each message to the application. The application then authorizes every call on a JSON-RPC, GraphQL,
or chat socket, rewrites fields both ways, and drops events the caller may not see. Interception arrived in
v7.1.0.

### Registering an interceptor

Register an `IWebSocketInterceptorFactory` under a key in `Callbacks.WebSocketInterceptors` and name the key in
the endpoint's `Hooks` policy:

```json
"Hooks": { "WebSocketInterceptor": "rpc-gate", "WebSocketMaxMessageBytes": 262144 }
```

```csharp
sb.Callbacks.WebSocketInterceptors["rpc-gate"] = new RpcGateFactory(tenants);
```

`WebSocketInterceptors` is a concurrent dictionary with case-sensitive keys, so factories can be added and
removed while the gateway runs. Each upgrade reads the factory once.

The upgrade request runs the whole pipeline first, including the decision hook when the endpoint has one. Once
the origin has answered `101`, the factory's `Create` is called once for the connection with a
`WebSocketInterceptorContext`:

| Member | Meaning |
|---|---|
| `RequestId` | The upgrade's `x-sb-request-id`, which is also the connection ID |
| `ListenerId`, `EndpointId`, `OriginId` | Where the connection arrived, what it matched, and where it is relayed |
| `HandlerKey` | The endpoint's `WebSocketInterceptor` key, so one factory can serve several endpoints |
| `Path`, `Headers` | The upgrade request as received (a copy) |
| `SubProtocol` | The subprotocol the origin chose, or null |
| `ClientIp`, `Identity` | The resolved client address and the identity from authentication or the decision hook |
| `State` | The decision hook's `State` for the upgrade, unchanged |
| `MaxMessageBytes` | The endpoint's `WebSocketMaxMessageBytes` |
| `Connection` | An `IWebSocketConnectionHandle` for closing the connection later |

Switchboard sends the upgrade to the origin without `Sec-WebSocket-Extensions`, so `permessage-deflate` is never
negotiated and the interceptor always sees plain payloads. The subprotocol still passes through.

### Messages and verdicts

The interceptor implements two methods, one per direction:

```csharp
Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token);
Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token);
```

A `WebSocketMessage` is one complete text or binary message, with fragments reassembled. It carries
`Direction`, `MessageType`, `Payload`, and `GetText()`. The payload lives in a pooled buffer that Switchboard
reuses once the verdict is in, so copy it to keep it. Ping, pong, and close frames are answered by Switchboard and
never reach the interceptor.

| Verdict | Effect |
|---|---|
| `WebSocketVerdict.Forward()` | Send the message on unchanged |
| `WebSocketVerdict.Forward(payload, type)` or `Forward(text)` | Send this payload on instead |
| `WebSocketVerdict.Drop()` | Discard the message |
| `WebSocketVerdict.Reply(payload, type)` or `Reply(text)` | Discard the message and send this payload back to the side it came from |
| `WebSocketVerdict.Close(code, reason)` | Close both sides with this code (1000 to 1003, 1007 to 1011, or 3000 to 4999) and reason (at most 123 UTF-8 bytes) |

The factory methods check their arguments: a text payload must be valid UTF-8, and a reserved close code throws
`ArgumentOutOfRangeException`.

Messages of one direction reach the interceptor one at a time and in order, and the next one waits for the
verdict. The two directions run at the same time, so the two methods can run concurrently on one interceptor.
Each call gets `Callbacks.HookTimeoutMs` (5 seconds by default). An interceptor that implements `IDisposable` or
`IAsyncDisposable` is disposed when the connection ends.

### Closing a connection from the application

`SwitchboardDaemon.GetWebSocketConnections(endpointIdentifier)` lists the open intercepted connections of one
endpoint, oldest first, or of every endpoint when the identifier is null. Each `IWebSocketConnectionHandle` has
`ConnectionId`, `EndpointId`, `ListenerId`, `OriginId`, `Identity`, `State`, `OpenedUtc`, and `IsOpen`.
`CloseAsync(code, reason)` sends both sides a close frame and returns once the connection has ended. Use it when a
session is revoked:

```csharp
foreach (IWebSocketConnectionHandle connection in sb.GetWebSocketConnections("rpc"))
{
    if (Equals(connection.Identity, revokedUser))
        await connection.CloseAsync(4001, "session revoked");
}
```

Connections on endpoints without an interceptor are relayed as bytes and are not listed. At shutdown,
intercepted connections are closed with `1001` as soon as the listeners stop accepting, so their clients
reconnect to another instance instead of holding the drain open.

### WebSocket failures

Interception fails closed, like the decision hook.

| What happened | Result | `switchboard_hook_errors_total` reason |
|---|---|---|
| The endpoint names a key with no registered factory | The upgrade gets `503` `ServiceUnavailable`; the origin is never contacted | `not_registered` |
| The factory threw | Both sides closed with `1011` | `exception` |
| The factory returned null, or the interceptor returned a null verdict | Both sides closed with `1011` | `invalid_verdict` |
| The interceptor threw | Both sides closed with `1011` | `exception` |
| The interceptor ran past `HookTimeoutMs` | Both sides closed with `1011` | `timeout` |
| A message was larger than `WebSocketMaxMessageBytes` | Both sides closed with `1009`; the interceptor never sees it | none |

The log line names the request ID, the endpoint, and the exception type, never the message or the state. The
upgrade's request history record notes a `1011` or `1009` close in its error message. `HookHandlerNotRegistered`
covers interceptor keys too, with `hook` set to `WebSocket`.

### Observing interception

| Signal | Detail |
|---|---|
| `switchboard_ws_messages_intercepted_total{direction,verdict}` | Verdicts `forward`, `replace`, `drop`, `reply`, `close`, `error`, `too_large` |
| `switchboard_hook_invocations_total{hook="websocket"}` | One per message, by outcome |
| `switchboard_hook_duration_seconds{hook="websocket"}` | Time the interceptor takes per message |
| Span `hook websocket` | One per message, a child of the upgrade request's span |
| `switchboard_websocket_*` metrics and analytics | Intercepted connections count as WebSocket tunnels, as before |

The "13 WebSockets, SSE, and gRPC" Grafana dashboard has a row for interception.

### WebSocket example

A JSON-RPC socket shows clients the project name `images` while the origin knows the project as
`p-0abc123def456`. The decision hook resolves the tenant on the upgrade and passes it as `State`. The
interceptor refuses writes from read-only tenants and renames the project both ways.

```csharp
public sealed class RpcGateFactory : IWebSocketInterceptorFactory
{
    public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
    {
        return new RpcGate((Tenant)context.State!);
    }
}

public sealed class RpcGate : IWebSocketInterceptor
{
    private readonly Tenant _Tenant;

    public RpcGate(Tenant tenant)
    {
        _Tenant = tenant;
    }

    public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
    {
        if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Drop());

        string text = message.GetText();
        if (_Tenant.ReadOnly && text.Contains("\"method\":\"write\"", StringComparison.Ordinal))
            return Task.FromResult(WebSocketVerdict.Reply("{\"error\":\"read-only tenant\"}"));

        return Task.FromResult(WebSocketVerdict.Forward(text.Replace("\"images\"", "\"" + _Tenant.ProjectId + "\"")));
    }

    public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
    {
        if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Forward());
        string text = message.GetText();
        return Task.FromResult(WebSocketVerdict.Forward(text.Replace("\"" + _Tenant.ProjectId + "\"", "\"images\"")));
    }
}
```

The origin never sees `images`, the client never sees `p-0abc123def456`, and a read-only tenant's write gets an
error reply without reaching the origin.

## Completion callbacks

An application that keeps its own usage records, audit trail, or per-tenant request history needs to know how
each request ended, including the ones Switchboard refused before an origin saw them. `RequestCompleted` and
`TcpSessionCompleted` (v7.1.0) give it one summary per HTTP request and one per TCP connection, after the
response finished or the connection closed.

```csharp
sb.Callbacks.RequestCompleted = summary => usage.Record(summary);
sb.Callbacks.TcpSessionCompleted = session => audit.Record(session);
```

The callbacks never run on the request path. Each summary goes onto a bounded queue, and one background consumer
calls the callback, one summary at a time, in the order the requests ended. The client has its response before the
callback runs, so a slow callback backs up the queue and leaves requests alone (see
[below](#the-queue-drops-and-failures)). Leave a callback null and Switchboard builds no summary and creates no
queue, so an application that does not use them pays nothing.

The delegate is read when the request ends, so assigning a new one (or a new `Callbacks` instance) applies to
requests that end afterwards.

### Which requests get a summary

Every request that reaches the gateway's request handling on an HTTP listener gets exactly one:

- requests relayed to an origin, whatever the origin answered, including its own errors;
- requests the decision hook answered with `Respond`, and those it failed closed (500, 503, 504);
- requests a policy refused: the IP filter, maintenance, the HTTP/1.0 block, authentication, the rate limit, the
  origin capacity limit, the body size limit, a request body that cannot be decoded, a pinned origin that is
  unavailable;
- origin timeouts, origins that could not be reached, and requests whose client went away;
- requests that match no endpoint (the 400, or the 404 that names the management port);
- CORS preflights Switchboard answers itself from the CORS policy, and `OPTIONS` requests no endpoint serves
  (answered with `Allow`); proxied `OPTIONS` requests are ordinary requests;
- WebSocket upgrades, once the tunnel has closed, so the summary has the tunnel's duration and bytes.

Not summarized: Switchboard's built-in homepage and favicon when no endpoint serves `/` or `/favicon.ico`, the
health and readiness routes, the management API, and requests the web server rejects before routing (a malformed
request line, for example). A request served from the cache with stale-while-revalidate gets its summary after the
background refresh finished, since the refresh runs on the same request.

### GatewayRequestSummary

The summary carries no headers, no bodies, and no query string, because those can hold credentials. It does carry
the client address for the application's own records; Switchboard never logs it from here.

| Property | Meaning |
|---|---|
| `RequestId` | The request ID, also sent to the client and origin as `x-sb-request-id` |
| `TraceId` | The W3C trace ID of the request's spans, or null when tracing is off |
| `ListenerId`, `EndpointId` | Where it arrived and what it matched (`EndpointId` is null for an unmatched request) |
| `OriginId` | The origin that answered, or the last one tried; null when no origin was tried |
| `Method`, `Path` | As received; `Path` has no query string |
| `OriginPath` | The path sent to the origin on the last attempt, after `RewriteUrls`, the decision's `RewritePath`, and the origin's URL prefix; null when nothing was sent |
| `StatusCode` | What the client got; 499 when the client left before a response started |
| `StartedUtc`, `DurationMs`, `TimeToFirstByteMs` | When it arrived and how long it took |
| `BytesIn`, `BytesOut` | Body bytes each way (for a WebSocket tunnel, the bytes through the tunnel) |
| `ClientIp` | The resolved client address, after `Forwarding.TrustedProxies` |
| `Identity` | The authenticated identity, from built-in authentication, the legacy callback, or the decision |
| `ResponseSource` | Who answered, as in analytics: `Origin`, `Cache`, `Hook`, or the policy (`IpFilter`, `RateLimited`, `Timeout`, `NoOrigin`, ...) |
| `ErrorCategory` | Why Switchboard answered or ended the request itself, or null |
| `IsWebSocket`, `TunnelDurationMs` | Whether it was an upgrade, and how long the tunnel was open |
| `HistoryTags` | The decision's history tags, whether or not request history keeps the request |
| `State` | The decision's `State`, handed back unchanged |

`ErrorCategory` uses the `policy` values of `switchboard_gateway_rejections_total`: `no_route`, `ip_filter`,
`maintenance`, `http10_blocked`, `auth`, `rate_limit`, `origin_capacity`, `body_too_large`,
`bad_content_encoding`, `pinned_unavailable`, `timeout`, `no_origin`, `relay_failed`, `upgrade_unsupported`,
`hook_error`, `hook_timeout`, `hook_not_registered`, `cors_preflight_rejected`, `not_cached`, and `exception`. A
client that went away is `client_disconnected` (`GatewayRequestSummary.ClientDisconnectedCategory`). A decision's
`Respond` is not an error and has no category, and neither does a status an origin sent: an origin's 500 is
`StatusCode` 500 with source `Origin` and no category.

A CORS preflight Switchboard answered is reported with source `Cors`, allowed or not; only a refused one has the
category `cors_preflight_rejected`. An `OPTIONS` request that no endpoint serves is reported with source `NoRoute`
and no category, since the 204 with `Allow` is a normal answer.

`State` and `HistoryTags` come from the decision the hook returned for the request, `Continue` or `Respond`. When
the hook failed, or no hook ran, both are null. Since `State` is the same object the hook returned, the callback can
read whatever the hook resolved (an account, a tenant, a plan) without looking it up again. Switchboard never
serializes `State`; the summary's JSON leaves it out.

### TcpSessionSummary

One per connection a TCP listener accepted: relayed, served by a session handler, or closed at accept (no
endpoint, the IP filter, a refused PROXY header, the connection limit, a handler key with no factory, no origin).
It has the same facts as the TCP session history record, whether or not the history policy keeps the record.

| Property | Meaning |
|---|---|
| `ConnectionId` | The connection GUID (the history record's `ConnectionGUID`, and `TcpSessionContext.ConnectionId`) |
| `ListenerId`, `EndpointId` | Where it arrived and which TCP endpoint served it |
| `HandlerKey` | The endpoint's `Handler` key when one is named, else null |
| `OriginId`, `ConnectAttempts` | The last origin connected, and how many dials it took |
| `ClientAddress`, `ClientPort` | The client: from the load balancer's PROXY header when the listener accepted one, else the socket peer |
| `PeerAddress`, `ProxyProtocolReceived` | The balancer's address when a PROXY header was read |
| `SniHostname` | The TLS server name, when SNI capture saw one |
| `ConnectedUtc`, `ClosedUtc`, `DurationMs` | Timing |
| `BytesFromClient`, `BytesToClient` | Bytes each way (for a handler session, what the handler read and wrote) |
| `CloseReason`, `Outcome` | Why it closed, and the outcome group |
| `State` | The handler's `TcpSessionContext.State` when the session ended; null for the relay |

### The queue, drops, and failures

Both callbacks share one queue of `CompletionQueueCapacity` summaries (10,000 by default). The queue is created
when the first summary arrives, and its capacity is read then; changing `CompletionQueueCapacity` afterwards
applies to the next daemon.

When the callback falls behind and the queue is full, new summaries are dropped and counted on
`switchboard_completion_dropped_total` (`kind` `request` or `tcp_session`); Switchboard never makes a request wait
for room. Every request therefore yields exactly one summary or one counted drop, and a metering application can
reconcile its records against the two. A callback that does real work (a database insert, a network call) should hand
the summary to a queue of its own and return.

A callback that throws is logged with the request ID or connection ID and the exception type, never the message or
the summary, and counted on `switchboard_hook_errors_total` with `hook` `request_completed` or
`tcp_session_completed`. The summary is not retried. Every call is counted on `switchboard_hook_invocations_total`
(`outcome` `ok` or `error`) and timed on `switchboard_hook_duration_seconds`. The callbacks have no spans: they run
after the request's spans ended. The "33 Policies and security" Grafana dashboard has a row for completion drops,
calls, and errors.

### Shutdown

`StopAsync` waits for in-flight requests and connections, and then gives the queue up to
`Shutdown.DrainTimeoutMs` to empty, so the summaries of the last requests are delivered before it returns.
`Dispose` does the same for anything that ended later (TCP connections closed at disposal). A summary still queued
when that time runs out, or one that arrives after disposal, is counted as dropped.

### Example: metering by tenant

The decision hook resolves the tenant and passes it on in `State`; the completion callback counts billable
requests and bytes without parsing anything again.

```csharp
sb.Callbacks.DecideRequest = async (GatewayDecisionContext ctx, CancellationToken token) =>
{
    Tenant? tenant = await tenants.FindByKeyAsync(ctx.Headers.Get("x-api-key"), token).ConfigureAwait(false);
    if (tenant == null) return GatewayDecision.Respond(401, "application/json", "{\"error\":\"unknown key\"}");

    GatewayDecision decision = GatewayDecision.Continue();
    decision.Identity = tenant.Id;
    decision.State = tenant;
    return decision;
};

sb.Callbacks.RequestCompleted = summary =>
{
    if (summary.State is Tenant tenant && summary.ErrorCategory == null)
    {
        meter.Add(tenant.Id, summary.EndpointId, summary.StatusCode, summary.BytesIn + summary.BytesOut);
    }
};
```

`meter.Add` should be cheap (an in-memory counter flushed on a timer, for example). Rejected and failed requests
still arrive, with an `ErrorCategory`, for an audit log that wants them.

## Performance

Measured on the maintainer's machine (Apple M5 Max, .NET 10.0.14) in four rounds plus a same-session comparison
with v7.0.1. Each hook was assigned and did nothing, so the numbers are what Switchboard spends calling it; your own
hook's work comes on top. The method and every number are in [`BENCHMARKING.md`](BENCHMARKING.md#hook-overhead-710)
and [`benchmarks/RESULTS.md`](../benchmarks/RESULTS.md#hook-overhead-710).

| Hook | Cost |
|---|---|
| None assigned | Nothing measurable against v7.0.1: HTTP closed loop at 64 workers 35,908 and 36,625 req/s against 34,924 and 37,003; TCP relay -1.0% connections per second and +1.2% round trips per second in the same session |
| Decision hook returning `Continue()` | About 2 to 3 microseconds at p50 |
| 4 KiB request body buffered for the hook, plus a `Buffered` response transform at 4 KiB | About 6 to 7 microseconds at p50; 3.3% fewer requests per second at 64 workers |
| WebSocket interceptor forwarding every message | Nothing measurable (1 KiB messages, 1 and 16 connections) |
| TCP session handler that dials and calls `TcpRelay.PumpAsync` | Nothing measurable: within 0.3% of the byte relay in throughput and connections per second |
| `RequestCompleted` and `TcpSessionCompleted` returning at once | Nothing measurable |
| Inbound PROXY v2 on a TCP listener | About 0.035 ms per new connection and 5.4% of the new-connection rate; nothing on open connections |
