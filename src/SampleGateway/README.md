# Switchboard sample gateway

A multi-tenant API gateway built on the Switchboard library, using every hook that an embedding application can
register. Three tenants call one internal service with bearer tokens. The gateway authenticates them, refuses what
it must, maps their project names to the service's internal names and back, and counts usage per tenant.

[`SampleApplication`](../SampleApplication) is the minimal example: a daemon started from a settings object. This
project is the full one. [docs/EMBEDDING.md](../../docs/EMBEDDING.md) explains each part, and its C# examples are
quoted from these files (see [Guide regions](#guide-regions)).

## Running it

```bash
cd src/SampleGateway
dotnet run            # base port 8100
dotnet run -- 9100    # another base port
```

Nothing else needs to run. The sample starts its own origins on loopback, then the gateway, waits until the origins
pass their health checks, and prints a command for each feature. Ctrl+C (or SIGTERM) stops it and prints the usage
counters.

| Port | What listens |
|---|---|
| base (8100) | Gateway, HTTP listener `gateway` |
| base + 1 (8101) | Gateway, TCP listener `gateway-tcp` |
| base + 2 (8102) | Demo HTTP origin: JSON, server-sent events, newline-delimited JSON, WebSocket echo (`DemoHttpOrigin.cs`) |
| base + 3 (8103) | Demo TCP echo origin (`DemoTcpEchoOrigin.cs`) |

Everything binds to 127.0.0.1. The origin prints one line per request it receives, so you can see what the gateway
sent it.

## Tenants and tokens

| Tenant | Token | Projects (public to internal) |
|---|---|---|
| `acme` | `acme-token` | `images` to `p-7f3a91`, `videos` to `p-c04d22` |
| `initech` | `initech-token` | `images` to `p-1b9e55` |
| `globex` | `globex-token` | suspended; every call gets 403 |

The admin routes take `admin-secret`. All four tokens are sample values in `TenantDirectory.cs` and
`AdminRoutes.cs`; a real gateway keeps its secrets out of source code.

## Trying each feature

The commands assume the default base port.

### Decision hook: 401, 403, 404, and a path rewrite

```bash
curl -i http://127.0.0.1:8100/v1/projects/images                                            # 401, WWW-Authenticate: Bearer
curl -i -H 'Authorization: Bearer globex-token' http://127.0.0.1:8100/v1/projects/images    # 403 tenant suspended
curl -i -H 'Authorization: Bearer acme-token' http://127.0.0.1:8100/v1/projects/nope        # 404 unknown project
curl -i -H 'Authorization: Bearer acme-token' http://127.0.0.1:8100/v1/projects/images      # 200
```

The last call reaches the origin as `GET /projects/p-7f3a91` with `X-Tenant-Id: acme` and no `Authorization`
header; the origin's console line shows it. Code: `TenantGate.cs`.

### Response transform

The 200 above comes back with `"project":"images"`, although the origin answered with `p-7f3a91`. The transform
renames every internal name in a JSON body and removes the origin's `ETag`, which no longer matches the body. Code:
`TenantResponseTransforms.cs`, `TransformResponseAsync`.

### Request body rewrite

```bash
curl -i -H 'Authorization: Bearer acme-token' -H 'Content-Type: application/json' \
  -d '{"project":"images","query":"cats"}' http://127.0.0.1:8100/v1/search
```

The endpoint buffers bodies up to 64 KiB on this route only. The hook rewrites the body, so the origin receives
`{"project":"p-7f3a91","query":"cats"}` at `/search`, and the response is mapped back to `images`. A body that is
not a JSON object gets 400, one over 64 KiB gets 413, and an unknown project gets 404. Code: `TenantGate.cs`,
`DecideSearch`.

### Server-sent events

```bash
curl -N -H 'Authorization: Bearer acme-token' http://127.0.0.1:8100/v1/projects/images/events
```

The origin sends `update` and `ping` events and then `done`. The client sees the `update` events with `images` in
their data and no `ping` events. Code: `TenantResponseTransforms.cs`, `TransformEventAsync`.

### Response mode by content type

```bash
curl -N -H 'Authorization: Bearer acme-token' http://127.0.0.1:8100/v1/projects/images/feed
curl -H 'Authorization: Bearer acme-token' 'http://127.0.0.1:8100/v1/projects/images/feed?format=json'
```

The decision asks for `ByContentType`, so the origin's `Content-Type` picks the transform. Without `format` the
origin answers newline-delimited JSON in pieces that split records; the chunk transform sees one whole line at a
time and the client gets each record with `images`. With `?format=json` the origin answers one JSON document,
which goes through the buffered response transform. Code: `TenantGate.cs`, `ChooseByContentType`, and
`TenantResponseTransforms.cs`, `TransformChunkAsync`.

### WebSocket interceptor

```bash
websocat -H 'Authorization: Bearer acme-token' ws://127.0.0.1:8100/v1/projects/images/socket
```

Then type `{"project":"images","text":"hi"}`. The origin speaks `projectId` with internal names. The interceptor
renames the field and maps the value in both directions, so the welcome message and the echo both arrive with
`"project":"images"`. A message naming a project the tenant does not have, such as `{"project":"videos2"}`, is
answered by the interceptor with `{"error":"unknown project"}` and never reaches the origin. Binary messages from
the client are dropped.

Browsers and Node's built-in `WebSocket` cannot set headers, so the hook also takes the token from an
`access_token` query parameter on an upgrade. The path rewrite replaces the query, so the token never reaches the
origin:

```bash
node -e "const w=new WebSocket('ws://127.0.0.1:8100/v1/projects/images/socket?access_token=acme-token');
w.onmessage=e=>console.log(e.data); w.onopen=()=>w.send(JSON.stringify({project:'images',text:'hi'}));
w.onclose=e=>console.log('closed', e.code)"
```

Code: `ProjectSocketInterceptorFactory.cs`, `ProjectSocketInterceptor.cs`.

### TCP session handler

```bash
nc 127.0.0.1 8101
```

The gateway writes `AUTH required`. Type `AUTH acme-token` to get `+OK`; from then on every line is relayed to the
echo origin and comes back. A wrong or suspended token gets `-ERR invalid token` and the connection closes. No
origin connection is opened before the password line is accepted. Code: `PasswordGateHandler.cs`.

### Admin routes, usage counters, and drain

The management API is off. The sample serves a few admin routes of its own from the decision hook, for requests
that match no endpoint. Any other unmatched path gets Switchboard's usual 400.

```bash
A='Authorization: Bearer admin-secret'
curl -H "$A" http://127.0.0.1:8100/admin/usage                         # per-tenant counters
curl -H "$A" http://127.0.0.1:8100/admin/origins                       # health and drain state
curl -X POST -H "$A" http://127.0.0.1:8100/admin/origins/api-origin/drain
curl -X POST -H "$A" http://127.0.0.1:8100/admin/origins/api-origin/undrain
curl -X POST -H "$A" http://127.0.0.1:8100/admin/tenants/acme/disconnect
```

- `usage` shows, per tenant, requests, refusals (status 400 and above), body bytes each way, TCP sessions, and TCP
  bytes, from the completion callbacks (`UsageMeter.cs`). Requests without a usable token count as
  `(anonymous)`.
- `drain` drains the origin through `daemon.Origins` with a 2 second deadline that also closes its WebSockets (a
  `websocat` session open on a project socket gets close code 1001), and waits up to 3 seconds for it to go idle. The sample has a
  single HTTP origin, so tenant routes answer 502 until you undrain it. A real deployment drains one of several.
- `disconnect` closes every open WebSocket connection of the tenant with code 4001.

A wrong or missing admin token gets 401. Code: `AdminRoutes.cs`.

## Files

| File | What it holds |
|---|---|
| `Program.cs` | Entry point: starts the origins and the gateway, prints the commands, stops on Ctrl+C or SIGTERM |
| `SampleGatewayOptions.cs` | The four ports and the output callback |
| `SampleGatewayHost.cs` | Host options, settings, the configuration applied in code, and the callbacks |
| `TenantGate.cs` | The decision hook: authentication, refusals, path and body rewrites, response modes |
| `TenantResponseTransforms.cs` | The JSON response transform and the server-sent event transform |
| `ProjectSocketInterceptorFactory.cs`, `ProjectSocketInterceptor.cs` | The WebSocket interceptor |
| `PasswordGateFactory.cs`, `PasswordGateHandler.cs` | The TCP session handler |
| `UsageMeter.cs`, `TenantUsage.cs` | The completion callbacks and the counters they keep |
| `AdminRoutes.cs` | Admin routes for unmatched requests: usage, origins, drain, disconnect |
| `Tenant.cs`, `TenantDirectory.cs`, `JsonNames.cs` | The static token table and JSON renaming helpers |
| `BlobDigestFilter.cs` | The request body filter |
| `CorpDnsProvider.cs` | The ACME DNS-01 provider |
| `IKeyValueClient.cs`, `KeyValueSharedStateStore.cs` | The shared state store example |
| `DemoHttpOrigin.cs`, `DemoTcpEchoOrigin.cs` | The built-in origins |

The host uses an in-memory SQLite database, `SettingsFilePath = null`, `SeedDefaultAdmin = false`, and no
management API, history, or analytics, so it writes nothing to disk.

## Guide regions

Code between `// guide:begin <name>` and `// guide:end <name>` is quoted in docs/EMBEDDING.md, where a
`<!-- example: <name> -->` comment precedes the code block. `scripts/check-embedding-guide.py` (run in CI) fails
when a block differs from its region, a region is unused, or a marker is unmatched. When you change a region,
update the guide in the same commit; `python3 scripts/check-embedding-guide.py --list` lists the regions.

The test suites `V71Unit_EmbeddingGuide` and `V71Int_EmbeddingGuide` in `src/Test.Shared/Suites` run the sample
end to end, so the quoted code is both compiled and exercised.
