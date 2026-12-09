# Embedding Switchboard

Switchboard runs as a standalone server or inside a .NET application through the `Switchboard.Core` NuGet
package. Embedded, it lets the application register callbacks: in-process code that can answer, rewrite, or tag
each request before it reaches an origin.

The decision hook arrived in v7.1.0. Later 7.1 items add the request body to the hook, a response hook, and a
WebSocket interceptor, and complete the lifecycle section below.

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
`SwitchboardCallbacks` takes effect for requests that start after the assignment. Each request reads the
callbacks once, so a request never mixes two sets.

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
| `HookTimeoutMs` | int | `5000` | Time the decision hook gets per request, from 100 to 60,000; an endpoint can override it |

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
| `ResponseMode`, `ResponseBufferLimitBytes`, `OnUnbufferableResponse` | Accepted and validated now; they take effect with the response hook (plan item E5) |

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
| `switchboard_gateway_rejections_total{policy="hook_respond"}` | `Respond` answers with a status of 400 or more; a 2xx or 3xx answer is a completed request, not a rejection |
| History tags | Whatever the hook chose to record |

Labels never carry the endpoint, identity, tenant, or handler key. The "33 Policies and security" Grafana
dashboard has a row for the hook.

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
