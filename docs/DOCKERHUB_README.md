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

- Automatic TLS certificates from Let's Encrypt or any ACME service, renewed for you: one per host name, wildcards through
  DNS, certificates for customers' own domains on their first visit, and an internal CA for `localhost` and private names.
  See [CERTIFICATES.md](https://github.com/jchristn/switchboard/blob/main/docs/CERTIFICATES.md)
- Python, JavaScript, and C# scripts that check, answer, or change requests and responses. The image has all they need;
  mount your scripts over `/app/scripts`. See
  [SCRIPTING.md](https://github.com/jchristn/switchboard/blob/main/docs/SCRIPTING.md)
- Several HTTP listeners, each with its own port, TLS, and protocols, and a TCP proxy for Redis, PostgreSQL, MQTT, and other
  protocols, with PROXY protocol v2 in both directions
- Forward authentication (Authelia, oauth2-proxy, Authentik) and HTTP Basic authentication with hashed passwords
- Static responses, redirects, and rules that replace or forward origin responses by status
- Match expressions over method, path, host, header, query, cookie, and client address
- Rate limits and session affinity shared across instances through Redis or PepperX, and origin draining with a deadline
- Analytics, request history with tags and redaction, TCP session history, and a Prometheus endpoint
- Readiness and liveness probes and graceful shutdown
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

Run the server on its own. Create `sb.json` first: if it does not exist, Docker creates a directory with that name and
the server cannot start. Inside a container the listeners must use `"Hostname": "*"`, and the database file must be in
the mounted `data` directory:

```json
{
  "Listeners": { "Http": [ { "Id": "default", "Hostname": "*", "Port": 8000 } ] },
  "Management": { "Hostname": "*", "Port": 9000 },
  "Database": { "Type": "Sqlite", "Filename": "./data/switchboard.db" }
}
```

```bash
docker run -d --name switchboard -p 8000:8000 -p 9000:9000 \
  -v "$(pwd)/sb.json:/app/sb.json" \
  -v "$(pwd)/data:/app/data" \
  jchristn77/switchboard:v7.6.1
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
`openssl rand -base64 32`). The server logs a warning while the placeholder is in use. Changing `AdminToken` is not
enough: the first start also creates the user `admin` (password `password`) and a credential whose token is `sbadmin`,
and both keep working. Change that password, and regenerate or delete the credential named `Default Admin Credential`.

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

- `v7.6.1`: fix: an origin's early answer to a large upload (`401`, `404`, `413`) is relayed instead of a `502`
- `v7.6.0`: Python, JavaScript, and C# scripting
- `latest`: most recent build

Every version is a tag. The [change log](https://github.com/jchristn/switchboard/blob/main/CHANGELOG.md) says what is in each.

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
