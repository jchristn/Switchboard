# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

### Build
```bash
# From the src/ directory
dotnet build Switchboard.sln
```

### Run Tests

Tests use the [Touchstone](https://github.com/jchristn/touchstone) runner-agnostic descriptor
framework. All test cases live once in **Test.Shared** and are executed through three runners:

```bash
# Console runner (colored, tabular output; optional JSON export)
dotnet run --project Test.Automated
dotnet run --project Test.Automated -- --results results.json
dotnet run --project Test.Automated -- --unit      # network-free suites only (fast)

# xUnit runner (fact-style + per-case theory rows)
dotnet test Test.Xunit

# NUnit runner (fact-style + TestCaseSource rows)
dotnet test Test.Nunit
```

Integration suites bind real loopback TCP ports (each harness allocates random free ports for the
proxy and its origins), and runner parallelization is disabled. The `--unit` flag runs only the
network-free suites (models, settings, routing and route matching, telemetry units, settings import,
configuration reload, client CRUD, and request-history capture).

Test conventions:

- Suites live in `Test.Shared/Suites/` as `public static class XxxSuites` exposing
  `IReadOnlyList<TestSuiteDescriptor> All`, and are registered in `Test.Shared/SwitchboardSuites.cs`. Suite
  ids must be unique, and case ids unique within a suite (duplicates throw).
- v6 policy coverage lives in `Test.Shared/Suites/V6*.cs` (one file per area, network-free unit suites and
  integration suites kept separate). Shared helpers for policy tests are in `Suites/PolicyTestKit.cs`
  (`Case`, `AsyncCase`, `Nvc`, `Facts`, `ManualClock`); assertions are in `Check.cs`.
- Integration tests boot a real daemon through `Test.Shared/Harness/ProxyHarness` with `OriginHost` origins
  on ports from `TestPorts.Next()`. Use generous timing margins; no tight timing assertions.

### Run Switchboard Server (Standalone)
```bash
# Build first
dotnet build Switchboard.Server/Switchboard.Server.csproj

# Run from output directory
cd Switchboard.Server/bin/Debug/net10.0
dotnet Switchboard.Server.dll

# Server reads configuration from sb.json in the current directory
```

### Package for NuGet (Switchboard.Core only)
```bash
dotnet pack Switchboard.Core/Switchboard.Core.csproj -c Release
```

### Docker
```bash
# Build Docker image
# From src/ directory:
build-docker.bat  # or use docker build commands

# Run with Docker Compose (from Docker/ directory)
compose-up.bat    # Windows
compose-up.sh     # Linux/Mac

# Stop Docker Compose
compose-down.bat  # Windows
compose-down.sh   # Linux/Mac
```

## Architecture

Switchboard is a lightweight application proxy that combines reverse proxy and API gateway functionality. The solution is structured as follows:

### Core Components

- **Switchboard.Core**: The main library containing all proxy logic, designed to be embedded in applications or used standalone
- **Switchboard.Server**: A standalone executable server that uses Switchboard.Core
- **Test.Shared**: All test suite descriptors (Touchstone.Core only) plus the integration harness (proxy daemon + origin hosts). Single source of truth for coverage.
- **Test.Automated**: Console test runner using Touchstone.Cli
- **Test.Xunit**: xUnit host over the shared descriptors (Touchstone xUnit adapter)
- **Test.Nunit**: NUnit host over the shared descriptors (Touchstone NUnit adapter)

### Key Classes

- **SwitchboardDaemon**: Main entry point that manages the web server and proxy functionality
- **SwitchboardSettings**: Configuration object containing endpoints, origin servers, and webserver settings
- **SwitchboardCallbacks**: Hooks for custom authentication, authorization, and request processing
- **ApiEndpoint**: Defines API routes with authentication requirements and URL rewriting rules
- **OriginServer**: Backend server configuration with health checking and rate limiting
- **GatewayService**: The request pipeline (`DefaultRoute`, `OptionsRoute`, `ProxyRequest`, `ProxyWebSocketAsync`)
- **RouteMatcher**: Parses route/rewrite patterns (cached `UrlPattern`s from UrlMatcher) and picks the endpoint for a request: host tier and match conditions (`FindEndpoint(endpoints, method, url, facts)`), then catch-all (`{*name}`) precedence
- **OriginSelector**: The origin selection pipeline (pinning, canary, availability, priority, cookie, sticky rendezvous hash, mode)
- **HealthCheckService**: Monitors origin server availability (with `HealthProbeEvaluator` for `HealthCheckRules`)
- **ManagementService**: The management REST API, including policy validation (`400`) and settings hot-apply

### Policies (`Switchboard.Core/Policies`, namespace `Switchboard.Core.Policies`)

v6 request policies. The source files are the spec; `POLICIES.md` at the repo root documents every field.

- Endpoint policy surface: `IEndpointPolicies` (implemented by `ApiEndpoint` and `ApiEndpointConfig`):
  `Hosts`, `MatchConditions`, `HeaderRules`, `RateLimit`, `Cors` (null inherits `SwitchboardSettings.Cors`),
  `Affinity`, `Authentication` (`ApiKey`, `Jwt`, `InvokeCallback`), `IpFilter`, `Maintenance`, `RetryPolicy`,
  `Timeouts`, `PinningRules`. Origin surface: `IOriginPolicies` (`HealthCheckRules`, `Connection`).
- Copying between runtime and config objects goes through `PolicyCloner`; persistence serializes the whole
  set through `EndpointPolicySet` / `OriginPolicySet` into one `policies_json` column. `Credential.ApiKeyEndpoints`
  is stored in `api_key_endpoints`. A new policy field therefore needs no new DB column, only the model,
  `PolicyCloner`, `PolicyValidator`, `PolicySchemaBuilder` (OpenAPI), and docs.
- Evaluators are stateless static classes (`HostMatcher`, `MatchConditionEvaluator`, `HeaderRuleApplier`,
  `HeaderTemplate`, `CorsEvaluator`, `ClientAddressResolver`, `IpAddressMatcher`, `RequestKeyResolver`,
  `RendezvousHasher`, `ErrorResponseRenderer`, `HealthProbeEvaluator`, `ApiKeyAuthenticator`). Stateful,
  thread-safe services: `RateLimiter`, `RetryBudget`, `JwtAuthenticator` (JWKS cache), `CachedCredentialLookup`,
  `OriginHttpClientCache` (pooled `SocketsHttpHandler` per origin, no redirects, no cookies), `AffinityCookieCodec`.
- `RequestFacts` is the per-request view (resolved client IP, peer IP, scheme, host, port, headers, query,
  cookies, route parameters, endpoint, origin, identity) used by templates, key sources, and conditions.
- `PolicyValidator` validates endpoint, origin, and global policies (management API `400`, `/config/validate`
  codes `InvalidEndpointPolicy` / `InvalidOriginPolicy`, warnings at startup and reload). Numeric fields are
  clamped in their setters, not validated.
- `UpgradeTunnel` implements the WebSocket tunnel (raw HTTP/1.1 upgrade relay).

### Configuration

Settings are configured via JSON files (typically `sb.json`) or programmatically via `SwitchboardSettings`. Key configuration areas:

- **Endpoints**: API route definitions with authentication groups and URL rewriting
- **Origins**: Backend server definitions with health check and rate limiting parameters
- **Webserver**: Watson `WebserverSettings`: SSL/mTLS, `Protocols` (HTTP/2, HTTP/3), headers, and access control
- **Logging**: Syslog and file logging configuration
- **Forwarding**: Trusted proxies and `X-Forwarded-*` handling
- **Cors**: Global default CORS policy (disabled by default)
- **ErrorResponses**: Body templates for responses Switchboard generates
- **AffinityCookieSecret**: HMAC secret for affinity cookies (masked by the management API)

### Load Balancing

Origin selection is a layered pipeline in `OriginSelector.SelectOrigin` (pinning rules → canary header →
availability/ejection → priority tier → affinity cookie → sticky affinity via weighted rendezvous hashing
(`RendezvousHasher`) → mode), invoked by `GatewayService.FindOriginServer`. It returns an `OriginSelection`
(origin, `SelectionReasonEnum`, matched pinning rule, `Rejected` for a `Reject` pinning fallback). The `LoadBalancingMode` enum has
`RoundRobin`, `Random`, `LeastConnections`, `PowerOfTwoChoices`, `Weighted`, and `LatencyBased`. Weight and
priority are per endpoint-origin mapping; sticky/affinity/pinning/retry/timeouts are per endpoint; slow-start/ejection/connection settings are per origin.
Passive ejection and EWMA latency are recorded in `GatewayService.RecordProxyOutcome`; retries/failover
(with `RetryPolicy` backoff, `Retry-After`, and the `RetryBudget`) live in `DefaultRoute`. New DB columns require the three-location change in each of the four drivers plus a guarded
`ALTER TABLE` startup migration. See `LOAD_BALANCING.md` for the full design.

### Health Checking

Automatic health monitoring of origin servers with configurable:
- Check intervals, URLs, and HTTP methods
- Healthy/unhealthy thresholds
- `HealthCheckRules`: expected status codes (disables redirect following), body match, headers, `Host`, port, timeout

### Rate Limiting

Two independent limits:
- Per-client token bucket per endpoint (`RateLimit`, `Policies/RateLimiter.cs`), keyed by client IP, header,
  cookie, query, route parameter, identity, or a global key; `429` with `Retry-After` and `RateLimit-*` headers.
  In-memory, per instance.
- Per-origin concurrency (`MaxParallelRequests`, `RateLimitRequestsThreshold`); `429` when exceeded.

### Authentication/Authorization

Built-in API key (`ApiKeyAuthenticator`, static keys or credential-store credentials scoped by
`ApiKeyEndpoints`) and JWT (`JwtAuthenticator`, HMAC or JWKS) authentication per endpoint, tried in that order
for routes in the `Authenticated` group. When neither is enabled, the `AuthenticateAndAuthorize` callback in
`SwitchboardCallbacks` decides, as before; with `InvokeCallback` it runs after built-in authentication too.
`AuthContext.Identity`/`Method`/`Claims` carry the result. Credentials with non-empty `ApiKeyEndpoints` are
gateway-only (the management API rejects them); credential/user changes through the management API call
`ManagementService.CredentialsChanged` → `GatewayService.ClearCredentialCache()`.

### Request Flow

1. **Request Reception**: Watson webserver receives the request. `GatewayService.BuildFacts()` resolves the
   client IP, scheme, host, and port with `ClientAddressResolver` (forwarding headers trusted only from
   `Forwarding.TrustedProxies`)
2. **OPTIONS**: `GatewayService.OptionsRoute()` handles every OPTIONS request. Management API, `/openapi.json`,
   and `/swagger` get a permissive preflight. A gateway CORS preflight is answered (204) from the effective
   `CorsPolicy` (endpoint `Cors` or global `Cors`) when enabled; otherwise an OPTIONS that matches an endpoint
   OPTIONS route is proxied, else 204 with `Allow` and no CORS headers
3. **Endpoint Matching**: `RouteMatcher.FindEndpoint(endpoints, method, url, facts)`: host tiers (exact,
   wildcard, any; endpoints with `MatchConditions` first within a tier), then path precedence (non-catch-all
   in configuration order, then the most specific catch-all). No match → 400
4. **IP Filter** → 403 `Forbidden`
5. **Maintenance** → `Maintenance.StatusCode` (default 503) with optional templated body and `Retry-After`
6. **BlockHttp10** → 505
7. **Authentication** (authenticated routes): API key, then JWT, then optional callback; or the callback alone.
   Failure → 401 `AuthenticationFailed` / `TokenExpired` (with `WWW-Authenticate` for JWT)
8. **Rate Limit** → 429 `SlowDown`
9. **Body size** → 413
10. **Affinity cookie** decoded and verified (`AffinityCookieCodec`)
11. **WebSocket**: an upgrade request is tunneled by `ProxyWebSocketAsync()` (`UpgradeTunnel`), HTTP/1.1 only
12. **Origin Selection and retry loop**: `FindOriginServer()` → `OriginSelector`; a `Reject` pinning rule with
    an unavailable origin → 503. Per-origin concurrency check → 429. Idempotent methods retry up to
    `MaxRetries` with backoff, `Retry-After`, and the retry budget
13. **URL Rewriting**: `UrlTools.RewriteUrl()` applies any configured URL transformations (method-specific rules before any-method rules; within each, non-catch-all before the most specific catch-all)
14. **Proxy Request**: `GatewayService.ProxyRequest()` forwards using RestWrapper over the origin's pooled
    `HttpClient` (`OriginHttpClientCache`). Outgoing headers: `X-Forwarded-*` (client values replaced),
    `Forwarded` stripped from untrusted peers, API key stripped, JWT claims forwarded, request `HeaderRules`
    (blocked headers win). Timeouts → 504 `GatewayTimeout` (`connect`, `response_headers`); idle timeout aborts
    a stream. No successful origin → 502
15. **Response Handling**: hop-by-hop headers stripped, `x-sb-origin-id` and `x-sb-request-id` added, CORS
    applied (replacing upstream CORS headers only when the policy is enabled), `RateLimit-*` headers, affinity
    `Set-Cookie`, then response `HeaderRules`. Chunked and SSE responses stream through. Every error Switchboard
    generates goes through `ErrorResponseRenderer` with `SwitchboardSettings.ErrorResponses`

### Special Request Types

- **Chunked Transfer Encoding**: Switchboard forwards chunked requests/responses using `RestRequest.SendChunkAsync()` and handles streaming data
- **Server-Sent Events (SSE)**: Detected by content-type `text/event-stream`, forwarded using `RestResponse.ReadEventAsync()`
- **WebSockets**: `GET` with `Upgrade: websocket` on a matched route, tunneled after the normal policy checks
- **OPTIONS Requests**: Handled by `GatewayService.OptionsRoute()` (see Request Flow step 2)

### CORS

Breaking in v6: gateway routes get no CORS headers unless a `CorsPolicy` is enabled (endpoint `Cors`, else
global `SwitchboardSettings.Cors`, disabled by default). `SwitchboardDaemon.RemoveDefaultCorsHeaders` strips
Watson's stock `Access-Control-*` default headers; management API and OpenAPI responses still receive
`Access-Control-Allow-Origin: *` through a PreRouting hook (`AddInfrastructureCorsHeaders`).

## Coding Standards

### Namespace and Using Statements
- Namespace declaration must be at the top
- Using statements must be contained INSIDE the namespace block
- Microsoft and standard system library usings first, in alphabetical order
- Other using statements follow, in alphabetical order

### Documentation
- All public members, constructors, and public methods must have XML documentation
- No documentation for private members or private methods
- Document default values, minimum/maximum values where appropriate
- Document thread safety guarantees
- Document nullability in XML comments
- Document exceptions using /// <exception> tags

### Naming Conventions
- Private class member variables start with underscore, then Pascal case: `_FooBar` not `_fooBar`
- Use explicit types, never `var`
- One class or one enum per file

### Properties and Members
- Public members must have explicit getters/setters with backing variables for validation
- Avoid constants for configurable values - use public members with backing private members
- Use nullable reference types (`<Nullable>enable</Nullable>`)

### Async and Threading
- Async methods must accept CancellationToken parameter (unless class has CancellationToken member)
- Use `.ConfigureAwait(false)` where appropriate
- Check cancellation at appropriate places
- Document thread safety guarantees
- Use Interlocked for simple atomic operations
- Prefer ReaderWriterLockSlim over lock for read-heavy scenarios

### Error Handling
- Use specific exception types, not generic Exception
- Include meaningful error messages with context
- Consider custom exception types for domain-specific errors
- Use exception filters when appropriate: `catch (SqlException ex) when (ex.Number == 2601)`
- Validate input parameters with guard clauses
- Use `ArgumentNullException.ThrowIfNull()` for .NET 6+
- Proactively eliminate null exception scenarios

### Resource Management
- Implement IDisposable/IAsyncDisposable for unmanaged resources
- Use 'using' statements or declarations for IDisposable objects
- Follow full Dispose pattern with `protected virtual void Dispose(bool disposing)`
- Always call `base.Dispose()` in derived classes

### LINQ and Collections
- Prefer LINQ methods over manual loops when readable
- Use `.Any()` instead of `.Count() > 0`
- Use `.FirstOrDefault()` with null checks rather than `.First()`
- Be aware of multiple enumeration - consider `.ToList()` when needed
- When implementing IEnumerable methods, create async variants with CancellationToken

### Restrictions
- Avoid tuples unless absolutely necessary
- No `Console.WriteLine` statements in library code
- No assumptions about opaque class members/methods - ask for implementations

## Framework

- .NET 10.0 (net10.0 only)
- Uses Watson webserver framework for HTTP handling
- SerializationHelper for JSON configuration
- SyslogLogging for logging infrastructure
- RestWrapper for HTTP client operations (over a pooled `SocketsHttpHandler` per origin)
- Microsoft.IdentityModel.JsonWebTokens for JWT validation

## Configuration File Structure (sb.json)

Configuration files follow this structure:

```json
{
  "Logging": {
    "Servers": [],           // Syslog servers for logging
    "LogDirectory": "./logs/",
    "LogFilename": "./switchboard.log",
    "ConsoleLogging": true,
    "MinimumSeverity": 1     // 0=Debug, 1=Info, 2=Warn, 3=Error, 4=Alert
  },
  "Endpoints": [
    {
      "Identifier": "unique-id",
      "Name": "Display Name",
      "LoadBalancing": "RoundRobin",  // RoundRobin, Random, LeastConnections, PowerOfTwoChoices, Weighted, LatencyBased
      "TimeoutMs": 60000,
      "BlockHttp10": false,
      "MaxRequestBodySize": 536870912,
      "AuthContextHeader": "x-sb-auth-context",
      "IncludeAuthContextHeader": true,
      "Unauthenticated": {
        "ParameterizedUrls": {
          "GET": ["/public", "/api/users/{id}"],
          "POST": ["/api/signup"]
        }
      },
      "Authenticated": {
        "ParameterizedUrls": {
          "GET": ["/secure", "/api/profile/{id}"],
          "POST": ["/api/secure"]
        }
      },
      "RewriteUrls": {
        "GET": {
          "/api/users/{id}": "/users/{id}"  // Rewrite before forwarding
        }
      },
      "OriginServers": ["server1", "server2"],
      // v6 policies (all optional; see POLICIES.md)
      "Hosts": [],
      "MatchConditions": [],
      "HeaderRules": [],
      "RateLimit": { "Enabled": false },
      "Cors": null,                    // null inherits the global Cors
      "Affinity": { "KeySource": null, "Cookie": { "Enabled": false } },
      "Authentication": { "ApiKey": { "Enabled": false }, "Jwt": { "Enabled": false }, "InvokeCallback": false },
      "IpFilter": { "Enabled": false, "Mode": "Allow", "Cidrs": [] },
      "Maintenance": { "Enabled": false },
      "RetryPolicy": { "RetryOnStatusCodes": [] },
      "Timeouts": { "ConnectTimeoutMs": 0, "ResponseHeadersTimeoutMs": 0, "IdleTimeoutMs": 0 },
      "PinningRules": []
    }
  ],
  "Origins": [
    {
      "Identifier": "server1",
      "Name": "Origin Server 1",
      "Hostname": "localhost",
      "Port": 8001,
      "Ssl": false,
      "HealthCheckIntervalMs": 10000,
      "HealthCheckMethod": "GET",
      "HealthCheckUrl": "/",
      "UnhealthyThreshold": 2,
      "HealthyThreshold": 2,
      "MaxParallelRequests": 10,
      "RateLimitRequestsThreshold": 30,
      "HealthCheckRules": { "ExpectedStatusCodes": null, "TimeoutMs": 1000 },
      "Connection": { "DnsRefreshSeconds": 300, "IdleConnectionSeconds": 90, "MaxConnections": 0 }
    }
  ],
  "BlockedHeaders": ["connection", "host"],  // Global blocked headers
  "Webserver": {
    "Hostname": "localhost",
    "Port": 8000,
    "Ssl": { "Enable": false }
  },
  "Forwarding": { "TrustedProxies": [] },
  "Cors": { "Enabled": false },
  "ErrorResponses": [],
  "AffinityCookieSecret": null
}
```

## Important Implementation Details

### Thread Safety
- `OriginServer` uses `lock (Lock)` for health status synchronization
- `ApiEndpoint` uses `lock (Lock)` for load balancer index updates
- Origin request counters use `Interlocked` operations
- Semaphore limits parallel requests per origin server

### Error Responses
Switchboard returns structured error responses using `ApiErrorResponse`:
- **400 Bad Request**: No matching API endpoint found; WebSocket upgrade over HTTP/2 (the management API also returns 400 for an invalid route or rewrite pattern and for invalid policies)
- **401 Unauthorized**: Authentication failed (`AuthenticationFailed`, or `TokenExpired` for an expired JWT)
- **403 Forbidden**: Endpoint IP filter rejected the client
- **413 Payload Too Large**: Request body over `MaxRequestBodySize`
- **429 Too Many Requests**: Endpoint per-client rate limit, or the origin's concurrency threshold
- **502 Bad Gateway**: No origin available, or every attempt failed
- **503 Service Unavailable**: Endpoint in maintenance (status configurable), or a `Reject` pinning rule's origin is unavailable
- **504 Gateway Timeout**: Connect or response-headers timeout on the last attempt
- **505 HTTP Version Not Supported**: HTTP/1.0 blocked (if configured)

Bodies can be replaced per status with `SwitchboardSettings.ErrorResponses` (`ErrorResponseRenderer`).

### Health Check Behavior
- Health checks run continuously in background thread (`HealthCheckService`)
- Origin marked unhealthy after `UnhealthyThreshold` consecutive failures
- Origin marked healthy after `HealthyThreshold` consecutive successes
- Load balancer only selects from healthy origins
- If all origins unhealthy, returns 502 Bad Gateway