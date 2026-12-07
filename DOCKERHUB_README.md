<img src="https://raw.githubusercontent.com/jchristn/switchboard/main/assets/logo.png" alt="Switchboard" width="120" />

# Switchboard

Switchboard is a lightweight application proxy that combines a reverse proxy and an API gateway. It
sits in front of your backend services and handles routing, load balancing, health checking, rate
limiting, authentication (API keys, JWT, or callbacks), CORS, header rewriting, and WebSockets —
configured from a JSON file or a database, and driven at runtime through a management API and a web
dashboard. It is free and open source under the MIT license, with no paid tier.

Two images make up a deployment:

- **`jchristn77/switchboard`** — the proxy server.
- **`jchristn77/switchboard-ui`** — the web dashboard.

## When to use it

Reach for Switchboard when you want one front door for several backends without standing up a heavy
gateway. It fits a cluster of services that need load balancing across healthy origins, public and
authenticated route groups on the same endpoint, API keys or JWT validation at the edge, per-client
rate limits, and request history you can actually inspect. It runs embedded in a .NET app, as a standalone
binary, or as these containers.

## What's inside

New in v6.0.0: host and header/query/cookie routing, WebSocket proxying, built-in API key and JWT
authentication, per-client rate limiting, configurable CORS, header rules, IP allow/deny lists, trusted
proxies, maintenance mode, custom error bodies, signed affinity cookies, pinning rules, retry budgets,
granular timeouts, response compression, and response caching. v6.0.1 streams large uploads and downloads
(object storage, file transfers) instead of holding them in memory, and allows `MaxRequestBodySize` past 2 GiB
or `0` for no limit. See [POLICIES.md](https://github.com/jchristn/switchboard/blob/main/POLICIES.md).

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
  [CACHING.md](https://github.com/jchristn/switchboard/blob/main/CACHING.md)
- Active health checks with expected status codes, body match, custom headers, `Host`, and port
- Built-in API key authentication (static keys or scoped credentials) and JWT validation (HMAC or JWKS),
  or a pluggable authentication callback, with an auth-context header forwarded to origins
- Per-client token-bucket rate limiting plus per-origin concurrency caps
- Header rules with template variables, configurable CORS, per-endpoint IP allow and deny lists, and
  trusted-proxy handling of `X-Forwarded-*` and `Forwarded`
- Maintenance mode and templated error responses
- WebSockets, chunked transfer, and Server-Sent Events; HTTP/2, HTTP/3 (libmsquic is in the image), and mTLS on the listener; HTTP/2 and HTTP/3 to origins, with per-origin TLS (private CA, server name, client certificates)
- Automatic TLS certificates from Let's Encrypt or any ACME service (publish port 80 for the HTTP-01 challenge)
- URL rewriting before forwarding (handy for API versioning)
- OpenTelemetry metrics and traces (OTLP); Compose bundles a turnkey Prometheus + Tempo + Loki + Grafana
  observability stack (Grafana on `:3001`)
- Request history with retention, plus an OpenAPI document and Swagger UI
- A management API under `/_sb/v1.0` and a full web dashboard (overview with an activity chart,
  settings editing with restart-required flags, a setup wizard, an API explorer, and
  internationalization in fourteen languages including right-to-left Arabic and Persian)
- SQLite (the default) or PostgreSQL for configuration storage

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
  jchristn77/switchboard:v6.0.1
```

Port 8000 is the gateway (`Listeners.Http`); port 9000 is the management API, OpenAPI, and Swagger UI
(`Management.Port`), which the dashboard connects to. The image's health check probes `/_sb/health`, which
Switchboard answers itself on every listener, with or without the management API, and never forwards to an
origin. Point a load balancer or orchestrator at `/_sb/ready` instead: it answers `503` while the instance is
starting, drained, or shutting down, so traffic moves away before the process stops.

Or run the server and dashboard together with Compose (from the repository's `Docker/` directory):

```bash
docker compose up -d
```

That starts the proxy on `http://localhost:8000` (management API on `http://localhost:9000`) and the dashboard on `http://localhost:3000`, along
with the observability stack: Grafana on `http://localhost:3001` and Prometheus on
`http://localhost:9090`. Grafana needs no login (anonymous Admin access); open it and find the
pre-provisioned board under **Dashboards → Switchboard Overview** (panels fill once traffic flows through
the proxy). Open the dashboard, connect with your server
URL (`http://localhost:9000`) and email `admin@switchboard` with password `password` (or the admin bearer token `sbadmin`; these are
the defaults on a fresh install, so change them before exposing the server), and the setup wizard will walk you through
your first origin server and API endpoint.

The sample settings in the repository's `Docker/` folder are a local demo. Before exposing Switchboard,
change `Management.AdminToken` (`sbadmin`) and `Management.SecretEncryptionKey`, which the demo sets to the
all-zero placeholder `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=` (generate one with
`openssl rand -base64 32`). The server logs a warning while the placeholder is in use.

## Configuration

The server reads `sb.json` (or a database) at startup. A minimal configuration defines an HTTP listener,
one or more origin servers, and endpoints that map routes to those origins:

```json
{
  "Listeners": { "Http": [ { "Id": "default", "Hostname": "localhost", "Port": 8000 } ] },
  "Management": { "Hostname": "localhost", "Port": 9000 },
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

## Tags

- `v6.0.1`: current release (fix: large request and response bodies are streamed instead of held in memory)
- `v6.0.0`: previous release
- `latest`: most recent build

## Links

- Source, full documentation, and issues: https://github.com/jchristn/switchboard
- REST API reference: https://github.com/jchristn/switchboard/blob/main/REST_API.md
- Policy reference: https://github.com/jchristn/switchboard/blob/main/POLICIES.md
- High availability (several instances, keepalived, Kubernetes): https://github.com/jchristn/switchboard/blob/main/docs/HIGH_AVAILABILITY.md
- Changelog: https://github.com/jchristn/switchboard/blob/main/CHANGELOG.md

Licensed under the MIT license.
