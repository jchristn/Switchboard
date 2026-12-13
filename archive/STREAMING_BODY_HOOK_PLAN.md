# Switchboard improvement: a streaming request body filter

Status: **Done** (2026-12-12), released as **v7.3.0**. Implemented as proposed, with these answers and deviations:
Q1 both modes ship. Q2 answered by experiment (`V73Int_RequestBodyFilter`): Watson 8.0.1 already does both, but over
HTTP/1.1 it closes the connection as soon as the response is written when the body was not read to its end, and a
client that writes its whole body first then sees a reset; so the gateway drains up to 64 MiB or 5 seconds of the
rest of a refused body before answering (no Watson change). HTTP/2 resets only the stream with `NO_ERROR`. Q3 the
name stays. A `Transform` body in memory is sent with the output's `Content-Length` (not chunked). An early origin
response that completes before the refusal is relayed. No built-in filters; the helper base class
`GatewayRequestBodyFilterStream` was added instead.

**Origin.** PepperX Warden embeds Switchboard as its data plane and needs to verify AWS chunk signatures on S3 uploads
while they are forwarded (PepperX `S3_IMPROVEMENTS_PLAN.md`, item S19.3 and open question Q5). The need is general:
any gateway that checks a body it cannot afford to buffer (a streamed checksum, a signed or MAC'd stream, a content
scanner, a schema check on newline-delimited records) has the same problem. Consumer-specific notes are in the
[appendix](#appendix-what-warden-would-do-with-it).

Source read: `~/Code/Switchboard` at `main`, commit `56fbb6d` (v7.2.2). Line numbers refer to that commit.

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Summary](#summary)
- [SB-12. A streaming request body filter](#sb-12-a-streaming-request-body-filter)
  - [Problem and evidence](#problem-and-evidence)
  - [Proposed change](#proposed-change)
  - [Failures](#failures)
  - [Retries, failover, and health](#retries-failover-and-health)
  - [Backpressure and memory](#backpressure-and-memory)
  - [Protocols and framing](#protocols-and-framing)
  - [Telemetry, history, and summaries](#telemetry-history-and-summaries)
  - [Configuration and validation](#configuration-and-validation)
  - [Alternatives considered](#alternatives-considered)
  - [Backward compatibility](#backward-compatibility)
  - [Tests](#tests)
  - [Docs to update](#docs-to-update)
  - [Acceptance criteria](#acceptance-criteria)
- [Version](#version)
- [Open questions](#open-questions)
- [Appendix: what Warden would do with it](#appendix-what-warden-would-do-with-it)

## How to use this plan

The conventions of `archive/IMPROVEMENTS_FROM_PEPPERX_WARDEN_2.md` apply unchanged: a feature branch off `main`, one
commit per sub-item, Touchstone suites in `src/Test.Shared/Suites/` registered in `SwitchboardSuites.cs` and run
through all three runners on SQLite and PostgreSQL, the `Compat` suite passing unchanged after every commit, docs that
quote `src/SampleGateway` kept in step with `scripts/check-embedding-guide.py`, a CHANGELOG entry under
`[Unreleased]`, no em-dashes or en-dashes, `127.0.0.1` in examples. New suites use a `V73` prefix (`V73Unit_`,
`V73Int_`) in `V73RequestBodyFilterSuites.cs`, on the assumption that this ships as 7.3.0 (see [Version](#version)).

## Summary

| ID | Item | Priority | Affects every user | Size |
|---|---|---|---|---|
| SB-12 | Let the decision hook wrap the request body stream sent to the origin; a failure aborts the upstream request and answers the client | P1 for embedders that verify bodies | No (opt-in per endpoint and per request) | L |

---

## SB-12. A streaming request body filter

### Problem and evidence

Switchboard gives a hook two ways to see a request body, and neither works for a large upload that must be checked
before the origin acts on it.

The decision hook can have the body buffered (`Hooks.DecisionBodyLimitBytes`, up to 256 MiB, `docs/EMBEDDING.md`
"Request bodies"). That holds the whole body in memory, delays forwarding until the last byte has arrived, and
anything over the limit arrives as `TooLarge` or `OverBudget` and streams on unchecked. A 5 GiB object or a 100 MiB
multipart part cannot be verified this way, and refusing everything over the limit would break the uploads that most
need checking.

Everything else streams untouched. `GatewayService.cs:3630-3681` builds a chunk reader over the client's body (chunked,
declared length, or the prefix the hook already read followed by the rest), optionally decodes it
(`RequestDecompressor.Streamed`), and hands it to `ClientBodyContent` (`Policies/ClientBodyContent.cs`), which writes
each chunk to the origin as it arrives. There is no place for application code in that chain. The response side has
one (`ResponseMode = Stream` with `ChunkTransforms`, EMBEDDING.md "Transforming a streamed body"); the request side
does not.

The pieces a request filter needs already exist, though. `ClientBodyContent` already stops an upload mid-stream for
two reasons, a size limit (`RequestBodyTooLargeException`) and a body that cannot be decoded
(`InvalidDataException`, `Malformed`). When it throws, the `HttpClient` send fails and the origin is left with an
incomplete body, and `GatewayService.cs:902-938` answers the client `413` or `400` if the response has not started, or
aborts the client connection if it has. A filter failure is a third reason of the same shape.

### Proposed change

**In one sentence:** a decision can ask Switchboard to pass the request body through a stream the application
supplies; Switchboard reads what the origin gets from that stream, and when the stream throws a rejection, Switchboard
aborts the upstream request and answers the client with the application's response.

#### Where it plugs in

The filter is chosen by the decision hook (step 7 of the pipeline in EMBEDDING.md) and runs at the point the body is
written to the origin, after everything that already transforms or limits the body:

```
client bytes -> bytes the hook already read (SB-5 prefix) -> request decompression -> MaxRequestBodySize
            -> FILTER -> origin
```

So the filter sees the decoded body when `Compression.DecompressRequests` applies, the size limit counts what the
client sent, and the filter's output is what the origin receives. The decision comes first because the filter usually
needs what the decision established (a caller, a key, a signature to chain from), and it reaches the filter through
`State`, as it reaches the transforms today.

#### Opt-in, per endpoint and per route

Two new `EndpointHooksPolicy` fields, mirroring the decision body fields:

| Field | Type | Default | Description |
|---|---|---|---|
| `RequestBodyFilter` | bool | `false` | Decisions on this endpoint may ask for a request body filter |
| `RequestBodyFilterRoutes` | object | `{}` | HTTP method to route patterns (endpoint route syntax) where a decision may ask for one; empty means every route |

An endpoint must name a `DecisionHandler` to set `RequestBodyFilter`. Turning it on costs nothing per request: the
filter only exists when a decision asks for it.

#### Choosing per request

New members on `GatewayDecision`:

| Member | Default | Meaning |
|---|---|---|
| `RequestBodyFilterMode` | `None` | `None`, `Inspect`, or `Transform` |

- **`Inspect`**: the filter must return exactly as many bytes as it reads. It may hold bytes back and release them
  later, and it may fail, but the origin gets the client's length and framing: a declared `Content-Length` is kept and
  enforced, a chunked body stays chunked. This is what a verifier wants and what Warden uses.
- **`Transform`**: the filter may return any bytes. The origin gets no `Content-Length` (HTTP/1.1 chunked, or DATA
  frames on HTTP/2 and HTTP/3), the client's `Content-Length` is not forwarded, and the decision is responsible for
  any header that describes the body (it can `SetHeader` and `RemoveHeader` as usual). Output still counts against
  `MaxRequestBodySize`.

A decision that sets a mode on an endpoint without `RequestBodyFilter`, on a route outside
`RequestBodyFilterRoutes`, together with `ReplaceBody`, on a gRPC call, or on a WebSocket upgrade, is invalid: `500`
with hook error reason `invalid_decision`, before the origin is contacted. Failing closed matters here: a verifier
that is silently skipped is worse than a refused request.

#### The delegate

Registered like the response transforms, under the endpoint's `Hooks.DecisionHandler` key with a single fallback:

```csharp
// SwitchboardCallbacks
public IDictionary<string, Func<GatewayRequestBodyContext, Stream, Stream>> RequestBodyFilters { get; }
public Func<GatewayRequestBodyContext, Stream, Stream>? FilterRequestBody { get; set; }
```

The delegate gets a read-only, forward-only stream over the client's body (after the steps above) and returns the
stream Switchboard reads from. It runs once per request, lazily, when the body is first needed. A filter that holds
bytes back simply does not return them from `ReadAsync` yet. A stream that wraps another is the idiom .NET code
already uses for hashing, decoding, and counting, so most filters are a few dozen lines, and the same class can serve
an application's non-Switchboard path too (PepperX's node uses the same verifier as Warden, see the appendix).

`GatewayRequestBodyContext` is a plain object with the request members the response contexts carry (`RequestId`,
`TraceId`, `EndpointId`, `HandlerKey`, `Method`, `Path`, `Headers` as a copy, `ClientIp`, `HttpVersion`), plus:

| Member | Meaning |
|---|---|
| `State` | The decision's `State`, unchanged |
| `Mode` | `Inspect` or `Transform` |
| `ContentLength` | The declared length, or -1 |
| `IsBuffered` | True when the whole body is already in memory and the filter runs before the origin is contacted (below) |
| `TryReserveBuffer(long bytes)` | Reserves space in the daemon's hook buffer budget for bytes the filter holds; returns an `IDisposable` lease, or null when the budget is full. Released at the latest when the request ends |

A filter rejects with a new exception:

```csharp
throw new GatewayRequestBodyRejectedException(403, "application/xml", errorXml, headers);
```

Its status, content type, body, and headers follow the rules of `GatewayDecision.Respond` (status 400 to 599, valid
header names, no `Content-Type`, framing, or hop-by-hop headers). Any other exception from the filter is a filter
error. An exception that came from the inner stream (the client went away, the idle timeout, the size limit, a
decoding error) passes through the filter and is handled exactly as today; Switchboard tells them apart because it
owns the inner stream and records what it threw.

#### Bodies already in memory

Some bodies are read in full before an origin is chosen: a body the decision hook buffered, and a body whose declared
`Content-Length` is within `Constants.BufferedBodyLimit` (1 MiB), which Switchboard reads into memory and can retry
(EMBEDDING.md "Request bodies"). For these, Switchboard runs the filter to completion right after the decision is
accepted and the step 8 checks pass, before the cache lookup and origin selection. A rejection is answered then, and
the origin is never contacted. The output is kept (reserved against the hook buffer budget) and sent on every
attempt, so these requests stay retryable. Most small uploads take this path, so for them a failure is clean: the
origin sees nothing at all.

### Failures

Switchboard's guarantee is that **the origin never receives a complete body the filter did not approve**. Bytes the
filter released before failing may have reached the origin; the end of the body never does. What an origin does with
an incomplete body is up to the origin, and every HTTP server worth using treats it as an error.

| What happened | Upstream | Client, response not started | Client, response started | `switchboard_hook_errors_total` reason |
|---|---|---|---|---|
| The filter threw `GatewayRequestBodyRejectedException` | Aborted | The filter's response, decorated as a `Respond` would be | Connection aborted | none; outcome `reject` |
| The filter threw anything else | Aborted | `500` `InternalError` | Connection aborted | `exception` |
| The rejection failed validation (bad status or headers) | Aborted | `500` `InternalError` | Connection aborted | `invalid_response` |
| `Inspect` output longer or shorter than its input | Aborted | `500` `InternalError` | Connection aborted | `invalid_length` |
| The client went away | Aborted, as today | Nothing | Nothing | none; outcome `cancelled` |

"Aborted" is what `ClientBodyContent` does today when it throws: the send fails, so over HTTP/1.1 the connection to
the origin closes without the terminal chunk or short of `Content-Length` and is not returned to the pool, and over
HTTP/2 and HTTP/3 the stream is reset. A test per protocol confirms the origin sees an incomplete body and not a
clean end (below).

Two details need care in the implementation:

- **An early origin response.** An origin may answer before the body is complete (an early `413`, say). If the filter
  then rejects and no byte of the origin's response has reached the client, the filter's response wins, because the
  client should learn that its body was refused. If the origin's response is already being relayed, the client
  connection is aborted, as for a size-limit failure today.
- **The client's unread body.** After a rejection the client may still be sending. Over HTTP/1.1 the response goes
  out with `Connection: close` and the connection closes after it, since draining an unbounded body to keep the
  connection is not worth it. Over HTTP/2 the stream is reset with `NO_ERROR` after the response (RFC 9113, 8.1).
  Confirm Watson can do both from a handler; if it cannot, that is a Watson item to do first.

Filter code gets no timeout of its own per read, because a read legitimately waits for the client, and the client's
idle timeout (`Timeouts.IdleTimeoutMs`, already applied to the inner reads) covers that wait. The time the filter
spends outside inner reads is measured and reported (below). EMBEDDING.md says plainly that a filter must not block
on anything but its inner stream.

### Retries, failover, and health

- A streamed body cannot be replayed, and that rule does not change: once `ClientBodyContent.Started` is true, a
  failed attempt is never retried (`GatewayService.cs:989-995`). The filter is created when the first attempt starts
  reading, so it runs once.
- An attempt that fails before the body is read (connect failure) is retried as today; the filter does not exist yet.
- A filter rejection or error is never retried and never fails over. It is not the origin's fault, so it does not
  count as an origin failure for passive health checks or latency tracking, and no retry budget is consumed.
- Bodies already in memory are filtered once, before any attempt, and the filtered bytes are what every attempt
  sends, so they keep today's retry behavior.

### Backpressure and memory

The relay stays strictly serial, as `ClientBodyContent` is now: the origin connection asks for bytes, Switchboard
reads from the filter, the filter reads from the client. There is no queue between them. A slow origin slows the
client through TCP flow control, and a filter that holds bytes back simply makes the origin wait.

Memory per filtered stream is Switchboard's read buffer plus whatever the filter holds. Switchboard cannot bound the
filter's own allocations, so it offers `TryReserveBuffer` and asks filters that hold more than a few KiB to use it, so
`HookBuffers.MaxTotalBytes` covers them. A new `kind` label value, `request_filter`, on
`switchboard_hook_buffer_rejections_total` counts refused reservations. The buffered path's kept output is reserved
by Switchboard itself under the same kind; when that reservation is refused, the request is answered `503` with
`Retry-After: 1` before any origin is contacted, which is what EMBEDDING.md already suggests a hook do for
`OverBudget`. Holding the whole body defeats the point; EMBEDDING.md says so and suggests a cap.

### Protocols and framing

| Case | Behavior |
|---|---|
| HTTP/1.1, `Content-Length` | `Inspect`: forwarded with the same `Content-Length`; a filter that fails leaves the origin short. `Transform`: forwarded chunked |
| HTTP/1.1, `Transfer-Encoding: chunked` | Forwarded chunked in both modes, as today; a failure leaves the origin without the terminal chunk |
| HTTP/2 and HTTP/3 clients | Same as above by declared length or its absence. Bodies up to 1 MiB that are already in memory take the buffered path |
| HTTP/2 or HTTP/3 to the origin | Same bytes as DATA frames; a failure resets the stream |
| gRPC | Excluded: a decision asking for a filter is invalid. gRPC bodies are message streams that may never end before the response starts |
| WebSocket upgrades | Excluded the same way; use a WebSocket interceptor |
| Decompressed bodies | The filter sees decoded bytes, and the origin gets the filter's output without the client's `Content-Encoding`, as today |
| `Expect: 100-continue` | Unchanged: the filter is not created until the body is read |

The response cache: a decision with a filter mode bypasses the cache unless it sets `CacheVaryKey`, as a decision
with `ReplaceBody` does.

### Telemetry, history, and summaries

- Hook label `request_body` on the three shared metrics. `switchboard_hook_invocations_total{hook="request_body"}`
  outcomes: `pass`, `reject`, `error`, `cancelled`. `switchboard_hook_duration_seconds{hook="request_body"}` records
  the time spent in the filter per body, excluding time waiting on the inner stream. Errors as in the table above.
- `switchboard_gateway_rejections_total{policy="request_body_rejected"}` for a rejection, and `hook_error` for a
  filter error.
- One span per filtered body, `hook request_body`, a child of the request span, with bytes in and out and the outcome.
  Not one per read: a 5 GiB upload would otherwise produce hundreds of thousands of spans.
- Analytics: a rejection has response source `Hook`, like a `Respond`; a filter error is `NoOrigin` as for a decision
  error.
- Completion summary: `ErrorCategory` `request_body_rejected` or `hook_error`; `BytesIn` is what was read from the
  client. A new `RequestBodyBytesForwarded` (long) says how much of the filter's output reached the origin before the
  outcome, which an audit trail needs to tell "refused up front" from "refused at byte 4,194,304".
- Request history: unchanged capture rules. Streamed request bodies are not captured today
  (`GatewayService.cs:856-861` captures only bodies in memory), and that stays so. A buffered body is captured as the
  client sent it, not as filtered, the same rule as `ReplaceBody`. A rejection is recorded with the filter's status
  and the error message "Request body rejected by filter"; a filter error with "Request body filter failed".
- Logging: the request ID, the endpoint, and the exception type. Never the body, the rejection body, headers,
  `State`, or the exception message, consistent with every other hook.

### Configuration and validation

- `POST /config/validate` and `ApplyConfigurationAsync`: `RequestBodyFilter` without a `DecisionHandler` is an
  `InvalidEndpointPolicy` error; a key with neither a `RequestBodyFilters` entry nor `FilterRequestBody` raises
  `HookHandlerNotRegistered` like the other hook delegates (a decision that asks for a filter then fails closed with
  `500`); invalid routes in `RequestBodyFilterRoutes` are rejected like `DecisionBodyRoutes`.
- The policy is shown read-only in the dashboard's endpoint policy view (Hooks section), accepted by the management
  API and the settings file, and listed in the OpenAPI schema of the endpoint policy.

### Alternatives considered

**Verify a buffered body only, up to a limit.** This works today: buffer the body for the decision hook, verify it,
`Continue` or `Respond`. It is the right answer for small bodies, and the proposal keeps it (bodies already in memory
are filtered before any origin is contacted). As the whole answer it fails on size. S3 objects and parts run to
gigabytes, everything above the limit would stream unverified or be refused, and a verifier that a client can skip by
sending a bigger body verifies nothing. It also delays every upload until the last byte arrives and holds every body
in memory. A consumer can use it as a stopgap before this ships, for bodies under a few MiB.

**Verify at the origin.** The origin can verify only with the secret the client signed with. A gateway that
authenticates many tenants holds those secrets precisely so its origins do not; handing them to every origin, or
having origins call back to the gateway per chunk, moves credential material and couples the origin to the gateway.
The variant where the gateway re-signs the body for the origin's own key needs a body transform anyway, which is
this proposal in `Transform` mode.

**A per-read verdict API like `TransformChunk`.** Consistent with the response side (Forward, Drop, Replace per read),
but read boundaries carry no meaning, and a verifier has to hold bytes across reads and release part of a read. The
verdict model needs a "release this many bytes of what you have held plus this read" call to do that, which is a
stream with extra steps. Wrapping a stream says it directly and is what filter authors already know. The response
side keeps its API; the two directions have different needs (response transforms rewrite records, request filters
mostly verify).

**A TCP session handler.** It can see every byte, but it gives up the HTTP pipeline: routing, the decision hook,
retries, history, and analytics. Not a reasonable price for one check.

**Rolling back at the origin after the fact.** A response transform runs after the origin has committed. For an
object store that is too late, and a compensating delete races with readers.

### Backward compatibility

Opt-in on both sides: nothing changes for an endpoint without `RequestBodyFilter`, or for a decision that leaves
`RequestBodyFilterMode` at `None`. No existing member changes meaning; no default changes; the `Compat` suite and its
goldens are untouched. The new types and members are additive public API, so the release is a minor version, with
markers added to `scripts/package-api-markers.json` in the version commit.

### Tests

`V73Unit_RequestBodyFilter` (no network):

- `ClientBodyContent` over a filter: pass-through, hold-back then release, `Inspect` length mismatch in each
  direction, rejection, an exception, an exception from the inner stream passed through untouched, the size limit
  still counted on the client's bytes, decoded input with request decompression.
- Decision validation: each invalid combination listed under "Choosing per request".
- Configuration validation: missing `DecisionHandler`, unregistered key, bad routes.

`V73Int_RequestBodyFilter` (`ProxyHarness`, `OriginHost` origins that record what they received and whether the body
ended cleanly):

- A 64 MiB upload through a pass-through `Inspect` filter, `Content-Length` and chunked: the origin gets identical
  bytes and framing; memory stays near one read buffer.
- Rejection at the start, in the middle, and at the very end (the filter holds back the last bytes and rejects when
  the inner stream ends): the client gets the filter's status, body, and headers, with `x-sb-request-id`; the origin
  never sees a complete body, for each of HTTP/1.1 `Content-Length`, HTTP/1.1 chunked, and an h2c origin.
- A body under 1 MiB and a hook-buffered body rejected: the origin receives no request at all.
- A buffered body passed: a retryable failure on the first origin is retried on the second with the filtered bytes.
- A streamed body rejected: no retry, no failover, the origin's passive health unchanged, no retry budget used.
- An early origin response (`413` before the body ends), then a rejection: the client gets the filter's response.
- The response already relaying when the filter fails (a `Transform` filter on a long-poll origin that answers
  early): the client connection is aborted, never ended cleanly.
- The client disconnects mid-body: outcome `cancelled`, `499`, nothing else.
- HTTP/1.1 client connection is closed after a rejection; an HTTP/2 client's stream is reset with `NO_ERROR` and the
  connection stays usable for another stream.
- `Transform`: output longer and shorter than input reaches the origin chunked without the client's
  `Content-Length`.
- gRPC and WebSocket upgrade decisions asking for a filter: `500` `invalid_decision`, origin not contacted.
- Telemetry: invocation outcomes, error reasons, the rejection policy, one span per body, the budget kind; summary
  `ErrorCategory` and `RequestBodyBytesForwarded`; history status and error message, and no captured body for a
  streamed upload.
- `HookBuffers.MaxTotalBytes` small: `TryReserveBuffer` returns null and the buffered path's reservation is refused
  with the documented outcome (the request is answered `503` with `Retry-After`, as `OverBudget` suggests to hooks).

`Compat` reruns unchanged. `V71Int_EmbeddingGuide` runs the new SampleGateway route.

**Benchmark** (`BENCHMARKING.md`, Hook overhead): upload throughput of a 1 GiB body with no filter, a pass-through
`Inspect` filter, and a filter that holds 64 KiB at a time; p50 latency of a 4 KiB `PUT` with and without the buffered
path. Record in `benchmarks/RESULTS.md`.

### Docs to update

- `docs/EMBEDDING.md`: a new section "Request body filters" after "Request bodies", with a SampleGateway example
  between guide markers; the pipeline table (steps 8 and 12); the callbacks table; "Telemetry for hooks"; the
  security checklist (a filter must not log the body, and must hold bounded memory); "Memory".
- `docs/POLICIES.md`: the two `Hooks` fields and the evaluation order.
- `docs/REST_API.md` and the OpenAPI document: the endpoint policy schema.
- `docs/ANALYTICS.md`: the new error category and policy value.
- `README.md` feature list; `CHANGELOG.md` under `[Unreleased]`; `src/CLAUDE.md` Key Classes.
- SampleGateway: a route `PUT /v1/projects/{project}/blobs/{name}` whose filter hashes the body as it streams,
  holds back the last 16 KiB, and rejects with `400` when the SHA-256 does not match the client's
  `X-Content-SHA256` header. It is small, shows hold-back and end-of-body rejection, and is the same shape as the
  Warden use below.

### Acceptance criteria

An embedding application can verify a request body of any size while it streams to the origin, with memory
independent of the body's size, and when verification fails the origin never receives a complete body and the
client gets the application's response (or a broken connection, when the response had already started). Endpoints
and decisions that do not opt in behave exactly as in 7.2.2, and the `Compat` suite passes unchanged.

## Version

New public API and no change of default behavior: **7.3.0** is proposed. The maintainer decides; nothing in this plan
changes `<Version>`, `Constants.SoftwareVersion`, or `PackageReleaseNotes`. Release through `scripts/pack-release.sh`
and `docs/CONTRIBUTING.md`, Releasing, as for 7.2.2.

## Open questions

- **Q1. `Transform` in the first release.** Warden needs only `Inspect`. `Transform` is cheap once `Inspect` exists
  (it differs only in dropping `Content-Length` and the length check), and re-signing or re-framing gateways need it.
  Recommended: ship both. Alternative: ship `Inspect`, reserve the enum value.
- **Q2. Watson behavior after an early response.** Can a Watson handler send a complete response while the client is
  still uploading, then close the HTTP/1.1 connection or reset the HTTP/2 stream with `NO_ERROR`? If not, a small
  Watson change comes first. **Answered:** yes for both; see the status note at the top.
- **Q3. Naming.** "Request body filter" matches what it does and avoids "transform", which on the response side
  means rewriting records. Alternatives: "request body hook", "upload filter".

## Appendix: what Warden would do with it

A consumer note for PepperX Warden; nothing here is Switchboard work.

Warden authenticates S3 requests in its decision hook (`PepperX.Warden.Server/DataPlane/S3/S3DecisionHandler.cs`)
and forwards the client's signature unchanged; the node behind it does not verify signatures, because it does not
hold tenant secrets. Today Warden buffers only `DeleteObjects` bodies (`S3BodyRoutes.cs`,
`SwitchboardSettingsBuilder.cs:102-112`), and object bodies stream to the node unverified. With SB-12:

1. The S3 endpoint sets `Hooks.RequestBodyFilter = true` (no route restriction; the decision chooses).
2. After verifying the header signature, the decision checks `x-amz-content-sha256`. For
   `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` and `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` it puts the signing key, the
   seed signature, the timestamp, and the credential scope into its `S3RequestState` and sets
   `RequestBodyFilterMode = Inspect`. Unsigned payload modes have no chunk signatures and pass as today (their
   checksums are the node's job).
3. The filter is a `SigV4ChunkVerifyingStream` in `PepperX.Core.S3`, next to `AwsChunkedStream`, so the node can use
   the same class when it verifies with its own static credential (PepperX S19.2). It parses the `aws-chunked`
   framing, holds one chunk at a time (reserved with `TryReserveBuffer`, and capped, with chunks over the cap refused
   as `400`), checks each `chunk-signature` against the chain from the seed signature, and only then releases the
   chunk's bytes, framing included and unchanged. It holds back the final zero-length chunk until its signature
   verifies, and for the trailer variant the trailer until `x-amz-trailer-signature` verifies. It also checks the
   decoded byte count against `x-amz-decoded-content-length`.
4. On a bad signature it throws `GatewayRequestBodyRejectedException(403, "application/xml", ...)` with an S3
   `SignatureDoesNotMatch` error body; a short or inconsistent body is `400 IncompleteBody`. The node sees a body
   without its terminal chunk, which `AwsChunkedStream` already refuses (`AwsChunkedTruncatedException`, PepperX
   S00.2), or an HTTP-level abort, so nothing is committed. Warden audits the refusal through the completion summary,
   using `RequestBodyBytesForwarded`.
5. Uploads of 1 MiB or less (most `PutObject` calls from small files) are verified before the node is contacted at
   all.
6. `DataPlane.S3Protocol.VerifyChunkSignatures` (default `true`) turns it off.

SB-12 resolves PepperX's Q5 the way that plan recommended (a Switchboard item). One dependency sits elsewhere: a client that
sends the `aws-chunked` body inside HTTP chunking (the AWS SDK for JavaScript v3 with a stream body) reaches the node
chunked, and the node only reads that correctly after S3Server's PX-1 (`~/Code/S3Server/S3_PEPPERX_PLAN.md`).
