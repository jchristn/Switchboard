# TLS and Gateway Improvements Plan

Candidate capabilities for Switchboard, centered on automatic TLS and rounded out by gateway features that close
items on the README's "What It Doesn't Do" list or partial cells in the comparison table. Nothing here is
committed work; each item needs its own design pass before implementation.

Scoring:

- **Value** (1-10): how much the item matters to users, closes a documented gap, or opens a new use case.
- **Simplicity** (1-10): how easy it is to build and integrate. 10 is a small, self-contained change; 1 is a
  large change across subsystems.
- **Total**: Value + Simplicity. Ties are ordered by Value.

## Status

Built in **v7.4.0** (branch `v7.4.0-standalone-improvements`): every item that could be done by itself, and group B.
Group A is paused (see Grouping below).

| # | Item | Status |
|---|---|---|
| 1 | Forward authentication | ✅ Done in 7.4.0 |
| 2 | On-demand TLS | ✅ Done in 7.4.0 (group A, with per-name certificates chosen by SNI) |
| 3 | DNS-01 challenges and wildcard certificates | ✅ Done in 7.4.0 |
| 4 | Access log and history redaction | ✅ Done in 7.4.0 |
| 5 | Hash-based load balancing | ✅ Done in 7.4.0 (with `FirstAvailable`) |
| 6 | Static response and redirect endpoints | ✅ Done in 7.4.0 (endpoint `Action`: `Respond`, `Redirect`) |
| 7 | Native Prometheus scrape endpoint | ✅ Done in 7.4.0 |
| 8 | HTTP Basic authentication | ✅ Done in 7.4.0 |
| 9 | OCSP stapling and certificate lifecycle hardening | 🟡 Partly done in 7.4.0: ACME Renewal Information and revocation-triggered renewal; OCSP stapling blocked on Watson |
| 10 | DNS SRV discovery and hold-until-available | ✅ Done in 7.4.0 |
| 11 | Command-line quick proxy and config validation | ✅ Done in 7.4.0 |
| 12 | Origin response interception | ✅ Done in 7.4.0 (endpoint `ResponseRules`) |
| 13 | Composable match expressions | ✅ Done in 7.4.0 |
| 14 | Internal certificate authority | ✅ Done in 7.4.0 (group A); the ACME directory for other servers is not built |

## v7.4.0 release progress

