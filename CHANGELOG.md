# Change Log

## Current Version

v7.6.1

### Changes in v7.6.1

Released 2026-12-16. A patch release with one fix. Upgrade if clients upload through Switchboard to origins that can refuse a request. Settings
files, clients, embedding applications, and scripts from v7.6.0 keep working, and no database change is made. See
[Upgrading from v7.6.0 to v7.6.1](docs/MIGRATION.md#upgrading-from-v760-to-v761).

#### Fixes

- **An origin's answer to an upload it does not read is relayed.** An origin may answer before it has read the request body,
  with `401`, `404`, or `413` for example, and close the connection. For uploads of about 512 KiB or more, the client got
  `502` with `no origin servers available` instead of that answer, and the origin could be ejected as failing. If the
  origin kept the connection open without reading, the request waited until it closed. The cause: .NET's HTTP/1.1 client
  does not read a response until it has sent the whole request body. Switchboard now reads while it sends:
  - A status of 400 or more ends the upload to the origin at once. Any other status lets it continue until the origin
    closes the connection or takes nothing for 10 seconds.
  - Such an answer is an ordinary response. A `4xx` is not retried and is not counted against the origin. A `5xx` follows
    `RetryOn5xx`, `RetryPolicy`, and passive health, as before.
  - A connection whose request was not sent in full is closed, never used again.
  - An origin that closes without answering is still a failure: `502`, counted for health and ejection.
- **The client sees the answer, not a reset.** An HTTP/1.1 client that is still sending its body gets the response with
  `Connection: close`, and Switchboard reads and discards the rest of the body while it sends the response and up to
  64 MiB or 5 seconds after it. This also applies to errors Switchboard itself gives part way through an upload, such as
  `502`, `504`, and `413`. It also
  applies to HTTP/2 origins, whose early answers were relayed but could be lost to the reset.

What cannot be recovered: an origin that closes with unread data can lose the part of its own response that its system has
not yet sent, so a long response may be cut off. See
[Origins that answer early](docs/POLICIES.md#origins-that-answer-early).

#### Tests

- Suites `V761Unit_EarlyResponseStream`, `V761Int_EarlyResponse`, and `V761Int_EarlyResponseAccounting`, with a raw-socket
  origin that closes, keeps the connection open, or stops reading.

### Changes in v7.6.0

Released 2026-12-15. Scripts can be written in C#. Settings files, clients, embedding applications, and scripts from v7.5.0 keep
working, and no database change is made. See [SCRIPTING.md](docs/SCRIPTING.md#c-scripts) and
[Upgrading from v7.5.x to v7.6.0](docs/MIGRATION.md#upgrading-from-v75x-to-v760).

#### Scripting

- **C# scripts**: set `"Language": "CSharp"` on an entry of `Scripting.Scripts`. A script is a `.cs` file with a method named
  `Process`, without a project or a class around it. It gets and returns the same things as Python and JavaScript scripts.
- Scripts are **compiled by the server** when it starts and when a file changes. Compile errors are in the log and in the script's
  status, with the file and line.
- **`Scripting.CSharp`** has the settings of the other languages (`Executable`, `ScriptDirectory`, `WorkerCount`, `TimeoutMs`,
  `ReloadOnChange`, `EnvironmentVariables`) and `ProjectFile`, a `.csproj` whose NuGet packages are installed at startup.
- **Dashboard, management API, validation, and metrics** cover C# scripts as they do the others. `CSharp` is a new value of
  `language` in `GET /scripts` and in the `switchboard_script_*` metrics.

- **Fixed: a request could get a `500` because of an earlier one.** When a script finished just as its `TimeoutMs` was reached, its
  process was stopped and then given to the next request, whose script failed. Such a process is now replaced.
- **Fixed: Python packages that could not be installed went almost unnoticed.** Only a warning was logged, and the installation was
  not tried again. Python scripts now fail with `pip`'s output in the log, as JavaScript scripts do.
- **Fixed: requests started installations.** After a failed installation each request for a script began another one and waited for
  it. Requests now fail at once, and the server tries again in the background, at most every 10 seconds. A restart is no longer needed.

#### Packages and images

- `SwitchboardApplicationProxy.Scripting` uses PythonSharp 1.2.0, JavaScriptSharp 1.1.0, and Inception 1.0.1.
- `SwitchboardApplicationProxy.Scripting` runs C# scripts through the new [Inception](https://github.com/jchristn/Inception)
  package, which brings the C# compiler with it. `SwitchboardApplicationProxy` has no new dependencies.
- The server image already had .NET, so C# scripts need nothing more. `Docker/scripts/` has a C# sample, `hide_fields.cs`.

### Changes in v7.5.0

Released 2026-12-15. Scripting: small Python and JavaScript programs that check, answer, or change the requests and
responses of an endpoint. It is off until you configure a script. Settings files, clients, and embedding applications from
v7.4.x keep working, and no database change is made. See [SCRIPTING.md](docs/SCRIPTING.md) and
[Upgrading from v7.4.x to v7.5.0](docs/MIGRATION.md#upgrading-from-v74x-to-v750).

#### Scripting

- **Scripts** are files on the server, named in the new `Scripting` section of `sb.json` with a `Language` of `Python` or
  `JavaScript`. An endpoint runs one when its `Hooks.DecisionHandler` is the script's name.
- For a **request**, a script can answer it, change its path, query, headers, and body, and set the caller's identity,
  claims, and history tags. For a **response**, it can change the status, headers, and body.
- **Interpreter settings** per language: `Executable`, `ScriptDirectory`, `WorkerCount`, `TimeoutMs`, `ReloadOnChange`,
  `EnvironmentVariables`; for Python `VirtualEnvironmentPath` and `RequirementsFile`; for JavaScript `PackageFile` and
  `NpmCommand`. Interpreters keep running between requests, and a changed script file applies without a restart.
- **`OnFailure`** on a script chooses between refusing the request (`Reject`, the default) and going on without the script
  (`Continue`).
- **Dashboard**: a **Scripts** page with each interpreter and script, its state, calls, failures, and last error, and a script
  choice in the endpoint editor under Hooks, in all 14 languages.
- **Management API**: `GET /_sb/v1.0/scripts`. Scripts and their settings cannot be changed through the API:
  `PUT /settings` answers `400` to a changed `Scripting` section. Values of environment variables are masked.
- **Validation codes** `InvalidScript`, `ScriptFileNotFound`, and `ScriptSettingIgnored`, also from `switchboard validate`.
- **Metrics** `switchboard_script_invocations_total` and `switchboard_script_duration_seconds`.

#### Packages and images

- The standalone server runs scripts as it is. Applications that embed Switchboard add the new NuGet package
  `SwitchboardApplicationProxy.Scripting` and call `ScriptHost.AttachAsync`. `SwitchboardApplicationProxy` has no new
  dependencies.
- The server image now has Python 3 (with `venv` and `pip`) and Node.js 24 (with `npm`), and is about 260 MB larger. The compose
  files mount `Docker/scripts/`, which has two samples.
- `Docker/compose-up.sh`, `compose-down.sh`, and `run.sh` had Windows line endings, which Linux shells refuse.

#### Fixes

- **Management API**: creating a duplicate origin, endpoint, user, or blocked header answers `409 Conflict` instead of `500`
  with a database message. `PUT` on a route, rewrite, or user that does not exist answers `404` instead of `200`. A
  credential can be sent back as `GET` returned it: an empty `BearerToken` keeps the stored token.
- **`GET /me`** has `isReadOnly`. The dashboard shows a read-only credential of an administrator as **Read-only**.
- **`switchboard validate`** reports ACME DNS-01 settings without a usable provider. `POST /config/validate` and
  `ApplyConfigurationAsync` no longer warn `OnDemandTlsWithoutGate` when the host supplies `OnDemandTlsAllowed`.
- **Default token warning**: every start logs a warning while a credential with the default token `sbadmin` still works. A
  changed `Management.AdminToken` does not disable that credential.
- **`/favicon.ico`** answered `500` when the server was started from another directory.

#### Documentation

- Every guide was checked against the code, claim by claim, and corrected. The corrections that matter most: the default
  credentials stay active when only `AdminToken` is changed, setting names in the load balancing guide, the order in which
  policies run, and what does not apply to gRPC calls and WebSocket upgrades.

### Changes in v7.4.1

Released 2026-12-15. A patch release: two security fixes, OpenAPI documentation for endpoints made through the
management API or the dashboard, and fixes. Upgrade if anyone other than an administrator has a writable credential or
a sign-in, or if you embed Switchboard with an `AuthenticateAndAuthorize` callback. Settings files and clients from
v7.4.0 keep working, and no database change is made. See [Upgrading from v7.4.0 to
v7.4.1](docs/MIGRATION.md#upgrading-from-v740-to-v741).

#### Security

- **Only administrators can grant or use administrator rights.** In earlier versions, a signed-in user or a writable
  credential without administrator rights could create an administrator, promote itself, create or regenerate an
  administrator's credential and read its token, or set a new admin token with `PUT /settings`. These now answer `403`:
  creating, promoting, changing, or deleting an administrator; creating, changing, regenerating, or deleting an
  administrator's credentials; and every `PUT /settings`. Others can still manage users and credentials without
  administrator rights. Read-only credentials were never affected.
- **A partial `PUT /settings` keeps the admin token and the database.** A body without `Management.AdminToken` reset the
  token to the public default `sbadmin`, and one without `Database` reset the database settings. Both are now kept, and so
  is an omitted `TcpSessionHistory`. Other omitted sections still return to their defaults, as documented.
- The body of a `403` from the management API carried `"StatusCode": 401`. It is now `403`, as documented.

- **The `AuthenticateAndAuthorize` callback must allow both.** A request reaches the origin only when the authentication and
  the authorization result are both `Success`. In earlier versions one of them was enough, so a caller who was
  authenticated but not authorized got through. The answer is `401`, or `403` with `LegacyDenialStatus`
  `DistinguishForbidden`.

#### OpenAPI documentation

- **Documentation through the management API and the dashboard.** Endpoints have an `OpenApiDocumentation` field
  (`ApiEndpointConfig.OpenApiDocumentation`), the same object `sb.json` takes. It is stored with the endpoint's policies,
  imported with a settings file, and included in the management OpenAPI document. Before, it could be set only in
  `sb.json` or in code. The endpoint editor has a new **API documentation** tab.
- **The gateway document is live.** Endpoint, route, and documentation changes show in it without a restart, when they
  reach the gateway (within about 3 seconds). Before, it was built once at startup. `DocumentPath`, `EnableSwaggerUi`, and
  `SwaggerUiPath` still need a restart; the other `OpenApi` settings apply as soon as they are saved.
- **Full JSON schemas.** `Schema` on a media type or a parameter takes a JSON Schema object and is written to the document
  as given. `OpenApi.Schemas` holds reusable schemas for `#/components/schemas/Name` references, edited in the dashboard
  under Settings.
- **Validation warnings.** `OpenApiRouteNotFound`: a documented method and pattern that is no route of the endpoint.
  `OpenApiSchemaNotFound`: a reference to a schema that is not in `OpenApi.Schemas`. Both are warnings from
  `POST /config/validate` and `switchboard validate`, and are logged at startup and on reload.
- The method of a documented route is compared without regard to case.

#### Fixes

- **On-demand TLS**: `SwitchboardHostOptions.OnDemandTlsAllowed` was never called in v7.4.0, because the daemon left it out
  of its copy of the options. With the callback as the only gate, every on-demand name was refused.
- **Learned affinity**: the periodic refresh of a session wrote the whole entry back, so a refresh that arrived after
  another instance deleted the session brought it back. A refresh now only extends an entry that still exists
  (`ISharedStateStore.RefreshAsync`, telemetry operation `expire`). Host stores that do not implement it keep working
  through a default implementation.
- **Shutdown**: a request that ended at the moment its listener stopped could fail the shutdown with a null reference, which
  left the other listeners, WebSockets, and stores to the process exit.
- **Origin drain**: a request whose origin was chosen just before a drain started could reach the origin after it was
  reported idle. Such a request now goes to another origin. `InFlightRequests` also no longer misses a request that is
  moving from waiting to active.

#### Tests and CI

- The tests that failed now and then in CI were fixed at their cause: history is recorded after the response, health checks
  and dial failures raced, PostgreSQL vacuumed between two size readings, drain counts were taken at the client, and the
  telemetry test counted flushes of other gateways. The stream allocation test uses fixed socket buffers on Linux, and the
  slow dashboard tests do less work.
- A daemon that fails to dispose now fails its test.

### Changes in v7.4.0

Released 2026-12-14. Gateway, observability, load balancing, and automatic TLS features (a certificate per host name
chosen by SNI, on-demand TLS, and an internal certificate authority), plus static responses, redirects, and response
rules, all off by default: a settings file, management API client, dashboard, or embedding application from v7.3.x
keeps working, and a configuration that uses none of the new settings behaves as in v7.3.1 (the `Compat` suite runs
unchanged). One nullable database column, `request_history.redactions`, and one table, `tls_certificates`, are added
at startup on SQLite and PostgreSQL. Requires Watson 8.1.0. See [Upgrading from v7.3.x to v7.4.0](docs/MIGRATION.md#upgrading-from-v73x-to-v740)
and the plan in `archive/TLS_IMPROVEMENTS.md`.

#### New features

- **HTTP Basic authentication** (`Authentication.Basic`): users with PBKDF2-SHA256 password hashes (no plaintext
  field), a realm challenge, constant-time verification with a bounded in-memory cache, and `Authorization` stripped
  before forwarding by default (`StripFromRequest`). `POST /_sb/v1.0/auth/basic/hash` hashes a password; the
  dashboard's Authentication tab hashes through it and stores only the hash.
- **Forward authentication** (`Authentication.ForwardAuth`): a subrequest to an external service (for example
  Authelia, oauth2-proxy, or Authentik) with an allow-list of client headers and `X-Forwarded-Method`, `-Proto`,
  `-Host`, `-Uri`, and `-For`. A `2xx` lets the request through and copies the listed headers to the origin (client
  copies are always removed, so they cannot be forged; `IdentityHeader` sets the identity for rate limits and
  history); any other answer is relayed to the client; an unreachable service is `503` and a timeout `504` (fail
  closed). Optional short success cache keyed by a header or cookie, pooled connections, and origin-style TLS
  settings.
- Built-in authentication is tried in the order API key, JWT, Basic, forward authentication; the first success
  authenticates. Metrics `switchboard_forward_auth_total` and `switchboard_forward_auth_duration_seconds`; auth
  failure reasons `denied`, `timeout`, and `unavailable`; analytics counters `AuthFailuresBasic`,
  `AuthFailuresForwardAuth`, and `ForwardAuthSubrequests`.
- **Composable match expressions** (`Match` on endpoints): `All`, `Any`, and `Not` groups over conditions, up to 8
  levels and 128 nodes, combined with the existing `MatchConditions` list by AND. Validation code
  `InvalidMatchExpression`. New condition sources `Method`, `Path`, `Host`, and `ClientIp`, and the operator `Cidr`.
  Regular expressions run on the non-backtracking engine when the pattern allows it; patterns that need backtracking
  keep working in `MatchConditions` with the 100 ms timeout and are rejected inside `Match`.
- **Request history redaction**: `RequestHistory.Redaction` (global rules and a masked `HashKey`) and `Redaction` on
  endpoint and HTTP listener `History` policies (`Rules`, `ReplaceGlobalRules`). Rules delete, hash (keyed
  HMAC-SHA256, `hmac:` prefix), mask (IPv4 and IPv6 prefixes), or replace (non-backtracking regular expression)
  request and response headers, query parameters, the client address, the path, and bodies before a record is
  stored. The same rules apply to the slow request list, the analytics client breakdown, gateway log lines, and
  spans. Records list what changed in `Redactions`. Validation codes `RequestHistoryRedactionInvalid` and
  `ListenerHistoryRedactionInvalid`.
- **Native Prometheus scrape endpoint**: `Telemetry.Metrics.Prometheus` (`Enable` false, `Path` `/metrics`,
  `RequireAuthentication` true) serves every Switchboard and Watson metric in the Prometheus text format 0.0.4 on the
  management listener, without an OpenTelemetry Collector and whether or not OTLP export is on. Names and labels
  match the Collector's Prometheus exporter, so the bundled Grafana dashboards work against either source. Also
  `SwitchboardDaemon.GetPrometheusMetrics()`, validation codes `PrometheusPathInvalid`, `PrometheusPathConflict`, and
  `PrometheusManagementDisabled`, and a commented scrape job in `Docker/telemetry/prometheus.yaml`.
- **Hash load balancing** (`LoadBalancingMode` `Hash`): a weighted rendezvous hash of a request key from the new
  endpoint field `LoadBalancingKey` (`KeySource`, `KeyName`, `Fallback`; default client IP with a `RoundRobin`
  fallback). Stable across instances with no shared state; only the keys of an origin that leaves move. New key
  source `Path`. Also on TCP endpoints, hashing the client address.
- **First available load balancing** (`LoadBalancingMode` `FirstAvailable`): active-passive in list order, for HTTP and
  TCP endpoints.
- **DNS SRV discovery** (origin `Connection.Srv`): one instance per SRV target address and port
  (`origin@address:port`), each with its own health checks, ejection, and drain; SRV priority becomes failover tiers
  and SRV weight becomes weights; refresh follows the record TTL within `MinRefreshSeconds` and `MaxRefreshSeconds`.
  An in-house DNS client (UDP, TCP for truncated answers) uses the host's resolvers or `Srv.Resolvers`. Works for HTTP
  and TCP origins. Health status fields `SrvTarget`, `SrvPriority`, and `SrvWeight`.
- **Waiting for an origin**: `RetryPolicy.WaitForOriginMs` (default 0, off) and `WaitForOriginPollMs` hold a request
  while no origin is available, up to the endpoint `TimeoutMs`, instead of answering `502` or `503` at once; never
  after a request body has been sent. Metrics `switchboard_origin_waits_total` and
  `switchboard_origin_wait_duration_seconds`; analytics counters `OriginWaits` and `OriginWaitTimeouts`.
- **DNS-01 challenges and wildcard certificates** for automatic TLS (`Acme.ChallengeType` `Dns01`, `Acme.Dns`).
  Built-in DNS providers: Cloudflare, AWS Route 53 (SigV4, no AWS SDK), RFC 2136 dynamic update with TSIG, and a
  generic webhook; embedding applications can supply an `IDnsProvider` through `SwitchboardHostOptions.DnsProvider`.
  The challenge waits until the records are visible on the zone's authoritative name servers (or configured
  resolvers) and follows `_acme-challenge` CNAME delegation. Provider secrets are masked in `GET /settings`.
- **ACME Renewal Information** (RFC 9773, `Acme.UseRenewalInfo`, default false): renew inside the ACME service's
  suggested window, at once when it signals a revoked certificate, and name the replaced certificate in the new
  order. Instances sharing a database renew once. `GET /acme` reports the challenge type, DNS provider,
  `RenewalInfo`, and `NextRenewalReason`.
- **Server command line**: `switchboard proxy --from :8000 --to http://host:port [--to ...] [--management[=port]]
  [--lb mode]` runs a reverse proxy with health checks and no settings file (in-memory database);
  `switchboard validate [path] [--json]` checks a settings file without binding ports and exits 0 (valid), 1
  (errors), or 2 (unreadable file or bad usage); also `--help`, `help <topic>`, and `--version`. The new public
  `SwitchboardSettingsValidator.Validate` runs the same checks in process.
- **Static response and redirect endpoints**: endpoint `Action` (`Proxy` default, `Respond`, `Redirect`) answers
  from the endpoint itself after its policies (IP filter, maintenance, authentication, decision hook, rate limit, and
  body size run first; CORS, response header rules, compression, and `RateLimit-*` headers still apply), with
  templated bodies, headers, and `Location` (route parameters by name, including catch-alls, and `{status}`), escaped
  for their context (JSON, HTML, URL parts, header values) and guarded against open redirects and header injection.
  HEAD gets headers only. Such endpoints take no origins (`400 InvalidEndpointAction`). Analytics source `Static`,
  counter `StaticResponses`, metric `switchboard_static_responses_total`, history tag `sb.action`.
- **Response rules** (`ResponseRules` on endpoints, up to 32, first match wins): replace the final origin response
  (after retries, failover, and stale-if-error) that matches a status list or range and an optional header condition
  with a static response, a redirect, Switchboard's error template, or a single forward to another origin. The
  origin body is discarded unread. Intercepted responses are never cached; an intercepted `5xx` still counts toward
  passive ejection; gRPC and WebSockets are excluded. Analytics source `Intercepted`, counter `ResponseRuleMatches`,
  metric `switchboard_response_rules_total`, history tags `sb.response_rule`, `sb.rule_action`, `sb.origin_status`.
  New validation codes `InvalidEndpointAction`, `InvalidResponseRule`, `ResponseRuleOriginNotFound`,
  `StaticEndpointIgnoredPolicy`, and `TemplateRouteParameterUnknown`.
- **A certificate per host name** (`Certificates`): `HostNames` and `IssuerRules` give each name its own
  certificate, chosen by SNI during the handshake on every TLS listener (exact name, then a wildcard one label up, then
  on demand, then the listener's own certificate), from ACME (HTTP-01 or DNS-01, wildcards included) or the internal
  CA, stored in the new `tls_certificates` table (shared by instances on one database) and renewed in the background
  (renewal information when `Acme.UseRenewalInfo`). Off by default: no selector is installed unless a feature needs it.
- **On-demand TLS** (`Certificates.OnDemand`): a name with no certificate gets one during its first handshake, only
  when every configured gate allows it (`AllowedNames`, an `AskUrl` that answers `200`, and
  `SwitchboardHostOptions.OnDemandTlsAllowed`); fails closed, with per-minute and concurrency limits, one issuance per
  name, a refusal cache, a handshake deadline (`HandshakeTimeoutMs`, then the listener's certificate), and
  least-recently-used eviction at `MaxCertificates`. Names the listener's own certificate covers are not issued again.
- **Internal certificate authority** (`Certificates.InternalCa`): a root (P-384) and a name-constrained intermediate
  (P-256, rotated automatically) issue short-lived certificates for internal names, `localhost`, and IP addresses
  without any external service. `GET /_sb/v1.0/tls/root-ca` downloads the root; instances sharing a database use one
  root.
- Management API: `GET /tls`, `GET /tls/root-ca`, `GET /tls/certificates`, `POST /tls/certificates/enumerate`,
  `GET` and `DELETE /tls/certificates/{name}`, `POST /tls/certificates/{name}/renew`; SDK
  `SwitchboardClient.TlsCertificates`. Metrics `switchboard_tls_certificate_selections_total`,
  `switchboard_tls_on_demand_total`, `switchboard_tls_certificate_issuances_total`. Validation codes
  `InvalidCertificateSettings`, `CertificateInternalCaDisabled`, `CertificateAcmeDisabled`,
  `CertificateNameNotCertifiable`, `OnDemandTlsWithoutGate`.
- Guide [docs/CERTIFICATES.md](docs/CERTIFICATES.md) (Let's Encrypt, wildcards, on-demand TLS, the internal CA and
  trusting its root, your own certificate, renewal, troubleshooting) and `Docker/tls-local`, a local stack that runs
  every certificate path against Pebble, with no public domain needed.
- **Dashboard**: Basic and forward authentication in the endpoint Authentication tab (passwords hashed by the server),
  a nested match expression editor with a readable summary, redaction rule editors and "Redacted" badges in request
  details, Prometheus settings, an endpoint action selector with Respond and Redirect editors, Static and Redirect badges, a Response rules section, a Certificates page (search, filters, paging, renew, delete, root CA download) with Certificates, On-demand TLS, and Internal CA settings, the Hash and First available modes with a key editor, SRV discovery and wait-for-origin
  fields, DNS-01 provider settings with the renewal information toggle, and the new ACME status rows. Strings in all
  14 languages. Version 7.4.0.
- Postman examples and requests for every new route and policy field.

#### Notes

- New enum values were appended (`LoadBalancingMode`, `RequestKeySourceEnum`, match condition sources and
  operators); clients that switch over them should handle the new values.
- `IEndpointPolicies` has new members (`Match`, `LoadBalancingKey`, `Action`, `Respond`, `Redirect`, `ResponseRules`); a class outside Switchboard that implements it
  must add them.
- When several instances share a database, upgrade them all before using `Hash`, `FirstAvailable`, or the other new
  settings: a 7.3.x instance does not know them (it would proxy a `Respond` or `Redirect` endpoint, which has no
  origins, and answer `502`).
- OCSP stapling is not available: Switchboard builds its certificate contexts offline (no OCSP fetching), although
  Watson 8.1.0 would now allow a stapled context. Revocation is handled through renewal information.
- Management API consistency fixes:
  - `Database.Type` is now returned as a name (`"Sqlite"`, `"Postgres"`) by `GET /settings`, as in the settings
    file; it was a number. `PUT /settings` accepts the name (refused before) or the number.
  - Origins created through the management API or the dashboard without `HealthCheckMethod` or `HealthyThreshold`
    now default to `GET` and `2`, the same as the settings file and the runtime; they defaulted to `HEAD` and `1`.
  - Postman requests, `docs/REST_API.md`, `LOAD_BALANCING.md`, and README examples use the PascalCase field names the
    API reads (some used camelCase, which the API ignores), and `scripts/check-api-docs.py` now checks every request
    body example against the OpenAPI schema.
- Dependency: Watson 8.1.0 (per-handshake certificate selection, `SslSettings.CertificateSelector`; also brings the
  8.0.2 to 8.0.4 fixes). One table, `tls_certificates`, is added at startup.
- Fixed while building per-name certificates: concurrent ACME orders on a fresh database could fail creating the ACME
  account ("UNIQUE constraint failed: acme_records.id"); account creation is now serialized.
- Security: `Microsoft.Bcl.Cryptography` is pinned to 10.0.16 (it arrived as 10.0.2 through
  `Microsoft.IdentityModel.Tokens`), for CVE-2026-128145 (GHSA-jhxf-6qff-p2jg, a .NET denial of service). The same
  advisory covers the .NET 10 runtime through 10.0.15: run Switchboard on runtime 10.0.16 or later (the 7.4.0 Docker
  images are built on it).

### Changes in v7.3.1

Released 2026-12-12. A fix for request body filters. No public API, settings, or database changes; a configuration
and callbacks that worked in v7.3.0 work unchanged. See
[Upgrading from v7.3.0 to v7.3.1](docs/MIGRATION.md#upgrading-from-v730-to-v731).

#### Fixes

- **A rejection thrown from the filter delegate is answered as a rejection.** `docs/EMBEDDING.md` allows a filter to
  throw `GatewayRequestBodyRejectedException` from a read or from the delegate (the
  `Func<GatewayRequestBodyContext, Stream, Stream>` that creates the filter), and the sample `BlobDigestFilter.Create`
  throws a `503` from the delegate when `TryReserveBuffer` returns `null`. Through v7.3.0 only a rejection from a read
  was recognized; one from the delegate was treated as any other exception, so the client got `500` `InternalError`
  instead of the rejection's response. The delegate's exceptions are now sorted exactly like those from a read:
  - A rejection gives the client its status, headers, and body (`x-sb-request-id` and CORS added). On a body in
    memory no origin is contacted; on a streamed body the upstream request is aborted before any body byte is sent,
    and it is not retried or failed over.
  - Telemetry and history record a rejection: `switchboard_hook_invocations_total{hook="request_body",outcome="reject"}`,
    `switchboard_gateway_rejections_total{policy="request_body_rejected"}`, `ErrorCategory` `request_body_rejected`,
    `ResponseSource` `Hook`, and the history error message `Request body rejected by filter`. Before, these were
    `outcome="error"`, `reason="exception"`, and policy `hook_error`.
  - A rejection whose response breaks the `Respond` rules is still a filter error (`500`, reason `invalid_response`),
    and any other exception is still a `500` with reason `exception`.
  - An `OperationCanceledException` from the delegate after the request was cancelled ends the filter as
    `cancelled`, as from a read, instead of as an error.
- Tests: `V73Unit_RequestBodyFilter.FilterException` covers a rejection from the delegate (streamed and in memory, a
  valid and an invalid response, reservations released); `V73Int_RequestBodyFilter` adds `DelegateRejectionHttp11`,
  `DelegateRejectionHttp2` (bodies in memory and streamed, with telemetry, completion summaries, and history), and
  `DelegateRejectionOverBudget` (the sample's `BlobDigestFilter.Create` with a hook buffer budget below its buffer,
  answered the same as a `503` from the first read).

### Changes in v7.3.0

Released 2026-12-12. Request body filters: an embedding application can inspect, hold back, change, or refuse a
request body while it streams to the origin. Off until configured: a configuration and callbacks that set none of the
new members behave as in v7.2.2 (the `Compat` suite runs unchanged). See
[Upgrading from v7.2.x to v7.3.0](docs/MIGRATION.md#upgrading-from-v72x-to-v730) and
[docs/EMBEDDING.md](docs/EMBEDDING.md#request-body-filters).

#### New features

- **Streaming request body filter** (plan item SB-12). For checks that need the whole body but cannot hold it in
  memory (a signature over every chunk of an upload, a checksum the client declared, a virus scan, a byte or rate
  limit of your own) and for changes made on the way (re-framing, encryption, redaction):
  - The endpoint opts in with `Hooks.RequestBodyFilter` (needs a `DecisionHandler`) and can name routes with
    `Hooks.RequestBodyFilterRoutes`. A `Continue` decision sets the new `GatewayDecision.RequestBodyFilterMode`:
    `Inspect` (hand on exactly the bytes read, framing and `Content-Length` kept) or `Transform` (any bytes; the
    origin gets a streamed body chunked). The decision's `State` reaches the filter.
  - The application registers a `Func<GatewayRequestBodyContext, Stream, Stream>` in the new
    `SwitchboardCallbacks.RequestBodyFilters` under the endpoint's key, or assigns `SwitchboardCallbacks.FilterRequestBody`.
    It wraps the client's body; the new abstract `GatewayRequestBodyFilterStream` leaves one `ReadAsync` to write.
    `GatewayRequestBodyContext` carries the request's identifiers, method, path, a copy of the headers, `State`,
    `ContentLength`, `IsBuffered`, and `TryReserveBuffer`, which reserves held bytes against the hook buffer budget.
  - To refuse, a read throws the new `GatewayRequestBodyRejectedException(status, contentType, body, headers)`: the
    upstream request is aborted, so the origin never receives the end of the body, and the client gets that response
    (`x-sb-request-id` and CORS added). Any other exception is a `500`. A refused body is never retried or failed
    over and does not count against the origin's health.
  - A body already in memory (hook-buffered, or up to 1 MiB with a declared length) is filtered before the cache and
    before any origin is contacted, under `HookTimeoutMs` (`504`); its output is held against the hook buffer budget
    (`503` with `Retry-After` when full) and sent on every retry.
  - The client's unread body (open question Q2, answered by test): over HTTP/2 and HTTP/3 the response is sent and
    only the request's stream is reset with `NO_ERROR`; the connection stays usable. Over HTTP/1.1 the connection is
    closed after the response, so the gateway first reads and discards up to 64 MiB or 5 seconds of the rest of the
    body; every client in the tests read the response, including clients that write their whole body before reading.
  - Fails closed with `500` `invalid_decision` before any origin is contacted for an endpoint without
    `RequestBodyFilter`, a route outside `RequestBodyFilterRoutes`, no delegate, gRPC, a WebSocket upgrade, or a
    decision that also calls `ReplaceBody`. Requests without a body never call the filter.
  - Telemetry: hook `request_body` with outcomes `pass`, `reject`, `error`, `cancelled`; error reason
    `invalid_length`; rejection policy `request_body_rejected` (response source `Hook` in analytics, completion
    summary `ErrorCategory`); hook buffer kind `request_filter`; one `hook request_body` span per body; and
    `GatewayRequestSummary.RequestBodyBytesForwarded`. Grafana's "12 HTTP gateway" transform panels include the hook.
  - `HookHandlerNotRegistered` gains hook `RequestBodyFilter` for an endpoint with `RequestBodyFilter` whose key
    resolves to no filter. `PolicyValidator` checks `RequestBodyFilterRoutes` like `DecisionBodyRoutes`.
  - Dashboard: the endpoint policy editor's Hooks tab shows the two fields (read-only, like the other keys).
  - `src/SampleGateway` has a new route, `PUT /v1/projects/{project}/blobs/{name}`, whose `BlobDigestFilter` hashes
    the upload as it streams, holds back the last 16 KiB, and refuses with `400` when the SHA-256 does not match
    `X-Content-SHA256`.

#### Performance

- Endpoints and decisions that do not ask for a filter run the 7.2.2 code path: the only new work per request is one
  field check. Measured against 7.2.2 in the same session (`benchmarks/run-hook-overhead.sh`, new `body-filter`
  arm); see [docs/BENCHMARKING.md](docs/BENCHMARKING.md#request-body-filter-730) and
  [benchmarks/RESULTS.md](benchmarks/RESULTS.md#request-body-filter-730).

#### For contributors

- New suites `V73Unit_RequestBodyFilter` and `V73Int_RequestBodyFilter`; `V71Int_EmbeddingGuide` runs the sample's
  blob route. The benchmark host gains the `body-filter` hook arm, and `run-hook-overhead` the `post16m` group.

### Changes in v7.2.2

Released 2026-12-09. A fix for content headers on requests with no body, fewer allocations in the TCP proxy, and a
release process that cannot ship the wrong assembly. No public API changes; a configuration that worked in v7.2.x
works unchanged.

#### Fixes

- **Content headers on requests with no body reach the origin** (plan item SB-10). Through v7.2.1 the gateway
  attached content headers only to a request body, so a body-less request lost the `Content-Type`,
  `Content-Language`, `Content-Disposition`, `Content-MD5`, or `Content-Encoding` the client sent. An object-store
  copy that replaces metadata (`PUT` with a copy source, a `REPLACE` directive, and a new `Content-Type`, no body)
  kept the old content type. Such a request is now sent with an empty body that carries the client's content
  headers, exactly as sent. Notes:
  - Requests that carry no content header are unchanged on the wire (the `Compat` suite runs unchanged).
  - `GET`, `DELETE`, `HEAD`, and `OPTIONS` requests with a content header and no body are now sent to an HTTP/1.1
    origin with `Content-Length: 0` (valid HTTP: it means "no body"). `POST`, `PUT`, and `PATCH` already were.
  - `TRACE` never gets content (RFC 9110 section 9.3.8).
  - A `Content-Encoding` the gateway decoded (`Compression.DecompressRequests`) is still not forwarded.
  - Known and unchanged: the outbound `Content-Type` is the client's (or a decision's `ReplacementContentType`), so a
    request `HeaderRules` entry or a decision header edit that sets or removes `Content-Type` has no effect, with or
    without a body.

#### Performance

- **TCP proxy reads and writes that wait no longer allocate** (plan item SB-11). The socket stream that the TCP relay
  pumps and TCP session handlers receive (`TcpSessionContext.ClientStream`, `TcpOriginConnection.Stream`) allocated
  its async state on every read or write that had to wait for the socket, about 180 bytes each, nearly every read
  of a request and response protocol. Its `ReadAsync` and `WriteAsync` now use pooled async method builders: 0
  bytes per waiting call in a Release build. Behavior, byte counts, telemetry, and exceptions are unchanged. As the
  `ValueTask` contract already requires, await each returned `ValueTask` once and do not store it.

#### For contributors

- **Release packaging** (plan item SB-9). `scripts/pack-release.sh` (and `.bat`) refuses a dirty working tree,
  checks that the `.csproj` `Version` and `Constants.SoftwareVersion` agree, deletes the Release output, packs into
  `artifacts/nuget/<version>/`, and runs `scripts/check-package.py`, which fails a package whose assembly, file, or
  informational version, commit, API markers (`scripts/package-api-markers.json`), documentation members, or
  symbol file do not match the package version. Never pack with `--no-build` or upload from `bin/Release`. A new CI
  job (`package`) packs and checks on every push and runs the TCP allocation suite in Release. See
  [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md#releasing).
- New suites `V72Int_EmptyBodyHeaders` and `V72Int_TcpStreamAllocation` (the allocation cases run against a Release
  build of `Switchboard.Core` and skip in Debug, whose async state machines always allocate).

### Changes in v7.2.1

Released 2026-12-09. Republishes v7.2.0: the 7.2.0 NuGet package contained the 7.1.0 assembly, documentation, and
symbols (it was packed with `--no-build` over an earlier Release build), so it had none of the v7.2.0 API. 7.2.1
contains the v7.2.0 code; there are no code changes. The `v7.2.0` Docker images were built from source and are
correct. Install 7.2.1 or later instead of 7.2.0.

### Changes in v7.2.0

Released 2026-12-09. Learned session affinity that works across replicas, streamed response transforms, larger
inspection limits with a memory budget, and one drain deadline that covers WebSockets. Everything new is off until
configured: a configuration that sets none of the new members behaves as it did in v7.1.0 (the `Compat` suite runs
unchanged). See [Upgrading from v7.1.x to v7.2.0](docs/MIGRATION.md#upgrading-from-v71x-to-v720) and
[docs/EMBEDDING.md](docs/EMBEDDING.md).

#### New features

- **Decision and transform delegates keyed by handler key** (plan item SB-4). `SwitchboardCallbacks` gains three
  registries keyed by an endpoint's `Hooks.DecisionHandler`: `DecisionHandlers`, `ResponseTransforms`, and
  `EventTransforms` (concurrent dictionaries with ordinal, case-sensitive keys; empty by default and never null).
  For each request the entry under the endpoint's key wins, else the single delegate (`DecideRequest`,
  `TransformResponse`, or `TransformEvent`), else the 7.1.0 outcome: `503` for a decision, `500` for a transform the
  decision needs. A host with several endpoints registers one delegate per key and writes no dispatcher of its
  own. The decision hook is read once per request and the transforms once when the decision is accepted, so an
  entry added, replaced, or removed after `StartAsync` applies to the next request. Requests that match no
  endpoint have no key and still go to `DecideRequest` only. `HookHandlerNotRegistered` (at start, on every
  `Callbacks` assignment, from `ApplyConfigurationAsync`, and from `POST /config/validate`) treats a decision key as
  resolved when `DecisionHandlers` has it or `DecideRequest` is assigned; transforms are not part of that warning.
  `src/SampleGateway` registers its tenant policy by key and keeps `DecideRequest` for its admin routes. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md#callbacks-and-handler-keys).
- **Host-supplied shared state store and learned affinity across replicas** (plan item SB-1).
  `SwitchboardHostOptions.SharedStateStore` lets an embedding application pass its own `ISharedStateStore` for shared
  rate limits and learned affinity, `LearnedAffinityStore` one for learned affinity only, and
  `SharedStateStoreTimeoutMs` (default 500, 50-60,000) bounds each operation on it. A host store is wrapped for
  telemetry and timeouts, never disposed by the daemon, overrides `SharedState.Store`, and is reported as
  `host:<Name>` by `GET /settings` and the dashboard. New `SharedStateBootstrap.Start` and
  `SharedStateValidator.Warnings(bool, ...)` overloads. `Affinity` gains `LearnedOnStoreFailure` (`Balance`,
  `LocalFallback`, `Reject503`), `LearnedOnOriginUnavailable` (`Forget`, `Keep`), and
  `LearnedRefreshIntervalSeconds` (0-302,400; validation code `InvalidLearnedRefreshInterval`), editable in the
  dashboard's endpoint policy editor. New telemetry values: rejection policy `affinity_store_unavailable` (a `503`
  with `Retry-After: 1` under `Reject503`) and learned affinity outcome `local_fallback`. See
  [EMBEDDING.md](docs/EMBEDDING.md#shared-state-from-the-host) and
  [POLICIES.md](docs/POLICIES.md#learned-affinity).
- **Origin health check interval down to 250 ms** (plan item SB-8). `OriginServer.HealthCheckIntervalMs` (and
  `OriginServerConfig.HealthCheckIntervalMs`) accept values from `OriginServer.MinHealthCheckIntervalMs` (250) up;
  the minimum was 1000. A smaller value still throws `ArgumentOutOfRangeException`, now with the message
  `HealthCheckIntervalMs must be at least 250 (was <value>).`, so a host that maps its own settings sees what is
  wrong. `POST /config/validate` and `ApplyConfigurationAsync` warn with `HealthCheckTimeoutExceedsInterval` when an
  origin's `HealthCheckRules.TimeoutMs` is greater than its interval. Checks of one target never overlap (the
  monitor awaits each check before scheduling the next; a test now proves it). The dashboard origin editor accepts
  250 and shows the warning next to the interval. See
  [docs/LOAD_BALANCING.md](docs/LOAD_BALANCING.md#active-health-checks).
- **Dot segments in paths, opt in** (plan item SB-6). `ApiEndpoint.PreservePathDotSegments` (default false; the
  `preserve_path_dot_segments` column, added at startup on SQLite and PostgreSQL) sends the path to the origin
  exactly as received or rewritten, with `.` and `..` segments and percent-encoding kept, for origins that treat the
  path as an opaque key (object stores). It covers HTTP requests (static `RewriteUrls` and decision rewrites
  included) and WebSocket upgrades. A decision's `RewritePath` may then contain dot segments
  (`GatewayDecision.Validate(bool)`, `GatewayDecisionContext.PreservePathDotSegments`); a leading `/` and no query,
  fragment, or control characters are still required. Route matching and every path-based policy still see the path
  as received. `POST /config/validate` warns with `PreservePathDotSegmentsWithPrefixPolicy` for an endpoint with the
  flag, a prefix route, and routes in both authentication groups. The dashboard endpoint editor has the checkbox,
  with a security note. See [docs/POLICIES.md](docs/POLICIES.md#dot-segments-in-paths-preservepathdotsegments).
- **Learned affinity in process** (plan item SB-3). `SwitchboardDaemon.LearnedAffinity` (`SwitchboardLearnedAffinity`)
  lets a host that ends, revokes, or creates sessions itself look up (`LookupAsync`), record (`RecordAsync`, for the
  endpoint's `LearnedTtlSeconds` or a given time-to-live of 1 second to 7 days), and forget (`ForgetAsync`) the
  origin a session value routes to, and read this instance's own session counts by origin (`CountSessionsByOrigin`,
  the `AffinitySessions` gauge view). Endpoints and origins are addressed by GUID or identifier (DNS instances by
  `origin@address`), as the drain API does. Values are digested exactly as the gateway digests them
  (`SharedStateKeys.Affinity`) and written to the learned affinity store, so a change applies on every instance
  sharing that store, and they are never logged. No entry names a draining origin (`RecordAsync` returns false); an
  unknown endpoint or an origin the endpoint cannot select throws `KeyNotFoundException`, recording on an endpoint
  that does not learn throws `InvalidOperationException`, and so does every member before `StartAsync`. Store
  failures return null or false and never throw. See
  [EMBEDDING.md](docs/EMBEDDING.md#learned-affinity-in-process).
- **Response mode chosen by content type, with streaming transforms** (plan item SB-2). `ResponseMode =
  ByContentType` picks the transform when the origin's headers arrive, by the first `GatewayResponseModeRule`
  (`ContentType` `type/subtype`, `type/*`, or `*/*`, and a `Mode`) matching the origin's `Content-Type`: the
  decision's `ResponseModeRules`, else the endpoint's new `Hooks.ResponseModeRules` (at most 32, editable in the
  dashboard's endpoint policy editor), else `GatewayResponseModeRule.Defaults()` (`text/event-stream` to
  `EventStream`, `application/x-ndjson` to `Stream`, everything else to `Buffered`). The new `Stream` mode relays
  the body through `TransformChunk` (or the keyed `ChunkTransforms` registry) one read (`ChunkFraming` `Raw`) or
  one line (`Lines`) at a time, strictly serially with no queue, so a slow client slows the origin. Event and
  chunk transforms can `EmitBefore` and `EmitAfter`, and with `NotifyStreamEnd` are called once more at the end
  of the stream (`IsEndOfStream`). `StreamItemLimitBytes` bounds each event, line, and emitted item.
  `BufferUnknownLength` lets `Buffered` read a body without `Content-Length` that ends within the limit, and
  replays a longer one byte for byte. `OnUnbufferableResponse = Stream` falls back to the streaming transforms.
  New: `GatewayResponseChunkContext`, `GatewayChunkFramingEnum`, `GatewayEventStreamContext.StatusCode`,
  `ContentType`, `IsEndOfStream`, `EmitBefore`, `EmitAfter`, `GatewayResponseContext.StreamMode`, the
  `InvalidResponseModeRule` validation code, the counter `switchboard_response_mode_resolved_total`, hook `chunk`
  (span `hook chunk`), and error reason `item_too_large`. `src/SampleGateway` adds a feed route that uses
  `ByContentType`. See [docs/EMBEDDING.md](docs/EMBEDDING.md#choosing-the-mode-by-content-type).
- **One drain deadline for pins, TCP sessions, and WebSockets** (plan item SB-7). `POST /origins/{id}/drain` takes an
  optional `OriginDrainOptions` body, and embedding hosts call the new
  `SwitchboardOrigins.DrainAsync(id, OriginDrainOptions, token)` overload (the old one passes default options).
  `DeadlineMs` (0 to 3600000, clamped) moves learned and cookie affinity pins and closes TCP sessions that long after
  the drain starts, overriding each endpoint's `Affinity.DrainTimeoutMs` and each TCP endpoint's `DrainTimeoutMs`.
  `CloseWebSockets` closes the WebSockets on the origin, its DNS instances, and its `HealthFrom` followers at the
  deadline: intercepted connections with a close frame carrying `WebSocketCloseCode` (default 1001; a code a close
  frame cannot carry is `400` from the API and `ArgumentOutOfRangeException` in process), tunnels on both sides.
  The options are stored with the drain (new nullable `origin_servers` columns `drain_deadline_ms`,
  `drain_close_websockets`, `drain_websocket_close_code`, added at startup on SQLite and PostgreSQL), so every
  instance on the database applies the same deadline from the same start time, and are shown read-only as
  `DrainOptions` on the origin. They apply when the drain starts; an undrain before the deadline cancels the closes
  still pending. `OriginDrainStatus` (and the live analytics draining-origin rows) gain `DeadlineUtc` and
  `WebSocketConnections`; `AffinityPinsUntilUtc` follows the deadline when one is given. WebSockets already count
  in `InFlightRequests`, so with `CloseWebSockets` `WaitForIdleAsync` returns once they are closed.
  `Shutdown.CloseWebSocketsAtDrainTimeout` (default false) closes the WebSockets still open when
  `Shutdown.DrainTimeoutMs` ends (intercepted ones with 1001, tunnels on both sides) and gives them up to 2 seconds
  to end. The dashboard's drain dialog has an optional deadline, a "close WebSockets" checkbox, and the close code;
  the live drain monitor shows the deadline and the WebSocket count; Settings edits the new shutdown flag. The
  sample gateway's admin drain uses a 2 second deadline that closes WebSockets. See
  [LOAD_BALANCING.md](docs/LOAD_BALANCING.md#one-deadline-for-everything) and
  [EMBEDDING.md](docs/EMBEDDING.md#origins-and-drain). Tests: `V72Unit_DrainDeadline`, `V72Int_DrainDeadline`.
- **Inspection size ceilings raised to 256 MiB, with a buffer budget** (plan item SB-5).
  `EndpointHooksPolicy.MaxDecisionBodyLimitBytes` (was 16 MiB), `EndpointHooksPolicy.MaxWebSocketMaxMessageBytes`
  (was 64 MiB), and `GatewayDecision.MaxResponseBufferLimitBytes` (was 64 MiB, also the ceiling of
  `StreamItemLimitBytes`) are now 256 MiB. The new `SwitchboardSettings.HookBuffers` (`HookBufferSettings`,
  `MaxTotalBytes`, default `0` = no limit, at most 64 GiB, read at start, one budget per daemon) bounds the bytes
  held for hooks at once: request bodies read for the decision hook, responses read for `Buffered` (including
  `BufferUnknownLength`), the single pending event or `Lines` line of a stream, and intercepted WebSocket messages
  being reassembled. Space is reserved before reading and released when the request, item, or message is done,
  whatever the outcome; nothing waits for space. A refused reservation gives the decision hook the new
  `GatewayBodyStateEnum.OverBudget` (the body then streams to the origin like `TooLarge`), sends a buffered response
  through `OnUnbufferableResponse`, fails an event or line stream as one over the item limit (`event_too_large`,
  `item_too_large`), and closes an intercepted WebSocket with `1013` (verdict `over_budget`). The new
  `Hooks.DecisionBodyBufferUnknownLength` (default false) also reads a chunked request body for the hook: one that
  ends within the limit is `Buffered` and sent to the origin from memory with a `Content-Length` (and can be
  retried); a longer one is `TooLarge` and streams on with the bytes already read sent first, byte for byte. New
  metrics `switchboard_hook_buffer_bytes` (up-down counter) and `switchboard_hook_buffer_rejections_total` (label
  `kind`: `decision_body`, `response`, `event`, `line`, `websocket`). `POST /config/validate` warns with the new
  code `LargeHookBuffer` for an endpoint whose decision body or WebSocket message limit is above 64 MiB while no
  budget is set. `HookBuffers` is in the settings file and `GET`/`PUT /settings` (restart required); the
  dashboard's Settings view edits it, and the endpoint policy editor's Hooks section shows the new flag. See
  [POLICIES.md](docs/POLICIES.md#hooks) and [EMBEDDING.md](docs/EMBEDDING.md#memory). Tests:
  `V72Unit_HookBuffers`, `V72Int_HookBuffers`.

#### Behavior changes and notes

- Empty registries change nothing. The `HookHandlerNotRegistered` message and the log lines for a missing decision
  handler or transform now name the registries as well as the single delegates.
- The `SharedStateNotShared` warning's text now describes any store that is not shared, including a host store whose
  `IsShared` is false (plan item SB-1). The code is unchanged.
- `GET /settings` carries `sharedStateStoreInUse`, `learnedAffinityStoreInUse`, and `restartRequiredNote` only on an
  instance that uses a host store; otherwise the response is unchanged (plan item SB-1).
- A client that disconnects during a learned affinity lookup is no longer counted as a store failure (plan item SB-1).
- An origin `HealthCheckIntervalMs` from 250 to 999 used to throw at assignment (and fail a settings file or a
  management API body); it now works (plan item SB-8). Every value accepted before is still accepted.
- Without `PreservePathDotSegments` nothing changes (plan item SB-6). For the record, as in 7.1.0: the listener hands
  `/b/a/../k` (and `/b/a/%2E%2E/k`) to routing and hooks as received, and the request to the origin carries `/b/k`,
  because the outbound URI resolves dot segments; WebSocket upgrades too.
- `GatewayResponseModeEnum.Stream` and `ByContentType` and `UnbufferableResponseEnum.Stream` are appended values;
  a `switch` over these enums needs a default branch (plan item SB-2). Decisions that leave the new members at
  their defaults behave as in v7.1.0. An invalid rule in a decision answers `500` (`invalid_decision`); an invalid
  endpoint rule is rejected with `400` by the management API. Hook errors in a stream carry the hook (`event` or
  `chunk`) and the reason `event_too_large` or `item_too_large`; both answer `502` before the first byte.
- A drain without options, and `POST /origins/{id}/drain` without a body (or with `{}`), behave as in 7.1.0
  (plan item SB-7). Draining an origin that is already draining keeps its original options; undrain first to change
  them. A v7.1.x instance sharing the database applies the drain but ignores its options.
- Values above the old inspection maxima used to be clamped silently and now take effect (plan item SB-5): a
  `Hooks.DecisionBodyLimitBytes` above 16 MiB, a `Hooks.WebSocketMaxMessageBytes` above 64 MiB, and a decision's
  `ResponseBufferLimitBytes` or `StreamItemLimitBytes` above 64 MiB now hold up to 256 MiB per request or message.
  The three `Max...` maxima are `public const` fields, so their values are compiled into the code that reads them;
  a host that reads them sees the new values only after it is recompiled against 7.2.0.
  `GatewayBodyStateEnum.OverBudget` is an appended value, so a `switch` over the enum needs a default branch. With
  `HookBuffers.MaxTotalBytes` at its default `0` and `DecisionBodyBufferUnknownLength` off, nothing else changes.

### Changes in v7.1.0

Released 2026-12-09. Hooks, a lifecycle, and configuration in code for applications that embed the library, plus
inbound PROXY protocol v2 on TCP listeners. Everything new is off until configured: a configuration without hooks
behaves as it did in v7.0.1, apart from the `HEAD` fix below. See
[Upgrading from v7.0.x to v7.1.0](docs/MIGRATION.md#upgrading-from-v70x-to-v710) and
[docs/EMBEDDING.md](docs/EMBEDDING.md).

#### New features

- **Embedded host lifecycle** (plan item E1). `new SwitchboardDaemon(settings, SwitchboardHostOptions)` lets an
  application that embeds the library decide what the daemon does on its behalf. `AutoStart = false` makes the
  constructor validate, open the database, seed, and import, and stop there: nothing listens and no background
  loop runs until `StartAsync`, so callbacks assigned in between handle the very first request. `StartAsync` runs
  once (a second call, or a call after `StopAsync`, throws `InvalidOperationException`; after `Dispose`,
  `ObjectDisposedException`), and `IsStarted` reports the state. `SeedDefaultAdmin = false` creates no default
  user, credential, or token; with it, a management API left on with no `Management.AdminToken` or with the
  default `sbadmin` stops construction with `ManagementConfigurationException` (`AdminTokenRequired`).
  `PersistGeneratedSecrets = false` keeps a generated `Management.SecretEncryptionKey` in memory.
  `SettingsFilePath = null` turns off every settings-file read and write; on such an instance `PUT /settings`
  answers `409 SettingsFileDisabled` and changes nothing, and the dashboard explains why. The old constructor is
  unchanged: it is the new one with every option at its default. The TCP proxy holds the same callbacks instance
  as the gateway (`TcpProxyService.Callbacks`), from which TCP session handlers and the TCP completion callback
  are read. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md); `src/SampleApplication` uses all of it.
- **Configuration without a database server** (plan item E2). `"Database": { "Type": "Sqlite", "Filename": ":memory:" }`
  keeps everything in a private in-memory database for the life of the daemon; two daemons in one process never
  share one, and nothing reaches disk. The daemon logs the choice at startup, as a warning when the management API
  is on, since API changes then do not survive a restart. `SwitchboardDaemon.ApplyConfigurationAsync` replaces the
  running origins, endpoints (with their `Hooks` policies), TCP endpoints (with their `Handler` keys), and blocked
  headers with a `SwitchboardConfiguration` built in code. It validates first with the `POST /config/validate`
  checks (plus `IdentifierRequired`, `DuplicateIdentifier`, and `InvalidRewritePattern`) and throws `SwitchboardConfigurationException`, with every `ConfigurationIssue`, before
  changing anything. A valid configuration is written in one transaction and goes live in the same step, so no
  later reload restores what it removed. Origins that stay keep their health, ejection, drain, and DNS instances.
  Applied resources are reported and protected like settings-file resources. `ReloadConfigurationAsync` reads the
  stored configuration at once. See [docs/EMBEDDING.md](docs/EMBEDDING.md#configuration-in-code).
- **History and analytics loops run only when they are on** (plan item E2). With `Analytics.Enable` false the
  analytics flush, janitor, and gauge sampler do not start, and no `analytics_instances` row is written, even at
  shutdown. The TCP session and management history writers and cleanup start when their history is on, and storage
  measurement when analytics or any history is. Switching one on through `PUT /settings` starts its loops. A kind
  that was off at startup gets no retention cleanup until it is switched on, as request history already behaved.
- **Origin status and drain in process** (plan item E10). `SwitchboardDaemon.Origins` lists origins and DNS
  instances with health, drain state, requests in flight, and TCP connections, and drains, undrains, and waits for
  an origin to go idle (`WaitForIdleAsync`, which honors cancellation), by GUID or identifier as the API accepts.
  The management API's drain routes now call the same methods; their responses are unchanged. A drain made in
  process is stored like an API drain. See [docs/EMBEDDING.md](docs/EMBEDDING.md#origins-and-drain) and
  [docs/HIGH_AVAILABILITY.md](docs/HIGH_AVAILABILITY.md).
- **Request decision hook** (plan item E3). An application that embeds Switchboard can assign
  `Callbacks.DecideRequest` and name a handler key in an endpoint's new `Hooks` policy
  (`Hooks.DecisionHandler`). The hook runs after the IP filter, maintenance, the HTTP/1.0 block, and
  authentication, and before rate limiting, body checks, the WebSocket upgrade, the cache, and origin selection.
  It sees the matched endpoint, the handler key, route parameters, the resolved client address, the request ID,
  and the trace ID. It can answer the request with any status from 200 to 599 (`GatewayDecision.Respond`), or let
  it through with a rewritten path, query, and headers, an identity and claims for rate limits, affinity,
  pinning, and the auth context header, an opaque `State`, and request history tags. It fails closed: 500 on an
  exception or an invalid decision, 504 on a timeout (`Callbacks.HookTimeoutMs`, default 5000 ms, or
  `Hooks.DecisionTimeoutMs`), and 503 when an endpoint names a handler that no hook serves. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md) and [docs/POLICIES.md](docs/POLICIES.md#hooks).
- **Request bodies in the decision hook** (plan item E4). An endpoint that sets `Hooks.DecisionBodyLimitBytes`
  (up to 16 MiB), optionally narrowed to some routes with `Hooks.DecisionBodyRoutes`, has request bodies within
  that limit and within `MaxRequestBodySize` read before the hook and handed over in
  `GatewayDecisionContext.Body` (`BodyState` `Buffered`). Larger bodies report `TooLarge`, and chunked uploads,
  gRPC calls, and other routes report `Streamed`; none of them is read, so large uploads keep streaming. With
  `Compression.DecompressRequests` the hook sees the decoded body. `GatewayDecision.ReplaceBody` sends a new body
  with its own `Content-Length` on every attempt (without the client's `Content-Encoding` when the body was
  decoded), and a buffered body can be retried. See [docs/POLICIES.md](docs/POLICIES.md#request-bodies-in-the-hook).
- **Response transforms** (plan item E5). A `Continue` decision can set `ResponseMode` to have the origin's
  response pass through the application: `HeadersOnly` (`Callbacks.TransformResponse` may change the headers, for
  example `Location`), `Buffered` (it may change the status, headers, and body of a response with a
  `Content-Length` up to `ResponseBufferLimitBytes`, 1 MiB by default and at most 64 MiB), or `EventStream`
  (`Callbacks.TransformEvent` may forward, change, or drop each server-sent event, parsed across reads; unchanged
  events are sent byte for byte). The transform runs once, on the response that is sent, never on one that is
  retried, and before Switchboard adds `x-sb-*`, CORS, `RateLimit-*`, the affinity cookie, response header rules,
  and compression. For `Buffered` and `EventStream` the origin is asked for `Accept-Encoding: identity`, and a
  gzip, deflate, or br body is decoded for a `Buffered` transform when the origin compresses anyway. A response
  that cannot be buffered is passed through with `HeadersOnly` semantics, or answered 502 with
  `OnUnbufferableResponse = Fail502` (rejection policy `response_unbufferable`). HEAD, 204, and 304 get
  `HeadersOnly` semantics; gRPC, WebSocket upgrades, `Respond` answers, and gateway errors are never transformed.
  A request that asks for a transform bypasses the response cache. `HEAD` gets `HeadersOnly` semantics and keeps
  the origin's `Content-Length` (the untransformed length) with a `Buffered` or `EventStream` transform. Failures
  are closed: 500 for an exception or an invalid result and 504 for a timeout before any byte is sent; once an
  event stream has started, it is closed. A decision that asks for a transform whose delegate is unassigned answers 500 before the origin is
  contacted. See [docs/EMBEDDING.md](docs/EMBEDDING.md#response-transforms) and
  [docs/POLICIES.md](docs/POLICIES.md#response-transforms).
- **`Callbacks.DecideUnmatchedRequests`** hands requests that match no endpoint to the hook, so an application
  can serve routes of its own. `Continue()` falls through to the usual 400.
- **`Callbacks.LegacyDenialStatus`.** With `DistinguishForbidden`, a result from `AuthenticateAndAuthorize`
  whose authentication succeeded and whose authorization was denied is answered 403 `Forbidden`. The default,
  `AlwaysUnauthorized`, keeps the 7.0 behavior.
- **Request history tags.** Tags set by the hook are stored in the new `request_history_tags` table (both
  database drivers, created at startup), returned as `Tags` on history records, and filterable with `tags`
  (`GET /history?tags=tenant:acme`) or `Tags` (`POST /history/enumerate`). They are deleted with their records by
  retention, `MaxRecords`, the cleanup route, and single deletes. A decision can also keep one request's bodies
  out of history (`CaptureBodies = false`).
- **`HookHandlerNotRegistered`** warning from `POST /config/validate` and `ApplyConfigurationAsync`, when the
  daemon starts (`StartAsync`, or the constructor with `AutoStart`), and when `Callbacks` is assigned after that, for
  an endpoint whose handler key the running process cannot resolve. The warning carries `endpoint`,
  `handler`, and `hook` (`Decision`, `WebSocket` for `Hooks.WebSocketInterceptor`, or `TcpSession` for a TCP
  endpoint's `Handler`; see below). The dashboard shows it on the overview.
- **Analytics response source `Hook`** for answers produced by the hook. Only answers with a status of 400 or more
  also count in `switchboard_gateway_rejections_total` (policy `hook_respond`).
- **Telemetry:** `switchboard_hook_invocations_total{hook,outcome}`, `switchboard_hook_duration_seconds{hook}`,
  `switchboard_hook_errors_total{hook,reason}`, shared by every hook (`decision`, `tcp_session`, `websocket`,
  `response`, `event`), a `hook decision` span per call, and three panels on the "33 Policies and security"
  Grafana dashboard. Response transforms add outcomes `transform`, `forward` and `drop` (the event values, which
  WebSocket interception uses too), and `unbufferable`, reasons `invalid_response` and `event_too_large`, spans
  `hook response` and `hook event`, and a "Response transforms" row on the "12 HTTP gateway" Grafana dashboard.
- **Dashboard:** the endpoint form and view show the `Hooks` policy read-only, request history shows tags and
  filters by them, and the overview shows the new warning, in all 14 languages.
- **Inbound PROXY protocol v2 on TCP listeners.** Behind an L4 load balancer (AWS NLB, HAProxy, another
  Switchboard), a TCP listener can read the balancer's PROXY v2 header and use the client it names. New
  `Listeners.Tcp[]` settings: `AcceptProxyProtocol` (`None` by default, `V2` to require the header, `V2Optional`
  to accept it), `TrustedProxies` (the addresses and CIDR ranges allowed to send it; required when the mode is not
  `None`), and `ProxyHeaderTimeoutMs` (default 3000). The resolved client is what the endpoint's IP filter checks,
  what TCP session history, analytics, and spans record, and what the outbound PROXY v2 header carries, so two
  Switchboard tiers keep the original client's address and port. Restart required, like every listener setting.
  - New validation codes `ProxyProtocolTrustedProxiesRequired` and `ProxyProtocolTrustedProxyInvalid` (startup,
    `PUT /settings`, `POST /config/validate`).
  - New TCP close reason `ProxyProtocolRejected` (outcome `Rejected`) and `switchboard_tcp_connections_total`
    outcome `rejected_proxy_protocol`, for connections refused for their header.
  - TCP sessions (stored and live) carry `PeerAddress` (the balancer, when a header was read) and
    `ProxyProtocolReceived`. The `tcp_session_history` table gains `peer_address` and `proxy_protocol_received`
    on SQLite and PostgreSQL; existing databases are migrated at startup.
  - `ListenerInfo.AcceptProxyProtocol` on `/listeners` for TCP listeners.
  - New metric `switchboard_proxy_protocol_inbound_total` (`listener`, `result`), charted on the Grafana TCP
    overview dashboard.
  - Dashboard: the Settings page TCP listener form edits the new settings, the Listeners page marks TCP listeners
    that accept the header, and the TCP session details show the peer address and whether a header was received.
- **TCP session handlers (embedding).** An application that embeds Switchboard can take over the TCP sessions of a
  TCP endpoint: it registers an `ITcpSessionHandlerFactory` in `SwitchboardCallbacks.TcpSessionHandlers` under a
  key, and the endpoint's new `Handler` setting names that key. Each connection then runs the handler instead of
  the plain relay, so it can answer a login itself (for example a Redis `AUTH`), dial origins when and as often
  as it decides (`TcpSessionContext.DialOriginAsync`, with the endpoint's load balancing, failover, health, and
  PROXY header), reconnect when an origin goes away, and relay the rest with the new `TcpRelay.PumpAsync`. The
  IP filter, connection limits, inbound PROXY header, SNI capture, idle and lifetime limits, draining (with a
  `DrainToken` notice before the deadline), TCP session history, and telemetry apply as before. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md#tcp-session-handlers).
  - `TcpEndpoint.Handler` (null by default; 1 to 64 letters, digits, `_`, `-`, `.`, or `:`, the rule of the HTTP
    hook keys) in the settings file, the API,
    and the OpenAPI document. The `tcp_endpoints` table gains `handler` on SQLite and PostgreSQL; existing
    databases are migrated at startup. New validation error `TcpEndpointHandlerInvalid`.
  - Fail closed: a key with no registered handler closes each connection at accept, and `POST /config/validate`
    warns `HookHandlerNotRegistered` (with `hook` `TcpSession`). A handler that throws resets the client.
  - New TCP close reasons `HandlerClosed` (outcome `Clean`) and `HandlerError` (outcome `ResetOrTimeout`), and
    `switchboard_tcp_connections_total` outcomes `handled` and `handler_not_registered`.
  - New metric `switchboard_tcp_handler_sessions_total` (`outcome`); handlers also count on the shared hook
    metrics with `hook` `tcp_session` (session time stays on `switchboard_tcp_connection_duration_seconds`), a
    `hook tcp_session` span,
    and a TCP session handlers row on the Grafana TCP overview dashboard.
  - Dashboard: the TCP endpoint form and view show the handler key read-only ("Set by the embedding
    application"), and TCP sessions label the new close reasons.
- **WebSocket message interception** (plan item E7). An application registers an `IWebSocketInterceptorFactory`
  under a key in `Callbacks.WebSocketInterceptors` and names it in `Hooks.WebSocketInterceptor`. After the
  origin's `101`, such a connection is relayed message by message: the interceptor sees every complete text and
  binary message from either side (fragments reassembled, up to `Hooks.WebSocketMaxMessageBytes`, default 1 MiB)
  and forwards, replaces, drops, replies, or closes. It receives the decision hook's `State`. The upgrade is sent
  without `Sec-WebSocket-Extensions`. A message over the limit closes with 1009; an interceptor exception, null
  verdict, or timeout closes with 1011; a key with no factory answers the upgrade with 503 and is reported as
  `HookHandlerNotRegistered` (`hook` `WebSocket`). `SwitchboardDaemon.GetWebSocketConnections` lists open
  intercepted connections per endpoint, and their `IWebSocketConnectionHandle.CloseAsync` ends one; shutdown
  closes them with 1001. Telemetry: `switchboard_ws_messages_intercepted_total{direction,verdict}`, hook
  `websocket` on the `switchboard_hook_*` metrics, a `hook websocket` span per message, and a row on the
  "13 WebSockets, SSE, and gRPC" Grafana dashboard. Endpoints without an interceptor still relay bytes. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md#websocket-interception).
- **Completion callbacks (embedding).** `Callbacks.RequestCompleted` receives a `GatewayRequestSummary` once per
  HTTP request after it ended: proxied requests, `Respond` answers, policy refusals, timeouts, client aborts,
  unmatched requests, CORS preflights Switchboard answered, and WebSocket upgrades once the tunnel closed (with the
  tunnel's duration). `Callbacks.TcpSessionCompleted` receives a `TcpSessionSummary` once per TCP connection,
  including handler sessions (with the session's `State`) and connections closed at accept. Summaries carry the
  request or connection ID, listener, endpoint, origin, paths as received and as sent, status or close reason,
  timings, bytes, the client address (the PROXY header's on TCP), the response source and an error category, and
  the decision's `State` and history tags; never headers, bodies, or query strings. See
  [docs/EMBEDDING.md](docs/EMBEDDING.md#completion-callbacks).
  - The callbacks run off the request path on one background consumer behind a bounded queue
    (`Callbacks.CompletionQueueCapacity`, default 10,000). A full queue drops the summary and counts it on the new
    `switchboard_completion_dropped_total` (`kind`), so each request yields one summary or one counted drop. A
    callback that throws is logged with the ID only, counted on the shared hook metrics (`hook`
    `request_completed` or `tcp_session_completed`), and not retried. `StopAsync` and `Dispose` drain the queue for
    up to `Shutdown.DrainTimeoutMs`.
  - With neither callback assigned nothing is built or queued.
  - A "Completion callbacks" row on the "33 Policies and security" Grafana dashboard (drops, calls, errors).
- **Sample gateway** (plan item E11). `src/SampleGateway` is a runnable multi-tenant gateway that uses every hook:
  a static token table, a decision hook that answers 401, 403, and 404 and rewrites paths, a JSON request body
  rewrite, JSON response and server-sent event transforms that map internal names back, a WebSocket interceptor
  that renames a field both ways, a TCP session handler that asks for a password line and then relays with
  `TcpRelay.PumpAsync`, per-tenant usage counters from the completion callbacks, and admin routes (served from the
  hook for unmatched requests) that drain origins through `daemon.Origins` and close a tenant's WebSocket
  connections. It brings its own HTTP, SSE, WebSocket, and TCP echo origins, so `dotnet run` is all it takes, and
  prints a command to try each feature. It runs with an in-memory database, no settings file, no default
  administrator, and the management API off. `src/SampleApplication` stays the minimal example.
- **Embedding guide rewritten.** [docs/EMBEDDING.md](docs/EMBEDDING.md) is now one guide with a table of contents:
  lifecycle, host options, configuration in code, the request pipeline with every hook point, each hook's contract
  and failure behavior, request bodies, response transforms, caching and compression, WebSockets, TCP handlers,
  completion callbacks, origins and drain, several instances, telemetry, and a security checklist. Every C# example
  is quoted from the sample gateway.

- **`GatewayDecision.CacheVaryKey`.** A decision that rewrites the request can name a cache partition (1 to 256
  characters, no control characters). The request is then looked up and stored under its URL plus that key, so only
  requests whose decision gave the same key share entries; purging the URL still covers every partition. See
  [docs/CACHING.md](docs/CACHING.md#decision-hooks-that-rewrite-requests).

#### Fixes

- **A proxied `HEAD` answered `Content-Length: 0`.** The gateway now relays the `Content-Length` of the origin's
  `HEAD` response (the length a `GET` would return, RFC 9110 section 9.3.2), with no body, over HTTP/1.1, HTTP/2,
  and HTTP/3. `HEAD` is never compressed, so with `Compression` on it reports the origin's uncompressed length. An
  origin `HEAD` response without a `Content-Length` is still answered with `Content-Length: 0`. `HEAD` answered from
  the response cache already carried the stored entry's length and is unchanged.
- **CORS over HTTP/2 (no change needed).** The `Compat` suite recorded `access-control-*` headers on a gRPC
  response over HTTP/2 that HTTP/1.1 responses did not carry. They were the test gRPC origin's own headers, relayed
  as documented when no CORS policy is enabled. New tests confirm that gateway responses over HTTP/2 carry no CORS
  headers without a policy, exactly the policy's headers with one, and that the management listener keeps
  `Access-Control-Allow-Origin: *`. `docs/POLICIES.md` now says this holds on every protocol, and that duplicate
  request headers reach the origin joined with a comma (`X-Custom: one,two`).

Fixes from the review of the 7.1.0 work, before release:

- **A rewriting decision could serve one tenant's cached response to another.** The cache key is the client's URL,
  so two callers whose decisions rewrote the same URL to different origin paths, queries, headers, or bodies could
  share an entry. A `Continue` decision that sets `RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, or
  `ReplaceBody` now bypasses the cache (`X-Cache: BYPASS`: no lookup, no store, no stale-while-revalidate refresh)
  unless it sets `CacheVaryKey`.
- **A client that left during the decision hook was counted as a hook error.** It is now a client disconnect:
  status `499` (error category `client_disconnected`), hook outcome `cancelled` (new label on
  `switchboard_hook_invocations_total`), and no hook error.
- **`TcpRelay.PumpAsync` could leave a pump running after an unexpected stream exception.** Any exception in either
  direction now resets both sides, both pumps are awaited and their buffers returned, and the caller gets the
  original exception.
- **Concurrent `TcpSessionContext.DialOriginAsync` calls raced.** They are now serialized per session, and each
  returns its own origin connection.
- **Disposing the daemon while a TCP session handler ignored its token** stopped history and the completion queue
  first, losing the session's row and summary. `Dispose` now waits through the handler's exit window (at most about
  9 seconds) before it stops them.
- **Health checks kept probing origins after `Dispose` or `StopAsync`.** The daemon now stops them.
- **`ApplyConfigurationAsync` threw after committing when the reload that followed failed.** It now returns a
  `ConfigurationReloadPending` warning, and the next reload (the periodic one or `ReloadConfigurationAsync`) makes the
  committed configuration live.
- **`" :memory: "`** with surrounding white space was treated as in-memory by the driver but not by the startup
  checks. Both now trim and ignore case.
- **The legacy `AuthenticateAndAuthorize` callback** was read from `Callbacks` a second time during a request, so a
  concurrent reassignment could pair it with another instance's decision hook. The request's snapshot is used.
- **Server-sent event parsing** copied the buffer once per event; a read with many small events was quadratic. It
  now compacts once per read.
- **Default credentials with `SeedDefaultAdmin = false`.** A database seeded by an earlier start keeps the default
  user and the `sbadmin` credential; the start now warns about each (naming the account or credential, never the
  secret). A `Management.AdminToken` of only white space is refused like an empty one.
- **Hook keys follow one rule.** `Hooks.DecisionHandler`, `Hooks.WebSocketInterceptor`, and `TcpEndpoint.Handler` are
  1 to 64 letters, digits, `_`, `-`, `.`, or `:` (the decision and interceptor keys allowed up to 128, the TCP key
  any 64 characters without white space). The OpenAPI document and validation messages state the rule.

#### For contributors

- `scripts/check-embedding-guide.py` checks every C# block in `docs/EMBEDDING.md` against the region of
  `src/SampleGateway` it quotes (`// guide:begin <name>` to `// guide:end <name>`, named in an
  `<!-- example: <name> -->` comment before the block), and fails on an unused region or an unmatched marker. The
  CI `api-docs` job runs it. `Test.Shared` references the sample, and the `V71Unit_EmbeddingGuide` and
  `V71Int_EmbeddingGuide` suites run it end to end.
- New `Compat` test suite: a v7.0.1 configuration, with no new hook or setting, driven through every endpoint
  policy area, a WebSocket upgrade, server-sent events, gRPC, and two TCP endpoints. It compares the request a
  recording origin receives and the response a raw-socket client receives with goldens recorded from v7.0.1, so any
  change on the wire for an existing configuration fails it. It runs with the full suite on SQLite and PostgreSQL.
- Baselines of v7.0.1 in `benchmarks/baselines/v7.0.1/`: full test suite results on both database providers and the
  `run-baseline` benchmark rounds for HTTP and TCP.
- Hook overhead benchmarks: the harness's `--hooks` option runs a new benchmark host (`src/Test.BenchmarkHost`) that
  embeds the daemon and assigns one hook arm in code (decision, buffered body and response transform, WebSocket
  interceptor, TCP session handler, completion callbacks), `--inbound-proxy-v2` measures inbound PROXY v2, and
  `load` gained `--method POST` and `--protocol websocket`. `benchmarks/run-hook-overhead.sh` runs the matrix; the
  measured costs are in `benchmarks/RESULTS.md` (no hook assigned: nothing measurable against v7.0.1). `ci-gate` now
  also runs the routing and integrity probes through the benchmark host with no hook assigned. The harness's
  `--environment-note` option, refused as unknown before, works.
- The `V7Int_Embedding` first-start case also checks that nothing at all is written to standard output when console
  logging is off.
- Fixed a flaky `V7Int_Drain` case ("A drained origin gets no new requests..."). The gateway counted the request
  in flight before the origin had read its artificial delay, and the test then set that delay to 0, so under load
  the slow request could finish before the drain call. The test origin now has `RequestGate` and
  `HeldRequestCount`, which hold a request at the origin until the test releases it. The drain case and the
  `V7Int_Readiness` shutdown cases that slept and hoped a request was in flight now wait until the origin holds it.

### Changes in v7.0.1

A fix release for applications that embed the library and for anyone who collects standard output. Settings files,
the database schema, the management API, and the dashboard are unchanged. See
[Upgrading from v7.0.0 to v7.0.1](docs/MIGRATION.md#upgrading-from-v700-to-v701).

#### Fixes

- **First start printed secrets.** When the database had no users, `SwitchboardDaemon` printed a banner to
  standard output with the default administrator's password and bearer token, through
  `Console.WriteLine` in library code. An application embedding the library could not suppress it, and a log
  collector reading standard output stored both values. The banner is gone. One warning through the logging
  module names the account, its email, and the GUIDs of the user and the credential, and says the documented
  defaults are in use; it never contains the password or the token. The defaults themselves are unchanged and
  documented under "Default credentials" in the README and in `docs/REST_API.md`.
- **Replacing `SwitchboardDaemon.Callbacks` had no effect.** An instance assigned after the daemon was
  constructed was ignored, because the gateway kept the instance it was given at startup. The gateway now uses the new instance for requests that
  start after the assignment. Assigning null used to leave the property null; it now installs an empty
  `SwitchboardCallbacks`.

### Changes in v7.0.0

Upgrade steps: [docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md).

#### Breaking changes in v7.0.0

Each change is described in full, with the startup error or symptom and the fix, in
[docs/V6_TO_V7_MIGRATION.md](docs/V6_TO_V7_MIGRATION.md#breaking-changes).

- **The management API has its own port.** The management API, `/openapi.json`, and `/swagger` (the gateway's
  document and Swagger UI too) are served only on the management listener: `Management.Hostname`,
  `Management.Port`, and `Management.Ssl` (defaults `*`, **9000**, TLS off). Scripts, tools, and the dashboard
  that called port 8000 must call the management port. A gateway port does not serve the management API and
  sends no CORS headers for it, so a dashboard pointed at a gateway port fails with a network or CORS error.
- **Gateway traffic moved from `Webserver` to `Listeners.Http`.** A v6 `sb.json` with endpoints and no
  `Listeners.Http` entry refuses to start (`HttpListenersRequired`, naming the upgrade guide), and so does a
  management port that equals a listener port (`ManagementPortConflict`).
- **Management paths are free on gateway ports.** `/_sb/v1.0/...`, `/openapi.json`, and `/swagger` on a gateway
  listener are routed like any other path. When no endpoint matches one of them, the answer is `404` with
  `The management API is served on port 9000, not on this gateway port.` (naming `Management.Port`; unless
  `Management.Enable` is false), so a v6 script still calling the gateway port learns where the API moved. Other
  unmatched paths keep the `400`. `/_sb/health` and the new `/_sb/ready` still answer on every listener.
- **Settings renamed.** `Webserver` is deprecated: it now sets the management listener's `Hostname`, `Port`, and
  `Ssl` (fields `Management` sets itself win) and logs a warning. `Listeners.ShutdownTimeoutMs` from early v7
  builds is read as `Shutdown.DrainTimeoutMs`, with a warning.
- **ACME no longer turns TLS on by itself.** The certificate goes to each HTTP listener with `Ssl.Enable` true and
  no `PfxCertificateFile`, and to the management listener on the same terms. A v6 file that relied on `Acme`
  switching `Webserver.Ssl` on serves plain HTTP until a listener sets `Ssl.Enable`.
- **Keep-alive is on by default.** `IO.EnableKeepAlive` defaults to true on every HTTP listener and on the
  management listener; v6 answered every response with `Connection: close`. Set it to false on a listener to
  restore v6 behavior.
- **A request header rule that sets `Host` now applies.** v6 ignored it because `host` is a blocked header. It
  wins over the new `PreserveHost`.
- **Settings-file resources are read-only through the API.** `PUT` and `DELETE` on an endpoint, origin, TCP
  endpoint, or blocked header from the settings file, and changes to the routes, mappings, and rewrites of a
  settings-file endpoint, return `409` with a code per resource (`SettingsFileEndpoint`, `SettingsFileOrigin`,
  `SettingsFileTcpEndpoint`, `SettingsFileBlockedHeader`, `SettingsFileRoute`, `SettingsFileMapping`,
  `SettingsFileRewrite`). In v6 such a change was stored and had no effect. Drain and undrain still work on
  settings-file origins.
- **SIGTERM drains.** Readiness turns `503`, listeners keep serving for `Shutdown.ReadinessGraceMs`, stop
  accepting, and requests in flight get up to `Shutdown.DrainTimeoutMs` (default 10000). Give the process manager
  at least that long (`stop_grace_period`, `terminationGracePeriodSeconds`).
- **Docker.** The image exposes 8000 and 9000; publish 9000 for the management API and the dashboard. The health
  check probes the management listener's liveness every 5 seconds.
- **Dashboard.** The default server URL is port 9000 on the dashboard's host; a remembered URL on port 8000 is
  moved to 9000 once. The Settings page's Webserver section is replaced by a Management listener section and a
  Gateway listeners form.
- **Telemetry.** `switchboard_requests_total`, `switchboard_request_duration_seconds`,
  `switchboard_request_body_bytes`, and `switchboard_response_body_bytes` have a `listener` label, so queries
  that do not aggregate with `sum by` see one series per listener. The Grafana dashboards moved into four folders
  (UIDs unchanged); a setup that mounts single dashboard files or copies the old `dashboards.yaml` needs the new
  paths. In early v7 builds only, the TCP `reason` and `outcome` label values changed (see
  [TCP telemetry label changes](docs/V6_TO_V7_MIGRATION.md#tcp-telemetry-label-changes)).
- **Library API.**
  - `SwitchboardSettings.Webserver` is null by default; add a gateway listener with
    `settings.Listeners.Http.Add(new HttpListenerSettings("default", "*", 8000))`.
  - `new SwitchboardDaemon(settings)` throws `ListenerConfigurationException` for an invalid listener
    configuration or a listener that cannot bind.
  - `SwitchboardDaemon.Webserver` is renamed `ManagementWebserver` (null when `Management.Enable` is false); the
    gateway's servers are in `SwitchboardDaemon.Listeners`. `SwitchboardDaemon.IsInfrastructurePath` and
    `GatewayService.IsInfrastructurePath` are removed.
  - `SwitchboardDaemon.Dispose` drains for up to `Shutdown.DrainTimeoutMs` (0 keeps the v6 behavior); `StopAsync`
    runs the full shutdown.
  - `IDatabaseDriver` gains `ReadOriginLabelsAsync`, `ReplaceOriginLabelsAsync`, and
    `DeleteRequestHistoryBeyondAsync`, `IRequestHistoryMethods` gains `DeleteOldestBeyondAsync`, and
    `IEndpointPolicies` gains `History`. Your own implementations need them.
  - `IDatabaseDriver.DeleteRequestHistoryOlderThanAsync`, `DeleteTcpSessionsOlderThanAsync`, and
    `DeleteManagementHistoryOlderThanAsync` take a `HistoryCleanupPacer` argument before the cancellation token
    (null for the default pacing); a caller that passes the token by position must pass `null` first.
  - `SelectionReasonEnum` gains `Learned`, and `ApiErrorEnum` gains the seven `SettingsFile*` codes; exhaustive
    `switch` statements need a case.
  - `new HttpListenerSettings(...)` starts with `IO.EnableKeepAlive` true; assigning a new Watson `IOSettings`
    to `IO` brings back Watson's `false`.

#### New features and changes

#### Listeners and the management listener

- **Listeners.** Gateway traffic is served on `Listeners.Http`, one web server per entry; each entry is Watson's
  `WebserverSettings` plus an `Id`, so TLS, mTLS, HTTP/2, HTTP/3, and the other listener settings are per
  listener. The management API, `/openapi.json`, and `/swagger` are served on the management listener
  (`Management.Hostname`, `Management.Port`, `Management.Ssl`; defaults `*`, 9000, TLS off), and
  `Management.Enable` false starts none. `Listeners.Tcp` holds the TCP listeners (see [TCP proxy](#tcp-proxy)).
- **Endpoints bind to listeners.** `ApiEndpointConfig.Listeners` (IDs; empty serves every HTTP listener) is
  stored in a new `listeners` column (added at startup on SQLite and PostgreSQL), imported from the settings
  file, editable in the dashboard's endpoint form, and validated by the management API (`400`). Route matching
  considers only the endpoints bound to the request's listener. An endpoint whose listeners are all absent on an
  instance is inactive there, not invalid.
- **Settings-file endpoints are read-only through the API.** An endpoint defined in the settings file keeps its
  file definition at runtime, so in v6 an API change to it was stored and silently had no effect. `PUT` and
  `DELETE` on such an endpoint now return `409` with the new error code `SettingsFileEndpoint` and the message
  "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API." Endpoints returned by the API have a read-only `Source`
  (`SettingsFile` or `Database`, not stored), also in the OpenAPI document. The dashboard shows a
  **Config** pill on such endpoints (its tooltip reads "This API endpoint is defined in the node's configuration
  file.") and opens them read-only, with **View** instead of **Edit** and
  no **Delete** (**Duplicate** still makes an editable copy).
- **Other settings-file resources are read-only through the API too.** The same applies to origins (`PUT` and
  `DELETE`, `409 SettingsFileOrigin`; drain and undrain still work), TCP endpoints (`SettingsFileTcpEndpoint`),
  blocked headers (`DELETE`, `SettingsFileBlockedHeader`), and the routes (`SettingsFileRoute`), origin mappings
  (`SettingsFileMapping`), and URL rewrites (`SettingsFileRewrite`) of settings-file endpoints, which are also
  refused on create and on a move onto such an endpoint. Each message names the resource, for example "The
  specified origin is hard-coded in the system's configuration file and cannot be edited via the API."
  `OriginServerConfig`, `TcpEndpointConfig`, `EndpointRoute`, `EndpointOriginMapping`, `UrlRewrite`, and
  `BlockedHeader` have the read-only `Source`. The dashboard's Origins, TCP Endpoints, URL Rewrites, and Blocked
  Headers pages show the same **Config** pill, with a tooltip naming the kind of resource, and offer no **Edit**
  or **Delete** for them; the listener details show it as the listener's source.
- Validation at startup, in `PUT /settings`, and in `POST /config/validate`: `ListenerIdRequired`,
  `ListenerIdInvalid`, `ListenerIdDuplicate`, `ListenerPortInvalid`, `ListenerAddressConflict`,
  `ManagementPortInvalid`, `ManagementPortConflict`, `HttpListenersRequired`, `InvalidEndpointListeners`, and the
  warnings `EndpointListenersNotFound`, `EndpointListenerNotFound`, `ListenerWithoutEndpoints`.
- A listener that cannot bind stops the listeners already started, and the error names it. At shutdown every
  listener stops accepting, then requests in flight get `Shutdown.DrainTimeoutMs` to finish.
- ACME certificates are served on every listener with `Ssl.Enable` and no `PfxCertificateFile` (no longer
  switched on for you), and HTTP-01 challenges are answered on every plain-HTTP listener before routing.
- `/_sb/health` answers on every listener. `RequestFacts.ListenerId` and the `{listener}` header template
  variable carry the request's listener.
- The database poll (every 3 seconds) runs whatever `Management.Enable` is, so a gateway-only instance picks up
  configuration another instance writes to the shared database.
- Docker: the image exposes 8000 and 9000, the compose files publish 9000, and the health check probes the
  management listener's liveness on 127.0.0.1 every 5 seconds.
- **Listener API.** `GET /_sb/v1.0/listeners`, `POST /_sb/v1.0/listeners/enumerate`, and
  `GET /_sb/v1.0/listeners/{id}` list the HTTP and TCP listeners read only (`ListenerInfo`: `Id`, `Type`,
  `Address`, `Port`, `Tls`, `Bound`, `EndpointCount`, `Endpoints`, `InFlight`, `History`, `Source`), paged like every
  other collection. Every ordering sorts by `Id`; the created filters do not apply. In OpenAPI and Postman.
- **Dashboard.** A read-only Listeners page (labeled as coming from the settings file); the endpoint form's
  listener picker uses the listener API; request history has a Listener column and filter.
- **Editing listeners on the Settings page.** The Gateway listeners section is a form (restart required): add,
  change, and remove HTTP listeners (ID, address, port, TLS with PFX file and password, mutual TLS) and TCP
  listeners (ID, IP address, port, maximum connections), with removal behind a confirmation. Other listener options
  are saved unchanged. The form checks the `ListenerValidator` rules before saving and shows each problem at its
  field, including the ones the server reports.
- **`PUT /settings` and listeners.** Listener problems are also returned in the error's `Context` (`code`,
  `message`, `listener`, `field`). A body with `Listeners` but no HTTP listener while endpoints exist is rejected
  with `HttpListenersRequired`. A masked `Ssl.PfxCertificatePassword` keeps the stored
  password, and one that cannot be matched to a stored listener by `Id` is rejected with
  `ListenerPasswordUnknown`.
- **Telemetry.** `switchboard_requests_total`, `switchboard_request_duration_seconds`,
  `switchboard_request_body_bytes`, and `switchboard_response_body_bytes` have a `listener` label (`none` when
  there is no listener); server spans have `switchboard.listener.id`. The Grafana traffic dashboard has a
  `listener` variable and a Listeners row.
- **Request history.** A `listener_id` column (added at startup on SQLite and PostgreSQL), `RequestHistory.ListenerId`,
  and the `listener` filter. `Listeners.Http[].History` is the history default for endpoints on that listener
  that set none: endpoint, then listener, then the built-in default.
- **Renaming a listener renames its references.** `PUT /settings` takes `ListenerRenames` (`[{ "From", "To" }]`,
  with `Listeners`): every stored HTTP endpoint whose `Listeners` names `From` and every stored TCP endpoint whose
  `Listener` is `From` gets `To`, in one transaction (SQLite and PostgreSQL) that commits only once the settings
  file is written; the response lists each rename in `listenerRenames` (`EndpointsUpdated`,
  `TcpEndpointsUpdated`, and the identifiers). Rename rules are `400` (`ListenerRenameUnknown`,
  `ListenerRenameTargetMissing`, `ListenerRenameSourceKept`, `ListenerRenameTargetExists`,
  `ListenerRenameTypeChanged`, `ListenerRenameDuplicate`, `ListenerRenameInvalid`,
  `ListenerRenameWithoutListeners`). Endpoints and TCP endpoints defined in the settings file are renamed in the
  file in the same write (and their stored copies in the transaction). A TCP rename onto an Id another TCP endpoint
  names is `409 ListenerRenameTcpEndpointConflict`; `409 ListenerRenameSettingsFileReference` remains only for an
  instance with no settings file on disk (settings given in code) whose configuration endpoints name the listener.
  A renamed listener keeps its masked certificate password. `GET /_sb/v1.0/listeners/{id}/references`
  (`ListenerReferences`) lists what a rename updates and, in `RenameConflicts` (with `?to=` for the new Id), why a
  rename would be refused. The rename takes effect without a gap on the instance that saves it: the running listener
  stays bound under its old `Id` until the next restart and answers to the new one as well, so the renamed endpoints
  and TCP endpoints keep being served (request history, telemetry, and analytics keep reporting the old `Id` until
  the restart). Until then `GET /listeners` describes it under the new `Id` as bound, with `RenamedFrom` naming the
  old one, and `GET /listeners/{old}` still finds it. Other instances sharing the database need the same rename in
  their settings files.
- **Listener form.** A **Keep-alive** switch per HTTP listener (`IO.EnableKeepAlive`, on by default). Changing a
  listener's ID is a rename: the field notes the old ID and, from the server's preview, how many endpoints and TCP
  endpoints follow or why the save would refuse the rename; **Save** shows the counts again before saving.
- **Listener details.** `ListenerInfo.KeepAlive` (an HTTP listener's `IO.EnableKeepAlive`, a TCP listener's
  `KeepAlive`), shown in the Listeners page details; a renamed listener shows **Listening** with the note "Renamed from
  X; restart to apply the new name everywhere".

#### Readiness, graceful shutdown, and keep-alive

- **Readiness.** `GET`/`HEAD /_sb/ready` on every listener: `200 Ready`, or `503` while starting, drained, or
  shutting down. `/_sb/health` stays liveness, and the Docker health check still uses it.
  `GET /_sb/v1.0/instance`, `POST /_sb/v1.0/instance/drain`, and `POST /_sb/v1.0/instance/undrain` (write
  access) take an instance out of rotation without stopping it.
- **Graceful shutdown.** On SIGTERM, and in `SwitchboardDaemon.StopAsync`, readiness turns `503`, listeners keep
  serving for `Shutdown.ReadinessGraceMs` (default 0), stop accepting, and requests in flight and registered
  drainables (`SwitchboardDaemon.Drainables`, for the TCP listeners) get up to `Shutdown.DrainTimeoutMs`
  (default 10000) to finish. `Listeners.ShutdownTimeoutMs` is deprecated: it is read as
  `Shutdown.DrainTimeoutMs` when that is not set, with a warning.
- **Keep-alive by default.** `IO.EnableKeepAlive` defaults to true on every `Listeners.Http` entry and on the management listener
  (Watson's default, and so v6's behavior, was `false`: `Connection: close` on every response). With 16 workers
  the benchmark suite measured 37,053 requests per second with keep-alive against 13,642 without, and clients no
  longer run out of ephemeral ports under sustained load. It stays configurable per listener; a settings file
  that sets it keeps its value (`HttpListenerSettings.IO` is filled in place, so an `IO` section that leaves the
  field out still gets `true`). Set `"IO": { "EnableKeepAlive": false }` on a listener to restore v6 behavior.
  A deprecated `Webserver` section supplies the management listener's value as written.
- **Draining and shutdown close keep-alive connections.** While the instance is drained or shutting down, gateway
  responses carry `Connection: close` and the connection is closed after the response. On shutdown, requests in
  flight finish with `Connection: close`, and each gateway listener closes its idle connections once nothing is
  in flight (the management listener after the drain wait). Before, an idle connection stayed open after the
  listener stopped, for up to Watson's idle timeout (120 s), and could still send requests.
- Tests: `V7Unit_KeepAlive` and `V7Int_KeepAlive`. Docker and sample settings files set
  `"IO": { "EnableKeepAlive": true }` explicitly; the benchmark harness's `--keepalive` defaults to true.

#### TCP proxy

- **Listeners and endpoints.** Each `Listeners.Tcp` entry now runs (`TcpListenerHost`: `Backlog`,
  `MaxConnections` with excess connections closed at once and counted, keepalive, `NoDelay`); a bind failure
  stops startup naming the listener. A TCP endpoint (`TcpEndpoints`, one per TCP listener) relays to origins of
  `Type` `Tcp`. Stored in `tcp_endpoints` with the child tables `tcp_endpoint_origins` and `tcp_endpoint_cidrs`
  (SQLite and PostgreSQL, created at startup), imported from the settings file, and reloaded without a restart.
- **Origin choice.** Once per connection: `RoundRobin`, `Random`, or `LeastConnections` (open TCP connections).
  Unhealthy, ejected, and draining origins are skipped; DNS-expanded origins contribute their instances.
  `ConnectTimeoutMs` (default 5000) per origin with failover; a failed connect counts toward passive ejection.
  `MaxParallelRequests` caps an origin's open TCP connections.
- **Relay.** Both directions with pooled buffers. Half-close is relayed: a FIN from one side finishes sending to
  the other, and the opposite direction continues; a reset resets both. `IdleTimeoutMs` and
  `MaxConnectionLifetimeMs` (both 0, off, by default). `IpFilter` is checked before an origin is chosen.
- **Draining.** Deleting or moving an endpoint, removing or draining an origin, and stopping a listener give
  open connections `DrainTimeoutMs` (default 30000; at shutdown at most `Shutdown.DrainTimeoutMs`). TCP listener
  hosts are registered in `SwitchboardDaemon.Drainables`, so graceful shutdown and the listener API
  (`Bound`, `EndpointCount`, `InFlight`) cover them.
- **PROXY protocol v2.** `ProxyProtocol` `V2` sends the binary header (`TCP4` or `TCP6`, client and listener
  addresses) plus a TLV of type `0xE0` with the listener `Id` before the first relayed byte; `None` (default)
  sends nothing.
- **API.** Admin-only `GET`/`POST /_sb/v1.0/tcp-endpoints`, `POST /tcp-endpoints/enumerate`,
  `GET`/`PUT`/`DELETE /tcp-endpoints/{id}` (GUID or identifier), and `GET /tcp-endpoints/status` (with
  `/status/enumerate`) for live connection counts, paged like every other collection. Validation codes
  (`TcpEndpointListenerNotFound`, `TcpEndpointListenerNotTcp`, `TcpEndpointListenerInUse`,
  `TcpEndpointRequiresTcpOrigin`, `TcpEndpointLoadBalancingUnsupported`, ...) in the API, `/config/validate`, and
  startup warnings. Deleting an origin a TCP endpoint lists is `409 OriginInUseByTcpEndpoint`.
  `OriginServerHealthStatus.TcpConnections`. In OpenAPI, REST_API.md, and Postman (a TCP Endpoints folder).
- **Telemetry.** `switchboard_tcp_connections_total` (`outcome`), `switchboard_tcp_active_connections`,
  `switchboard_tcp_connection_duration_seconds` (`reason`), `switchboard_tcp_bytes_total` (`direction`), and
  `switchboard_tcp_connect_failures_total` (`reason`), with endpoint, listener, and origin labels; accept and
  connect spans; open and close log lines. The client address is logged only when request history is enabled.
  The Grafana traffic dashboard has a TCP proxy row. See [TCP session history](#tcp-session-history) for the
  close reasons and the instruments added since.
- **Dashboard.** A TCP Endpoints page (list, detail, form; the origin picker offers `Tcp` origins only, asking
  the server for them with `type=Tcp`, so its search and totals page correctly) and open TCP connection counts per
  endpoint and per origin.
- **Library.** `TcpEndpoint`, `TcpEndpointConfig`, `TcpEndpointStatus`, `TcpProxyProtocolEnum`,
  `SwitchboardClient.TcpEndpoints` (`ITcpEndpointMethods`), `SwitchboardDaemon.TcpProxy` and `TcpListeners`.
  `TcpProxyService` has no `BeginShutdown`: graceful shutdown drains TCP connections through each listener host
  (`StopAccepting`, then `TcpProxyService.DrainListener`).
- **Tests.** `V7Unit_Tcp` (selection, PROXY v2 bytes for IPv4 and IPv6, validation, enumeration, OpenAPI) and
  `V7Int_Tcp` on real sockets (1 GiB each way, half-close both ways, failover, least-connections spread, idle and
  lifetime limits, 1,000 concurrent connections, `MaxConnections`, `IpFilter`, delete drains, reload, a
  long-idle subscriber), plus `RoundRobinSpread`.

#### TCP session history

- **One row per closed TCP connection** in the new `tcp_session_history` table (SQLite and PostgreSQL, created at
  startup): listener, endpoint, origin, client and origin address and port, accept, origin connect, and close
  times, connect latency and its phases (`DnsMs`, `TcpConnectMs`, `ProxyHeaderMs`, `ConnectAttempts`), duration,
  bytes each way, close reason, outcome group, PROXY header, TLS server name, and `InstanceId`. Rejections and dial
  failures get a row too. The TCP history policy (`TcpEndpoints[].History`, then `Listeners.Tcp[].History`) decides
  with the same roll as the log lines, and keeps every connection whose outcome is not `Clean` when
  `AlwaysRecordErrors` is on. Rows are written in batches by `TcpSessionCaptureService` (the `RequestHistory`
  batch and queue settings) and removed after `TcpSessionHistory.RetentionDays`.
- **Settings.** `TcpSessionHistory` with `Enable` (true) and `RetentionDays` (7, 0-3650); both apply immediately
  through `PUT /settings`. `Listeners.Tcp[].CaptureSni` (true) records the TLS server name.
- **Close reasons.** `ClientFin`, `OriginFin`, `ClientRst`, `OriginRst`, `IdleTimeout`, `LifetimeExceeded`,
  `ConnectRefused`, `ConnectTimeout`, `DnsError`, `NoHealthyOrigin`, `RejectedLimit`, `RejectedFilter`,
  `NoEndpoint`, `Drained`, and `ShutDown`, in the outcome groups `Clean`, `DialFailure`, `ResetOrTimeout`,
  `Rejected`, and `Drained`. The relay records which side ended first (when the FIN is read) and whether it was a
  reset; a connection closed by the proxy keeps the reason it was closed for.
- **SNI.** The first bytes the client sends are shown to a TLS ClientHello parser as a read-only copy, at most
  16389 bytes and only within 250 ms of accept; nothing is held back, changed, or delayed, so server-first
  protocols are unaffected. Malformed and non-TLS input give no name.
- **API.** `GET /tcp-sessions` and `POST /tcp-sessions/enumerate` (filters `listener`, `tcpEndpoint`, `origin`,
  `clientIp`, `closeReason`, `outcome`, `minDurationMs`, `minBytes`; search matches the client address and server
  name), `GET /tcp-sessions/{id}` (ConnectionGUID or Id), `GET /tcp-sessions/stats`, `GET /tcp-sessions/timeseries`
  (outcome groups, bytes, connect latency, peak and average concurrency), `POST /tcp-sessions/cleanup`, and the live
  table `GET /tcp-sessions/active` and `POST /tcp-sessions/active/enumerate`. In OpenAPI, REST_API.md,
  ANALYTICS.md, and Postman (a TCP Sessions folder).
- **Telemetry (breaking label values).** `switchboard_tcp_connection_duration_seconds` `reason` is now
  `client_fin`, `origin_fin`, `client_rst`, `origin_rst`, `idle_timeout`, `lifetime`, `drained`, or `shut_down`
  (`completed` and `reset` are gone). `switchboard_tcp_connections_total` counts each accepted connection once,
  when its fate is decided at accept (`relayed`, `rejected_limit`, `rejected_filter`, `no_origin`, `no_endpoint`),
  so its sum over `outcome` is the number of connections accepted; it no longer counts a relayed connection again
  at close (the `drained` outcome is gone), and closes are counted by the `switchboard_tcp_connection_duration_seconds`
  count by `reason`. New
  `switchboard_tcp_connect_duration_seconds` (`outcome` `connected`, `connect_refused`, `connect_timeout`,
  `dns_error`, `no_healthy_origin`), `switchboard_tcp_connection_bytes` (`direction`, power-of-two buckets from 64
  bytes to 64 GiB), and `switchboard_tcp_failovers_total` (`from_origin`, `to_origin`).
  `switchboard_origin_up` adds `origin_type` (`http` or `tcp`).
- **Library.** `Models.Analytics` (`TcpSessionRecord`, `TcpActiveSession`, the query classes,
  `TcpCloseReasonEnum`, `TcpOutcomeEnum`, `TcpCloseReasons`, `TcpSessionTimeSeriesBucket`),
  `SwitchboardClient.TcpSessions` (`ITcpSessionMethods`), `TcpProxyService.Sessions`, `ActiveSessions()`, and
  `Tcp.TlsClientHelloParser`.
- **Dashboard.** A TCP Sessions tab in Analytics (`/dashboard/analytics/tcp-sessions`), after Request History: KPIs,
  activity stacked by outcome group, filters, the closed session table with a detail view, and the live sessions
  table. `/dashboard/tcp-sessions` redirects to it, keeping the query string, and a TCP chart bucket opens it with
  the same window and filters.
- **Tests.** `V7Unit_TcpSessions` (the parser on real OpenSSL and .NET ClientHellos, every prefix, malformed and
  non-TLS input, random damage, the time limit; mappings, labels, aggregator, query parser, settings, OpenAPI,
  storage on both providers) and `V7Int_TcpSessions` (every close reason over real sockets, failover, PROXY
  header timing, SNI on and off, sampling, `Enable` false, and the routes).

#### Origins: type, shared health, and labels

- **Origin type (`Type`).** Origins are `Http` (the default) or `Tcp`. HTTP endpoints select only `Http`
  origins; mapping a `Tcp` origin to an HTTP endpoint is rejected with `HttpEndpointRequiresHttpOrigin` (management
  API, `/config/validate`, and startup/reload warnings). A `Tcp` origin's health check is a TCP connect bounded by
  `HealthCheckRules.TimeoutMs`; the other rules apply to HTTP checks only. Stored in the new `type` column.
  `Ssl`, `Connection.Protocol`, and `Connection.Tls` are ignored for a `Tcp` origin: they are not validated, the
  health check builds no TLS client, and the early-return log line does not mention slow start (TCP selection
  ignores `SlowStartMs`).
- **Shared health (`HealthFrom`).** An origin can take its health, passive ejection, and drain state from another
  origin and then runs no health check of its own. Passive failures on a follower count toward its source's
  `MaxFailures`, and an ejection removes the source and all its followers. One level only (`InvalidHealthFrom`);
  deleting a source that others follow returns `409` (`OriginHasHealthFollowers`). The health API and dashboard
  show the source. Stored in the new `health_from` column.
- **Origin labels (`Labels`).** Up to 4 telemetry labels per origin (keys `^[a-z][a-z0-9_]{0,31}$`, not a built-in
  attribute name; values up to 64 characters; `InvalidOriginLabels`), stored in the new `origin_labels` table.
  They are added as attributes to the `switchboard_origin_*`, `switchboard_lb_*`, and `switchboard_failovers_total`
  metrics and to proxy spans (`switchboard.origin.label.<key>`). Each label value adds metric series; see the
  README. The Origins and Origin Detail Grafana dashboards gain a *Node* variable over a `node_id` label.
- **Dashboard.** The origin form has Type, Health from, and a labels editor; the list shows Type and Health from.
- **Database.** SQLite and PostgreSQL gain `origin_servers.type` (default `Http`), `origin_servers.health_from`,
  and the `origin_labels` table, added to existing databases at startup.
- **Library.** `OriginTypeEnum`, `OriginServer.Type`/`HealthFrom`/`Labels`/`StateOwner`, `OriginValidator`
  (reusable endpoint/origin type, HealthFrom, and label checks), and `OriginStateResolver`.
- **Type filter.** `GET /_sb/v1.0/origins?type=Tcp` (or `Http`, case-insensitive) and `"Type"` in the
  `POST /origins/enumerate` body return only origins of that type, filtered and counted in the database on SQLite
  and PostgreSQL, so `TotalRecords` and paging cover only that type. Any other value is `400` naming `type`. In
  OpenAPI (`OriginEnumerationQuery`), REST_API.md, and Postman. Library: pass an `OriginEnumerationQuery` to
  `SwitchboardClient.OriginServers.EnumerateAsync` (the parameter stays `EnumerationQuery`, so existing callers
  compile unchanged).
- **Tests.** `V7Unit_Origins` and `V7Int_Origins`.

#### Origin draining and DNS expansion

- **Draining.** `POST /_sb/v1.0/origins/{id}/drain` and `/undrain` (admin only) take an origin out of rotation
  without cutting requests or WebSocket tunnels in flight; `GET /origins/{id}/drain` returns `OriginDrainStatus`
  (`Draining`, `DrainStartedUtc`, `InFlightRequests`, `TcpConnections`, `AffinityPinsUntilUtc`, `Idle`, followers,
  instances). `{id}` is a
  GUID or an identifier. The state is stored (`origin_servers.draining`, `drain_started_utc`), applied to
  settings-file and database origins alike, and picked up by other instances sharing the database on their next
  reload. `Draining` is read-only in origin create and update bodies.
- **Followers and affinity.** `HealthFrom` followers drain with their source (read through `StateOwner`).
  Requests already pinned to a draining origin by a learned entry or an affinity cookie still reach it until the
  endpoint's new `Affinity.DrainTimeoutMs` (default 30000, 0 to 3600000) has passed since the drain started, so
  MCP sessions held in the origin's memory can finish; no new learned entry or cookie names a draining origin, and
  after the timeout the pins move. Sticky hashing moves at once, and a pinning rule naming a draining origin falls
  back (`Pool`) or answers `503` (`Reject`). `OriginDrainStatus.AffinityPinsUntilUtc` reports the end of the hold,
  and `Idle` stays false until it passes.
- **DNS expansion.** `Connection.ExpandAddresses` (default false) and `Connection.MaxAddresses` (default 64,
  1 to 1024). The host name is resolved every `DnsRefreshSeconds` into one instance per A/AAAA address,
  `<origin>@<address>`, each with its own health check, ejection, drain, counters, slow start, and connection pool
  connected to its address (`Host` and SNI stay the host name; WebSocket tunnels too). New addresses join after
  their checks pass; removed addresses drain and are dropped when idle; failed or empty answers keep the current
  instances. Instances inherit the mapping's weight, priority, and canary values; pinning rules naming the origin
  match its instances. `HealthFrom` between expanded origins pairs instances by address. Not with `Http3`
  (`PolicyValidator`). Instances are runtime-only and never stored.
- **Telemetry.** `switchboard_origin_draining`, `switchboard_origin_instances`, `switchboard_dns_resolutions_total`,
  `switchboard_dns_resolution_duration_seconds`, `switchboard_origin_instance_changes_total`, and a `dns resolve`
  span. Origin gauges list instances by name with their origin's labels. Drain start and end are logged.
- **Health API.** `OriginServerHealthStatus` gains `Draining`, `DrainStartedUtc`, `Parent`, `Address`, and
  `Instances`; an instance's GUID returns that instance.
- **Dashboard.** Drain and Undrain actions (admins) with a confirmation, a Draining badge and instance count in
  the origin health cell, the origin's DNS instances (health, `HealthFrom` partner, drain state) in its health
  details, and an Expand DNS addresses option in the origin's connection settings.
- **Library.** `OriginServer.Draining`, `DrainStartedUtc`, `IsDraining`, `DrainSource`, `InFlightRequests`,
  `TcpConnections`, `TcpConnectionOpened()`/`TcpConnectionClosed()` (for the TCP proxy), `Parent`, `Address`, and
  `Instances`; `OriginDrainStatus`; `OriginAddressExpansionService` (`SwitchboardDaemon.OriginExpansion`) with an
  injectable `IOriginAddressResolver`; `OriginHttpClientCache.PinAddress` and `Remove`.
- **Tests.** `V7Unit_Drain`, `V7Int_Drain`, `V7Unit_DnsExpansion`, and `V7Int_DnsExpansion` (skipped where `::1`
  cannot be bound).
- **PepperX high availability stack.** `Docker/pepperx-ha/`: PepperX nodes in Durable mode behind one
  Switchboard on PepperX's own ports (REST 8000, S3 8001, WebSockets 8002, MCP over HTTP 8003, MCP over TCP 8004,
  RESP 6379), shared PostgreSQL, and the telemetry stack, with `sb.json`, the PepperX smoke tests
  (`smoke/smoke.py`), and `rolling-restart.sh` (R3). The nodes are one scalable compose service (`node`, two
  replicas by default); every origin names the host `node` with `Connection.ExpandAddresses` and
  `DnsRefreshSeconds` 5, and the five non-REST origins follow `pepperx-rest` by address (`HealthFrom`), so
  `docker compose up -d --scale node=3` adds the third node to every surface with no Switchboard change (D1).
  `rolling-restart.sh` drains each node's instance (`pepperx-rest@<address>`).

#### Passive ejection: early return and backoff

- **Early return.** An origin under passive ejection returns once its active health check passes
  `HealthyThreshold` checks in a row (counting only checks begun after the ejection), instead of waiting out
  `EjectionDurationMs`. It ramps up through `SlowStartMs` when that is set. Only the active health check ends an
  ejection early; without passing checks the origin stays out for the whole window. For a `HealthFrom` group the
  source's check decides, and the whole group returns.
- **Backoff.** An origin ejected again within `EjectionBackoffWindowMs` (default 60000, 0 disables) of returning
  is ejected for twice its previous ejection time, up to `MaxEjectionDurationMs` (default 300000). An ejection
  after the window uses `EjectionDurationMs` again. Both settings are per origin, stored in the new
  `origin_servers.max_ejection_duration_ms` and `ejection_backoff_window_ms` columns (added by startup migrations
  on SQLite and PostgreSQL), and editable in the dashboard. HTTP and TCP origins behave the same.
- **Telemetry.** Early returns and backoffs are logged and counted in
  `switchboard_origin_ejection_early_returns_total` and `switchboard_origin_ejection_backoffs_total` (by origin,
  with origin labels). The ejection log line gives the ejection time applied.
- **Tests.** `V7Unit_Ejection` and `V7Int_Ejection`.

#### Shared state, shared rate limits, and learned affinity

- **Shared state store.** A new global `SharedState` setting (`Memory` by default, `Redis`, or `PepperX` over
  RESP) holds state that instances share. Settings: `Store`, `MemoryMaxEntries`, and for each server store
  `Endpoint`, `Password` (masked), `Database`, `KeyPrefix` (default `switchboard-state:`), and `TimeoutMs`
  (default 500). Restart required. Client values are stored only as SHA-256 digests.
- **Shared rate limits.** `RateLimit.Scope`: `Instance` (default, the token bucket per instance) or `Shared` (a
  sliding window counter in the shared state store, one limit across instances; `Burst` does not apply).
  `RateLimit.OnStoreFailure`: `LocalFallback` (default, count per instance) or `FailOpen` (allow, without
  `RateLimit-*` headers) while the store is unreachable, with a warning and
  `switchboard_rate_limit_store_failures_total`. An increment that times out on a slow store can still run
  later, which makes the limit slightly stricter (never looser) until that window's counter expires; see
  [POLICIES.md](docs/POLICIES.md#shared-scope).
- **Learned affinity.** `Affinity.LearnFromResponseHeader` (for example `Mcp-Session-Id`) records which origin
  issued a value and routes later requests carrying it to that origin while it is available.
  `Affinity.LearnedTtlSeconds` (default 300) restarts on each use; a `DELETE` removes the entry; an unavailable
  origin removes it and normal selection applies. Values are never logged.
- `/config/validate` warns with `SharedStateNotShared` when a shared rate limit or learned affinity uses the
  `Memory` store.
- Metrics: `switchboard_shared_state_operations_total`, `switchboard_shared_state_operation_duration_seconds`,
  `switchboard_shared_state_up`, `switchboard_rate_limit_store_failures_total`,
  `switchboard_affinity_learned_total`, and `switchboard_affinity_learned_hits_total`. Spans
  `{store} sharedstate.{operation}`.
- Dashboard: the endpoint editor has the new rate limit and affinity fields, and Settings has a Shared state
  store section.
- **PepperX in Memory mode is a supported shared state store**, alongside Redis. Shared rate limits, learned
  affinity, expiry, and a store restart were verified end to end with two instances against the
  `jchristn77/pepperx-server:v0.2.0` container, and every RESP command Switchboard sends is supported by
  PepperX. [CACHING.md](docs/CACHING.md#choosing-redis-or-pepperx-for-shared-state) has `docker run` and Compose
  examples and says when to choose Redis or PepperX (Redis when you need a password or TLS; PepperX has
  neither on its RESP port). `Docker/compose.redis.yaml` and `Docker/compose.pepperx-ram-resp.yaml` now also
  keep shared state in their store.
- A `SharedState.PepperX.Password` logs a startup warning: PepperX has no authentication, so the password is
  not checked. Store failure warnings name PepperX instead of Redis when the store is PepperX.
- Tests: `V7Int_SharedStatePepperX` runs the shared state store cases against a running PepperX node named by
  `SWITCHBOARD_TEST_PEPPERX` (`host:port`); `V7Int_SharedStateStores` adds learned affinity expiry across two
  gateways and a Memory-mode PepperX restart.

#### Origin Host header

- **Endpoint `PreserveHost`** (default `false`) sends the client's `Host` (or HTTP/2 and HTTP/3 `:authority`)
  to the origin instead of the origin's `Hostname:Port`. It applies to proxied requests, gRPC calls, and
  WebSocket upgrades. Stored in a new `preserve_host` column on `api_endpoints` (added by a startup migration on
  SQLite and PostgreSQL), and available in `sb.json`, the management API, OpenAPI, settings import, and the
  dashboard. `X-Forwarded-Host` is unchanged.
- **Behavior change: a request header rule that sets or adds `Host` now applies.** In v6 such a rule was
  ignored because `host` is a blocked header. The `Host` sent to the origin is, in order: the last request rule
  that sets `Host`, the client's `Host` when `PreserveHost` is on, the origin's `Connection.Tls.ServerName`,
  then `Hostname:Port`.
- TLS origins keep their own name for SNI and certificate validation (`Connection.Tls.ServerName`, else
  `Hostname`) when the `Host` comes from a rule or `PreserveHost`. Such requests use a separate connection pool
  per origin whose connections Switchboard opens itself. On that path HTTP/2 requests carry `:scheme https`
  (servers such as Kestrel reject `http` over TLS), `ProtocolFallback` falls back from HTTP/2 to HTTP/1.1
  through ALPN, an `Http3` origin is reached over HTTP/2, and connections are pooled per `Host` value. See
  [POLICIES.md](docs/POLICIES.md#origin-host-header-and-preservehost).
- A `Host` (from `PreserveHost` or a rule) whose host name is the origin's own TLS name
  (`Connection.Tls.ServerName`, else `Hostname`) uses the origin's usual connection pool, so an `Http3` origin is
  reached over HTTP/3 with that `Host` as `:authority`. Any other `Host` still sends HTTP/3 requests as HTTP/2,
  because .NET takes the QUIC server name from the `Host` header; such requests are counted in the new
  `switchboard_origin_http3_downgrades_total{origin}` and logged as a warning at most once an hour per origin.

#### Request history volume, cleanup, and query performance

- **Endpoint `History` policy** (`Enabled`, `SampleRate` 0.0 to 1.0, `AlwaysRecordErrors`), stored in the
  endpoint policies. `null` inherits the default, which records every request. The global
  `RequestHistory.Enable` still turns all recording off.
- History records are now written off the request path by one background writer from a bounded queue
  (`RequestHistory.QueueCapacity`, default 10000, read at startup). A record that does not fit is dropped.
- The history writer stores records in batches, one transaction per batch on SQLite and PostgreSQL
  (`RequestHistory.BatchSize`, default 100; `RequestHistory.BatchMaxWaitMs`, default 50; both read at
  startup), and reads each endpoint and origin configuration once per batch instead of once per record. A
  batch the database rejects is retried one record at a time. In a local benchmark of 10,000 records, writing
  went from about 8,800 to 57,000 records per second on SQLite and from about 880 to 18,000 on PostgreSQL.
- New metric `switchboard_history_records_total` with `outcome` `written`, `sampled_out`, `disabled`, or
  `dropped`.
- **TCP connection logs use the same controls.** `TcpEndpoints[].History` and the listener default
  `Listeners.Tcp[].History` govern the open and close log lines and the
  [TCP session](#tcp-session-history) row: `Enabled` false writes neither, `SampleRate` keeps that fraction of connections
  (one decision per connection, so both lines or neither), and `AlwaysRecordErrors` keeps the close line of a
  connection whose outcome is not `Clean`. The endpoint's policy wins, then the listener's, then every
  connection is logged.
  Metrics, spans, and the rejection and connect failure lines are not affected, and `RequestHistory.Enable`
  does not turn these lines off (it still decides whether the client address is in them). Stored in three new
  `tcp_endpoints` columns (`history_enabled`, `history_sample_rate`, `history_always_record_errors`, all null
  to inherit; added at startup on SQLite and PostgreSQL). The listener API reports a TCP listener's `History`,
  and the dashboard's TCP endpoint form has a Connection logs section.
- **`MaxRecords` in set-based deletes.** The request history cleanup found the excess by counting rows, then
  deleted the oldest one row at a time (a page read and two statements per row). It now reads the oldest record
  to keep with one indexed query (the `MaxRecords`-th newest in list order: time, then request ID, walking
  `idx_history_time` with no sort) and deletes everything before it in short statements, each its own
  transaction, paced so the history writers keep writing (next bullet). The result is exact: the newest
  `MaxRecords` rows stay, ties on the timestamp included, and the `deleted N excess records` log line reports the
  rows actually deleted, the statements, the time taken, and the time spent waiting for the writers. On a copy of
  the review database trimmed to 720,000 rows (620,000 over a `MaxRecords` of 100,000), a trim in 5,000-row
  statements took 22 s in 126 statements instead of 116 s in about 1.24 million. On PostgreSQL each chunk deletes
  by `= ANY(ARRAY(...))`, so it is an index range scan plus primary key lookups instead of a hash join over the
  whole table.
- **History cleanup yields to the history writers.** Deleting in back-to-back 5,000-row statements with a 25 ms
  pause still lost history: on a SQLite database bind-mounted into Docker Desktop on macOS, with 300 requests a
  second plus TCP sessions, each 5,000-row statement took about 1.4 s and held the one SQLite connection, so the
  request history writer got the database for a moment every 1.4 s, its queue (`QueueCapacity` 10,000) filled,
  and the startup trim of 1.96 million excess rows (10.5 minutes) dropped 140,610 records while writing about
  36,000 (13,500 to 15,750 dropped and 2,400 to 4,600 written a minute instead of 18,000 written; the review stack
  lost 62% of its history for 11 minutes the same way).
  Every history cleanup delete now runs through a `HistoryCleanupPacer`: each statement is sized to take about
  75 ms (200 rows first, then the measured rate times 75 ms, at most double or half the previous size, 50 to
  5,000 rows), the cleanup then waits at least twice as long as the statement took (at least 50 ms), so it holds
  the database at most a third of the time, and no statement starts while any history writer queue (request, TCP
  session, or management history) is more than 25% full: the cleanup polls every 100 ms and halves its chunk
  size, and only after 10 s of waiting runs one 50-row statement anyway, so writers that cannot keep up even
  alone do not stop the cleanup for good. The three cleanups share one pacer, so they take turns. There is no cap
  per run: the pacing already gives the writers the database, and a cap would only leave the backlog in place
  until a later run while new rows keep arriving. The same reproduction (2.04 million rows, 300 requests a second
  plus 20 TCP sessions a second) dropped nothing (1.46 million records written, none dropped), the trim ran at
  about 700 rows a second and finished in about 68 minutes (2.8 million rows deleted: the backlog plus what
  arrived meanwhile), and the gateway's own HTTP p99 stayed mostly at 1.2 to 2.5 ms (1.1 to 1.5 ms with no
  cleanup). TCP session times still rise while it runs (p99 mostly 18 to 35 ms against 10 to 17 ms, with a few
  minutes at 120 to 170 ms, which the old deletes caused every minute). A 5,000-row statement deletes no faster per row than a 150-row
  one on that disk (about 3,000 rows a second either way), so the small statements cost nothing but the pauses.
- **Retention deletes in chunks.** `RetentionDays` for request history, TCP session history, and management
  history, and the `cleanup` routes of `/history`, `/tcp-sessions`, and `/management-history`, delete in the same
  bounded statements instead of one unbounded `DELETE`.
- **Library.** `IDatabaseDriver.DeleteRequestHistoryBeyondAsync(keep, pacer)` and
  `IRequestHistoryMethods.DeleteOldestBeyondAsync(keep, pacer)`; `DeleteRequestHistoryOlderThanAsync`,
  `DeleteTcpSessionsOlderThanAsync`, and `DeleteManagementHistoryOlderThanAsync` take a `HistoryCleanupPacer`
  (`Switchboard.Core.Database`; null for a default one), and the client's `DeleteOlderThanAsync` on request, TCP
  session, and management history has an overload that takes one. The request, TCP session, and management
  history capture services have `QueueFill` and `CleanupPacer`. `HistoryCleanupSchedule` holds the first-run
  delay.
- **Tests.** `V7Unit_History`: `CleanupFirstDelay`, `MaxRecordsTrimsToCap` (ties on the timestamp across the
  boundary), `MaxRecordsAtOrBelowCap`, `MaxRecordsChunked`, `RetentionChunked` (all three history tables),
  `RetentionThenMaxRecords`, `CleanupRunsAtStartup`, `PacerAdaptsChunkSize`, `PacerDutyCycle`,
  `PacerYieldsToWriters`, `PacerMaxPressureWait`, `PacerFixedAndCancel`, `PacerRunsTakeTurns` (manual clock, fake
  delete), and `CleanupWaitsForWriterQueue`; `V7Int_History`: `MaxRecordsCleanup` (both providers).
- **Time series in the database.** `/history/timeseries`, `/tcp-sessions/timeseries`, and
  `/management-history/timeseries` read one aggregate per bucket from the database instead of paging every row of
  the window into memory, which re-ran a count and a sort per page. On a copy of a 1.1 GB review database (1.0
  million request history rows, 381,000 TCP sessions in a day), a day of request history took 192 s on SQLite and
  155 s on PostgreSQL, now 46 ms and 33 ms; a day of TCP sessions took 11 to 13 s and 18 s, now 207 ms and 148 ms.
  The answers are unchanged (compared field by field against the previous build on both databases).
  `/management-history/breakdown` groups in the database too, and `/history/stats` counts failures with one
  `COUNT` (454 ms to 14 ms on SQLite).
- **Indexes.** The history tables get composite indexes that end in the sort's tie-break column, so a filtered,
  newest-first page reads 25 rows from an index instead of sorting every match: `request_history` by time (covering
  the time series), success, endpoint, origin, listener, and path; `tcp_session_history` by close time, listener,
  TCP endpoint, origin, outcome, close reason, and client; `management_history` by time, principal, and route; and
  `analytics_slow_requests` by created time and total time. The single-column indexes they replace are dropped.
  Both are guarded, idempotent startup steps on SQLite and PostgreSQL; building them on the copy above took about
  5 s on SQLite and 4 s on PostgreSQL, once. A failed-requests page went from 610 ms to 12 ms on SQLite.
- **Dashboard.** Identical GETs in flight are sent once and shared (each caller gets its own copy), so KPI tiles
  and charts that ask for the same series no longer queue behind each other on the browser's few connections to
  the server. Request History and the Overview, which waited about 10.5 s for their charts on that copy, load in
  under 0.3 s; every Analytics view loads in under 0.5 s.
- **Tests.** `V7Unit_History`: `TimeSeriesQueryMatchesRows`, `ManagementQueriesMatchRows`, and
  `TcpTimeSeriesQueryMatchesRows` (database results equal the per-row results at bucket edges and in a window
  that is not aligned), and `QueryIndexesIdempotent` (both providers).

#### Management API history

- Every call to the management API is recorded in the new `management_history` table (created by a startup
  migration on SQLite and PostgreSQL): the time, instance, method, route template (`/_sb/v1.0/origins/{guid}`,
  or `(unmatched)` for a 404), path, status, duration, client address, and who called (`Principal`: the user of
  a session, the name of a credential, or `AdminToken`) with `AuthMethod`. Records are written after the
  response is sent, in batches by a background writer, so recording never slows a management call. `OPTIONS`
  preflights are not recorded.
- Secrets are never stored: no `Authorization` header, cookie, token, password, or key. Request bodies are not
  stored unless `ManagementHistory.CaptureWriteRequestBodies` is on; then the JSON bodies of `POST`, `PUT`, and
  `DELETE` calls are stored with every secret value masked as `"********"`, the masking `GET /settings` uses.
  Bodies of `/login`, `/me/password`, `/users/{id}/password`, and the credential routes are never stored.
- New `ManagementHistory` settings block: `Enable` (`true`), `RetentionDays` (30; 0 keeps rows), `ExcludePaths`
  (globs; by default the analytics routes, the management history routes, `/_sb/health`, and `/_sb/ready`; the
  defaults follow `Management.BasePath`), `CaptureWriteRequestBodies` (`false`), and `MaxRequestBodySize`
  (65536, up to 1048576). Every field applies at once through `PUT /settings`. Rows past `RetentionDays` are
  deleted hourly.
- New routes, for administrators only (a read-only credential or a non-administrator gets `403`):
  `GET /management-history`, `POST /management-history/enumerate` (filters `user`, `route`, `method`, `status`,
  `success`, the time window, and `search` on the path), `GET /management-history/{id}` (GUID or numeric `Id`),
  `GET /management-history/stats`, `GET /management-history/timeseries` (the `/history/timeseries` shape plus
  `distinctPrincipals`), and `POST /management-history/cleanup?days=N`. See
  [ANALYTICS.md](docs/ANALYTICS.md#management-history).
- Dashboard: a **Management API** tab in Analytics (administrators only) with calls, failures, and distinct
  callers for the selected range, an activity chart, filters, a paged table, and a detail view; and a Management
  API history section on the Settings page.
- **Tests.** `V7Unit_ManagementHistory` and `V7Int_ManagementHistory`.

#### Analytics: recorder, storage, and API

Traffic analytics for every listener, protocol, endpoint, and origin, kept in the configured database
([ANALYTICS.md](docs/ANALYTICS.md)). The analytics routes answer in PascalCase.

- Every gateway request and every TCP connection is recorded once, when it ends, into per-minute accumulators keyed
  by listener, protocol (`Http11`, `Http2`, `Http3`, `WebSocket`, `Sse`, `Grpc`, `Tcp`, `TcpProxyV2`), client HTTP
  version, endpoint, TCP endpoint, origin (a DNS instance counts as its origin), origin protocol, status class,
  status code, response source (`Origin`, `Cache`, or why Switchboard answered itself), and TCP close reason.
  Each holds the count, bytes in and out, and histograms of total time, time to first byte, origin time, gateway
  overhead, request size, and response size. The gRPC status (from the trailers) is counted per listener and
  endpoint.
- Connection setup is measured once per new connection: origin DNS, connect, and TLS handshake for every HTTP/1.1
  and HTTP/2 origin, and the TCP proxy's origin connect. Pool wait is measured per request: the
  `MaxParallelRequests` wait plus the time the request waited in the origin handler's queue for a connection
  (.NET's `http.client.request.time_in_queue`, read in process). `OriginConnectionsNew` and
  `OriginConnectionsReused` count whether a request opened an origin connection. The client side (`clientTls`,
  `clientFirstRequest`) is not recorded yet: the web server does not expose when a connection was accepted (see
  [ANALYTICS.md](docs/ANALYTICS.md#connection-setup)).
- Switchboard now makes the TLS connection to every https origin itself, in the connection handler's
  `ConnectCallback`, with the same TLS options, server name, and ALPN protocols the handler would use, so the
  handshake can be timed. Nothing changes on the wire, and a TLS failure is still reported as a secure connection
  error. HTTP/3 connections are still made by the handler.
- Recording costs one volatile read with `Analytics.Enable` off and allocates nothing in steady state with it on.
  Past `Analytics.MaxSeries` (2000) new series fold into `(other)`.
- A flusher writes the open bucket of the 1, 15, 60, and 360-minute tiers every `Analytics.FlushIntervalSeconds`
  (15) in one transaction per flush, and a restarted instance reads its open buckets back. A janitor applies the
  per-tier retention. New tables, created at startup on SQLite and PostgreSQL: `analytics_rollups`,
  `analytics_setup_rollups`, `analytics_counters`, `analytics_dimension_counts`, and `analytics_instances`.
- Several instances may share one database: each writes only its own rows (`Analytics.InstanceId`, by default the
  machine name and management port) and reads merge them. Management API history and TCP session history (stored
  and live sessions) record the same instance identifier.
- TCP close reasons in the rollups are `TcpCloseReasonEnum` values, the same as on TCP session records.
- New `Analytics` settings block (see [ANALYTICS.md](docs/ANALYTICS.md#analytics)).
- **Tests.** `V7Unit_Analytics`, `V7Int_AnalyticsStorage` (both providers), and `V7Int_AnalyticsRecordPoints`.
- A gauge sampler reads every gauge in [ANALYTICS.md](docs/ANALYTICS.md#gauges) each `Analytics.SampleIntervalSeconds`
  and folds the readings into the open bucket of every tier (last, minimum, maximum, sum, count), stored in the new
  `analytics_samples` table. `Instance` gauges are sampled by every instance; `Shared` gauges (origin state,
  certificates) by the live instance with the lowest `InstanceId`, so they are never counted twice. A bucket with
  no reading is a gap (`SampleCount: 0`). HTTP `ConnectionsOpen` is read from the web server's statistics, and
  `ConnectionsPeak` and `ConnectionsClosed` are TCP only (no close event for HTTP); `AffinitySessions` is each
  instance's count of the learned sessions it holds. `GET /analytics/gauges` reads the samples.
- Slow requests: HTTP requests whose total time reaches `Analytics.SlowRequestThresholdMs` and TCP connections
  whose time to origin connected reaches it, at most `SlowRequestMaxPerMinute` per instance per minute, written
  with each flush to the new `analytics_slow_requests` table and kept `SlowRequestRetentionDays`. New routes
  `GET /analytics/slow-requests` and `POST /analytics/slow-requests/enumerate` (any credential).
- The named counters in [ANALYTICS.md](docs/ANALYTICS.md#counters) are counted at their sources: CORS preflights, rate
  limiting, decompression, retries and the retry budget, failovers, authentication failures, timeouts,
  compression, cache results, ejections, HTTP/3 downgrades, health checks, management sign-ins, DNS expansion,
  ACME renewals, and history outcomes.
- Status code, host, user agent, client address, and credential counts per listener and endpoint (top values,
  the rest in `(other)`); the client kinds only while `Analytics.CaptureClients` is on. The gRPC status is stored
  by name (`OK`, `UNAVAILABLE`, ...), errors Switchboard sends itself included. Each value keeps its requests by status class
  (the request's; for the gRPC status, `OK` is a success and the other codes are client or server errors as
  `google.rpc.Code` maps them to HTTP), so `groupBy=grpcStatus`, `host`, `clientIp`, `userAgent`, and `credential`
  fill `SuccessCount`, `ClientErrorCount`, `ServerErrorCount`, and `ErrorRate`, and `orderBy=errors` and
  `errorRate` work for them. New columns `analytics_dimension_counts.success_count`, `client_error_count`, and
  `server_error_count`, added at startup to existing databases (rows already stored read 0 in each).
- `PeakConcurrent` per series and bucket: the most requests (or TCP connections) in flight at once in the
  listener and endpoint, reported by `metric=concurrency`. New column `analytics_rollups.peak_concurrent`, added
  at startup to existing databases. The live route's `PeakConnectionsLastHour` and `PeakLastHour` come from the
  same connection tracking.
- `DELETE /analytics?confirm=true` also clears gauge samples and slow requests, and the sampler's open buckets.
- New gauges `WebSocketTunnelsOpened`, `GcCollections` (both per sample interval), and `ThreadPoolThreads`, and a
  new counter `SharedStoreMicroseconds` (time spent in shared state store calls). `ProtocolFallbacks` (an HTTP/2
  or HTTP/3 request answered on a lower version), `SharedStoreOperations`, and `SharedStoreFailures`
  are now counted.
- **Tests.** `V7Unit_AnalyticsGauges` and `V7Int_AnalyticsGauges` (both providers).
- `GET /analytics/series`, `/analytics/breakdown`, `/analytics/histogram`, `/analytics/gauges`, and
  `/analytics/catalog` answer over a named range (`hour`, `day`, `week`, `month`, each with its tier and point
  count) or a custom window (the finest tier with at most 360 points that its retention still covers). Every
  answer merges every instance's stored buckets with this instance's unwritten records, and reports the
  instances and `Partial` (a window older than the tier keeps, or an instance that stopped flushing).
- Series and breakdowns rank their groups and merge the rest into one `(other)` series or row. Latency summaries
  (`P50`, `P95`, `P99`, `P999`, `Avg`, `Max`, in milliseconds) come from the merged histograms; the connection setup
  kinds read the setup rollups, accept only the dimensions they keep, and report `SetupMeasured: false` where
  HTTP/3 origin connections were left out. Counters, gRPC status names, and the histogram bins (at most 120) follow
  the contract.
- `GET /analytics/live` reads this instance from memory: requests per second over the last 10 seconds per
  listener, requests in flight, open connections per listener and protocol, open WebSocket tunnels and SSE
  streams, draining origins, readiness, and the other instances from their stored data.
- `DELETE /analytics?confirm=true` clears every instance's analytics and this instance's unwritten records
  (`400` without `confirm=true`, `403` for a read-only credential). Reads accept read-only credentials.
- The gauges route answers from the gauge samples; a bucket with no sample is a gap.
- `PUT /settings` applies the `Analytics` block: `InstanceId` and `RecorderStripes` after a restart, the rest at
  once.
- OpenAPI describes every route and schema (with `maxItems`); Postman has an Analytics folder.
- Dashboard: the Analytics KPI rows were checked against recorded server responses (a new test replays them with
  the mock off).
- **Tests.** `V7Unit_AnalyticsApi` and `V7Int_AnalyticsApi` (both providers).
- OpenTelemetry instruments about analytics itself: `switchboard_analytics_series`,
  `switchboard_analytics_overflow_total`, `switchboard_analytics_recorder_bytes`,
  `switchboard_analytics_stored_bytes` (PostgreSQL, and SQLite builds with `dbstat`),
  `switchboard_analytics_flushes_total` and `switchboard_analytics_flush_duration_seconds` (`outcome`),
  `switchboard_analytics_sampler_runs_total` (`outcome`), and `switchboard_analytics_slow_requests_dropped_total`.
  The catalog's `StoredBytes` is measured after the first flush and after each janitor run.
- Grafana dashboard 36 (Instances and analytics recorder) charts them: series, stored and recorder bytes,
  overflow, flush rate and failures, flush duration p50 to p99, sampler runs, and slow requests dropped. The text
  panel that said these were not exported is gone.
- **Dashboard.** The Settings page has Analytics (every `Analytics` setting, with the ranges checked before saving
  and the restart-only fields marked) and TCP session history sections, in all 14 languages.
- **Benchmarks.** `--analytics true|false` runs the stack with analytics on or off, and
  `benchmarks/run-analytics-overhead.sh` (and `.bat`) runs both arms for HTTP and TCP at 64 workers and compares
  them. BENCHMARKING.md states the budget: with analytics on, HTTP throughput at most 3% lower and p99 at most 5%
  higher, TCP throughput at most 2% lower.
- **Docs.** ANALYTICS.md has a storage sizing table (rows and bytes per hour, per day, and at steady state for
  50, 200, and 2000 series on SQLite and PostgreSQL). The README has an Analytics section, the dashboard guide
  describes every Analytics view and tab, Postman has the slow request routes, and the v6 to v7 upgrade guide lists
  the new tables and settings.
- **Tests.** `V7Int_AnalyticsStorage` (`SelfTelemetry`, both providers), `V7Int_AnalyticsRecordPoints`
  (`StreamCountsMatchMetrics`: SSE and WebSocket counts match `switchboard_requests_total`), and
  `V7Int_AnalyticsApi` (`SettingsHotApply` now checks clamping and the stored `InstanceId`).
- **Storage utilization.** `GET /analytics/storage` (any credential, read-only included): the database size (SQLite page count, PostgreSQL
  `pg_database_size`), free pages and the free disk of the SQLite volume, and per table group (analytics rollups,
  setup rollups, counters, dimension counts, samples, slow requests, request history, TCP session history,
  management history, everything else) the rows, bytes, bytes per row, growth per day, and the steady-state size at
  the configured retention and the series active now. Tips name a setting, a suggested value, and the estimated
  saving of each: `CaptureClients` off, a shorter retention per tier, request history sampling, shorter history
  retention, and a lower `MaxSeries`. Warnings flag a projection larger than the free disk (or above 80% of it) and
  a history that grows without a limit. ANALYTICS.md documents every field and how the figures are measured.
- Works on the bundled SQLite without `dbstat`: the file size is measured and split over the tables by their rows
  and a row size sampled from up to 200 recent rows (`Estimated: true`). Row counts are exact, counted in short
  statements over time ranges of about 50,000 rows, in the background at most every five minutes (only the shared
  gauge sampler measures on its own when several instances share a database); a request is answered from the last
  measurement with the live settings, so a retention change shows at once. 1.2 million request history rows on
  SQLite measure in about 150 ms.
- The server logs the projected analytics and history size once after start. A new `Shared` gauge,
  `DatabaseBytes`, samples the measured database size, so the dashboard can chart its growth.
- **Dashboard.** A Storage panel on the Analytics Instances view, a Database tile and attention item on the
  Overview, and the current size and projected change next to the retention, `CaptureClients`, and `MaxSeries`
  fields on the Settings page, in all 14 languages.
- **Tests.** `V7Unit_Storage` (projection, warnings, tips, live settings, the log line, the gauge) and
  `V7Int_Storage` (exact counts in small chunks, sizes and rates against the tables, unknown tables refused, the
  cache, and the route with a read-only credential), on SQLite and PostgreSQL.
- **Counted at the source.** `RateLimitStoreFallbacks`, `BackoffDoublings` (HTTP and TCP; TCP ejections are now counted by the
  selector), `TimeoutsTotal` (a response headers timeout where the endpoint `TimeoutMs` was the limit),
  `AffinityHits`, `AffinityMisses`, `AffinityCookiePins`, and `AffinityPinsMovedByDrain` are now counted. New
  counter `CacheKeysPurged` (listener, endpoint): keys deleted by `POST /cache/purge` and by unsafe requests.
  `AffinitySessions` now has readings and is an `Instance` gauge: each instance tracks the learned sessions it
  learned or used, by origin, up to 100,000. `RateLimitDecision.StoreFallback` marks a shared limit decided without
  the store.
- **Counted at the source.** `SseEventsRelayed` is now counted when a server-sent event stream is relayed, on the blank lines that end
  events (LF, CRLF, or CR, across reads), without changing or copying the bytes.
- **Counted at the source.** `ProxyV2HeaderBytes` is now counted when the header is sent. TCP session history and management history
  now count `HistoryWritten`, `HistorySampledOut`, `HistoryDisabled`, and `HistoryDropped` (management history under
  the listener `management`; excluded paths are `HistoryDisabled`), and request history counts a failed database
  write as `HistoryDropped`. `HistoryQueueDepth` now sums the request history, TCP session history, and management
  history queues.

#### Analytics page (dashboard)

- New **Analytics** page (`/dashboard/analytics/<view>`) in place of the Request History navigation entry. Its
  views are Request History, TCP Sessions, Management API (administrators only), Traffic (where the page opens),
  Protocols, Latency, Errors, Throughput, Connections, TCP, Origins, Resilience, Policies, Hotspots, Instances,
  Security, and Live.
  Each chart view opens with a row of KPI tiles read from the analytics routes in
  [ANALYTICS.md](docs/ANALYTICS.md), followed by its charts.
- One toolbar above every view: a view selector, the range (last hour, day, week, or month, or a custom window
  set by dragging across a chart), filters filled from `/analytics/catalog` (instance, listener, protocol,
  endpoint, TCP endpoint, origin, status), a percentile selector (P50, P95, P99, P99.9, average, maximum) on
  views that show latency, auto refresh, and a refresh button. Everything is kept in the address, so the back
  button works and a link reproduces the view. The share menu copies a link to the view or to the exact window
  on screen.
- A chart bucket opens the matching records in Request History (HTTP) or TCP Sessions (TCP) with the same window
  and filters.
- Layout: the view selector groups views as History, Traffic (Traffic, Live, Connections, Throughput), HTTP
  (Latency, Errors, Protocols, Hotspots, Policies), TCP, Origins (Origins, Resilience), and Operations
  (Instances, Security). The toolbar leaves out filters a view's charts do not read (TCP endpoint on Latency,
  Errors, and Policies; HTTP endpoint on TCP; the range and every filter but the listener on Live). Each view's
  KPI row is one row of at most six tiles, the view's own first. Every chart keeps its data table and share
  icons at the top right, its own controls on a row under the title, and Open in history and Open in Grafana
  below it; every chart and table is full width, one per row (no charts side by side), with ranked bar lists
  capped to a readable width; an empty chart is a compact one-line state; and "part of this window is older
  than the stored history" shows once above the KPI row instead of on every chart. The management sign-ins
  chart moved from Policies to Security.
- Traffic is an at-a-glance landing view: under the KPI row and requests by listener, four cards (status over
  time, latency over time with the Latency view's p50, p95, p99, p99.9, and average lines, top HTTP and TCP
  endpoints, traffic by origin with each origin's state),
  each with a "More on" link to Errors, Latency, Hotspots, or Origins that keeps the range and filters. The cards
  send the same requests as the KPI row and those views, so identical requests in flight are shared.
- `/dashboard/history`, `/dashboard/tcp-sessions`, and `/dashboard/management-history` redirect to their Analytics
  tabs, keeping the query string, so existing links and bookmarks keep working. Request History also reads
  `listener`, `endpoint`, `origin`, `status`, `from`, `to`, and `range` from the address; TCP Sessions reads
  `listener`, `tcpEndpoint`, `origin`, `from`, `to`, and `range`.
- The charts the views will use share an eight-color series palette checked for 3:1 contrast and color-vision
  separation in both themes (`--color-chart-1` to `--color-chart-8`). They draw missing data as gaps and come
  with a data table, keyboard navigation, and accessible names.
- Charts on the HTTP views. **Traffic**: requests by listener (one band per HTTP listener, connections per TCP
  listener). **Protocols**: requests by protocol (HTTP/1.1, HTTP/2, HTTP/3, WebSocket, SSE, gRPC, TCP, TCP with
  PROXY v2). **Errors**: client and server errors over time as counts or a rate, optionally per listener,
  endpoint, or origin, with an Include 404 toggle; status codes with origin responses split from the ones
  Switchboard generated, and Switchboard's responses by reason. **Latency**: total time and time to first byte
  (P50, P95, P99, P99.9, average, and the maximum on request, or one line per listener, protocol, endpoint, or
  origin at the toolbar's percentile), time to first byte beside origin wait and time in Switchboard, and
  connection setup (client TLS handshake and accept to first request; origin pool wait, DNS, connect, and TLS;
  new against reused origin connections), with a note where HTTP/3 origin connections cannot be timed.
  **Throughput**: bytes in and out per second by listener or protocol.
- Every chart opens its records in history: a bucket opens its minute (or bucket) with the toolbar's filters,
  a status code bar opens Request History filtered to that code, and the error chart carries its status filter
  (`4xx,5xx`, and `!404` when 404 is left out).
- The HTTP views open with one KPI row: HTTP requests (with the total over everything analytics keeps), success
  rate, active HTTP connections, time to first byte and total time at the chosen percentile, HTTP bytes in and
  out, and the average setup time of a new origin connection.
- **TCP view**: KPI tiles (open connections now, connections accepted in the window with the total over
  everything analytics keeps as a note, connect success, failures and resets, bytes each way, average dial latency, average
  session duration), connection activity by outcome as stacked bars with a toggle to each close reason's share
  (100% area) and links to the sessions of each outcome or reason, throughput client to origin against origin to
  client, concurrent TCP connections (peak and average), and dial latency (`tcpOriginConnect`) as P50, P95, P99,
  P99.9, and average, or the selected percentile per origin.
- **Connections view**: live connections per listener with the hour's peak and `MaxConnections`, concurrent
  connections over time (peak and average, split by listener, protocol, endpoint, TCP endpoint, or origin), and
  connections opened and closed with the peak open.
- Every TCP chart opens TCP Sessions for the clicked bucket with the toolbar's listener, TCP endpoint, and origin.
  TCP Sessions also reads `outcome` and `closeReason` (comma-separated) from the address.
- The `tcpOriginConnect` latency kind takes the `listener` and `protocol` filters in the dashboard, as the
  server already did.
- **Live view**: live now (requests per second over the last 10 seconds, requests in flight, and open connections
  per listener and protocol, WebSocket tunnels, SSE streams, and the other instances with their state), reloaded
  every 5 seconds while the tab is visible (with a pause, or the toolbar's auto refresh), drawn from the readings
  collected since the view opened; and a drain monitor (this instance's drain and every draining origin with
  requests in flight, TCP connections left, and a countdown to when its affinity pins are released).
- **Instances view**: readiness and uptime of every instance sharing the database, instance comparison (requests,
  error rate, latency at the toolbar percentile, bytes out, open connections, CPU, or memory per instance, and
  each instance's totals, a click filtering every chart to it), process resources per instance (CPU, working set,
  GC heap, pauses, and collections, thread pool queue and threads, handles), and the shared state store (up per
  instance, calls, failures, average call time, and rate limit fallbacks).
- **Security view**: days to expiry of each certificate, now and over the window, and automatic TLS renewals and
  failures with the names certified, left off past 100, and not certifiable.
- **Protocols view** also shows the origin protocol mix, HTTP/3 downgrades and protocol fallbacks over time or
  by origin, WebSocket tunnels (open, opened, and bytes each way), and WebSocket tunnel duration. The **TCP view**
  adds TCP session duration and the **Connections view** capacity against limits (TCP listener `MaxConnections`,
  origin `MaxParallelRequests`, and origin `Connection.MaxConnections`, now and at the window's peak). Durations
  show a histogram or P50, P95, P99, P99.9, and average over time, led by the toolbar's percentile.
- The error, latency, throughput, and concurrency charts can be split by instance.
- **Origins view.** An origin health timeline (each origin's state per bucket from the state gauges, with marks
  where health checks failed), HTTP and TCP load by origin (share of requests or connections, requests in flight
  or connections open now, bytes, error rate, and the live state with when an ejection ends, with a note when one
  origin carries far more than an even share), and latency by origin (the toolbar percentile over time, and every
  percentile per origin beside the EWMA that latency-based load balancing compares). Under a listener or endpoint
  filter the timeline lists the origins that served that traffic.
- **Hotspots view.** Top HTTP endpoints and top TCP endpoints, sortable on the server by requests or connections,
  errors, error rate, the toolbar percentile, and bytes. A name narrows the view to it; Records opens its history.
- **Overview.** A tile per HTTP and TCP listener for the last hour (rate, error rate, P99 or P99 duration, open
  connections, and a sparkline); a tile opens Analytics filtered to that listener.
- **Detail views.** An Analytics tab in the endpoint, origin, and TCP endpoint views shows that resource's KPIs and
  charts (activity, percentiles, status codes or close reasons, the origin split, and for an origin its health
  timeline, ejections, failed checks, and the endpoints it serves) with its own range and percentile and a link
  to the Analytics page filtered to it.
- **Listener detail Analytics tab**: the listener view has Details and Analytics tabs. An HTTP listener
  shows its KPIs, requests by status, latency percentiles, the protocol, status code, and endpoint split, and
  concurrency and connection churn; a TCP listener shows connections by outcome, duration percentiles, close
  reasons, origin connect time, load by origin, and concurrency and churn. Every request carries `listener`.
- **Origin connection pressure** on the Origins view: per HTTP origin, active requests
  (`OriginActiveRequests`) and requests waiting for a `MaxParallelRequests` slot (`OriginPendingRequests`) at the
  highest sample in each bucket, or both added against `RateLimitRequestsThreshold`. With one origin on the chart
  its limits are drawn as lines; a table lists every origin's peaks, its limits, and its peak as a share of the 429
  threshold. Limits are per instance, so the chart says so when several instances are added up.
- **Shareable chart settings**: chart splits, measures, modes, and toggles (concurrency split and measure,
  throughput split, error rate mode, split, and 404, status codes by class, latency split and max, overhead mode,
  TCP outcome and dial modes, origin latency kind, origin pressure measure, rejection split, rate limit and cache
  modes, counter splits and groupings, the Hotspots sorted column, and the live, instance, WebSocket, SSE, body
  size, session duration, capacity, PROXY v2, top clients, and management usage controls) live in the query
  string (`errorRate.split=endpoint`, `an-08.max=1`, `top-http.sort=errors`), so
  Copy link reopens the charts as shown. Defaults are not written; an unknown value falls back to the default.
  In a detail view's Analytics tab they stay local.
- **Open in Grafana**: each chart with a matching panel in the provisioned Grafana dashboards links to it
  with the same window and the listener, endpoint, TCP endpoint, and origin filters. New setting
  `Telemetry.GrafanaUrl` (applies immediately, editable in Settings); the catalog reports it as `GrafanaUrl` while
  telemetry and metrics export are on, and the links are hidden when it is not set. The Observability page uses it
  too, in place of the build-time Grafana address. The Docker settings files set it to `http://localhost:3001`, the bundled Grafana.
- **Chart share menu**: every Analytics chart and table, and the activity charts on Request History, TCP Sessions,
  Management API, and Overview, has one icon-only share button with Copy CSV, Copy PNG, Download CSV, and Download
  PNG (replacing the single Download CSV). CSV headers carry units (`p99 (ms)`, `Bucket (UTC)`), times are
  ISO-8601 UTC, and gaps are empty cells. The PNG is painted at a pixel ratio of at least 2 from the chart as
  shown, with its title, legend, and time window, in the current theme. Files are named from the chart and the
  window's end (`live-now-2026-12-08T0745Z.png`). Without a clipboard (plain http away from localhost) a copy
  downloads the file and the toast says so.
- `GET /origins/health` reports `LatencyEwmaMs` (this instance's moving average of the origin's response time,
  averaged over the instances of an expanded origin) and `EjectedUntilUtc` (while passive ejection holds the
  origin out). **Tests.** `V7Unit_Origins` (`HealthStatusEwmaAndEjection`).
- **Resilience view**: retries, failovers, `Retry-After` waits, and retries refused by the retry budget (with the
  refused share), split by listener, endpoint, or origin, and totals per endpoint or origin; ejections, early
  returns, and backoff doublings with totals per origin; affinity hits and misses (with the hit rate), cookie pins
  issued, and pins moved by a drain; learned sessions per origin (`AffinitySessions`).
- **Policies view**: requests allowed against requests the rate limit refused (as counts or as the limited share)
  with shared store fallbacks, per endpoint or listener; response cache lookups by result or as the share served
  from the cache, bytes served from the cache, stores, responses not stored, and keys purged; authentication
  failures by scheme per endpoint or listener, and management API logins.
- **Errors view** adds gateway rejections (no route, blocked, CORS, IP filter, maintenance, authentication, rate
  limit, too large) by reason or by listener, with the CORS preflights answered, and each reason linked to Request
  History at its status; and timeouts by kind (connect, first byte, idle, endpoint timeout) per endpoint or origin.
- **Latency view** adds gateway overhead: time in Switchboard against time at the origin at the toolbar's
  percentile, or every percentile of the overhead, and the endpoints that spend the most time in Switchboard; and
  the slow requests table (`/analytics/slow-requests`, paged on the server with the toolbar's window and filters),
  whose rows open their details with links to Request History (or TCP Sessions) around the request and to the
  stored request when history kept it.
- The Latency view's client connection setup chart now says that client TLS handshake time and accept-to-first-
  request time are not measured in this version, instead of showing an empty chart.
- Counter charts keep only the toolbar filters a counter has and say which they ignored; every chart opens its
  requests in Request History (5xx for ejections, 429 for rate limiting, 401 for authentication, 504 for timeouts).
- **Tests.** `V7Unit_AnalyticsCounters` and `V7Int_AnalyticsCounters`; dashboard `WaveBPanels.test.jsx` (mock) and
  `WaveBPanels.real.test.jsx` (answers recorded from a real server).
- **Hotspots view** adds top hosts (the `Host` header without the port) and top clients by address, User-Agent
  product, or credential, both marked as estimated (bounded sketch). With `Analytics.CaptureClients` off, top
  clients says capture is off. Error columns appear when the rows carry status per value (rows stored before the
  server kept it have only the count).
- **Throughput view** adds request and response body sizes: the power-of-two distribution, p50 to p99.9 read from
  the buckets (upper bounds) with the toolbar's percentile highlighted, the exact average, and average and p95 per
  endpoint; and streamed large bodies (requests and responses of at least `Analytics.LargeBodyThresholdBytes`) per
  bucket and per endpoint or listener.
- **Protocols view** adds server-sent event streams (open, peak, ended, and events relayed per stream) and stream
  duration. **Errors view** adds gRPC calls by `grpc-status`. **Policies view** adds compression: responses
  compressed, requests decompressed, bytes saved (and their share of response bytes), per endpoint or listener.
- **Security view** adds client TLS: requests per HTTP listener marked TLS or plain, and the HTTP version clients
  negotiated (ALPN) on TLS listeners. TLS handshakes, handshake failures, TLS versions, cipher suites, and mutual
  TLS failures are not measured (Watson 8.0.1 has no handshake hook); the panel and the Security KPI tiles say so
  instead of showing zeros.
- **Tests.** `V7Unit_AnalyticsCounters` (`SseEventCounter*`) and `V7Int_AnalyticsCounters` (`SseEventsRelayed`);
  dashboard `WaveCHttpPanels.test.jsx` (mock) and `WaveCHttpPanels.real.test.jsx` (answers recorded from a real
  server).
- **Instances view, History capture**: request history, TCP session history, and management history rows
  written, sampled out, dropped, and not recorded, over time or per listener, HTTP endpoint, or TCP endpoint (a
  bar opens the matching history tab), and the history writer queue.
- **Management API tab, usage**: calls by route group or by user and credential, succeeded and failed, with
  sign-ins and failed sign-ins for the same range; a bar filters the table below. New route
  `GET /management-history/breakdown` (`groupBy` `routeGroup`, `route`, or `principal`; `top`; `start`, `end`).
- **TCP view, PROXY v2 usage**: connections sent with a PROXY v2 header per TCP endpoint or origin, with their
  share of TCP connections, and header bytes with the average per connection.
- **Origins view, DNS instance changes**: addresses added and removed and failed lookups per bucket, and each
  expanded origin with its host name, instances and healthy instances now, and its changes in the window.
- **Tests.** `V7Unit_ManagementHistory`, `V7Int_ManagementHistory` (`UsageBreakdown`), `V7Unit_AnalyticsCounters`,
  `V7Int_Tcp` (`ProxyV2AndHistoryCounters`); dashboard `WaveCOpsPanels.test.jsx` (mock) and
  `WaveCOpsPanels.real.test.jsx` (answers recorded from a real server).

#### Grafana dashboards by protocol

- The provisioned Grafana dashboards are in four folders: **Switchboard** (00 Overview, every listener and
  protocol), **Switchboard / HTTP** (10 traffic and endpoints, 11 latency, 12 gateway, 13 WebSockets, SSE, and
  gRPC), **Switchboard / TCP** (20 overview, 21 connections, 22 origin saturation and failover), and
  **Switchboard / Shared** (30 origins, 31 origin detail, 32 load balancing and resilience, 33 policies and
  security, 34 response cache, 35 traces and logs, 36 instances and analytics recorder). Each folder is a
  subdirectory of `Docker/telemetry/grafana/dashboards/switchboard/` with its own provider in `dashboards.yaml`.
- Dashboards that moved whole keep their UIDs (`sb-overview`, `sb-traffic`, `sb-gateway`, `sb-origins`,
  `sb-origin`, `sb-resilience`, `sb-policies`, `sb-cache`, `sb-troubleshooting`), so existing links still open
  them. New: `sb-http-latency`, `sb-http-streams`, `sb-tcp-overview`, `sb-tcp-connections`, `sb-tcp-origins`,
  `sb-instances`.
- Every dashboard has the `instance`, `listener` (limited to the folder's protocol), `endpoint` or `tcp_endpoint`,
  and `origin` variables, an Overview link, and HTTP, TCP, and Shared menus. The TCP dashboards use the TCP
  instruments: connect latency p50 to p99.9, close reasons as a 100% stacked area, a session duration heatmap,
  bytes per connection, and failovers from one origin to another. Accepted connections are the sum of
  `switchboard_tcp_connections_total`; closes come from the `switchboard_tcp_connection_duration_seconds` count by
  `reason`.
- `Docker/telemetry/check-dashboards.py` checks that every Prometheus query names an exported instrument (parsed
  from `src/Switchboard.Core`, plus Watson's), that `switchboard_tcp_connections_total` is never filtered on a
  close outcome, and the variables and links; the new `Grafana dashboards (instrument names)` CI job runs it.
- **Dashboard.** The Observability page lists the Grafana dashboards by folder, each linking to its UID.

#### Enumeration compliance

No response carries an unbounded list. Every capped list comes with its full count (REST_API.md, Embedded list
limits); the new count fields are additions, and a client that reads only the lists sees at most the cap.

- **`POST /config/validate`.** `errors` and `warnings` hold at most 1000 entries each. New fields `errorCount`,
  `warningCount`, and `truncated`; `valid` follows `errorCount`. A `DuplicateOriginAddress` warning lists at most
  100 `origins`, with `originCount`.
- **`GET /acme` and `POST /acme/renew`.** `HostNames`, `SkippedHostNames`, and `Certificate.DnsNames` hold at most
  100 names each, with `HostNameCount`, `SkippedHostNameCount`, and `Certificate.DnsNameCount`.
- **Origin drain routes.** `OriginDrainStatus.Followers` holds at most 100 identifiers, with `FollowerCount`.
- **`GET /cache`.** `endpoints` holds at most 100 identifiers, with `endpointCount`.
- **`/tcp-endpoints/status`.** Pages, searches, and orders in the database (as `GET /tcp-endpoints` does) and joins
  only the page with this instance's connection counts; it no longer loads every TCP endpoint. The Created
  orderings now sort by creation time, as on `GET /tcp-endpoints`, instead of by identifier.
- **Settings.** `GET /settings` and the `PUT /settings` response already left out `Endpoints`, `Origins`,
  `BlockedHeaders`, and `TcpEndpoints`, and posting the view back keeps them; this is now covered by tests.
  `ErrorResponses` is limited to 200 templates (one per status code), validated by `PUT /settings`.
- **OpenAPI.** `POST /config/validate` is described (`ConfigValidationResult`), and the capped lists carry
  `maxItems` and their count fields. Postman notes the validation caps.
- **DNS instances.** `Instances` in `OriginDrainStatus` and `OriginServerHealthStatus` holds at most 100 entries,
  ordered by identifier, with the new `InstanceCount`; the origin's in-flight and TCP connection totals still
  cover every instance. The dashboard health details show `Instances (N)` from `InstanceCount` and note how
  many are not listed.
- **Origin delete conflicts.** The `409` messages of `DELETE /origins/{id}` (`OriginHasHealthFollowers`,
  `OriginInUseByTcpEndpoint`) and the `HealthFrom` validation message name at most 10 origins or TCP endpoints,
  then `and N more`.
- **Tests.** `V7Unit_EnumerationCaps` and `V7Int_EnumerationCaps`.

#### Dashboard

- **Shared data table.** Every list view (origins, endpoints, routes, origin mappings, rewrites, blocked headers,
  users, credentials, listeners, TCP endpoints, request history) uses one server-paged table with the pager above it, a
  **Columns** selector (pinned columns always show; the choice is remembered per table in the browser), and a row
  menu. A row click opens Edit, or the read-only view where editing does not apply.
- **Duplicate.** Origins, endpoints, TCP endpoints, rewrites, and routes have a **Duplicate** row action that opens the create
  form filled in from the row. Routes gain **View JSON**; origin mappings get a row menu with **View JSON** and
  **Detach**.
- **Health from picker.** The origin form's **Health from** field picks an existing origin, leaving out the
  origin itself and origins that take their health from another one.
- **Instance readiness.** Settings shows the instance's readiness state with **Drain instance** and
  **Undrain instance**, confirmed in the app's dialog, and a **Shutdown** section for `Shutdown.ReadinessGraceMs`
  and `Shutdown.DrainTimeoutMs` with the matching `stop_grace_period` guidance.
- **Visual QA.** `npm run qa:visual` captures every page at 1280, 768, and 390 px in light and dark themes
  against mocked API responses, with automatic overflow checks (screenshots in `dashboard/qa/`, gitignored).
- **Type-aware origin form.** With Type `Tcp`, the origin form, view, and list leave out what a TCP origin does
  not use (SSL/TLS, health check URL, method, and rules, rate limit, slow start, logging, capture, and the HTTP
  connection, protocol, and TLS settings). They show what it does use: hostname, port, **Max connections**
  (`MaxParallelRequests`, the cap on relayed connections), health check interval and thresholds with a
  **Connect timeout** (`HealthCheckRules.TimeoutMs`), passive ejection, Health from, labels, DNS refresh, and
  address expansion. Hidden HTTP values are kept, since the server ignores them on a `Tcp` origin. Switching to
  `Tcp` turns `Ssl` off and an `Http3` protocol back to `Http11`, which the server would otherwise validate and
  can reject, and says so. A type change the server refuses for an origin in use shows the server's message.
- **Sign-in server URL.** The default server URL is port 9000 on the host the dashboard was opened from (for
  example `http://myhost:9000` for a dashboard at `http://myhost:3000`). A server URL on port 8000 saved by a
  pre-v7 dashboard is moved to the same host on port 9000 once, with a dismissible notice on the sign-in form
  (local storage key `switchboard_storage_version` records that the move ran). A network or CORS failure at
  sign-in adds that the dashboard connects to the management listener, not a gateway listener.
- **Tooltips on icon-only buttons.** Icon-only controls show a styled tooltip in place of the browser's native
  one, which appeared only after about a second of still hover and never on keyboard focus. The tooltip shows
  300 ms after the pointer enters and at once when Tab moves focus to the control. It hides on leave, blur,
  Escape, scroll, and when the control opens a menu. It sits above the control and flips or shifts to stay
  inside the window (left to right and right to left). It uses the light or dark theme and is not clipped by
  cards. Only one shows at a time. Screen readers hear the tip as the control's description, next to its
  existing name, and the native `title` is removed so only one tooltip shows. This covers the Analytics chart
  table and share buttons, the page share button, refresh buttons, copy buttons, row action menus, the top bar
  (sidebar toggle, server URL copy, GitHub, Discord, theme, log out), modal and toast close buttons, the pager,
  search and lookup clear buttons, password show/hide, filter chip remove buttons, policy row move and remove
  buttons, and sidebar items when the sidebar is collapsed. No new dependencies.
- **Overview Attention lists what needs an operator.** A drained instance (readiness answers 503 on every
  listener), draining origins and draining addresses of DNS-expanded origins, and the warnings and errors of the
  stored configuration from `POST /config/validate` (an endpoint inactive here because none of its listeners runs
  on this instance, a listener that serves no endpoint; at most five, the rest counted), each linking to the page
  that fixes it.
- **Draining badge.** The top bar's health indicator shows **Draining** in amber, with a tooltip, while this
  instance is drained, and updates at once after **Drain instance** or **Undrain instance** on Settings.
- **Instance comparison split by protocol.** On Analytics, Instances, the comparison's requests, error rate, and
  latency (chart and table) count HTTP requests only, so they agree with the Traffic and Latency views; before,
  held TCP connections were counted as requests and their duration raised the latency percentile to seconds. The
  table adds **TCP connections** and **TCP session** duration at the toolbar percentile; bytes count both. No API
  change: the dashboard passes `protocol` to `GET /analytics/series` and `GET /analytics/breakdown`.
- **No storage forecast in the dashboard.** The Overview Database tile, the Storage panel, and the Settings notes
  show sizes as they are now, the free disk, rows per group, and the tips, and no longer show growth a day or the
  steady state, which extrapolated a few minutes of traffic on a new or idle install into misleading figures.
  `GET /analytics/storage` keeps those fields and the `ProjectedExceedsFreeDisk` and `ProjectedNearFreeDisk`
  warnings for API clients; the dashboard shows `UnboundedGrowth` and a new measured warning, `LowFreeDisk` (less
  than 1 GiB free, or less than 5% of the volume).
- **Smaller dashboard fixes.** The origin form's DNS refresh help explains the re-resolve interval when **Expand
  DNS addresses** is on (0 resolves once; 5 to 10 seconds suits Docker Compose). The endpoint Origin Servers tab
  labels **Weight**, **Priority**, **Canary Header**, and **Canary Value** above their inputs. Success rate shows
  **No requests** when the range has none, in place of a dash over 0%. The saved-secret hint reads "Set; leave
  blank to keep" in every language, and the dashboard's text and comments no longer use em dashes.

#### Benchmarks

- **Benchmark suite.** `src/Test.Benchmark` (`Switchboard.Benchmark`) runs `Switchboard.Server` from the working
  tree against in-process stub origins through four HTTP listeners, and runs the same requests straight to the
  stubs as a reference arm. Commands: `routing` (correct-route rate across listeners, negative routes, payload
  checksums for buffered and streamed bodies over 1 MiB), `load` (closed and open loop, p50/p95/p99, requests per
  second, server memory), `connect` (connection setup, connections per second, memory per held connection),
  `failover` (an origin stopped and restarted mid-run), `compare`, and `gate`. The plan is in `BENCHMARKING.md`,
  the operator guide in `benchmarks/README.md`, baseline numbers in `benchmarks/RESULTS.md`, and the changes they
  point to in `IMPROVEMENTS.md`. `src/LoadGenerator` stays as a demo tool.
- **TCP scenarios.** TCP listeners `resp`, `mcp-tcp`, `resp-pp2` (PROXY v2), and `tcp-none` (no endpoint) with
  TCP stub origins that greet each connection with their origin and the PROXY v2 header they read. `routing`,
  `load`, `connect`, and `failover` take `--protocol tcp` (route and PROXY v2 header checks, byte integrity from
  1 B to 64 MiB with half-close, echo round trips, connection rate and memory per relayed connection, connect-time
  and persistent-connection failover), with a `switchboard-pp2` arm for the PROXY v2 cost; the new `drain`
  command checks that a drained origin's connections close at `DrainTimeoutMs` while new ones go elsewhere.
- **CI gate.** `benchmarks/ci-gate.sh` and `ci-gate.bat` run the deterministic subset (routing and payload
  integrity, HTTP and TCP) against `benchmarks/baselines/` and fail on any failed probe. The `bench-gate` job in
  `.github/workflows/tests.yaml` runs it on every push and pull request. Latency is compared only against a
  baseline from the same machine (`--latency-tolerance`), never in CI.
- **Evidence of a failed load level.** HTTP `load` watches every level second by second (`--diagnostics`, on by
  default): the client, the gateway's liveness and in-flight requests, which origins it holds unhealthy and when it
  recorded each health check, the health checks as the stubs received them, and the harness's own GC pauses, thread
  pool queue, and scheduling lag. A level with errors keeps a timeline, the server's data and logs, and the machine's
  sleep log in `benchmarks/results/<report>/failed-<arm>-<mode>-<level>/`, and its report says whether the harness,
  the gateway, or the path between them stalled. `benchmarks/repeat-until-failure.sh` (and `.bat`) repeats the open
  loop at 10,000 requests per second until a run fails. `--server-log-severity` (default 2) keeps origin health
  changes in the server log.
- **Found by the benchmark suite, since changed.** Gateway listeners answered every request with
  `Connection: close`, and a passive ejection kept a restarted origin out of rotation for the rest of
  `EjectionDurationMs` even after its health checks passed. Keep-alive is now on by default and an ejected origin
  returns early once its health checks pass (see
  [Passive ejection](#passive-ejection-early-return-and-backoff)). Measurements are in `IMPROVEMENTS.md`.

#### CI, tests, and documentation

- Documentation moved to `docs/`: `ANALYTICS.md`, `BENCHMARKING.md`, `CACHING.md`, `LOAD_BALANCING.md`, `POLICIES.md`,
  `REST_API.md`, `DOCKERHUB_README.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `DONATIONS.md`, and `IMPROVEMENTS.md`;
  the root keeps `README.md`, `CHANGELOG.md`, and `LICENSE.md`. Finished plans and the v7 user testing report are in
  `archive/`. Links are updated.
- New `docs/REDIS_AND_PEPPERX.md`: how to run Redis or [PepperX](https://github.com/jchristn/pepperx) and configure
  each for the response cache (`ResponseCache`) and for shared state (`SharedState`), with the compose files, failure
  behavior, and security notes. Linked from the README and CACHING.md.
- The test workflow runs on every push to every branch and on every pull request. It runs `Test.Automated`
  once instead of also running the xUnit and NUnit hosts (the build still compiles them), and uploads backend
  and dashboard results even when a step fails.
- The shared test suites run against PostgreSQL as well as SQLite: `Test.Automated --provider postgresql`, with
  the server in `SWITCHBOARD_TEST_POSTGRES`, gives every test its own database and drops it afterwards (see
  `src/CLAUDE.md`, Run Tests). The `Provider matrix (postgresql)` CI job runs the full suite against a
  PostgreSQL 17 service container. The few SQLite-only cases (the `foreign_keys` pragma and the SQLite
  orphan-row repair) report themselves as skipped there.
- The README records that native AOT is not supported, and why, under `AOT support`.
- Dashboard i18n checks run in CI: `npm run i18n:check` (every locale has the English key set and placeholders,
  and every key is used), an ESLint rule against hard-coded UI text, and render tests in the `en-XA` and `ar-XB`
  pseudo-locales, which are available in the dev server with `?lang=en-XA` or `?lang=ar-XB`. 41 unused keys were
  removed from every catalog, the endpoint and origin name placeholders are translated, and the API Explorer
  formats duration and size for the active locale.
- The `API documentation coverage` CI job runs `scripts/check-api-docs.py`: every management route is in
  `REST_API.md`, the Postman collection, and the management OpenAPI document (fetched from the built server, which
  the script starts and stops), and every OpenAPI schema is documented.
- `docs/HIGH_AVAILABILITY.md`: running several Switchboard instances on one database, what must match across
  them, draining before a restart, active and standby with keepalived, and Kubernetes.

#### Fixes

- SQLite: a database `Filename` in a folder that does not exist yet (for example `./data/sb.db` on a first run)
  stopped startup with an unhandled `SQLite Error 14: unable to open database file`. The driver now creates the
  folder before opening the file.

- Settings-file resources (found by R3, PepperX behind v7): the database copy of an origin, endpoint, or TCP endpoint
  from the settings file was written only at the first start, so after a change to the file (for example
  `MaxRetries` 0 to 1) the instance ran the new value while the management API and the dashboard kept showing the
  old one, and since the API refuses changes to these resources (`409`), only wiping the database corrected it.
  The settings file is now the source of truth for every resource it defines: at each start the stored copy is
  refreshed from the file (changed fields updated; routes, origin mappings, rewrites, labels, TCP origin lists and
  IP filter entries, and policies replaced), keeping the GUID, the created time, and an origin's drain state. Each
  refreshed resource is logged as a warning naming the fields that differed (never their values); with instances
  that share a database and define a resource differently, the stored copy is the last starter's and the warning
  shows the divergence. A resource that an earlier settings file defined and the current one does not (origins,
  endpoints, TCP endpoints, blocked headers) stays in the database as an API-managed resource, with a warning
  naming it. The new `settings_file` column on `origin_servers`, `api_endpoints`, `tcp_endpoints`, and
  `blocked_headers` records which rows the settings file defined (added on startup on both drivers).
- `GET /origins/{guid}/health` accepted only a GUID, while the drain routes also take the identifier, so the
  rolling-restart script in `LOAD_BALANCING.md` (which polls health by identifier) never saw the origin healthy
  and waited forever (found by R3, PepperX behind v7). The health route now takes the identifier too; an
  identifier that names no origin is `404` (it was `400`). The same script could also put an origin back in
  rotation before it was up: after a fast restart, `IsHealthy` still described the old process until the next
  check. It now waits for a passing check made after the restart (`LastCheckUtc`).
- `GET`, `PUT`, and `DELETE /origins/{guid}` took only a GUID (`400 Invalid GUID` for an identifier), while the
  neighbouring health and drain routes also take the identifier (found by R4 user testing). They now take the
  GUID or the identifier (URL-encoded), and so do `GET`, `PUT`, and `DELETE /endpoints/{guid}`, so origins,
  endpoints, and TCP endpoints behave alike; an identifier that names nothing is `404`. The management OpenAPI
  document describes `{guid}` on these routes and on `/tcp-endpoints/{guid}` (which already took an identifier)
  as a GUID or identifier.
- Health of an origin expanded from DNS (`Connection.ExpandAddresses`) on `GET /origins/health` and
  `GET /origins/{id}/health` reported the parent's own state, which no check updates after expansion: a single
  passing check at creation time (`ConsecutiveSuccesses` 1, first and last check equal), and after a restart
  `ConsecutiveSuccesses` 0 with no check times (found by R4 user testing). The parent now summarizes its
  instances: `IsHealthy` while any instance still in DNS is healthy, the new `HealthyInstanceCount` next to
  `InstanceCount`, the earliest `FirstCheckUtc` and the latest `LastCheckUtc` and transition times, uptime and
  downtime summed, `History` merged from the instances (the most recent 200), and no `ConsecutiveSuccesses`,
  `ConsecutiveFailures`, or `LastError` (now nullable in `OriginServerHealthStatus`, and omitted for such an
  origin). The dashboard's health details for an expanded origin show healthy instances out of the total in place
  of the consecutive counters, and say that the summary comes from the instances listed below.
- The drain status of an instance expanded from DNS (`GET`/`POST /origins/{origin@address}/drain`) counted the
  connections of the follower instances paired with it by address in `TcpConnections` and `Idle`, but listed none
  of them in `Followers` (found by the D1 scale run, PepperX behind v7). `Followers` and `FollowerCount` now list
  the paired instances; an origin's status still lists origin-level followers only.
- PostgreSQL, found by the provider matrix runs: request history records read back with a random `GUID` on every read
  (it now mirrors `RequestId`, as on SQLite, so the GET and POST enumerate routes return the same page), and
  history timestamps read back without a UTC kind. The driver also pins its session time zone to UTC (unless
  the connection string sets `Timezone`): every timestamp column holds UTC, and on a server whose `TimeZone`
  was not UTC, timestamps were stored and filtered as local wall-clock times.
- Timestamps read back the same on both drivers: every stored timestamp is returned as UTC (`DateTimeKind.Utc`),
  so the management API writes them with a `Z` suffix on both providers. Before, SQLite returned most of them in
  the server's local time (with an offset such as `-08:00`) and PostgreSQL with no zone at all. Both drivers also
  convert a local time to UTC before storing it, and take a time with no zone to be UTC already.
- `GET /settings` returned `Ssl.PfxCertificatePassword` of `Management`, `Webserver`, and every HTTP listener in
  plain text. It is now masked.
- TCP round robin (found by the benchmark suite): TCP endpoints chose origins on a copy of the endpoint whose
  round-robin position started over for every connection, so `RoundRobin` (and ties under `LeastConnections`)
  sent every new connection to the first available origin. `TcpProxyService` now chooses on the live endpoint, so
  connections take turns.
- History cleanup: the request history, TCP session history, and management history
  cleanups first run 60 to 90 seconds after startup (jittered so instances started together do not clean up at
  once), then every `RequestHistory.CleanupIntervalSeconds` (management history: hourly). Before, the first run
  came a whole interval later, so a restarted instance with a large backlog kept it for up to 24 hours.
- `GET /analytics/live` fills `OtherInstances[].State` and `OpenConnections` from the other instances' samples of
  the last 3 minutes (they were always null).
- Dashboard and analytics: count sentences use plural forms in every locale (`1 origin`, Russian `2 дня`, `5 дней`; the i18n
  check now requires each locale's own plural categories). Count charts put ticks on whole numbers only. An
  origin's state gauges have no reading until its first health check completes (a gap, where it used to read
  unhealthy). A rejected CORS preflight and a simple request from a disallowed `Origin` are recorded with source
  `Cors` (the preflight was not recorded before, the simple request was recorded as `Origin`).
- ACME with more than 100 names: an order used to carry every wanted name, which Let's Encrypt rejects above
  100, so issuance failed and retried forever. An order now takes at most 100: `Acme.HostNames` first, then
  endpoint host names, each in name order. The rest are left off the certificate, logged once per change with
  their count, and reported in `GET /acme` as `ExcludedHostNames` (at most 100) with `ExcludedHostNameCount`.
  `PUT /settings` rejects more than 100 `Acme.HostNames` with `400`; at startup the same check is logged as a
  settings warning and the first 100 in name order are used. The dashboard's automatic TLS panel lists the
  names left out (with the full count), and the Settings form refuses to save more than 100 host names.
- Dashboard: the top bar no longer scrolls the page sideways at 390 px. On phone-sized screens (560 px and
  narrower) the GitHub and Discord links, hidden from the bar, are items in the account menu instead.
- Dashboard Settings page: saving the settings sent every listener's `Id` as `ID` and its `IO` section as `Io`,
  which the server does not read, so a save that included the listeners was rejected (`ListenerIdRequired`) and
  `IO` (keep-alive among it) would have been reset; `Analytics.InstanceId` was dropped the same way. Settings are
  now sent in the server's spelling.
- TCP drains (found by R4 user testing, UT-18): when a TCP endpoint's `DrainTimeoutMs` ran out (origin drain,
  endpoint deleted or moved, origin removed) or a TCP listener stopped at shutdown, the remaining connections were
  closed with a reset, so clients saw "Connection reset by peer". They are now closed gracefully: Switchboard ends
  both streams with a FIN (the client reads end of stream and can reconnect without an error) and waits up to 1
  second (`TcpProxyService.GracefulCloseTimeoutMs`) for each side to close its end, resetting only a side that has
  not. A connection closed by a drain or shutdown while it was still dialing is closed the same way. The session
  records keep `Drained` and `ShutDown`; resets, idle and lifetime limits, and rejections still close with a reset.
- Port already in use on another address (found by R4 user testing, UT-16): on macOS a default first run bound
  `localhost:8000` and `localhost:9000` beside Docker Desktop's published ports (on the wildcard address), started
  without an error, and answered their local traffic. Before binding, startup now connects to each HTTP, TCP, and
  management listener's address on its port (127.0.0.1 and ::1 for a wildcard address or `localhost`) and stops
  with `ListenerPortInUse` (a `ListenerConfigurationException` naming the listener, the port, the address that
  answered, and the setting to change) when another process answers. The check runs before any Switchboard socket
  exists, so listeners of one instance on the same port and different addresses still start. Linux usually refused
  such binds already; there the error is now clearer.
- Dashboard image (found by upgrading a v6.0.1 Docker installation): nginx served `index.html` with no
  `Cache-Control`, so a browser could keep running the previous image's dashboard from its cache for hours or
  days after an upgrade (heuristic caching from `Last-Modified`). `index.html` is now sent with
  `Cache-Control: no-cache`, so every load revalidates it; the hashed bundles stay cached for a year. A browser
  that cached the v6 page still needs one reload after the upgrade (see the upgrade guide).
- Settings saves (found by R4 user testing): `PUT /settings` (and the dashboard Settings page) wrote the whole live
  settings object to the settings file, whose `Origins`, `Endpoints`, `TcpEndpoints`, and `BlockedHeaders` also held
  the resources created through the API. At the next start they were read back as settings-file resources: read-only
  in the API and the dashboard (`409`), and refreshed from the file at every start, so a listener rename saved
  afterwards was undone for them. A settings save now writes only the settings it owns; those four sections are
  written back exactly as the file has them, and a listener rename updates the references inside them in the same
  write. A settings file that already holds such copies still needs them removed by hand (each shows the Config pill).
- A renamed listener was reported `"Bound": false` ("Not listening") until the restart, though it kept serving, and
  `GET /listeners/{old}` was `404`. It is now described under its new `Id` as bound, with `RenamedFrom`.
- Each settings save prefixed `Logging.LogFilename` with `Logging.LogDirectory` again (`./logs/./logs/./switchboard.log`),
  so the log moved one directory deeper after every save and restart. `LogFilename` is now kept as configured (the
  log path is joined when the logger starts), and a value that earlier saves doubled is repaired at startup with a
  warning (the next settings save writes the repaired value).

## Previous Versions

### Changes in v6.0.1

A fix release for large request and response bodies, such as object storage and file transfers. Settings files,
the database schema, and the management API are unchanged. See
[Upgrading from v6.0.0 to v6.0.1](docs/MIGRATION.md#upgrading-from-v600-to-v601).

#### Fixes

- **Large responses were read into memory.** A response with a `Content-Length` was read in full before it was
  sent to the client, so each concurrent download used memory equal to its size. A response over about 2 GiB
  failed, and reading the body counted against the endpoint's `TimeoutMs`, so a download that took longer
  than 60 seconds (the default) failed too. A response over 1 MiB (or over `Cache.MaxEntryBytes` when it may be
  cached) is now relayed as it arrives with its `Content-Length`, on HTTP/1.1, HTTP/2, and HTTP/3. Each read is
  limited by `Timeouts.IdleTimeoutMs`, and an origin whose body ends before its `Content-Length` closes the
  client connection instead of leaving the client waiting.
- **Large uploads were read into memory.** A request body with a `Content-Length` was read in full before it was
  forwarded (HTTP/1.1, HTTP/2, and HTTP/3). So was a chunked HTTP/1.1 upload, despite being documented as
  streamed. A request body over 1 MiB, and every chunked upload, is now relayed to the origin as it arrives.
  A declared `Content-Length` is passed on to the origin.
- **`TimeoutMs` limited upload time.** The response headers timer (`TimeoutMs`, or
  `Timeouts.ResponseHeadersTimeoutMs`) ran while the request body was being sent. It now pauses while a
  streamed body is relayed and resumes once the origin has the whole body. `Timeouts.IdleTimeoutMs` now also
  applies to each read of a streamed upload.
- **`MaxRequestBodySize` could not be raised past 2 GiB or turned off.** It is now a 64-bit value, and `0`
  means no limit. The database columns were already 64-bit, so no migration is needed. The dashboard accepts the
  new range.
- **Retries could resend a partial body.** With real streaming, a retry after part of the body was sent would
  forward a truncated body to the next origin. A request whose streamed body has started is no longer retried
  or deferred for a retry. Bodies held in memory (up to 1 MiB) are retried as before. A large response with a
  retryable status is discarded unread and the request is retried.
- Request history records the size of a large response, with `[streamed body: N bytes]` in place of its
  content.

#### Library changes

- `ApiEndpoint.MaxRequestBodySize` and `ApiEndpointConfig.MaxRequestBodySize` are `long` (were `int`), and
  accept `0`. Code that embeds Switchboard must be recompiled.
- New `Constants.BufferedBodyLimit` (1 MiB), new `Policies.KnownLengthRelayStream`, and new
  `ClientBodyContent` members: an optional known length (sent as `Content-Length`), `Completed`, `OnStarted`,
  and `OnCompleted`.
- New `GatewayService.BufferRequestBodyAsync(ctx, streamLargeBodies)` overload. Management API requests are
  still read in full.

#### Tests

- New suites `V6Unit_LargeBodies`, `V6Int_LargeDownloads`, and `V6Int_LargeUploads` (with a raw-socket
  `LargeBodyOrigin`) cover: Content-Length preserved; bytes relayed before the origin finishes, over HTTP/1.1 and
  HTTP/2; transfers longer than `TimeoutMs`; idle timeouts in both directions; truncated origin bodies; a 5 GiB
  upload with no limit; a 4 GiB limit enforced from the declared length; retry behavior for streamed and small
  uploads and for large error responses; compression; caching up to `MaxEntryBytes`; and streamed request
  decompression.
- Updated tests that depended on chunked uploads being read in full: `ChunkedTooLarge`, `ChunkedBomb`, and
  `ChunkedMalformed` now accept either the error status or a connection closed while the client is still
  sending. The gateway answers as soon as the streamed body fails its check, without reading the rest. The new
  `ChunkedOverLimit` case checks that no more than the limit reaches the origin.

### Changes in v6.0.0

A major release. v6.0.0 adds the edge features most gateways ship with (header rules, per-client rate
limiting, trusted proxies, configurable CORS, built-in API key and JWT authentication, IP filtering,
WebSockets, host routing, maintenance mode, response caching), makes session affinity stable, and moves to .NET 10. Every
policy is documented field by field in the new [POLICIES.md](docs/POLICIES.md). Read
[Breaking changes](#breaking-changes-in-v600) before upgrading.

#### Platform and dependencies

- **Breaking:** Switchboard now targets **.NET 10.0 only**. The net8.0 target has been removed from every
  project, and the NuGet package (`SwitchboardApplicationProxy`) ships net10.0 assemblies only
- Library dependencies: Microsoft.Data.SqlClient 7.1.1 -> 8.0.0, Microsoft.Data.Sqlite 10.0.12 -> 11.0.0,
  MySqlConnector 2.6.2 -> 3.0.0, Npgsql 10.0.3 -> 11.0.0, OpenTelemetry and
  OpenTelemetry.Exporter.OpenTelemetryProtocol 1.19.1 -> 1.21.0, RestWrapper 3.3.1 -> 3.3.3, SyslogLogging
  2.3.1 -> 2.4.2, Watson 7.2.2 -> 8.0.1
- Watson 8.0.1 sends the certificate chain in the TLS handshake (TCP and QUIC). A `PfxCertificateFile` that
  holds the intermediates (a full-chain PFX) now serves them automatically, with no configuration change, so
  clients that do not already have the intermediate can validate the listener's certificate. Before, only the
  leaf certificate was sent unless the operating system happened to find the intermediates
- Watson 8.0.0 dispatches HTTP/2 and HTTP/3 requests as soon as their headers arrive
  (`Webserver.Protocols.StreamRequestBodies`, which Switchboard always turns on). gRPC request bodies are relayed
  as they arrive; every other HTTP/2 and HTTP/3 request body is read in full before any policy runs, as before.
  Watson 8 also drops its request-only and `Cache-Control: no-cache` default response headers; Switchboard
  still removes them from `Webserver.Headers.DefaultHeaders` in settings files written by earlier versions
- New dependency: Microsoft.IdentityModel.JsonWebTokens 8.25.0, for JWT validation
- New dependency: StackExchange.Redis 3.5.0, for the Redis response cache store
- The Docker image installs libmsquic from Microsoft's package repository, so HTTP/3 works to clients and to
  origins
- The Microsoft.Data.SqlClient update removes the vulnerable `System.Security.Cryptography.Pkcs` transitive
  dependency (GHSA-846f-f764-76mx, high; GHSA-2fmv-rv2c-59x7, moderate)
- Test dependencies: Touchstone 0.2.0 -> 1.1.0 (the xUnit host moves from the deprecated
  `Touchstone.XunitAdapter` to `Touchstone.Xunit2Adapter`), Microsoft.NET.Test.Sdk 18.10.1 -> 18.12.0,
  coverlet.collector 10.1.0 -> 10.1.1, xunit.runner.visualstudio 4.0.0 -> 4.0.2, NUnit3TestAdapter
  6.3.0 -> 6.4.0
- The console test runner (`Test.Automated`) now accepts every Touchstone console option (`--results`,
  `--html`, `--suite`, `--tag`, `--stop-on-failure`, ...) in addition to `--unit`
- Docker images, compose files, the dashboard, and the Postman collection are versioned `v6.0.0`

#### Routing

- **Host-based routing.** Endpoint `Hosts` lists exact names or `*.example.com` wildcards (empty means any
  host). Endpoints are tried in tiers (exact host, wildcard host, any host), so one Switchboard can front
  several domains. The host honors a trusted `X-Forwarded-Host`
- **Header, query, and cookie route predicates.** Endpoint `MatchConditions` require a request header, query
  parameter, or cookie to be present, absent, equal, prefixed, suffixed, contained, in a list, or matching a
  regex. Within a host tier, endpoints with conditions are tried before endpoints without them
- **WebSocket proxying.** A `GET` with `Upgrade: websocket` that matches a route goes through the full
  pipeline (IP filter, maintenance, authentication, rate limit, origin selection with pinning and affinity)
  and is then tunneled to the origin with bidirectional relay. Connect failures are retried against another
  origin; `Timeouts.IdleTimeoutMs` closes idle tunnels. A non-`101` answer from the origin is relayed to the
  client, including chunked and close-delimited bodies. HTTP/1.1 only (an upgrade over HTTP/2 gets `400`)

#### Load balancing and resilience

- **Stable affinity hashing.** Sticky sessions now use weighted rendezvous hashing instead of cumulative weight
  ranges, so ejecting, draining, adding, or ramping one origin moves only that origin's clients (previously a
  single health flap remapped about half of all sessions). Results stay identical across instances and
  restarts
- **Affinity key sources.** With `StickySessionEnabled`, `Affinity.KeySource` takes the sticky key from the
  client IP, a header, cookie, query parameter, route parameter, or the authenticated identity. Unset keeps the
  v5 behavior (`StickySessionHeader`, else client IP)
- **Signed affinity cookies.** `Affinity.Cookie` issues an HMAC-SHA256 signed cookie (default `sb-affinity`)
  naming the origin that served the client, bound to the endpoint, with configurable TTL, path, `Secure`,
  `HttpOnly`, and `SameSite` (`Secure` is added automatically on HTTPS requests and with `SameSite=None`). It
  works with or without `StickySessionEnabled`. The global `AffinityCookieSecret` lets every instance honor
  the same cookies
- **Pinning rules.** Endpoint `PinningRules` map key values (tenants, users, devices) to a specific origin,
  evaluated before every other selection step, with a `Pool` or `Reject` (`503`) fallback when the origin is
  unavailable. The selection pipeline is now: pinning, canary, availability, priority tier, affinity
  cookie, sticky (rendezvous) hash, load-balancing mode
- **Retry refinements.** `RetryPolicy` adds a retryable status list (`RetryOnStatusCodes`), exponential
  backoff with equal jitter, a per-endpoint retry budget (a percentage of recent requests plus a minimum), and
  honors an upstream `Retry-After` up to `MaxRetryAfterMs` (a longer one forwards the response instead of
  retrying)
- **Granular timeouts.** `Timeouts` sets separate connect, response-headers, and streaming idle timeouts. A
  connect or response-headers timeout on the last attempt returns `504 GatewayTimeout` (previously `502`);
  an idle timeout aborts the stream
- **Connection pooling and DNS re-resolution.** Each origin uses a pooled keep-alive `SocketsHttpHandler`.
  Origin `Connection.DnsRefreshSeconds` (default 300) recycles pooled connections so a hostname that moves is
  re-resolved without a restart; `IdleConnectionSeconds` and `MaxConnections` are also configurable
- **Origin HTTP version.** Origin `Connection.Protocol` picks the HTTP version used to reach the origin:
  `Http11` (default), `Http2` (ALPN over https, prior-knowledge h2c over http), `Http3` (https only; needs QUIC
  on the host), or `MatchClient`. `ProtocolFallback` (default true) allows a lower version when the origin does
  not negotiate the chosen one. Health checks use the same version, and `switchboard_origin_requests_total`
  gains a `protocol` label. HTTP/2 over TLS and HTTP/3 to origins are covered by tests (HTTP/3 on Linux with
  libmsquic)
- **Origin TLS.** Origin `Connection.Tls` sets how Switchboard connects to an https origin, for proxied
  requests, WebSocket tunnels, and health checks: `ValidateCertificate` (default true; false accepts any
  certificate, for development), `TrustedCaCertificateFile` (a PEM file of CAs trusted for this origin in
  addition to the system's roots), `ServerName` (the SNI name and the name checked in the certificate, also
  sent as `Host`), and `ClientCertificateFile` with `ClientKeyFile` (a PEM or PKCS#12 client certificate for
  mutual TLS to the origin). Saving an https origin checks that its files can be read
- **POST and PATCH fail over when the origin never got them.** When the connection to an origin is refused, DNS
  or the TLS handshake fails, or the connect timeout fires, before any request body was sent, a
  non-idempotent request is retried on the next origin (within `MaxRetries`). A POST that may have reached the
  origin is still never re-sent, and a response to a POST is always relayed
- **gRPC proxying.** With HTTP/2 on the listener and `Connection.Protocol: Http2`
  on the origin, gRPC calls are proxied: replies stream as they arrive, origin trailers (`grpc-status`,
  `grpc-message`, custom trailers) and Trailers-Only responses are relayed, and `TE: trailers` reaches the origin.
  Errors Switchboard generates on a gRPC call are sent as `grpc-status` (401 → `UNAUTHENTICATED`, 429/502/503/504
  → `UNAVAILABLE`, and so on) instead of HTTP statuses gRPC clients cannot read. gRPC responses are never
  compressed. Unary, server-streaming, client-streaming, and bidirectional calls are supported: request
  messages reach the origin as the client sends them
- **`MaxRequestBodySize` for streamed bodies.** An endpoint's limit now also applies to bodies with no
  declared length (HTTP/1.1 chunked uploads and gRPC calls): the bytes are counted as they stream, and the
  request is stopped with `413` (`RESOURCE_EXHAUSTED` on gRPC) when they pass the limit, before the excess
  reaches the origin
- **Mapping fields in `sb.json`.** An endpoint's `OriginServers` entries can be objects with `Identifier`,
  `Weight`, `Priority`, `CanaryHeader`, and `CanaryValue`, so a primary/standby pair can be configured from
  the settings file (`{ "Identifier": "standby", "Priority": 1 }`). Plain identifier strings still work
- **Health check enhancements.** Origin `HealthCheckRules` adds expected status codes and ranges
  (`200-299,301`, which also disables redirect following), a response body match, custom probe headers, a
  `Host` override, a separate probe port, and a probe timeout

#### Security and traffic policy

- **Header rules.** Endpoint `HeaderRules` add, set, or remove request and response headers, with template
  variables such as `{client_ip}`, `{request_id}`, `{identity}`, `{route:name}`, and `{header:Name}`. Blocked
  headers win, and hop-by-hop headers cannot be targeted. Response rules also apply to responses Switchboard
  generates and can remove `x-sb-origin-id`
- **Per-client rate limiting.** Endpoint `RateLimit` is a token bucket keyed by client IP, header, cookie,
  query parameter, route parameter, authenticated identity, or one global key, with `Burst`. A rejected
  request gets `429` with `Retry-After`; responses carry `RateLimit-Limit`, `RateLimit-Remaining`, and
  `RateLimit-Reset`. The per-origin concurrency limit is unchanged
- **Trusted proxies and forwarded headers.** Global `Forwarding` resolves the real client IP, scheme, host,
  and port from `X-Forwarded-*` or RFC 7239 `Forwarded`, only for peers in `TrustedProxies`, walking the
  chain from the right so clients cannot spoof it. Switchboard now sends `X-Forwarded-Proto`, `-Host`, and
  `-Port` upstream as well as `X-Forwarded-For`. The resolved IP is used by sticky sessions, rate limiting,
  IP filtering, request history, and logs
- **Configurable CORS.** Global `Cors` plus a per-endpoint override: allowed origins (including
  `https://*.example.com`), methods, headers, exposed headers, credentials, and max-age. Preflights are
  answered from the policy; actual responses get `Access-Control-Allow-Origin` and `Vary: Origin` for
  permitted origins
- **Built-in API key authentication.** `Authentication.ApiKey` validates keys from a header (or query
  parameter) against keys declared in configuration (plaintext or SHA-256) and, optionally, credentials in
  the credential store scoped to the endpoint with the new `Credential.ApiKeyEndpoints`. The key is stripped
  before forwarding by default. Credentials with `ApiKeyEndpoints` are gateway-only (the management API
  rejects them with `401`), and credential changes made through the management API clear the gateway's
  credential cache immediately
- **JWT validation.** `Authentication.Jwt` validates bearer tokens signed with an HMAC secret or keys from a
  JWKS URL (cached, refreshed on unknown `kid`), checks issuer, audience, lifetime with clock skew, required
  claims, and allowed algorithms (`none` is never accepted), and forwards chosen claims as headers. Failures
  return `401` with `WWW-Authenticate`; expired tokens return `TokenExpired`. `InvokeCallback` chains the
  `AuthenticateAndAuthorize` callback after built-in authentication
- `AuthContext` gains `Identity`, `Method`, and `Claims`; the identity feeds `AuthIdentity` key sources and
  the `{identity}` template variable
- **IP allow and deny lists.** Endpoint `IpFilter` allows or denies IPv4 and IPv6 CIDRs, evaluated against
  the resolved client IP; rejected clients get `403 Forbidden`
- **Custom error responses.** Global `ErrorResponses` replaces the body of any response Switchboard
  generates (400, 401, 403, 413, 429, 502, 503, 504, 505) per status code, with template variables and JSON
  escaping. Origin responses are never altered
- **Maintenance mode.** Endpoint `Maintenance` answers every request with a configurable status (default
  `503`), optional templated body, and `Retry-After`, without contacting origins. Without a body, the
  standard JSON error is sent with the configured status. CORS preflights still work
- **HTTP/2, HTTP/3, and mTLS on the listener.** Watson's `Webserver.Protocols`, `Webserver.AltSvc`, and
  `Webserver.Ssl.MutuallyAuthenticate` settings are now documented (README and POLICIES.md); they already
  passed through `sb.json`. HTTP/2 is verified by tests over TLS and as h2c (`EnableHttp2Cleartext`). HTTP/3
  requires QUIC (libmsquic, now in the Docker image) and is covered by tests on Linux. With mTLS, client certificates must chain to a CA
  trusted by the host operating system: Watson 8.0.1 installs no custom validation callback, and
  `AcceptInvalidAcertificates` does not make self-signed client certificates work

- **Response compression.** Endpoint `Compression` compresses proxied responses with Brotli, gzip, or
  deflate, negotiated from `Accept-Encoding` (q-values, `*`, ties by the endpoint's preference order). Off by
  default. Content types (wildcards and `+json`-style suffixes), a minimum size, and a level are configurable;
  chunked responses are compressed as a stream flushed after every chunk, and server-sent events, ranges,
  `HEAD`, `204`/`304`, `no-transform`, and responses the origin already encoded pass through unchanged.
  Compressed responses get `Vary: Accept-Encoding` and a weak `ETag`. New counters
  `switchboard_compressed_responses_total`, `switchboard_compression_bytes_total` (original and compressed),
  and `switchboard_compression_skipped_total` (by reason). Optional request body decompression
  (`Compression.DecompressRequests`, off by default): gzip, br, and deflate bodies, buffered or chunked, are
  decoded before forwarding and sent without `Content-Encoding`; other encodings pass through unchanged. The
  decoded size is limited by `MaxRequestBodySize` and `MaxDecompressedRequestBytes` (100 MiB by default), with
  `413` past it, so compression bombs never reach the origin; undecodable bodies get `400`
  (`bad_content_encoding`); gRPC is never touched. New counter `switchboard_decompressed_requests_total`.
- **Response caching.** Endpoint `Cache` stores origin responses and serves later requests from the store,
  following RFC 9111 as a shared cache. Off by default. What is stored and for how long comes from the
  origin's `Cache-Control`, `Expires`, `ETag`, `Last-Modified`, and `Vary`; the endpoint adds a default
  lifetime, extra vary headers, a size limit, and an opt-in for authenticated requests. Stale entries with a
  validator are revalidated with a conditional request and refreshed on `304`; the client's own `If-None-Match`
  and `If-Modified-Since` are answered by the gateway. Concurrent misses for one URL send one request to the
  origin. A successful `POST`, `PUT`, `PATCH`, or `DELETE` deletes the URL's entries. `no-store`, `private`,
  `Set-Cookie`, `Vary: *`, streamed responses, and authenticated requests (`Authorization` or a valid API key) without `public` are never stored. Request
  `no-cache`, `max-age`, and `only-if-cached` (`504` when nothing is cached) are honored. Entries hold the
  origin's body and are compressed on the way out, so one entry serves every `Accept-Encoding`. Responses
  carry `X-Cache` (`HIT`, `MISS`, `REVALIDATED`, `STALE`, `BYPASS`) and `Age` on hits. `StaleWhileRevalidateSeconds`
  and `StaleIfErrorSeconds` (and the origin's `stale-while-revalidate` and `stale-if-error`, RFC 5861) serve
  an expired entry at once while one request refreshes it, or instead of an error when the origin fails. The store is global
  `ResponseCache`: in memory (LRU with a size cap, the default), a [PepperX](https://github.com/jchristn/PepperX)
  node (Durable or Memory mode), or a Redis server, the last two shared by every instance and kept across
  Switchboard restarts. An unreachable store is treated as an empty cache. See [CACHING.md](docs/CACHING.md)
- **Redis response cache store.** `ResponseCache.Store: "Redis"` keeps entries on a Redis server, or on any
  server that speaks the Redis protocol, including PepperX's RESP port (`Redis.Endpoint`, `Password`,
  `Database`, `KeyPrefix`, `TimeoutMs`). Entries are written with `SET ... PX`; purges `SCAN` each primary for
  the key prefix (glob characters in URLs escaped) and delete what they find. The connection opens on first use,
  reconnects in the background, and fails commands at once while disconnected, so a down Redis never holds a
  request up. `GET /settings` masks `Redis.Password`. Tested against Redis 8.12.1 and PepperX v0.2.0 over RESP
- **Automatic TLS (ACME).** The new `Acme` settings block obtains the listener certificate from Let's Encrypt
  (or any ACME service: `DirectoryUrl`, with external account binding for ZeroSSL and Google Trust Services)
  using HTTP-01, and renews it before it expires (`RenewBeforeDays`, default 30). Certificates cover
  `HostNames` plus the exact host names endpoints route on (`IncludeEndpointHosts`), are reissued when those
  change, and are swapped into the running listener without a restart. A plain-HTTP listener on
  `HttpChallengePort` (default 80) answers challenges and redirects everything else to HTTPS (to
  `HttpsRedirectPort` when the public port differs from the listener's). Until the first
  certificate arrives a temporary self-signed certificate is served; a failed renewal keeps the current
  certificate and retries. The certificate is served with the intermediates from the ACME service's chain. The
  ACME account key and the certificate are stored encrypted in the database, so instances sharing a database
  share one certificate. Off by default; restart required

#### Management API, persistence, and telemetry

- Endpoint and origin create and update return `400` with every problem listed when a policy is invalid
  (bad CIDR, unknown template variable, invalid regex, `*` origin with credentials, short API key, missing
  JWT key, pinning to an unbound origin, and so on). `PUT /settings` validates `Forwarding`, `Cors`, and
  `ErrorResponses` the same way and hot-applies them, along with `AffinityCookieSecret`
- `GET /settings` masks `AffinityCookieSecret` as `********`; sending the mask back keeps the stored value
- `POST /config/validate` reports policy problems as `InvalidEndpointPolicy` and `InvalidOriginPolicy`
- Response cache routes: `GET /cache` (store, size, and hit, miss, revalidation, bypass, and store counts)
  and `POST /cache/purge` (one path, a path prefix, one endpoint, or everything; read-only credentials get
  `403`). `PUT /settings` saves `ResponseCache`, applied at the next restart
- Automatic TLS routes: `GET /acme` (certificate, names, renewal times, last error, counts) and
  `POST /acme/renew` (renew now; `409` when off, `502` with the reason when the order fails, `403` for
  read-only credentials). `GET /settings` masks `Acme.ExternalAccountHmacKey`. New `acme_records` table on
  SQLite and PostgreSQL. New metrics `switchboard_acme_renewals_total{result}` and
  `switchboard_acme_certificate_expiry_seconds`
- **Liveness route `GET`/`HEAD /_sb/health`** on the gateway listener. Switchboard answers it itself (`200`,
  `OK`) whatever `Management.Enable` is, without credentials, and never sends it to an origin, so a catch-all
  route does not turn health checks into origin traffic. It takes precedence over a management API based at
  `/_sb`
- The Docker image's health check follows the configured port and TLS. At startup Switchboard writes its
  liveness URL (`http` or `https`, `Webserver.Port`, `/_sb/health`) to the file named by
  `SWITCHBOARD_HEALTHCHECK_FILE`, which the image sets, and the `HEALTHCHECK` probes that URL. It used to probe
  `http://localhost:8000/_sb/v1.0/health`, which failed with another port, with `Management.Enable: false`, or
  with management authentication on (that route requires credentials), so working containers showed as
  `unhealthy`. The compose files use the same check (they probed `/`, which a catch-all endpoint proxies)
- The OpenAPI document describes every policy schema
- Database: new `policies_json` columns on `api_endpoints` and `origin_servers` and `api_key_endpoints` on
  `credentials`, added by idempotent startup migrations on SQLite and PostgreSQL.
  `sb.json` import carries policies into the database
- New metrics: `switchboard_rate_limited_total`, `switchboard_retry_budget_exhausted_total`,
  `switchboard_auth_failures_total` (by method), `switchboard_timeouts_total` (by phase),
  `switchboard_pinned_requests_total`, `switchboard_websocket_connections_total`,
  `switchboard_websocket_connections_active`, `switchboard_websocket_bytes_total` (by direction),
  `switchboard_cache_requests_total` (by result), `switchboard_cache_bytes_served_total`,
  `switchboard_cache_stores_total`, `switchboard_cache_not_stored_total` (by reason), and
  `switchboard_cache_purged_total` (by reason)
- Grafana: new **Switchboard / Response Cache** dashboard (hit ratio, results, stores and the reasons
  responses were not stored, bytes served from the cache, purges and invalidations, and purge and store log
  events). New **Switchboard / Policies & Security** dashboard (rate limiting, built-in auth, IP filtering,
  maintenance and `503`, CORS preflights). Load Balancing & Resilience adds retry-budget, timeout-by-phase,
  and pinning rows; Traffic & Endpoints adds a WebSockets row; Gateway & HTTP adds `403`/`500`/`503`/`504`
  rejection stats and an Automatic TLS (ACME) row (time to certificate expiry, certificates obtained, failed
  attempts); Overview adds a policies-and-resilience row; Traces & Logs adds log-derived policy
  events, top rate-limited keys, auth failure reasons, and health-check failure reasons. Every panel has a
  hover description
- Docker: `compose.acme.yaml`, layered onto `compose.yaml`, runs Pebble and Switchboard with `sb.acme.json`
  so automatic TLS can be tried end to end locally
- Docker: a compose file per shared response cache store, each the full stack plus the store with
  Switchboard pointed at it (settings in `Docker/cache/<name>/`): `compose.redis.yaml` (Redis 8.12.1, 512 MB,
  `allkeys-lru`, no persistence), `compose.pepperx-ram.yaml` (PepperX v0.2.0 in Memory mode, 512 MiB,
  `allkeys-lru`), `compose.pepperx-disk.yaml` (PepperX v0.2.0 in Durable mode with its PostgreSQL), and
  `compose.pepperx-ram-resp.yaml` and `compose.pepperx-disk-resp.yaml` (the same PepperX modes through the
  `Redis` store). Store ports are published on `127.0.0.1` only. Grafana's PepperX dashboards are the v0.2.0
  set, including **PepperX - Memory** and **PepperX - Data Types**. PepperX sends its metrics, traces, and logs to the same OpenTelemetry
  Collector, and Grafana provisions PepperX's own dashboards in a **PepperX** folder. The collector now also
  forwards logs received over OTLP to Loki (Switchboard's own logs still come from its log files, and the
  OTLP copy is dropped so each line is stored once)
- Docs: new [CACHING.md](docs/CACHING.md), covering response caching end to end: the policy, what is stored, the
  memory, PepperX (Durable and Memory mode), and Redis stores, eviction settings, failures, several instances,
  the management API, metrics, compose files, and troubleshooting
- Docs: new [POLICIES.md](docs/POLICIES.md); README, REST_API.md, LOAD_BALANCING.md, the Docker Hub README, the
  Docker `sb*.json` files, and the Postman collection cover the new settings. The README's "What It Doesn't
  Do" list is accurate again

#### Passwords, sign-in, and token reveal

- **Password sign-in.** Users can have a password and sign in with `POST /login` (username or email address).
  The response's `Token` is an opaque session token used as `Authorization: Bearer`, like the admin token
  and credentials. `POST /logout` ends it. A wrong username, a wrong password, and a user without a password
  all get the same `401`; an inactive user with the right password gets `403`
- **Default administrator password.** The administrator created on first startup (`admin`,
  `admin@switchboard`) now has the password `password`, so the dashboard's email sign-in works out of the
  box alongside the `sbadmin` token. The server logs a warning at startup while `admin` still has it.
  Signing in with it returns `UsingDefaultPassword: true`, and the dashboard suggests a new password with a
  **Skip for now** option; nothing is blocked.
  Existing databases are not changed. The Postman collection has `accessToken`, `email`, and `password`
  variables; **Login** saves the session in `sessionToken`
- **Dashboard sign-in by email and password.** The sign-in page opens on **Email & password** (email address
  or username). **Access token** remains one click away for the admin token and credential tokens, and the
  page remembers which method was used last
- **Passwords.** Administrators set a password with `PUT /users/{guid}/password` or issue a random
  16-character temporary one with `POST /users/{guid}/password/reset`. Users change their own with
  `PUT /me/password`. Passwords are 8 to 256 characters, stored as salted PBKDF2-HMAC-SHA256 hashes (210,000
  iterations, 16-byte salt), verified in constant time, and never logged or returned. `UserMaster` gains
  `HasPassword`, `MustChangePassword`, and `PasswordChangedUtc`; user create and update ignore password fields
- **Password change required.** While `MustChangePassword` is set (after a reset, or when an administrator
  asks for it), a session can only call `GET /me`, `PUT /me/password`, and `POST /logout`; everything else
  returns `403 PasswordChangeRequired`
- **Sessions** live in memory (SHA-256 of the token only), last `Management.SessionLifetimeMinutes` (default
  480, 5 to 10080), carry the user's `IsAdmin`, and end on logout, expiry, password set or reset, password
  change (other sessions), and user deactivation or deletion. They do not survive a restart
- **Sign-in throttling.** 10 failed attempts within 5 minutes per client address or per username return
  `429` with `Retry-After`. Unknown users cost the same work as real ones. New metric
  `switchboard_management_logins_total` by `result` (`success`, `failure`, `inactive`, `throttled`,
  `bad_request`)
- **Token reveal.** Credential tokens are now stored encrypted at rest (AES-256-GCM, a random nonce per
  token, bound to the credential) on create and regenerate, and `POST /credentials/{guid}/reveal` returns
  one to an administrator. Every reveal is logged with who revealed which credential; the token is never
  logged. Credentials created
  before v6.0.0 return `409` until they are regenerated
- **Encryption key.** New `Management.SecretEncryptionKey` (base64, 32 bytes; masked; restart required).
  When it is not set, Switchboard generates one at startup and writes it into `sb.json`. The Docker demo
  settings ship the all-zero placeholder `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=`; change it outside a
  local demo. The server logs a warning while the placeholder is in use
- **Administrator-only routes.** Setting and resetting passwords and revealing tokens require the admin
  token, or a session or non-read-only credential of a user with `IsAdmin`
- `GET /me` adds `authMethod` (`AdminToken`, `Credential`, `Session`), `mustChangePassword`,
  `sessionExpiresUtc`, and `hasPassword`. The admin token is compared in constant time
- **Secrets stay out of logs and history.** Request history stores credential headers (`Authorization`,
  `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, and the endpoint's API-key header) and the
  endpoint's API-key query parameter as `[redacted]`. The same applies to `LogRequestFull` and origin
  `LogRequest` log lines, and a rate-limit log line shows a `sha256:` fingerprint instead of a header,
  cookie, query, or identity key. The dashboard's API Explorer removes passwords, tokens, and keys from the
  requests it remembers in browser storage
- `PUT /credentials/{guid}` without a `BearerToken` keeps the stored token; it used to clear the stored
  token hash, which stopped the credential from authenticating
- Database: new `password_hash`, `must_change_password`, and `password_changed_utc` columns on
  `user_master` and `bearer_token_encrypted` on `credentials`, added by idempotent startup migrations on all
  four databases

#### Dashboard

- **Policy editors.** Endpoint and origin modals edit every v6 policy (hosts, match conditions, header rules,
  rate limit, CORS, affinity, API key and JWT auth, IP filter, maintenance, retry policy, timeouts, pinning
  rules, response compression, response caching, health check rules, connection settings), and Settings edits `Forwarding`, `Cors`, `ErrorResponses`,
  `AffinityCookieSecret`, and the response cache store. Tables show policy badges. Credentials take API key endpoints
- **Response cache.** Settings shows the running cache's statistics (store, keys, size, hit ratio, hits, misses,
  revalidations, bypasses, stores, and which endpoints cache) and purges everything, one endpoint, one path, or a
  path prefix after confirmation; read-only users see the statistics only
- **Complete endpoint and origin forms.** The modals now expose every editable property, including the
  request logging and capture settings that were previously only reachable through the API, with validation
  against the server's ranges and defaults that match the server's
- **Tooltips everywhere.** Every column header, label, input, button, link, menu item, badge, chart, and chart
  bar has a hover tooltip explaining what it is, its units and defaults, and the consequence of changing it
- **Specific login errors.** Login distinguishes an unreachable server (or CORS), a malformed URL, mixed
  content, a timeout, an invalid token, a forbidden or gateway-only credential, a missing management API, a
  non-Switchboard server, rate limiting, and server errors, and shows the server's own reason
- **Languages.** The dashboard ships in English, Spanish, Portuguese, French, Italian, German, Mandarin
  Chinese, Arabic, Russian, Malay, Hindi, and Japanese, plus Cantonese and Persian, with script-aware fonts
  and right-to-left layout for Arabic and Persian
- **Layout and theme.** The request activity (Overview) and request history charts are twice as tall, the
  server URL sits beside the navigation toggle, Settings is one scrolling page without collapsible sections,
  the empty Attention card is centered, and the dark theme uses calmer, higher-contrast pill colors with a
  distinct muted hue per HTTP method
- **API Explorer.** Fixed "Could not load the OpenAPI specification": the management `/openapi.json` and
  `/swagger` routes now keep their permissive CORS headers when the gateway OpenAPI document is disabled
  (the Docker default). Spec errors now say whether the cause was the network, authentication, a missing
  document, or an invalid document

#### Fixes

- Origin content headers are relayed. `Content-Encoding`, `Content-Range`, `Content-Disposition`,
  `Content-Language`, `Last-Modified`, and `Expires` were dropped from proxied responses, so a body the origin
  had gzipped reached the client without `Content-Encoding`, and the `Content-Type` lost its parameters (such
  as `charset`). They now pass through as the origin sent them
- Streaming responses are relayed immediately and unchanged. Server-sent events and chunked bodies were held
  one event or chunk behind (each was sent only when the next one arrived, so a stream that paused, such as an
  LLM between tokens, appeared stalled), the response announced `Transfer-Encoding: chunked` without chunk
  framing (strict clients such as `curl` failed with error 18 and lost the first event), and a newline was
  appended to every chunk, corrupting binary payloads. Origins are now called with `HttpClient` directly and
  each read is relayed as soon as it completes, byte for byte, with correct chunk framing. SSE `id:`,
  `event:`, `retry:`, multi-line `data:`, and comment lines arrive exactly as sent
- A client that disconnects now cancels the origin request. When a client closed its connection partway
  through a streamed (SSE or chunked) response, Switchboard kept reading the origin's stream to its end, so an
  LLM kept generating to its token limit and the origin's concurrency slot stayed held. A failed write to the
  client, or the web server's disconnect signal (checked every 50 ms on HTTP/1.1; a stream reset on HTTP/2),
  now cancels the origin request and closes its connection, so the origin's next write fails (about 200 ms with
  events 100 ms apart). The same applies while waiting for the origin's response headers (the origin's
  connection closes within about 50 ms) or for a slot under `MaxParallelRequests`. A disconnect is not retried
  or failed over, and does not count against the origin's health. Origin connections are no longer drained
  when a response is abandoned (`MaxResponseDrainSize = 0`)
- Console logging works in containers. With `ConsoleLogging: true`, log lines went only to the log file
  under Docker, Kubernetes, systemd, or any redirected stdout (`docker logs` showed just the startup banner),
  because the logging library left the console off when it found no interactive terminal. Switchboard now
  skips that check (`DetectConsole = false`), at startup and when logging settings are applied through the
  management API
- Streamed responses to HTTP/2 clients are well-formed. The web server announced `content-length: 0` on a
  chunked HTTP/2 response and then sent the body, which strict clients (`curl`, nghttp2, browsers) reject as a
  framing error. Fixed in Watson 8.0.0: streamed responses (SSE, chunked, gRPC) to HTTP/2 clients carry no
  `Content-Length`
- Request-only headers no longer appear on responses. Watson's default `Accept`, `Accept-Language`,
  `Accept-Charset`, and `Host` headers were added to every response, proxied or generated
- Proxied responses no longer gain `Cache-Control: no-cache`. Watson's default made every origin response
  without its own `Cache-Control` uncacheable for browsers and CDNs. The stock default is now removed (a value
  configured on purpose in `Webserver.Headers.DefaultHeaders` stays); management API, OpenAPI, and Swagger
  responses still send `no-cache`
- Origin header values are relayed raw. A value containing spaces, such as `Server: BaseHTTP Python/3.15.2`,
  was split into two headers

- The endpoint `AuthContextHeader` setting is now honored (the gateway always used `x-sb-auth-context`).
  When `IncludeAuthContextHeader` is on, a client-supplied copy of that header is never forwarded to the
  origin, so it cannot be spoofed on routes without authentication
- The management OpenAPI document and Swagger UI are also served under the management base path
  (`/_sb/v1.0/openapi.json` and `/_sb/v1.0/swagger`). The root `/openapi.json` and `/swagger` copies are only
  registered when the gateway OpenAPI document or Swagger UI doesn't use those paths, so enabling the gateway
  document no longer hides the management one. The dashboard API Explorer loads the base-path document
- Management API `401` responses now say why: no `Authorization` header, a non-Bearer scheme, an empty or
  unrecognized token, an inactive user, or a gateway-only credential
- URL rewrite `SortOrder` is now persisted. A `url_rewrites.sort_order` column is added automatically on
  startup in all four databases (existing rewrites read as 0). Rewrites are evaluated by `SortOrder` (lower
  first), with ties in creation order, and settings import records each rule's position in `sb.json`
- SQLite explicitly enables foreign keys on its connection, so deleting an endpoint, origin, or user always
  removes its routes, mappings, rewrites, or credentials. Child rows orphaned by earlier versions or outside
  edits are removed at startup and logged
- Creating a route, rewrite, or mapping for an endpoint or origin that doesn't exist, or a credential for a
  user that doesn't exist, now returns `400` naming the missing parent instead of storing an orphan
- Creating a route, rewrite, mapping, or blocked header on SQLite now returns the generated `Id` instead of 0
- Creating a route or mapping through the API no longer requires `EndpointGUID`/`OriginGUID`: they are derived
  from the identifiers, as rewrites already did (previously a body without them returned `500`)
- Blocked headers listed in `sb.json` are imported into the database at startup even when the file defines no
  endpoints or origins, so the Blocked Headers page and `GET /headers` show every header the gateway enforces
- Client lookups by endpoint or origin GUID (routes, mappings, rewrites, and request history, including the
  management API's history filters by endpoint or origin GUID) now work; they compared against GUIDs that
  were never stored and always came back empty
- Origin `LogRequest` and `LogResponse` now take effect. At Debug level they log each proxied request (method,
  URL, endpoint, request ID, client, attempt) and each origin response (status, duration, size). Configuration
  reload no longer ignores changes to origin and endpoint log and capture flags, and settings import keeps the
  origin log flags
- Metrics: `switchboard_gateway_rejections_total` gains `policy` and `endpoint` labels;
  `switchboard_auth_failures_total` gains `scheme` and `reason` (`scheme` is preferred; `method` is kept for
  compatibility); `switchboard_rate_limited_total` gains `key_source`; `switchboard_origin_health_checks_total`
  gains a failure `reason` (every failed probe also logs its reason at Debug);
  `switchboard_websocket_connections_total` gains `result`; `switchboard_websocket_connections_active` gains
  `origin`; WebSocket bytes are counted as they flow
- New metrics: `switchboard_websocket_tunnel_duration_seconds`, `switchboard_maintenance_responses_total`,
  `switchboard_cors_preflights_total`, `switchboard_cors_rejections_total`, `switchboard_affinity_cookie_total`,
  `switchboard_rendezvous_selections_total`, `switchboard_route_no_match_total`,
  `switchboard_untrusted_forwarded_headers_total`, `switchboard_retry_after_honored_total`, and
  `switchboard_retry_delay_seconds`
- Traces: proxy spans carry the attempt number, retry count, auth scheme, pinning rule, timeout phase, and
  rate-limit key source. Requests the gateway rejects itself get a `reject {endpoint}` span
- Grafana dashboards use the new labels and metrics in place of log-derived panels

#### Enumeration (breaking)

- **Every collection is paged.** `GET /origins`, `/origins/health`, `/endpoints`, `/routes`, `/mappings`,
  `/rewrites`, `/headers`, `/users`, `/credentials`, and `/history` return an `EnumerationResult` envelope
  (`Success`, `MaxResults`, `Skip`, `ContinuationToken`, `EndOfResults`, `TotalRecords`, `RecordsRemaining`,
  `TotalMs`, `Objects`) instead of a bare array. Each also accepts the same query as a JSON body at
  `POST .../enumerate`
- **One set of parameters everywhere.** `maxResults` (default 100, clamped to 1-1000), `skip`,
  `continuationToken`, `ordering` (`CreatedAscending`, `CreatedDescending` (default), `NameAscending`,
  `NameDescending`), `createdAfterUtc`, `createdBeforeUtc`, and `search`, plus typed filters: `endpoint` and
  `method` (routes, rewrites), `endpoint` and `origin` (mappings), `active` (users), `user` and `active`
  (credentials), and `endpoint`, `origin`, `endpointGuid`, `originGuid`, `method`, `status`, and `success`
  (history). History `status` uses the dashboard's filter grammar (`200`, `403-429`, `4xx`, `>=200,<300`,
  `!404`). Ties always break on the primary key
- **Paging happens in the database** for SQLite and PostgreSQL, with parameterized
  `WHERE`, `ORDER BY`, `COUNT(*)`, and `LIMIT`/`OFFSET`. Continuation tokens
  are keyset positions, so pages stay correct while rows are added or removed. New indexes cover the
  creation-time and name sort columns
- **Malformed parameters return `400`** naming the parameter (non-numbers, unknown orderings, bad dates,
  GUIDs, or booleans, an invalid `status` filter, a malformed or stale continuation token, a malformed body)
- **Bounded single responses.** `GET /settings` no longer embeds `Endpoints`, `Origins`, or `BlockedHeaders`
  (read them from the collections; a `PUT /settings` without `BlockedHeaders` leaves that list unchanged).
  `GET /history/timeseries` returns `400` above 1000 buckets and aggregates page by page instead of loading
  the whole range
- **Embedded list maximums.** Endpoint `Hosts` (64), `MatchConditions` (64), `HeaderRules` (128),
  `PinningRules` (64, each with up to 256 values), `Authentication.ApiKey.Keys` (256), each JWT list (64),
  `RetryPolicy.RetryOnStatusCodes` (64), `IpFilter.Cidrs` (256), each CORS list (128), origin
  `HealthCheckRules.Headers` (64), credential `ApiKeyEndpoints` (256), and `Forwarding.TrustedProxies` (256)
  are validated; larger lists return `400`. Origin health keeps at most 200 check samples
- **.NET client.** The unbounded list methods (`GetAllAsync`, `GetRecentAsync`, `GetFailedRequestsAsync`,
  `GetByTimeRangeAsync`, `GetByEndpointGuidAsync`, `GetByOriginGuidAsync`, `GetActiveUsersAsync`,
  `GetAdminUsersAsync`, `GetByUserGuidAsync`, `GetActiveCredentialsAsync`, `GetOriginsForEndpointAsync`,
  `GetEndpointsForOriginAsync`) are replaced by `EnumerateAsync(query)` returning `EnumerationResult<T>`, with
  typed query classes (`RouteEnumerationQuery`, `MappingEnumerationQuery`, `RewriteEnumerationQuery`,
  `UserEnumerationQuery`, `CredentialEnumerationQuery`, `RequestHistoryEnumerationQuery`).
  `EnumerationPager.WalkAsync` visits a whole collection one page at a time. `IDatabaseDriver.SelectAllAsync`
  and the predicate `SelectAsync` are replaced by `EnumerateAsync` and `SelectFirstAsync`
- **Fix: concurrent database access.** Both drivers shared one connection without coordination. Under
  concurrent load, PostgreSQL failed with "A command is already in progress" and lost most request-history
  rows, and SQLite occasionally failed a management call. The PostgreSQL driver now uses a pooled
  `NpgsqlDataSource` (a pooled connection per command), and the SQLite driver runs one command at a time on
  its connection. Request-history capture also no longer uses the request's cancellation token, which
  abandoned PostgreSQL writes once the response was sent
- **Fix:** trimming request history to `MaxRecords` now deletes the oldest rows; it previously deleted by an
  `Id` that is not stored, so the trim removed nothing

#### Breaking changes in v6.0.0

- **List routes return an envelope.** Every collection route returns `EnumerationResult` (see
  [Enumeration](#enumeration-breaking)), not a bare array, and returns at most 1000 records per request
  (100 by default)
- **Removed list parameters and routes.** `take`, `count`, the history `start`/`end` parameters,
  `GET /history/recent`, and `GET /history/failed` are gone with no aliases. Use `maxResults`, `createdAfterUtc`/`createdBeforeUtc`, `ordering`, and `success=false`. The
  history `endpoint` and `origin` parameters are now identifiers; GUIDs go in `endpointGuid` and `originGuid`
- **`GET /settings` omits `Endpoints`, `Origins`, and `BlockedHeaders`**
- **Client list methods replaced by `EnumerateAsync`** (see [Enumeration](#enumeration-breaking))
- **SQLite and PostgreSQL only.** The MySQL and SQL Server drivers, their NuGet dependencies
  (`MySqlConnector`, `Microsoft.Data.SqlClient`), `DatabaseDriverFactory.CreateMysql`/`CreateSqlServer`,
  and the `compose.mysql.yaml`/`compose.sqlserver.yaml` Docker files are removed. `DatabaseTypeEnum` keeps
  `Sqlite` (0) and `Postgres` (2). A settings file that names `Mysql` or `SqlServer` stops the server at
  startup with a message saying so. Switchboard does not convert data between databases

- **No CORS headers by default.** Previously every gateway response carried `Access-Control-Allow-Origin: *`
  and every `OPTIONS` request got a permissive preflight. Now gateway routes get CORS headers only when a
  `Cors` policy is enabled. Browser apps that call Switchboard from another origin need
  `"Cors": { "Enabled": true, "AllowedOrigins": ["https://your.app"] }` (or `["*"]` to restore the old
  behavior). An `OPTIONS` request that matches an endpoint `OPTIONS` route is now proxied to the origin when
  CORS is disabled. The management API, `/openapi.json`, and `/swagger` keep permissive CORS
- **Sticky sessions remap once.** Rendezvous hashing assigns keys to origins differently from the v5 range
  mapping, so each sticky client may move to a different origin once after the upgrade. Afterwards
  assignments are more stable than before
- **Origin redirects are no longer followed, and the proxy no longer keeps cookies.** Requests now go through
  a pooled `SocketsHttpHandler` with automatic redirects and the cookie container off. A 3xx from an origin
  is returned to the client (which is what a reverse proxy should do), and origin `Set-Cookie` headers reach
  the client without being stored and replayed by Switchboard
- **`X-Forwarded-For` from untrusted clients is replaced, not appended.** Unless the peer is in
  `Forwarding.TrustedProxies`, `X-Forwarded-For` contains only the peer address, and client-supplied
  `X-Forwarded-Proto`, `-Host`, and `-Port` are replaced too. When a `Forwarding.SendXForwarded*` toggle is
  off, a client-supplied header of that name is stripped unless the peer is a trusted proxy (then it passes
  through unchanged). Put upstream proxies and load balancers in `TrustedProxies` to keep their chain
- **`Forwarded` is stripped from untrusted peers.** The RFC 7239 header is forwarded only when the peer is a
  trusted proxy
- **Hop-by-hop response headers are stripped.** `Connection`, `Keep-Alive`, `Proxy-Authenticate`,
  `Proxy-Connection`, `TE`, `Trailer`, and `Upgrade` from origins no longer reach the client
- **Timeouts return `504`.** An origin that times out on the last attempt now produces `504 GatewayTimeout`
  instead of `502 BadGateway`
- **.NET 10.0 only** (see above)

#### Upgrade notes

1. Install the .NET 10 runtime, or use the `v6.0.0` Docker images.
2. Start v6 against your existing database once; the schema migrations run automatically. Existing endpoints,
   origins, and credentials load with default (disabled) policies.
3. If browsers call gateway routes cross-origin, add a global or per-endpoint `Cors` policy.
4. If Switchboard runs behind a load balancer, CDN, or ingress, list its addresses in
   `Forwarding.TrustedProxies` so client IPs (and IP filters, rate limits, and sticky sessions keyed on
   them) reflect the real client.
5. If you enable affinity cookies and run more than one instance, set the same `AffinityCookieSecret` on
   every instance.
6. If an origin relied on Switchboard following its redirects, have the client follow them, or point the
   origin's `HealthCheckUrl` or route at the final location.
7. Review dashboards that alerted on `502` for slow origins; timeouts are now `504`.
8. Update management API clients for the [Enumeration](#enumeration-breaking) changes: read `Objects` from the
   list envelope and page with `maxResults` and `continuationToken`.
9. Existing credentials keep working for the management API. Credentials you give a non-empty
   `ApiKeyEndpoints` become gateway-only API keys and stop working for the management API; issue them
   under a dedicated user per partner or application.
9. On first start, Switchboard writes a generated `Management.SecretEncryptionKey` into `sb.json`. Keep it
   with your backups, and set the same value on every instance that shares a database. Tokens of
   credentials created before v6.0.0 cannot be revealed; regenerate a credential to make its token
   revealable.
10. To sign in to the dashboard with a password, set one for a user (for example the default `admin`) with
    `PUT /_sb/v1.0/users/{guid}/password` using the admin token.

### Changes in v5.2.3

A dependency-maintenance release. There are no API or behavior changes; all test runners (console, xUnit,
NUnit) pass on net8.0 and net10.0.

- Library (`SwitchboardApplicationProxy`) dependencies: Microsoft.Data.SqlClient 7.0.2 -> 7.1.1,
  Microsoft.Data.Sqlite 10.0.11 -> 10.0.12, OpenTelemetry and OpenTelemetry.Exporter.OpenTelemetryProtocol
  1.17.0 -> 1.19.1, RestWrapper 3.2.0 -> 3.3.1, SerializationHelper 2.0.3 -> 2.1.0, SyslogLogging
  2.2.1 -> 2.3.1, Watson 7.2.1 -> 7.2.2
- Test dependencies: NUnit 4.6.1 -> 5.0.0, NUnit.Analyzers 4.14.0 -> 4.15.0, NUnit3TestAdapter
  6.2.0 -> 6.3.0, Microsoft.NET.Test.Sdk 18.9.0 -> 18.10.1, coverlet.collector 10.0.1 -> 10.1.0, Touchstone
  (Core, Cli, XunitAdapter, NunitAdapter) 0.1.12 -> 0.2.0
- Docker images were rebuilt in place under the existing `v5.2.2` and `latest` tags with these dependencies

### Changes in v5.2.2

A dashboard release: the activity charts and the KPI tiles next to them now tell the same story. The library
and server are unchanged apart from the version number.

- The Request Activity chart shows a loading spinner over the plot while data loads (first load, range
  change, or refresh) on both Overview and Request History; Overview's 30-second background poll refreshes
  quietly without the overlay
- Request History and Overview KPI tiles (requests, failures, success rate, average duration) now describe
  the chart's selected range, so they agree with the bars; all-time totals appear as notes under each tile.
  Previously the tiles showed all-time totals and average duration came from only the rows on the current
  table page, so "Last hour" could show a single green bar next to an 82% success rate
- Overview and Request History activity charts now agree. Overview requested "now minus the window" with an
  unaligned start, so the server's buckets straddled the chart's and counts shifted or the oldest bucket was
  dropped. Both pages now query the same bucket-aligned window (`rangeWindow`) and draw exactly the window
  they fetched, and the KPI tiles are computed from those same buckets
- Overview's origin tile read "0 of 3 healthy" for healthy origins because it counted health from
  `/origins`, which carries no health state; it now uses `/origins/health`, which also makes unhealthy
  origins appear under Attention again

### Changes in v5.2.1

A telemetry-accuracy and dashboard release on top of v5.2.0's catch-all routing. Upgrading is recommended
for anyone using the Grafana dashboards or the latency and uptime metrics, which were misleading in v5.2.0.

- **Accurate latency quantiles.** Latency histograms (`switchboard_request_duration_seconds` and Watson's
  `http.server.request.duration`) recorded seconds but used OpenTelemetry's default bucket boundaries
  (0, 5, 10 ... 10000), which are sized for milliseconds, so nearly every request fell in the first bucket
  and p50/p95/p99 were meaningless. They now use seconds-scale buckets from 1 ms to 60 s, and the body-size
  histograms use 64 B to 64 MiB. The boundaries are public on `SwitchboardTelemetry`
  (`DurationBucketBoundariesSeconds`, `SizeBucketBoundariesBytes`) for embedders
- **Origin uptime gauge fixed.** `switchboard_origin_uptime_ratio` ignored the current, still-open health
  period, so an origin healthy since startup reported 0% and one that had just gone down reported 100%. It
  now uses the same computation as the management API's health endpoint (shared through
  `OriginServer.ComputeUptime`) and reports nothing until an origin has been checked
- **Watson HTTP telemetry collected.** The telemetry service now subscribes to Watson's built-in meter and
  activity source, adding `http.server.*` and `watson.*` metrics (per-route latency, connections,
  throughput, uptime) and a server span per request that the proxy span nests under
- **Grafana dashboards rebuilt by domain.** The single overview dashboard is replaced by seven dashboards
  in a *Switchboard* folder: Overview, Traffic & Endpoints, Origins, Origin Detail, Load Balancing &
  Resilience, Gateway & HTTP, and Traces & Logs. The Origins dashboard is designed for large fleets: a
  *needs attention* table that lists only problem origins, a sortable and filterable table of every origin
  that drills into Origin Detail, top-N outlier panels, and per-origin health timelines. Origin error ratios
  count transport failures (status code 0) alongside 5xx
- **Dashboard (web UI):**
  - Rows-per-page choices are remembered per table across page visits and reloads
  - Clicking a table row opens the Edit dialog when the user can edit, and the View dialog otherwise
  - The API Endpoints row menu has an *Edit routes* action (*View routes* for read-only users)
  - The route editor keeps the HTTP method narrow and on the same line as the URL pattern, and shows a
    URL-pattern legend (literal, parameter, catch-all, precedence) in a side column
  - Request History: the success rate showed 1/100th of its value (0.8% instead of 80%) and is fixed; the
    *Retained* card is now *All* and clears every filter; the *Failures* card filters to non-2xx; and the
    Status filter accepts codes, lists, ranges, classes, comparisons, and exclusions (`200`, `200,201`,
    `403-429`, `4xx`, `>=200,<=299`, `!2xx`) with an inline error for anything it cannot parse. Status,
    method, and path filters apply to the 1,000 most recent requests with an accurate filtered count
  - The Observability view has cards for Grafana, Prometheus, Loki, and Tempo with URLs and default
    credentials
  - Smaller navigation text and padding; the top-bar server badge no longer repeats the word "Server"
- **Docker:** `update.bat` pulls images first as separate, labeled steps that stop on failure, and starts
  the stack with `--pull always`
- **Tests:** new unit cases for the Watson subscription, histogram buckets, and the uptime gauge (console
  runner 267 to 272), and 15 new dashboard unit tests (persistent page size and the status filter parser)

### Changes in v5.2.0

- **Catch-all routes.** A route pattern whose last segment is `{*name}` matches that prefix and zero or more
  remaining segments, so `/api/{*rest}` serves `/api`, `/api/users`, and `/api/users/42/orders`, and
  `/{*path}` works as a fallback for everything else. The captured value is the raw remainder of the path:
  repeated and trailing slashes are kept, nothing is URL-decoded, and the query string is excluded (it is
  still forwarded). See [Route Patterns and Catch-All Routes](README.md#route-patterns-and-catch-all-routes)
- **Route precedence.** A route without a catch-all always wins, in configuration order, exactly as before.
  Catch-all routes are consulted only when nothing else matches, and the most specific one wins: longest
  literal prefix, then most fixed segments, then configuration order. A fallback can therefore be declared
  before the routes it must not shadow
- **Catch-all URL rewrites.** Rewrite sources accept `{*name}`, and captured values fill `{name}` or `{*name}`
  placeholders in the target, so `/legacy/{*rest}` to `/v2/{rest}` moves a whole subtree. Within each method
  set, rewrites without a catch-all are tried first, then the most specific catch-all
- **Pattern validation.** A catch-all that is not the entire last segment, or a second catch-all, makes a
  pattern invalid. The management API rejects such routes and rewrites with `400` on create and update;
  `POST /config/validate` reports them as `InvalidRoutePattern`; `sb.json` import skips them with a warning
  and counts them in the new `ImportResult.InvalidPatternsSkipped`; configuration reloads log a warning for
  each one; and an invalid pattern never matches a request
- **New public `RouteMatcher` class** in `Switchboard.Core` with `TryParsePattern`, `FindEndpoint`,
  `TrySelectRewrite`, and `FindInvalidPatterns`. Patterns are parsed once and cached (`MaxCachedPatterns`,
  default 10000) instead of being re-split on every request
- **OpenAPI.** The generated gateway document lists a catch-all route such as `/files/{*path}` as
  `/files/{path}` with a `path` parameter, and leaves invalid patterns out
- **Dashboard.** Routes ending in a catch-all show a *Catch-all* badge; the route and rewrite forms validate
  patterns before saving, with messages in all nine languages; route and rewrite tooltips describe the syntax
- **Dependencies.** Watson 7.2.1, which brings UrlMatcher 3.1.0 (catch-all segments and pre-parsed patterns)
- **Compatibility.** `{*name}` used to be an ordinary one-segment parameter named `*name`; it is now a
  catch-all. `{*}` is now literal text, like `{}`. No other pattern changes meaning
- **Docs.** README, REST_API.md, the dashboard guide, the Docker Hub README, and the Postman collection
  describe the pattern syntax and precedence rules. The dashboard guide previously advertised a `/api/*`
  wildcard that never worked; it now documents `{*name}`
- **Tests.** 61 new cases (console runner 206 to 267): network-free `RouteMatcher` coverage of parsing,
  precedence, captured values, rewrites, invalid patterns, and OpenAPI output; an end-to-end catch-all
  routing scenario against live origins; management API, config validation, settings import, and
  configuration reload cases; and dashboard unit tests for the client-side validator

### Changes in v5.1.0

- Dependency refresh across the stack (Npgsql 10, Microsoft.Data.Sqlite 10, Microsoft.Data.SqlClient 7,
  MySqlConnector 2.6, Watson 7.1, RestWrapper 3.2, SyslogLogging 2.2)
- Fix forwarding of the client `Authorization` header to origin servers. RestWrapper 3.2 applies
  Authorization through a typed property and ignores a raw entry in the header collection, so the gateway
  now forwards it through `Authorization.Raw`, preserving any scheme (Bearer, Basic, or custom)
- Removed the SQLite CVE (GHSA-2m69-gcr7-jv3q) audit suppression; Microsoft.Data.Sqlite 10.x bundles a
  patched SQLite

### Changes in v5.0.0

- **Observability via OpenTelemetry.** Switchboard now instruments the hot path with a `Meter` and
  `ActivitySource` and exports metrics and traces over OTLP. Metrics cover request rate/latency/body sizes,
  per-origin load/health/ejections, load-balancer selections, and retries/failovers; one span is emitted per
  proxied request with W3C `traceparent` propagated to the origin. Configuration lives in a new `Telemetry`
  settings block (surfaced in the dashboard under Settings and a new read-only **Observability** view), and
  `docker compose up` now brings up a turnkey OpenTelemetry Collector + Prometheus + Tempo + Loki + Grafana
  stack (Grafana on `:3001` with a pre-provisioned dashboard). See the [Observability](README.md#observability) section
- Intelligent routing and load balancing. Four new per-endpoint load-balancing modes join round-robin and
  random: **least-connections**, **power-of-two-choices**, **weighted**, and **latency-based** (EWMA). The
  gateway now applies a layered selection pipeline per request (explicit canary header match → availability
  (health, passive ejection, drain) → priority tier → sticky-session affinity → mode), documented in the new
  [LOAD_BALANCING.md](docs/LOAD_BALANCING.md)
- **Passive health checks / outlier ejection**: an origin returning transport errors or 5xx on real traffic is
  ejected from routing after `MaxFailures` consecutive failures for `EjectionDurationMs`, independent of the
  active health probe
- **Automatic retries / failover**: a failed idempotent request (transport error or, optionally, a 5xx) is
  retried against another origin up to the endpoint's `MaxRetries`, never after any bytes have been sent
- **Weight and priority per endpoint-origin mapping**: weights split traffic proportionally (0 drains an
  origin); priority tiers create backups used only when the primary tier is down, which enables
  per-endpoint weighted canary
- **Canary header routing**: a per-mapping `CanaryHeader`/`CanaryValue` pins matching requests to a specific
  origin for explicit blue-green/canary targeting
- **Sticky sessions**: consistent-hash affinity by a named header (or client IP) pins a client to one origin
  regardless of the base mode
- **Slow start**: a newly-healthy origin's effective weight ramps up over `SlowStartMs` so a cold backend is
  not flooded the instant it recovers
- Added the backing configuration (origin `SlowStartMs`/`MaxFailures`/`EjectionDurationMs`; endpoint
  `StickySessionEnabled`/`StickySessionHeader`/`MaxRetries`/`RetryOn5xx`; mapping `Weight`/`Priority`/
  `CanaryHeader`/`CanaryValue`) across all four database providers with idempotent startup migrations, the
  dashboard forms, the OpenAPI document, the Postman collection, and `REST_API.md`
- Added positive and negative tests for every capability: deterministic `OriginSelector` unit tests plus
  real-daemon integration tests that boot Switchboard in front of live origins on random ports
- Exposed origin server health checks through the management API and dashboard. Two new read-only,
  bearer-authenticated endpoints, `GET /origins/health` (all origins) and `GET /origins/{guid}/health`
  (single origin), return live health with uptime percentage, a rolling 24-hour window of individual
  check results, first/last-check and last-healthy/unhealthy timestamps, consecutive success/failure
  counts, and the most recent error (`OriginServerHealthStatus` / `HealthCheckRecord` models)
- The dashboard Origins view now renders a health status badge with a bar histogram of recent checks in
  the Health column, and a detail modal with uptime, consecutive counts, last error, the full histogram,
  and check timestamps; health refreshes every 15 seconds. Health telemetry is in-memory only and never
  persisted
- Documented the new endpoints and models in `REST_API.md`, the Postman collection, and the generated
  OpenAPI/Swagger document; added positive and negative integration tests for both endpoints
- Fixed a bug where editing an existing origin's hostname, port, SSL, or health-check URL/method did not
  take effect: the background health check now re-reads the target on every iteration, so in-place
  configuration changes are picked up without a restart (previously an edited origin kept probing its old
  address and stayed unhealthy, while a newly created origin worked)
- The health check history is now a fixed-size FIFO window (the most recent 200 samples), preserved across
  edits and health transitions, and the dashboard histogram renders one bar per check attempt (green for
  success, red for failure), oldest to newest, so recovering to healthy no longer collapses the graph to a
  single bar
- Health checks are now deduplicated: origins that resolve to the same target (method + scheme + host +
  port + URL) are probed by a single shared monitor and the one result is applied to all of them, so
  multiple origins pointing at the same backend report consistent health instead of each running its own
  independent check
- Health checks now run on a fixed cadence: the interval is measured from the start of each check, so a
  slow or timing-out target no longer accrues samples more slowly than a fast, healthy one (previously the
  probe time was added on top of the interval, so healthy origins showed more bars than unhealthy ones over
  the same period)
- The default health-check interval is now 10 seconds (was 5), and the per-check timeout is 1 second (was 5)
- The dashboard Health column now renders a fixed 10-slot histogram: every origin shows the same number of
  bars, filling from newest (right) to oldest (left) with muted cells for not-yet-collected samples, so
  origins added at different times are visually consistent
- Hardened the shared health monitor so exactly one active check runs per target: each monitor loop
  verifies it is still the one registered for its key before probing, guaranteeing each origin records a
  single sample per interval even if a monitor were ever superseded or leaked. Strengthened the
  shared-target test to assert the sample rate (once per interval, not once per subscriber)
- Added contextual hover tooltips to every form control across the dashboard: every label, dropdown,
  checkbox, and text/number input (and read-only detail values) in every view and modal now explains what
  the field does, its effect, and valid values, rather than just repeating the label

### Changes in v4.1.0

- Reworked the management dashboard end to end: grouped navigation, an operator overview with KPI cards and a request-activity chart, a request-history inspector, form-based settings editing with restart-required annotations, a first-run setup wizard, an OpenAPI-driven API Explorer, kebab action menus with consistent View / Edit / View JSON / Delete, an icon topbar with a GitHub link, and full internationalization
- Database-managed configuration (origins, endpoints, routes, origin mappings, URL rewrites, and blocked headers created via the dashboard or management API) now projects into the running gateway automatically, so it takes effect without a restart; file/programmatic configuration remains an untouched baseline
- Fixed origin and endpoint retrieval, update, and delete by GUID, which previously returned HTTP `500` (`no such column: guid`); GUIDs are now derived deterministically from the identifier and resolved without a persisted column
- Expanded the dashboard to nine languages: English, Spanish, German, French, Portuguese, Mandarin, Cantonese, Japanese, and Farsi (Farsi with right-to-left layout); moved the login language selector into the login card
- The API Endpoints table now shows each endpoint's HTTP method and URL pattern (its routes) directly in the list
- Added management API endpoints backing the dashboard: `GET /history/timeseries` (bucketed request activity), `GET`/`PUT /settings` (global configuration with masked secrets and restart-required/runtime-editable metadata), `POST /system/restart` (graceful restart for supervised deployments), and `POST /config/validate` (configuration validation)
- The default administrator credential is now writable, so the out-of-box admin can actually create, update, and delete resources through the dashboard and management API
- Permission failures on management writes now return HTTP `403` instead of `401`, so a read-only credential attempting a write is no longer treated as a logged-out session
- The dashboard client only ends the session on an authentication `401`, not on an authorization failure
- Setup wizard: toggling SSL/TLS on an origin now sets the port to the conventional value (443 with SSL, 80 without)
- Request Activity chart: the Y-axis now uses whole-number ticks, so an empty chart shows `0` and `1` instead of duplicated labels
- Aligned the version to `v4.1.0` across the NuGet package, Docker image tags, compose files, `sb.json`, the dashboard, build scripts, and documentation
- Added a Postman collection covering the full management API, and a `DOCKERHUB_README.md`

### Changes in v4.0.10

- Enforce configured blocked headers (global and per-endpoint) when forwarding requests to origins; previously only a fixed hop-by-hop set was stripped
- Return HTTP `413` (instead of `400`) when a request exceeds `MaxRequestBodySize`, matching the `TooLarge` error model
- Add human-readable error messages for the `SlowDown` (429) and `TokenExpired` (401) error codes
- Re-architected the test suite onto the [Touchstone](https://github.com/jchristn/touchstone) framework (Test.Shared / Test.Automated / Test.Xunit / Test.Nunit) with substantially expanded coverage

### Changes in v4.0.9

- Upgraded `Switchboard.Core` to `Watson` `7.0.14`
- Added explicit OpenAPI / Swagger route metadata for documentation endpoints
- Added documented CORS preflight coverage for OpenAPI and Swagger surfaces
- Expanded integration coverage to validate documentation preflight behavior and metadata

### New Features

- **Database Backend** - Store configuration in SQLite, MySQL, PostgreSQL, or SQL Server
  - Runtime configuration changes without restart
  - Multi-instance configuration sharing (with external databases)
  - Automatic schema creation and migration

- **Management API** - Full RESTful API for configuration management
  - CRUD operations for origins, endpoints, routes, and mappings
  - URL rewrite rule management
  - Blocked headers management
  - User and credential management
  - Bearer token authentication
  - OpenAPI 3.0.3 specification at `/openapi.json`
  - Interactive Swagger UI at `/swagger`

- **Web Dashboard** - React-based management interface
  - Visual configuration of origins and endpoints
  - Real-time health monitoring
  - Request history viewer with filtering
  - Settings management

- **Request History** - Track and analyze proxied requests
  - Searchable request/response history
  - Configurable body capture
  - Automatic cleanup with retention policies
  - Statistics and metrics

- **Docker Improvements**
  - Separate Docker images: `jchristn77/switchboard` (server) and `jchristn77/switchboard-ui` (dashboard)
  - Dashboard container with nginx serving React SPA
  - Database-specific compose files (SQLite, MySQL, PostgreSQL, SQL Server)
  - Network troubleshooting tools included (curl, wget, dig, ping, vim, jq)
  - Improved health checks for all services

### Configuration Changes

New settings sections:

```json
{
  "Database": {
    "Enable": true,
    "Type": "Sqlite",
    "Filename": "switchboard.db"
  },
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-token",
    "RequireAuthentication": true
  },
  "RequestHistory": {
    "Enable": true,
    "CaptureRequestBody": false,
    "CaptureResponseBody": false,
    "RetentionDays": 7,
    "MaxRecords": 10000
  }
}
```

### Documentation

- Added `docs/REST_API.md` - Complete REST API reference
- Added `docs/DASHBOARD-GUIDE.md` - Dashboard user guide
- Added `docs/MIGRATION.md` - Migration guide from JSON-only configuration

---

## Previous Versions

v3.0.x

- Added origin server healthchecks and ratelimiting
- Added OpenAPI/Swagger documentation support

v2.0.x

- Added authentication support
- Reorganized API endpoints into groups (`ApiEndpointGroup`) for authenticated `Authenticated` and unauthenticated `Unauthenticated`

v1.0.x

- Initial release
