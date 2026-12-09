# Switchboard Sample Application

A standalone console app that runs the **Switchboard daemon in-process** (no Docker) as a reverse
proxy / API gateway in front of three [WatsonWebserver](https://www.nuget.org/packages/Watson) origin
servers. Several routes are load balanced across different subsets of the origins so the routing and
load-balancing behavior is easy to observe with `curl`.

## What it sets up

- **Three origins** (WatsonWebserver), one per node, on `localhost:9001`, `:9002`, `:9003`. Every
  response says which node served it.
- **The Switchboard proxy** on `localhost:8000` (override with a port argument), configured entirely
  in code and hosted the way an embedding application should host it (see below).

## How the daemon is hosted

`Program.cs` builds the daemon with `SwitchboardHostOptions` instead of starting it in the constructor:

```csharp
SwitchboardHostOptions options = new SwitchboardHostOptions
{
    AutoStart = false,        // nothing listens until StartAsync
    SeedDefaultAdmin = false, // no admin/password user and no sbadmin token in the database
    SettingsFilePath = null   // no sb.json is read or written
};
daemon = new SwitchboardDaemon(settings, options);
daemon.Callbacks = BuildCallbacks();      // assigned before the first request can arrive
await daemon.StartAsync(CancellationToken.None);
```

The management API is off (`Management.Enable = false`), so there is no admin token to protect. Every callback is
assigned before `StartAsync`, which means the first request through the proxy already goes through it; with the
old `new SwitchboardDaemon(settings)` the listeners would be accepting before the assignment ran. On Ctrl+C the
sample calls `StopAsync` for a graceful drain, then disposes the daemon. [docs/EMBEDDING.md](../../docs/EMBEDDING.md)
explains each option.

This sample stays minimal on purpose. For the hooks (a decision hook, request and response rewrites, a WebSocket
interceptor, a TCP session handler, completion callbacks, and drain from code), see
[SampleGateway](../SampleGateway/README.md), the sample that docs/EMBEDDING.md quotes.

## Routes

| Method & path | Eligible origins | Response body |
|---|---|---|
| `GET /` | any node (1, 2, 3) | `Hello from node {N}` |
| `GET /route1` | nodes 1, 2 | `Hello from route1, served by node {N} (valid values: 1 or 2)` |
| `GET /route2` | nodes 2, 3 | `Hello from route2, served by node {N} (valid values: 2 or 3)` |
| `GET /route3` | nodes 1, 3 | `Hello from route3, served by node {N} (valid values: 1 or 3)` |
| `POST /echo` | any node | `Hello from the echo route, served by node {N}.  You said: {request body}` |
| `GET /api/users/{id}` | any node | URL rewrite demo: the response shows the original and rewritten URLs (see below) |
| `GET /files/{*path}` | node 3 | catch-all demo: the full path is forwarded unchanged |
| `GET /private` | any node | authentication demo: 401 unless `Authorization: Bearer sample-token` (see below) |

Repeat any request to watch the load balancer rotate (round-robin) between the eligible nodes.

### URL rewrite

`GET /api/users/{id}` demonstrates URL rewriting. The client calls the public, versioned URL, but
Switchboard rewrites it to the origin's internal URL (`/internal/v2/users/{id}`) **before** forwarding.
The origin only ever receives the rewritten path, so its response reports both the original URL and
the rewritten URL it actually received:

```
$ curl http://localhost:8000/api/users/42
Hello from the URL rewrite demo, served by node 1.
  Original URL (requested by the client): /api/users/42
  Rewritten URL (received by this origin): /internal/v2/users/42
```

### Authentication callback

`GET /private` is in its endpoint's `Authenticated` group, so Switchboard asks the host before forwarding it. The
sample's `AuthenticateAndAuthorize` callback accepts exactly one bearer token, `sample-token`:

```
$ curl -i http://localhost:8000/private
HTTP/1.1 401 Unauthorized
...
$ curl -H 'Authorization: Bearer sample-token' http://localhost:8000/private
Hello from the private route, served by node 2. The gateway accepted your token.
```

## Run it

```bash
cd src/SampleApplication
dotnet run                # proxy on http://localhost:8000
dotnet run -- 8100        # or choose a different proxy port
```

Then, from another terminal:

```bash
curl http://localhost:8000/
curl http://localhost:8000/route1
curl http://localhost:8000/route2
curl http://localhost:8000/route3
curl -X POST -d 'switchboard rocks' http://localhost:8000/echo
curl http://localhost:8000/api/users/42
curl -H 'Authorization: Bearer sample-token' http://localhost:8000/private
```

Press `Ctrl+C` to stop. The daemon writes a local SQLite file (`sampleapplication.db`) in the working
directory for its configuration store, and its log under `./logs/`. It reads and writes no settings file.
