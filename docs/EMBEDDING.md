# Embedding Switchboard

Switchboard runs as a standalone server or inside a .NET application through the `Switchboard.Core` NuGet
package. Embedded, it lets the application register callbacks: in-process code that can answer, rewrite, or tag
each request before it reaches an origin, code that takes over the TCP sessions of a TCP endpoint, code that sees
every message of a WebSocket connection, and callbacks that hear how every request and TCP session ended.

The decision hook, TCP session handlers, WebSocket interception, and completion callbacks arrived in v7.1.0. Later
7.1 items add the request body to the hook and a response hook, and complete the lifecycle section below.

- [Lifecycle](#lifecycle)
- [Callbacks](#callbacks)
- [The decision hook](#the-decision-hook)
  - [Naming a handler](#naming-a-handler)
  - [Where it runs](#where-it-runs)
  - [What the hook sees](#what-the-hook-sees)
  - [What the hook returns](#what-the-hook-returns)
  - [Failures](#failures)
  - [Requests that match no endpoint](#requests-that-match-no-endpoint)
  - [Telling 401 from 403 in the legacy callback](#telling-401-from-403-in-the-legacy-callback)
  - [Observing the hook](#observing-the-hook)
  - [Several instances](#several-instances)
  - [Example](#example)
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

Build a `SwitchboardSettings`, construct a `SwitchboardDaemon` with it, assign `Callbacks`, and dispose the daemon
on shutdown (`StopAsync` first drains in-flight requests). The constructor opens the database and starts the
listeners, so the gateway takes requests as soon as it returns.

```csharp
SwitchboardSettings settings = new SwitchboardSettings();
settings.Listeners.Http.Add(new HttpListenerSettings("default", "localhost", 8000));

using SwitchboardDaemon sb = new SwitchboardDaemon(settings);
sb.Callbacks.DecideRequest = MyDecisionAsync;

// ... run until shutdown ...
await sb.StopAsync();
```

Callbacks may be assigned before or after the gateway starts. Replacing `sb.Callbacks` with a new
`SwitchboardCallbacks` takes effect for requests and TCP connections that start after the assignment. Each
request reads the callbacks once, so a request never mixes two sets.

The full lifecycle (a separate start step, readiness, and shutdown ordering) is documented with plan item E11.

## Callbacks

All members of `SwitchboardCallbacks` are optional. With none assigned, Switchboard behaves exactly like the
standalone server.

| Member | Type | Default | Purpose |
|---|---|---|---|
| `AuthenticateAndAuthorize` | `Func<HttpContextBase, Task<AuthContext>>` | `null` | The legacy authentication callback, for routes in an endpoint's `Authenticated` group. Unchanged |
| `DecideRequest` | `Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>` | `null` | The [decision hook](#the-decision-hook) (v7.1.0) |
| `DecideUnmatchedRequests` | bool | `false` | Also hand requests that match no endpoint to `DecideRequest` |
| `LegacyDenialStatus` | `LegacyDenialStatusEnum` | `AlwaysUnauthorized` | How a denial from `AuthenticateAndAuthorize` is answered; see [below](#telling-401-from-403-in-the-legacy-callback) |
| `HookTimeoutMs` | int | `5000` | Time the decision hook gets per request (an endpoint can override it) and a WebSocket interceptor gets per message, from 100 to 60,000 |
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
| `BodyState`, `Body` | Always `None` or `Streamed` with an empty `Body` in this release; buffering arrives with plan item E4 |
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
| `SetHeaders`, `RemoveHeaders` (`SetHeader`, `RemoveHeader`) | Request headers for the origin. Removes run first, then sets, after the endpoint's request header rules. `Host` and the framing and hop-by-hop headers cannot be set; a header on the blocked headers list is never sent |
| `Identity`, `Claims` | Replace the authenticated identity for `AuthIdentity` rate limits, sticky affinity, pinning, the `{identity}` template variable, and the auth context header. Up to 1,024 characters. The request counts as authenticated in history |
| `State` | Any object. Never serialized or logged; later hooks for the same request receive it |
| `ResponseMode`, `ResponseBufferLimitBytes`, `OnUnbufferableResponse` | Accepted and validated now; they take effect with the response hook (plan item E5) |

Both kinds can carry the following:

- `HistoryTags` (`AddHistoryTag`): up to 8 pairs stored with the request's history record. Keys are 1 to 32
  letters, digits, `_`, `.`, or `-`; values are at most 128 characters. They are searchable with
  `GET /history?tags=tenant:acme` ([REST_API.md](REST_API.md#list-request-history)) and in the dashboard.
- `CaptureBodies = false`, which keeps this request's bodies out of history even when the endpoint captures
  them. Use it for requests that carry personal data.

`ReplaceBody` exists for plan item E4. Until then, a decision that replaces the body fails validation.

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
`DecisionHandler` answers 503. Switchboard logs a `HookHandlerNotRegistered` warning for each such endpoint at
startup and whenever `Callbacks` is assigned, `POST /config/validate` returns the same warning, and the dashboard
overview shows it.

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
  connection logs a warning naming the endpoint and key; `POST /config/validate` reports `HookHandlerNotRegistered`
  for the endpoint (field `Handler`, hook `TcpSession`). A factory that throws or returns null, and a handler that throws, also reset the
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
