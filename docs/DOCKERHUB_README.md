<img src="https://raw.githubusercontent.com/jchristn/switchboard/main/assets/logo.png" alt="Switchboard" width="120" />

# Switchboard

Switchboard is a reverse proxy, API gateway, and TCP proxy. It sits in front of your HTTP and TCP services, routes
each request to a healthy origin, enforces the endpoint's policies (API keys, JWT, rate limits, CORS, IP filters,
retries, caching), relays raw TCP connections for protocols such as Redis and PostgreSQL, and keeps request history
and analytics in its own database, where the management API and a web dashboard in 14 languages can read them.
One container with a SQLite file is a complete deployment; OpenTelemetry export and Grafana dashboards are
optional. The same gateway is also a .NET library (`SwitchboardApplicationProxy` on NuGet) that an application can
run in its own process and extend with hooks. It is free and open source under the MIT license, with no paid tier.

Two images make up a deployment:

- **`jchristn77/switchboard`**: the proxy server.
- **`jchristn77/switchboard-ui`**: the web dashboard.

## When to use it

Use Switchboard when you want one front door for several backends without standing up a heavy gateway. It
fits a cluster of services that need load balancing across healthy origins, public and authenticated route
groups on the same endpoint, API keys or JWT validation at the edge, per-client rate limits, and request
history you can inspect. It can also front a service that exposes several HTTP ports and raw TCP ports, such
as a database or a Redis-protocol server, and keep that port layout. It runs embedded in a .NET app, as a
standalone binary, or as these containers.

## What's inside

New in v7.4.1: describe each route for the OpenAPI document in the dashboard or through the management API, with full JSON
schemas and no restart; plus fixes for learned affinity and origin drain.

New in v7.4.0:

- Forward authentication to an external service (Authelia, oauth2-proxy, Authentik) and HTTP Basic authentication
  with hashed passwords, per endpoint.
- Match expressions: route on All, Any, and Not groups, with method, path, host, and client IP range conditions.
- Request history redaction: delete, hash, mask, or rewrite headers, query values, client addresses, paths, and
  bodies before they are stored.
- A Prometheus scrape endpoint on the management port (`/metrics`), no Collector needed.
- Hash and first-available load balancing, origins discovered from DNS SRV records, and holding requests briefly
  while no origin is available.
- Wildcard certificates through ACME DNS-01 (Cloudflare, Route 53, RFC 2136, or a webhook) and ACME Renewal
  Information.
- A certificate per host name, chosen by SNI, from Let's Encrypt or another ACME service or from a built-in internal
  CA; on-demand TLS, so new names (such as SaaS customer domains) get a certificate on their first handshake, gated
  by an allow-list and an ask URL; and a Certificates page in the dashboard with the root CA download.
- Static responses and redirects from an endpoint (`robots.txt`, `410 Gone`, moved paths), and response rules that
  replace, redirect, or forward an origin's error responses.
- `proxy` and `validate` commands in the server: a reverse proxy from one command, and an offline settings check.
- Everything new is off until configured, and nothing needs to change when upgrading.

New in v7.2.0:

- Several replicas behind a load balancer keep stateful sessions on their origin: an embedding application can
  supply its own shared state store for learned affinity and shared rate limits, with explicit behavior when the
  store fails or an origin is briefly unavailable.
- One drain deadline for an origin covers affinity pins, TCP sessions, and (optionally) WebSockets, set in the
  dashboard, the management API (`POST /origins/{id}/drain` body), or code.
- Origin health checks down to every 250 ms.
- For applications that embed the library: the response mode chosen from the origin's `Content-Type` (a reply that
  switches from JSON to server-sent events is still rewritten), transforms for streamed bodies and newline-delimited
  JSON, events a transform adds and an end-of-stream call, delegates registered per handler key, inspection limits up
  to 256 MiB with a memory budget, opt-in preservation of `.` and `..` path segments, and learned affinity from code.
- Everything new is off until configured, and nothing needs to change when upgrading.

New in v7.1.0:

