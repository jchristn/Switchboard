# Migration Guide

This guide covers upgrading Switchboard between major versions. The newest upgrade comes first. If you are
upgrading across several versions, start with the oldest section that applies and work forward.

## Table of Contents

- [Upgrading from v7.6.0 to v7.6.1](#upgrading-from-v760-to-v761)
- [Upgrading from v7.5.x to v7.6.0](#upgrading-from-v75x-to-v760)
- [Upgrading from v7.4.x to v7.5.0](#upgrading-from-v74x-to-v750)
- [Upgrading from v7.4.0 to v7.4.1](#upgrading-from-v740-to-v741)
- [Upgrading from v7.3.x to v7.4.0](#upgrading-from-v73x-to-v740)
- [Upgrading from v7.3.0 to v7.3.1](#upgrading-from-v730-to-v731)
- [Upgrading from v7.2.x to v7.3.0](#upgrading-from-v72x-to-v730)
- [Upgrading from v7.1.x to v7.2.0](#upgrading-from-v71x-to-v720)
- [Upgrading from v7.0.x to v7.1.0](#upgrading-from-v70x-to-v710)
- [Upgrading from v7.0.0 to v7.0.1](#upgrading-from-v700-to-v701)
- [Upgrading from v6 to v7](#upgrading-from-v6-to-v7)
- [Upgrading from v6.0.0 to v6.0.1](#upgrading-from-v600-to-v601)
- [Migrating from v5.x to v6.0.0](#migrating-from-v5x-to-v600)
  - [Breaking changes in v6.0.0](#breaking-changes-in-v600)
  - [Upgrade steps](#upgrade-steps)
  - [Affinity cookie secret](#affinity-cookie-secret)
  - [New settings reference](#new-settings-reference)
- [Migrating from v3.x to v4.0](#migrating-from-v3x-to-v40)
  - [What's New in v4.0](#whats-new-in-v40)
  - [Breaking Changes](#breaking-changes)
  - [Migration Steps](#migration-steps)
  - [Database Configuration](#database-configuration)
  - [Management API Configuration](#management-api-configuration)
  - [Request History Configuration](#request-history-configuration)
  - [Configuration Reference](#configuration-reference)
- [Troubleshooting](#troubleshooting)
- [Getting Help](#getting-help)

---

## Upgrading from v7.6.0 to v7.6.1

No action is required: replace the package, binary, or images. The database and settings do not change, and moving back to
v7.6.0 is safe.

What you may notice:

- Uploads that an origin refuses without reading them (`401`, `404`, `413`) now get the origin's answer. They got `502`
  before. Adjust an alert or a client that relied on the `502`. See
  [Origins that answer early](POLICIES.md#origins-that-answer-early).
- Such origins are no longer ejected for those requests, and their `4xx` answers appear in history and metrics.
- A request whose upload ends early can stay open up to 5 seconds after its response, while the client finishes sending.

---

## Upgrading from v7.5.x to v7.6.0

No action is required. Settings files, scripts, the management API, the dashboard, and embedding code from v7.5.x keep working,
and the database does not change.

- Python packages that cannot be installed now stop [every Python script](SCRIPTING.md#when-packages-cannot-be-installed), as JavaScript
  packages already did. In v7.5.x the server logged a warning and ran scripts without the missing packages, so a typo in
  `requirements.txt` showed only when a script used the package. Check the log for that warning before you upgrade. An
  environment that already exists is used as it is.
- The `Scripting` section of `sb.json` has a new optional part, `CSharp`, for [C# scripts](SCRIPTING.md#c-scripts). .NET is started for
  them only when a script uses it.
- A client that reads `language` in `GET /scripts`, or the `language` label of the `switchboard_script_*` metrics, can now get
  `CSharp`.
- If you embed Switchboard, `SwitchboardApplicationProxy.Scripting` now depends on
  [Inception](https://www.nuget.org/packages/Inception) and, through it, on the C# compiler (Microsoft.CodeAnalysis.CSharp).

---

## Upgrading from v7.4.x to v7.5.0

No action is required. Settings files, the management API, the dashboard, and embedding code from v7.4.x keep working, and
the database does not change.

- `sb.json` has a new optional `Scripting` section for [Python and JavaScript scripts](SCRIPTING.md). Without it, or with no
  `Scripts` in it, no interpreter is started.
- `GET /settings` returns the section. `PUT /settings` accepts a body without it, or with it unchanged, and answers `400` when it
  differs. A client that sends back what it read keeps working.
- Creating a duplicate origin, endpoint, user, or blocked header answers `409` instead of `500`, and `PUT` on a route,
  rewrite, or user that does not exist answers `404` instead of `200`.
- `switchboard validate` now reports ACME DNS-01 settings without a usable provider as an error. Issuing with them never worked.
- The server image has Python and Node.js in it and is about 260 MB larger. To use scripts with your own compose file, mount a
  directory over `/app/scripts`.
- If you embed Switchboard and want scripts, add the `SwitchboardApplicationProxy.Scripting` package and follow
  [SCRIPTING.md](SCRIPTING.md#in-your-own-application).

---

## Upgrading from v7.4.0 to v7.4.1

Replace the package, binary, or images. The database does not change.

Upgrade soon if anyone other than an administrator can sign in or has a writable credential: in earlier versions they could
make themselves administrators. After upgrading, check the Users page for administrators you do not expect. If you find one,
also change the admin token and regenerate the administrators' credentials. Upgrade soon, too, if you set
`SwitchboardHostOptions.OnDemandTlsAllowed`, which v7.4.0 never called.

What you may notice:

- An embedding application's `AuthenticateAndAuthorize` callback must return `Success` for both authentication and
  authorization. A request with only one of them is now refused.
- The management API answers `403` when a caller who is not an administrator sends `PUT /settings`, or changes an
  administrator or an administrator's credentials. A script that updates settings needs the admin token, or a writable
  credential of an administrator.
- The gateway OpenAPI document shows endpoint and route changes within about 3 seconds. v7.4.0 showed them after a restart.
- Endpoints returned by the management API have an `OpenApiDocumentation` object. A client built before 7.4.1 that leaves
  it out of a `PUT` clears it, as with every other endpoint policy field. Send back the whole record you read.
- `OpenApiDocumentation` in `sb.json` that names no route, or references a missing schema, is now reported as a warning
  (`OpenApiRouteNotFound`, `OpenApiSchemaNotFound`). It never stops startup.
- A host `ISharedStateStore` keeps working. Implement the new `RefreshAsync` (extend the time-to-live of an existing key,
  such as Redis `PEXPIRE`) to close the race it fixes; the default implementation reads and then writes the entry. See
  [EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host).

Moving back to v7.4.0 is safe: it ignores `OpenApiDocumentation` in the database and `OpenApi.Schemas` in the settings
file. Documentation stored in the database is dropped when v7.4.0 saves that endpoint.

---

## Upgrading from v7.3.x to v7.4.0

No action is required. Settings files, the management API, the dashboard, and embedding code from v7.3.x keep
working: every new setting is off by default, and a configuration that uses none of them behaves as before. The database
changes, a nullable `request_history.redactions` column and a new `tls_certificates` table, are made automatically at startup. Two management API details
changed for consistency with the settings file: `Database.Type` is returned as a name, and new origins default to a
`GET` health check with a healthy threshold of 2 (see below).

### Management API: database type and origin defaults

- `GET /settings` returns `Database.Type` as a name (`"Sqlite"` or `"Postgres"`) instead of a number. A client that
  compares it with `0` or `2` should compare with the name; `PUT /settings` accepts either.
- An origin created through the management API (or the dashboard) without `HealthCheckMethod` or `HealthyThreshold`
  now gets `GET` and `2`, the settings-file defaults, instead of `HEAD` and `1`. Stored origins keep their values. Send
  the fields explicitly to keep the old behavior for new origins.

### Composable match expressions

- Endpoints have a new optional `Match` (default `null`): `All`, `Any`, and `Not` groups over conditions. It is
  combined with `MatchConditions` by AND, and an endpoint with only `Match` counts as having conditions for route
  precedence. See [POLICIES.md, Match](POLICIES.md#match).
- Conditions (in `MatchConditions` and in `Match`) gain the sources `Method`, `Path`, `Host`, and `ClientIp` and the
  operator `Cidr`. These are new enum values: a client that switches over `MatchConditionSourceEnum` or
  `MatchConditionOperatorEnum` should handle them.
- Regular expressions in match conditions now run on .NET's non-backtracking engine when the pattern allows it
  (same matches, time linear in the input). Patterns it does not support (backreferences, lookarounds, atomic
  groups, conditionals) keep working in `MatchConditions` on the backtracking engine with the 100 ms timeout; inside
  `Match` they are rejected.
- `IEndpointPolicies` has a new member, `Match`. A class outside Switchboard that implements the interface must add
  it (Switchboard's own `ApiEndpoint`, `ApiEndpointConfig`, and `EndpointPolicySet` do).
- `POST /config/validate` reports expression problems with the new code `InvalidMatchExpression`.

### Standalone server command line

- `Switchboard.Server` keeps its behavior with no arguments and with `--settings=<path>`. New: `proxy` (a quick
  proxy with no settings file), `validate` (check a settings file and exit 0, 1, or 2), `help`, and `--version`.
  `--settings <path>` (with a space) is now accepted too. Other unknown arguments are still ignored, now with a
  note on standard error. A settings file that cannot be parsed now stops startup with a one-line message and exit
  code 1 instead of an unhandled exception. See [README.md, Command line](../README.md#command-line).
- The Docker image's entry point is unchanged.
- Embedding applications can run the same checks as `validate` with `SwitchboardSettingsValidator.Validate(settings)`.

### HTTP Basic and forward authentication

Endpoint `Authentication` gains two modes, `Basic` and `ForwardAuth` ([POLICIES.md](POLICIES.md#authentication)).
Both are disabled in existing configurations, and endpoints that enable neither keep the 7.3 behavior exactly. When
you enable them:

- Built-in methods are tried in the order `ApiKey`, `Jwt`, `Basic`, `ForwardAuth`; the first success
  authenticates. `ForwardAuth` is asked only when the others failed, and when it is asked its answer is the
  response (a relayed denial, `503` when the service is unreachable, `504` on a timeout) instead of Switchboard's own
  `401`.
- `AnyBuiltInEnabled` is true when `Basic` or `ForwardAuth` is enabled, so the `AuthenticateAndAuthorize` callback
  then runs only with `InvokeCallback`, as for API keys and JWT.
- `Basic` users carry `PasswordHash` values only: hash passwords with `POST /_sb/v1.0/auth/basic/hash` or the
  dashboard. The format is the one management user passwords use, so an existing hash can be reused.
- `switchboard_auth_failures_total` can carry the schemes `Basic` and `ForwardAuth` (joined with `+` with the others,
  for example `ApiKey+Jwt+ForwardAuth`) and the reasons `denied`, `timeout`, and `unavailable`. New metrics:
  `switchboard_forward_auth_total` and `switchboard_forward_auth_duration_seconds`. New analytics counters:
  `AuthFailuresBasic`, `AuthFailuresForwardAuth`, and `ForwardAuthSubrequests`.
- Endpoint JSON from `GET /endpoints` now includes `Authentication.Basic` and `Authentication.ForwardAuth` (with
  their defaults). Clients that round-trip the object need no change.

### Native Prometheus scrape endpoint

`Telemetry.Metrics.Prometheus` (`Enable` false, `Path` `/metrics`,
`RequireAuthentication` true) serves every metric in the Prometheus text format on the management listener, at the
root (not under `Management.BasePath`). It does not need `Telemetry.Enable` or an OpenTelemetry Collector. To move a
Prometheus that scrapes the Collector to scraping Switchboard directly:

1. Set `Telemetry.Metrics.Prometheus.Enable` to true and restart (`Enable` and `Path` are restart-required;
   `RequireAuthentication` applies at once).
2. Point a scrape job at `<switchboard>:9000/metrics` with a management bearer token (a read-only credential is
   enough), or set `RequireAuthentication` to false on a management port that only Prometheus reaches.
3. Remove the Collector job, or keep OTLP export off: scraping both counts every metric twice in dashboards that sum
   over instances. Metric and label names are the same either way, so the provisioned Grafana dashboards need no
   change.

`PUT /settings` refuses a `Path` that is invalid or used by the management listener (`PrometheusPathInvalid`,
`PrometheusPathConflict`); `/config/validate` also warns `PrometheusManagementDisabled` when `Management.Enable` is
false. The OpenAPI document gains `GET /metrics` (tag `Metrics`), and the Postman collection a `managementUrl`
variable for it. With the endpoint on, the analytics catalog's `GrafanaUrl` is reported even while OTLP metric export
is off.

### Request history redaction

`RequestHistory.Redaction` (`Rules` empty, `HashKey` null) and a `Redaction` member
on every HTTP `History` policy (endpoint and `Listeners.Http[].History`, default null) add rules that delete, hash,
mask, or replace headers, query parameters, the client address, the path, and bodies before a history record is
stored; see [POLICIES.md](POLICIES.md#redaction). With no rules nothing changes: the built-in `[redacted]` credential
headers are stored as before and no new default rule is added. Things to know when you add rules:

- The database gains a nullable `redactions` column on `request_history`, added at startup on SQLite and PostgreSQL;
  records listed by the API gain a `Redactions` array only when a rule changed something. A downgrade to 7.3.x
  ignores the column.
- Rules also apply to the slow request list, the client breakdown, gateway log lines, and spans (see
  [ANALYTICS.md](ANALYTICS.md#privacy)); existing rows keep their values.
- `Hash` rules use `RequestHistory.Redaction.HashKey` (masked by the API) or, when it is not set, a key derived from
  `Management.SecretEncryptionKey`. Instances that share a configuration produce the same hashes; changing either key
  changes every hash from then on.
- Invalid rules in the settings file are logged and do not stop startup; `PUT /settings` and the endpoint routes
  refuse them with `400`, and `/config/validate` reports `RequestHistoryRedactionInvalid`,
  `ListenerHistoryRedactionInvalid`, or `InvalidEndpointPolicy`.
- A host application that builds `SwitchboardSettings` in code sets `RequestHistory.Redaction.Rules` and
  `HistoryPolicy.Redaction` the same way. Completion summaries and hook contexts still carry the original values.

### Hash and first-available load balancing, DNS SRV discovery, waiting for an origin

- **New load-balancing modes** `Hash` and `FirstAvailable`, for endpoints and TCP endpoints. `Hash` reads its key from
  the new endpoint field `LoadBalancingKey` (`KeySource`, `KeyName`, `Fallback`; default `ClientIp` with a
  `RoundRobin` fallback). The key sources gain `Path`. See
  [Hash load balancing](LOAD_BALANCING.md#hash-load-balancing).
- **DNS SRV discovery**: origin `Connection.Srv` (default `null`) builds the origin's instances from SRV records. See
  [Origins discovered from DNS SRV](LOAD_BALANCING.md#origins-discovered-from-dns-srv).
- **Waiting for an origin**: `RetryPolicy.WaitForOriginMs` (default 0, off) and `WaitForOriginPollMs` (default 250)
  hold a request while no origin is available. See [Waiting for an origin](LOAD_BALANCING.md#waiting-for-an-origin).

Things to know:

- Responses of `GET /endpoints` and the endpoint routes have a new `LoadBalancingKey` object, and `RetryPolicy` has two
  new fields; the origin `Connection` object has `Srv` (null). The health status of an SRV instance adds `SrvTarget`,
  `SrvPriority`, and `SrvWeight` (absent for every other origin). Clients that reject unknown fields need updating.
- A client that writes endpoints or origins and was built before 7.4.0 leaves the new fields out; they take their
  defaults (off).
- A 7.3.x instance does not know the modes `Hash` and `FirstAvailable` and ignores `LoadBalancingKey`,
  `Connection.Srv`, and the wait fields. When several instances share a database, upgrade them all before using the
  new settings.
- New metrics: `switchboard_origin_waits_total` and `switchboard_origin_wait_duration_seconds`. New analytics counters:
  `OriginWaits` and `OriginWaitTimeouts`. SRV lookups count in the existing `switchboard_dns_resolutions_total`.

### ACME DNS-01, wildcard certificates, and renewal information

- `Acme.ChallengeType` (default `Http01`) and the `Acme.Dns` block are new. With `Dns01`, wildcard names in
  `Acme.HostNames` and endpoint `Hosts` are certified instead of being skipped. Choose a provider in
  `Acme.Dns.Provider` (`Cloudflare`, `Route53`, `Rfc2136`, `Webhook`) or supply one in code with
  `SwitchboardHostOptions.DnsProvider`. `PUT /settings` refuses DNS-01 on an enabled ACME without a provider.
- `Acme.UseRenewalInfo` (default `false`) turns on ACME Renewal Information (RFC 9773): renewal in the window the
  ACME service suggests, and at once when the service signals a revoked certificate. Turning it on is recommended
  with Let's Encrypt.
- `GET /acme` has new members (`ChallengeType`, `DnsProvider`, `UseRenewalInfo`, `RenewalInfo`,
  `NextRenewalReason`); existing members are unchanged. A client that rejects unknown members must accept them.
- The DNS provider secrets are masked in `GET /settings` like the other secrets; in `sb.json` they are stored as
  written.
- One new database record (`renewal-info`) is written to the ACME table when renewal information is on; no schema
  change.

### Per-name certificates, on-demand TLS, and the internal CA

- New `Certificates` settings section (restart required), off by default: with no `HostNames`, `OnDemand.Enable`
  false, and `InternalCa.Enable` false, listeners serve their certificate exactly as before. How-to for every
  path: [CERTIFICATES.md](CERTIFICATES.md).
- Turned on, each TLS listener (and the management listener with `Management.Ssl`) chooses its certificate per
  handshake by SNI. The listener's `PfxCertificateFile` or the `Acme` certificate stays the fallback, so names
  without a certificate of their own see no change.
- One new table, `tls_certificates`, created at startup on SQLite and PostgreSQL (`CREATE TABLE IF NOT EXISTS`); no
  existing table changes. The internal CA's root and intermediate are stored as two records
  (`internal-ca:root`, `internal-ca:intermediate`) in the existing ACME table.
- Turning it on needs a secret key (`Management.SecretEncryptionKey`); one is generated as for `Acme` when none is
  configured. Instances that share a database must have the same key.
- New management routes (`GET /tls`, `GET /tls/root-ca`, `/tls/certificates`), new metrics
  (`switchboard_tls_certificate_selections_total`, `switchboard_tls_on_demand_total`,
  `switchboard_tls_certificate_issuances_total`), and new validation codes (`InvalidCertificateSettings`,
  `CertificateInternalCaDisabled`, `CertificateAcmeDisabled`, `CertificateNameNotCertifiable`,
  `OnDemandTlsWithoutGate`). `PUT /settings` replaces `Certificates` only when the body includes it.
- Embedding: `SwitchboardHostOptions.OnDemandTlsAllowed` (a hook that must also allow each on-demand name),
  `SwitchboardDaemon.Certificates` (the `CertificateManager`), and `SwitchboardClient.TlsCertificates`. Settings
  JSON written by your own serializer: Watson 8.1's `SslSettings.CertificateSelector` (a delegate) is set on TLS
  listeners while `Certificates` is in use; serialize `SwitchboardSettings` with
  `CertificateSelectorJsonConverter` (it writes `null`), as the management API and settings file writer do.
- Watson 8.1.0 is required (the certificate selector); the NuGet package depends on it.

### Static responses, redirects, and response rules

- **Endpoint actions**: endpoint `Action` (default `Proxy`) can be `Respond` (answer with the endpoint's `Respond`
  status, headers, and templated body) or `Redirect` (answer with the endpoint's `Redirect` status and templated
  `Location`), with no origin. See [Action, Respond, and Redirect](POLICIES.md#action-respond-and-redirect).
- **Response rules**: endpoint `ResponseRules` (default empty) replace a final origin response that matches a status
  list and an optional header condition with a static answer, a redirect, Switchboard's error template, or a single
  forward to another origin. See [ResponseRules](POLICIES.md#responserules).

Things to know:

- Both are stored in the endpoint's policy set: no database change. Endpoints from 7.3.x have `Action` `Proxy` and no
  rules, and behave exactly as before.
- Responses of `GET /endpoints` and the endpoint routes have four new fields (`Action`, `Respond`, `Redirect`,
  `ResponseRules`). Clients that reject unknown fields need updating; clients that leave them out get the defaults.
- A `Respond` or `Redirect` endpoint takes no origin mappings: `POST /mappings` to it, and changing an endpoint that
  has mappings to one of those actions, answer `400 InvalidEndpointAction`. Delete the mappings first.
- A 7.3.x instance ignores these fields and proxies such an endpoint (which has no origins, so it answers `502`).
  When several instances share a database, upgrade them all before using them.
- New analytics response sources `Static` and `Intercepted`, and counters `StaticResponses` and
  `ResponseRuleMatches`. A client that maps the source names to labels should accept the new ones. New metrics:
  `switchboard_static_responses_total` and `switchboard_response_rules_total`. New `/config/validate` codes:
  `InvalidEndpointAction`, `InvalidResponseRule`, `ResponseRuleOriginNotFound` (errors), `StaticEndpointIgnoredPolicy`,
  `TemplateRouteParameterUnknown` (warnings).

---

## Upgrading from v7.3.0 to v7.3.1

No action is required; update the `SwitchboardApplicationProxy` NuGet package to 7.3.1 and restart. There are no
public API, settings, or database changes, and no new Docker images.

One fix, for applications with a request body filter: a `GatewayRequestBodyRejectedException` thrown from the filter
delegate itself (not from a read) now gives the client the rejection's status, headers, and body, as one thrown from a
read always did. In 7.3.0 it was answered with `500` and counted as a filter error (`outcome="error"`,
`reason="exception"`, policy `hook_error`); it now counts as `outcome="reject"` with policy `request_body_rejected`, so
alerts on filter errors may see fewer, and rejection counts more.

---

## Upgrading from v7.2.x to v7.3.0

No action is required. Settings files, the management API, the dashboard, and embedding code from v7.2.x keep
working; update the `SwitchboardApplicationProxy` NuGet package to 7.3.0 and restart. There are no database changes.
No new Docker images are published for 7.3.0 (the tags stay `v7.2.0`): request body filters are code, so a
standalone server cannot run one. The dashboard's read-only display of the two new `Hooks` fields comes with the next
image build; until then the v7.2.0 dashboard keeps them unchanged when it saves an endpoint.

What is new, and off until configured:

- **Request body filters.** `Hooks.RequestBodyFilter` and `Hooks.RequestBodyFilterRoutes` on an endpoint,
  `GatewayDecision.RequestBodyFilterMode` on a decision, and `SwitchboardCallbacks.RequestBodyFilters` (or
  `FilterRequestBody`) for the code. See [EMBEDDING.md](EMBEDDING.md#request-body-filters).
- A stored endpoint policy without the two fields reads as `RequestBodyFilter: false`, so nothing changes. A
  configuration that sets `RequestBodyFilter: true` loaded by a v7.2.x server is accepted and the field ignored.

For code that embeds Switchboard:

- Every change to the public API is an addition; nothing was renamed or removed. A decision that sets
  `RequestBodyFilterMode` bypasses the response cache unless it sets `CacheVaryKey`, as `ReplaceBody` does.
- A new `HookHandlerNotRegistered` warning, with hook `RequestBodyFilter`, appears for an endpoint that sets
  `Hooks.RequestBodyFilter` while no filter is registered under its key. Register one, or turn the field off.
- Telemetry gains values, never renames one: hook `request_body`, outcomes `pass` and `reject`, error reason
  `invalid_length`, rejection policy `request_body_rejected`, and hook buffer kind `request_filter`. Alerts that
  match on an exact set of `policy` or `hook` values should include them.

## Upgrading from v7.1.x to v7.2.0

No action is required. Settings files, the management API, and the dashboard from v7.1.x keep working; pull the
`v7.2.0` images (or update the `SwitchboardApplicationProxy` NuGet package to 7.2.0) and restart. Everything new in
v7.2.0 is off until you configure it.

Database changes, made by Switchboard at startup on SQLite and PostgreSQL:

- a new column `api_endpoints.preserve_path_dot_segments` (false for existing rows).
- new nullable columns `origin_servers.drain_deadline_ms`, `origin_servers.drain_close_websockets`, and
  `origin_servers.drain_websocket_close_code` (the options of an origin drain; NULL for a drain without them).

On PostgreSQL the database user Switchboard connects with needs the right to alter tables (DDL) for that first
start, as it did for earlier upgrades.

What changes in behavior for an existing configuration:

- **Origin `HealthCheckIntervalMs` accepts 250 to 999.** These values used to throw `ArgumentOutOfRangeException`
  (and fail a settings file or a management API body); they now work. Values below 250 are still refused, with a
  message naming the minimum. `POST /config/validate` adds the warning `HealthCheckTimeoutExceedsInterval` for an
  origin whose `HealthCheckRules.TimeoutMs` is greater than its interval; it changes nothing at run time.
- **Inspection limits above the old maxima now take effect (plan item SB-5).** `Hooks.DecisionBodyLimitBytes`
  went up to 16 MiB and `Hooks.WebSocketMaxMessageBytes` up to 64 MiB; larger values were clamped silently. Both now
  go up to 256 MiB, so a stored value above the old maximum is used as written: an endpoint configured with
  `DecisionBodyLimitBytes: 104857600` now reads bodies up to 100 MiB for the hook instead of 16 MiB. Review such
  values, or set a total with the new `HookBuffers.MaxTotalBytes` setting (default `0`, no limit; restart
  required). `POST /config/validate` warns with `LargeHookBuffer` for a limit above 64 MiB without a budget.

For code that embeds Switchboard:

- **Delegates keyed by handler key.** `SwitchboardCallbacks.DecisionHandlers`, `ResponseTransforms`, and
  `EventTransforms` hold a decision hook, response transform, and event transform per `Hooks.DecisionHandler` key.
  The entry under an endpoint's key wins over `DecideRequest`, `TransformResponse`, or `TransformEvent`, which still
  serve every key without an entry, so code that assigns only the single delegates behaves as in v7.1.x. A host
  that wrote its own dispatcher on `HandlerKey` can register one delegate per key instead; keep `DecideRequest` for
  requests that match no endpoint (they have no key), and note that it also serves any key without an entry, so
  refuse those there if you want them to fail closed. See
  [EMBEDDING.md, Callbacks and handler keys](EMBEDDING.md#callbacks-and-handler-keys).
- `HookHandlerNotRegistered` counts a decision handler key as resolved when `DecisionHandlers` has a delegate under
  it, as well as when `DecideRequest` is assigned.
- **Response mode by content type, streaming transforms.** `GatewayResponseModeEnum` gains `Stream` and
  `ByContentType`, and `UnbufferableResponseEnum` gains `Stream`. The values are appended, so stored numbers and
  names keep their meaning, but a `switch` over either enum without a default branch no longer covers every value:
  add one. Decisions that do not use the new members behave as in v7.1.x: `StreamItemLimitBytes` defaults to
  `ResponseBufferLimitBytes`, `NotifyStreamEnd` and `BufferUnknownLength` are off, and an event transform that does
  not call `EmitBefore` or `EmitAfter` sends what it sent before. `ChunkTransforms` and `TransformChunk` are needed
  only for `Stream`. See [EMBEDDING.md, Response transforms](EMBEDDING.md#response-transforms).
- `EndpointHooksPolicy` gains `ResponseModeRules` (empty by default), stored with the rest of the `Hooks` policy and
  returned by the management API as `"ResponseModeRules": []`. A v7.1.x server reading a policy that sets it ignores
  the member. `POST /config/validate` reports invalid rules with the new code `InvalidResponseModeRule`.
- New metrics: `switchboard_response_mode_resolved_total`, hook `chunk` on the hook counters and histogram, and
  error reason `item_too_large`. Dashboards that list hook names or reasons explicitly may need the new values.
- **Raised maxima and the hook buffer budget (plan item SB-5).** `EndpointHooksPolicy.MaxDecisionBodyLimitBytes`,
  `EndpointHooksPolicy.MaxWebSocketMaxMessageBytes`, and `GatewayDecision.MaxResponseBufferLimitBytes` are now
  256 MiB (they were 16 MiB, 64 MiB, and 64 MiB). A `ResponseBufferLimitBytes` or `StreamItemLimitBytes` above
  64 MiB that a decision sets was clamped and now takes effect. These are `public const` fields, so their values
  are compiled into your assembly: code that reads them (for example to clamp its own input) keeps the old values
  until it is recompiled against 7.2.0. `GatewayBodyStateEnum` gains `OverBudget` (appended; add a default branch
  to a `switch` over it), which the hook sees only when `SwitchboardSettings.HookBuffers.MaxTotalBytes` is set and
  full. `Hooks.DecisionBodyBufferUnknownLength` (default false) is new; a v7.1.x server reading a policy that sets
  it ignores the member. New metrics `switchboard_hook_buffer_bytes` and `switchboard_hook_buffer_rejections_total`,
  and WebSocket interception verdict `over_budget`. See [EMBEDDING.md, Memory](EMBEDDING.md#memory).

Learned affinity and shared state (plan item SB-1):

- `Affinity` has three new members, `LearnedOnStoreFailure` (default `Balance`), `LearnedOnOriginUnavailable`
  (default `Forget`), and `LearnedRefreshIntervalSeconds` (default `0`). The defaults are the v7.1.x behavior. A
  positive `LearnedRefreshIntervalSeconds` that is not less than half of `LearnedTtlSeconds` is the validation error
  `InvalidLearnedRefreshInterval`. See [POLICIES.md](POLICIES.md#learned-affinity).
- An embedding application can supply the shared state store in `SwitchboardHostOptions.SharedStateStore` or
  `LearnedAffinityStore` (see [EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host)). Without one, nothing changes.
- The `SharedStateNotShared` warning now describes any store that is not shared (its text changed); its code and
  when it appears for the built-in stores did not. Match on the code, not the text.
- `GET /settings` may carry three new read-only fields, `sharedStateStoreInUse`, `learnedAffinityStoreInUse`, and
  `restartRequiredNote`, only on an instance that uses a host store. They are ignored when sent back in
  `PUT /settings`.
- New telemetry values: rejection policy `affinity_store_unavailable` and learned affinity outcome `local_fallback`.
- `SwitchboardDaemon.LearnedAffinity` (plan item SB-3) looks up, records, and forgets learned affinity entries in
  process, for a host that ends or creates sessions itself; it is purely additive. Its members throw
  `InvalidOperationException` until the daemon has started. See
  [EMBEDDING.md, Learned affinity in process](EMBEDDING.md#learned-affinity-in-process).

What is new and how to adopt it:

- **One drain deadline (plan item SB-7).** `POST /origins/{id}/drain` takes an optional body
  (`{"DeadlineMs": 60000, "CloseWebSockets": true}`) and embedding hosts call
  `SwitchboardOrigins.DrainAsync(id, new OriginDrainOptions { ... })`. The deadline replaces each endpoint's
  `Affinity.DrainTimeoutMs` and each TCP endpoint's `DrainTimeoutMs` for that drain, and with `CloseWebSockets` the
  WebSockets on the origin are closed at it. A drain without a body behaves exactly as in v7.1.x. Hosts that close
  WebSockets themselves at a deadline of their own (through `GetWebSocketConnections` on every replica) can pass
  `CloseWebSockets` instead. Mixed versions on one database: a v7.1.x instance applies the drain but ignores its
  options, so finish the upgrade before relying on the deadline. See
  [LOAD_BALANCING.md](LOAD_BALANCING.md#one-deadline-for-everything).
- **`Shutdown.CloseWebSocketsAtDrainTimeout`** (default false) closes the WebSockets still open when
  `Shutdown.DrainTimeoutMs` ends, instead of leaving them to the end of the process.
- `OriginDrainStatus` gains `DeadlineUtc` and `WebSocketConnections`, `OriginServerConfig` gains the read-only
  `DrainOptions`, and the live analytics draining-origin rows gain the same two fields. Clients that read these
  bodies with strict schemas need to accept the new members.

The [change log](../CHANGELOG.md) lists every addition.

---

## Upgrading from v7.0.x to v7.1.0

No action is required. Settings files, the management API, and the dashboard from v7.0.x keep working; pull the
`v7.1.0` images (or update the `SwitchboardApplicationProxy` NuGet package to 7.1.0) and restart. Everything new in
v7.1.0 is off until you configure it, and most of it is for applications that embed Switchboard (see
[EMBEDDING.md](EMBEDDING.md)).

Database changes, made by Switchboard at startup on SQLite and PostgreSQL:

- a new table, `request_history_tags`;
- new columns `tcp_endpoints.handler`, `tcp_session_history.peer_address`, and
  `tcp_session_history.proxy_protocol_received`.

On PostgreSQL the database user Switchboard connects with needs the right to create tables and alter them (DDL) for
that first start, as it did for earlier upgrades. If your deployment runs with a user that cannot, apply the changes
with a privileged user first or grant the rights for the upgrade.

What changes in behavior for an existing configuration:

- **A proxied `HEAD` carries the origin's `Content-Length`.** v7.0.x answered every proxied `HEAD` with
  `Content-Length: 0`; v7.1.0 relays the length the origin reported for its `HEAD` response. A client that relied on
  `0` sees the real length now.
- Nothing else on the wire changes for a configuration without hooks; the `Compat` test suite checks this against
  recordings of v7.0.1.

For code that embeds Switchboard and uses the new hooks:

- A decision that rewrites the request (`RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, or
  `ReplaceBody`) bypasses the response cache unless it sets `CacheVaryKey`; see
  [CACHING.md](CACHING.md#decision-hooks-that-rewrite-requests).
- Hook keys (`Hooks.DecisionHandler`, `Hooks.WebSocketInterceptor`, and a TCP endpoint's `Handler`) are 1 to 64
  letters, digits, `_`, `-`, `.`, or `:`.
- With `SwitchboardHostOptions.SeedDefaultAdmin = false`, a database that an earlier start seeded still holds the
  default user and the `sbadmin` credential, and the start now warns about each. Delete them, or change the password
  and revoke the credential. An `AdminToken` of only white space is refused like an empty one.

The [change log](../CHANGELOG.md) lists every addition.

---

## Upgrading from v7.0.0 to v7.0.1

v7.0.1 is a fix release. Settings files, the database schema, the management API, and the dashboard are
unchanged; pull the `v7.0.1` images (or update the `SwitchboardApplicationProxy` NuGet package to 7.0.1) and
restart.

What changes in behavior:

- On a first start (an empty database), Switchboard no longer prints a banner with the default administrator's
  password and bearer token to standard output. It logs one warning that names the account instead. The default
  credentials are the same as before (see "Default credentials" in the README). If a script read the banner to
  learn the token, use the documented default `sbadmin`, or better, set your own `Management.AdminToken`.

For code that embeds Switchboard: assigning a new `SwitchboardCallbacks` to `SwitchboardDaemon.Callbacks` after
construction now takes effect for requests that start after the assignment (in v7.0.0 it was ignored), and
assigning null installs an empty instance instead of leaving the property null.

---

## Upgrading from v6 to v7

v7 moves gateway traffic from `Webserver` to a new `Listeners` section and puts
the management API on a port of its own (9000 by default). A v6 settings file with endpoints does not start
under v7 until it has a listener. The upgrade has its own guide:
[V6_TO_V7_MIGRATION.md](V6_TO_V7_MIGRATION.md).

---

## Upgrading from v6.0.0 to v6.0.1

v6.0.1 is a fix release. Settings files, the database schema, and the management API are unchanged; pull the
`v6.0.1` images (or update the NuGet package) and restart.

What changes in behavior:

- Request and response bodies larger than 1 MiB (or than `Cache.MaxEntryBytes` for a cacheable response) are
  relayed as they arrive instead of being read into memory first, and keep their `Content-Length`. Chunked
  uploads, which v6.0.0 also read in full before forwarding, now stream too.
- `TimeoutMs` and `Timeouts.ResponseHeadersTimeoutMs` no longer limit how long a large body takes to transfer.
  If you relied on `TimeoutMs` to cut off slow uploads or downloads, set `Timeouts.IdleTimeoutMs`.
- A streamed request body is not retried on another origin once any of it was sent. Uploads up to 1 MiB are
  retried as before.
- `MaxRequestBodySize` accepts `0` (no limit) and values past 2 GiB.

For code that embeds Switchboard: `ApiEndpoint.MaxRequestBodySize` and `ApiEndpointConfig.MaxRequestBodySize`
are now `long` instead of `int`. Recompile against the new package; code that assigns the property to an
`int` needs a cast or a `long`.

---

## Migrating from v5.x to v6.0.0

v6.0.0 adds endpoint and origin policies (header rules, rate limiting, CORS, built-in API key and JWT
authentication, IP filtering, host routing, maintenance mode, WebSockets, affinity cookies, pinning, retry
and timeout refinements), moves to .NET 10, and changes several proxy defaults. Every policy is documented
field by field in [POLICIES.md](POLICIES.md); the full list of changes is in
[CHANGELOG.md](../CHANGELOG.md).

Most deployments upgrade without editing `sb.json`. You need to act if any of these apply:

| Situation | What to do |
|-----------|------------|
| Browser apps call gateway routes from another origin | Enable a global or per-endpoint `Cors` policy ([details](#cors-is-off-by-default-for-proxied-traffic)) |
| Switchboard runs behind a load balancer, CDN, or ingress | List its addresses in `Forwarding.TrustedProxies` ([details](#forwarded-headers-and-trusted-proxies)) |
| You run more than one instance and enable affinity cookies | Set the same `AffinityCookieSecret` on every instance ([details](#affinity-cookie-secret)) |
| An origin relies on Switchboard following its redirects | Have the client follow them, or point the route at the final location ([details](#origin-redirects-and-cookies)) |
| Alerts fire on `502` for slow origins | Alert on `504` as well ([details](#timeouts-return-504)) |
| You build against the NuGet package or from source | Target `net10.0` ([details](#net-100-only)) |

### Breaking changes in v6.0.0

#### .NET 10.0 only

Every project now targets `net10.0` only; the `net8.0` target has been removed. The NuGet package
(`SwitchboardApplicationProxy`) ships `net10.0` assemblies only. Install the .NET 10 runtime, or use the
`v6.0.0` Docker images. Projects that reference the package must target `net10.0`.

#### CORS is off by default for proxied traffic

In v5, every gateway response carried `Access-Control-Allow-Origin: *` and every `OPTIONS` request got a
permissive preflight. In v6, gateway routes get CORS headers only when a `Cors` policy is enabled. The
global `Cors` setting is disabled by default.

- The management API (`/_sb/v1.0/...`), `/openapi.json`, and `/swagger` keep permissive CORS, so the
  dashboard works from another origin without any change.
- When CORS is disabled, an `OPTIONS` request that matches an endpoint `OPTIONS` route is proxied to the
  origin (so an origin can implement CORS itself). Any other `OPTIONS` request gets `204` with an `Allow`
  header and no CORS headers.
- When a policy is enabled, Switchboard removes the origin's own `Access-Control-Allow-Origin`,
  `-Allow-Credentials`, and `-Expose-Headers` and sends its own. When it is disabled, the origin's CORS
  headers pass through untouched.
- Switchboard removes the web server's stock CORS default headers at startup. If you set your own values
  in `Webserver.Headers.DefaultHeaders`, values that differ from the stock ones are kept and sent on every
  response, including gateway responses.

To restore the v5 behavior for every gateway route, enable the global policy with the `*` origin.

Before (v5, no setting needed):

```json
{
  "Endpoints": [ ... ],
  "Origins": [ ... ]
}
```

After (v6):

```json
{
  "Endpoints": [ ... ],
  "Origins": [ ... ],
  "Cors": {
    "Enabled": true,
    "AllowedOrigins": [ "*" ]
  }
}
```

A narrower policy is better where you know the calling origins. `AllowCredentials` cannot be combined with
the `*` origin:

```json
"Cors": {
  "Enabled": true,
  "AllowedOrigins": [ "https://app.example.com", "https://*.example.com" ],
  "AllowCredentials": true,
  "MaxAgeSeconds": 600
}
```

An endpoint can override the global policy with its own `Cors` object. The endpoint policy replaces the
global one entirely (fields are not merged); `null` or omitted means "use the global policy", and
`"Enabled": false` opts one endpoint out of an enabled global policy:

```json
{
  "Identifier": "public-api",
  "Name": "Public API",
  "Cors": {
    "Enabled": true,
    "AllowedOrigins": [ "https://partner.example.com" ]
  }
}
```

`Cors` fields: `Enabled`, `AllowedOrigins`, `AllowedMethods` (default `GET, HEAD, POST, PUT, PATCH, DELETE,
OPTIONS`), `AllowedHeaders` (default `["*"]`), `ExposedHeaders`, `AllowCredentials`, `MaxAgeSeconds`
(default `600`). See [POLICIES.md](POLICIES.md#cors).

#### Forwarded headers and trusted proxies

v6 adds the global `Forwarding` setting and changes how forwarding headers from clients are treated:

- **`X-Forwarded-For` from untrusted peers is replaced, not appended.** Unless the connected peer is in
  `Forwarding.TrustedProxies`, the `X-Forwarded-For` sent upstream contains only the peer address.
- **`X-Forwarded-Proto`, `-Host`, and `-Port`** are now sent upstream (new in v6), and client-supplied
  values are replaced with the values Switchboard resolved.
- **`Forwarded` (RFC 7239)** is passed through only from trusted proxies and stripped otherwise.
- When a `Forwarding.SendXForwarded*` flag is `false`, a client-supplied header of that name is stripped,
  unless the peer is a trusted proxy, in which case it passes through unchanged.
- The client IP used by sticky sessions, rate limiting, IP filtering, request history, and logs is the
  connected peer unless that peer is a trusted proxy.

`TrustedProxies` is empty by default, which trusts nobody. If Switchboard sits behind a load balancer,
CDN, or ingress controller, list its addresses or CIDR ranges; otherwise every request appears to come from
the load balancer, and its chain of `X-Forwarded-For` addresses is discarded.

Before (v5, no setting existed):

```json
{
  "Endpoints": [ ... ],
  "Origins": [ ... ]
}
```

After (v6, behind a load balancer in `10.0.0.0/8`):

```json
{
  "Endpoints": [ ... ],
  "Origins": [ ... ],
  "Forwarding": {
    "TrustedProxies": [ "10.0.0.0/8" ],
    "TrustXForwardedHeaders": true,
    "TrustForwardedHeader": true,
    "SendXForwardedFor": true,
    "SendXForwardedProto": true,
    "SendXForwardedHost": true,
    "SendXForwardedPort": true
  }
}
```

Only `TrustedProxies` needs to be set; the other fields above show their defaults. Origins that read
`X-Forwarded-Proto`, `-Host`, or `-Port` now receive them; review origins that previously trusted a
client-supplied value. See [POLICIES.md](POLICIES.md#forwarding-trusted-proxies).

#### Sticky sessions remap once

Sticky sessions now use weighted rendezvous hashing instead of cumulative weight ranges. Each sticky client
may move to a different origin once after the upgrade; afterwards, ejecting, draining, adding, or ramping
one origin moves only that origin's clients. No configuration change is needed. With
`StickySessionEnabled` and no `Affinity.KeySource`, the key is still `StickySessionHeader` when set, else
the client IP.

#### Origin redirects and cookies

Requests to origins now go through a pooled `SocketsHttpHandler` with automatic redirects and the cookie
container turned off:

- A `3xx` from an origin is returned to the client instead of being followed by Switchboard.
- Origin `Set-Cookie` headers reach the client and are no longer stored and replayed by Switchboard.

If an origin relied on Switchboard following its redirects, have the client follow them, or point the
route or the origin's `HealthCheckUrl` at the final location. Health checks still follow redirects unless
`HealthCheckRules.ExpectedStatusCodes` is set.

#### Hop-by-hop response headers are stripped

`Connection`, `Keep-Alive`, `Proxy-Authenticate`, `Proxy-Connection`, `TE`, `Trailer`, and `Upgrade` from
origins no longer reach the client.

#### Timeouts return 504

An origin that times out on the last attempt now produces `504 GatewayTimeout` instead of
`502 BadGateway`. Update dashboards and alerts that treat `502` as "origin too slow". The new
`Timeouts` endpoint policy sets separate connect, response-headers, and streaming idle timeouts.

#### Gateway API key credentials cannot call the management API

Credentials have a new `ApiKeyEndpoints` field (default `[]`). A credential with a non-empty
`ApiKeyEndpoints` list is a gateway-only API key: the management API rejects its bearer token with `401`.
Credentials with an empty list (every credential that existed before the upgrade) keep working for the
management API and are never accepted as gateway API keys. Issue gateway API keys under a dedicated user
per partner or application so they are easy to find, rotate, and revoke. See
[POLICIES.md](POLICIES.md#credential-api-key-scoping).

### Upgrade steps

#### Step 1: Back up the database

The v6 schema changes are additive, but back up the database (or the SQLite file) before the first start,
as with any major upgrade.

#### Step 2: Install .NET 10 or pull the v6.0.0 images

Install the .NET 10 runtime, or update the image tags in your compose files:

| Image | v6 tag |
|-------|--------|
| `jchristn77/switchboard` | `v6.0.1` |
| `jchristn77/switchboard-ui` | `v6.0.1` |

The compose files and `sb*.json` files in `Docker/` on the main branch are for the current v7 release. For v6, take them
from the `v6.0.0` tag and set both images to `v6.0.1`; they include the new
`Forwarding`, `Cors`, `ErrorResponses`, and `AffinityCookieSecret` settings with their defaults.

#### Step 3: Start v6 once against the existing database

Startup runs idempotent schema migrations on SQLite and PostgreSQL. No manual SQL is
required. They add:

| Table | Column | Contents |
|-------|--------|----------|
| `api_endpoints` | `policies_json` | Endpoint policies as one JSON document |
| `origin_servers` | `policies_json` | Origin policies (`HealthCheckRules`, `Connection`) |
| `credentials` | `api_key_endpoints` | The credential's `ApiKeyEndpoints` list |

Existing endpoints, origins, and credentials load with default policies, which are disabled or reproduce v5
behavior except for the breaking changes above.

In v6, `sb.json` import adds only endpoints and origins that do not exist in the database yet (v7 updates them from the
file at every start and refuses API changes to them with `409`). In v6, to add
policies to an endpoint or origin that already exists, use the dashboard (the **Policies** tab of the
endpoint, or the origin editor) or the management API (`PUT /_sb/v1.0/endpoints/{guid}`,
`PUT /_sb/v1.0/origins/{guid}`).

#### Step 4: Apply the configuration changes that apply to you

Add the global settings you need to `sb.json`, or set them with `PUT /_sb/v1.0/settings` or the
dashboard's **Settings** page. `Forwarding`, `Cors`, `ErrorResponses`, and `AffinityCookieSecret` are
validated and applied without a restart.

1. **CORS:** if browsers call gateway routes cross-origin, add a global or per-endpoint `Cors` policy (see
   [above](#cors-is-off-by-default-for-proxied-traffic)).
2. **Trusted proxies:** if Switchboard runs behind a load balancer, CDN, or ingress, set
   `Forwarding.TrustedProxies` (see [above](#forwarded-headers-and-trusted-proxies)).
3. **Affinity cookie secret:** see [below](#affinity-cookie-secret).
4. **Redirects:** see [Origin redirects and cookies](#origin-redirects-and-cookies).
5. **Monitoring:** alert on `504` as well as `502`.

#### Step 5: Verify

```bash
# Server is up and reports v6.0.1
curl -H "Authorization: Bearer your-token" http://localhost:8000/_sb/v1.0/health

# Configuration, including endpoint and origin policies, is consistent
curl -X POST -H "Authorization: Bearer your-token" \
  http://localhost:8000/_sb/v1.0/config/validate

# A cross-origin preflight to a gateway route gets CORS headers (only when a Cors policy is enabled)
curl -i -X OPTIONS \
  -H "Origin: https://app.example.com" \
  -H "Access-Control-Request-Method: GET" \
  http://localhost:8000/api/users
```

`POST /config/validate` reports policy problems as `InvalidEndpointPolicy` and `InvalidOriginPolicy`.

### Affinity cookie secret

The new global `AffinityCookieSecret` signs affinity cookies (HMAC-SHA256), which endpoints issue when
`Affinity.Cookie.Enabled` is `true`. When it is `null` or empty, a random secret is generated at startup,
so cookies are not honored after a restart or by other instances, and a warning is logged if any endpoint
enables cookie affinity. Nothing changes for deployments that do not use affinity cookies.

With more than one instance, set the same value on each:

```json
{
  "AffinityCookieSecret": "a-long-random-value-shared-by-every-instance"
}
```

`GET /_sb/v1.0/settings` returns the secret masked as `********`; sending the masked value back in
`PUT /_sb/v1.0/settings` keeps the stored secret.

### New settings reference

v6 adds these top-level settings to `sb.json`. All are optional; omitted values take the defaults shown.
Nothing was renamed or removed.

```json
{
  "Forwarding": {
    "TrustedProxies": [],
    "TrustXForwardedHeaders": true,
    "TrustForwardedHeader": true,
    "SendXForwardedFor": true,
    "SendXForwardedProto": true,
    "SendXForwardedHost": true,
    "SendXForwardedPort": true
  },
  "Cors": {
    "Enabled": false,
    "AllowedOrigins": [],
    "AllowedMethods": [ "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" ],
    "AllowedHeaders": [ "*" ],
    "ExposedHeaders": [],
    "AllowCredentials": false,
    "MaxAgeSeconds": 600
  },
  "ErrorResponses": [],
  "AffinityCookieSecret": null
}
```

New optional objects on endpoints, origins, and credentials:

| Object | New fields |
|--------|------------|
| Endpoint | `Hosts`, `MatchConditions`, `HeaderRules`, `RateLimit`, `Cors`, `Affinity`, `Authentication`, `IpFilter`, `Maintenance`, `RetryPolicy`, `Timeouts`, `Compression`, `PinningRules` |
| Origin | `HealthCheckRules`, `Connection` |
| Credential | `ApiKeyEndpoints` |

Field names are the same in `sb.json` and the management API. The management API returns `400` with every
problem listed when an endpoint or origin policy is invalid, and `PUT /settings` validates `Forwarding`,
`Cors`, and `ErrorResponses` the same way. See [POLICIES.md](POLICIES.md) for every field and
[REST_API.md](REST_API.md) for the API.

The listener's HTTP/2, HTTP/3, and mutual TLS settings (`Webserver.Protocols`, `Webserver.AltSvc`,
`Webserver.Ssl.MutuallyAuthenticate`) are now documented in the README and POLICIES.md. They are Watson
settings that already passed through `sb.json`; nothing about them changed.

---

## Migrating from v3.x to v4.0

> This section describes v4 to v6, where one port (8000) carries gateway traffic and the management API. On v7, gateway
> traffic needs a `Listeners.Http` entry and the management API is on port 9000: also apply
> [V6_TO_V7_MIGRATION.md](V6_TO_V7_MIGRATION.md) to the file you build here, and use port 9000 in the `/_sb/v1.0/` commands.


### What's New in v4.0

Switchboard 4.0 introduces several major features:

- **Database Backend** - Store configuration in SQLite (the default) or PostgreSQL
- **Management REST API** - Full CRUD operations for runtime configuration
- **Web Dashboard** - React-based UI for configuration and monitoring
- **Request History** - Track and analyze requests with searchable history
- **User & Credential Management** - Multi-user access with bearer tokens
- **.NET 10.0 Support** - Now targets both .NET 8.0 and .NET 10.0

---

### Breaking Changes

#### Configuration File Changes

v4.0 adds new top-level configuration sections. Existing v3.x configurations will continue to work, but won't have access to new features until updated.

**New sections in `sb.json`:**

```json
{
  "Database": { ... },      // NEW: Database backend
  "Management": { ... },    // NEW: Management API
  "RequestHistory": { ... } // NEW: Request tracking
}
```

#### API Endpoint Configuration

The `Endpoints` array structure remains compatible. However, when using the database backend, endpoint configuration is stored in the database and, through v6, the JSON `Endpoints` array is only used for initial seeding. Since v7, the settings file stays the source of truth for the resources it defines.

#### Origin Server Configuration

The `Origins` array structure remains compatible. New optional fields have been added for request history capture:

```json
{
  "CaptureRequestBody": false,
  "CaptureResponseBody": false,
  "CaptureRequestHeaders": true,
  "CaptureResponseHeaders": true,
  "MaxCaptureRequestBodySize": 65536,
  "MaxCaptureResponseBodySize": 65536
}
```

---

### Migration Steps

#### Step 1: Update Configuration File

Add the new sections to your `sb.json`:

```json
{
  "Logging": { ... },
  "Endpoints": [ ... ],
  "Origins": [ ... ],
  "BlockedHeaders": [ ... ],
  "Webserver": { ... },

  "Database": {
    "Type": "Sqlite",
    "Filename": "./data/switchboard.db"
  },
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-secure-token",
    "RequireAuthentication": true
  },
  "RequestHistory": {
    "Enable": true,
    "RetentionDays": 7
  }
}
```

#### Step 2: Create Data Directory

If using SQLite, create a directory for the database:

```bash
mkdir data
```

#### Step 3: Start Switchboard

Start Switchboard normally. On first startup with the database enabled:

1. Database tables are created automatically
2. Existing `Endpoints` and `Origins` from JSON are imported into the database
3. A default admin user is created (if the database has no users): username `admin`, email
   `admin@switchboard`, password `password`, and a credential with the bearer token `sbadmin`. Change the
   password and token before exposing Switchboard

#### Step 4: Verify Migration

```bash
# Check health
curl -H "Authorization: Bearer your-token" http://localhost:8000/_sb/v1.0/health

# List imported origins
curl -H "Authorization: Bearer your-token" \
  http://localhost:8000/_sb/v1.0/origins

# List imported endpoints
curl -H "Authorization: Bearer your-token" \
  http://localhost:8000/_sb/v1.0/endpoints
```

#### Step 5: (Optional) Remove JSON Configuration

After verifying the database contains your configuration, you can optionally remove the `Endpoints` and `Origins` arrays from `sb.json`. The database becomes the source of truth. On v7, each resource you remove stays in the database, becomes editable through the API, and is named in a startup warning.

---

### Database Configuration

Switchboard supports two databases: **SQLite** (the default) and **PostgreSQL**. MySQL and SQL Server were
removed in v6.0.0. If you run Switchboard on MySQL or SQL Server, move your configuration to SQLite or
PostgreSQL before upgrading: Switchboard does not convert data between databases, and a settings file that
still names `Mysql` or `SqlServer` stops the server at startup.

#### SQLite (Default)

Best for: Single-server deployments, development, small to medium workloads.

```json
{
  "Database": {
    "Type": "Sqlite",
    "Filename": "./data/switchboard.db"
  }
}
```

#### PostgreSQL

Best for: Production deployments with complex query requirements.

```json
{
  "Database": {
    "Type": "Postgres",
    "Hostname": "localhost",
    "Port": 5432,
    "DatabaseName": "switchboard",
    "Username": "switchboard",
    "Password": "your-password",
    "Ssl": false,
    "TrustServerCertificate": false
  }
}
```

**Setup:**

```sql
CREATE USER switchboard WITH PASSWORD 'your-password';
CREATE DATABASE switchboard OWNER switchboard;
```

#### Using Connection Strings

For advanced scenarios, you can provide a full connection string:

```json
{
  "Database": {
    "Type": "Postgres",
    "ConnectionString": "Host=myserver;Port=5432;Database=switchboard;Username=myuser;Password=mypassword;SSL Mode=Require"
  }
}
```

When `ConnectionString` is provided, it takes precedence over individual parameters.

---

### Management API Configuration

#### Full Configuration

```json
{
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-secure-token",
    "RequireAuthentication": true
  }
}
```

#### Settings Reference

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Enable` | boolean | `true` | Enable the Management API |
| `BasePath` | string | `"/_sb/v1.0/"` | Base path for API endpoints |
| `AdminToken` | string | `"sbadmin"` | Initial admin bearer token |
| `RequireAuthentication` | boolean | `true` | Require authentication for API access |

#### Security Recommendations

1. **Use a strong AdminToken** - Generate a random token:
   ```bash
   openssl rand -base64 32
   ```

2. **Enable HTTPS** - Always use SSL in production

3. **Restrict network access** - Use firewall rules to limit access to the Management API

4. **Rotate tokens regularly** - Use the API to create new credentials and disable old ones

---

### Request History Configuration

#### Full Configuration

```json
{
  "RequestHistory": {
    "Enable": true,
    "CaptureRequestBody": false,
    "CaptureResponseBody": false,
    "CaptureRequestHeaders": true,
    "CaptureResponseHeaders": true,
    "MaxRequestBodySize": 65536,
    "MaxResponseBodySize": 65536,
    "RetentionDays": 7,
    "MaxRecords": 100000,
    "CleanupIntervalSeconds": 3600
  }
}
```

#### Settings Reference

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Enable` | boolean | `true` | Enable request history capture |
| `CaptureRequestBody` | boolean | `false` | Store request bodies |
| `CaptureResponseBody` | boolean | `false` | Store response bodies |
| `CaptureRequestHeaders` | boolean | `true` | Store request headers |
| `CaptureResponseHeaders` | boolean | `true` | Store response headers |
| `MaxRequestBodySize` | integer | `65536` | Max request body size to capture (bytes) |
| `MaxResponseBodySize` | integer | `65536` | Max response body size to capture (bytes) |
| `RetentionDays` | integer | `7` | Days to retain history (0 = unlimited) |
| `MaxRecords` | integer | `100000` | Max records to retain (0 = unlimited) |
| `CleanupIntervalSeconds` | integer | `3600` | Cleanup interval (60-86400 seconds) |

#### Performance Considerations

- **Body capture** significantly increases storage usage
- Set appropriate `MaxRequestBodySize` and `MaxResponseBodySize` limits
- Use `RetentionDays` and `MaxRecords` to prevent unbounded growth
- Monitor database size in production

---

### Configuration Reference

#### Complete v4.0 Configuration Example

```json
{
  "Logging": {
    "LogDirectory": "./logs/",
    "LogFilename": "switchboard.log",
    "ConsoleLogging": true,
    "MinimumSeverity": 1
  },

  "Database": {
    "Type": "Sqlite",
    "Filename": "./data/switchboard.db"
  },

  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "your-secure-token",
    "RequireAuthentication": true
  },

  "RequestHistory": {
    "Enable": true,
    "CaptureRequestBody": false,
    "CaptureResponseBody": false,
    "CaptureRequestHeaders": true,
    "CaptureResponseHeaders": true,
    "RetentionDays": 7,
    "MaxRecords": 100000
  },

  "Endpoints": [],
  "Origins": [],

  "BlockedHeaders": [
    "connection",
    "host",
    "transfer-encoding"
  ],

  "Webserver": {
    "Hostname": "*",
    "Port": 8000,
    "Ssl": {
      "Enable": false
    }
  }
}
```

#### Docker Compose Files

Pre-configured compose files are available in the `Docker/` directory:

| File | Database | Config File |
|------|----------|-------------|
| `compose.sqlite.yaml` | SQLite | `sb.sqlite.json` |
| `compose.postgres.yaml` | PostgreSQL | `sb.postgres.json` |

Example:

```bash
cd Docker
docker compose -f compose.sqlite.yaml up -d
```

---

## Troubleshooting

### Database Connection Issues

**SQLite:**
- Ensure the directory exists and is writable
- Check file permissions

**PostgreSQL:**
- Verify hostname and port are correct
- Check firewall rules
- Verify user credentials
- Test connection with database client first

### Migration Not Working

1. Check Switchboard logs for errors
2. Verify JSON syntax in `sb.json`
3. Ensure database is accessible
4. Check that `Database.Type` matches your database

### Management API Returns 401

1. Verify `Authorization: Bearer <token>` header is set
2. Check that token matches `Management.AdminToken`
3. Verify `Management.Enable` is `true`
4. Check if credential has expired
5. In v6.0.0 and later, check that the credential has an empty `ApiKeyEndpoints` list. Credentials scoped
   as gateway API keys are rejected by the management API

### Request History Empty

1. Verify `RequestHistory.Enable` is `true`
2. Check that database is configured
3. Make requests through the proxy (not directly to origins)
4. Verify endpoint routes are configured correctly

### Browser Reports a CORS Error After Upgrading to v6

Gateway routes no longer send CORS headers by default. Enable a global or per-endpoint `Cors` policy that
lists the calling origin (see [CORS is off by default for proxied traffic](#cors-is-off-by-default-for-proxied-traffic)).
The management API, `/openapi.json`, and `/swagger` are not affected.

### Client IP Is the Load Balancer's Address After Upgrading to v6

`X-Forwarded-For` is only read from trusted proxies. Add the load balancer's addresses or CIDR range to
`Forwarding.TrustedProxies` (see [Forwarded headers and trusted proxies](#forwarded-headers-and-trusted-proxies)).
IP filters, rate limits, and sticky sessions keyed on the client IP depend on this.

### Affinity Cookies Are Ignored After a Restart or by Another Instance

`AffinityCookieSecret` is not set, so each process signs cookies with its own random secret. Set the same
value on every instance (see [Affinity cookie secret](#affinity-cookie-secret)).

---

## Getting Help

- **Documentation**: See [README.md](../README.md) and the other files in `docs/`
- **REST API Reference**: [REST_API.md](REST_API.md)
- **Policy Reference**: [POLICIES.md](POLICIES.md)
- **Dashboard Guide**: [DASHBOARD-GUIDE.md](DASHBOARD-GUIDE.md)
- **Issues**: [GitHub Issues](https://github.com/jchristn/switchboard/issues)
