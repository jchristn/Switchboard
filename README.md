<div align="center">
  <img src="https://github.com/jchristn/switchboard/blob/main/assets/icon.png?raw=true" width="140" height="128" alt="Switchboard">

  # Switchboard

  **A reverse proxy, API gateway, and TCP proxy for .NET. Run it as a server, or embed it in your own application.**

  [![NuGet Version](https://img.shields.io/nuget/v/SwitchboardApplicationProxy.svg?style=flat)](https://www.nuget.org/packages/SwitchboardApplicationProxy/) [![NuGet Downloads](https://img.shields.io/nuget/dt/SwitchboardApplicationProxy.svg)](https://www.nuget.org/packages/SwitchboardApplicationProxy/) [![Docker Hub](https://img.shields.io/badge/docker-jchristn77%2Fswitchboard-blue.svg)](https://hub.docker.com/repository/docker/jchristn77/switchboard/general) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
</div>

---

## Overview

Switchboard sits in front of your HTTP and TCP services. It routes each request to a healthy origin, enforces the
endpoint's policies (API keys, JWT, rate limits, CORS, IP filters, retries, caching), relays raw TCP connections
for protocols such as Redis and PostgreSQL, and keeps request history and analytics in its own database, where the
management API and a web dashboard in 14 languages can read them. You can run it as a container or a standalone
server. You can also add the `SwitchboardApplicationProxy` NuGet package and run the same gateway inside your own
.NET process, where your code decides, rewrites, and meters each request, WebSocket message, and TCP session.

It is meant for teams that want one front door for their services without putting together a separate reverse
proxy, API gateway, TCP load balancer, and metrics pipeline. One container with a SQLite file is a complete
deployment: changes made through the API or the dashboard apply without a restart (listeners excepted), and analytics need
no other service. OpenTelemetry export and the bundled Grafana dashboards are optional. For more
than one instance, point them at PostgreSQL, and use Redis or PepperX for shared rate limits and a shared cache.

**Free and open source.** Switchboard is released under the [MIT license](LICENSE.md). There is no paid tier,
no enterprise edition, and no feature held back: everything in this README, including every capability in the
[comparison table](#how-switchboard-compares), the management API, and the dashboard, is included.

---

## Table of Contents

- [Why Switchboard](#why-switchboard)
- [Quick Start](#quick-start)
- [New in v7.4.0](#new-in-v740)
- [New in v7.3.0](#new-in-v730)
- [New in v7.2.2](#new-in-v722)
- [New in v7.2.0](#new-in-v720)
- [New in v7.1.0](#new-in-v710)
- [New in v7.0.1](#new-in-v701)
- [New in v7.0.0](#new-in-v700)
- [Key Features](#key-features)
- [How Switchboard Compares](#how-switchboard-compares)
- [Who is it for?](#who-is-it-for)
- [When to Use Switchboard](#when-to-use-switchboard)
- [What It Does](#what-it-does)
- [What It Doesn't Do](#what-it-doesnt-do)
- [Installation](#installation)
- [Usage Examples](#usage-examples)
  - [Integrated (Library)](#integrated-library)
  - [Embedding](#embedding)
  - [Standalone Server](#standalone-server) ([command line](#command-line))
  - [Docker](#docker)
- [Configuration](#configuration)
  - [Listeners](#listeners)
  - [Graceful shutdown](#graceful-shutdown)
  - [TCP Proxy](#tcp-proxy)
- [Advanced Features](#advanced-features)
  - [Route Patterns and Catch-All Routes](#route-patterns-and-catch-all-routes)
  - [URL Rewriting](#url-rewriting)
  - [Authentication Context Forwarding](#authentication-context-forwarding)
  - [Server-Sent Events](#server-sent-events-sse)
  - [Chunked Transfer Encoding](#chunked-transfer-encoding)
  - [Large Request and Response Bodies](#large-request-and-response-bodies)
  - [WebSocket Proxying](#websocket-proxying)
  - [OpenAPI Documentation](#openapi-documentation)
- [Policies](#policies)
  - [Host Routing and Match Conditions](#host-routing-and-match-conditions)
  - [Header Rules](#header-rules)
  - [Per-Client Rate Limiting](#per-client-rate-limiting)
  - [Trusted Proxies and Forwarded Headers](#trusted-proxies-and-forwarded-headers)
  - [CORS](#cors)
  - [Built-in API Key Authentication](#built-in-api-key-authentication)
  - [JWT Validation](#jwt-validation)
  - [HTTP Basic Authentication](#http-basic-authentication)
  - [Forward Authentication](#forward-authentication)
  - [IP Allow and Deny Lists](#ip-allow-and-deny-lists)
  - [Session Affinity and Pinning](#session-affinity-and-pinning)
  - [Retries and Timeouts](#retries-and-timeouts)
  - [Response Compression](#response-compression)
  - [Maintenance Mode and Error Templates](#maintenance-mode-and-error-templates)
  - [Static Responses and Redirects](#static-responses-and-redirects)
  - [Response Rules](#response-rules)
  - [Request History Redaction](#request-history-redaction)
  - [Origin Health Checks and Connections](#origin-health-checks-and-connections)
  - [HTTP/2, HTTP/3, and mTLS](#http2-http3-and-mtls)
  - [Automatic TLS (ACME / Let's Encrypt)](#automatic-tls-acme--lets-encrypt)
  - [Certificates guide (CERTIFICATES.md)](docs/CERTIFICATES.md)
- [Management API & Dashboard](#management-api--dashboard)
  - [Enabling the Management API](#enabling-the-management-api)
  - [Management Authentication](#management-authentication)
  - [Running the Dashboard](#running-the-dashboard)
  - [Database Configuration](#database-configuration)
  - [Request History](#request-history)
  - [Analytics](#analytics)
- [Observability](#observability)
- [Benchmarks](#benchmarks)
- [Support](#support)
- [Contributing](#contributing)
- [License](#license)
- [Policy Reference](docs/POLICIES.md)
- [Embedding Switchboard](docs/EMBEDDING.md)
- [Response Caching](docs/CACHING.md)
- [Using Redis or PepperX](docs/REDIS_AND_PEPPERX.md)
- [High Availability](docs/HIGH_AVAILABILITY.md)
- [Version History](CHANGELOG.md)

---

<a id="what-is-switchboard"></a>

## Why Switchboard

The server and the Docker image are the library plus a settings file. A deployment can start as a container and
later move into an application that needs its own logic per request, keeping its configuration, database, and
dashboard. With a proxy library alone you would write the routing, health checks, admin API, and dashboard yourself;
Switchboard includes them, and when no setting expresses what you need, a hook can.

| Area | What is built in |
|---|---|
| Gateway and policies | Routing by path pattern (`/users/{id}`, `/api/{*rest}`), host name, and header, query, cookie, method, path, or client IP range conditions combined with All, Any, and Not; API keys (static or scoped credentials), JWT validation (HMAC or JWKS), HTTP Basic, and forward authentication to an external service; per-client rate limits; CORS; IP allow and deny lists; header rules with templates; URL rewriting; static responses and redirects from an endpoint, and response rules that replace, redirect, or forward origin responses by status; maintenance mode and templated error bodies ([POLICIES.md](docs/POLICIES.md)) |
| Traffic and resilience | Round-robin, random, least-connections, power-of-two-choices, weighted, latency-based (EWMA), hash by request key, and first-available balancing, origins discovered from DNS SRV records, and waiting briefly for an origin, with priority tiers, weighted canary, sticky sessions, signed affinity cookies, and pinning rules; active health checks and passive ejection; retries with backoff, jitter, `Retry-After`, and a retry budget; connect, header, and idle timeouts; origin drain; HTTP/1.1, HTTP/2, and HTTP/3 clients, WebSockets, server-sent events, and gRPC ([LOAD_BALANCING.md](docs/LOAD_BALANCING.md)) |
| L4 TCP | TCP listeners and endpoints for Redis, databases, MQTT, or any TCP protocol, with half-close, connection limits, idle and lifetime limits, IP filters, draining, PROXY protocol v2 to origins and from a load balancer in front, SNI capture, and a history row per connection ([TCP Proxy](#tcp-proxy)) |
| Caching and shared state | RFC 9111 response cache per endpoint (revalidation, `Vary`, stale-while-revalidate, stale-if-error, miss coalescing, purge API) in memory, Redis, or PepperX; rate limits and learned affinity (for example `MCP-Session-Id`) shared across instances ([CACHING.md](docs/CACHING.md), [REDIS_AND_PEPPERX.md](docs/REDIS_AND_PEPPERX.md)) |
| Security and TLS | TLS and mTLS per listener; certificates from Let's Encrypt or any ACME service, issued and renewed automatically (HTTP-01 or DNS-01 with wildcard names, and ACME Renewal Information); a certificate per host name chosen by SNI, on-demand TLS for names not known in advance, and a built-in internal CA for `localhost`, internal names, and IP addresses ([CERTIFICATES.md](docs/CERTIFICATES.md)); origin TLS with a private CA, server name, and client certificates; trusted proxies for forwarded headers; secrets masked in API responses ([Automatic TLS](#automatic-tls-acme--lets-encrypt)) |
| Observability and analytics | Analytics per listener, protocol, endpoint, and origin (traffic, latency percentiles, errors, bytes, open connections, slow requests) stored in the configuration database; searchable request history with tags, TCP session history, and management API history; OpenTelemetry metrics, traces, and logs over OTLP, with a Prometheus, Tempo, Loki, and Grafana stack and dashboards in Docker Compose ([ANALYTICS.md](docs/ANALYTICS.md), [Observability](#observability)) |
| Operations and dashboard | Management REST API with an OpenAPI document and Swagger UI; React dashboard in 14 languages (Arabic and Persian right to left) with dark mode, a setup wizard, and an API explorer; configuration in a JSON file and in SQLite or PostgreSQL, with API and dashboard changes applied live; liveness and readiness probes, instance drain, and graceful shutdown; several instances on one database ([DASHBOARD-GUIDE.md](docs/DASHBOARD-GUIDE.md), [HIGH_AVAILABILITY.md](docs/HIGH_AVAILABILITY.md)) |
| Embedding and extensibility | The NuGet package with an explicit lifecycle (`SwitchboardHostOptions`, `StartAsync`, `StopAsync`) and configuration built in code; a decision hook that can allow, deny, answer, or rewrite each request and read small bodies; request body filters that inspect or refuse uploads as they stream; response and server-sent event transforms; WebSocket message interception; TCP session handlers; completion callbacks for metering and audit; origin drain from code ([EMBEDDING.md](docs/EMBEDDING.md)) |

Switchboard has no scripting language, service mesh control plane, or web application firewall.
[What It Doesn't Do](#what-it-doesnt-do) lists the gaps, and
[How Switchboard Compares](#how-switchboard-compares) sets it next to NGINX, Traefik, HAProxy, Envoy, Caddy, Kong,
and YARP feature by feature.

<details>
<summary><strong>📸 Screenshots: a tour of the management dashboard</strong></summary>

<br>

The screenshots show a sample deployment: an online retailer's edge gateway with 13 endpoints, 25 origins (one
of them down), a month of traffic, and real policies (API keys, rate limits, CORS, canary weights, EU pinning,
IP filters, and a maintenance window). Every image is in [`assets/screenshots/`](assets/screenshots/).

**Overview**: origin health, request totals and failures, an Attention list for anything unhealthy, and the
request-activity chart.

![Overview](assets/screenshots/02-overview.png)

**Request history**: success and failure over time, KPIs, server-side filters (method, status ranges such as
`4xx` or `!2xx`, path, endpoint, origin, time range), and a paged table.

![Request history](assets/screenshots/03-request-history.png)

![Request history table](assets/screenshots/04-request-history-table.png)

**Request details**: status, timing, sizes, identifiers, and captured headers, with replay in the API Explorer.

![Request details](assets/screenshots/05-request-details.png)

**Origin servers**: hostname, port, TLS, health with recent check history, and concurrency limits.

![Origin servers](assets/screenshots/07-origins.png)

**API endpoints**: routes, policies, and load balancing per endpoint, and the editor with every policy.

![API endpoints](assets/screenshots/09-endpoints.png)

![Endpoint policies](assets/screenshots/11-endpoint-policies.png)

**Users and credentials**: password sign-in, Set Password and Reset Password, and revealing a credential's
bearer token.

![Users](assets/screenshots/13-users.png)

![Reveal token](assets/screenshots/17-reveal-token.png)

**API Explorer**: an OpenAPI-driven console for the management API with generated cURL and `fetch()` snippets.

![API Explorer](assets/screenshots/20-api-explorer.png)

**Dark mode and 14 languages**

![Endpoints in dark mode](assets/screenshots/22-endpoints-dark.png)

![Overview in Japanese](assets/screenshots/24-overview-japanese.png)

</details>

---

## Quick Start

### Docker Compose: server, dashboard, and Grafana

The `Docker/` folder holds a demo configuration that is ready to run:

```bash
git clone https://github.com/jchristn/switchboard.git
cd switchboard/Docker
docker compose up -d
curl http://localhost:8000/_sb/health
```

Open the dashboard at `http://localhost:3000`, enter the server URL `http://localhost:9000`, and sign in with email
`admin@switchboard` and password `password`. The setup wizard then walks you through your first origin and
endpoint. Grafana is on `http://localhost:3001`. These credentials are public defaults; change them before
exposing Switchboard (see [Docker](#docker)).

### From source: the standalone server

The first start writes a default `sb.json` (gateway listener on
`localhost:8000`, management API on port 9000, SQLite in `sb.db`) next to the binary:

```bash
git clone https://github.com/jchristn/switchboard.git
cd switchboard/src
dotnet build
cd Switchboard.Server/bin/Debug/net10.0
dotnet Switchboard.Server.dll
```

From another terminal, `curl http://localhost:8000/_sb/health` answers `200`. Add origins and endpoints to
`sb.json` (see [Standalone Server](#standalone-server)) or through the management API.

### In your own application: the NuGet package

```bash
dotnet add package SwitchboardApplicationProxy
```

Use version 7.2.2 or later (7.3.1 for request body filters, 7.4.0 for the features in [New in v7.4.0](#new-in-v740)); the 7.2.0 package contains the 7.1.0 assembly.

[Integrated (Library)](#integrated-library) shows a complete program. To see every hook working first, run the
sample gateway from a clone (`cd src/SampleGateway && dotnet run`): it brings its own origins and prints a `curl`,
`websocat`, or `nc` command for each feature.

Gateway traffic uses port 8000 (the HTTP listener); the management API, OpenAPI document, Swagger UI, and
dashboard connection use port 9000. If another program already serves one of these ports, startup stops with
`ListenerPortInUse` naming the port; change `Listeners.Http[0].Port` or `Management.Port` in `sb.json` (see
[Startup errors](docs/V6_TO_V7_MIGRATION.md#startup-errors-and-warnings)).

Upgrading a v6 installation? Read [docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md) first: a v6 `sb.json`
with endpoints needs a `Listeners` section before v7 will start.

---

## New in v7.4.0

Gateway, observability, load balancing, and automatic TLS features. Everything is off by default; nothing needs to
change when upgrading ([MIGRATION.md](docs/MIGRATION.md#upgrading-from-v73x-to-v740)).

- **Forward authentication**: put Authelia, oauth2-proxy, Authentik, or your own service in front of any endpoint for
  single sign-on. Switchboard asks the service before proxying, passes its identity headers to the origin (client
  copies are removed so they cannot be forged), and relays its login redirects ([details](#forward-authentication)).
- **HTTP Basic authentication**: protect staging sites and internal tools with users and PBKDF2-hashed passwords,
  hashed for you by the management API and the dashboard ([details](#http-basic-authentication)).
- **Match expressions**: route on `Any`, `All`, and `Not` groups, for example "header `X-Beta: 1`, or a client in
  `10.0.0.0/8` without the `legacy` cookie", with new method, path, host, and client IP range conditions
  ([details](docs/POLICIES.md#match)).
- **Request history redaction**: delete, hash, mask, or rewrite headers, query values, client addresses, paths, and
  bodies before they are stored, globally or per endpoint; slow requests, client breakdowns, logs, and spans follow
  the same rules ([details](#request-history-redaction)).
- **Prometheus without a Collector**: scrape `/metrics` on the management port, with the metric names the bundled
  Grafana dashboards use ([details](#scraping-switchboard-directly-prometheus)).
- **Hash and first-available load balancing**: keep each tenant, user, or path on the same origin across instances
  with no shared state, moving only the keys of an origin that leaves; or route active-passive in list order. Both
  work on TCP endpoints too ([details](docs/LOAD_BALANCING.md#hash-load-balancing)).
- **DNS SRV discovery and waiting for an origin**: build an origin's instances from SRV records (priority as failover
  tiers, weight as weights, health checked per instance), and hold requests for a few seconds while no origin is
  available instead of failing them with `502` ([details](docs/LOAD_BALANCING.md#origins-discovered-from-dns-srv)).
- **Wildcard certificates with DNS-01**: Cloudflare, Route 53, RFC 2136, a webhook, or your own `IDnsProvider` when
  embedding, with no extra dependencies; and ACME Renewal Information, so certificates renew when the CA suggests and
  are replaced at once when revoked ([details](#automatic-tls-acme--lets-encrypt)).
- **A certificate per host name, on demand**: each name gets its own certificate, chosen by SNI and issued by Let's
  Encrypt or another ACME service (wildcards through DNS-01) or a built-in internal CA; new names can get one during
  their first handshake, gated by an allow-list and an ask URL, which is how SaaS customer domains get HTTPS
  ([guide](docs/CERTIFICATES.md)).
- **Internal CA**: HTTPS for `localhost`, internal names, and IP addresses with no external service, with a
  name-constrained intermediate and a root you download from the dashboard ([guide](docs/CERTIFICATES.md)). Try every
  certificate path locally with `Docker/tls-local`.
- **Static responses and redirects**: serve `robots.txt`, `security.txt`, a `410 Gone` for a retired API, or a
  moved-docs redirect straight from an endpoint, with no origin and with every endpoint policy applied
  ([details](#static-responses-and-redirects)).
- **Response rules**: turn an origin's `404` into a friendly page, hide origin error pages behind Switchboard's error
  template, or fall back to another origin, decided after retries and before any byte reaches the client
  ([details](#response-rules)).
- **`switchboard proxy` and `switchboard validate`**: a working reverse proxy from one command with no settings file,
  and an offline check of `sb.json` for CI with readable or JSON output ([details](#command-line)).

See the [changelog](CHANGELOG.md) for every setting, metric, and validation code.

---

## New in v7.3.0

Request body filters for applications that embed Switchboard. Off until configured; nothing needs to change when
upgrading.

- A decision can put the application's filter between the client and the origin (`Hooks.RequestBodyFilter`,
  `GatewayDecision.RequestBodyFilterMode`, `Callbacks.RequestBodyFilters`). The filter is a `Stream` that wraps the
  request body, so it sees every byte before the origin does: verify a signature over each chunk of an upload, check
  a declared checksum, scan for malware, enforce a limit of your own, or change the bytes on the way.
- A filter can refuse the body part way through (`GatewayRequestBodyRejectedException`). The upstream request is
  aborted, so the origin never receives a complete body, and the client gets the filter's response, over HTTP/1.1,
  HTTP/2, and HTTP/3. Memory stays independent of the body's size.
- Endpoints and decisions that do not ask for a filter run exactly as in v7.2.2.
- v7.3.1 fixes a rejection thrown from the filter delegate itself (not from a read): the client now gets the
  rejection's response instead of `500`.

See [docs/EMBEDDING.md](docs/EMBEDDING.md#request-body-filters) and the [changelog](CHANGELOG.md).

---

## New in v7.2.2

A patch release; nothing needs to change when upgrading.

- Content headers a client sends on a request with no body (`Content-Type`, `Content-Language`,
  `Content-Disposition`, `Content-MD5`) now reach the origin. An object-store copy that replaces an object's
  metadata kept its old content type through v7.2.1. Requests with no content header are unchanged.
- TCP proxy reads and writes that wait for the socket no longer allocate, which matters to TCP session handlers
  with tight allocation budgets.
- The NuGet package is built by `scripts/pack-release.sh`, which checks that the package holds the assembly,
  documentation, and symbols of the version it names. The 7.2.0 package held the 7.1.0 assembly; for the v7.2.0
  features install 7.2.1 or later (7.2.2 recommended).

See the [changelog](CHANGELOG.md).

---

## New in v7.2.0

v7.2.0 is for deployments that run several Switchboard replicas behind a load balancer and for applications that
rewrite bodies as they stream. Everything new is off until configured, and nothing needs to change when upgrading
([upgrade notes](docs/MIGRATION.md#upgrading-from-v71x-to-v720)).

**Several replicas**
- Learned session affinity across replicas on any store: an embedding application passes its own `ISharedStateStore`
  (`SwitchboardHostOptions.SharedStateStore`, or `LearnedAffinityStore` for affinity only), so a stateful session
  (for example an MCP `MCP-Session-Id`) reaches the origin that holds it through any replica
- Explicit behavior when the store fails (`Affinity.LearnedOnStoreFailure`: `Balance`, `LocalFallback`, or
  `Reject503`), when an origin is briefly unavailable on one replica (`LearnedOnOriginUnavailable`: `Keep` leaves
  the route for the others), and fewer store writes (`LearnedRefreshIntervalSeconds`)
- Learned affinity from code (`SwitchboardDaemon.LearnedAffinity`): look up, record, or forget a session's route,
  for applications that end or create sessions themselves
- One drain deadline for an origin (`POST /origins/{id}/drain` body, the dashboard's drain dialog, or
  `SwitchboardOrigins.DrainAsync` with `OriginDrainOptions`) that moves affinity pins, closes TCP sessions, and
  optionally closes WebSockets at the same moment on every instance; `Shutdown.CloseWebSocketsAtDrainTimeout` does
  the same on shutdown
- Origin health checks every 250 ms or more, with a warning when a check's timeout exceeds its interval

**Streaming and inspection (embedding)**
- The response mode chosen when the origin's headers arrive (`ResponseMode = ByContentType`, rules by
  `Content-Type`), so a reply that switches from JSON to server-sent events is rewritten in both cases
- Transforms for streamed bodies one chunk or one line at a time (`Stream`, `Callbacks.TransformChunk`), for example
  newline-delimited JSON; event and chunk transforms can add items (`EmitBefore`, `EmitAfter`) and are told when the
  stream ends (`NotifyStreamEnd`)
- Decision and transform delegates registered per handler key (`Callbacks.DecisionHandlers`, `ResponseTransforms`,
  `EventTransforms`, `ChunkTransforms`)
- Inspection limits up to 256 MiB for request bodies, buffered responses, and WebSocket messages, with a memory
  budget across all of them (`HookBuffers.MaxTotalBytes`), and buffering of bodies sent without a `Content-Length`
- Opt-in preservation of `.` and `..` path segments for origins that treat the path as an opaque key
  (`PreservePathDotSegments`, for object stores)

The [change log](CHANGELOG.md#changes-in-v720) lists every addition.

## New in v7.1.0

v7.1.0 is for applications that run Switchboard in their own process: they can now put their own code at each
step of a request, a WebSocket conversation, and a TCP session. A configuration that
assigns no hook behaves as it did in v7.0.x, apart from the `HEAD` fix below, and nothing needs to change when
upgrading ([upgrade notes](docs/MIGRATION.md#upgrading-from-v70x-to-v710)). [docs/EMBEDDING.md](docs/EMBEDDING.md)
documents all of it.

**Hooks**
- A decision hook (`Callbacks.DecideRequest`, named in an endpoint's `Hooks` policy) sees each request after
  authentication and can let it through, refuse it, answer it with any status and body, or rewrite its path, query,
  and headers. It can also set an identity for rate limits and affinity, and tag the request in history. With
  `Hooks.DecisionBodyLimitBytes` it reads and can replace request bodies up to a bounded size; larger bodies keep
  streaming
- Response transforms (`ResponseMode`, `Callbacks.TransformResponse`): change the status, headers, or body of the
  origin's response, or each server-sent event (`Callbacks.TransformEvent`), before it reaches the client
- WebSocket message interception (`Hooks.WebSocketInterceptor`): forward, replace, drop, answer, or close on each
  message in either direction
- TCP session handlers (a TCP endpoint's `Handler`): the application owns the connection, for example to answer a
  login itself, and dials origins and relays with `TcpRelay.PumpAsync`
- Completion callbacks (`Callbacks.RequestCompleted`, `Callbacks.TcpSessionCompleted`): one summary per request and
  per TCP session, delivered off the request path, for metering and audit

**Embedding**
- An explicit lifecycle: `new SwitchboardDaemon(settings, SwitchboardHostOptions)` with `AutoStart = false`, then
  `StartAsync` and `StopAsync`, so callbacks are in place before the first connection. Options turn off the default
  administrator and every settings file read and write
- Configuration in code: `ApplyConfigurationAsync` validates and swaps origins, endpoints, and TCP endpoints in
  one step, and `"Filename": ":memory:"` keeps the database in memory for the life of the daemon
- Origin status and drain from code (`SwitchboardDaemon.Origins`), the same operations as the management API
- `src/SampleGateway`, a runnable multi-tenant gateway that uses every hook, and a rewritten
  [embedding guide](docs/EMBEDDING.md) whose code is checked against the sample in CI

**TCP and operations**
- Inbound PROXY protocol v2 on TCP listeners (`AcceptProxyProtocol`, `TrustedProxies`): behind an L4 load
  balancer, IP filters, session history, and analytics see the real client
  ([Behind a load balancer](#behind-a-load-balancer-inbound-proxy-protocol))
- Hook metrics (`switchboard_hook_invocations_total`, `switchboard_hook_duration_seconds`,
  `switchboard_hook_errors_total`) with spans and Grafana panels; request history tags in the API and dashboard
- With no hook assigned, benchmarks found no measurable difference from v7.0.1, and the CI
  benchmark gate runs its routing and integrity probes through an embedded daemon with no hook assigned. Each hook's
  measured cost is in [EMBEDDING.md](docs/EMBEDDING.md#performance)

**Fixes**
- A proxied `HEAD` now carries the origin's `Content-Length` instead of `0`, over HTTP/1.1, HTTP/2, and HTTP/3
- Health checks stop with the daemon, and other fixes listed in the [change log](CHANGELOG.md#changes-in-v710)

## New in v7.0.1

v7.0.1 is a fix release; nothing to change when upgrading from v7.0.0
([upgrade notes](docs/MIGRATION.md#upgrading-from-v700-to-v701)):

- The first start no longer prints the default administrator's password and bearer token to standard output. One
  log warning names the account instead.
- For embedding applications, assigning a new `SwitchboardDaemon.Callbacks` after construction now takes effect.

## New in v7.0.0

v7.0.0 is a major release with breaking changes. Read
[docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md) before upgrading: a v6 `sb.json` with endpoints needs a
`Listeners` section before v7 will start, and the management API moves to its own port (9000 by default). The
[change log](CHANGELOG.md#breaking-changes-in-v700) lists every change, breaking changes first.

**Listeners and protocols**
- Any number of HTTP listeners (`Listeners.Http`), each with its own address, port, TLS, mTLS, and HTTP/2 or
  HTTP/3 settings; endpoints name the listeners they serve ([Listeners](#listeners))
- The management API, OpenAPI document, and Swagger UI on a listener of their own (`Management.Port`)
- A TCP (Layer 4) proxy: TCP listeners and TCP endpoints with half-close, connection limits, IP filters,
  draining, and PROXY protocol v2 to origins ([TCP Proxy](#tcp-proxy))
- Keep-alive on by default for HTTP listeners

**Origins and load balancing**
- Origin `Type` (`Http` or `Tcp`), and `HealthFrom`, so related origins share one health and drain state
- Origin draining through the management API; requests pinned by affinity keep reaching a draining origin
  until `Affinity.DrainTimeoutMs`
- Origins expanded from DNS: one instance per A and AAAA address, each with its own health checks and drain state
- Telemetry labels per origin, and passive ejection that ends early once active health checks pass

**Shared state and affinity**
- A shared state store (`SharedState`: `Memory`, `Redis`, or [PepperX](https://github.com/jchristn/pepperx) over RESP); see [Using Redis or PepperX](docs/REDIS_AND_PEPPERX.md)
- Rate limits shared across Switchboard instances (`RateLimit.Scope` `Shared`)
- Affinity learned from a response header such as `MCP-Session-Id` (`Affinity.LearnFromResponseHeader`)

**Operations**
- Readiness (`/_sb/ready`), instance drain, and graceful shutdown ([Graceful shutdown](#graceful-shutdown))
- Built-in analytics for every listener, protocol, endpoint, and origin, stored in the configured database,
  with an Analytics page in the dashboard ([Analytics](#analytics))
- A history of TCP connections and of management API calls
- `PreserveHost` to send the client's `Host` to the origin, and request history sampling per endpoint or listener
- Grafana dashboards organized by protocol (HTTP, TCP, and shared)

v6.0.0 added endpoint policies: host and header routing, built-in API keys and JWT validation, IP filters,
trusted proxies, CORS, header rules, per-client rate limits, signed affinity cookies and pinning, retries and
timeouts, response caching, and automatic TLS. They are summarized under [Policies](#policies) and documented
field by field in **[POLICIES.md](docs/POLICIES.md)**. v6.0.1 fixed large request and response bodies (see
[Large Request and Response Bodies](#large-request-and-response-bodies)).

---

## Key Features

- ✅ **Intelligent Load Balancing**: Round-robin, random, least-connections, power-of-two-choices, weighted, latency-based (EWMA), hash by any request key (weighted rendezvous), and first-available, with origins discovered from DNS SRV records, holding requests briefly until an origin is available, priority tiers, stable sticky sessions (rendezvous hashing), signed affinity cookies, pinning rules, slow start, passive ejection, retries/failover with backoff and budgets, and weighted canary ([details](docs/LOAD_BALANCING.md))
- ✅ **Observability**: OpenTelemetry metrics + traces over OTLP, a native Prometheus scrape endpoint, and a bundled Prometheus/Tempo/Loki/Grafana stack ([details](#observability))
- ✅ **Automatic Health Checks**: Continuous monitoring with configurable thresholds, expected status codes, body match, custom headers, `Host`, and port
- ✅ **Response Caching**: RFC 9111 caching per endpoint with revalidation, `Vary`, stale serving, miss coalescing, and a purge API, in memory, Redis, or PepperX ([details](docs/CACHING.md))
- ✅ **Rate Limiting**: Per-client token buckets (by IP, header, identity, and more), limits shared across instances through Redis or [PepperX](https://github.com/jchristn/pepperx) ([setup](docs/REDIS_AND_PEPPERX.md)), and per-origin concurrency limits
- ✅ **Listeners**: Any number of HTTP listeners, each with its own port, TLS, and protocols, and a separate management listener ([details](#listeners))
- ✅ **TCP Proxy**: Layer 4 relay with half-close, connection limits, IP filters, draining, and PROXY protocol v2 to origins and from a load balancer in front ([details](#tcp-proxy))
- ✅ **Analytics**: Traffic, latency, errors, and connections per listener, endpoint, and origin, stored in the database ([details](docs/ANALYTICS.md))
- ✅ **Authentication**: Built-in API keys, JWT validation (HMAC or JWKS), HTTP Basic, and forward authentication to an external service (Authelia, oauth2-proxy, Authentik), or callback-based auth/authz, with context forwarding
- ✅ **Access Control**: Per-endpoint IP allow and deny lists, trusted proxies, and configurable CORS
- ✅ **URL Rewriting**: Transform URLs before proxying to backends
- ✅ **Protocol Support**: HTTP/1.1, HTTP/2, and HTTP/3 clients, WebSockets, chunked transfer encoding, server-sent events
- ✅ **Smart Routing**: Parameterized URLs (`/users/{id}`), catch-all routes (`/api/{*rest}`), host names, and header/query/cookie/method/path/client IP conditions combined with All, Any, and Not ([details](#route-patterns-and-catch-all-routes))
- ✅ **Header Management**: Add, set, and remove request and response headers with template variables; forwarded headers; blocked headers
- ✅ **Maintenance and Error Pages**: Per-endpoint maintenance mode and templated error bodies ([details](docs/POLICIES.md))
- ✅ **Logging**: Built-in syslog integration with multiple severity levels
- ✅ **Docker Ready**: Server and Dashboard available on Docker Hub ([switchboard](https://hub.docker.com/r/jchristn77/switchboard), [switchboard-ui](https://hub.docker.com/r/jchristn77/switchboard-ui))
- ✅ **Embeddable**: Integrate directly into your application via NuGet, with a request decision hook for custom authentication, policy engines, and multi-tenant routing, response and server-sent event transforms, streaming request body filters that can verify or refuse an upload part way through, WebSocket message interception for per-message authorization and rewriting, TCP session handlers, and completion callbacks with one summary per request and TCP session for metering and audit ([details](docs/EMBEDDING.md))
- ✅ **OpenAPI Support**: Auto-generate OpenAPI 3.0.3 docs with Swagger UI
- ✅ **Management API**: RESTful API for runtime configuration changes
- ✅ **Web Dashboard**: React-based UI for configuration and monitoring
- ✅ **Database Backend**: Store config in SQLite (the default) or PostgreSQL
- ✅ **Request History**: Track and analyze requests with searchable history and redaction rules, plus TCP session and management API history

---

## How Switchboard Compares

Switchboard is free and open source (MIT) with no paid edition, so every ✅ in its column is available to
everyone. The other columns describe the free, open-source edition of each product; where a capability needs
a commercial edition, a third-party module, or custom code, it is marked ⚠️ and footnoted.

✅ built in · ⚠️ partial, via configuration scripting, a plugin or third-party module, custom code, or a paid edition · ❌ not available

| Capability | Switchboard | NGINX (OSS) | Traefik (OSS) | HAProxy | Envoy | Caddy | Kong Gateway OSS 3.9 [14] | YARP |
|---|---|---|---|---|---|---|---|---|
| Reverse proxy with multiple load-balancing modes | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Active health checks | ✅ | ⚠️ [1] | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Passive health checks / outlier ejection | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Sticky sessions with cookie affinity | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Explicit pinning rules (key to origin, with fallback) | ✅ | ✅ | ⚠️ [3] | ✅ | ⚠️ [3] | ⚠️ [3] | ⚠️ [3] | ⚠️ [3] |
| Host, header, and query routing | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Cookie routing conditions | ✅ | ✅ | ⚠️ [4] | ✅ | ✅ | ⚠️ [4] | ⚠️ [4] | ⚠️ [4] |
| Per-client rate limiting | ✅ [5] | ✅ | ✅ | ✅ | ✅ | ⚠️ [6] | ✅ | ✅ [7] |
| API key authentication | ✅ | ⚠️ [8] | ⚠️ [9] | ⚠️ [8] | ✅ [24] | ⚠️ [8] | ✅ | ⚠️ [7] |
| JWT validation | ✅ | ⚠️ [1] | ⚠️ [9] | ✅ | ✅ | ⚠️ [6] | ✅ | ✅ [7] |
| Forward authentication to an external service | ✅ | ✅ | ✅ | ⚠️ [8] | ✅ | ✅ | ⚠️ [8] | ⚠️ [7] |
| IP allow and deny lists | ✅ | ✅ | ⚠️ [10] | ✅ | ✅ | ✅ | ✅ | ⚠️ [7] |
| CORS policies | ✅ | ⚠️ [8] | ✅ | ⚠️ [8] | ✅ | ⚠️ [8] | ✅ | ✅ [7] |
| Request and response header rewriting | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Retries with backoff and retry budgets | ✅ | ⚠️ [11] | ⚠️ [11] | ⚠️ [11] | ✅ | ⚠️ [11] | ⚠️ [11] | ⚠️ [12] |
| Separate connect, header, and idle timeouts | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| WebSockets | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| SSE and chunked streaming | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| HTTP/2 to clients | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| HTTP/3 to clients | ✅ [13] | ✅ | ✅ | ✅ | ✅ | ✅ | ❌ | ✅ |
| mTLS (client certificates) on the listener | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ [15] | ✅ |
| OpenTelemetry metrics and traces | ✅ | ⚠️ [16] | ✅ | ⚠️ [16] | ✅ | ⚠️ [16] | ⚠️ [16] | ⚠️ [7] |
| Built-in management REST API (read and write) | ✅ | ⚠️ [1] [2] | ⚠️ [17] | ⚠️ [18] | ⚠️ [19] | ✅ | ✅ | ❌ |
| Built-in web dashboard | ✅ | ⚠️ [1] | ⚠️ [17] | ⚠️ [20] | ❌ | ❌ | ✅ | ❌ |
| Database-backed configuration with hot reload | ✅ | ❌ | ⚠️ [21] | ❌ | ⚠️ [19] | ❌ | ✅ | ⚠️ [12] |
| Searchable request history | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ | ❌ | ❌ |
| OpenAPI document and Swagger UI for proxied routes | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ | ⚠️ [22] | ⚠️ [12] |
| Embeddable as a .NET library (NuGet) | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ | ❌ | ✅ |
| Official Docker images | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ [23] |
| TCP (Layer 4) proxying | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ [6] | ✅ | ❌ |

1. Active health checks, JWT validation, the read-write `api` module, and the live dashboard are NGINX Plus
   (commercial) features. `sticky` (cookie, route, learn) moved to NGINX OSS in 1.29.6.
2. NGINX OSS 1.31.5+ has an opt-in, build-time control API (`--with-control-api`) that can print and
   reload the configuration; it does not manage upstreams or servers the way the Plus API does.
3. Achievable by routing a header or path value to a dedicated upstream or service with route rules, without
   a key-to-origin table that falls back to the pool when the target is down. (NGINX `sticky route` with a
   `map` and HAProxy `use-server` with a map do provide this.)
4. No dedicated cookie matcher; match the `Cookie` header with a regular expression or expression rule.
5. Enforced per Switchboard instance by default. With `RateLimit.Scope` `Shared` and a Redis or PepperX
   shared state store, one limit holds across instances.
6. Available through a third-party Caddy module, not in the standard build.
7. YARP is a library: these come from ASP.NET Core middleware (rate limiting, JWT bearer, CORS) or code you
   write (API keys, IP filtering) in the host application.
8. Possible with configuration logic (maps, ACLs, `add_header`, Lua, `njs`, or an external auth service),
   not a dedicated feature.
9. Available through Traefik plugins, forward authentication to an external service, or Traefik's
   commercial products.
10. Traefik OSS has an IP allow list middleware; denying addresses needs a negated `ClientIP` router rule
    or a plugin, as there is no dedicated deny list middleware.
11. Retry counts and conditions are configurable, but there is no retry budget. Traefik's retry middleware
    does support exponential backoff with jitter; most of the others have no backoff with jitter.
12. Possible in code in the host application (for example Polly for retries, a custom configuration
    provider, ASP.NET Core OpenAPI).
13. Through Watson's listener settings (`Listeners.Http[].Protocols.EnableHttp3`); requires QUIC support from the
    .NET runtime: libmsquic on Linux (included in the Docker image) or Windows 11 and Server 2022. Not
    available on macOS.
14. Kong stopped publishing open-source Gateway releases after 3.9.x (latest 3.9.5); 3.10 and later are
    Enterprise only. This column describes Kong Gateway OSS 3.9.
15. Client-certificate authentication is a Kong Enterprise plugin (`mtls-auth`); listener TLS settings can
    be set through custom NGINX configuration.
16. Through an OpenTelemetry module, plugin, or separately compiled filter (HAProxy 3.4+ with the
    haproxy-opentelemetry library), not the default build; metrics are commonly exported in Prometheus
    format rather than OTLP.
17. Traefik's API and dashboard are read-only; configuration comes from providers.
18. The Runtime API changes some state (servers, weights, maps); full configuration management uses the
    separately installed Data Plane API.
19. Envoy's admin interface is for inspection; dynamic configuration comes from an xDS control plane you run.
20. A statistics page, not a configuration UI.
21. Through key-value store providers (Consul, etcd, Redis, ZooKeeper).
22. API specifications and developer portals are Kong Konnect or Enterprise features.
23. Microsoft publishes YARP as a NuGet package and a preview-tagged container image
    (`mcr.microsoft.com/dotnet/nightly/yarp`); there is no stable image, so most deployments build their own.
24. Envoy's `api_key_auth` HTTP filter (keys from a header, query parameter, or cookie) is marked alpha.

This table reflects the publicly documented capabilities of each project as of late 2026 and is meant as a
starting point. Check each project's documentation for your version. Switchboard's own column lists only
what ships in v7.4.0; see [What It Doesn't Do](#what-it-doesnt-do) for its gaps.

---

## Who is it for?

Switchboard is a good fit for:

- Teams running several HTTP, gRPC, or TCP services that want routing, authentication, rate limits, and health
  checks at one front door, configured through a dashboard or an API instead of a configuration language
- .NET developers building a gateway into a product, such as a multi-tenant SaaS front end, a metering layer, or
  a protocol-aware TCP proxy, who want their own code to decide each request while Switchboard does the proxying
- Operators of stateful backends (Redis, PostgreSQL, MQTT) that need TCP load balancing, draining, and PROXY
  protocol next to their HTTP APIs
- Small teams that want request history and analytics from the gateway itself, without running a metrics stack

---

## When to Use Switchboard

**Perfect for:**

- Routing requests to multiple backend microservices
- Load balancing across identical service instances
- Centralizing authentication and authorization
- Implementing API versioning with URL rewrites
- Protecting backends from overload with rate limiting
- Building high-availability systems with automatic failover
- Proxying server-sent events, chunked responses, or WebSockets
- Fronting a service that exposes several HTTP and raw TCP ports, such as a database or cache cluster
- Issuing and validating API keys or JWTs at the edge
- Embedding a gateway directly into your .NET application

**Not ideal for:**

- Simple single-backend scenarios (use a direct connection)
- Plugin-driven or scriptable gateways (use Kong, Envoy, or NGINX)
- UDP load balancing (use a Layer 4 load balancer such as HAProxy, NGINX, or a cloud load balancer)

---

## What It Does

Switchboard provides:

1. **Request Routing**: Match incoming requests to API endpoints by URL pattern, host name, and header, query, cookie, method, path, or client IP range conditions, combined with All, Any, and Not
2. **Load Balancing**: Distribute traffic across origin servers with round-robin, random, least-connections, power-of-two-choices, weighted, latency-based, hash, or first-available selection, origins discovered from DNS SRV records, plus priority tiers, sticky sessions, affinity cookies, learned affinity, pinning rules, and weighted canary (see [LOAD_BALANCING.md](docs/LOAD_BALANCING.md))
3. **Health Monitoring**: Actively probe origins, passively eject misbehaving ones, drain origins through the API, and expand an origin's host name into one instance per DNS address
4. **Rate Limiting**: Token-bucket limits per client, sliding-window limits shared across instances, and concurrency limits per origin
5. **Authentication**: Validate API keys, JWTs, and HTTP Basic credentials, delegate to an external service (forward authentication), or invoke custom callbacks for auth/authz decisions
6. **Access Control**: Allow or deny client IP ranges, answer CORS preflights, and identify clients behind trusted proxies
7. **Header Rewriting**: Add, set, and remove request and response headers; forward auth context and JWT claims
8. **URL Transformation**: Rewrite URLs before forwarding to backends
9. **Error Handling and Static Responses**: Structured JSON errors by default, replaceable with templates; per-endpoint maintenance mode; endpoints that answer with a fixed response or a redirect; response rules that replace an origin's error responses
10. **Protocol Handling**: HTTP/1.1, HTTP/2, and HTTP/3 clients, WebSockets, chunked transfer encoding, server-sent events, and raw TCP relayed from TCP listeners
11. **Retries and Timeouts**: Retry idempotent requests with backoff, jitter, `Retry-After`, and a retry budget; separate connect, header, and idle timeouts
12. **Response Compression**: Brotli, gzip, or deflate for clients that accept it, including streamed responses
13. **Logging and Telemetry**: Request history (with redaction), TCP session history, built-in analytics, syslog logging, OpenTelemetry metrics and traces, and a Prometheus scrape endpoint
14. **TLS Certificates**: Let's Encrypt or any ACME service (HTTP-01, or DNS-01 for wildcards), a certificate per host name chosen by SNI, on-demand TLS, and a built-in internal CA (see [CERTIFICATES.md](docs/CERTIFICATES.md))
15. **Extensibility**: When embedded, runs the application's own code at each hook point: request decisions, request body filters, response and event transforms, WebSocket messages, TCP sessions, and completion summaries (see [EMBEDDING.md](docs/EMBEDDING.md))

---

## What It Doesn't Do

Switchboard is **intentionally lightweight**. As of v7.4.0 it does not include:

- ❌ gRPC-Web (gRPC itself is proxied, including client-streaming and bidirectional calls; see [POLICIES.md](docs/POLICIES.md#grpc-proxying))
- ❌ Body transformation from the settings file: the standalone server passes origin bodies through unchanged (headers and URLs can be rewritten; response rules can replace a whole response by status and headers, and endpoints can answer with a fixed body). An application that embeds Switchboard can rewrite or filter request bodies (also while they stream), responses, server-sent events, and streamed bodies chunk by chunk or line by line in code ([EMBEDDING.md](docs/EMBEDDING.md#response-transforms))
- ❌ Traffic mirroring or shadowing
- ❌ OCSP stapling (certificate contexts are built offline; automatic TLS handles revocation through ACME Renewal Information)
- ❌ An ACME directory for other servers: the internal CA issues certificates for Switchboard's own listeners only
- ❌ Service discovery through Consul or the Kubernetes API: origins are configured explicitly. An origin can expand its host name into one instance per A or AAAA address (`Connection.ExpandAddresses`) or discover its instances from DNS SRV records (`Connection.Srv`)
- ❌ A web application firewall or bot detection (an embedding application's decision hook can read request bodies up to 256 MiB and refuse requests, but no rules ship with Switchboard)
- ❌ A plugin or scripting system (extend Switchboard in .NET code when embedding it; see [EMBEDDING.md](docs/EMBEDDING.md))
- ❌ OAuth flows or token issuance (Switchboard validates JWTs and can delegate sign-in to an identity proxy through forward authentication; it does not issue tokens)
- ❌ GraphQL federation or service mesh control planes
- ❌ UDP proxying (TCP is proxied; see [TCP Proxy](#tcp-proxy)), and TLS termination or SNI routing on TCP listeners (TCP bytes are relayed unchanged)

For these, pair Switchboard with specialized tools or use a full-featured gateway.

---

## Installation

### NuGet Package

Install the `SwitchboardApplicationProxy` package from NuGet:

```bash
dotnet add package SwitchboardApplicationProxy
```

Or via Package Manager Console:

```powershell
Install-Package SwitchboardApplicationProxy
```

### Docker Images

Pull from Docker Hub:

```bash
# Switchboard Server
docker pull jchristn77/switchboard:v7.4.0

# Switchboard Dashboard (Web UI)
docker pull jchristn77/switchboard-ui:v7.4.0
```

Docker images:
- **Server**: [jchristn77/switchboard](https://hub.docker.com/r/jchristn77/switchboard)
- **Dashboard**: [jchristn77/switchboard-ui](https://hub.docker.com/r/jchristn77/switchboard-ui)

### Build from Source

```bash
git clone https://github.com/jchristn/switchboard.git
cd switchboard/src
dotnet build
```

### AOT support

**Not supported.** Switchboard runs on the regular .NET runtime (JIT) only, and there is no `Test.Aot` project.

A trial `dotnet publish src/Switchboard.Server -f net10.0 -r osx-arm64 -p:PublishAot=true` (December 2026,
v6.0.1 code) produced a native binary with 181 trim and AOT warnings (most call sites are reported twice, by
the analyzer and by the ILC compiler), and that binary exits on its first
JSON write with "Reflection-based serialization has been disabled for this application". The reasons:

- Settings, API models, policies, the ACME store, cached responses, and request history are serialized with
  reflection-based `System.Text.Json` (directly and through `SerializationHelper`), with no
  `JsonSerializerContext` source generation. These calls account for nearly all of the IL2026 and IL3050
  warnings, and `SerializationHelper` itself reports trim and AOT warnings (IL2104, IL3053).
- `JsonStringEnumConverter` is used without a type argument, which needs runtime code generation.
- `GatewayService` reads Watson's private request body field (`_DataAsBytes`) and the internal
  `ContentLengthStream.InnerStream` property by reflection, and `PolicySchemaBuilder` builds the policy
  schema by reflecting over policy types (IL2070, IL2075). The trimmer removes members that only
  reflection reaches.

Npgsql, Microsoft.Data.Sqlite, StackExchange.Redis, OpenTelemetry, and Watson reported no warnings in this
trial, so the work to support AOT is mostly in Switchboard's own serialization code.

---

## Usage Examples

### Integrated (Library)

Embed Switchboard directly into your .NET application:

```csharp
using Switchboard.Core;
using Switchboard.Core.Settings;

// Initialize settings
SwitchboardSettings settings = new SwitchboardSettings();

// Gateway listener: proxied traffic on port 8000. Without one, a daemon with endpoints refuses to start.
settings.Listeners.Http.Add(new HttpListenerSettings("default", "localhost", 8000));

// Add API endpoint with parameterized URLs
settings.Endpoints.Add(new ApiEndpoint
{
    Identifier = "user-api",
    Name = "User Management API",
    LoadBalancing = LoadBalancingMode.RoundRobin,

    // Public routes (no authentication)
    Unauthenticated = new ApiEndpointGroup
    {
        ParameterizedUrls = new Dictionary<string, List<string>>
        {
            { "GET", new List<string> { "/health", "/status" } }
        }
    },

    // Protected routes (require authentication)
    Authenticated = new ApiEndpointGroup
    {
        ParameterizedUrls = new Dictionary<string, List<string>>
        {
            { "GET", new List<string> { "/users", "/users/{userId}" } },
            { "POST", new List<string> { "/users" } },
            { "PUT", new List<string> { "/users/{userId}" } },
            { "DELETE", new List<string> { "/users/{userId}" } }
        }
    },

    // URL rewriting (e.g., API versioning)
    RewriteUrls = new Dictionary<string, Dictionary<string, string>>
    {
        {
            "GET", new Dictionary<string, string>
            {
                { "/users/{userId}", "/api/v2/users/{userId}" }
            }
        }
    },

    // Associate with origin servers
    OriginServers = new List<string> { "backend-1", "backend-2" }
});

// Add origin servers
settings.Origins.Add(new OriginServer
{
    Identifier = "backend-1",
    Name = "Backend Server 1",
    Hostname = "api1.example.com",
    Port = 443,
    Ssl = true,
    HealthCheckUrl = "/health",
    MaxParallelRequests = 20,
    RateLimitRequestsThreshold = 50
});

settings.Origins.Add(new OriginServer
{
    Identifier = "backend-2",
    Name = "Backend Server 2",
    Hostname = "api2.example.com",
    Port = 443,
    Ssl = true,
    HealthCheckUrl = "/health",
    MaxParallelRequests = 20,
    RateLimitRequestsThreshold = 50
});

// This application keeps its configuration in code and needs no management API, so it asks for no default
// administrator and no settings file, and builds the daemon without starting it.
settings.Management.Enable = false;
SwitchboardHostOptions options = new SwitchboardHostOptions
{
    AutoStart = false,        // nothing listens until StartAsync
    SeedDefaultAdmin = false, // no admin/password user and no sbadmin token in the database
    SettingsFilePath = null   // no sb.json is read or written
};

using (SwitchboardDaemon sb = new SwitchboardDaemon(settings, options))
{
    // Define authentication callback before the first request can arrive
    sb.Callbacks.AuthenticateAndAuthorize = async (ctx) =>
    {
        // Custom authentication logic (e.g., JWT validation)
        string authHeader = ctx.Request.Headers.Get("Authorization");

        if (string.IsNullOrEmpty(authHeader))
        {
            return new AuthContext
            {
                Authentication = new AuthenticationContext { Result = AuthenticationResultEnum.NotFound },
                Authorization = new AuthorizationContext { Result = AuthorizationResultEnum.Denied }
            };
        }

        // Validate token (example)
        bool isValid = ValidateToken(authHeader);

        return new AuthContext
        {
            Authentication = new AuthenticationContext
            {
                Result = isValid ? AuthenticationResultEnum.Success : AuthenticationResultEnum.InvalidCredentials,
                Metadata = new { UserId = "12345" }
            },
            Authorization = new AuthorizationContext
            {
                Result = isValid ? AuthorizationResultEnum.Success : AuthorizationResultEnum.Denied,
                Metadata = new { Role = "Admin" }
            }
        };
    };

    await sb.StartAsync();
    Console.WriteLine("Switchboard is running on http://localhost:8000");
    Console.ReadLine();
    await sb.StopAsync();
}
```

`new SwitchboardDaemon(settings)` still works and still starts everything in the constructor, exactly as in
v7.0.x. The options constructor exists for applications that need their callbacks in place before the first
connection, or that must not inherit the default administrator or have a `sb.json` written next to them.
[docs/EMBEDDING.md](docs/EMBEDDING.md) covers the lifecycle, every host option, and the checklist an embedding
application should go through before it ships.

### Embedding

[docs/EMBEDDING.md](docs/EMBEDDING.md) is the guide for applications that run Switchboard in their own process:
the lifecycle and host options, configuration built in code, the order of the request pipeline and every hook
point in it, each hook's failure behavior, and a security checklist. Its examples come from
[src/SampleGateway](src/SampleGateway), a multi-tenant gateway that uses every hook and starts with one command
(`cd src/SampleGateway && dotnet run`). It brings its own HTTP, WebSocket, and TCP origins, and prints a `curl`,
`websocat`, or `nc` command for each feature.

An embedding application can decide each request itself. Name a handler in an endpoint's `Hooks` policy
(`"Hooks": { "DecisionHandler": "tenant-gate" }`) and assign `sb.Callbacks.DecideRequest` before `StartAsync`. The
hook can answer the request on the spot with any status, or let it through with a rewritten path, query, and
headers, an identity for rate limits and affinity, and tags for request history:

```csharp
sb.Callbacks.DecideRequest = (ctx, token) =>
{
    if (ctx.Headers.Get("x-tenant") == "suspended")
        return Task.FromResult(GatewayDecision.Respond(403, "application/json", "{\"error\":\"tenant suspended\"}"));

    GatewayDecision decision = GatewayDecision.Continue();
    decision.RewritePath = "/v1.0/projects/p-0abc123def456";
    decision.Identity = "tenant-acme";
    decision.AddHistoryTag("tenant", "acme");
    return Task.FromResult(decision);
};
```

An endpoint can also let the hook read small request bodies, such as JSON-RPC calls, and rewrite them, with
`Hooks.DecisionBodyLimitBytes`; larger bodies keep streaming. A decision can also ask to see the origin's response
on its way back (`ResponseMode`) and rewrite its headers, its body, or each server-sent event with
`Callbacks.TransformResponse` and `Callbacks.TransformEvent`. [docs/EMBEDDING.md](docs/EMBEDDING.md) covers the
callbacks in full, including request bodies, response transforms, timeouts, and how failures are answered.
Since v7.3.0 a decision can also run a request body filter (`Callbacks.RequestBodyFilters`) over an upload as it
streams to the origin, and refuse it part way through.
WebSocket connections can be intercepted message by message (`Hooks.WebSocketInterceptor`), a TCP endpoint can hand
each connection to the application's own session handler (`Handler`), and `Callbacks.RequestCompleted` and
`Callbacks.TcpSessionCompleted` report how each request and connection ended, for metering and audit.

### Standalone Server

Run Switchboard as an independent server using a configuration file:

#### 1. Create `sb.json` configuration:

```json
{
  "Logging": {
    "Servers": [],
    "LogDirectory": "./logs/",
    "LogFilename": "switchboard.log",
    "ConsoleLogging": true,
    "MinimumSeverity": 1
  },
  "Endpoints": [
    {
      "Identifier": "my-api",
      "Name": "My API",
      "LoadBalancing": "RoundRobin",
      "Unauthenticated": {
        "ParameterizedUrls": {
          "GET": ["/health", "/status"]
        }
      },
      "Authenticated": {
        "ParameterizedUrls": {
          "GET": ["/users", "/users/{id}"],
          "POST": ["/users"],
          "PUT": ["/users/{id}"],
          "DELETE": ["/users/{id}"]
        }
      },
      "OriginServers": ["backend-1", "backend-2"]
    }
  ],
  "Origins": [
    {
      "Identifier": "backend-1",
      "Name": "Backend 1",
      "Hostname": "localhost",
      "Port": 8001,
      "Ssl": false,
      "HealthCheckIntervalMs": 10000,
      "HealthyThreshold": 2,
      "UnhealthyThreshold": 2,
      "MaxParallelRequests": 10,
      "RateLimitRequestsThreshold": 30
    },
    {
      "Identifier": "backend-2",
      "Name": "Backend 2",
      "Hostname": "localhost",
      "Port": 8002,
      "Ssl": false,
      "HealthCheckIntervalMs": 10000,
      "HealthyThreshold": 2,
      "UnhealthyThreshold": 2,
      "MaxParallelRequests": 10,
      "RateLimitRequestsThreshold": 30
    }
  ],
  "Listeners": {
    "Http": [
      { "Id": "default", "Hostname": "localhost", "Port": 8000 }
    ]
  },
  "Management": {
    "Hostname": "localhost",
    "Port": 9000
  }
}
```

Gateway traffic is served on the HTTP listeners in `Listeners.Http`; the management API is served on its own
port (`Management.Port`, default 9000). See [Listeners](#listeners).

#### 2. Start the server:

```bash
dotnet Switchboard.Server.dll

            _ _      _    _                      _
  ____ __ _(_) |_ __| |_ | |__  ___  __ _ _ _ __| |
 (_-< V  V / |  _/ _| ' \| '_ \/ _ \/ _` | '_/ _` |
 /__/\_/\_/|_|\__\__|_||_|_.__/\___/\__,_|_| \__,_|

Switchboard Server v7.4.0

Loading from settings file ./sb.json
[INFO] listener 'default' started on http://localhost:8000/
[INFO] Switchboard Server started
```

#### 3. Test the endpoint:

```bash
curl http://localhost:8000/health
```

#### Command line

With no arguments the server runs from `./sb.json` (created on first start); `--settings=<path>` names
another file. Since v7.4.0 it also has these commands (`switchboard` stands for `dotnet Switchboard.Server.dll`):

```bash
# Quick reverse proxy, no settings file: listen on :8080 (every interface) and forward every path and method
switchboard proxy --from :8080 --to http://localhost:3000

# Two origins, least connections, and the management API on port 9000 (for the dashboard)
switchboard proxy --from localhost:8080 --to http://10.0.0.5:3000 --to http://10.0.0.6:3000 --lb LeastConnections --management

# Check a settings file without starting (no port is bound or probed, no database is opened)
switchboard validate sb.json
switchboard validate conf/prod.json --json

switchboard help            # usage; 'switchboard help proxy' and 'switchboard help validate' for options
switchboard --version
```

`proxy` builds its configuration in memory: one plain-HTTP listener from `--from` (`:8080` or `8080` for every
interface, `host:port`, or `[::1]:8080`), one endpoint that forwards `/{*path}` for every method to the `--to`
origins (`http` or `https`, host and port, no path), health checks every 5 seconds at `/` (any answer below 500
counts as up), an in-memory SQLite database, no log file, and no settings file. The management API is off unless
`--management` (port 9000) or `--management=<port>` is given; it then uses the default admin token, and nothing
saved through it outlives the process. `--lb` takes any load balancing mode (default `RoundRobin`).

`validate` loads the file (default `sb.json`) and runs the checks startup and `POST /config/validate` run:
listener and management port rules, identifiers, routes, origins, endpoint and origin policies, TCP endpoints,
global policies, and deprecated sections. It prints each error and warning with its code, or one JSON document
with `--json` (`file`, `valid`, `errorCount`, `warningCount`, `errors`, `warnings`, each issue with `code`,
`message`, and `endpoint`, `origin`, or `listener` where they apply; `readError` when the file cannot be used).
Hooks are reported as `HookHandlerNotRegistered` warnings, since the standalone server registers none.

| Exit code | Meaning |
|---|---|
| 0 | Valid (warnings allowed) |
| 1 | At least one error |
| 2 | The file cannot be read or parsed (or an argument cannot be used) |

Embedding applications get the same check from `SwitchboardSettingsValidator.Validate(settings)`.

### Docker

Switchboard provides Docker images and compose files for running both the server and web dashboard.

#### Quick Start with Docker Compose

The easiest way to run Switchboard with the dashboard is using the provided compose files:

```bash
cd Docker

# Start with SQLite (default, recommended for getting started)
docker compose -f compose.sqlite.yaml up -d

# Or use the default compose file
docker compose up -d
```

This starts every service in the stack. Default URLs and credentials:

| Service | URL | Credentials |
|---------|-----|-------------|
| **Switchboard Server** (gateway) | `http://localhost:8000` | Per endpoint |
| **Switchboard Server** (management API, OpenAPI, Swagger UI) | `http://localhost:9000` | Admin bearer token `sbadmin` (management API under `/_sb/v1.0/`) |
| **Web Dashboard** | `http://localhost:3000` | Email `admin@switchboard` and password `password`, or **Access token** `sbadmin` |
| **Grafana** | `http://localhost:3001` | No login: anonymous Admin access (if you disable it, Grafana defaults to `admin` / `admin`) |
| **Prometheus** | `http://localhost:9090` | None |
| **OpenTelemetry Collector** | OTLP `:4317` (gRPC) / `:4318` (HTTP), Prometheus exporter `:8889` | None (no UI) |
| **Tempo** (traces) | Internal only; view through Grafana | None |
| **Loki** (logs) | Internal only; view through Grafana | None |

> Default credentials on a fresh install: email `admin@switchboard` (username `admin`), password
> `password`, and admin bearer token `sbadmin`. They are public; change them before exposing Switchboard.
>
> The files in `Docker/` are a local demo, not a production configuration. Before exposing Switchboard
> beyond localhost, change the admin token (`Management.AdminToken`, `sbadmin` in the demo) and the
> encryption key (`Management.SecretEncryptionKey`, which the demo sets to the all-zero placeholder
> `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=`) in `sb.json`. Generate a key with `openssl rand -base64 32`,
> or remove the line and Switchboard generates one on first start. The server logs a warning while the
> placeholder key is in use. In Grafana, `Dashboards → Switchboard → 00 Overview` is
> pre-provisioned; panels fill once traffic flows through the proxy. See the
> [Observability](#observability) section for details.

The database-specific compose files additionally start their database container with the credentials
defined in that file (for PostgreSQL: user `switchboard` / password `switchboard123`, which you should change
outside a local demo).

Stop the services:

```bash
docker compose down
# or
./compose-down.sh  # Linux/Mac
compose-down.bat   # Windows
```

#### Database-Specific Compose Files

Choose a compose file based on your preferred database:

| File | Database | Usage |
|------|----------|-------|
| `compose.sqlite.yaml` | SQLite | `docker compose -f compose.sqlite.yaml up -d` |
| `compose.postgres.yaml` | PostgreSQL | `docker compose -f compose.postgres.yaml up -d` |

Each of these uses the in-memory response cache. For a shared cache store, see
[Shared Response Cache](#shared-response-cache-pepperx-or-redis) below.

Each compose file includes:
- The database service (except SQLite which uses a file)
- Switchboard server with appropriate configuration
- Web dashboard
- The observability stack (OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana), with the same URLs and credentials as the table above

#### Shared Response Cache (PepperX or Redis)

Endpoints with [Cache](docs/POLICIES.md#cache) enabled use an in-memory store by default. To share cached
responses between instances and keep them across Switchboard restarts, use the compose file for a shared
store. Each runs the same stack plus the store, with Switchboard already pointed at it:

| File | Store | Store service (on the compose network) | `ResponseCache` in its `sb.json` |
|---|---|---|---|
| `compose.redis.yaml` | Redis 8.12.1 (512 MB, `allkeys-lru`, no persistence) | `redis:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "redis:6379" } }` |
| `compose.pepperx-ram.yaml` | PepperX v0.2.0, Memory mode (512 MiB, `allkeys-lru`; lost when PepperX restarts) | `pepperx:8000` | `{ "Store": "PepperX", "PepperX": { "Url": "http://pepperx:8000" } }` |
| `compose.pepperx-disk.yaml` | PepperX v0.2.0, Durable mode (PostgreSQL and disk; survives PepperX restarts) | `pepperx:8000` | `{ "Store": "PepperX", "PepperX": { "Url": "http://pepperx:8000" } }` |
| `compose.pepperx-ram-resp.yaml` | PepperX v0.2.0, Memory mode, over the Redis protocol | `pepperx:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "pepperx:6379" } }` |
| `compose.pepperx-disk-resp.yaml` | PepperX v0.2.0, Durable mode, over the Redis protocol | `pepperx:6379` | `{ "Store": "Redis", "Redis": { "Endpoint": "pepperx:6379" } }` |

```bash
docker compose -f compose.redis.yaml up -d
```

Each file reads its settings from `Docker/cache/<name>/sb.json` (the same as `sb.json` apart from
`ResponseCache`). To use your own Redis or PepperX instead, set `ResponseCache` in `sb.json` (for example
`Redis.Endpoint` and `Password`) and restart Switchboard. [docs/REDIS_AND_PEPPERX.md](docs/REDIS_AND_PEPPERX.md)
shows how to run Redis or [PepperX](https://github.com/jchristn/pepperx) and configure each for caching and shared
state. [CACHING.md](docs/CACHING.md) covers caching end to end:
choosing a store, eviction settings, failures, and troubleshooting.

The store's ports are published on `127.0.0.1` only (PepperX REST on 8100, Redis or PepperX RESP on 6379). PepperX sends its metrics, traces, and logs to the same OpenTelemetry
Collector, so they appear in the same Prometheus, Tempo, and Loki, and Grafana's **PepperX** folder holds
PepperX's own dashboards next to the **Switchboard** folder. The **Switchboard / Response Cache** dashboard
shows hit ratio, results, what was stored and why not, bytes served from the cache, and purges. PepperX and
the compose Redis have no authentication; do not publish their ports beyond localhost.

#### Automatic TLS Demo (Pebble)

`compose.acme.yaml` is layered onto `compose.yaml` to show [automatic TLS](#automatic-tls-acme--lets-encrypt)
end to end without a public host name:

```bash
cd Docker
docker compose -f compose.yaml -f compose.acme.yaml up -d
```

It adds `switchboard-pebble` (Pebble 2.10.3, Let's Encrypt's test ACME server) and runs Switchboard with
`sb.acme.json`, which turns on `Acme` for `switchboard.acme.test` (a network alias of the Switchboard
container). Pebble validates that name over HTTP-01 on port 8080, and the certificate it issues is served on
`https://localhost:8000` within a few seconds; port 8080 redirects to it. Pebble's certificates are not
trusted by anything, and Pebble makes a new root each time it starts, so fetch the current one to check:

```bash
curl -sk https://localhost:15000/roots/0 > pebble-root.pem
curl --cacert pebble-root.pem --resolve switchboard.acme.test:8000:127.0.0.1 https://switchboard.acme.test:8000/
```

The TLS listener in `sb.acme.json` is the gateway listener (`Listeners.Http`, `Ssl.Enable` true); the management
listener stays plain HTTP on port 9000, so the dashboard connects to `http://localhost:9000` as before. `acme/pebble.minica.pem` is Pebble's published test CA for its own
directory URL; `sb.acme.json` trusts it for ACME requests only. Stop with the same two `-f` options and
`down`; to go back to plain HTTP, start without `compose.acme.yaml`.

`Docker/tls-local/` is a separate, self-contained stack for every certificate path at once (7.4.0): ACME HTTP-01
and DNS-01 with a wildcard against Pebble and `pebble-challtestsrv`, on-demand TLS with an ask URL, and the
internal CA for `*.localtest.me` and `localhost`, on host ports that do not collide with the stacks above. Its
[README](Docker/tls-local/README.md) has the commands.

#### Configuration

Each compose file uses a corresponding configuration file:

| Compose File | Config File | Description |
|--------------|-------------|-------------|
| `compose.yaml` | `sb.json` | Basic config without database |
| `compose.sqlite.yaml` | `sb.sqlite.json` | SQLite with Management API enabled |
| `compose.postgres.yaml` | `sb.postgres.json` | PostgreSQL connection settings |
| `compose.acme.yaml` (with `compose.yaml`) | `sb.acme.json` | Automatic TLS against Pebble |
| `tls-local/compose.yaml` (on its own) | `tls-local/sb.json`, `tls-local/sb.dns.json` | Every certificate path against Pebble, with the internal CA and on-demand TLS |

Example `sb.sqlite.json` (recommended starting point):

```json
{
  "Database": {
    "Type": "Sqlite",
    "Filename": "./data/switchboard.db"
  },
  "Management": {
    "Enable": true,
    "Hostname": "*",
    "Port": 9000,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "sbadmin",
    "SecretEncryptionKey": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
    "RequireAuthentication": true
  },
  "RequestHistory": {
    "Enable": true,
    "RetentionDays": 7
  },
  "Listeners": {
    "Http": [
      { "Id": "default", "Hostname": "*", "Port": 8000 }
    ]
  }
}
```

#### Connecting to the Dashboard

1. Open `http://localhost:3000` in your browser
2. Enter the server URL: `http://localhost:9000` (the management listener, not the gateway port)
3. Sign in with email `admin@switchboard` and password `password` (the defaults), or choose **Access
   token** and enter the admin token from your config (default: `sbadmin`)
4. Change the default password on the **Users** page before exposing Switchboard

#### Volume Mounts

The compose files mount these directories:

| Mount | Purpose |
|-------|---------|
| `./sb.*.json:/app/sb.json` | Server configuration |
| `./logs/:/app/logs/` | Log files |
| `./data/:/app/data/` | SQLite database and data files |

#### Manual Docker Run (Server Only)

To run just the Switchboard server without compose:

```bash
docker run -d \
  --name switchboard \
  -p 8000:8000 \
  -p 9000:9000 \
  -v $(pwd)/sb.json:/app/sb.json \
  -v $(pwd)/logs:/app/logs \
  -v $(pwd)/data:/app/data \
  jchristn77/switchboard:v7.4.0
```

#### Container Health Check

Switchboard answers `GET` or `HEAD /_sb/health` with `200 OK` itself on every listener (each gateway listener
and the management listener): with or without the management API, without credentials, and never by
forwarding to an origin (so a catch-all `/{*path}` route does not send health checks to your backend). It is
liveness: it stays `200` while the instance is drained or shutting down. Use it for restart decisions and
container health checks.

Readiness is `GET` or `HEAD /_sb/ready` on every listener, with the same rules: `200 Ready`, or `503` with the
state (`Starting`, `Drained`, `ShuttingDown`) as the body. Point load balancers and Kubernetes readiness probes
at it, so an instance leaves rotation when you drain it (`POST /_sb/v1.0/instance/drain`) or stop it. See
[Graceful shutdown](#graceful-shutdown) and [docs/HIGH_AVAILABILITY.md](docs/HIGH_AVAILABILITY.md).

The image's built-in `HEALTHCHECK` needs no configuration. At startup Switchboard writes its own liveness URL
(the management listener, or the first gateway listener when the management API is off, on `127.0.0.1` with
`http` or `https`) to the file named by `SWITCHBOARD_HEALTHCHECK_FILE` (the image sets
`/tmp/switchboard-health-url`), and the check probes it. If you write your own compose `healthcheck`, the same
command works (`$$` escapes `$` in compose):

```yaml
healthcheck:
  test: ["CMD-SHELL", "curl -fsk \"$$(cat /tmp/switchboard-health-url 2>/dev/null || echo http://127.0.0.1:9000/_sb/health)\" || exit 1"]
  interval: 5s
  timeout: 5s
  retries: 2
```

Or name the port directly, for example `curl -fs http://127.0.0.1:9000/_sb/health`. Without Docker, probe
`/_sb/health` on the listener port, or set `SWITCHBOARD_HEALTHCHECK_FILE` if a supervisor needs the URL.

#### Building the Dashboard Image

The dashboard is built from source using a multi-stage Dockerfile:

```bash
# From the repository root
docker build -t jchristn77/switchboard-ui -f Docker/dashboard/Dockerfile .
```

See [docs/DASHBOARD-GUIDE.md](docs/DASHBOARD-GUIDE.md) for dashboard usage details.

---

## Configuration

### Default Behavior

By default, Switchboard:

- Serves gateway traffic on the HTTP listeners in `Listeners.Http` (the generated `sb.json` has one,
  `default`, on **`http://localhost:8000/`**)
- Serves the management API, OpenAPI document, and Swagger UI on the management listener (**`http://localhost:9000/`**
  in the generated `sb.json`) when `Management.Enable` is true
- Returns a default homepage at `/` (GET/HEAD requests)
- Answers `GET`/`HEAD /_sb/health` with `200 OK` (liveness; see [Container Health Check](#container-health-check))
  and `GET`/`HEAD /_sb/ready` with `200` or `503` (readiness)
- Requires explicit API endpoint and origin server configuration

### Health Check Defaults

If not explicitly configured:

- **Method:** `GET /`
- **Interval:** Every 10 seconds (`HealthCheckIntervalMs`)
- **Timeout:** 1 second (`HealthCheckRules.TimeoutMs`)
- **Healthy response:** any 2xx, after following redirects (`HealthCheckRules.ExpectedStatusCodes` changes this)
- **Unhealthy Threshold:** 2 consecutive failures (`UnhealthyThreshold`)
- **Healthy Threshold:** 2 consecutive successes (`HealthyThreshold`)

### Rate Limiting Defaults

If not explicitly configured:

- **Max Parallel Requests:** 10 per origin (`MaxParallelRequests`)
- **Rate Limit Threshold:** 30 total requests (active + pending) per origin (`RateLimitRequestsThreshold`)
- **Per-client rate limit:** off (`RateLimit.Enabled` on the endpoint)

### Policy Defaults

Every policy is off by default, including the ones v7 adds (shared rate limits, learned affinity, `PreserveHost`,
and history sampling). A v6 configuration keeps its routing and policies in v7; what changes is listed in the
[v7 breaking changes](CHANGELOG.md#breaking-changes-in-v700). An upgrade from v5 also gets the
[v6 breaking changes](CHANGELOG.md#breaking-changes-in-v600): no CORS headers on gateway routes, no trusted
proxies (the client IP is the connected peer), and no automatic redirect following.

### Configuration File Options

For standalone deployment, customize `sb.json` with:

- **Logging**: Syslog servers, severity levels, console output
- **Endpoints**: API routes, authentication groups, URL rewrites
- **Origins**: Backend servers, health checks, rate limits
- **BlockedHeaders**: Headers to filter from requests forwarded to origins
- **Listeners**: The HTTP listeners (`Http`: Watson's settings per listener, so hostname, port, SSL/mTLS,
  HTTP/2 and HTTP/3, and listener-wide access control) and TCP listeners (`Tcp`) that carry gateway traffic; see [Listeners](#listeners)
- **Management**: The management API, including its own listener (`Hostname`, `Port`, `Ssl`)
- **Forwarding**: Trusted proxies and the `X-Forwarded-*` headers sent to origins
- **Cors**: Default CORS policy for endpoints without their own
- **ErrorResponses**: Templates for responses Switchboard generates (401, 403, 429, 502, 503, 504, ...)
- **AffinityCookieSecret**: Secret for signing affinity cookies; set the same value on every instance
- **SharedState**: Store for state shared between instances (`Memory`, `Redis`, or `PepperX` over RESP): shared rate limit counters and learned affinity
- **Analytics**: Built-in traffic analytics: recording on or off, flush and sample intervals, retention per tier, `MaxSeries`, slow requests, and client capture; see [Analytics](#analytics)
- **ManagementHistory** and **TcpSessionHistory**: Records of management API calls and of TCP connections, with their retention; see [ANALYTICS.md](docs/ANALYTICS.md#settings)

Endpoints and origins carry their own policies (header rules, rate limits, authentication, health check
rules, and more). See [POLICIES.md](docs/POLICIES.md) for every field.

Refer to the `Test` project for a comprehensive configuration example.

### Listeners

v7 serves gateway traffic on any number of listeners and the management API on a listener of its own.
Upgrading from v6? See [docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md).

```json
"Management": { "Enable": true, "Hostname": "*", "Port": 9000, "Ssl": { "Enable": false } },
"Listeners": {
  "Http": [
    { "Id": "rest", "Hostname": "*", "Port": 8000 },
    { "Id": "s3", "Hostname": "*", "Port": 8001, "Ssl": { "Enable": true, "PfxCertificateFile": "./s3.pfx" } }
  ],
  "Tcp": [
    { "Id": "resp", "IpAddress": "0.0.0.0", "Port": 6379, "MaxConnections": 10000 }
  ]
},
"Shutdown": { "ReadinessGraceMs": 0, "DrainTimeoutMs": 10000 }
```

- **`Listeners.Http`**: one web server per entry. Each entry is Watson's `WebserverSettings` plus an `Id`, so
  `Hostname`, `Port`, `Ssl` (certificate, mTLS), `Protocols` (HTTP/2, HTTP/3, h2c), `IO`, `AccessControl`, and
  the other Watson settings are set per listener. ACME certificates are served on every listener with
  `Ssl.Enable` true and no `PfxCertificateFile`.
- **`Listeners.Http[].IO.EnableKeepAlive`**: keep client connections open between requests. Default `true`
  (v7; the management listener too). Set `false` to answer every response with `Connection: close`, as v6 did.
  A value set in the settings file is kept; an `IO` section that leaves it out still gets `true`. Watson closes
  an idle connection after `Protocols.IdleTimeoutMs` (120000 by default).
- **`Listeners.Tcp`**: TCP listener settings (`Id`, `IpAddress`, `Port`, `Backlog` default 512, `MaxConnections`
  default 0 for no limit, `KeepAlive`, `KeepAliveTimeSeconds`, `KeepAliveIntervalSeconds`,
  `KeepAliveRetryCount`, `NoDelay`, `CaptureSni`, and the inbound PROXY protocol settings `AcceptProxyProtocol`,
  `TrustedProxies`, and `ProxyHeaderTimeoutMs`). Each is served by at most one TCP endpoint; see
  [TCP Proxy](#tcp-proxy) and [Behind a load balancer](#behind-a-load-balancer-inbound-proxy-protocol).
- **`Listeners.Http[].History`**: request history default (`Enabled`, `SampleRate`, `AlwaysRecordErrors`) for
  endpoints served on this listener that have no `History` policy of their own. The endpoint's policy wins, then
  the listener's, then the built-in default (record everything).
- **`Listeners.Tcp[].History`**: the same default for the connection log lines of the TCP endpoint on this
  listener; see [TCP Proxy](#tcp-proxy).
- **`Shutdown`**: see [Graceful shutdown](#graceful-shutdown). `Listeners.ShutdownTimeoutMs` from early v7
  builds is deprecated and read as `Shutdown.DrainTimeoutMs`, with a warning.
- **`Management.Hostname`, `Management.Port`, `Management.Ssl`**: the management listener (defaults `*`, 9000,
  TLS off). It serves the management API, `/openapi.json`, and `/swagger`; gateway listeners never do, so a
  gateway route may use those paths. `Management.Enable` false starts no management listener.
- **Endpoint `Listeners`**: the listener IDs an endpoint serves. Empty (the default) serves every HTTP listener.
  Route matching only considers endpoints bound to the listener the request arrived on, so the same path can
  go to different origins on different listeners. An endpoint whose listeners are all absent on this instance
  is inactive here (another instance sharing the database may run them), and `/config/validate` warns.
- The `{listener}` header template variable is the listener ID of the request.
- `/_sb/health` (liveness) and `/_sb/ready` (readiness) answer on every listener.
- `GET /_sb/v1.0/listeners` (paged like every other collection), `POST /_sb/v1.0/listeners/enumerate`, and
  `GET /_sb/v1.0/listeners/{id}` list the HTTP and TCP listeners read-only: address, port, TLS, whether each is
  bound, the endpoints it serves, and requests or connections in flight. The dashboard's Listeners page shows them.
- Request metrics (`switchboard_requests_total`, `switchboard_request_duration_seconds`, and the body size
  histograms) carry a `listener` label, server spans the `switchboard.listener.id` attribute, and request
  history records the `ListenerId` (filter with `?listener=`).

Validation at startup and in `POST /config/validate` (each with its own code): `ListenerIdRequired`,
`ListenerIdInvalid` (letters, digits, `-`, `_`, up to 64), `ListenerIdDuplicate` (across HTTP and TCP, ignoring
case), `ListenerPortInvalid`, `ListenerAddressConflict` (same port on overlapping addresses; `*`, `0.0.0.0`, and
`::` overlap everything), `ManagementPortInvalid`, `ManagementPortConflict` (the management port may not equal
any listener port), `HttpListenersRequired` (endpoints exist but `Listeners.Http` is empty),
`ProxyProtocolTrustedProxiesRequired` (a TCP listener accepts a PROXY header but lists no `TrustedProxies`), and
`ProxyProtocolTrustedProxyInvalid` (a `TrustedProxies` entry is not an address or CIDR range, or there are more than
256). Startup refuses to run on any of these. Warnings: `EndpointListenersNotFound`, `EndpointListenerNotFound`, and
`ListenerWithoutEndpoints`. If a listener cannot bind, the listeners already started are stopped and the error
names the listener. Before binding anything, startup also checks that no other process already accepts
connections on each listener's port (HTTP, TCP, and management): it connects to the listener's address (127.0.0.1
and ::1 for `*`, `0.0.0.0`, `::`, or `localhost`), and an answer stops startup with `ListenerPortInUse` naming the
port and the address that answered. macOS and Windows would otherwise let Switchboard bind 127.0.0.1 beside
another program on the wildcard address of the same port and silently take its local traffic; Linux usually
refuses that bind itself, so there the check only makes the error clearer.

A v6 `Webserver` section still works: it sets the management listener's `Hostname`, `Port`, and `Ssl` (fields
`Management` sets itself win) and logs one deprecation warning.

### Graceful shutdown

On SIGTERM (or `SwitchboardDaemon.StopAsync` when embedded) Switchboard:

1. answers `503` on `/_sb/ready` at once (liveness stays `200`);
2. keeps serving on every listener for `Shutdown.ReadinessGraceMs` (default 0, up to 300000), so load balancers
   probing readiness stop sending new connections;
3. stops accepting connections on every listener;
4. waits up to `Shutdown.DrainTimeoutMs` (default 10000, up to 3600000) for requests in flight and TCP
   connections to finish, then exits. Requests in flight finish with `Connection: close`, and idle keep-alive
   connections are closed as soon as a listener has nothing in flight, so they never hold up the stop.

Give the process manager time for both (`stop_grace_period` in Docker Compose, whose default is 10 seconds;
`terminationGracePeriodSeconds` in Kubernetes). `POST /_sb/v1.0/instance/drain` turns readiness to `503`
without stopping anything (gateway responses then carry `Connection: close`, so clients holding keep-alive
connections reconnect elsewhere), and `POST /_sb/v1.0/instance/undrain` turns it back; both need an admin credential
with write access. `Shutdown` can be changed through `PUT /settings` without a restart.

---

### TCP Proxy

v7 relays raw TCP (Redis/RESP, databases, MQTT, any protocol) from a `Listeners.Tcp` listener to origins of
`Type` `Tcp`. A TCP endpoint ties one TCP listener to its origins:

```json
"Listeners": { "Tcp": [ { "Id": "resp", "IpAddress": "0.0.0.0", "Port": 6379, "MaxConnections": 10000 } ] },
"Origins": [
  { "Identifier": "redis-1", "Hostname": "10.0.0.11", "Port": 6379, "Type": "Tcp", "MaxParallelRequests": 5000 },
  { "Identifier": "redis-2", "Hostname": "10.0.0.12", "Port": 6379, "Type": "Tcp", "MaxParallelRequests": 5000 }
],
"TcpEndpoints": [
  {
    "Identifier": "resp",
    "Listener": "resp",
    "OriginServers": [ "redis-1", "redis-2" ],
    "LoadBalancing": "LeastConnections",
    "ConnectTimeoutMs": 5000,
    "IdleTimeoutMs": 0,
    "MaxConnectionLifetimeMs": 0,
    "DrainTimeoutMs": 30000,
    "IpFilter": { "Enabled": true, "Mode": "Allow", "Cidrs": [ "10.0.0.0/8" ] },
    "ProxyProtocol": "None"
  }
]
```

- **Origin choice**: once per connection, with `RoundRobin` (default), `Random`, `LeastConnections` (fewest
  open TCP connections), `FirstAvailable` (list order), or `Hash` (rendezvous hash of the client address, so a
  client keeps its origin). Other load-balancing modes are rejected for TCP endpoints. Unhealthy, ejected, and
  draining origins are skipped; origins expanded from DNS stand for their instances.
- **Connect and failover**: each origin gets `ConnectTimeoutMs` (default 5000); a refused or timed-out connect
  fails over to the next origin and counts toward the origin's passive ejection (`MaxFailures`). When no origin
  connects, the client connection is closed.
- **Limits**: the listener's `MaxConnections` closes excess connections at once. An origin's
  `MaxParallelRequests` caps its open TCP connections; a full origin is skipped. `IdleTimeoutMs` closes a
  connection with no bytes in either direction, `MaxConnectionLifetimeMs` closes it after a fixed time (both 0,
  off, by default).
- **IP filter**: `IpFilter` is checked before an origin is chosen; a denied client is closed without
  connecting to any origin.
- **Half-close**: when one side finishes sending (FIN), Switchboard finishes sending to the other side and keeps
  relaying the opposite direction until it finishes too. A reset or error on either side resets both.
- **Draining**: deleting or moving the endpoint, removing an origin from it, draining an origin
  (`POST /origins/{id}/drain`), or shutting down stops new connections there and gives open ones
  `DrainTimeoutMs` (shutdown: at most `Shutdown.DrainTimeoutMs`) before they are closed gracefully: Switchboard
  ends both streams with a FIN, so the client reads end of stream (not "connection reset") and can reconnect. A
  side that has not closed its end within 1 second after that is reset.
- **PROXY protocol**: `ProxyProtocol` `V2` sends the binary PROXY protocol v2 header (`PROXY` command, `TCP4` or
  `TCP6`, client address and port, listener address and port) before the first relayed byte, followed by a TLV
  of type `0xE0` whose value is the listener `Id` in UTF-8, so an origin behind several listeners can tell them
  apart. `None` (default) sends nothing. When the listener read a PROXY header from a load balancer, the header
  sent on carries the client and destination from that header, so the client survives any number of hops.
- **TCP session handlers** (v7.1.0, embedding only): `Handler` names a key the embedding application registers
  in `Callbacks.TcpSessionHandlers`. Each connection to that endpoint then runs the handler instead of the plain
  relay: it reads and writes the client stream, dials origins when it decides to (with the endpoint's load
  balancing, failover, health, and PROXY header), can reconnect, and can finish with `TcpRelay.PumpAsync`. The
  IP filter, connection limits, inbound PROXY header, SNI capture, idle and lifetime limits, draining, history,
  and telemetry apply as for a relayed connection. A key with no registered handler closes each connection at
  accept (fail closed). The dashboard shows the key read-only; see [EMBEDDING.md](docs/EMBEDDING.md#tcp-session-handlers).
- **Storage and API**: TCP endpoints live in the `tcp_endpoints` table (SQLite and PostgreSQL) and reload
  without a restart. The admin-only API is `GET`/`POST /_sb/v1.0/tcp-endpoints`, `POST
  /tcp-endpoints/enumerate`, `GET`/`PUT`/`DELETE /tcp-endpoints/{id}`, and `GET /tcp-endpoints/status` for live
  connection counts; see [REST_API.md](docs/REST_API.md#tcp-endpoints). The dashboard's TCP Endpoints page manages them.
- **Validation** (startup, the API, and `POST /config/validate`): `TcpEndpointListenerNotFound`,
  `TcpEndpointListenerNotTcp`, `TcpEndpointListenerInUse` (one endpoint per listener),
  `TcpEndpointOriginNotFound`, `TcpEndpointRequiresTcpOrigin`, `TcpEndpointLoadBalancingUnsupported`,
  `TcpEndpointIpFilterInvalid`, `TcpEndpointHandlerInvalid`, and the identifier and range checks;
  `/config/validate` also warns `HookHandlerNotRegistered` for a `Handler` key that is not registered. Deleting an origin a TCP endpoint uses
  returns `409 OriginInUseByTcpEndpoint`.
- **Telemetry** (with `listener`, `endpoint`, and `origin` labels plus the ones listed, except where noted):
  - `switchboard_tcp_connections_total` (`outcome`): each accepted connection once, when its fate is decided:
    `relayed` when an origin is reached, or `rejected_limit`, `rejected_filter`, `rejected_proxy_protocol`,
    `no_origin` (including dial failures and a drain or shutdown while dialing), or `no_endpoint` for a connection
    that was never relayed; `handled` when a TCP session handler took the connection, or
    `handler_not_registered` when its key has no handler.
  - `switchboard_tcp_handler_sessions_total` (`outcome` only): one per handler session when it ends: `closed`,
    `error`, `reset`, `no_origin`, `stopped` (idle, lifetime, drain, or shutdown), or `not_registered`. Handler
    failures also count in `switchboard_hook_invocations_total` and `switchboard_hook_errors_total`
    (`hook="tcp_session"`), and each session has a `hook tcp_session` span.
  - `switchboard_proxy_protocol_inbound_total` (`listener` and `result` only): one per connection on a listener
    with `AcceptProxyProtocol`; see [Behind a load balancer](#behind-a-load-balancer-inbound-proxy-protocol).
  - `switchboard_tcp_active_connections` (gauge).
  - `switchboard_tcp_connection_duration_seconds` (`reason`): `client_fin`, `origin_fin`, `client_rst`,
    `origin_rst`, `idle_timeout`, `lifetime`, `drained`, `shut_down`, `handler_closed`, or `handler_error`, the close reasons of the TCP session
    history in snake case.
  - `switchboard_tcp_connect_duration_seconds` (`outcome`): accept to origin ready (PROXY header sent), as
    `connected`, or the time to give up as `connect_refused`, `connect_timeout`, `dns_error`, or
    `no_healthy_origin`.
  - `switchboard_tcp_bytes_total` and `switchboard_tcp_connection_bytes` (`direction`: `client_to_origin`,
    `origin_to_client`): bytes relayed, and bytes per closed connection (`direction` only; power-of-two buckets,
    64 B to 64 GiB).
  - `switchboard_tcp_connect_failures_total` (`reason`: `refused`, `timeout`, `dns_error`, `error`) per failed
    dial, and `switchboard_tcp_failovers_total` (`listener`, `endpoint`, `from_origin`, `to_origin`) when a dial
    fails over.
  - `switchboard_origin_up` has `origin_type` (`http` or `tcp`) for every origin.

  Accept and connect spans, and an open and close log line per connection. The client address appears in logs
  and spans only when `RequestHistory.Enable` is true. The Grafana **Switchboard / TCP** folder has the TCP
  dashboards (see [Grafana dashboards](#grafana-dashboards)).

  The sum of `switchboard_tcp_connections_total` over every `outcome` is the number of connections accepted, and
  new connections per origin are `outcome="relayed"`. Closes of relayed connections are counted only by
  `switchboard_tcp_connection_duration_seconds` (`_count` by `reason`): `client_fin` and `origin_fin` are clean,
  `client_rst`, `origin_rst`, `idle_timeout`, and `lifetime` are resets and timeouts, `drained` and `shut_down`
  are drains.
- **TCP session history**: one row per closed connection (`tcp_session_history`; `TcpSessionHistory.Enable`,
  default true, and `RetentionDays`, default 7): listener, endpoint, origin, addresses, times, connect latency and
  its phases, duration, bytes each way, close reason (`ClientFin`, `OriginFin`, `ClientRst`, `OriginRst`,
  `IdleTimeout`, `LifetimeExceeded`, `ConnectRefused`, `ConnectTimeout`, `DnsError`, `NoHealthyOrigin`,
  `RejectedLimit`, `RejectedFilter`, `NoEndpoint`, `Drained`, `ShutDown`, `ProxyProtocolRejected`,
  `HandlerClosed`, `HandlerError`), outcome group
  (`Clean`, `DialFailure`, `ResetOrTimeout`, `Rejected`, `Drained`), the load balancer's address (`PeerAddress`) and
  `ProxyProtocolReceived` when the listener read a PROXY header, and the TLS server name when
  `Listeners.Tcp[].CaptureSni` (default true) is on. The server name is read from a copy of the client's first bytes (at most 16389 bytes,
  within 250 ms of accept); the relayed bytes are never changed or delayed. Routes: `/tcp-sessions` (list,
  `{id}`, `stats`, `timeseries`, `cleanup`) and `/tcp-sessions/active` for the connections open now; see
  [ANALYTICS.md](docs/ANALYTICS.md#tcp-sessions). The TCP Sessions tab of the dashboard's Analytics page shows both.
- **Connection log volume**: `History` on the TCP endpoint (or `Listeners.Tcp[].History` on its listener) takes
  the request history policy (`Enabled`, `SampleRate`, `AlwaysRecordErrors`) and applies it to the open and
  close log lines and the TCP session row. `Enabled` false writes none, `SampleRate` keeps that fraction of
  connections (lines and row together, or none), and `AlwaysRecordErrors` keeps every connection whose outcome is
  not `Clean`. The
  endpoint's policy wins, then the listener's, then every connection is logged. Metrics and spans are not
  sampled. For example, `"History": { "Enabled": true, "SampleRate": 0.01 }` logs about one connection in a
  hundred, plus every connection that did not close cleanly.

#### Behind a load balancer (inbound PROXY protocol)

Put Switchboard behind an L4 balancer (AWS NLB, HAProxy, or another Switchboard) and every TCP connection arrives
from the balancer's address. The IP filter then judges the balancer, session history records the balancer, and the
PROXY header Switchboard sends to origins names the balancer too. A TCP listener that accepts the PROXY protocol v2
header from the balancer fixes all of that: the header is read and removed before anything else, and the client it
names becomes the connection's client address everywhere.

```json
"Listeners": {
  "Tcp": [
    {
      "Id": "resp",
      "IpAddress": "0.0.0.0",
      "Port": 6379,
      "AcceptProxyProtocol": "V2",
      "TrustedProxies": [ "10.0.0.0/24" ],
      "ProxyHeaderTimeoutMs": 3000
    }
  ]
}
```

`AcceptProxyProtocol` is `None` by default, which reads nothing and relays every byte as 7.0 did. With `V2`, every
connection must come from a peer in `TrustedProxies` and start with a valid binary PROXY v2 header; anything else
is closed before an origin is dialed, with the close reason `ProxyProtocolRejected`: an untrusted peer, data that
is not the header, a malformed header, one larger than 64 KiB, one cut off by the peer, or one not complete within
`ProxyHeaderTimeoutMs` (default 3000, 100 to 30000). A `LOCAL` header, which balancers send on their own health
probes, is accepted and uses the peer's address. The text form (PROXY protocol v1) is not accepted.

`V2Optional` suits a migration, while some balancers send the header and some do not. A trusted peer may send a
header and it is honored; a trusted connection that starts with anything else is relayed whole with the peer's
address. A peer outside `TrustedProxies` is never read for a header at all, so a client that forges one only sends
the forged bytes to the origin as data. One cost: a client of a server-first protocol (MySQL, SMTP) sends nothing
until the server speaks, so its connection waits `ProxyHeaderTimeoutMs` before the origin is dialed.

`TrustedProxies` takes addresses and CIDR ranges (IPv4 and IPv6) and is required whenever `AcceptProxyProtocol`
is not `None`. Keep it to the balancers: a trusted peer can claim any client address. The settings are read at
startup, like every listener setting, so a change saved through `PUT /settings` or the dashboard applies at the next
restart.

Once the header is read, the client it names is what the endpoint's `IpFilter` checks, what session history records
as `ClientAddress` and `ClientPort` (with the balancer in `PeerAddress` and `ProxyProtocolReceived` true), what
analytics and spans see, and what the outbound PROXY v2 header carries when the endpoint has `ProxyProtocol` `V2`.
The header's TLVs are not passed on; the outbound header carries this listener's own `0xE0` TLV. Two Switchboard
tiers chain this way: the edge sends `V2` to the inner tier, the inner tier accepts `V2` from the edge, and the
origin behind the inner tier sees the original client's address and port.

Each connection on such a listener counts once on `switchboard_proxy_protocol_inbound_total` with `result`
`accepted`, `local`, `absent` (`V2Optional`, no header), `untrusted`, `invalid`, `too_large`, `truncated`, or
`timeout`. The Grafana **TCP overview** dashboard charts it. A Switchboard health check against a listener with
`V2` connects and sends nothing, so it is recorded as `ProxyProtocolRejected` (`truncated`); the check itself still
passes, because it only needs the TCP connect. HTTP listeners do not read the PROXY protocol; they take the client
address from `X-Forwarded-For` and `Forwarded` behind `Forwarding.TrustedProxies`.

---

## Advanced Features

### Route Patterns and Catch-All Routes

Every route is an HTTP method plus a URL pattern. Patterns are split on `/` and compared segment by segment:

| Segment | Meaning | Example pattern | Matches | Captures |
|---|---|---|---|---|
| `users` | Literal, case-sensitive | `/api/users` | `/api/users` | nothing |
| `{name}` | Exactly one segment | `/api/users/{id}` | `/api/users/42` | `id` = `42` |
| `{*name}` | Catch-all: zero or more remaining segments. Must be the entire last segment. | `/api/{*rest}` | `/api`, `/api/users`, `/api/users/42/orders` | `rest` = empty, `users`, `users/42/orders` |

A catch-all captures the raw remainder of the path, so `/api/a//b/` captures `a//b/` and `/api/a%2Fb` captures `a%2Fb`. The query string is never part of the capture, and it is still forwarded to the origin. The request path itself is forwarded unchanged unless a [URL rewrite](#url-rewriting) says otherwise.

```json
"Unauthenticated": {
  "ParameterizedUrls": {
    "GET": ["/api/users/{id}", "/api/{*rest}", "/{*path}"]
  }
}
```

**Precedence.** When more than one route matches a request, Switchboard picks one with these rules, across all endpoints:

1. A route without a catch-all always wins. Among those, the first match in configuration order wins, exactly as in earlier releases.
2. Catch-all routes are considered only when no other route matches. The most specific one wins: the longest literal prefix first (`/api/v2/{*r}` beats `/api/{*r}`, which beats `/{*r}`), then the most fixed segments, then configuration order.

With the configuration above, `GET /api/users/42` goes to `/api/users/{id}`, `GET /api/orders/7` goes to `/api/{*rest}`, and `GET /anything/else` falls through to `/{*path}`. Configuration order does not matter for these outcomes, so a fallback route can be declared first without shadowing anything.

A few things are worth knowing before you add a root fallback like `/{*path}`:

- It also matches `GET /` and `HEAD /`, so the request is proxied instead of Switchboard serving its built-in homepage. `/favicon.ico` is always served by Switchboard.
- Routes are per method. A `GET` catch-all does not serve `POST`; add one route per method you want covered.
- A catch-all in the `Authenticated` group requires credentials for every path it covers.

**Invalid patterns.** `{*name}` must be the entire last segment, and a pattern may contain only one. `/{*rest}/edit`, `/{*a}/{*b}`, and `/files/v{*rest}` are invalid. The management API rejects them with `400`, `POST /config/validate` reports them as `InvalidRoutePattern`, `sb.json` import skips them with a warning (counted in `ImportResult.InvalidPatternsSkipped`), and the server logs a warning at startup for any that remain in configuration. An invalid pattern never matches a request. `{*}`, `{}`, `*`, and `**` are treated as literal text.

Applications embedding Switchboard can use the same logic directly through `RouteMatcher`:

```csharp
if (!RouteMatcher.TryParsePattern("/api/{*rest}", out UrlPattern pattern, out string error))
    Console.WriteLine(error);

MatchingApiEndpoint match = RouteMatcher.FindEndpoint(settings.Endpoints, "GET", "/api/users/42");
string remainder = match?.Parameters["rest"];
```

### URL Rewriting

Transform URLs before proxying to backends:

```csharp
RewriteUrls = new Dictionary<string, Dictionary<string, string>>
{
    {
        "GET", new Dictionary<string, string>
        {
            { "/v2/users/{userId}", "/v1/users/{userId}" }, // API versioning
            { "/api/data", "/legacy/data" },                // Path migration
            { "/legacy/{*rest}", "/v2/{rest}" }             // Move a whole subtree
        }
    }
}
```

Values captured by the source pattern replace `{name}` placeholders in the target (`{*name}` works too). A catch-all source carries the raw remainder, so `/legacy/users/5/` is forwarded as `/v2/users/5/`. Method-specific rules are tried before any-method rules (an empty method key). Within each set, rules without a catch-all are tried first, then the most specific catch-all.

### Authentication Context Forwarding

Pass authentication metadata to origin servers:

```csharp
sb.Callbacks.AuthenticateAndAuthorize = async (ctx) =>
{
    return new AuthContext
    {
        Authentication = new AuthenticationContext
        {
            Result = AuthenticationResultEnum.Success,
            Metadata = new { UserId = "12345", Email = "user@example.com" }
        },
        Authorization = new AuthorizationContext
        {
            Result = AuthorizationResultEnum.Success,
            Metadata = new { Role = "Admin", Permissions = "read,write,delete" }
        }
    };
};
```

The auth context is automatically serialized and forwarded via the `x-sb-auth-context` header (base64-encoded).

### Server-Sent Events (SSE)

Switchboard transparently proxies server-sent events:

```csharp
// No special configuration needed
// SSE streams are automatically detected via Content-Type: text/event-stream
```

### Chunked Transfer Encoding

Automatically handled for both requests and responses. Chunked uploads and chunked responses are relayed as
they arrive, never held in memory.

### Large Request and Response Bodies

Switchboard holds a body in memory only when it is small: up to 1 MiB, or up to the endpoint's
`Cache.MaxEntryBytes` for a response that may be cached. Anything larger is relayed as it arrives, so object
storage, file downloads, and multi-gigabyte uploads pass through without using memory in proportion to their
size:

- **Content-Length is kept.** A large response reaches the client with the origin's `Content-Length` (unless
  the gateway compresses it, which makes it chunked), and a large upload reaches the origin with the client's.
- **Limits.** `MaxRequestBodySize` is a 64-bit value: set it past 2 GiB, or to `0` for no limit. A declared
  `Content-Length` over the limit is answered with `413` before any of the body is read.
- **Timeouts.** `TimeoutMs` (and `Timeouts.ResponseHeadersTimeoutMs`) covers connecting and waiting for the
  response headers, not the time spent transferring a large body. Set `Timeouts.IdleTimeoutMs` to cut off a
  client or origin that stops sending partway through.
- **Retries.** A streamed upload is not retried once any of it was sent, since the bytes cannot be sent again;
  small uploads are held in memory and retried as before. A large error response (a `503` with a big body, for
  example) is still retried on another origin when the retry policy allows.
- **Failures.** An origin that stops before its declared `Content-Length` closes the client connection, so the
  client sees an incomplete response rather than waiting for bytes that will never come.

For an object store behind Switchboard, a typical endpoint looks like this:

```json
{
  "Identifier": "objects",
  "MaxRequestBodySize": 0,
  "TimeoutMs": 60000,
  "Timeouts": { "ConnectTimeoutMs": 5000, "IdleTimeoutMs": 120000 }
}
```

### WebSocket Proxying

WebSockets need no configuration. A `GET` with `Upgrade: websocket` that matches a route runs through the
normal pipeline (IP filter, authentication, rate limit, origin selection with pinning and affinity) and is
then tunneled to the selected origin, relaying frames in both directions until either side closes.

```json
"Unauthenticated": { "ParameterizedUrls": { "GET": [ "/ws/{*rest}" ] } },
"Timeouts": { "ConnectTimeoutMs": 2000, "IdleTimeoutMs": 300000 },
"StickySessionEnabled": true
```

Connect failures are retried against another origin up to `MaxRetries`; `Timeouts.IdleTimeoutMs` closes a
tunnel with no traffic. Upgrades work on HTTP/1.1 connections (an upgrade over HTTP/2 receives `400`).
Request history records the handshake, and the `switchboard_websocket_*` metrics count connections and
bytes. See [POLICIES.md](docs/POLICIES.md#websocket-proxying).

### OpenAPI Documentation

Switchboard can automatically generate OpenAPI 3.0.3 documentation for your proxied routes and serve a Swagger UI:

#### Enable OpenAPI (JSON Configuration)

```json
{
  "OpenApi": {
    "Enable": true,
    "EnableSwaggerUi": true,
    "DocumentPath": "/openapi.json",
    "SwaggerUiPath": "/swagger",
    "Title": "My API Gateway",
    "Version": "1.0.0",
    "Description": "API Gateway for microservices",
    "Contact": {
      "Name": "API Support",
      "Email": "support@example.com",
      "Url": "https://example.com/support"
    },
    "License": {
      "Name": "MIT",
      "Url": "https://opensource.org/licenses/MIT"
    },
    "Servers": [
      { "Url": "https://api.example.com", "Description": "Production" },
      { "Url": "https://staging-api.example.com", "Description": "Staging" }
    ],
    "SecuritySchemes": {
      "bearerAuth": {
        "Type": "http",
        "Scheme": "bearer",
        "BearerFormat": "JWT",
        "Description": "JWT Bearer token authentication"
      }
    },
    "Tags": [
      { "Name": "Users", "Description": "User management operations" },
      { "Name": "Products", "Description": "Product catalog operations" }
    ]
  },
  "Endpoints": [...]
}
```

#### Add Custom Route Documentation

Document individual routes with detailed metadata on each endpoint:

```json
{
  "Endpoints": [
    {
      "Identifier": "user-api",
      "Name": "User API",
      "Unauthenticated": {
        "ParameterizedUrls": {
          "GET": ["/api/users/{id}"]
        }
      },
      "Authenticated": {
        "ParameterizedUrls": {
          "POST": ["/api/users"],
          "PUT": ["/api/users/{id}"]
        }
      },
      "OpenApiDocumentation": {
        "Routes": {
          "GET": {
            "/api/users/{id}": {
              "OperationId": "getUserById",
              "Summary": "Get a user by ID",
              "Description": "Retrieves detailed information about a specific user.",
              "Tags": ["Users"],
              "Parameters": [
                {
                  "Name": "id",
                  "In": "path",
                  "Required": true,
                  "SchemaType": "integer",
                  "Description": "The unique user identifier"
                }
              ],
              "Responses": {
                "200": { "Description": "User found successfully" },
                "404": { "Description": "User not found" }
              }
            }
          },
          "POST": {
            "/api/users": {
              "OperationId": "createUser",
              "Summary": "Create a new user",
              "Tags": ["Users"],
              "RequestBody": {
                "Description": "User data to create",
                "Required": true,
                "Content": {
                  "application/json": {
                    "SchemaType": "object"
                  }
                }
              },
              "Responses": {
                "201": { "Description": "User created successfully" },
                "400": { "Description": "Invalid request data" }
              }
            }
          }
        }
      },
      "OriginServers": ["backend-1"]
    }
  ]
}
```

#### Auto-Generated Documentation

Routes without explicit `OpenApiDocumentation` are automatically documented with:

- **Summary:** Generated from HTTP method and path (e.g., "GET /api/users/{id}")
- **Tags:** Uses the endpoint's `Name` or `Identifier`
- **Path Parameters:** Automatically extracted from URL patterns like `{id}`. A catch-all such as `/files/{*path}` is documented as the path `/files/{path}` with a `path` parameter, because OpenAPI has no multi-segment parameter syntax. Invalid patterns are left out of the document.
- **Security:** Automatically added for routes in `Authenticated` groups

#### Accessing Documentation

Once enabled, access your API documentation on the management listener (v7 serves it there only, and
`Management.Enable` must be true):

- **OpenAPI JSON:** `http://localhost:9000/openapi.json`
- **Swagger UI:** `http://localhost:9000/swagger`

The management API's own document and Swagger UI then stay available under its base path, at
`http://localhost:9000/_sb/v1.0/openapi.json` and `http://localhost:9000/_sb/v1.0/swagger`.

---

## Policies

Endpoints, origins, and the global settings carry policies. They are plain JSON properties, so they
work the same in `sb.json`, the management API, and the dashboard, and changes apply to the next request
without a restart. All of them are off by default. This section shows one example per feature;
**[POLICIES.md](docs/POLICIES.md)** is the complete reference (every field, default, range, template variable,
evaluation order, and status code).

The order of evaluation for a request is: endpoint match (listener, host, conditions, path) → IP filter (`403`) →
maintenance (`503`) → authentication (API key, JWT, Basic, forward auth: `401`, or the forward auth service's answer) → rate limit (`429`) → body size (`413`) → endpoint action (`Respond` or `Redirect` answer here) → WebSocket upgrade →
origin selection (pinning, canary, health, priority, affinity cookie, sticky hash, mode) → proxy with
retries and timeouts (`502`/`504`) → response rules → response decoration (CORS, rate-limit headers, cookies, header rules).

### Host Routing and Match Conditions

An endpoint can be limited to host names and to requests carrying particular headers, query parameters, or
cookies. Exact hosts beat wildcards, which beat "any host"; within a host tier, endpoints with conditions are
tried before endpoints without them.

```json
{
  "Identifier": "orders-v2",
  "Hosts": [ "api.example.com", "*.api.example.com" ],
  "MatchConditions": [
    { "Source": "Header", "Name": "x-api-version", "Operator": "Equals", "Value": "2" },
    { "Source": "Cookie", "Name": "beta", "Operator": "Present" }
  ],
  "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/orders/{id}" ] } },
  "OriginServers": [ "orders-v2-a", "orders-v2-b" ]
}
```

Operators: `Equals`, `NotEquals`, `Present`, `Absent`, `Prefix`, `Suffix`, `Contains`, `Regex`, `In`
(comma-separated list), and `Cidr` (v7.4.0: the value is an address inside one of the listed ranges), each
optionally `IgnoreCase`. Conditions read a header, query parameter, or cookie, and since v7.4.0 also the
`Method`, `Path`, `Host`, or `ClientIp`. Regular expressions run on .NET's non-backtracking engine where the
pattern allows it.

`MatchConditions` must all hold. For OR and NOT, an endpoint's `Match` (v7.4.0) holds a composable expression of
`All`, `Any`, and `Not` groups over the same conditions (at most 8 levels and 128 nodes), combined with
`MatchConditions` by AND:

```json
"Match": {
  "Any": [
    { "Condition": { "Source": "Header", "Name": "x-beta", "Operator": "Equals", "Value": "1" } },
    { "All": [
      { "Condition": { "Source": "ClientIp", "Operator": "Cidr", "Value": "10.0.0.0/8" } },
      { "Not": { "Condition": { "Source": "Cookie", "Name": "legacy", "Operator": "Present" } } }
    ] }
  ]
}
```

See [POLICIES.md, Match](docs/POLICIES.md#match).

### Header Rules

Add, set, or remove headers on the request to the origin or on the response to the client. Values can use
variables such as `{client_ip}`, `{request_id}`, `{identity}`, `{route:name}`, `{header:Name}`, and
`{timestamp}`. Blocked headers always win, and hop-by-hop headers cannot be targeted. `Host` is the exception:
a request rule that sets `Host` replaces the `Host` sent to the origin.

```json
"HeaderRules": [
  { "Phase": "Request", "Action": "Set", "Name": "x-client-ip", "Value": "{client_ip}" },
  { "Phase": "Request", "Action": "Set", "Name": "x-tenant", "Value": "{route:tenant}" },
  { "Phase": "Response", "Action": "Remove", "Name": "x-sb-origin-id" },
  { "Phase": "Response", "Action": "Set", "Name": "strict-transport-security", "Value": "max-age=31536000" }
]
```

### Preserving the Client Host

By default the origin receives its own `Hostname:Port` as `Host`. Set `"PreserveHost": true` on an endpoint
to send the client's `Host` instead, for origins that route by virtual host. A request header rule that sets
`Host` still wins, and a TLS origin keeps validating its certificate against `Connection.Tls.ServerName` or
its `Hostname`. WebSocket upgrades and gRPC calls follow the same rule. See
[POLICIES.md](docs/POLICIES.md#origin-host-header-and-preservehost).

### Per-Client Rate Limiting

A token bucket per client. The key can be the client IP (default), a header, cookie, query parameter, route
parameter, the authenticated identity, or one global bucket. Excess requests get `429` with `Retry-After`,
and responses carry `RateLimit-Limit`, `RateLimit-Remaining`, and `RateLimit-Reset`. Limits are per
Switchboard instance by default; with `"Scope": "Shared"` they are counted in the `SharedState` store (Redis or
PepperX) with a sliding window, so one limit holds across instances. `OnStoreFailure` (`LocalFallback` or
`FailOpen`) decides what happens when that store is unreachable.

```json
"RateLimit": {
  "Enabled": true,
  "PermitLimit": 100,
  "WindowSeconds": 60,
  "Burst": 20,
  "KeySource": "AuthIdentity"
}
```

This is separate from the per-origin `RateLimitRequestsThreshold`, which caps concurrent requests to protect
an origin.

### Trusted Proxies and Forwarded Headers

Behind a load balancer, list its addresses so Switchboard takes the client IP, scheme, and host from
`X-Forwarded-*` or `Forwarded`. Headers from anyone else are ignored, and a client-supplied
`X-Forwarded-For` is replaced with the real peer address. Switchboard sends `X-Forwarded-For`, `-Proto`,
`-Host`, and `-Port` to origins.

```json
"Forwarding": {
  "TrustedProxies": [ "10.0.0.0/8", "172.16.0.0/12" ],
  "TrustXForwardedHeaders": true,
  "TrustForwardedHeader": true,
  "SendXForwardedFor": true,
  "SendXForwardedProto": true,
  "SendXForwardedHost": true,
  "SendXForwardedPort": true
}
```

### CORS

Gateway routes send **no CORS headers** unless a policy is enabled (a breaking change in v6). Set a global
default in `Cors` and override it per endpoint with the endpoint's `Cors` (`null` inherits the global
policy). Switchboard answers preflights from the policy and adds `Access-Control-Allow-Origin` and
`Vary: Origin` to responses for permitted origins. The management API, `/openapi.json`, and `/swagger` keep
permissive CORS for the dashboard.

```json
"Cors": {
  "Enabled": true,
  "AllowedOrigins": [ "https://app.example.com", "https://*.example.com" ],
  "AllowedMethods": [ "GET", "POST", "PUT", "DELETE" ],
  "AllowedHeaders": [ "*" ],
  "ExposedHeaders": [ "RateLimit-Remaining" ],
  "AllowCredentials": true,
  "MaxAgeSeconds": 600
}
```

To restore the v5 allow-all behavior: `"Cors": { "Enabled": true, "AllowedOrigins": [ "*" ] }`.

### Built-in API Key Authentication

Protect an endpoint's `Authenticated` routes with API keys, without writing a callback. Keys can be listed in
configuration (plaintext or SHA-256 hash) or issued as credentials through the management API and scoped to
endpoints with `ApiKeyEndpoints` (requires a database).

```json
"Authentication": {
  "ApiKey": {
    "Enabled": true,
    "HeaderName": "x-api-key",
    "Keys": [ { "Name": "batch-job", "KeySha256": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08" } ],
    "UseCredentialStore": true,
    "StripFromRequest": true
  }
}
```

```bash
# Issue a key for two endpoints (the response's BearerToken is the API key)
curl -X POST http://localhost:9000/_sb/v1.0/credentials -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{ "UserGUID": "<user-guid>", "Name": "partner-acme", "IsReadOnly": true, "ApiKeyEndpoints": [ "orders-api", "catalog-api" ] }'
```

A credential with `ApiKeyEndpoints` is gateway-only: the management API rejects it with `401`. Keeping
gateway keys under a dedicated user per partner or application makes them easy to rotate and revoke.

### JWT Validation

Validate `Authorization: Bearer` JWTs signed with a shared HMAC secret or keys from a JWKS URL, check issuer,
audience, lifetime, and required claims, and forward claims to the origin as headers. Failures return `401`
with `WWW-Authenticate`; expired tokens return `TokenExpired`. API key and JWT can be enabled together (either
one succeeds), and `InvokeCallback` also runs your `AuthenticateAndAuthorize` callback afterwards.

```json
"Authentication": {
  "Jwt": {
    "Enabled": true,
    "JwksUrl": "https://login.example.com/.well-known/jwks.json",
    "ValidIssuers": [ "https://login.example.com/" ],
    "ValidAudiences": [ "orders-api" ],
    "RequiredClaims": { "scope": "orders.read" },
    "IdentityClaim": "sub",
    "ForwardClaims": { "sub": "x-user-id" },
    "AllowedAlgorithms": [ "RS256" ]
  },
  "InvokeCallback": false
}
```

### HTTP Basic Authentication

Protect staging sites and internal tools with user names and passwords. Only PBKDF2-SHA256 hashes are stored;
make one with `POST /_sb/v1.0/auth/basic/hash` or the dashboard's Authentication tab, so a plaintext password
never enters `sb.json`. Verified credentials are cached in memory so the slow hash runs once per credential, and a
failure answers `401` with `WWW-Authenticate: Basic realm="..."`. The `Authorization` header is removed before
the request is forwarded (`StripFromRequest`).

```bash
curl -X POST http://localhost:9000/_sb/v1.0/auth/basic/hash -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" -d '{ "Password": "correct horse battery staple" }'
```

```json
"Authentication": {
  "Basic": {
    "Enabled": true,
    "Realm": "Staging",
    "Users": [ { "Username": "alice", "PasswordHash": "pbkdf2-sha256$210000$<salt>$<hash>" } ]
  }
}
```

### Forward Authentication

Put an identity proxy (Authelia, oauth2-proxy, Authentik, or your own service) in front of any endpoint for single
sign-on, OIDC, or SAML, without Switchboard issuing tokens. Before proxying, Switchboard asks the service with the
client's `Authorization` and `Cookie` headers and `X-Forwarded-Method`/`Proto`/`Host`/`Uri`/`For`. A `2xx` lets the
request through and copies the headers you list (`Remote-User`, `Remote-Groups`) onto the origin request; client
copies of those headers are always removed, so they cannot be forged. Any other answer (a `401`, a `302` to the
login page) goes back to the client as the service sent it. An unreachable service is `503` and a slow one `504`
(fail closed). An optional short cache, keyed by a session cookie or header, saves a subrequest per request.

```json
"Authentication": {
  "ForwardAuth": {
    "Enabled": true,
    "Url": "http://authelia:9091/api/verify",
    "ResponseHeaders": [ "Remote-User", "Remote-Groups", "Remote-Email" ],
    "IdentityHeader": "Remote-User",
    "TimeoutMs": 3000,
    "CacheTtlSeconds": 15,
    "CacheKeyCookie": "authelia_session"
  }
}
```

Built-in methods are tried in the order API key, JWT, Basic, forward authentication, and the first success
authenticates the request; the identity drives `AuthIdentity` rate limits, affinity, history, and the auth context
header.

### IP Allow and Deny Lists

Evaluated against the resolved client IP (which honors trusted proxies). Rejected clients get `403`. For a
listener-wide list, use Watson's `AccessControl` on the listener (`Listeners.Http[]`).

```json
"IpFilter": { "Enabled": true, "Mode": "Allow", "Cidrs": [ "10.0.0.0/8", "2001:db8::/32" ] }
```

### Session Affinity and Pinning

Sticky sessions now use weighted rendezvous hashing, so an origin change moves only that origin's clients.
The key can come from any request attribute, and a signed cookie can pin a browser to the origin that served
it. Pinning rules send specific tenants or users to a specific origin before any other selection step.

```json
"StickySessionEnabled": true,
"Affinity": {
  "KeySource": "Cookie",
  "KeyName": "session",
  "Cookie": { "Enabled": true, "Name": "sb-affinity", "TtlSeconds": 3600, "Secure": true, "SameSite": "Lax" }
},
"PinningRules": [
  { "Name": "acme", "KeySource": "RouteParameter", "KeyName": "tenant", "Values": [ "acme" ], "Origin": "eu-1", "Fallback": "Pool" }
]
```

To spread keys rather than keep clients on their origin, use the `Hash` mode (7.4.0): `"LoadBalancing": "Hash"`
with `"LoadBalancingKey": { "KeySource": "Header", "KeyName": "x-tenant-id", "Fallback": "RoundRobin" }` sends each
tenant to the same origin on every instance, moves only an unavailable origin's tenants, and balances requests
without the header by the fallback mode. `FirstAvailable` sends everything to the first available origin in list
order. See [Hash load balancing](docs/LOAD_BALANCING.md#hash-load-balancing).

`Affinity.KeySource` applies only with `StickySessionEnabled`; the cookie works with or without it and is
marked `Secure` on HTTPS requests. Set the global `AffinityCookieSecret` to the same value on every instance
so they all honor the same cookies. See [LOAD_BALANCING.md](docs/LOAD_BALANCING.md) for how these layers fit the selection pipeline.

For origins that issue their own session ids, such as MCP servers, `Affinity.LearnFromResponseHeader` (for
example `Mcp-Session-Id`) records which origin issued each value and routes later requests carrying it back to
that origin while it is available, for `LearnedTtlSeconds` (default 300) after each use. A `DELETE` ends the
entry. Entries live in the `SharedState` store, so every instance sees them. When that origin drains, its existing
sessions (and clients holding an affinity cookie for it) keep reaching it for `Affinity.DrainTimeoutMs` (default
30000) while new sessions go elsewhere.

### Retries and Timeouts

```json
"MaxRetries": 2,
"RetryPolicy": {
  "RetryOnStatusCodes": [ 502, 503, 504 ],
  "BackoffBaseMs": 100,
  "BackoffMaxMs": 1000,
  "Jitter": true,
  "BudgetPercent": 20,
  "RespectRetryAfter": true,
  "MaxRetryAfterMs": 2000
},
"Timeouts": { "ConnectTimeoutMs": 2000, "ResponseHeadersTimeoutMs": 10000, "IdleTimeoutMs": 60000 }
```

Only idempotent methods are retried, never after response bytes reached the client, and never once part of a
streamed (chunked or large) request body was sent. The retry budget caps
retries at a percentage of recent requests so a struggling pool is not flooded. A connect or response-header
timeout on the last attempt returns `504 Gateway Timeout`; an idle timeout aborts a stalled stream or upload.
`TimeoutMs` does not limit how long a large body takes to transfer (see
[Large Request and Response Bodies](#large-request-and-response-bodies)).

`RetryPolicy.WaitForOriginMs` (7.4.0, default 0) holds a request that finds no available origin, checking again
every `WaitForOriginPollMs`, for up to that long (and no longer than `TimeoutMs`), so a rolling restart of a single
backend is a short delay instead of `502`s. Held requests count in `switchboard_origin_waits_total`. See
[Waiting for an origin](docs/LOAD_BALANCING.md#waiting-for-an-origin).

### Response Compression

```json
"Compression": { "Enabled": true, "Encodings": [ "Brotli", "Gzip" ], "Level": "Fastest", "MinSizeBytes": 1024 }
```

Text, JSON, XML, JavaScript, and SVG responses of at least `MinSizeBytes` are compressed with the first
offered encoding the client accepts. Chunked responses are compressed as they stream; server-sent events,
range responses, and bodies the origin already compressed are never touched. See
[POLICIES.md](docs/POLICIES.md#compression), including the note on BREACH before enabling it on pages that mix
user input with secrets.

### Maintenance Mode and Error Templates

Put one endpoint in maintenance without touching its origins, and replace the bodies of errors Switchboard
generates:

```json
"Maintenance": {
  "Enabled": true,
  "StatusCode": 503,
  "Body": "{ \"status\": \"maintenance\", \"requestId\": \"{request_id}\" }",
  "RetryAfterSeconds": 600
}
```

```json
"ErrorResponses": [
  { "StatusCode": 429, "ContentType": "application/json", "Body": "{ \"error\": \"{error}\", \"detail\": \"{description}\", \"requestId\": \"{request_id}\" }" },
  { "StatusCode": 502, "ContentType": "text/html", "Body": "<h1>Temporarily unavailable</h1><p>Reference {request_id}</p>" }
]
```

### Static Responses and Redirects

An endpoint can answer by itself, with no origin: set `Action` to `Respond` or `Redirect` (the default is `Proxy`).
Authentication, rate limits, CORS, header rules, and compression apply as usual. Bodies, headers, and locations are
templates: `{path}`, `{host}`, `{query:x}`, `{header:X}`, route parameters by name (`{rest}` for `/docs/{*rest}`), and
`{status}`; values are escaped for JSON or HTML bodies, stripped of line breaks in headers, and percent-encoded in a
`Location`, which can never become a redirect to another host. Such endpoints take no origins.

```json
{
  "Identifier": "robots",
  "Unauthenticated": { "ParameterizedUrls": { "GET": ["/robots.txt"] } },
  "Action": "Respond",
  "Respond": { "ContentType": "text/plain; charset=utf-8", "Body": "User-agent: *\nDisallow: /admin/\n" }
},
{
  "Identifier": "v1-retired",
  "Unauthenticated": { "ParameterizedUrls": { "GET": ["/v1/{*rest}"] } },
  "Action": "Respond",
  "Respond": { "StatusCode": 410, "ContentType": "application/json", "Body": "{ \"error\": \"v1 was retired\", \"path\": \"{path}\" }" }
},
{
  "Identifier": "docs-moved",
  "Unauthenticated": { "ParameterizedUrls": { "GET": ["/docs/{*rest}"] } },
  "Action": "Redirect",
  "Redirect": { "StatusCode": 301, "Location": "https://example.com/docs/{rest}", "PreserveQuery": true }
}
```

See [Action, Respond, and Redirect](docs/POLICIES.md#action-respond-and-redirect).

### Response Rules

`ResponseRules` replace an origin's final response (after retries and failover) before any of its body is sent: the
first rule whose status list (and optional header condition) matches answers with a static response, a redirect,
Switchboard's own error template, or forwards the request once to another origin. Intercepted responses are never
cached, and an intercepted `5xx` still counts toward passive health ejection. gRPC and WebSockets are not
intercepted.

```json
"ResponseRules": [
  { "Name": "friendly-404", "Match": { "StatusCodes": "404" },
    "Respond": { "StatusCode": 404, "ContentType": "text/html; charset=utf-8", "Body": "<h1>Not found</h1><p>{path}</p>" } },
  { "Name": "hide-errors", "Match": { "StatusCodes": "500-599" }, "Action": "Template" },
  { "Name": "legacy", "Match": { "StatusCodes": "501" }, "Action": "Forward", "Forward": { "Origin": "legacy-app" } }
]
```

See [ResponseRules](docs/POLICIES.md#responserules).

### Request History Redaction

Since v7.4.0, rules can delete, hash, mask, or replace headers, query parameters, the client address, the path, and
bodies before a request history record is stored. Global rules go in `RequestHistory.Redaction`; an endpoint's (or a
listener's) `History.Redaction` adds rules, or replaces the global ones with `ReplaceGlobalRules`:

```json
"RequestHistory": {
  "Redaction": {
    "Rules": [
      { "Target": "ClientIp", "Action": "Mask", "IPv4PrefixLength": 24, "IPv6PrefixLength": 48 },
      { "Target": "QueryParameter", "Name": "email", "Action": "Hash" },
      { "Target": "RequestHeader", "NamePattern": "^x-internal-", "Action": "Delete" }
    ],
    "HashKey": null
  }
}
```

`Hash` writes `hmac:` and 16 hex digits of a keyed HMAC-SHA256, so equal values still group; the key is `HashKey`
(masked by the API) or, when unset, derived from `Management.SecretEncryptionKey`. `Mask` stores `203.0.113.0/24`.
`Replace` takes a non-backtracking regular expression. Each record lists the rules that changed it in `Redactions`,
and the dashboard marks those values **Redacted**. The same rules apply to the slow request list, the client
breakdown, gateway log lines, and spans. Authorization, cookies, and API keys are always stored as `[redacted]`, with
or without rules. Details: [POLICIES.md](docs/POLICIES.md#redaction).

### Origin Health Checks and Connections

```json
{
  "Identifier": "orders-1",
  "Hostname": "orders-1.internal",
  "Port": 8080,
  "HealthCheckUrl": "/healthz",
  "HealthCheckRules": {
    "ExpectedStatusCodes": "200-299,301",
    "BodyContains": "ok",
    "Headers": { "x-health-token": "s3cret" },
    "HostHeader": "orders.internal",
    "Port": 9090,
    "TimeoutMs": 2000
  },
  "Connection": { "DnsRefreshSeconds": 60, "IdleConnectionSeconds": 90, "MaxConnections": 0, "Protocol": "Http11", "ProtocolFallback": true }
}
```

Connections to each origin are pooled and recycled every `DnsRefreshSeconds`, so a host name that moves to new
addresses is picked up without a restart. Switchboard does not follow origin redirects and does not store
origin cookies; both go back to the client.

With `"Connection": { "ExpandAddresses": true }`, a host name with several A/AAAA addresses (a headless
Kubernetes service, for example) becomes one instance per address, named `origin@address`, each with its own
health check, ejection, drain, and connections; `Host` and TLS keep the host name. Addresses that leave DNS
drain before they are removed. See [Origins expanded from DNS](docs/LOAD_BALANCING.md#origins-expanded-from-dns).

With `"Connection": { "Srv": { "Name": "_https._tcp.api.internal" } }` (7.4.0), the instances come from DNS SRV
records instead: one per target address and port (`origin@address:port`), the SRV priority as a failover tier and
the SRV weight as the instance's share, refreshed from the record's TTL. Switchboard queries the DNS servers itself
(the host's, or `Srv.Resolvers`), over UDP with TCP for truncated answers. See
[Origins discovered from DNS SRV](docs/LOAD_BALANCING.md#origins-discovered-from-dns-srv).

To take an origin out of rotation for maintenance without cutting requests in flight, drain it
(`POST /_sb/v1.0/origins/{id}/drain`, admin only), poll `GET .../drain` until `Idle` is true, and undrain it
afterwards. [LOAD_BALANCING.md](docs/LOAD_BALANCING.md#rolling-restart) has a rolling-restart script.

### HTTP/2, HTTP/3, and mTLS

Each `Listeners.Http` entry is Watson's `WebserverSettings` (plus an `Id`), so a listener's protocols and TLS
are configured there. Origins are reached over HTTP/1.1 unless the origin's `Connection.Protocol` says otherwise
(`Http2`, `Http3`, or `MatchClient`; see [POLICIES.md](docs/POLICIES.md#connection)).

```json
"Listeners": { "Http": [ {
  "Id": "secure",
  "Hostname": "*",
  "Port": 8443,
  "Ssl": {
    "Enable": true,
    "PfxCertificateFile": "./certs/server.pfx",
    "PfxCertificatePassword": "changeit",
    "MutuallyAuthenticate": true,
    "AcceptInvalidAcertificates": false
  },
  "Protocols": { "EnableHttp1": true, "EnableHttp2": true, "EnableHttp3": false },
  "AltSvc": { "Enabled": false }
} ] }
```

HTTP/2 is verified by tests over TLS and, with `EnableHttp2Cleartext`, as h2c on a plain-text listener.
HTTP/3 needs QUIC support from the runtime (libmsquic on Linux), is turned off by Watson when QUIC is
unavailable, and is not covered by tests. `MutuallyAuthenticate` requires a client certificate that chains to a
CA trusted by the host operating system: Watson 8.1.0 has no custom validation hook, and
`AcceptInvalidAcertificates` does not make self-signed client certificates work. Listener settings take effect after a restart. See
[POLICIES.md](docs/POLICIES.md#listener-protocols-http2-http3-and-mtls).

### Automatic TLS (ACME / Let's Encrypt)

Switchboard can get its listener certificate from Let's Encrypt, or any other ACME service, and renew it
before it expires. Turn it on with the `Acme` block. Step-by-step guides for every path (Let's Encrypt, wildcards
through DNS-01, on-demand TLS, the internal CA, your own certificate, trusting a root, troubleshooting) are in
[CERTIFICATES.md](docs/CERTIFICATES.md). The certificate is served on every HTTP listener with
`Ssl.Enable` true and no `PfxCertificateFile` (and on the management listener on the same terms); a listener
with its own `PfxCertificateFile` keeps it. Plain-HTTP listeners answer HTTP-01 challenges themselves.

```json
"Listeners": { "Http": [ { "Id": "default", "Hostname": "*", "Port": 443, "Ssl": { "Enable": true } } ] },
"Acme": {
  "Enable": true,
  "AcceptTermsOfService": true,
  "Email": "ops@example.com",
  "HostNames": [ "api.example.com", "www.example.com" ]
}
```

How it works:

- **Validation is HTTP-01 by default.** The ACME service fetches `http://{host}/.well-known/acme-challenge/{token}`
  on **port 80**, so every name must resolve to this server and port 80 must reach it. Switchboard runs a
  small plain-HTTP listener on `HttpChallengePort` (default 80) for this; every other request to it is
  redirected to HTTPS (`RedirectHttpToHttps`, default on) or answered with 404. With
  `"ChallengeType": "Dns01"` validation uses DNS instead (see [DNS-01 and wildcard certificates](#dns-01-and-wildcard-certificates)).
- **Which names.** `HostNames`, plus the exact host names your endpoints route on when
  `IncludeEndpointHosts` is on (the default). All names go on one certificate. Wildcards (`*.example.com`)
  need DNS-01 and are skipped with HTTP-01; IP addresses are always skipped, and no ACME service issues for
  single-label names such as `localhost`; skipped names come with a warning in the status. One certificate takes at most 100 names
  (Let's Encrypt's limit): `HostNames` (at most 100) come first, then endpoint host names in name order, and
  any past the 100th are left off with a warning and listed in `GET /acme` as `ExcludedHostNames`.
- **Renewal.** A certificate is renewed `RenewBeforeDays` (default 30) before it expires, or with a third of its
  lifetime left if that is sooner. With `UseRenewalInfo` the ACME service's suggested window is used instead
  (see [Renewal information](#renewal-information-ari-and-revocation)). The check runs every `CheckIntervalSeconds` (default 12 hours), and again
  soon after endpoint host names change. A failed attempt is retried after `RetryAfterFailureSeconds`
  (default 10 minutes) and the current certificate keeps being served. New certificates are used by new
  connections immediately, without a restart.
- **Before the first certificate** the listener serves a temporary self-signed certificate (marked
  *placeholder* in the status), so the server starts even when the ACME service cannot be reached.
- **Storage.** The ACME account key and the certificate are stored in the configuration database, encrypted
  with the same key as other secrets. Instances that share a database share the certificate: one that
  starts later uses the stored certificate instead of ordering another.
- **Staging first.** Let's Encrypt limits how many certificates you can get. Try your setup with
  `"DirectoryUrl": "https://acme-staging-v02.api.letsencrypt.org/directory"` (browsers will not trust those
  certificates), then remove `DirectoryUrl` to use production.
- **Other ACME services.** Set `DirectoryUrl`. Services that require external account binding (ZeroSSL,
  Google Trust Services) also need `ExternalAccountKeyId` and `ExternalAccountHmacKey`. For a private
  service (step-ca, Pebble), `TrustedCaCertificateFile` names a PEM file of CAs to trust for its own HTTPS.
- **Docker and port forwards.** Publish port 80 as well as the listener port, for example
  `-p 80:8080 -p 443:8443` with a TLS listener on port 8443, `"HttpChallengePort": 8080`, and
  `"HttpsRedirectPort": 443` so redirects point at the public port. The image's health check tries HTTP
  and then HTTPS.
- **Try it locally.** `Docker/compose.acme.yaml` layers Pebble (Let's Encrypt's test ACME server) onto the
  compose stack: `docker compose -f compose.yaml -f compose.acme.yaml up -d`. See
  [Automatic TLS demo](#automatic-tls-demo-pebble).

Status and renewing on demand are in the management API (`GET /_sb/v1.0/acme`,
`POST /_sb/v1.0/acme/renew`) and on the dashboard's **Settings** page. Two metrics are exported:
`switchboard_acme_renewals_total{result}` and `switchboard_acme_certificate_expiry_seconds`.

| Setting | Default | Notes |
|---|---|---|
| `Enable` | `false` | Turns on automatic TLS |
| `DirectoryUrl` | Let's Encrypt production | ACME directory URL |
| `AcceptTermsOfService` | `false` | Must be `true` to create the account |
| `Email` | none | Contact for expiry notices |
| `HostNames` | `[]` | Names to certify, at most 100 |
| `IncludeEndpointHosts` | `true` | Also certify endpoints' exact host names |
| `RenewBeforeDays` | `30` | 1 to 89 |
| `CheckIntervalSeconds` | `43200` | 10 to 86400 |
| `RetryAfterFailureSeconds` | `600` | 10 to 86400 |
| `HttpChallengePort` | `80` | Port of the challenge listener |
| `HttpChallengeHostname` | `*` | Address the challenge listener binds |
| `RedirectHttpToHttps` | `true` | Redirect other plain-HTTP requests |
| `HttpsRedirectPort` | `0` | Public HTTPS port for that redirect; `0` uses the first TLS listener's port. Set it behind a port forward or container mapping (for example `443` with the listener on `8443`) |
| `KeyType` | `EcdsaP256` | `EcdsaP256` or `Rsa2048` |
| `ExternalAccountKeyId`, `ExternalAccountHmacKey` | none | External account binding; the HMAC key is masked by the management API |
| `TrustedCaCertificateFile` | none | Extra CAs for the ACME service's HTTPS |
| `RequestTimeoutMs` | `30000` | Per request to the ACME service |
| `OrderTimeoutSeconds` | `180` | Whole order, from new order to download (DNS-01 adds `Dns.PropagationTimeoutSeconds`) |
| `ChallengeType` | `Http01` | `Http01` or `Dns01` (7.4.0) |
| `Dns` | provider `None` | DNS-01 provider and propagation settings (7.4.0), below |
| `UseRenewalInfo` | `false` | Renew in the window the ACME service suggests (ARI, 7.4.0) |

Changes to `Acme` take effect after a restart. The account and the certificate need the database's secret
key, so `Acme.Enable` generates one when none is configured, as the management API does.

The certificate is served with the intermediates from the ACME service's chain (leaf first, root never sent),
so clients that trust only the root can validate it. A full-chain `PfxCertificateFile` is served the same way.

#### DNS-01 and wildcard certificates

With `"ChallengeType": "Dns01"` (7.4.0), Switchboard proves control of each name by publishing a TXT record at
`_acme-challenge.{name}` through a DNS provider, waits until the record is visible, and then asks for
validation. Port 80 does not need to be reachable, and wildcard names such as `*.example.com` can be
certified (a wildcard and its base name share one record name; both values are published side by side).

```json
"Acme": {
  "Enable": true,
  "AcceptTermsOfService": true,
  "ChallengeType": "Dns01",
  "HostNames": [ "*.example.com", "example.com" ],
  "Dns": {
    "Provider": "Cloudflare",
    "Cloudflare": { "ApiToken": "..." }
  }
}
```

| Provider | Settings | Notes |
|---|---|---|
| `Cloudflare` | `Cloudflare.ApiToken`, optional `ZoneId`, `ApiUrl` | Token needs Zone DNS Edit (and Zone Read unless `ZoneId` is set). TTL is at least 60 |
| `Route53` | `Route53.AccessKeyId`, `SecretAccessKey`, optional `SessionToken`, `HostedZoneId`, `Region` (`us-east-1`), `Endpoint` | Signed with AWS Signature Version 4 (no AWS SDK). Without keys the `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, and `AWS_SESSION_TOKEN` environment variables are used. Needs `route53:ListHostedZones`, `ListResourceRecordSets`, `ChangeResourceRecordSets`, `GetChange` |
| `Rfc2136` | `Rfc2136.Server` (`host` or `host:port`), optional `Zone`, `TsigKeyName`, `TsigSecret` (base64), `TsigAlgorithm` (`hmac-sha256` or `hmac-sha512`) | Dynamic update (BIND, Knot, PowerDNS, Windows DNS with unsigned updates), signed with TSIG |
| `Webhook` | `Webhook.Url`, optional `BearerToken` | POSTs `{"fqdn":"_acme-challenge.example.com.","value":"..."}` to `{Url}/present` and `{Url}/cleanup` (the format of lego's `httpreq` provider) |

An application that embeds Switchboard can supply its own provider instead: implement
`Switchboard.Core.Acme.IDnsProvider` and set `SwitchboardHostOptions.DnsProvider` (see
[EMBEDDING.md](docs/EMBEDDING.md)).

| `Dns` setting | Default | Notes |
|---|---|---|
| `Provider` | `None` | `Cloudflare`, `Route53`, `Rfc2136`, or `Webhook` |
| `RecordTtlSeconds` | `60` | 1 to 86400 |
| `PropagationTimeoutSeconds` | `120` | 0 to 3600; how long to wait for the record to be visible before asking for validation anyway |
| `PropagationPollSeconds` | `5` | 1 to 300 |
| `SkipPropagationCheck` | `false` | Ask for validation as soon as the record is written |
| `Resolvers` | `[]` | Name servers to check (`host` or `host:port`, at most 10); empty asks the zone's authoritative name servers directly |
| `FollowCname` | `true` | When `_acme-challenge.{name}` is a CNAME (delegated validation), publish at its target |
| `RequestTimeoutMs` | `15000` | Per request to the DNS provider |

Provider secrets (`ApiToken`, `SecretAccessKey`, `SessionToken`, `TsigSecret`, `BearerToken`) are masked in
`GET /settings` and kept when a masked value is sent back, like the other secrets; in `sb.json` they are stored
as written, so protect the file (or use the Route 53 environment variables). Each record is removed after
validation. The propagation check uses UDP with TCP fallback and never fails an order by itself: after the
timeout a warning is logged and validation is requested anyway. With DNS-01 the plain-HTTP listener is started
only for `RedirectHttpToHttps`.

#### Renewal information (ARI) and revocation

With `"UseRenewalInfo": true` (7.4.0), Switchboard asks the ACME service when to renew each certificate
(ACME Renewal Information, RFC 9773; Let's Encrypt and Pebble offer it). It renews at a random time inside the
suggested window, asks again when the service's `Retry-After` allows (by default every 6 hours), and names the
certificate it replaces in the new order. A window that is already in the past means "replace now": the
service signals revoked certificates (or ones about to be revoked) this way, and Switchboard renews at once.
The window and the time chosen in it are stored in the database, so instances that share it renew once, at the
same time. When the service offers no renewal information, or it cannot be fetched, renewal falls back to
`RenewBeforeDays`; a failure never affects the certificate being served. `GET /acme` reports the window
(`RenewalInfo`) and why the next renewal happens (`NextRenewalReason`).

OCSP stapling is not available: Switchboard builds certificate contexts offline, so it does not fetch or staple
OCSP responses. Let's Encrypt has also stopped running OCSP responders;
revocation is detected through renewal information instead.

#### Per-name certificates, on-demand TLS, and the internal CA

7.4.0 adds the `Certificates` section: a certificate per host name, chosen during each TLS handshake from the name
the client sends (SNI). Off by default; listeners keep their `PfxCertificateFile` or `Acme` certificate as the
fallback for every name without one of its own.

- **One certificate per name.** `Certificates.HostNames` (up to 1,000 names, wildcards and IP addresses included)
  gives each name its own certificate, issued at startup and renewed on its own schedule, from ACME (with the
  challenge type in `Acme`) or the internal CA, chosen by `Issuer` and `IssuerRules` (`*.internal`, `localhost`,
  `IP`, CIDR blocks). One failing name holds up no other.
- **On-demand TLS.** With `OnDemand.Enable`, a name with no certificate gets one during its first handshake, if a
  gate allows it: `AllowedNames` patterns, an `AskUrl` that must answer `200` for `?domain={name}`, and (embedded)
  `SwitchboardHostOptions.OnDemandTlsAllowed`. With no gate, only names a rule sends to the internal CA are issued.
  Rate limits (`MaxIssuancesPerMinute`, `MaxConcurrentIssuances`), negative caching, and `MaxCertificates`
  (least recently used on-demand certificates are evicted) bound the cost. This is how SaaS customer domains
  (a CNAME to your edge) get certificates.
- **Internal CA.** `InternalCa.Enable` creates a root (stored once in the database, encrypted) and a rotating
  intermediate with optional name constraints (`PermittedNames`), and issues short-lived certificates for
  `localhost`, internal names, and IP addresses. TLS listeners with no certificate of their own get one for
  `localhost` and loopback. Download the root from the dashboard or `GET /_sb/v1.0/tls/root-ca` and trust it once.
- **Shared and renewed.** Certificates live in the `tls_certificates` table, so every instance on the database
  serves them. Internal certificates renew with a third of their lifetime left; ACME ones as the `Acme` certificate
  does (with `UseRenewalInfo`, in the ACME service's window).

```json
"Certificates": {
  "HostNames": [ "shop.example.com", "localhost" ],
  "IssuerRules": [ { "Pattern": "localhost", "Issuer": "Internal" } ],
  "OnDemand": { "Enable": true, "AskUrl": "http://tenants.internal:8080/tls/allowed" },
  "InternalCa": { "Enable": true }
}
```

The dashboard's **Certificates** page lists stored certificates (search, filters, paging), renews or deletes one,
and downloads the root; the management API has `GET /tls`, `GET /tls/root-ca`, and `/tls/certificates`
([REST_API.md](docs/REST_API.md#per-name-certificates-tls)). Metrics:
`switchboard_tls_certificate_selections_total{result}`, `switchboard_tls_on_demand_total{result}`, and
`switchboard_tls_certificate_issuances_total{issuer,result}`. Every field is in
[POLICIES.md](docs/POLICIES.md#listener-certificates-certificates); the how-to is
[CERTIFICATES.md](docs/CERTIFICATES.md).

---

## Management API & Dashboard

Switchboard includes a comprehensive management system with a RESTful API and web-based dashboard for runtime configuration and monitoring.

### Enabling the Management API

Add the following to your `sb.json`:

```json
{
  "Database": {
    "Type": "Sqlite",
    "Filename": "switchboard.db"
  },
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-secure-token-here",
    "RequireAuthentication": true
  }
}
```

Once enabled, access the API on the management listener (`Management.Port`, default 9000) at
`http://localhost:9000/_sb/v1.0/`:

```bash
# List origin servers
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/origins

# Create a new origin
curl -X POST -H "Authorization: Bearer your-token" \
  -H "Content-Type: application/json" \
  -d '{"Identifier":"api-1","Hostname":"api.example.com","Port":443,"Ssl":true}' \
  http://localhost:9000/_sb/v1.0/origins

# Check system health
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/health

# Live origin server health (uptime, rolling check history, last error) for all origins
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/origins/health

# Live health for a single origin by GUID
curl -H "Authorization: Bearer your-token" \
  http://localhost:9000/_sb/v1.0/origins/{guid}/health

# Drain an origin (admin only), check what is still in flight, then undrain it
curl -X POST -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/origins/api-1/drain
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/origins/api-1/drain
curl -X POST -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/origins/api-1/undrain
```

The management API also exposes endpoints that back the dashboard's overview, settings, and
operations surfaces:

```bash
# Bucketed request activity for the activity chart
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/history/timeseries?intervalMinutes=60"

# Read the full server configuration (secrets masked) plus restart-required metadata
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/settings

# Update configuration (runtime-editable fields apply immediately; others need a restart)
curl -X PUT -H "Authorization: Bearer your-token" -H "Content-Type: application/json" \
  -d @settings.json http://localhost:9000/_sb/v1.0/settings

# Validate the current configuration (or a proposed one in the request body)
curl -X POST -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/config/validate

# Gracefully restart the server (returns 202, then exits so a supervisor can restart it)
curl -X POST -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/system/restart
```

#### Listing collections

Every collection route (`/origins`, `/origins/health`, `/endpoints`, `/routes`, `/mappings`, `/rewrites`,
`/headers`, `/users`, `/credentials`, `/history`, `/listeners`, `/tcp-endpoints`, `/tcp-endpoints/status`,
`/tcp-sessions`, `/tcp-sessions/active`, `/management-history`, and `/analytics/slow-requests`) returns one page in
an envelope, never an unbounded array:

```json
{
  "Success": true, "MaxResults": 100, "Skip": 0, "ContinuationToken": "c2IxOm9yaWdpbi1i",
  "EndOfResults": false, "TotalRecords": 250, "RecordsRemaining": 150, "TotalMs": 2.1,
  "Objects": [ ... ]
}
```

Page size is `maxResults` (default 100, clamped to 1-1000). Page with `skip`, or pass the previous page's
`ContinuationToken` as `continuationToken` until `EndOfResults` is true. Sort with `ordering`
(`CreatedDescending` by default, `CreatedAscending`, `NameAscending`, `NameDescending`), narrow with `search`,
`createdAfterUtc`, `createdBeforeUtc`, and per-collection filters such as `endpoint`, `method`, `active`, or
history's `status` and `success`. Each collection also accepts the same query as a JSON body at
`POST .../enumerate`:

```bash
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/origins?maxResults=25&ordering=NameAscending&search=api"

curl -X POST -H "Authorization: Bearer your-token" -H "Content-Type: application/json" \
  -d '{"MaxResults":25,"Ordering":"NameAscending","Search":"api"}' \
  http://localhost:9000/_sb/v1.0/origins/enumerate
```

A malformed parameter returns `400` naming it. The pre-v6 `take`, `count`, `start`, and `end` parameters and
the `/history/recent` and `/history/failed` routes were removed. In the .NET client, the list methods are
`EnumerateAsync(query)` returning `EnumerationResult<T>`. See
[REST_API.md](docs/REST_API.md#enumeration) for the full parameter list, ordering rules, and the maximum sizes of
lists embedded in endpoints and credentials.

See [REST_API.md](docs/REST_API.md) for complete API reference.

### Management Authentication

Every management call sends `Authorization: Bearer <token>`, where the token is one of:

- **The admin token** (`Management.AdminToken`), compared in constant time.
- **A credential's bearer token.** Credentials belong to users. Read-only credentials can only read, and
  credentials with `ApiKeyEndpoints` are gateway API keys that the management API refuses.
- **A sign-in session token** from `POST /_sb/v1.0/login`, for a user with a password.

**Default credentials.** On first start (an empty database) Switchboard creates the administrator `admin`
with email `admin@switchboard`, password `password`, and a credential with the bearer token `sbadmin`
(also the default `Management.AdminToken`). These defaults are public: change the password and the admin
token, and regenerate or delete the default credential, before exposing Switchboard. The server logs a
warning at startup while `admin` still has the password `password`. The first start logs one warning naming the
account; Switchboard never writes the password or the token to standard output or to its log.

**Password sign-in.** Other users have no password until an administrator sets one. Set one with the admin
token, then sign in:

```bash
# Set a password (administrators only; 8 to 256 characters). Ends the user's sessions.
curl -X PUT -H "Authorization: Bearer your-token" -H "Content-Type: application/json" \
  -d '{"Password":"choose-a-long-password","MustChangePassword":false}' \
  http://localhost:9000/_sb/v1.0/users/{guid}/password

# Sign in with a username or email address; the response's Token is a session token
curl -X POST -H "Content-Type: application/json" \
  -d '{"Username":"admin","Password":"choose-a-long-password"}' \
  http://localhost:9000/_sb/v1.0/login

# Use the session, change your own password, and sign out
curl -H "Authorization: Bearer sbs_..." http://localhost:9000/_sb/v1.0/me
curl -X PUT -H "Authorization: Bearer sbs_..." -H "Content-Type: application/json" \
  -d '{"CurrentPassword":"choose-a-long-password","NewPassword":"another-long-password"}' \
  http://localhost:9000/_sb/v1.0/me/password
curl -X POST -H "Authorization: Bearer sbs_..." http://localhost:9000/_sb/v1.0/logout
```

`POST /users/{guid}/password/reset` gives a user a random 16-character temporary password and sets
`MustChangePassword`; until they change it, their session can only call `GET /me`, `PUT /me/password`, and
`POST /logout` (everything else returns `403 PasswordChangeRequired`). Passwords are stored as salted
PBKDF2-HMAC-SHA256 hashes (210,000 iterations) and are never logged or returned; user create and update
ignore any password field. A wrong username and a wrong password give the same `401`, and after 10 failed
attempts in 5 minutes from one address or for one username, sign-in returns `429` with `Retry-After`.

**Sessions** are opaque tokens kept in memory (only their SHA-256 hashes), so they end on restart and are
not shared between instances. A session has its user's permissions, including `IsAdmin`, and lasts
`Management.SessionLifetimeMinutes` (default 480, from 5 to 10080). It also ends on logout, when an
administrator sets or resets the user's password, when the user changes their password (other sessions
only), and when the user is deactivated or deleted.

**Token reveal.** Credential tokens are stored encrypted (AES-256-GCM, random nonce per token) when a
credential is created or regenerated, so an administrator can read one again with
`POST /_sb/v1.0/credentials/{guid}/reveal`. Every reveal is logged with who revealed which credential; the token itself is never logged.
Credentials created before this release have no encrypted copy and return `409`; regenerate them to make
their tokens revealable.

**Encryption key.** The key is `Management.SecretEncryptionKey`: base64 of at least 32 random bytes,
masked by the settings API, restart required. Leave it unset and Switchboard generates one on first start
and writes it into `sb.json`, logging that it did. If the settings file cannot be written, a warning says
that tokens stored now cannot be revealed after a restart; set the key yourself in that case (for example
from `openssl rand -base64 32`). The sample settings in `Docker/` use the all-zero placeholder
`AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=` so the demo starts the same way every time; anyone who knows
that value can decrypt stored tokens, so the server logs a warning while it is in use, and you must replace it
before storing real credentials. Keep the key with your backups: if it changes, authentication is
unaffected but stored tokens can no longer be revealed until their credentials are regenerated.

Administrator-only routes (setting and resetting passwords, revealing tokens) accept the admin token, or a
session or non-read-only credential of a user with `IsAdmin`. Sign-in attempts are counted by the
`switchboard_management_logins_total` metric, labelled by `result` (`success`, `failure`, `inactive`,
`throttled`, `bad_request`).

### Running the Dashboard

The web dashboard is the primary way to operate a Switchboard server. It has:

- an overview with KPI cards and a request-activity chart;
- pages to create, edit, and delete origins, HTTP endpoints, TCP endpoints, routes, users, credentials, blocked
  headers, and URL rewrites, with a **Config** pill on anything defined in the settings file (shown read-only);
- a read-only Listeners page, and origin drain and undrain actions;
- live origin health: a status badge and a bar histogram of recent checks per origin, and a detail view with
  uptime, consecutive counts, last error, check timestamps, and DNS instances;
- the Analytics page, which opens on Traffic and has the request history, TCP session, and management API
  history tabs ([Analytics](#analytics));
- a settings editor that marks the changes that need a restart, a server restart button, an OpenAPI-driven API
  Explorer, and a first-run setup wizard.

Every control has a hover tooltip. The dashboard ships in fourteen languages: English, Spanish, Portuguese,
French, Italian, German, Mandarin, Cantonese, Japanese, Russian, Malay, Hindi, Arabic, and Persian (the last two
with right-to-left layout). It has light and dark themes. Sign in with email `admin@switchboard` and password
`password`, or with the admin bearer token `sbadmin` (the defaults on a fresh install), against the management
listener (`http://localhost:9000` by default). See [dashboard/README.md](dashboard/README.md) for architecture
and conventions.

#### Development Mode

```bash
cd dashboard
npm install
npm run dev
```

Access the dashboard at `http://localhost:5173`

#### Production Build

```bash
cd dashboard
npm run build
```

The built files are in `dashboard/dist/` and can be served by any static file server.

#### Docker

```bash
cd Docker
docker compose up -d
```

The dashboard will be available at `http://localhost:3000`

See [docs/DASHBOARD-GUIDE.md](docs/DASHBOARD-GUIDE.md) for the complete user guide.

### Database Configuration

Switchboard supports two databases: **SQLite** (the default) and **PostgreSQL**. MySQL and SQL Server were
removed in v6.0.0; a settings file that still names `Mysql` or `SqlServer` stops the server at startup with a
message saying so. Switchboard does not convert data between databases, so move any data you need into SQLite
or PostgreSQL before upgrading.

| Database | Configuration |
|----------|---------------|
| **SQLite** (default) | `"Type": "Sqlite", "Filename": "switchboard.db"` |
| **SQLite in memory** (7.1.0) | `"Type": "Sqlite", "Filename": ":memory:"` |
| **PostgreSQL** | `"Type": "Postgres", "Hostname": "...", "Port": 5432, ...` |

With `"Filename": ":memory:"` nothing is written to disk and nothing survives a restart: configuration, users,
credentials, history, and analytics are all gone when the process exits. It suits an application that embeds
Switchboard and defines its configuration in code ([docs/EMBEDDING.md](docs/EMBEDDING.md#configuration-in-code)),
and a throwaway test server. On a standalone server with the management API on, the server logs a warning at
startup, because changes made through the API or the dashboard look saved and are lost at the next start.

Example PostgreSQL configuration:

```json
{
  "Database": {
    "Type": "Postgres",
    "Hostname": "localhost",
    "Port": 5432,
    "DatabaseName": "switchboard",
    "Username": "switchboard",
    "Password": "your-password",
    "Ssl": false
  }
}
```

See [docs/MIGRATION.md](docs/MIGRATION.md) for migration guide and detailed configuration options, and
[docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md) for the upgrade from v6 to v7.

To run several Switchboard instances on one PostgreSQL database behind a shared address (keepalived, Kubernetes,
or a cloud load balancer), see [docs/HIGH_AVAILABILITY.md](docs/HIGH_AVAILABILITY.md).

### Request History

Track and analyze requests passing through Switchboard:

```json
{
  "RequestHistory": {
    "Enable": true,
    "CaptureRequestBody": false,
    "CaptureResponseBody": false,
    "MaxRequestBodySize": 65536,
    "MaxResponseBodySize": 65536,
    "RetentionDays": 7,
    "MaxRecords": 10000,
    "CleanupIntervalSeconds": 3600,
    "QueueCapacity": 10000,
    "BatchSize": 100,
    "BatchMaxWaitMs": 50
  }
}
```

Records are written by a background writer from a bounded queue (`QueueCapacity`, default 10000); when the
queue is full a record is dropped rather than slowing the request. The writer stores up to `BatchSize`
records (default 100, 1 to 1000) in one transaction, waiting at most `BatchMaxWaitMs` (default 50, 0 to
10000) for a batch to fill. These three settings are read at startup. An endpoint's `History` policy can sample
or turn off recording for that endpoint (`{ "Enabled": true, "SampleRate": 0.1, "AlwaysRecordErrors": true }`),
and `switchboard_history_records_total` counts records by outcome. A listener's `History`
(`Listeners.Http[].History`) is the default for endpoints served on it that set none. Each record has the
`ListenerId` of the HTTP listener that received it. See [POLICIES.md](docs/POLICIES.md#history). `Redaction`
(v7.4.0) deletes, hashes, masks, or rewrites values before they are stored; see
[Request History Redaction](#request-history-redaction).

A cleanup deletes records older than `RetentionDays` and then the oldest records beyond `MaxRecords` (0 turns either
off), 60 to 90 seconds after startup and then every `CleanupIntervalSeconds` (60 to 86400). It yields to the
history writers: each delete statement is sized to take about 75 ms (50 to 5,000 rows, adapted to the measured
rate) and is its own short transaction, after each one the cleanup waits at least twice as long as the statement
took, and it pauses while any history writer queue (request, TCP session, or management history) is more than a
quarter full. Recording history therefore comes first, and a large backlog can take a while to trim: on a SQLite
database bind-mounted into Docker Desktop on macOS it deletes about 700 rows a second, so two million excess rows
took about 70 minutes while 300 requests a second kept arriving. Between runs the table can grow by one interval's worth of
records over `MaxRecords`.

Query history via API:

```bash
# Get the 100 most recent requests (newest first is the default ordering)
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/history?maxResults=100"

# Get failed requests
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/history?success=false"

# 4xx responses except 404 for one endpoint
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/history?endpoint=orders-api&status=4xx,!404"

# Get statistics
curl -H "Authorization: Bearer your-token" \
  http://localhost:9000/_sb/v1.0/history/stats
```

### Analytics

Switchboard records every gateway request and every TCP connection into per-minute rollups, with no telemetry
stack needed: counts, bytes, status classes, and histograms of total time, time to first byte, origin time,
gateway overhead, and connection setup, by listener, protocol, endpoint, TCP endpoint, and origin. The rollups are
kept in four tiers (1, 15, 60, and 360 minutes; 26 hours, 8 days, 35 days, and 90 days by default) in the
configured database, and several instances on one database merge. Gauges (open connections, origin health,
queues, process resources) are sampled every minute, slow requests are kept apart, and TCP connections and
management API calls have their own history. Recording allocates nothing per request and is never sampled.

The dashboard's **Analytics** page reads it: Traffic, Protocols, Latency, Errors, Throughput, Hotspots,
Connections, TCP, Origins, Resilience, Policies, Security, Instances, and Live, next to the Request History, TCP
Sessions, and Management API tabs. Every chart clicks through to the matching history.

```json
{
  "Analytics": {
    "Enable": true,
    "FlushIntervalSeconds": 15,
    "MaxSeries": 2000,
    "CaptureClients": true,
    "SlowRequestThresholdMs": 1000,
    "ExcludePaths": [ "/healthz" ]
  }
}
```

Every setting applies without a restart except `InstanceId` and `RecorderStripes`; the dashboard's Settings page
edits them. The database grows with the number of active series: at the default retention about 0.45 GB for 50
series and 1.6 GB for 200 on one instance (see [storage sizing](docs/ANALYTICS.md#storage-sizing)).

```bash
# Requests per listener over the last hour
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/analytics/series?range=hour&metric=requests&groupBy=listener"

# The slowest endpoints of the day by p99 time to first byte
curl -H "Authorization: Bearer your-token" \
  "http://localhost:9000/_sb/v1.0/analytics/breakdown?range=day&groupBy=endpoint&latency=ttfb&orderBy=p99"

# What this instance is doing now
curl -H "Authorization: Bearer your-token" http://localhost:9000/_sb/v1.0/analytics/live
```

OpenTelemetry instruments about the recorder itself (`switchboard_analytics_*`: series, overflow, stored bytes,
flushes and their duration, sampler runs, slow requests dropped) feed the **36 Instances and analytics recorder**
Grafana dashboard. [ANALYTICS.md](docs/ANALYTICS.md) is the full reference: what is recorded, timings per protocol,
tiers, percentiles, every route and setting, storage sizing, overhead, and troubleshooting.

---

## Observability

Switchboard instruments its request hot path with **OpenTelemetry** and exports **metrics and traces**
over OTLP. The `docker compose` stacks bundle a pre-configured backend (OpenTelemetry
Collector, Prometheus, Tempo, Loki, and Grafana), so the dashboards work without manual setup.

### What's exported

- **Metrics**: request rate/latency (histogram) and body sizes by endpoint; per-origin request counts,
  active/pending load, health (`up`), ejections, EWMA latency, and uptime ratio; load-balancer selections;
  retries and failovers; gateway rejections by reason; per-client rate-limit rejections, retry-budget
  exhaustion, built-in authentication failures, timeouts by phase, pinned requests, and WebSocket
  connections and bytes; certificate expiry, ACME renewals, and (7.4.0) TLS certificate selections, on-demand
  TLS decisions, and per-name issuances; and build/config info. Series are labeled only by
  bounded values (endpoint, origin, method, status code, reason), never by raw path or client IP.
- **HTTP server metrics from Watson**: Switchboard also subscribes to the webserver's built-in `Watson`
  meter: `http.server.request.duration` by route/method/status, active requests, connections, bytes in and
  out, uptime, and route/auth counters. Proxied traffic has no route template; the management API does.
- **Histogram buckets**: latency histograms use seconds-scale buckets from 1 ms to 60 s and body-size
  histograms use 64 B to 64 MiB, so p50/p95/p99 are accurate. Embedders can change them through
  `SwitchboardTelemetry.DurationBucketBoundariesSeconds` and `SizeBucketBoundariesBytes` before telemetry
  starts.
- **Traces**: one span per proxied request (`proxy {endpoint}`) with the endpoint, origin, method, and
  status attributes, nested under Watson's server span for the request; the W3C `traceparent` header is
  propagated to the origin so it can continue the trace.
- **Logs**: collected from Switchboard's log files by the Collector's filelog receiver and shipped to Loki.
- **Redaction**: with [request history redaction](#request-history-redaction) rules (v7.4.0), the client address,
  path, and query string on spans and in gateway log lines are redacted the same way as in request history.

### Enabling it

Telemetry is **off by default** in a standalone build and **on** in the bundled Docker stacks. Turn it on
by setting the `Telemetry` block in `sb.json` (or from the dashboard under **Settings → Telemetry &
Observability**, or the management API), pointing OTLP at your collector:

```json
"Telemetry": {
  "Enable": true,
  "ServiceName": "switchboard",
  "Metrics": { "Enable": true, "ExportIntervalMs": 15000 },
  "Traces": { "Enable": true, "SamplingRatio": 1.0, "PropagateToOrigin": true },
  "Logs": { "Enable": true, "MinimumSeverity": 1 },
  "Otlp": { "Endpoint": "http://otel-collector:4317", "Protocol": "grpc", "TimeoutMs": 10000, "Headers": null }
}
```

Set `"GrafanaUrl": "http://localhost:3001"` (your Grafana's address) to give every Analytics chart an *Open in
Grafana* link to the matching dashboard panel, with the chart's time range and filters; without it the links are
hidden. Most fields require a restart to rewire the exporters; `Traces.PropagateToOrigin` and `GrafanaUrl` apply
live. The OTLP
`Headers` value is treated as a secret and masked by the management API. In the Docker stack Prometheus scrapes the
Collector.

### Scraping Switchboard directly (Prometheus)

Since v7.4.0 Switchboard can also serve its metrics itself, for a Prometheus without an OpenTelemetry Collector.
Turn on `Telemetry.Metrics.Prometheus` (restart required; it does not need `Telemetry.Enable`):

```json
"Telemetry": {
  "Metrics": { "Prometheus": { "Enable": true, "Path": "/metrics", "RequireAuthentication": true } }
}
```

The management listener then answers `GET /metrics` (port 9000 by default, at the root rather than under the API
base path) in the Prometheus text format 0.0.4. With `RequireAuthentication` (the default) a scrape needs a
management bearer token, which can be a read-only credential; set it to false to serve the metrics to anyone who can
reach the management port. The metric and label names are the ones the Collector exports in the Docker stack
(`switchboard_requests_total`, `switchboard_request_duration_seconds_bucket`, `http_server_request_duration_bucket`,
with `service_instance_id` on every series), so the provisioned Grafana dashboards work against either source; scrape
one or the other, not both. `Docker/telemetry/prometheus.yaml` has a commented scrape job, and
[REST_API.md](docs/REST_API.md#prometheus-metrics) describes the endpoint. Scrapes are not recorded in management
history. An embedding application can get the same text with `SwitchboardDaemon.GetPrometheusMetrics()`.

### Accessing Grafana

After `docker compose up -d`, give the containers a few seconds, then:

1. Open **http://localhost:3001**. You are **not** prompted to log in: the stack enables anonymous
   access with the Admin role. (If you later disable anonymous access, Grafana's default login is
   `admin` / `admin`.)
2. The Prometheus, Tempo, and Loki data sources are already wired up, so there is nothing to configure.
3. Open **Dashboards** → the **Switchboard** folder and start with **00 Overview**. Every dashboard has an
   *Overview* link and *HTTP*, *TCP*, and *Shared* menus (top right) to the dashboards in the other folders;
   the links keep the time range, and links within a folder keep the variables.
4. **Panels start empty.** They fill once traffic flows through the proxy and the first export/scrape
   interval elapses (~15 s). Generate some traffic (for example
   `curl http://localhost:8000/` a few times, or the `LoadGenerator` project), then refresh.
5. For traces and logs, use **Explore** (compass icon): pick **Tempo** to find spans (service
   `switchboard`) or **Loki** to query logs (`{service_name="switchboard"}`); you can pivot from a trace
   to its logs and back.

### Grafana dashboards

The dashboards are provisioned from `Docker/telemetry/grafana/dashboards/switchboard/` into four folders, one
subdirectory each, so HTTP endpoints and TCP endpoints each have a complete set:

| Folder | Dashboard (UID) | Answers |
|---|---|---|
| **Switchboard** | **00 Overview** (`sb-overview`) | Is everything healthy right now? HTTP requests and TCP connections per listener, errors, bandwidth, latency, origin fleet state, rejections, retries, and instances. Start here. |
| **Switchboard / HTTP** | **10 HTTP traffic and endpoints** (`sb-traffic`) | Which endpoint is slow or failing? Requests, status codes, latency, and body bytes per listener and endpoint: a scorecard, top-N panels, a latency heatmap, and compression. |
| | **11 HTTP latency** (`sb-http-latency`) | Total time with p50, p95, p99, p99.9, and average per listener, endpoint, and origin. Time to first byte and connection setup (client TLS, origin DNS, connect, TLS) are measured by analytics only; the panels say where to read them. |
| | **12 HTTP gateway** (`sb-gateway`) | What is the gateway answering itself and why (400 to 505 by policy), timeouts, retries, origin protocol negotiation, HTTP/3 downgrades, request decompression, Watson's HTTP layer, ACME, response transforms (response, event, and chunk), response modes by requested and resolved, and the hook buffer budget (bytes held, rejections by kind). |
| | **13 WebSockets, SSE, and gRPC** (`sb-http-streams`) | WebSocket tunnels: upgrades, open tunnels, bytes, and lifetimes. SSE and gRPC have no per-stream metric; the dashboard says where to look. |
| **Switchboard / TCP** | **20 TCP overview** (`sb-tcp-overview`) | Active connections per listener, TCP endpoint, and origin; connections accepted and rejected; connect success rate; close outcomes; bandwidth by direction. |
| | **21 TCP connections** (`sb-tcp-connections`) | Upstream connect latency (p50, p95, p99, p99.9), close reasons as a 100% stacked area, a session duration heatmap, and the bytes-per-connection distribution. |
| | **22 TCP origin saturation and failover** (`sb-tcp-origins`) | Per TCP origin: active connections against health, ejection, and drain; dial failures by reason; failovers from one origin to another. |
| **Switchboard / Shared** | **30 Origins** (`sb-origins`) | Which backends need attention? A *needs attention* table, every origin with health, load, errors, and latency, top-N outliers, per-origin timelines, and TCP origin connections. An *Origin type* variable picks HTTP or TCP origins. |
| | **31 Origin detail** (`sb-origin`) | Everything about one origin (click any origin in the tables): health, errors, latency, saturation, routing share, failed and slow traces, and its TCP connections. |
| | **32 Load balancing and resilience** (`sb-resilience`) | How traffic is split and failures absorbed: HTTP split, retries, failovers, retry budget, timeouts, pinning, and affinity; TCP split, failovers, dial failures, and drains. |
| | **33 Policies and security** (`sb-policies`) | Per-client rate limiting, built-in API key and JWT auth failures, IP filtering, maintenance `503`s, and CORS. |
| | **34 Response cache** (`sb-cache`) | Hit ratio, stores, bytes served, not-stored reasons, and purges. |
| | **35 Traces and logs** (`sb-troubleshooting`) | Failed and slow requests and TCP accept spans from Tempo, warning and error logs and TCP connection logs from Loki, log-derived policy events, and request history records by outcome. |
| | **36 Instances and analytics recorder** (`sb-instances`) | Instances and versions, configuration size, Watson server state, the shared state store (operations, latency, shared rate limit failures, learned affinity), request history records, and the analytics recorder (series, overflow, stored and recorder bytes, flushes and flush duration, gauge sampler runs, slow requests dropped). |

Every dashboard has the *Instance*, *Listener* (limited to the folder's protocol), *Endpoint* or *TCP endpoint*,
and *Origin* variables, and every panel carries a hover description explaining how to read it. The UIDs of the
dashboards that moved from the v6 layout are unchanged, so existing links and bookmarks still open them.
The dashboard's **Observability** page links to each one.

`Docker/telemetry/check-dashboards.py` checks that every Prometheus query names an instrument Switchboard exports
(parsed from `src/Switchboard.Core`, plus Watson's), that `switchboard_tcp_connections_total` is never filtered
on a close outcome (`clean`, `reset_or_timeout`, `drained`; closes are counted by the duration histogram), and that each dashboard has the variables above and links only to provisioned UIDs. CI runs it;
run it locally with `python3 Docker/telemetry/check-dashboards.py`.

Not exported as metrics, so not in the dashboards: instance readiness (`/_sb/ready`), time to first byte and
connection setup, SSE and gRPC stream counts and gRPC status, whether a TCP connection sent the PROXY v2 header,
and process resources (CPU, memory, GC). The analytics pages cover time to first byte, setup, and streams, and the
TCP session history records the PROXY v2 header.

Every metric label takes values from a fixed list; raw client data (keys, IPs, paths) is never a label.
`switchboard_gateway_rejections_total{reason,endpoint,policy}` says which policy answered: `no_route`,
`host_mismatch`, `predicate_mismatch`, `ip_filter`, `maintenance`, `http10_blocked`, `auth`, `rate_limit`,
`body_too_large`, `bad_content_encoding`, `pinned_unavailable`, `affinity_store_unavailable`, `origin_capacity`, `timeout`, `no_origin`, `relay_failed`,
`upgrade_unsupported`, `cors_preflight_rejected`, or `exception`. `switchboard_auth_failures_total{endpoint,scheme,reason}`
covers built-in API key, JWT, Basic, and forward auth (use `scheme`; `method` is a compatibility alias),
`switchboard_forward_auth_total{endpoint,outcome}` and `switchboard_forward_auth_duration_seconds` cover forward
authentication subrequests, and
`switchboard_rate_limited_total` carries the policy's `key_source`. Health checks report a failure `reason`
(`status_mismatch`, `redirect`, `body_mismatch`, `timeout`, `dns_error`, `tls_error`, `connection_error`,
`error`). Other counters cover maintenance responses, CORS preflights and rejections, affinity cookies,
rendezvous selections, unmatched routes, forwarded headers ignored from untrusted peers, and `Retry-After`
pacing (with a `switchboard_retry_delay_seconds` histogram). Set an origin's `LogRequest` or `LogResponse`
to log each proxied request or response at Debug level.

Origin panels treat status code `0` (connection refused, reset, or timed out) as an error alongside 5xx,
so a backend that is down shows up even though it never returned a status.

`switchboard_origin_draining` is 1 while an origin (or its `HealthFrom` source) is draining. For an origin with
`Connection.ExpandAddresses`, the origin gauges report each instance as `origin@address` with the origin's
labels, `switchboard_origin_instances` counts its instances, `switchboard_dns_resolutions_total{origin,outcome}`
and `switchboard_dns_resolution_duration_seconds` cover its lookups (span `dns resolve`), and
`switchboard_origin_instance_changes_total{origin,change}` counts instances `added`, `draining`, `restored`, and
`removed`. Each address is a series per origin metric, so `MaxAddresses` (default 64) bounds the cardinality. Origins
discovered from DNS SRV (`Connection.Srv`) report the same way, with instances named `origin@address:port`.

Requests held by `RetryPolicy.WaitForOriginMs` count in `switchboard_origin_waits_total{endpoint,outcome}`
(`available`, `timeout`, `client_disconnected`) and are timed in `switchboard_origin_wait_duration_seconds`.

**Origin labels.** An origin's `Labels` (at most 4; keys `^[a-z][a-z0-9_]{0,31}$` that are not a built-in
attribute name such as `origin` or `endpoint`; values up to 64 characters) are added as attributes to the
`switchboard_origin_*` and `switchboard_lb_*` metrics, to `switchboard_failovers_total` (the labels of the
origin whose attempt failed), and to proxy spans as `switchboard.origin.label.<key>`. Use them to group origins
by node, zone, or rack, for example `sum by (node_id) (rate(switchboard_origin_requests_total[5m]))`. The
Origins and Origin Detail dashboards have a *Node* variable over a `node_id` label; it lists nothing when no
origin carries one. Labels cost cardinality: every distinct label value is a new series for each of those
metrics, and `switchboard_failovers_total`, which has only an `endpoint` attribute otherwise, gains one series
per label combination of the failing origins. Keep values bounded (a node or zone name, not a request id), and
remember that changing a label starts new series rather than renaming old ones.

The dashboard's **Observability** view (under *Operate*) shows live telemetry status (enabled signals,
OTLP endpoint, sampling ratio) and cards for Grafana, Prometheus, Loki, and Tempo with their URLs and
default credentials.

> Ports (host): Grafana `3001`, Prometheus `9090`, OTLP `4317`/`4318`. See the
> [Docker Compose services table](#quick-start-with-docker-compose) for every service's URL and credentials.

---

## Benchmarks

The benchmark suite measures Switchboard the way a client uses it: requests through several HTTP listeners to stub
origins, compared with the same requests sent straight to the stubs. It reports the correct-route rate, payload
checksum integrity, latency percentiles, requests per second, connection setup time, failover time, and memory.
`benchmarks/ci-gate.sh` runs the deterministic part (routing and payload integrity) in CI on every push.

- [BENCHMARKING.md](docs/BENCHMARKING.md): the plan, hypotheses, and status
- [benchmarks/README.md](benchmarks/README.md): how to run it
- [benchmarks/RESULTS.md](benchmarks/RESULTS.md): baseline numbers
- [IMPROVEMENTS.md](docs/IMPROVEMENTS.md): changes the measurements point to

`src/LoadGenerator` stays as a demo tool: it writes synthetic request history into a database for the dashboard,
and is not a benchmark.

## Support

### Getting Help

- **Documentation:** Check the [README](README.md) and code examples in the `Test` project
- **GitHub Issues:** Report bugs or request features at [GitHub Issues](https://github.com/jchristn/switchboard/issues)
- **GitHub Discussions:** Ask questions and share ideas at [GitHub Discussions](https://github.com/jchristn/switchboard/discussions)

We welcome your feedback and contributions!

---

## Contributing

We'd love your help improving Switchboard! Contributions are welcome in many forms:

- **Code:** New features, bug fixes, performance optimizations
- **Documentation:** Improve guides, add examples, fix typos
- **Testing:** Write tests, report bugs, validate fixes
- **Ideas:** Suggest features, share use cases, provide feedback

### How to Contribute:

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/amazing-feature`)
3. Commit your changes (`git commit -m 'Add amazing feature'`)
4. Push to your branch (`git push origin feature/amazing-feature`)
5. Open a Pull Request

Please ensure your code follows existing conventions and includes tests where applicable.

---

## License

Switchboard is licensed under the **MIT License**.

See the [LICENSE.md](LICENSE.md) file for details.

**TL;DR:** You can use, modify, and distribute Switchboard freely, including for commercial purposes. No warranty is provided.