| Step | State |
|---|---|
| Build the 10 standalone items (code, management API, OpenAPI, dashboard in 14 languages, Postman, docs, tests) | ✅ Done |
| Merge all five work branches into `v7.4.0-standalone-improvements` | ✅ Done |
| Unit suites after the merges | ✅ 2207 / 2207 pass |
| Dashboard lint, i18n check, tests | ✅ Pass (1052 / 1052 tests) |
| API docs and Postman coverage, Grafana query check, embedding guide check | ✅ Pass |
| Version 7.4.0, package release notes and API markers, CHANGELOG, README, Docker Hub notes, compose tags | ✅ Done |
| Full integration suite on SQLite | ✅ 4003 total, 3990 pass, 0 fail, 13 skipped (HTTP/3 on macOS, PepperX, Release-only) |
| Full suite on PostgreSQL (the new `request_history.redactions` migration) | ✅ 4003 total, 3977 pass, 0 fail, 26 skipped |
| Build server and dashboard Docker images locally (no push) and start the local stack | ✅ Done (review stack on ports 13000, 18000, 19000, 13001) |
| Live smoke test of every feature over real HTTP (hash, match, Basic, forward auth, wait for origin, redaction, `/metrics`) | ✅ Pass |
| Consistency audit: server vs Postman, OpenAPI, docs, dashboard client, C# client; body checks added to `check-api-docs.py` | ✅ Done (15 Postman bodies, docs that claimed case-insensitive bodies, broken README `sb.json` samples, OpenAPI field names and missing schemas, a dashboard settings-save bug) |
| UX pass as a user (new editors, light and dark, desktop and phone widths) | ✅ Done; fixed match condition rows squeezed in the modal, the policy nav label breaking mid-word, the Basic user row, the stretched Redacted badge, the cramped SRV fields |
| Visual QA script | ✅ 386 screenshots, 0 findings |
| Management API fixes: `Database.Type` returned as a name (was a number, which the dashboard could not show or save); API origins default to a `GET` health check and healthy threshold 2, like the settings file | ✅ Done (server, schema defaults, dashboard, REST docs, CHANGELOG, MIGRATION, new `V74Unit_ApiConsistency` and `V74Int_ApiConsistency` suites) |
| Origin create and edit dialog: 95% of the screen, a section list with one section at a time, two-column fields | ✅ Done (dashboard tests 1059 / 1059) |
| Rebuild, rerun every check after the fixes, rebuild the local images | ✅ Done; three schema unit tests updated for computed `readOnly` properties |
| Security: `Microsoft.Bcl.Cryptography` pinned to 10.0.16 (CVE-2026-128145); Docker images built on .NET runtime 10.0.16 | ✅ Done |
| Group B: static response and redirect endpoints (6) and response rules (12), end to end | ✅ Merged; unit 2226 / 2226, new suites 36 / 36, Compat unchanged, dashboard 1081 / 1081, live demo on the review stack, UX pass (two spacing and heading fixes) |
| Full suite on SQLite after the group B merge | ✅ 4043 total, 4027 pass, 13 skipped; 3 failures fixed or cleared: a group B test checked a metric before it was recorded (fixed, 19 / 19 three times), two TCP cases failed under load during image builds (72 / 72 on rerun) |
| Group A: Watson 8.1.0 (`Settings.Ssl.CertificateSelector`, per-handshake certificate selection by SNI) | ✅ Released by the owner to NuGet (commit `5403102` on Watson `main`) |
| Group A: per-host-name certificate store, SNI selection, on-demand TLS (2), internal CA (14) in Switchboard | ✅ Merged; unit 2247 / 2247, certificate suites 29 / 29 (Pebble case ran), Compat unchanged, API docs 127 routes 0 gaps, dashboard 1112 / 1112, i18n 5680 keys; two bugs found and fixed by the local stack (ACME account insert race, duplicate on-demand certificate for names the listener certificate covers) |
| Docs: a how-to guide for enabling automatic TLS and certificates (Let's Encrypt HTTP-01, wildcard DNS-01, on-demand TLS, internal CA and trusting its root, bring your own certificate, renewal and ARI, several instances, dashboard, management API, troubleshooting), linked from README, DASHBOARD-GUIDE, and MIGRATION | ✅ Done: `docs/CERTIFICATES.md` (10 settings snippets pass `validate`), linked from README, DASHBOARD-GUIDE, MIGRATION, POLICIES |
| Local automatic-TLS test setup (`Docker/` compose with Pebble and challtestsrv: HTTP-01, DNS-01 wildcard, on-demand with an ask service, internal CA), with a step-by-step README so the owner can test it without a public domain | ✅ Done: `Docker/tls-local/` (every README command run from a clean start) |
| Full suite on PostgreSQL after the group B merge | ✅ 4043 total, 2 failures: a new test assumed SQLite (fixed), and the cache stale-while-revalidate case, a timing flake that predates group B (2 of 6 runs failed on the commit before it); its freshness window was widened |
| Review stack: rebuilt images, HTTPS listener on port 19443 with per-name certificates, on-demand for `*.localtest.me`, and the internal CA; UX pass of the Certificates page and settings | ✅ Done; fixed the Renews column, which was always empty (new computed `RenewalDueUtc` on certificate records) |
| Full suites on SQLite and PostgreSQL after the group A merge | ✅ SQLite 4072 total, 0 failures; PostgreSQL 4072 total, 1 failure: a TCP close-reason case where the health check marked the refusing origin unhealthy first (`NoHealthyOrigin`), no TCP code changed in 7.4.0, 23 / 23 on three reruns |
| Publish Docker images (`jchristn77/switchboard:v7.4.0`, `switchboard-ui:v7.4.0`) and the NuGet package (`scripts/pack-release.sh`) | ⏳ Owner (not done by Claude) |

## Grouping

**Can be done by themselves** (all built in 7.4.0): 1, 3, 4, 5, 7, 8, 9, 10, 11, 13.

**Need to be done with others for real value:**

- **Group A, certificates per host name: items 2 and 14.** Both need a shared foundation that is not an item of its
  own: certificates stored per host name instead of one certificate for at most 100 names, the certificate chosen by
  SNI during the handshake (likely a Watson change: an SNI selection callback, async for on-demand issuance), and an
  issuer abstraction (ACME, internal, or both by rule). On-demand TLS (2) is what makes the foundation worth building;
  the internal CA (14) reuses it. Follow with the remaining part of item 9 once many certificates exist.
- **Group B, endpoint actions: items 6 then 12.** Item 6 (static responses and redirects) is useful alone; item 12's
  replacement actions are item 6's actions, so build 6 first and 12 on top of it.

## What is left

1. Group A follow-ups:
   - The internal CA as an ACME directory for other servers (the rest of item 14) is not built.
   - Changing `Certificates` needs a restart (no hot apply, no restart route).
   - Automatic TLS against a real public domain (Let's Encrypt staging, then production) has been tested only against
     Pebble locally; try it on a real host with `docs/CERTIFICATES.md`.
   - The 13 non-English translations of the certificate screens were machine-written and spot-checked only.
2. Owner testing of automatic TLS: `Docker/tls-local/README.md` (every path against Pebble, no public domain), and the
   review stack's HTTPS listener (port 19443, internal CA and on-demand).
3. Group B follow-ups: response rules match status and headers only (no body inspection); `Forward` sends to one
   named origin once, with no selection, retry, or failover, and is skipped for a streamed request body. History
   tags and the `Template` `ErrorResponses` override are covered by unit tests only, and gRPC and WebSocket exclusion
   is untested. Switching an endpoint to `Respond` or `Redirect` in the dashboard removes its origin mappings after a
   warning in the form, with no separate confirmation.
4. OCSP stapling (rest of 9): Watson 8.1.0's `CertificateSelector` returns a caller-built
   `SslStreamCertificateContext`, so Switchboard can now build one with stapling (`offline: false`); not done. Low priority now that Let's Encrypt has ended OCSP.
5. Follow-ups noted while building 7.4.0:
   - DNS-01 providers Cloudflare and Route 53 are tested against recorded request and response shapes only, not the
     live APIs; Azure DNS is not built in (use the webhook or an `IDnsProvider`).
   - `Acme.UseRenewalInfo` defaults to false (off-by-default rule for a minor release); consider turning it on by
     default in a later release.
   - TCP connections do not wait for an origin (`WaitForOriginMs` is HTTP only); SRV weights are ignored by
     `RoundRobin`, `Random`, `FirstAvailable`, and `LatencyBased`.
   - Redaction does not cover TCP session history, management history (masked separately), or the completion
     summaries and hook contexts given to embedding applications.
   - Forward authentication cannot target a configured origin (URL only) and has no fail-open option.
   - The management OpenAPI document lists `GET /metrics` even when the Prometheus endpoint is off.
6. Management API contract questions found by the consistency audit (behavior unchanged in 7.4.0, documented as is):
   - Create and update bodies are read case-sensitively (PascalCase) and unknown keys are dropped without an error, so a
     camelCase body succeeds with defaults. Consider rejecting unknown keys or reading names case-insensitively.
   - `PUT /settings` replaces the whole tree: sections left out of the body return to their defaults (including
     `Management.AdminToken`), except the few kept when absent.
   - `POST /config/validate` with a camelCase body validates the stored configuration without saying so.

## Summary

| # | Item | Description | Value | Simplicity | Total |
|---|---|---|---|---|---|
| 1 | [Forward authentication](#1-forward-authentication) | Before proxying, send a subrequest to an external auth service; allow, deny, or redirect from its answer, and copy chosen headers onto the origin request | 8 | 7 | 15 |
| 2 | [On-demand TLS](#2-on-demand-tls) | Obtain a certificate during the first TLS handshake for a host name not configured in advance, gated by an "ask" check | 9 | 5 | 14 |
| 3 | [DNS-01 challenges and wildcard certificates](#3-dns-01-challenges-and-wildcard-certificates) | Prove domain control with DNS TXT records, enabling `*.example.com` certificates and hosts not reachable on port 80 | 9 | 5 | 14 |
| 4 | [Access log and history redaction](#4-access-log-and-history-redaction) | Configurable rules to delete, hash, mask, or regex-replace headers, query values, and client IPs before they are logged or stored | 7 | 7 | 14 |
| 5 | [Hash-based load balancing](#5-hash-based-load-balancing) | Stateless consistent-hash policies on client IP, URI, query value, header, or cookie, plus a "first available" policy | 6 | 8 | 14 |
| 6 | [Static response and redirect endpoints](#6-static-response-and-redirect-endpoints) | Endpoints that answer with a fixed status, headers, and body, or a redirect, without an origin | 6 | 8 | 14 |
| 7 | [Native Prometheus scrape endpoint](#7-native-prometheus-scrape-endpoint) | Serve `/metrics` in Prometheus text format directly, with no OTLP collector in between | 5 | 8 | 13 |
| 8 | [HTTP Basic authentication](#8-http-basic-authentication) | Endpoint authentication with user names and hashed passwords | 4 | 9 | 13 |
| 9 | [OCSP stapling and certificate lifecycle hardening](#9-ocsp-stapling-and-certificate-lifecycle-hardening) | Staple cached OCSP responses, honor ACME Renewal Information (ARI), and replace revoked certificates | 7 | 5 | 12 |
| 10 | [DNS SRV discovery and hold-until-available](#10-dns-srv-discovery-and-hold-until-available) | Expand an origin from SRV records, and optionally hold a request briefly until an origin becomes available instead of failing at once | 6 | 6 | 12 |
| 11 | [Command-line quick proxy and config validation](#11-command-line-quick-proxy-and-config-validation) | One-line `--from`/`--to` proxy mode and a `validate` command that checks `sb.json` without starting | 4 | 8 | 12 |
| 12 | [Origin response interception](#12-origin-response-interception) | Match an origin's response by status or header and replace it with a template, a static response, or a call to another origin | 6 | 5 | 11 |
| 13 | [Composable match expressions](#13-composable-match-expressions) | AND/OR/NOT groups and regular expressions over existing match conditions, without a scripting language | 6 | 5 | 11 |
| 14 | [Internal certificate authority](#14-internal-certificate-authority) | A built-in CA that issues certificates for `localhost`, private names, and internal hosts, optionally exposed as an ACME directory | 5 | 4 | 9 |

---

## 1. Forward authentication

**Value 8 · Simplicity 7 · Total 15**

**Status:** ✅ Done in 7.4.0 (`Authentication.ForwardAuth`).

**What.** A new endpoint authentication mode. For each request, Switchboard sends a subrequest (method, path,
selected headers, client IP) to a configured auth URL. A `2xx` answer lets the request through, and configured
headers from that answer (for example `X-User`, `X-Groups`, `Remote-Email`) are copied onto the origin request. Any
other status (typically `401`, `403`, or a `302` to a login page) is returned to the client as is.

**Why.** It gives OIDC, SAML, and single sign-on through existing identity proxies without Switchboard issuing
tokens, which addresses the "OAuth flows or token issuance" gap. It is a common deployment pattern and a frequent
first question from teams evaluating a gateway.

**Design sketch.**

- `EndpointAuthenticationPolicy` gains a `ForwardAuth` mode: `Url`, `Method`, `RequestHeaders` (allow-list to
  send), `ResponseHeaders` (allow-list to copy upstream), `TimeoutMs`, `TrustForwardedHeaders`, and an optional
  short-lived cache keyed by a credential header or cookie.
- Send `X-Forwarded-Method`, `X-Forwarded-Proto`, `X-Forwarded-Host`, `X-Forwarded-Uri`, and `X-Forwarded-For`.
- Strip any client-supplied copies of the copied response headers so a client cannot forge `X-User`.
- Reuse the origin HTTP client stack (TLS settings, timeouts) for the subrequest.
- Record the auth outcome and latency in request history and analytics.

**Open questions.** Whether the auth service can be an existing origin (gaining health checks and balancing) or
only a URL; whether a failing auth service fails closed (default) or can be configured to fail open.

---

## 2. On-demand TLS

**Value 9 · Simplicity 5 · Total 14**

**Status:** ✅ Done in 7.4.0 (group A): `Certificates.OnDemand`, gated by `AllowedNames`, an `AskUrl`, and a host hook; per-name certificates chosen by SNI through Watson 8.1.0's certificate selector. Guide: `docs/CERTIFICATES.md`.

**What.** When a TLS handshake arrives for a host name that has no certificate, Switchboard asks a configured
check whether the name is allowed, obtains a certificate for it through ACME during the handshake, stores it, and
serves it. Later handshakes use the stored certificate, and it renews like any other.

**Why.** It is the standard way for SaaS products to serve customers' own domains: the customer points a CNAME at
the service and HTTPS works with no operator action. Today Switchboard issues one certificate covering at most 100
configured names, which does not scale to customer domains.

**Design sketch.**

- Move from one SAN certificate to per-name (or per-group) certificates in `AcmeStore`, keyed by host name, so
  issuing a new name does not reissue the shared certificate.
- Select the certificate per SNI at handshake time. Watson exposes `ServerCertificateProvider`; this likely needs a
  Watson change to accept an SNI-based selection callback (`SslServerAuthenticationOptions.ServerCertificateSelectionCallback`
  or an async `ServerOptionsSelectionCallback`, which is required to await issuance).
- `AcmeSettings.OnDemand`: `Enable`, `AskUrl` (a `GET ?domain=` that must return `200`), and for embedders a
  `Func<string, Task<bool>>` hook. Never issue without an ask check: without it, anyone can make Switchboard
  request certificates for arbitrary names and exhaust ACME rate limits.
- Rate limits on issuance (per minute and concurrent), a negative cache for refused and failed names, and
  coalescing so concurrent handshakes for the same new name wait on one order.
- Works with HTTP-01 (the name already points at Switchboard) and later DNS-01 (item 3).

**Open questions.** Whether to cap the number of stored certificates and evict unused ones; how the dashboard lists
thousands of certificates.

---

## 3. DNS-01 challenges and wildcard certificates

**Value 9 · Simplicity 5 · Total 14**

**Status:** ✅ Done in 7.4.0 (`Acme.ChallengeType`, `Acme.Dns`; Cloudflare, Route 53, RFC 2136, webhook, `IDnsProvider`). Azure DNS not built in.

**What.** Answer ACME challenges by publishing a `_acme-challenge` TXT record through a DNS provider's API. This
allows wildcard names (`*.example.com`) and certificates for hosts that are not reachable from the internet on
port 80.

**Why.** It is listed in "What It Doesn't Do", and `AcmeSettings.HostNames` currently drops wildcard names with a
warning. Wildcards matter for multi-tenant subdomains and for keeping the certificate count low.

**Design sketch.**

- `IAcmeChallengeProvider` already anticipates this: add a `Dns01ChallengeProvider` that computes the TXT value
  (base64url SHA-256 of the key authorization) and delegates record changes to an `IDnsProvider`
  (`CreateTxtAsync`, `DeleteTxtAsync`).
- Built-in providers: Cloudflare, AWS Route 53, Azure DNS, and RFC 2136 (dynamic DNS update with TSIG), which
  covers BIND, PowerDNS, and Windows DNS. Embedders register their own `IDnsProvider`.
- Wait for propagation before asking the ACME service to validate: poll the zone's authoritative name servers for
  the TXT value, with a configurable timeout, and support CNAME delegation of `_acme-challenge`.
- `AcmeSettings` gains `ChallengeType` (`Http01`, `Dns01`, or `Auto` per name, with wildcards forcing DNS-01) and a
  `Dns` section for the provider and its credentials. Credentials are secrets: encrypted at rest and masked in the
  management API.

**Open questions.** Which providers to ship first; whether provider packages live in Core or in separate NuGet
packages to keep Core's dependencies small.

---

## 4. Access log and history redaction

**Value 7 · Simplicity 7 · Total 14**

**Status:** ✅ Done in 7.4.0 (`RequestHistory.Redaction`, `History.Redaction`). No new default rules: credential headers were already stored as `[redacted]`.

**What.** Rules applied before request data is written to request history, logs, and OpenTelemetry: delete a
field, replace it with a hash, mask an IP address to a prefix (for example `/24` or `/64`), or replace a regex
match.

**Why.** Request history captures headers. Compliance reviews (GDPR, HIPAA, PCI) often require that credentials and
personal data never reach storage, and that client IPs are truncated.

**Design sketch.**

- `HistoryPolicy` (and a global default in `RequestHistorySettings`) gains `Redaction`: a list of rules with a
  target (`RequestHeader`, `ResponseHeader`, `QueryParameter`, `ClientIp`, `Path`), a name or pattern, and an action
  (`Delete`, `Hash` with a configured salt, `Mask` with prefix lengths, `Replace` with regex and replacement).
- Sensible defaults: `Authorization`, `Cookie`, `Set-Cookie`, and `Proxy-Authorization` are already candidates for
  redaction by default.
- Apply once when the history record is built, so every sink sees the same redacted values.
- Mark redacted fields in the dashboard so operators know a value was removed rather than absent.

---

## 5. Hash-based load balancing

**Value 6 · Simplicity 8 · Total 14**

**Status:** ✅ Done in 7.4.0 (`Hash` with `LoadBalancingKey`, and `FirstAvailable`; HTTP and TCP).

**What.** New load-balancing modes that pick an origin by hashing a request attribute: client IP, URI, a query
parameter, a header, or a cookie. Also a "first available" mode that always prefers the first healthy origin in
order.

**Why.** Affinity and pinning use learned state or explicit tables. A consistent hash needs no state, is the same on
every instance without shared storage, and keeps cache locality for origins that cache by key. "First available"
gives simple active/passive failover without priority tiers.

**Design sketch.**

- Use rendezvous (highest random weight) hashing, so when an origin leaves or joins only its share of keys move,
  and origin weights fit in naturally.
- Reuse `RequestKeySourceEnum` and the key name from `AffinityPolicy` for the hash input, so configuration looks
  the same.
- Unhealthy or drained origins are skipped by moving to the next-ranked origin for that key.
- Add the modes to `LOAD_BALANCING.md`, the dashboard selector, and the benchmark arms.

---

## 6. Static response and redirect endpoints

**Value 6 · Simplicity 8 · Total 14**

**Status:** ✅ Done in 7.4.0: endpoint `Action` (`Proxy`, `Respond`, `Redirect`) with templated bodies, headers, and `Location`; endpoints that answer without an origin take no mappings (`400 InvalidEndpointAction`).

**What.** An endpoint type that needs no origin: it answers with a configured status, headers, and body (templated
like error templates), or with a redirect (`301`, `302`, `307`, `308`) to a templated URL.

**Why.** It covers `/robots.txt`, `/.well-known/security.txt`, retired API versions (`410 Gone`), vanity URLs, and
apex-to-`www` redirects without running an origin for them.

**Design sketch.**

- Endpoint gains `Action`: `Proxy` (default), `Respond`, or `Redirect`, with `Respond { StatusCode, Headers, Body,
  ContentType }` and `Redirect { StatusCode, Location, PreserveQuery }`.
- Reuse the maintenance and error template rendering, including the placeholders it already supports, and route
  captures such as `{*rest}`.
- Policies (auth, rate limits, IP filters, CORS) still apply, so a static endpoint can be protected.
- Validation: `Respond` and `Redirect` endpoints must not list origins.

---

## 7. Native Prometheus scrape endpoint

**Value 5 · Simplicity 8 · Total 13**

**Status:** ✅ Done in 7.4.0 (`Telemetry.Metrics.Prometheus`, in-house exporter, no new dependency).

**What.** An optional `/metrics` endpoint on the management listener (or a separate port) that serves the existing
OpenTelemetry metrics in Prometheus text format.

**Why.** Many teams run Prometheus without an OpenTelemetry collector. Today they need the collector from the
Docker Compose stack to get metrics.

**Design sketch.**

- Add the OpenTelemetry Prometheus exporter alongside the OTLP exporter, so instruments are defined once.
- Serve it from the existing Watson management server rather than the exporter's own HTTP listener, to avoid
  another port and to apply management authentication when configured.
- `TelemetryMetricsSettings.Prometheus`: `Enable`, `Path`, `RequireAuthentication`.

**Open questions.** The ASP.NET Core and HttpListener exporter packages do not plug into Watson directly; a small
adapter that formats a collected metrics snapshot may be simpler.

---

## 8. HTTP Basic authentication

**Value 4 · Simplicity 9 · Total 13**

**Status:** ✅ Done in 7.4.0 (`Authentication.Basic`, `POST /auth/basic/hash`).

**What.** An endpoint authentication mode that accepts `Authorization: Basic` with user names and passwords hashed
with a modern algorithm (bcrypt, scrypt, or PBKDF2).

**Why.** It is common for internal tools, staging sites, and quick protection of a dashboard. It completes the set of
built-in authentication modes.

**Design sketch.**

- `EndpointAuthenticationPolicy` gains `Basic`: `Realm` and a list of users with password hashes, or a reference to
  existing Switchboard credentials.
- Constant-time comparison, a cache of verified hashes (hash verification is deliberately slow), and the
  `WWW-Authenticate` challenge on `401`.
- A management API helper (and dashboard field) to hash a password so plaintext never enters `sb.json`.

---

## 9. OCSP stapling and certificate lifecycle hardening

**Value 7 · Simplicity 5 · Total 12**

**Status:** 🟡 Partly done in 7.4.0: ACME Renewal Information (`Acme.UseRenewalInfo`) with revocation-triggered renewal and `replaces`. OCSP stapling is blocked on Watson (see What is left).

**What.** Staple OCSP responses to TLS handshakes, cache them (in the database, shared by instances), keep serving a
valid cached response through responder outages, renew using ACME Renewal Information (ARI) when the CA offers it,
and replace a certificate as soon as it is found revoked.

**Why.** It gives faster handshakes and better privacy for clients, and recovery from mass revocations without an
operator. Certificates are already stored encrypted in the database and shared by instances; this extends that
shared lifecycle.

**Design sketch.**

- .NET can staple when the certificate context is built with `SslStreamCertificateContext.Create(..., offline: false)`
  on Linux; confirm behavior per platform and whether Watson's `ServerCertificateProvider` exposes the context.
- Store the latest OCSP response with the certificate record in `AcmeStore`; refresh at half its validity.
- ARI: query the CA's `renewalInfo` endpoint for each certificate and renew within the suggested window, falling
  back to `RenewBeforeDays`.
- On a `revoked` status, trigger renewal immediately.
- Note: some public CAs are winding down OCSP in favor of short-lived certificates and CRLs. Prioritize ARI and
  short-lifetime support, and make stapling best-effort.

---

## 10. DNS SRV discovery and hold-until-available

**Value 6 · Simplicity 6 · Total 12**

**Status:** ✅ Done in 7.4.0 (`Connection.Srv`, `RetryPolicy.WaitForOriginMs`). Hold-until-available is HTTP only.

**What.** (a) An origin can name a DNS SRV record; Switchboard expands it into one origin instance per target and
port, honoring priority and weight, and refreshes it on the record's TTL. (b) An endpoint option to hold a request
for up to a configured time while no origin is available, retrying selection, instead of failing at once.

**Why.** SRV discovery is listed in "What It Doesn't Do", and `Connection.ExpandAddresses` already expands A and AAAA
records, so the expansion path exists. Holding requests smooths rolling deploys and brief outages for clients that
do not retry.

**Design sketch.**

- `OriginConnectionSettings` gains `Discovery`: `Mode` (`None`, `ARecords`, `Srv`), `SrvName`, `RefreshSeconds`
  (default: the TTL), and `MinRefreshSeconds`.
- SRV priority maps to the existing priority tiers, and SRV weight to origin weights.
- .NET has no built-in SRV lookup; use a small DNS client library or a minimal SRV query implementation.
- Hold-until-available: `RetryPolicy.WaitForOriginMs` with a poll interval, bounded by the request timeout, counted
  in analytics.

---

## 11. Command-line quick proxy and config validation

**Value 4 · Simplicity 8 · Total 12**

**Status:** ✅ Done in 7.4.0 (`proxy`, `validate`, `help`, `--version`; `SwitchboardSettingsValidator`).

**What.** `switchboard proxy --from :8080 --to http://localhost:3000` starts a gateway with one endpoint and one
origin and no settings file. `switchboard validate sb.json` loads and validates a settings file, prints errors and
warnings, and exits with a status code.

**Why.** It lowers the effort of a first try, and `validate` lets CI check configuration changes before deploy.

**Design sketch.**

- Argument parsing in `Switchboard.Server`; the quick proxy builds a `SwitchboardSettings` in memory with an
  in-memory or temporary SQLite database and the management API off unless `--management` is given.
- `validate` reuses `PolicyValidator` and the startup checks (port conflicts excluded), with an optional `--json`
  output.

---

## 12. Origin response interception

**Value 6 · Simplicity 5 · Total 11**

**Status:** ✅ Done in 7.4.0: endpoint `ResponseRules` (status and header match; `Respond`, `Redirect`, `Template`, `Forward` to one named origin), evaluated on the final response after retries and before the cache; intercepted responses are not cached and an intercepted `5xx` still counts toward ejection.

**What.** Rules that match an origin's response (status code or range, header presence or value) and replace it:
with an error template, a static response, a redirect, or a request to another origin or endpoint.

**Why.** Error templates cover errors Switchboard generates. Interception lets operators hide origin error pages,
turn an origin's `404` into a fallback page, or send an `X-Accel-Redirect`-style header to a file origin.

**Design sketch.**

- Endpoint gains `ResponseRules`: `Match { StatusCodes, Header, HeaderValue }` and `Action` (`Template`, `Respond`,
  `Redirect`, `Forward { OriginId | EndpointId, Path }`).
- Evaluate after response headers arrive and before any body bytes are sent to the client; drain or abort the
  origin body when replaced.
- Interaction with the response cache (cache the replaced or original response) and retries needs an explicit rule.

---

## 13. Composable match expressions

**Value 6 · Simplicity 5 · Total 11**

**Status:** ✅ Done in 7.4.0 (`Match`, plus `Method`, `Path`, `Host`, `ClientIp` sources and the `Cidr` operator).

**What.** Group existing match conditions (host, path, method, header, query, cookie, client IP) with AND, OR, and
NOT, and allow regular expression values.

**Why.** Conditions today combine with AND only. Composition covers most routing logic that would otherwise need a
scripting language, which Switchboard deliberately does not ship.

**Design sketch.**

- A recursive `MatchExpression` model: `All`, `Any`, `Not`, and leaf conditions. The current flat condition list
  remains valid and is treated as `All`.
- Regular expressions use `RegexOptions.NonBacktracking` with a match timeout, so a configured pattern cannot cause
  catastrophic backtracking.
- Compile expressions once per configuration change; validate depth and size limits in `PolicyValidator`.
- A dashboard editor for nested groups is the largest part of the work.

---

## 14. Internal certificate authority

**Value 5 · Simplicity 4 · Total 9**

**Status:** ✅ Done in 7.4.0 (group A): `Certificates.InternalCa`, a root and a name-constrained intermediate, root download at `GET /tls/root-ca`. Not built: the ACME directory for other servers.

**What.** Switchboard creates and keeps a private root and intermediate CA, issues certificates for `localhost`,
private IPs, and internal names without any external service, and optionally serves an ACME directory so internal
clients and other servers can obtain certificates from it.

**Why.** It gives HTTPS in local development and in internal-only deployments without manual certificate work, and
an internal ACME directory gives other internal services the same automation.

**Design sketch.**

- Use `CertificateRequest` in .NET to create the root (long-lived, kept offline from listeners) and an
  intermediate (shorter-lived, rotated automatically); store both encrypted in the database like ACME
  certificates.
- An `Issuer` setting alongside ACME: `Acme` (default), `Internal`, or both with per-name rules (for example,
  internal for names under `.internal` and `.local`).
- A management API route and dashboard action to download the root certificate for installation in trust stores.
- The ACME server half (directory, accounts, orders, challenges) is a substantial project of its own and could be
  a later phase.

**Open questions.** Whether installing the root into the local trust store from the server is in scope, or left to
documentation.
