# Switchboard REST API Reference

This document is a reference for the Switchboard Management REST API. Field names and capitalization
below match exactly what the server sends and accepts.

## Table of Contents

- [Overview](#overview)
- [Authentication](#authentication)
- [Base URL](#base-url)
- [JSON Conventions & Capitalization](#json-conventions--capitalization)
- [Common Response Formats](#common-response-formats)
- [Error Handling](#error-handling)
- [Endpoints](#endpoints)
  - [Health](#health)
  - [Current User](#current-user)
  - [Origin Servers](#origin-servers)
  - [API Endpoints](#api-endpoints)
  - [Endpoint Routes](#endpoint-routes)
  - [Endpoint-Origin Mappings](#endpoint-origin-mappings)
  - [URL Rewrites](#url-rewrites)
  - [Blocked Headers](#blocked-headers)
  - [Users](#users)
  - [Credentials](#credentials)
  - [Request History](#request-history)
  - [Settings](#settings)
  - [System](#system)
  - [Configuration Validation](#configuration-validation)
- [Data Models](#data-models)

---

## Overview

The Switchboard Management API provides RESTful endpoints for configuring and monitoring the
Switchboard proxy at runtime. All endpoints return JSON and accept JSON request bodies where
applicable.

### Features

- Full CRUD operations for all configuration entities
- Bearer token authentication
- Pagination via `skip` and `take` query parameters
- Search/filtering on applicable endpoints

---

## Authentication

All Management API endpoints require authentication via Bearer token.

### Header Format

```
Authorization: Bearer <token>
```

### Token Sources

1. **Static Admin Token**: Configured in `sb.json` via `Management.AdminToken`
2. **Database Credentials**: Bearer tokens stored in the `Credential` table

### Example

```bash
curl -H "Authorization: Bearer sbadmin" http://localhost:8000/_sb/v1.0/health
```

### First-Time Setup

On first startup, Switchboard creates a default administrator:
- **Username**: `admin`
- **Bearer Token**: `sbadmin` (the value of `Management.AdminToken`)
- **Access**: Full administrator — can create, update, and delete resources. Rotate or replace it
  before running in production.

Write operations (POST/PUT/DELETE) require a credential that is not read-only. A read-only credential
may read but receives `403 Forbidden` (`AuthorizationFailed`) on a write; the session is not ended.

---

## Base URL

The default base path is `/_sb/v1.0/`. This can be configured via `Management.BasePath` in settings.

```
http://localhost:8000/_sb/v1.0/
```

---

## JSON Conventions & Capitalization

Capitalization is **not uniform** across the API, so match these conventions exactly:

| Category | Casing | Examples |
|----------|--------|----------|
| **Resource models** (origins, endpoints, routes, mappings, rewrites, blocked headers, users, credentials, request history) | **PascalCase** | `Identifier`, `Hostname`, `Port`, `Ssl`, `TimestampUtc`, `HttpMethod`, `UrlPattern` |
| **Identifier suffixes** | `GUID` / `Id` (as shown) | `GUID`, `EndpointGUID`, `OriginGUID`, `UserGUID`, `Id` |
| **Error responses** | **PascalCase** | `Error`, `Message`, `StatusCode`, `Description` |
| **Settings config tree** | **PascalCase** | `Logging`, `Webserver`, `Database`, `Management` |
| **Settings metadata arrays** | **camelCase** | `restartRequiredSettings`, `runtimeEditableSettings` |
| **Computed endpoints** (`/health`, `/me`, `/history/stats`, `/history/timeseries`, `/history/cleanup`, `/config/validate`) | **camelCase** | `totalRequests`, `bucketStartUtc`, `firstName` |
| **Query-string parameters** | lowercase / camelCase | `skip`, `take`, `search`, `start`, `end`, `intervalMinutes` |

### Request bodies

Send request-body fields in **PascalCase** (matching the resource models). Origins and endpoints
accept either case, but routes, mappings, rewrites, and blocked headers are **case-sensitive and
require PascalCase** — a camelCase body for those resources fails. When in doubt, use PascalCase
everywhere; it is accepted by every endpoint.

The official dashboard converts automatically (PascalCase on the wire, camelCase internally), so it is
consistent with the shapes documented here.

---

## OpenAPI Documentation

| Endpoint | Description |
|----------|-------------|
| `GET /openapi.json` | OpenAPI 3.0.3 specification document |
| `GET /swagger` | Interactive Swagger UI |

These endpoints do not require authentication, to allow API discovery and tooling integration.

```
http://localhost:8000/swagger
```

---

## Common Response Formats

### Success Responses

| Status Code | Description |
|-------------|-------------|
| `200 OK` | Request succeeded, response body contains data |
| `201 Created` | Resource created successfully |
| `204 No Content` | Request succeeded, no response body |

### Pagination

List endpoints support pagination via query-string parameters (lowercase):

| Parameter | Type | Description |
|-----------|------|-------------|
| `skip` | integer | Number of records to skip (default: 0) |
| `take` | integer | Maximum number of records to return (optional) |

Example:
```
GET /_sb/v1.0/origins?skip=10&take=25
```

---

## Error Handling

### Error Response Structure

Error responses are **PascalCase**:

```json
{
  "Error": "NotFound",
  "Message": "The requested resource was not found.",
  "StatusCode": 404,
  "Description": "Origin server not found"
}
```

`Description` is present when the server has additional context; some errors return only `Error`,
`Message`, and `StatusCode`.

### Error Codes

| Error Code | HTTP Status | Description |
|------------|-------------|-------------|
| `AuthenticationFailed` | 401 | Authentication material was not accepted |
| `AuthorizationFailed` | 403 | Authenticated but lacks permission (e.g. a read-only credential attempting a write) |
| `BadGateway` | 502 | No origin servers available |
| `BadRequest` | 400 | Invalid request (URL, query, or body) |
| `Conflict` | 409 | Operation would create a conflict |
| `DeserializationError` | 400 | Invalid request body format |
| `Forbidden` | 403 | Rejected by an access policy (gateway: endpoint IP filter) |
| `GatewayTimeout` | 504 | Gateway: the origin timed out connecting or sending response headers |
| `Inactive` | 401 | Account, credentials, or resource is inactive |
| `InternalError` | 500 | Internal server error |
| `InvalidRange` | 400 | Invalid range specified |
| `InUse` | 409 | Resource is currently in use |
| `NotEmpty` | 400 | Resource is not empty |
| `NotFound` | 404 | Resource not found |
| `ServiceUnavailable` | 503 | Gateway: endpoint in maintenance, or a pinning rule's origin is unavailable |
| `SlowDown` | 429 | Rate limit exceeded |
| `TokenExpired` | 401 | Authentication token has expired |
| `TooLarge` | 413 | Request body exceeds size limit |
| `UnsupportedHttpVersion` | 505 | HTTP version not supported |

Codes marked "Gateway" are returned on proxied routes rather than by the management API. See
[POLICIES.md](POLICIES.md#status-codes-switchboard-generates) for every gateway status and how to replace
its body with an error template.

### Policy Validation Errors

Creating or updating an endpoint or origin, and updating settings, validates the v6 policies
([POLICIES.md](POLICIES.md#validation)). Invalid input is rejected with `400 BadRequest` and nothing is
saved. `Description` lists every problem, separated by `; `, prefixed with `Invalid endpoint policies:`,
`Invalid origin policies:`, or `Invalid settings:`:

```json
{
  "Error": "BadRequest",
  "Message": "We were unable to discern your request.  Please check your URL, query, and request body.",
  "StatusCode": 400,
  "Description": "Invalid endpoint policies: Host 'api example.com' is not valid; use an exact name, '*', or '*.example.com'.; Rate limit key source Header requires KeyName.; JWT authentication requires JwksUrl or SigningKey."
}
```

Out-of-range numbers are not errors: they are clamped to the documented range.

---

## Endpoints

### Health

#### Get System Health

```
GET /_sb/v1.0/health
```

Returns the health status of the Switchboard instance. Response fields are **camelCase**:

```json
{
  "status": "healthy",
  "timestamp": "2026-07-29T10:30:00.0000000Z",
  "version": "6.0.0"
}
```

---

### Current User

#### Get Current User

```
GET /_sb/v1.0/me
```

Returns information about the currently authenticated user. Response fields are **camelCase**:

```json
{
  "guid": "550e8400-e29b-41d4-a716-446655440000",
  "username": "admin",
  "firstName": "Admin",
  "lastName": "User",
  "isAdmin": true,
  "active": true
}
```

---

### Origin Servers

Origin servers are backend services that Switchboard proxies requests to.

#### List Origin Servers

```
GET /_sb/v1.0/origins
```

**Query Parameters:** `search` (filter by identifier or name), `skip`, `take`

**Response:** Array of [OriginServerConfig](#originserverconfig)

#### Create Origin Server

```
POST /_sb/v1.0/origins
```

**Request Body:** [OriginServerConfig](#originserverconfig) (`GUID` is derived from `Identifier`)

**Response:** `201 Created` with the created [OriginServerConfig](#originserverconfig); `400` when
`HealthCheckRules` is invalid (see [Policy Validation Errors](#policy-validation-errors))

#### Get / Update / Delete Origin Server

```
GET    /_sb/v1.0/origins/{guid}
PUT    /_sb/v1.0/origins/{guid}
DELETE /_sb/v1.0/origins/{guid}
```

`GET`/`PUT` return the [OriginServerConfig](#originserverconfig); `DELETE` returns `204 No Content`. `PUT`
returns `400` when the origin's policies are invalid.

#### List Origin Server Health

```
GET /_sb/v1.0/origins/health
```

Returns the live health status of every origin server, including uptime, a rolling window of individual
check results, and the most recent error. Health is tracked in memory by the background health checker
and is not persisted. Origins that resolve to the same target (method + scheme + host + port + URL) are
probed by a single shared check and report consistent health.

**Response:** Array of [OriginServerHealthStatus](#originserverhealthstatus)

#### Get Origin Server Health

```
GET /_sb/v1.0/origins/{guid}/health
```

Returns the live health status of a single origin server, addressed by the same deterministic `GUID`
used for its configuration.

**Response:** [OriginServerHealthStatus](#originserverhealthstatus) — `400` for a malformed GUID,
`404` when no origin matches the GUID.

**Example:**

```json
{
  "Identifier": "backend-api-1",
  "GUID": "550e8400-e29b-41d4-a716-446655440000",
  "Name": "Backend API Server 1",
  "Hostname": "api.example.com",
  "Port": 443,
  "IsHealthy": true,
  "FirstCheckUtc": "2026-07-30T12:00:00.0000000Z",
  "LastCheckUtc": "2026-07-30T12:05:00.0000000Z",
  "LastHealthyUtc": "2026-07-30T12:00:02.0000000Z",
  "LastUnhealthyUtc": null,
  "LastStateChangeUtc": "2026-07-30T12:00:02.0000000Z",
  "TotalUptimeMs": 298000,
  "TotalDowntimeMs": 2000,
  "UptimePercentage": 99.33,
  "ConsecutiveSuccesses": 60,
  "ConsecutiveFailures": 0,
  "LastError": null,
  "History": [
    { "TimestampUtc": "2026-07-30T12:04:55.0000000Z", "Success": true },
    { "TimestampUtc": "2026-07-30T12:05:00.0000000Z", "Success": true }
  ]
}
```

---

### API Endpoints

API endpoints define the routes that Switchboard handles and how they map to origin servers.

#### List / Create

```
GET  /_sb/v1.0/endpoints          (query: search, skip, take)
POST /_sb/v1.0/endpoints
```

**Response:** Array of / created [ApiEndpointConfig](#apiendpointconfig). Create returns `400` when a
policy is invalid (see [Policy Validation Errors](#policy-validation-errors)).

#### Get / Update / Delete

```
GET    /_sb/v1.0/endpoints/{guid}
PUT    /_sb/v1.0/endpoints/{guid}
DELETE /_sb/v1.0/endpoints/{guid}
```

`PUT` returns `400` when a policy is invalid. On update, pinning rules are also checked against the origins
mapped to the endpoint: a rule whose `Origin` is not mapped is rejected. Policy changes take effect on the
next request.

**Example: create an endpoint with policies**

```http
POST /_sb/v1.0/endpoints
Content-Type: application/json

{
  "Identifier": "orders-api",
  "Name": "Orders API",
  "LoadBalancingMode": "LeastConnections",
  "MaxRetries": 2,
  "Hosts": [ "api.example.com" ],
  "HeaderRules": [
    { "Phase": "Request", "Action": "Set", "Name": "x-client-ip", "Value": "{client_ip}" },
    { "Phase": "Response", "Action": "Remove", "Name": "x-sb-origin-id" }
  ],
  "RateLimit": { "Enabled": true, "PermitLimit": 100, "WindowSeconds": 60, "KeySource": "ClientIp" },
  "Cors": { "Enabled": true, "AllowedOrigins": [ "https://app.example.com" ] },
  "Authentication": {
    "ApiKey": { "Enabled": true, "HeaderName": "x-api-key", "UseCredentialStore": true }
  },
  "IpFilter": { "Enabled": true, "Mode": "Deny", "Cidrs": [ "203.0.113.0/24" ] },
  "RetryPolicy": { "RetryOnStatusCodes": [ 502, 503 ], "BackoffBaseMs": 100, "BudgetPercent": 20 },
  "Timeouts": { "ConnectTimeoutMs": 2000, "ResponseHeadersTimeoutMs": 10000 }
}
```

---

### Endpoint Routes

Routes define URL patterns that map to API endpoints.

```
GET    /_sb/v1.0/routes            (query: skip, take)
POST   /_sb/v1.0/routes
GET    /_sb/v1.0/routes/{id}
PUT    /_sb/v1.0/routes/{id}
DELETE /_sb/v1.0/routes/{id}
```

**Body / Response:** [EndpointRoute](#endpointroute). The `{id}` is the integer primary key. Set
`EndpointGUID` on create (it is required).

`UrlPattern` uses `{name}` for a single segment and `{*name}` as the entire last segment for a
catch-all that matches zero or more remaining segments (for example `/api/{*rest}` matches `/api`,
`/api/users`, and `/api/users/42/orders`). Routes without a catch-all always take precedence over
catch-all routes; among catch-alls the longest literal prefix wins. See
[Route Patterns and Catch-All Routes](README.md#route-patterns-and-catch-all-routes) for the full rules.

`POST` and `PUT` return `400 Bad Request` for an invalid pattern and store nothing. A pattern is invalid
when it is empty, when a catch-all is not the last segment, when it has more than one catch-all, or when
a catch-all is only part of a segment:

```json
{
  "Error": "BadRequest",
  "Message": "We were unable to discern your request.  Please check your URL, query, and request body.",
  "StatusCode": 400,
  "Description": "Invalid URL pattern '/api/{*rest}/edit': Pattern '/api/{*rest}/edit' has catch-all segment '{*rest}' that is not the last segment; a catch-all must be the last segment."
}
```

---

### Endpoint-Origin Mappings

Mappings associate API endpoints with their backend origin servers.

```
GET    /_sb/v1.0/mappings          (query: skip, take)
POST   /_sb/v1.0/mappings
GET    /_sb/v1.0/mappings/{id}
DELETE /_sb/v1.0/mappings/{id}
```

**Body / Response:** [EndpointOriginMapping](#endpointoriginmapping). There is no `PUT` for mappings.
Set both `EndpointGUID` and `OriginGUID` on create.

---

### URL Rewrites

URL rewrites transform request URLs before forwarding to origin servers.

```
GET    /_sb/v1.0/rewrites          (query: skip, take)
POST   /_sb/v1.0/rewrites
GET    /_sb/v1.0/rewrites/{id}
PUT    /_sb/v1.0/rewrites/{id}
DELETE /_sb/v1.0/rewrites/{id}
```

**Body / Response:** [UrlRewrite](#urlrewrite).

`SourcePattern` accepts the same syntax as a route `UrlPattern`, including a final `{*name}` catch-all.
Values it captures replace `{name}` (or `{*name}`) placeholders in `TargetPattern`, so
`/legacy/{*rest}` with target `/v2/{rest}` forwards `/legacy/users/5` as `/v2/users/5`. A catch-all
carries the raw remainder, including a trailing slash. `POST` and `PUT` return `400 Bad Request` for an
invalid `SourcePattern` (message prefix `Invalid source pattern`).

---

### Blocked Headers

Globally blocked headers are not forwarded from client requests to origin servers.

```
GET    /_sb/v1.0/headers           (query: skip, take)
POST   /_sb/v1.0/headers
GET    /_sb/v1.0/headers/{id}
DELETE /_sb/v1.0/headers/{id}
```

**Body / Response:** [BlockedHeader](#blockedheader). There is no `PUT` for blocked headers.

---

### Users

User accounts for Management API access.

```
GET    /_sb/v1.0/users             (query: search, skip, take)
POST   /_sb/v1.0/users
GET    /_sb/v1.0/users/{guid}
PUT    /_sb/v1.0/users/{guid}
DELETE /_sb/v1.0/users/{guid}
```

**Body / Response:** [UserMaster](#usermaster) (`GUID` is auto-generated).

---

### Credentials

Bearer token credentials for API authentication.

```
GET    /_sb/v1.0/credentials                 (query: search, skip, take)
POST   /_sb/v1.0/credentials
GET    /_sb/v1.0/credentials/{guid}
PUT    /_sb/v1.0/credentials/{guid}
DELETE /_sb/v1.0/credentials/{guid}
POST   /_sb/v1.0/credentials/{guid}/regenerate
```

**Body / Response:** [Credential](#credential).

> **Important:** `BearerToken` is only returned on creation and on `regenerate`. Store it securely.
> Read-only credentials cannot be updated, deleted, or regenerated.

**Gateway API keys.** A credential with a non-empty `ApiKeyEndpoints` list can also be presented as an API key
to the listed gateway endpoints (endpoint identifiers, or `*` for all) when the endpoint enables
`Authentication.ApiKey` with `UseCredentialStore`. The client sends the credential's `BearerToken` in the API
key header (default `x-api-key`). The gateway caches credential lookups for up to 30 seconds, but every user
or credential create, update, delete, and regenerate through this API clears that cache immediately; the TTL
only delays changes made directly in the database or through another Switchboard instance.

```http
POST /_sb/v1.0/credentials
Content-Type: application/json

{
  "UserGUID": "770e8400-e29b-41d4-a716-446655440002",
  "Name": "partner-acme",
  "IsReadOnly": true,
  "ApiKeyEndpoints": [ "orders-api", "catalog-api" ]
}
```

A credential with a non-empty `ApiKeyEndpoints` is **gateway-only**: this management API rejects its token
with `401`. Credentials with an empty list are management API tokens only. Keeping gateway keys under a
dedicated user per partner or application makes them easy to rotate and revoke.

---

### Request History

Track and analyze requests passing through Switchboard.

#### List Request History

```
GET /_sb/v1.0/history
```

**Query Parameters:** `skip`, `take`, `start` (ISO 8601), `end` (ISO 8601), `endpoint` (GUID),
`origin` (GUID)

**Response:** Array of [RequestHistory](#requesthistory)

#### Recent / Failed

```
GET /_sb/v1.0/history/recent       (query: count, default 100, max 1000)
GET /_sb/v1.0/history/failed       (query: skip, take)
```

**Response:** Array of [RequestHistory](#requesthistory)

#### Get / Delete by ID

```
GET    /_sb/v1.0/history/{id}
DELETE /_sb/v1.0/history/{id}
```

`{id}` is the request's `RequestId` (a GUID), as returned by the list endpoints. Because each row's
`GUID` mirrors its `RequestId`, either value resolves. `GET` returns the [RequestHistory](#requesthistory);
`DELETE` returns `204 No Content`.

#### Cleanup

```
POST /_sb/v1.0/history/cleanup     (query: days)
```

Deletes records older than `days`. Response is **camelCase**:

```json
{ "deletedRecords": 150 }
```

#### Statistics

```
GET /_sb/v1.0/history/stats
```

Response fields are **camelCase**:

```json
{
  "totalRequests": 10000,
  "failedRequests": 50,
  "successRate": 99.5
}
```

#### Activity Time Series

Bucketed request counts over a window, used by the dashboard's activity chart. Empty buckets are
zero-filled so the series is always fixed-width.

```
GET /_sb/v1.0/history/timeseries?start={iso8601}&end={iso8601}&intervalMinutes=60
```

Query parameters are optional: `end` defaults to now, `start` to 24 hours before `end`, and
`intervalMinutes` to 60 (minimum 1). The response wrapper and buckets are **camelCase**:

```json
{
  "startUtc": "2026-07-28T00:00:00.0000000Z",
  "endUtc": "2026-07-29T00:00:00.0000000Z",
  "intervalMinutes": 60,
  "buckets": [
    { "bucketStartUtc": "2026-07-28T00:00:00.0000000Z", "total": 3, "success": 2, "failure": 1, "avgDurationMs": 200 }
  ]
}
```

---

### Settings

#### Get Settings

```
GET /_sb/v1.0/settings
```

Returns the full server configuration with secrets (`Database.Password`, `Management.AdminToken`,
`Telemetry.Otlp.Headers`, `AffinityCookieSecret`) masked as `"********"`. The top-level configuration objects
are **PascalCase** (`Logging`, `Endpoints`, `Origins`, `BlockedHeaders`, `Webserver`, `OpenApi`, `Database`,
`Management`, `RequestHistory`, `Telemetry`, `Forwarding`, `Cors`, `ErrorResponses`,
`AffinityCookieSecret`), plus two **camelCase** metadata arrays:

- `restartRequiredSettings` — dotted paths that only take effect after a restart
- `runtimeEditableSettings` — dotted paths that apply immediately

The `Telemetry` block configures OpenTelemetry export (see the [Observability](README.md#observability)
section of the README). All of its
fields require a restart except `Telemetry.Traces.PropagateToOrigin`, which applies immediately:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Telemetry.Enable` | boolean | false | Master switch for all telemetry export |
| `Telemetry.ServiceName` | string | `"switchboard"` | `service.name` resource attribute |
| `Telemetry.Metrics.Enable` | boolean | true | Export metrics over OTLP |
| `Telemetry.Metrics.ExportIntervalMs` | integer | 60000 | Metric export interval, ms (1000–300000) |
| `Telemetry.Traces.Enable` | boolean | true | Export one span per proxied request over OTLP |
| `Telemetry.Traces.SamplingRatio` | number | 1.0 | Fraction of traces to record (0.0–1.0) |
| `Telemetry.Traces.PropagateToOrigin` | boolean | true | Inject W3C `traceparent`/`tracestate` onto forwarded requests |
| `Telemetry.Logs.Enable` | boolean | true | Include logs in the pipeline (collected by the OTel Collector) |
| `Telemetry.Logs.MinimumSeverity` | integer | 1 | Minimum log severity to export (0–7) |
| `Telemetry.Otlp.Endpoint` | string | `"http://localhost:4317"` | Collector OTLP endpoint |
| `Telemetry.Otlp.Protocol` | string | `"grpc"` | `"grpc"` or `"httpprotobuf"` |
| `Telemetry.Otlp.TimeoutMs` | integer | 10000 | OTLP export timeout, ms (1000–120000) |
| `Telemetry.Otlp.Headers` | string | null | Comma-separated `key=value` export headers (secret; masked) |

Switchboard exposes no metrics port of its own — metrics reach Prometheus through the OpenTelemetry
Collector's scrape surface.

The v6 policy settings apply immediately (they are read on every request). See
[POLICIES.md](POLICIES.md#global-settings) for details.

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Forwarding.TrustedProxies` | string[] | `[]` | CIDRs or addresses whose forwarding headers are trusted |
| `Forwarding.TrustXForwardedHeaders` | boolean | true | Read `X-Forwarded-For/-Proto/-Host/-Port` from trusted proxies |
| `Forwarding.TrustForwardedHeader` | boolean | true | Read RFC 7239 `Forwarded` from trusted proxies (wins over `X-Forwarded-*`) |
| `Forwarding.SendXForwardedFor` | boolean | true | Send `X-Forwarded-For` to origins |
| `Forwarding.SendXForwardedProto` | boolean | true | Send `X-Forwarded-Proto` to origins |
| `Forwarding.SendXForwardedHost` | boolean | true | Send `X-Forwarded-Host` to origins |
| `Forwarding.SendXForwardedPort` | boolean | true | Send `X-Forwarded-Port` to origins |
| `Cors` | object | disabled | Default CORS policy for endpoints whose `Cors` is null (fields as in [ApiEndpointConfig](#apiendpointconfig)) |
| `ErrorResponses` | array | `[]` | Templates `{ "StatusCode", "ContentType", "Body" }` for responses Switchboard generates; one per status code (400-599) |
| `AffinityCookieSecret` | string | null | HMAC secret for affinity cookies (secret; masked). Null generates a random per-process secret |

```json
{
  "Forwarding": { "TrustedProxies": [ "10.0.0.0/8" ], "TrustXForwardedHeaders": true, "TrustForwardedHeader": true,
                  "SendXForwardedFor": true, "SendXForwardedProto": true, "SendXForwardedHost": true, "SendXForwardedPort": true },
  "Cors": { "Enabled": true, "AllowedOrigins": [ "https://app.example.com" ], "AllowedMethods": [ "GET", "POST" ],
            "AllowedHeaders": [ "*" ], "ExposedHeaders": [], "AllowCredentials": false, "MaxAgeSeconds": 600 },
  "ErrorResponses": [
    { "StatusCode": 503, "ContentType": "application/json", "Body": "{ \"error\": \"{error}\", \"requestId\": \"{request_id}\" }" }
  ],
  "AffinityCookieSecret": "********"
}
```

#### Update Settings

```
PUT /_sb/v1.0/settings
```

Accepts the full settings tree (send back the object from `GET /settings` with your edits; omitted
sections are reset to their defaults). Runtime-editable fields (logging severity, request-history
capture, blocked headers, management options, `Forwarding`, `Cors`, `ErrorResponses`,
`AffinityCookieSecret`) apply immediately; restart-required fields (including `Webserver` protocol and TLS
settings) are persisted but take effect only after a restart. A masked secret value (`"********"`) is
treated as "unchanged".

Returns `400` with `Invalid settings: ...` when `Forwarding.TrustedProxies` contains an invalid address,
the global `Cors` policy is invalid (for example `*` with `AllowCredentials`), or `ErrorResponses` repeats a
status code or uses an unknown template variable. Nothing is applied in that case.

---

### System

#### Restart Server

```
POST /_sb/v1.0/system/restart
```

Gracefully restarts the server: returns `202 Accepted`, then the process exits so a supervisor
(for example, Docker's `restart: unless-stopped`) brings it back. Requires an admin (non-read-only)
credential.

---

### Configuration Validation

```
POST /_sb/v1.0/config/validate
```

Validates the current configuration, or a proposed one supplied in the request body
(`{ "endpoints": [...], "origins": [...], "routes": [...], "mappings": [...] }`). Response fields are
**camelCase**:

```json
{
  "valid": false,
  "errors": [
    { "code": "OriginNotFound", "message": "...", "endpoint": "e1", "origin": "missing" },
    { "code": "InvalidEndpointPolicy", "message": "Endpoint 'e1': IP filter entry '10.0.0.0/33' is not a valid address or CIDR range.", "endpoint": "e1" },
    { "code": "InvalidOriginPolicy", "message": "Origin 'o1': Health check ExpectedStatusCodes is not valid: ...", "origin": "o1" }
  ],
  "warnings": [ { "code": "DuplicateOriginAddress", "message": "...", "address": "localhost:8001", "origins": ["a", "b"] } ]
}
```

| Code | Kind | Meaning |
|------|------|---------|
| `OriginNotFound` | error | A mapping references an origin that does not exist |
| `NoRoutes` | error | An endpoint has no routes |
| `InvalidRoutePattern` | error | A route's `UrlPattern` is invalid (for example a catch-all that is not the last segment); the entry also carries `endpoint` and `pattern` |
| `InvalidEndpointPolicy` | error | An endpoint policy is invalid (CIDR, regex, template variable, CORS, API key, JWT, pinning to an unmapped origin, ...); one entry per problem, with `endpoint` |
| `InvalidOriginPolicy` | error | An origin's `HealthCheckRules` are invalid (status list, header name, `HostHeader`); one entry per problem, with `origin` |
| `DuplicateOriginAddress` | warning | Two origin identifiers share the same hostname and port |

---

## Data Models

> Field names below are the exact PascalCase keys returned and accepted by the API.

### OriginServerConfig

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `GUID` | string (GUID) | No | Derived from `Identifier` | Unique identifier (deterministic; read-only) |
| `Identifier` | string | Yes | - | Unique identifier for referencing |
| `Name` | string | No | null | Display name |
| `Hostname` | string | Yes | `"localhost"` | Server hostname |
| `Port` | integer | Yes | 8000 | TCP port (0-65535) |
| `Ssl` | boolean | No | false | Enable HTTPS |
| `HealthCheckIntervalMs` | integer | No | 10000 | Health check interval in ms (min: 1000) |
| `HealthCheckMethod` | string | No | `"HEAD"` | HTTP method for health checks |
| `HealthCheckUrl` | string | No | `"/"` | URL path for health checks |
| `UnhealthyThreshold` | integer | No | 2 | Failed checks before marking unhealthy |
| `HealthyThreshold` | integer | No | 1 | Successful checks before marking healthy |
| `MaxParallelRequests` | integer | No | 10 | Maximum concurrent requests |
| `RateLimitRequestsThreshold` | integer | No | 30 | Total requests before rate limiting |
| `SlowStartMs` | integer | No | 0 | Slow-start ramp window in ms after becoming healthy (0 disables; max 600000) |
| `MaxFailures` | integer | No | 5 | Consecutive proxied failures before passive ejection (0 disables; max 1000) |
| `EjectionDurationMs` | integer | No | 30000 | How long an ejected origin stays out of rotation, in ms (min 1000; max 3600000) |
| `LogRequest` | boolean | No | false | Log requests to this origin |
| `LogRequestBody` | boolean | No | false | Log request bodies |
| `LogResponse` | boolean | No | false | Log responses |
| `LogResponseBody` | boolean | No | false | Log response bodies |
| `CaptureRequestBody` | boolean | No | false | Capture request body in history |
| `CaptureResponseBody` | boolean | No | false | Capture response body in history |
| `CaptureRequestHeaders` | boolean | No | true | Capture request headers in history |
| `CaptureResponseHeaders` | boolean | No | true | Capture response headers in history |
| `MaxCaptureRequestBodySize` | integer | No | 65536 | Max request body capture size (bytes) |
| `MaxCaptureResponseBodySize` | integer | No | 65536 | Max response body capture size (bytes) |
| `HealthCheckRules` | object | No | see below | Extra health check criteria |
| `Connection` | object | No | see below | Connection pooling and DNS refresh |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |

`HealthCheckRules`:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `ExpectedStatusCodes` | string | null | Healthy statuses, for example `"200-299,301"`; when set, redirects are not followed. Null: any 2xx after redirects |
| `BodyContains` | string | null | Text the body must contain (first 64 KiB) |
| `Headers` | object | `{}` | Extra probe request headers |
| `HostHeader` | string | null | `Host` header for the probe |
| `Port` | integer | 0 | Probe port; 0 uses `Port` (0-65535) |
| `TimeoutMs` | integer | 1000 | Probe timeout in ms (100-60000) |

`Connection`:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `DnsRefreshSeconds` | integer | 300 | Pooled connection lifetime; the host name is re-resolved afterwards. 0 keeps connections until idle (0-86400) |
| `IdleConnectionSeconds` | integer | 90 | Idle pooled connection lifetime (1-3600) |
| `MaxConnections` | integer | 0 | Maximum concurrent connections; 0 is unlimited (0-100000) |

**Example:**

```json
{
  "GUID": "550e8400-e29b-41d4-a716-446655440000",
  "Identifier": "backend-api-1",
  "Name": "Backend API Server 1",
  "Hostname": "api.example.com",
  "Port": 443,
  "Ssl": true,
  "HealthCheckMethod": "GET",
  "HealthCheckUrl": "/health",
  "UnhealthyThreshold": 2,
  "HealthyThreshold": 1,
  "MaxParallelRequests": 20,
  "RateLimitRequestsThreshold": 50,
  "HealthCheckRules": {
    "ExpectedStatusCodes": "200,204",
    "BodyContains": "ok",
    "Headers": { "x-health-token": "s3cret" },
    "HostHeader": "api.internal",
    "Port": 9090,
    "TimeoutMs": 2000
  },
  "Connection": { "DnsRefreshSeconds": 60, "IdleConnectionSeconds": 90, "MaxConnections": 0 }
}
```

---

### OriginServerHealthStatus

Read-only health snapshot for an origin server. Returned by the origin health endpoints; never accepted
as input. All timestamps are UTC. Uptime and downtime include the current in-progress period, so
`UptimePercentage` reflects the moment the snapshot was taken.

| Field | Type | Description |
|-------|------|-------------|
| `Identifier` | string | Origin server identifier |
| `GUID` | string (GUID) | Deterministic GUID (matches the origin's configuration GUID) |
| `Name` | string | Display name (may be null) |
| `Hostname` | string | Origin hostname |
| `Port` | integer | Origin TCP port |
| `IsHealthy` | boolean | Whether the origin is currently considered healthy |
| `FirstCheckUtc` | datetime | First health check since startup (null if none yet) |
| `LastCheckUtc` | datetime | Most recent health check (null if none yet) |
| `LastHealthyUtc` | datetime | Most recent transition to healthy (null if never healthy) |
| `LastUnhealthyUtc` | datetime | Most recent transition to unhealthy (null if never unhealthy) |
| `LastStateChangeUtc` | datetime | Most recent transition in either direction (null if none) |
| `TotalUptimeMs` | integer (int64) | Cumulative healthy time in milliseconds |
| `TotalDowntimeMs` | integer (int64) | Cumulative unhealthy time in milliseconds |
| `UptimePercentage` | number (double) | Uptime percentage (0–100) |
| `ConsecutiveSuccesses` | integer | Consecutive successful checks |
| `ConsecutiveFailures` | integer | Consecutive failed checks |
| `LastError` | string | Error from the most recent failed check (null when the last check succeeded) |
| `History` | array | Rolling 24-hour window of [HealthCheckRecord](#healthcheckrecord) entries |

---

### HealthCheckRecord

A single health check result within the rolling history window.

| Field | Type | Description |
|-------|------|-------------|
| `TimestampUtc` | datetime | When the check was performed (UTC) |
| `Success` | boolean | Whether the check succeeded |

---

### ApiEndpointConfig

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `GUID` | string (GUID) | No | Derived from `Identifier` | Unique identifier (deterministic; read-only) |
| `Identifier` | string | Yes | - | Unique identifier for referencing |
| `Name` | string | No | null | Display name |
| `TimeoutMs` | integer | No | 60000 | Request timeout in milliseconds |
| `LoadBalancingMode` | string | No | `"RoundRobin"` | One of `"RoundRobin"`, `"Random"`, `"LeastConnections"`, `"PowerOfTwoChoices"`, `"Weighted"`, `"LatencyBased"`. See [LOAD_BALANCING.md](LOAD_BALANCING.md) |
| `StickySessionEnabled` | boolean | No | false | Pin clients to an origin via consistent hashing |
| `StickySessionHeader` | string | No | null | Header whose value is the affinity key; null uses client IP. Ignored when `Affinity.KeySource` is set |
| `MaxRetries` | integer | No | 0 | Additional origins to try on failure, idempotent methods only (0 disables; max 10) |
| `RetryOn5xx` | boolean | No | true | Treat an upstream 5xx as a retryable failure |
| `BlockHttp10` | boolean | No | false | Block HTTP/1.0 requests |
| `MaxRequestBodySize` | integer | No | 536870912 | Maximum request body size (512MB) |
| `LogRequestFull` | boolean | No | false | Log full request details |
| `LogRequestBody` | boolean | No | false | Log request bodies |
| `LogResponseBody` | boolean | No | false | Log response bodies |
| `IncludeAuthContextHeader` | boolean | No | true | Include auth context header |
| `AuthContextHeader` | string | No | `"x-sb-auth-context"` | Auth context header name |
| `UseGlobalBlockedHeaders` | boolean | No | true | Use global blocked headers list |
| `CaptureRequestBody` | boolean | No | false | Capture request body in history |
| `CaptureResponseBody` | boolean | No | false | Capture response body in history |
| `CaptureRequestHeaders` | boolean | No | true | Capture request headers in history |
| `CaptureResponseHeaders` | boolean | No | true | Capture response headers in history |
| `MaxCaptureRequestBodySize` | integer | No | 65536 | Max request body capture size |
| `MaxCaptureResponseBodySize` | integer | No | 65536 | Max response body capture size |
| `Hosts` | string[] | No | `[]` | Host names served (exact or `*.example.com`); empty means any host |
| `MatchConditions` | array | No | `[]` | Header, query, or cookie conditions every route requires |
| `HeaderRules` | array | No | `[]` | Request and response header add/set/remove rules |
| `RateLimit` | object | No | disabled | Per-client token-bucket rate limit |
| `Cors` | object | No | null | CORS policy; null inherits the global `Cors` setting |
| `Affinity` | object | No | legacy key, cookie disabled | Sticky key source and signed affinity cookie |
| `Authentication` | object | No | disabled | Built-in API key and JWT authentication |
| `IpFilter` | object | No | disabled | IP allow or deny list |
| `Maintenance` | object | No | disabled | Maintenance mode |
| `RetryPolicy` | object | No | v5 behavior | Retry status list, backoff, budget, `Retry-After` |
| `Timeouts` | object | No | all 0 | Connect, response-headers, and idle timeouts |
| `PinningRules` | array | No | `[]` | Key-to-origin pinning rules |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |

The policy objects are summarized below with their defaults. Every field, range, and behavior is in
[POLICIES.md](POLICIES.md#endpoint-policies). Enum values are strings.

```json
{
  "Hosts": [],
  "MatchConditions": [
    { "Source": "Header", "Name": "x-api-version", "Operator": "Equals", "Value": "2", "IgnoreCase": false }
  ],
  "HeaderRules": [
    { "Phase": "Request", "Action": "Set", "Name": "x-client-ip", "Value": "{client_ip}" }
  ],
  "RateLimit": { "Enabled": false, "PermitLimit": 100, "WindowSeconds": 60, "Burst": 0, "KeySource": "ClientIp", "KeyName": null, "IncludeHeaders": true },
  "Cors": null,
  "Affinity": {
    "KeySource": null,
    "KeyName": null,
    "Cookie": { "Enabled": false, "Name": "sb-affinity", "TtlSeconds": 0, "Path": "/", "Secure": false, "HttpOnly": true, "SameSite": "Lax" }
  },
  "Authentication": {
    "ApiKey": { "Enabled": false, "HeaderName": "x-api-key", "QueryParameter": null, "Keys": [], "UseCredentialStore": true, "StripFromRequest": true },
    "Jwt": { "Enabled": false, "JwksUrl": null, "SigningKey": null, "ValidIssuers": [], "ValidAudiences": [], "RequiredClaims": {},
             "ClockSkewSeconds": 60, "IdentityClaim": "sub", "ForwardClaims": {}, "JwksRefreshSeconds": 3600, "AllowedAlgorithms": [] },
    "InvokeCallback": false
  },
  "IpFilter": { "Enabled": false, "Mode": "Allow", "Cidrs": [] },
  "Maintenance": { "Enabled": false, "StatusCode": 503, "ContentType": "application/json", "Body": null, "RetryAfterSeconds": 0 },
  "RetryPolicy": { "RetryOnStatusCodes": [], "BackoffBaseMs": 0, "BackoffMaxMs": 2000, "Jitter": true, "BudgetPercent": 0,
                   "BudgetMinRetries": 3, "BudgetWindowSeconds": 10, "RespectRetryAfter": true, "MaxRetryAfterMs": 2000 },
  "Timeouts": { "ConnectTimeoutMs": 0, "ResponseHeadersTimeoutMs": 0, "IdleTimeoutMs": 0 },
  "PinningRules": [
    { "Enabled": true, "Name": "acme", "KeySource": "Header", "KeyName": "x-tenant", "Values": [ "acme" ], "Origin": "eu-1", "Fallback": "Pool" }
  ]
}
```

| Object | Values |
|--------|--------|
| `MatchConditions[].Source` | `Header`, `Query`, `Cookie` |
| `MatchConditions[].Operator` | `Equals`, `NotEquals`, `Present`, `Absent`, `Prefix`, `Suffix`, `Contains`, `Regex`, `In` |
| `HeaderRules[].Phase` / `.Action` | `Request`, `Response` / `Add`, `Set`, `Remove` |
| `KeySource` (rate limit, affinity, pinning) | `ClientIp`, `Header`, `Cookie`, `Query`, `RouteParameter`, `AuthIdentity`, `Global` (rate limit only) |
| `IpFilter.Mode` | `Allow`, `Deny` |
| `PinningRules[].Fallback` | `Pool`, `Reject` |
| `Cors` fields | `Enabled`, `AllowedOrigins`, `AllowedMethods`, `AllowedHeaders`, `ExposedHeaders`, `AllowCredentials`, `MaxAgeSeconds` |

**Example:**

```json
{
  "GUID": "660e8400-e29b-41d4-a716-446655440001",
  "Identifier": "user-api",
  "Name": "User Management API",
  "TimeoutMs": 30000,
  "LoadBalancingMode": "RoundRobin",
  "IncludeAuthContextHeader": true,
  "AuthContextHeader": "x-sb-auth-context"
}
```

---

### EndpointRoute

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Id` | integer | No | Auto-generated | Primary key |
| `EndpointIdentifier` | string | Yes | - | Parent endpoint identifier |
| `EndpointGUID` | string (GUID) | Yes | - | Parent endpoint GUID (required on create) |
| `HttpMethod` | string | Yes | `"GET"` | HTTP method |
| `UrlPattern` | string | Yes | `"/"` | URL pattern. `{name}` matches one segment; `{*name}` as the last segment is a catch-all matching zero or more remaining segments |
| `RequiresAuthentication` | boolean | No | false | Require authentication |
| `SortOrder` | integer | No | 0 | Matching priority (lower = first). Catch-all routes are always tried after routes without a catch-all |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |

**HTTP Methods:** `GET`, `POST`, `PUT`, `DELETE`, `PATCH`, `HEAD`, `OPTIONS`

**Example:**

```json
{
  "Id": 1,
  "EndpointIdentifier": "user-api",
  "EndpointGUID": "660e8400-e29b-41d4-a716-446655440001",
  "HttpMethod": "GET",
  "UrlPattern": "/api/users/{id}",
  "RequiresAuthentication": true,
  "SortOrder": 0
}
```

---

### EndpointOriginMapping

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Id` | integer | No | Auto-generated | Primary key |
| `EndpointIdentifier` | string | Yes | - | Endpoint identifier |
| `EndpointGUID` | string (GUID) | Yes | - | Endpoint GUID (required on create) |
| `OriginIdentifier` | string | Yes | - | Origin server identifier |
| `OriginGUID` | string (GUID) | Yes | - | Origin server GUID (required on create) |
| `SortOrder` | integer | No | 0 | Ordering within the endpoint (lower = first) |
| `Weight` | integer | No | 100 | Relative routing weight for this origin within the endpoint; 0 drains it (min 0; max 10000) |
| `Priority` | integer | No | 0 | Priority tier; lower is preferred, higher tiers are backups (min 0; max 1000) |
| `CanaryHeader` | string | No | null | Request header that pins matching requests to this origin |
| `CanaryValue` | string | No | null | Required value of `CanaryHeader` for the match |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |

Weight, priority, and canary are per endpoint-origin mapping, so the same origin can play different
roles across endpoints (for example, a canary target for one endpoint and a full-weight backend for
another). See [LOAD_BALANCING.md](LOAD_BALANCING.md).

**Example:**

```json
{
  "Id": 1,
  "EndpointIdentifier": "user-api",
  "EndpointGUID": "660e8400-e29b-41d4-a716-446655440001",
  "OriginIdentifier": "backend-api-1",
  "OriginGUID": "550e8400-e29b-41d4-a716-446655440000",
  "SortOrder": 0,
  "Weight": 100,
  "Priority": 0,
  "CanaryHeader": null,
  "CanaryValue": null
}
```

---

### UrlRewrite

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Id` | integer | No | Auto-generated | Primary key |
| `EndpointIdentifier` | string | Yes | - | Parent endpoint identifier |
| `EndpointGUID` | string (GUID) | No | - | Parent endpoint GUID |
| `HttpMethod` | string | No | `""` | HTTP method this rewrite applies to; an empty value applies to any method |
| `SourcePattern` | string | Yes | - | URL pattern to match; supports `{name}` and a final `{*name}` catch-all |
| `TargetPattern` | string | Yes | - | URL pattern to rewrite to; `{name}` or `{*name}` placeholders take values captured by the source |
| `SortOrder` | integer | No | 0 | Priority (lower = first) |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |

**Example:**

```json
{
  "Id": 1,
  "EndpointIdentifier": "user-api",
  "HttpMethod": "GET",
  "SourcePattern": "/v2/users/{id}",
  "TargetPattern": "/api/v1/users/{id}",
  "SortOrder": 0
}
```

---

### BlockedHeader

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Id` | integer | No | Auto-generated | Primary key |
| `HeaderName` | string | Yes | - | Header name (case-insensitive) |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |

**Example:**

```json
{
  "Id": 1,
  "HeaderName": "x-internal-token"
}
```

**Default Blocked Headers:** `alt-svc`, `connection`, `date`, `host`, `keep-alive`,
`proxy-authorization`, `proxy-connection`, `set-cookie`, `transfer-encoding`, `upgrade`, `via`,
`x-forwarded-for`, `x-request-id`

---

### UserMaster

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `GUID` | string (GUID) | No | Auto-generated | Unique identifier |
| `Username` | string | Yes | - | Login username |
| `Email` | string | No | null | Email address |
| `FirstName` | string | No | null | First name |
| `LastName` | string | No | null | Last name |
| `Active` | boolean | No | true | Account is active |
| `IsAdmin` | boolean | No | false | Administrator privileges |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |
| `LastLoginUtc` | datetime | No | null | Last login timestamp |

**Example:**

```json
{
  "GUID": "770e8400-e29b-41d4-a716-446655440002",
  "Username": "jsmith",
  "Email": "jsmith@example.com",
  "FirstName": "John",
  "LastName": "Smith",
  "Active": true,
  "IsAdmin": false,
  "CreatedUtc": "2026-07-15T10:00:00.0000000Z"
}
```

---

### Credential

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `GUID` | string (GUID) | No | Auto-generated | Unique identifier |
| `UserGUID` | string (GUID) | Yes | - | Parent user GUID |
| `Name` | string | No | null | Display name (e.g., "API Token 1") |
| `Description` | string | No | null | Description of token usage |
| `BearerToken` | string | No* | Auto-generated | Bearer token value (returned only on create/regenerate) |
| `Active` | boolean | No | true | Credential is active |
| `IsReadOnly` | boolean | No | false | Cannot be modified/deleted |
| `ExpiresUtc` | datetime | No | null | Expiration timestamp (null = never) |
| `ApiKeyEndpoints` | string[] | No | `[]` | Gateway endpoint identifiers (or `*`) this credential may call as an API key. Non-empty makes the credential gateway-only (rejected by the management API with `401`); empty means management API only |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |
| `LastUsedUtc` | datetime | No | null | Last usage timestamp |

> *`BearerToken` is auto-generated if not provided on creation.

**Example:**

```json
{
  "GUID": "880e8400-e29b-41d4-a716-446655440003",
  "UserGUID": "770e8400-e29b-41d4-a716-446655440002",
  "Name": "Dashboard Access",
  "Description": "Token for dashboard authentication",
  "BearerToken": "abc123xyz...",
  "Active": true,
  "IsReadOnly": false,
  "ApiKeyEndpoints": [],
  "CreatedUtc": "2026-07-15T10:00:00.0000000Z"
}
```

---

### RequestHistory

| Field | Type | Description |
|-------|------|-------------|
| `Id` | long | Auto-increment ID (not populated by the default SQLite store; use `RequestId`) |
| `GUID` | string (GUID) | Mirrors `RequestId` (stable across reads) |
| `RequestId` | string (GUID) | Request correlation ID (primary key) |
| `TimestampUtc` | datetime | Request timestamp |
| `HttpMethod` | string | HTTP method |
| `RequestPath` | string | Request path (without query) |
| `QueryString` | string | Query string (without leading `?`) |
| `EndpointIdentifier` | string | Matched endpoint identifier |
| `EndpointGUID` | string (GUID) | Matched endpoint GUID |
| `OriginIdentifier` | string | Selected origin identifier |
| `OriginGUID` | string (GUID) | Selected origin GUID |
| `ClientIp` | string | Client IP address |
| `RequestBodySize` | long | Request body size in bytes |
| `RequestBody` | string | Request body (if captured) |
| `RequestHeaders` | string | Request headers as JSON |
| `StatusCode` | integer | Response status code |
| `ResponseBodySize` | long | Response body size in bytes |
| `ResponseBody` | string | Response body (if captured) |
| `ResponseHeaders` | string | Response headers as JSON |
| `DurationMs` | long | Total duration in milliseconds |
| `WasAuthenticated` | boolean | Request was authenticated |
| `ErrorMessage` | string | Error message if failed |
| `Success` | boolean | Request was successful (2xx/3xx) |

**Example:**

```json
{
  "Id": 0,
  "GUID": "aa0e8400-e29b-41d4-a716-446655440005",
  "RequestId": "aa0e8400-e29b-41d4-a716-446655440005",
  "TimestampUtc": "2026-07-28T10:30:45.1230000Z",
  "HttpMethod": "GET",
  "RequestPath": "/api/users/123",
  "QueryString": "include=profile",
  "EndpointIdentifier": "user-api",
  "OriginIdentifier": "backend-api-1",
  "ClientIp": "192.0.2.100",
  "RequestBodySize": 0,
  "StatusCode": 200,
  "ResponseBodySize": 1024,
  "DurationMs": 45,
  "WasAuthenticated": true,
  "Success": true
}
```

---

## Examples

### Complete Workflow: Set Up a New API

Request bodies use PascalCase.

#### 1. Create an Origin Server

```bash
curl -X POST http://localhost:8000/_sb/v1.0/origins \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "Identifier": "my-backend",
    "Name": "My Backend Server",
    "Hostname": "api.example.com",
    "Port": 443,
    "Ssl": true,
    "HealthCheckUrl": "/health"
  }'
```

#### 2. Create an API Endpoint

```bash
curl -X POST http://localhost:8000/_sb/v1.0/endpoints \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "Identifier": "my-api",
    "Name": "My API",
    "LoadBalancingMode": "RoundRobin"
  }'
```

The endpoint's `GUID` is derived from its `Identifier`; read it from the response for the next steps.

#### 3. Create Routes

```bash
curl -X POST http://localhost:8000/_sb/v1.0/routes \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "EndpointGUID": "<endpoint-guid>",
    "HttpMethod": "GET",
    "UrlPattern": "/api/users/{id}",
    "RequiresAuthentication": true
  }'

# A catch-all route: everything under /api/files is sent to this endpoint
curl -X POST http://localhost:8000/_sb/v1.0/routes \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "EndpointGUID": "<endpoint-guid>",
    "HttpMethod": "GET",
    "UrlPattern": "/api/files/{*path}",
    "RequiresAuthentication": true
  }'
```

#### 4. Map Endpoint to Origin

```bash
curl -X POST http://localhost:8000/_sb/v1.0/mappings \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "EndpointGUID": "<endpoint-guid>",
    "OriginIdentifier": "my-backend",
    "OriginGUID": "<origin-guid>"
  }'
```

#### 5. Test the Proxy

```bash
curl http://localhost:8000/api/users/123
```

---

## SDK Access

For programmatic access within .NET applications, use `SwitchboardDaemon.Client` (which exposes the
same models documented above):

```csharp
using Switchboard.Core;

SwitchboardDaemon daemon = new SwitchboardDaemon(settings);

// Configuration
var origins = await daemon.Client.OriginServers.GetAllAsync();
var endpoints = await daemon.Client.ApiEndpoints.GetAllAsync();
var routes = await daemon.Client.EndpointRoutes.GetAllAsync();
var mappings = await daemon.Client.EndpointOriginMappings.GetAllAsync();
var rewrites = await daemon.Client.UrlRewrites.GetAllAsync();
var headers = await daemon.Client.BlockedHeaders.GetAllAsync();

// Users and credentials
var users = await daemon.Client.Users.GetAllAsync();
var credentials = await daemon.Client.Credentials.GetAllAsync();

// Request history
var history = await daemon.Client.RequestHistory.GetRecentAsync(100);
```
