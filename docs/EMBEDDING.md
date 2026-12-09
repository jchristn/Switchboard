# Embedding Switchboard

Switchboard runs as a standalone server or inside a .NET application through the `Switchboard.Core` NuGet
package. Embedded, it lets the application register callbacks: in-process code that can answer, rewrite, or tag
each request before it reaches an origin.

The decision hook arrived in v7.1.0, with the request body and response transforms. Later 7.1 items add a
WebSocket interceptor and complete the lifecycle section below.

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
- [Response transforms](#response-transforms)
  - [Asking for a transform](#asking-for-a-transform)
  - [Transforming a response](#transforming-a-response)
  - [Transforming server-sent events](#transforming-server-sent-events)
  - [What is never transformed](#what-is-never-transformed)
  - [Order of operations](#order-of-operations)
  - [Transform failures](#transform-failures)
  - [Observing transforms](#observing-transforms)
  - [Transform example](#transform-example)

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
| `TransformResponse` | `Func<GatewayResponseContext, CancellationToken, Task>` | `null` | The [response transform](#response-transforms) for `HeadersOnly` and `Buffered` decisions, and the head of an `EventStream` response (v7.1.0) |
| `TransformEvent` | `Func<GatewayEventStreamContext, CancellationToken, Task>` | `null` | The [event transform](#transforming-server-sent-events), once per server-sent event, for `EventStream` decisions (v7.1.0) |
| `HookTimeoutMs` | int | `5000` | Time the decision hook gets per request, from 100 to 60,000; an endpoint can override it. Also the time each response transform and each event transform gets |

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