- TCP listeners can accept the PROXY protocol v2 header from a Layer 4 load balancer in front
  (`AcceptProxyProtocol`, with the balancer's addresses in `TrustedProxies`), so IP filtering, TCP session history,
  and analytics see the real client instead of the balancer.
- A proxied `HEAD` carries the origin's `Content-Length` instead of `0`.
- Request history tags, filterable in the API and the dashboard, and hook metrics with Grafana panels.
- For applications that embed the library: a decision hook that can allow, deny, answer, or rewrite each request
  (with bounded access to request bodies), response and server-sent event transforms, WebSocket message
  interception, TCP session handlers, completion callbacks, an explicit lifecycle (`SwitchboardHostOptions`,
  `StartAsync`, `StopAsync`), configuration built in code with an in-memory database, and origin drain from code.
  See the [embedding guide](https://github.com/jchristn/switchboard/blob/main/docs/EMBEDDING.md).
- Apart from the `HEAD` fix, a configuration that assigns no hook behaves as in v7.0.x, and nothing needs to change
  when upgrading.

v7.0.1 was a fix release: the first start no longer prints the default administrator's password and bearer
token to standard output.

New in v7.0.0:

- Several HTTP listeners (`Listeners.Http`), each with its own port, TLS, and protocol options. Endpoints name
  the listeners they serve.
- A TCP proxy: TCP listeners (`Listeners.Tcp`) and TCP endpoints that relay raw connections to a pool of TCP
  origins, with round-robin, random, or least-connections selection, health checks, draining, idle and lifetime
  timeouts, IP filtering, and PROXY protocol v2 sent to origins.
- The management API, dashboard connection, OpenAPI document, and Swagger UI on a port of their own
  (`Management.Port`, 9000 by default).
- Origin draining through the API and the dashboard, health and drain state shared between related origins
  (`HealthFrom`), and origins expanded from every address their DNS name resolves to.
- Rate limits shared across Switchboard instances and affinity learned from a response header (for example
  `MCP-Session-Id`), kept in a shared state store (PepperX or Redis).
- Built-in analytics for every listener, protocol, endpoint, TCP endpoint, and origin, read from the
  dashboard's Analytics page or the management API with no Prometheus or Grafana needed, plus TCP session
  history and management API history.
- A readiness probe (`/_sb/ready`) and graceful shutdown, and keep-alive on by default for HTTP listeners.

Carried over from v6:

- Reverse proxy with parameterized URL matching (`/users/{id}`), catch-all routes (`/api/{*rest}`), host
  names (`*.example.com`), and header, query, or cookie match conditions
- Round-robin, random, least-connections, power-of-two-choices, weighted, and latency-based load
  balancing with priority tiers, slow start, passive ejection, weighted canary, stable sticky sessions
  (rendezvous hashing), signed affinity cookies, and explicit pinning rules
- Retries with status lists, backoff and jitter, `Retry-After`, and retry budgets; separate connect,
  response-header, and idle timeouts
- Response compression (Brotli, gzip, deflate) negotiated per client, including streamed responses
- RFC 9111 response caching per endpoint (revalidation, `Vary`, miss coalescing, purge API) in memory, in a
  shared [PepperX](https://hub.docker.com/r/jchristn77/pepperx-server) node (Durable or Memory mode), or in Redis
  (`compose.redis.yaml`, `compose.pepperx-ram.yaml`, `compose.pepperx-disk.yaml`). See
  [CACHING.md](https://github.com/jchristn/switchboard/blob/main/docs/CACHING.md)
- Active health checks with expected status codes, body match, custom headers, `Host`, and port
- Built-in API key authentication (static keys or scoped credentials) and JWT validation (HMAC or JWKS),
  or a pluggable authentication callback, with an auth-context header forwarded to origins
- Per-client token-bucket rate limiting plus per-origin concurrency caps
- Header rules with template variables, configurable CORS, per-endpoint IP allow and deny lists, and
  trusted-proxy handling of `X-Forwarded-*` and `Forwarded`
- Maintenance mode and templated error responses
- WebSockets, chunked transfer, and Server-Sent Events; HTTP/2, HTTP/3 (libmsquic is in the image), and mTLS
  on each listener; HTTP/2 and HTTP/3 to origins, with per-origin TLS (private CA, server name, client
  certificates)
- Large request and response bodies streamed instead of held in memory, with `MaxRequestBodySize` past 2 GiB
  or `0` for no limit
- Automatic TLS certificates from Let's Encrypt or any ACME service (publish port 80 for the HTTP-01 challenge)
- URL rewriting before forwarding (useful for API versioning)
- OpenTelemetry metrics and traces (OTLP). Compose bundles a Prometheus, Tempo, Loki, and Grafana stack
  (Grafana on `:3001`) with dashboards grouped by protocol: Switchboard, HTTP, TCP, and Shared
- Request history with retention and sampling, plus an OpenAPI document and Swagger UI
- A management API under `/_sb/v1.0` and a web dashboard (overview, analytics, settings editing with
  restart-required flags, a setup wizard, an API explorer, and fourteen languages including right-to-left
  Arabic and Persian)
- SQLite (the default) or PostgreSQL for configuration storage

Every policy is documented in [POLICIES.md](https://github.com/jchristn/switchboard/blob/main/docs/POLICIES.md).

> **Upgrading from v6:** the gateway now listens on the ports in `Listeners.Http`, and the management API and
> dashboard connection move to port 9000. A v6 `sb.json` with endpoints does not start until it has a listener.
> See the [v6 to v7 upgrade guide](https://github.com/jchristn/switchboard/blob/main/docs/V6_TO_V7_MIGRATION.md).

> **Upgrading from v5:** gateway routes send no CORS headers unless a `Cors` policy is enabled, and
> `X-Forwarded-For` from untrusted clients is replaced. See the
> [change log](https://github.com/jchristn/switchboard/blob/main/CHANGELOG.md).

## Quick start

Run the server on its own:

```bash
docker run -d --name switchboard -p 8000:8000 -p 9000:9000 \
  -v "$(pwd)/sb.json:/app/sb.json" \
  jchristn77/switchboard:v7.4.1
```

Port 8000 is the gateway (the HTTP listener in `Listeners.Http`). Port 9000 is the management API, OpenAPI,
and Swagger UI (`Management.Port`), which the dashboard connects to. Publish one more port for each listener
you add, including each TCP listener in `Listeners.Tcp`.

The image's health check probes `/_sb/health`, which Switchboard answers itself on every listener and on the
management port, and never forwards to an origin. Point a load balancer or orchestrator at `/_sb/ready`
instead: it answers `503` while the instance is starting, drained, or shutting down, so traffic moves away
before the process stops.

Or run the server and dashboard together with Compose (from the repository's `Docker/` directory):

```bash
docker compose up -d
```

That starts the proxy on `http://localhost:8000` (management API on `http://localhost:9000`), the dashboard on
`http://localhost:3000`, and the observability stack: Grafana on `http://localhost:3001` and Prometheus on
`http://localhost:9090`. Grafana needs no login (anonymous Admin access); the Switchboard dashboards are in the
**Switchboard**, **Switchboard / HTTP**, **Switchboard / TCP**, and **Switchboard / Shared** folders, and their
panels fill once traffic flows through the proxy.

Open the dashboard and sign in with the server URL `http://localhost:9000` and the email `admin@switchboard`
with password `password`, or the admin bearer token `sbadmin`. These are the defaults on a fresh install, so
change them before exposing the server. The setup wizard then walks you through your first origin server and
API endpoint.

The sample settings in the repository's `Docker/` folder are a local demo. Before exposing Switchboard,
change `Management.AdminToken` (`sbadmin`) and `Management.SecretEncryptionKey`, which the demo sets to the
all-zero placeholder `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=` (generate one with
`openssl rand -base64 32`). The server logs a warning while the placeholder is in use.

## Configuration

The server reads `sb.json` (or a database) at startup. A minimal configuration defines an HTTP listener,
the management listener, one or more origin servers, and endpoints that map routes to those origins:

```json
{
  "Listeners": { "Http": [ { "Id": "default", "Hostname": "*", "Port": 8000 } ] },
  "Management": { "Hostname": "*", "Port": 9000 },
  "Origins": [
    { "Identifier": "backend-1", "Hostname": "api.example.com", "Port": 443, "Ssl": true }
  ],
  "Endpoints": [
    {
      "Identifier": "user-api",
      "LoadBalancing": "RoundRobin",
      "Unauthenticated": { "ParameterizedUrls": { "GET": ["/health"] } },
      "Authenticated": { "ParameterizedUrls": { "GET": ["/users/{id}"] } },
      "OriginServers": ["backend-1"],
      "Authentication": { "ApiKey": { "Enabled": true, "Keys": [ { "Name": "demo", "Key": "change-me-to-a-long-key" } ] } },
      "RateLimit": { "Enabled": true, "PermitLimit": 100, "WindowSeconds": 60 }
    }
  ],
  "Cors": { "Enabled": true, "AllowedOrigins": ["https://app.example.com"] }
}
```

In a container, bind listeners to `*` (or `0.0.0.0` for a TCP listener) so they accept connections from
outside the container. To relay raw TCP, add a TCP listener, origins with `"Type": "Tcp"`, and a TCP endpoint
that names the listener:

```json
{
  "Listeners": {
    "Http": [ { "Id": "default", "Hostname": "*", "Port": 8000 } ],
    "Tcp": [ { "Id": "resp", "IpAddress": "0.0.0.0", "Port": 6379, "MaxConnections": 10000 } ]
  },
  "Origins": [
    { "Identifier": "cache-1", "Type": "Tcp", "Hostname": "cache-1.internal", "Port": 6379 },
    { "Identifier": "cache-2", "Type": "Tcp", "Hostname": "cache-2.internal", "Port": 6379 }
  ],
  "TcpEndpoints": [
    { "Identifier": "resp", "Listener": "resp", "OriginServers": ["cache-1", "cache-2"], "LoadBalancing": "LeastConnections" }
  ]
}
```

TCP endpoints can also be created through the management API or the dashboard. Listeners are read at startup,
so adding or changing one needs a restart.

## Tags

- `v7.4.1`: OpenAPI documentation through the dashboard and management API, live without a restart, with full JSON schemas; fixes for learned affinity and origin drain
- `v7.4.0`: forward and Basic authentication, match expressions, history redaction, a Prometheus endpoint, hash and first-available load balancing, DNS SRV discovery, waiting for an origin, DNS-01 wildcard certificates, ACME Renewal Information, certificates per host name with on-demand TLS and an internal CA, static responses, redirects, and response rules, and the `proxy` and `validate` commands
- `v7.2.0`: shared session affinity across replicas from a host-supplied store, one drain deadline including WebSockets, response mode by content type and streamed transforms, larger inspection limits with a memory budget, 250 ms health checks
- `v7.1.0`: hooks and lifecycle for applications that embed the library, inbound PROXY protocol v2 on TCP listeners, request history tags, and a `HEAD` fix
- `v7.0.1`: fix release (the first start no longer prints the default password and bearer token to standard output)
- `v7.0.0`: listeners, the TCP proxy, the management port, shared state, and analytics (see the upgrade guide)
- `v6.0.1`: previous release (fix: large request and response bodies are streamed instead of held in memory)
- `latest`: most recent build

## Links

- Source, full documentation, and issues: https://github.com/jchristn/switchboard
- v6 to v7 upgrade guide: https://github.com/jchristn/switchboard/blob/main/docs/V6_TO_V7_MIGRATION.md
- REST API reference: https://github.com/jchristn/switchboard/blob/main/docs/REST_API.md
- Policy reference: https://github.com/jchristn/switchboard/blob/main/docs/POLICIES.md
- Load balancing: https://github.com/jchristn/switchboard/blob/main/docs/LOAD_BALANCING.md
- Analytics: https://github.com/jchristn/switchboard/blob/main/docs/ANALYTICS.md
- High availability (several instances, keepalived, Kubernetes): https://github.com/jchristn/switchboard/blob/main/docs/HIGH_AVAILABILITY.md
- Changelog: https://github.com/jchristn/switchboard/blob/main/CHANGELOG.md

Licensed under the MIT license.
