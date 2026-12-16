# Switchboard REST API Reference

This document is a reference for the Switchboard Management REST API. Field names and capitalization
below match exactly what the server sends and accepts.

## Table of Contents

- [Overview](#overview)
- [Authentication](#authentication)
- [Base URL](#base-url)
- [JSON Conventions & Capitalization](#json-conventions--capitalization)
- [Common Response Formats](#common-response-formats)
- [Enumeration](#enumeration)
- [Error Handling](#error-handling)
- [Endpoints](#endpoints)
  - [Health](#health)
  - [Current User](#current-user)
  - [Sign-in and Sessions](#sign-in-and-sessions)
  - [Origin Servers](#origin-servers)
  - [API Endpoints](#api-endpoints)
  - [Endpoint Routes](#endpoint-routes)
  - [Endpoint-Origin Mappings](#endpoint-origin-mappings)
  - [URL Rewrites](#url-rewrites)
  - [Blocked Headers](#blocked-headers)
  - [Users](#users)
  - [Credentials](#credentials)
  - [Request History](#request-history)
  - [TCP Endpoints](#tcp-endpoints)
  - [TCP Sessions](#tcp-sessions)
  - [Analytics](#analytics)
  - [Prometheus Metrics](#prometheus-metrics)
  - [Management History](#management-history)
  - [Listeners](#listeners)
  - [Instance](#instance)
  - [Settings](#settings)
  - [Response Cache](#response-cache)
  - [Automatic TLS (ACME)](#automatic-tls-acme)
  - [Per-Name Certificates (TLS)](#per-name-certificates-tls)
  - [Scripts](#scripts)
  - [System](#system)
  - [Configuration Validation](#configuration-validation)
- [Data Models](#data-models)
  - [Schema Index](#schema-index)
- [Examples](#examples)
- [SDK Access](#sdk-access)

---

## Overview

The Switchboard Management API provides RESTful endpoints for configuring and monitoring the
Switchboard proxy at runtime. All endpoints return JSON and accept JSON request bodies where
applicable.

### Features

- Full CRUD operations for all configuration entities
- Bearer token authentication
- Every list is paged with `EnumerationQuery` and returned as `EnumerationResult` (`maxResults`, `skip`,
  `continuationToken`, `ordering`), from `GET /{resource}` or `POST /{resource}/enumerate`
- Search and typed filters on every list (see [Enumeration](#enumeration))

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
3. **Sign-in sessions**: Opaque session tokens (`sbs_...`) returned by `POST /login` for a user with a
   password. See [Sign-in and Sessions](#sign-in-and-sessions).

All three are sent the same way. The admin token is compared in constant time.

**Administrators.** These are for administrators only: [setting and resetting user passwords](#user-passwords),
[revealing credential tokens](#reveal-a-credential-token), `PUT /settings`, creating, changing, or deleting a user with
`IsAdmin` or that user's credentials (7.4.1), draining and undraining an origin, renewing or deleting a TLS certificate, and
every `/tcp-endpoints` and `/management-history` route. An administrator is
the admin token, or a session or credential of a user with `IsAdmin`. Read-only credentials are refused
(`403`) even when their user is an administrator, except that they may read `/tcp-endpoints`.

### Example

```bash
curl -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/health
```

### First-Time Setup and Default Credentials

On first startup (an empty database), Switchboard creates a default administrator with these credentials:

| What | Default | Used for |
|------|---------|----------|
| Username | `admin` | Dashboard **Email & password** sign-in, `POST /login` |
| Email | `admin@switchboard` | Dashboard **Email & password** sign-in, `POST /login` |
| Password | `password` | Dashboard **Email & password** sign-in, `POST /login` |
| Bearer token | `sbadmin` | Dashboard **Access token** sign-in, `Authorization: Bearer` on any management call |

The bearer token is both `Management.AdminToken` and the token of the "Default Admin Credential" created for
the `admin` user. The administrator has full access: it can create, update, and delete resources. Switchboard logs one
warning when it creates the account and never writes the password or the token to standard output or to its log.

**These defaults are public. Change them before exposing Switchboard beyond your own machine:** change the
password on the dashboard's **Users** page or with `PUT /me/password`, set a new `Management.AdminToken`,
and regenerate or delete the default credential. While `admin` still has the password `password`, the server
logs a warning at startup.

Write operations (POST/PUT/DELETE) require a credential that is not read-only. A read-only credential
may read but receives `403 Forbidden` (`AuthorizationFailed`) on a write; the session is not ended.

```bash
# Sign in with the default email and password; the response's Token is a session token
curl -X POST -H "Content-Type: application/json" \
  -d '{ "Username": "admin@switchboard", "Password": "password" }' \
  http://localhost:9000/_sb/v1.0/login

# Change the password with that session
curl -X PUT -H "Authorization: Bearer sbs_..." -H "Content-Type: application/json" \
  -d '{ "CurrentPassword": "password", "NewPassword": "choose-a-long-password" }' \
  http://localhost:9000/_sb/v1.0/me/password
```

### Postman

[`postman/Switchboard.postman_collection.json`](../postman/Switchboard.postman_collection.json) covers every
route. Its collection variables default to the credentials above:

| Variable | Default | Purpose |
|----------|---------|---------|
| `baseUrl` | `http://localhost:9000/_sb/v1.0` | Management API base URL |
| `accessToken` | `sbadmin` | Bearer token sent by every request |
| `email` | `admin@switchboard` | Email (or username) for **Session > Login** |
| `password` | `password` | Password for **Session > Login** |
| `sessionToken` | (empty) | Set by **Login** from the response's `Token`; sent by **Logout** and **Change my password** |
| `newPassword` | `choose-a-new-long-password` | New password for **Change my password**, which copies it into `password` on success |

To send every request with your session instead of the admin token, run **Login** and set `accessToken` to
the value of `sessionToken`.

---

## Base URL

The default base path is `/_sb/v1.0/`. This can be configured via `Management.BasePath` in settings.

Since v7 the management API is served on a listener of its own (`Management.Hostname`, `Management.Port`
default 9000, `Management.Ssl`), never on the gateway listeners (`Listeners.Http`). A request for the base path
on a gateway port is routed like any other gateway request.

```
http://localhost:9000/_sb/v1.0/
```

---

## JSON Conventions & Capitalization

Capitalization is **not uniform** across the API, so match these conventions exactly:

| Category | Casing | Examples |
|----------|--------|----------|
| **Resource models** (origins, endpoints, routes, mappings, rewrites, blocked headers, users, credentials, request history) | **PascalCase** | `Identifier`, `Hostname`, `Port`, `Ssl`, `TimestampUtc`, `HttpMethod`, `UrlPattern` |
| **Identifier suffixes** | `GUID` / `Id` (as shown) | `GUID`, `EndpointGUID`, `OriginGUID`, `UserGUID`, `Id` |
| **Error responses** | **PascalCase** | `Error`, `Message`, `StatusCode`, `Description` |
| **Settings config tree** | **PascalCase** | `Logging`, `Listeners`, `Database`, `Management` |
| **Settings metadata arrays** | **camelCase** | `restartRequiredSettings`, `runtimeEditableSettings` |
| **Computed endpoints** (`/health`, `/me`, `/history/stats`, `/history/timeseries`, `/history/cleanup`, and the `stats`, `timeseries`, and `cleanup` routes of `/tcp-sessions` and `/management-history`, `/config/validate`) | **camelCase** | `totalRequests`, `bucketStartUtc`, `firstName` |
| **Analytics** (`/analytics/*`) and the TCP session, slow request, and management history records | **PascalCase** | `BucketStartUtc`, `P99`, `ConnectionGUID` |
| **Query-string parameters** | camelCase | `maxResults`, `skip`, `continuationToken`, `ordering`, `search`, `createdAfterUtc`; `start`, `end`, `intervalMinutes` on `/history/timeseries` |

### Request bodies

Send request-body fields in **PascalCase**, spelled exactly as the models in this document (`GUID`,
`EndpointGUID`, `UserGUID`, `Id`). Request bodies are **case-sensitive**: the server ignores a member spelled any
other way, without an error, so a camelCase body is read as if those members were absent. A camelCase
`POST /routes` fails with `Endpoint '' does not exist`; a camelCase `POST /origins` or `POST /endpoints` succeeds
but creates a resource with a generated identifier and default values. The one exception is the enumeration query
body (`POST .../enumerate`), whose member names are matched in any case.

### Null members

Members whose value is null are left out of responses, so treat a missing member as null, even where an example here
shows `null`. These do appear as `null`: `ContinuationToken` in enumeration results, TLS status and certificate fields,
`Scripting` interpreter settings, and most analytics and TCP session fields.

The official dashboard converts automatically (PascalCase on the wire, camelCase internally), so it is
consistent with the shapes documented here.

---

## OpenAPI Documentation

| Endpoint | Description |
|----------|-------------|
| `GET /_sb/v1.0/openapi.json` | OpenAPI 3.0.3 specification document for the management API |
| `GET /_sb/v1.0/swagger` | Interactive Swagger UI for the management API |
| `GET /openapi.json` | The same document at the root, unless the gateway OpenAPI document uses that path |
| `GET /swagger` | The same Swagger UI at the root, unless the gateway Swagger UI uses that path |
| `GET`/`HEAD /_sb/health` | Liveness (`200 OK`, no authentication); answered on every listener |

These endpoints do not require authentication, to allow API discovery and tooling integration. The
base-path copies (under the management `BasePath`) are always available. When `OpenApi.Enable` is on and
the gateway document or Swagger UI is configured at `/openapi.json` or `/swagger` (the defaults), the root
paths serve the gateway's documentation and the management API's is only under the base path. All of these,
including the gateway's document, are served on the management listener only (v7).

```
http://localhost:9000/swagger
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

Every collection is paged. See [Enumeration](#enumeration).

---

## Enumeration

Every collection route returns one page of results in an `EnumerationResult` envelope. No route returns an
unbounded array. Each collection can be read in two equivalent ways:

| GET (query string) | POST (JSON body) | Objects |
|---|---|---|
| `GET /_sb/v1.0/origins` | `POST /_sb/v1.0/origins/enumerate` | [OriginServerConfig](#originserverconfig) |
| `GET /_sb/v1.0/origins/health` | `POST /_sb/v1.0/origins/health/enumerate` | [OriginServerHealthStatus](#originserverhealthstatus) |
| `GET /_sb/v1.0/endpoints` | `POST /_sb/v1.0/endpoints/enumerate` | [ApiEndpointConfig](#apiendpointconfig) |
| `GET /_sb/v1.0/routes` | `POST /_sb/v1.0/routes/enumerate` | [EndpointRoute](#endpointroute) |
| `GET /_sb/v1.0/mappings` | `POST /_sb/v1.0/mappings/enumerate` | [EndpointOriginMapping](#endpointoriginmapping) |
| `GET /_sb/v1.0/rewrites` | `POST /_sb/v1.0/rewrites/enumerate` | [UrlRewrite](#urlrewrite) |
| `GET /_sb/v1.0/headers` | `POST /_sb/v1.0/headers/enumerate` | [BlockedHeader](#blockedheader) |
| `GET /_sb/v1.0/users` | `POST /_sb/v1.0/users/enumerate` | [UserMaster](#usermaster) |
| `GET /_sb/v1.0/credentials` | `POST /_sb/v1.0/credentials/enumerate` | [Credential](#credential) |
| `GET /_sb/v1.0/history` | `POST /_sb/v1.0/history/enumerate` | [RequestHistory](#requesthistory) |
| `GET /_sb/v1.0/listeners` | `POST /_sb/v1.0/listeners/enumerate` | [Listeners](#listeners) |
| `GET /_sb/v1.0/tls/certificates` | `POST /_sb/v1.0/tls/certificates/enumerate` | [Stored certificates](#per-name-certificates-tls) |
| `GET /_sb/v1.0/tcp-endpoints` | `POST /_sb/v1.0/tcp-endpoints/enumerate` | [TcpEndpointConfig](#tcpendpointconfig) |
| `GET /_sb/v1.0/tcp-endpoints/status` | `POST /_sb/v1.0/tcp-endpoints/status/enumerate` | [Live state](#live-state) |
| `GET /_sb/v1.0/tcp-sessions` | `POST /_sb/v1.0/tcp-sessions/enumerate` | [TcpSessionRecord](ANALYTICS.md#list-1) |
| `GET /_sb/v1.0/tcp-sessions/active` | `POST /_sb/v1.0/tcp-sessions/active/enumerate` | [TcpActiveSession](ANALYTICS.md#live-sessions) |
| `GET /_sb/v1.0/analytics/slow-requests` | `POST /_sb/v1.0/analytics/slow-requests/enumerate` | [SlowRequest](ANALYTICS.md#slow-requests) |
| `GET /_sb/v1.0/management-history` | `POST /_sb/v1.0/management-history/enumerate` | [ManagementHistoryRecord](ANALYTICS.md#management-history) |

The same query returns the same page through either form. Both require authentication.

### Query parameters

| Query string | JSON body | Type | Description |
|---|---|---|---|
| `maxResults` | `MaxResults` | integer | Page size. Default `100`. Values below 1 become 1 and values above 1000 become 1000. |
| `skip` | `Skip` | integer | Records to skip before the page (offset paging). Default `0`; negative values become 0. Ignored when a continuation token is supplied. |
| `continuationToken` | `ContinuationToken` | string | The `ContinuationToken` of the previous page. The next page starts after that page's last record (keyset paging). Use the same ordering and filters as the previous request. |
| `ordering` | `Ordering` | string | `CreatedAscending`, `CreatedDescending` (default), `NameAscending`, or `NameDescending`. Case-insensitive in the query string. |
| `createdAfterUtc` | `CreatedAfterUtc` | ISO 8601 | Only records created at or after this time. |
| `createdBeforeUtc` | `CreatedBeforeUtc` | ISO 8601 | Only records created before this time. |
| `search` | `Search` | string | Case-insensitive substring match on the collection's searchable fields (below). `%` and `_` match literally. |

A JSON body uses the PascalCase names. An empty body means the defaults. Unknown body members are ignored.

### Typed filters

| Collection | Query string | JSON body | Search matches |
|---|---|---|---|
| origins | `type` (`Http`/`Tcp`) | `Type` | Identifier, Name, Hostname |
| origins/health | | | Identifier, Name |
| endpoints | | | Identifier, Name |
| routes | `endpoint`, `method` | `EndpointIdentifier`, `HttpMethod` | URL pattern |
| mappings | `endpoint`, `origin` | `EndpointIdentifier`, `OriginIdentifier` | Endpoint and origin identifiers |
| rewrites | `endpoint`, `method` | `EndpointIdentifier`, `HttpMethod` | Source and target patterns |
| headers | | | Header name |
| users | `active` (true/false) | `Active` | Username, Email, FirstName, LastName |
| credentials | `user` (GUID), `active` (true/false) | `UserGUID`, `Active` | Name, Description |
| tls/certificates | `issuer` (`Acme`/`Internal`), `source` (`Configured`/`OnDemand`) | `Issuer`, `Source` | Name, host names on the certificate |
| history | see below | see below | Request path |

`endpoint` and `origin` are exact identifier matches. `method` is an exact, case-insensitive match. `type` is an
origin type name, matched case-insensitively; any other value (a number included) returns `400` naming `type`.

Request history filters:

| Query string | JSON body | Description |
|---|---|---|
| `endpoint` | `EndpointIdentifier` | Exact endpoint identifier |
| `origin` | `OriginIdentifier` | Exact origin identifier |
| `endpointGuid` | `EndpointGUID` | Endpoint GUID; resolved to its identifier on the server |
| `originGuid` | `OriginGUID` | Origin GUID; resolved to its identifier on the server |
| `method` | `HttpMethod` | HTTP method, case-insensitive |
| `status` | `StatusFilter` | Comma-separated status terms: exact codes (`200`), ranges (`403-429`), classes (`4xx`), comparisons (`>=200,<300`, which AND together into one range), and exclusions (`!2xx`, `!404`). A code matches when it matches any included term (or there are none) and no exclusion. |
| `success` | `Success` | `false` for failed requests, `true` for successful ones |

For history, `createdAfterUtc` and `createdBeforeUtc` apply to `TimestampUtc`, and the Created orderings
sort by `TimestampUtc`. Use `ordering=CreatedDescending` (the default) for the most recent requests and
`success=false` for failed ones.

### Ordering

| Collection | Created orderings | Name orderings |
|---|---|---|
| origins, endpoints | `CreatedUtc` | `Name` (a missing name sorts as empty) |
| users | `CreatedUtc` | `Username` |
| credentials | `CreatedUtc` | `Name` |
| routes, mappings, rewrites, headers | primary key `Id` (insertion order; these have no stored creation time) | URL pattern; `EndpointIdentifier`; source pattern; header name |
| history | `TimestampUtc` | request path |
| origins/health | `Identifier` (health is held in memory and has no creation time) | `Name` |

Ties always break on the primary key, in the same direction as the ordering, so paging never skips or
repeats a record. `createdAfterUtc` and `createdBeforeUtc` are ignored for routes, mappings, rewrites,
headers, and origins/health.

### Response

Members appear in this order:

<!-- schema: OriginServerConfigEnumerationResult -->
```json
{
  "Success": true,
  "MaxResults": 2,
  "Skip": 0,
  "ContinuationToken": "c2IxOm9yaWdpbi1i",
  "EndOfResults": false,
  "TotalRecords": 5,
  "RecordsRemaining": 3,
  "TotalMs": 1.42,
  "Objects": [ { "Identifier": "origin-a", "...": "..." }, { "Identifier": "origin-b", "...": "..." } ]
}
```

| Field | Description |
|---|---|
| `Success` | `true` when the query ran |
| `MaxResults` | The effective page size, after clamping |
| `Skip` | Records skipped before this page. `0` when a continuation token was used |
| `ContinuationToken` | Opaque token for the next page; `null` on the last page. Do not parse it |
| `EndOfResults` | `true` when no records follow this page |
| `TotalRecords` | Records matching the filters (independent of paging) |
| `RecordsRemaining` | Matching records after the last record on this page |
| `TotalMs` | Server time spent on the query, in milliseconds |
| `Objects` | The page of records |

### Paging through a collection

```
GET /_sb/v1.0/history?maxResults=500&success=false
GET /_sb/v1.0/history?maxResults=500&success=false&continuationToken=<ContinuationToken from the previous page>
```

Repeat until `EndOfResults` is `true`. Continuation tokens stay correct while rows are added or deleted
elsewhere in the collection. A token whose record has since been deleted returns `400`; start again from
the first page.

### Errors

A malformed value returns `400 Bad Request` with a `Description` naming the parameter, for example
`Invalid 'maxResults': 'ten' is not an integer between 1 and 1000.` This covers non-numbers, unknown
orderings, bad dates, GUIDs, and booleans, an invalid `status` filter, a malformed continuation token, and a
malformed JSON body.

The pre-v6 `take`, `count`, `start`, and `end` parameters were removed with no aliases; like any other
unrecognized parameter they are ignored. Use `maxResults`, `skip` or `continuationToken`, and
`createdAfterUtc`/`createdBeforeUtc`. `GET /history/recent` and `GET /history/failed` were removed; use
`ordering` and `success=false`. The history `endpoint` and `origin` parameters are now identifiers; use
`endpointGuid` and `originGuid` for GUIDs.

### Embedded list limits

Lists embedded in a single record have fixed maximums. Create and update requests over a maximum return `400`
naming the field (see [Policy Validation Errors](#policy-validation-errors)).

| Record | List | Maximum |
|---|---|---|
| Endpoint | `Hosts` | 64 |
| Endpoint | `MatchConditions` | 64 |
| Endpoint | `Match` (v7.4.0) | 8 levels, 128 nodes |
| Endpoint | `HeaderRules` | 128 |
| Endpoint | `PinningRules` | 64 |
| Endpoint | `PinningRules[n].Values` | 256 |
| Endpoint | `Authentication.ApiKey.Keys` | 256 |
| Endpoint | `Authentication.Jwt.ValidIssuers`, `ValidAudiences`, `AllowedAlgorithms`, `ForwardClaims` | 64 each |
| Endpoint | `Authentication.Basic.Users` | 256 |
| Endpoint | `Authentication.ForwardAuth.RequestHeaders`, `ResponseHeaders` | 64 each |
| Endpoint | `RetryPolicy.RetryOnStatusCodes` | 64 |
| Endpoint | `IpFilter.Cidrs` | 256 |
| Endpoint, global settings | `Cors.AllowedOrigins`, `AllowedMethods`, `AllowedHeaders`, `ExposedHeaders` | 128 each |
| Origin | `HealthCheckRules.Headers` | 64 |
| Credential | `ApiKeyEndpoints` | 256 |
| Global settings | `Forwarding.TrustedProxies` | 256 |
| Global settings | `ErrorResponses` | 200 (one per status code 400-599) |
| Global settings | `Acme.HostNames` | 100 (the most names one certificate order takes) |
| Origin health | `History` (check samples) | 200, oldest dropped first |

Lists in computed, single-object responses are capped too, and each capped list comes with its full count. A
list that hits its cap holds the first entries in the stated order.

| Response | List | Maximum | Full count |
|---|---|---|---|
| `GET /listeners`, `GET /listeners/{id}` ([ListenerInfo](#listenerinfo)) | `Endpoints` | 100 | `EndpointCount` |
| Origin drain routes ([OriginDrainStatus](#origindrainstatus)) | `Followers` | 100 | `FollowerCount` |
| Origin drain routes ([OriginDrainStatus](#origindrainstatus)) | `Instances` (by identifier) | 100 | `InstanceCount` |
| `GET /origins/health`, `GET /origins/{id}/health` ([OriginServerHealthStatus](#originserverhealthstatus)) | `Instances` (by identifier) | 100 | `InstanceCount` |
| `GET /acme`, `POST /acme/renew` | `HostNames`, `SkippedHostNames`, `ExcludedHostNames`, `Certificate.DnsNames` | 100 each | `HostNameCount`, `SkippedHostNameCount`, `ExcludedHostNameCount`, `Certificate.DnsNameCount` |
| `GET /cache` | `endpoints` | 100 | `endpointCount` |
| `POST /config/validate` | `errors`, `warnings` | 1000 each | `errorCount`, `warningCount` (and `truncated`) |
| `POST /config/validate`, `DuplicateOriginAddress` warning | `origins` | 100 | `originCount` |
| `GET /history/timeseries` | `buckets` | 1000 (a wider range is rejected with `400`) | - |
| `GET /tcp-sessions/timeseries`, `GET /management-history/timeseries` | `buckets` | 1000 (a wider range is rejected with `400`) | - |
| `GET /analytics/series`, `GET /analytics/gauges` | `Points` per series | 1000 (a wider window is rejected with `400`) | - |
| `GET /analytics/series`, `GET /analytics/breakdown` | `Series`, `Rows` | `top` (1 to 50) plus one `(other)` | `GroupCount` |
| `GET /analytics/gauges` | `Series` | `top` (1 to 50) per request | `GroupCount` |
| `GET /analytics/histogram` | `Bins` | 120 | `Count` (samples) |
| `GET /analytics/catalog` | `Listeners`, `Endpoints`, `TcpEndpoints`, `Origins` | 100 each | `ListenerCount`, `EndpointCount`, `TcpEndpointCount`, `OriginCount` |
| Windowed `/analytics/*` routes | `Instances` | 100 | - |
| `GET /analytics/live` | `Listeners`, `Connections`, `DrainingOrigins`, `OtherInstances` | 100, 500, 100, 100 | `ListenerCount`, `ConnectionCount`, `DrainingOriginCount`, `OtherInstanceCount` |
| `GET /analytics/storage` | `Groups`, `Tiers`, `Tips`, `Warnings` | 10, 4, 12, 4 | - |

`GET /settings` and the `PUT /settings` response leave out the entity lists (`Endpoints`, `Origins`,
`TcpEndpoints`, `BlockedHeaders`); read them from their collection routes (see [Settings](#get-settings)).

---

## Error Handling

### Error Response Structure

Error responses are **PascalCase**:

<!-- schema: ApiErrorResponse -->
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
| `Inactive` | 401 | Account, credentials, or resource is inactive (`POST /login` returns it with `403` for an inactive user) |
| `InternalError` | 500 | Internal server error |
| `InvalidRange` | 400 | Invalid range specified |
| `InUse` | 409 | Resource is currently in use |
| `NotEmpty` | 400 | Resource is not empty |
| `NotFound` | 404 | Resource not found |
| `PasswordChangeRequired` | 403 | A sign-in session must change its password (`PUT /me/password`) before calling this route |
| `ServiceUnavailable` | 503 | Gateway: endpoint in maintenance, or a pinning rule's origin is unavailable |
| `SettingsFileBlockedHeader` | 409 | `DELETE` on a blocked header from the settings file (see [Settings-file endpoints](#settings-file-endpoints)) |
| `SettingsFileDisabled` | 409 | `PUT /settings` on an instance embedded with no settings file (`SwitchboardHostOptions.SettingsFilePath` null; see [Update Settings](#update-settings)) |
| `SettingsFileEndpoint` | 409 | `PUT` or `DELETE` on an endpoint defined in the settings file (see [Settings-file endpoints](#settings-file-endpoints)) |
| `SettingsFileMapping` | 409 | `POST` or `DELETE` on an origin mapping of a settings-file endpoint |
| `SettingsFileOrigin` | 409 | `PUT` or `DELETE` on an origin defined in the settings file (drain and undrain still work) |
| `SettingsFileRewrite` | 409 | `POST`, `PUT`, or `DELETE` on a URL rewrite of a settings-file endpoint |
| `SettingsFileRoute` | 409 | `POST`, `PUT`, or `DELETE` on a route of a settings-file endpoint |
| `SettingsFileTcpEndpoint` | 409 | `PUT` or `DELETE` on a TCP endpoint defined in the settings file |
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

A list over its [maximum](#embedded-list-limits) is reported as, for example,
`Hosts has 65 entries; the maximum is 64.` Credentials are checked the same way on create and update
(`Invalid credential: ApiKeyEndpoints has 257 entries; the maximum is 256.`).

Most out-of-range numbers are clamped to the documented range. These are refused with `400 Invalid request body`:

- On origins: `Port` outside 0-65535, `HealthCheckIntervalMs` below 250, thresholds, `MaxParallelRequests`, and
  `RateLimitRequestsThreshold` below 1, and negative capture sizes.
- On endpoints: negative `TimeoutMs`, `MaxRequestBodySize`, and capture sizes.

### Origin Type, HealthFrom, and Labels Errors

An origin's `Type`, `HealthFrom`, and `Labels` are checked against the other origins and mappings. Each
rejection is a `400 BadRequest` whose `Description` starts with its code, so clients can tell the cases apart:

| Code | Status | When |
|------|--------|------|
| `InvalidOriginLabels` | 400 | More than 4 labels, a key that does not match `^[a-z][a-z0-9_]{0,31}$` or names a built-in metric attribute (such as `origin`, `endpoint`, `code`), or a value over 64 characters |
| `InvalidHealthFrom` | 400 | `HealthFrom` names the origin itself, an origin that does not exist, or an origin with its own `HealthFrom` (one level only); or this origin is itself a `HealthFrom` source |
| `HttpEndpointRequiresHttpOrigin` | 400 | A mapping from an HTTP endpoint to a `Tcp` origin is created, or a mapped origin is changed to `Tcp` |
| `OriginHasHealthFollowers` | 409 | Deleting an origin that other origins name in `HealthFrom` |

```json
{
  "Error": "BadRequest",
  "StatusCode": 400,
  "Description": "InvalidHealthFrom: HealthFrom names origin 'web-2', which takes its health from 'web-1'; only one level is allowed."
}
```

### TCP Endpoint Errors

TCP endpoints (see [TCP Endpoints](#tcp-endpoints)) are checked against the listeners and origins. Each rejection's
`Description` starts with its code:

| Code | Status | When |
|------|--------|------|
| `TcpEndpointIdentifierInvalid` | 400 | `Identifier` is empty or longer than 255 characters |
| `TcpEndpointExists` | 409 | Create with an `Identifier` that already exists |
| `TcpEndpointListenerRequired` | 400 | `Listener` is empty |
| `TcpEndpointListenerNotFound` | 400 | `Listener` names no listener in this instance's settings (a warning in `/config/validate`, since another instance sharing the database may run it) |
| `TcpEndpointListenerNotTcp` | 400 | `Listener` names an HTTP listener |
| `TcpEndpointListenerInUse` | 409 | Another TCP endpoint already serves the listener (one endpoint per TCP listener) |
| `TcpEndpointOriginsRequired` | 400 | `OriginServers` is empty |
| `TcpEndpointOriginsInvalid` | 400 | `OriginServers` has more than 64 entries or names an origin twice |
| `TcpEndpointOriginNotFound` | 400 | An entry of `OriginServers` names no origin |
| `TcpEndpointRequiresTcpOrigin` | 400 | An entry of `OriginServers` names an origin whose `Type` is `Http`, or an origin a TCP endpoint uses is changed to `Http` |
| `TcpEndpointLoadBalancingUnsupported` | 400 | `LoadBalancing` is not `RoundRobin`, `Random`, `LeastConnections`, `FirstAvailable`, or `Hash` |
| `TcpEndpointIpFilterInvalid` | 400 | An `IpFilter.Cidrs` entry is not an address or CIDR range |
| `TcpEndpointHandlerInvalid` | 400 | `Handler` is not 1 to 64 letters, digits, `_`, `-`, `.`, or `:` (the hook key rule shared with `Hooks.DecisionHandler` and `Hooks.WebSocketInterceptor`) |
| `OriginInUseByTcpEndpoint` | 409 | Deleting an origin that a TCP endpoint lists |

---

## Endpoints

### Health

#### Liveness (gateway listener)

```
GET /_sb/health
HEAD /_sb/health
```

Answered by Switchboard itself on the gateway listener with `200` and the text body `OK` (none for `HEAD`),
with `Cache-Control: no-store`. It is not part of the management API: it works when `Management.Enable` is
`false`, needs no credentials, is never forwarded to an origin (a catch-all route does not capture it), and
takes precedence over a management API whose `BasePath` is `/_sb`. Use it for container, load balancer, and
orchestrator probes. The Docker image's `HEALTHCHECK` uses it (see the README's Container Health Check).

It is liveness only: it stays `200` while the instance is drained or shutting down.

#### Readiness (every listener)

```
GET /_sb/ready
HEAD /_sb/ready
```

Answered by Switchboard itself on every gateway listener and on the management listener, with the same rules
as `/_sb/health` (no credentials, never forwarded, `Cache-Control: no-store`, no body for `HEAD`). It answers
`200` with the text body `Ready` when the instance wants traffic, and `503` while it is starting, drained (see
[Instance](#instance)), or shutting down, with the state as the body: `Starting`, `Drained`, or
`ShuttingDown`. Point load balancer health checks and Kubernetes readiness probes at it.

#### Get System Health

```
GET /_sb/v1.0/health
```

Requires credentials like the rest of the management API (when `Management.RequireAuthentication` is on). For
an unauthenticated liveness probe use `GET /_sb/health` above.

Returns the health status of the Switchboard instance. Response fields are **camelCase**:

<!-- schema: HealthResponse -->
```json
{
  "status": "healthy",
  "timestamp": "2026-07-29T10:30:00.0000000Z",
  "version": "7.2.0"
}
```

---

### Current User

#### Get Current User

```
GET /_sb/v1.0/me
```

Returns information about the caller: the admin token, or the user behind a credential or sign-in session.
Response fields are **camelCase**:

```json
{
  "guid": "550e8400-e29b-41d4-a716-446655440000",
  "username": "jsmith",
  "email": "jsmith@example.com",
  "firstName": "John",
  "lastName": "Smith",
  "isAdmin": true,
  "isReadOnly": false,
  "active": true,
  "hasPassword": true,
  "authMethod": "Session",
  "mustChangePassword": false,
  "sessionExpiresUtc": "2026-07-29T18:30:00.0000000Z"
}
```

| Field | Description |
|-------|-------------|
| `isAdmin` | Whether the user is an administrator |
| `isReadOnly` | True for a read-only credential, whose writes are refused even when `isAdmin` is true (7.5.0) |
| `authMethod` | `AdminToken`, `Credential`, or `Session` |
| `mustChangePassword` | True when a session must change its password before calling anything else. Always false for the admin token and credentials |
| `sessionExpiresUtc` | When the session expires. Sessions only; omitted otherwise |
| `hasPassword` | Whether the user can sign in with a password. Users only; omitted for the admin token |

A session whose user must change their password may still call `GET /me`.

---

### Sign-in and Sessions

Users with a password can sign in and use the returned session token like any other bearer token.

```
POST /_sb/v1.0/login          (unauthenticated)
POST /_sb/v1.0/logout
PUT  /_sb/v1.0/me/password
```

#### Sign In

```http
POST /_sb/v1.0/login
Content-Type: application/json

{ "Username": "jsmith", "Password": "choose-a-long-password" }
```

`Username` may also be the user's email address. Response `200`:

<!-- schema: LoginResponse -->
```json
{
  "Token": "sbs_0Yx2...",
  "ExpiresUtc": "2026-07-29T18:30:00.0000000Z",
  "MustChangePassword": false,
  "UsingDefaultPassword": false,
  "User": { "GUID": "770e8400-e29b-41d4-a716-446655440002", "Username": "jsmith", "HasPassword": true, "MustChangePassword": false, "...": "..." }
}
```

`UsingDefaultPassword` is `true` when the user signed in with the default administrator password
(`password`). It is a suggestion only: the session is not restricted. The dashboard offers to change the
password and lets the user skip.

| Status | When |
|--------|------|
| `400` | `Username` or `Password` is missing |
| `401` | `AuthenticationFailed` with `"Description": "The username or password is incorrect."`. The same response for an unknown user, a wrong password, and a user with no password |
| `403` | `Inactive`: the password is correct but the user is inactive |
| `429` | `SlowDown` with `Retry-After` (seconds): too many failed attempts |

**Throttling.** Failed attempts are counted per client address and per username. After 10 failures within 5
minutes, sign-in returns `429` for that address or username until the oldest failure is 5 minutes old. A
successful sign-in clears the username's count. Unknown users cost the same work as known ones, so response
time does not reveal which accounts exist. Counts are in memory, per instance.

**Sessions.** A session token is an opaque random value (`sbs_` followed by 32 random bytes, base64url). The
server keeps only its SHA-256 hash, in memory, so sessions end when the server restarts and are not shared
between instances. A session has the permissions of its user (`IsAdmin` included) and is never read-only. It
ends:

- `Management.SessionLifetimeMinutes` after sign-in (default 480; 5 to 10080). There is no sliding renewal.
- On `POST /logout` with that token.
- When an administrator sets or resets the user's password.
- When the user changes their password (their other sessions end; the session used stays signed in).
- When the user is deactivated or deleted.

A request with an ended session returns `401` with a description saying the session expired or was ended.

**Password change required.** While the user's `MustChangePassword` is true (after a reset, or when an
administrator set it), a session may only call `GET /me`, `PUT /me/password`, and `POST /logout`. Every other
route returns `403`:

<!-- schema: ApiErrorResponse -->
```json
{
  "Error": "PasswordChangeRequired",
  "Message": "You must change your password before making this request.",
  "StatusCode": 403,
  "Description": "Change your password with PUT /_sb/v1.0/me/password before using the management API."
}
```

#### Sign Out

```
POST /_sb/v1.0/logout
```

Ends the session whose token is sent. Returns `204`. With the admin token or a credential there is no
session to end; the route still returns `204`. Without a valid token it returns `401`.

#### Change Your Password

```http
PUT /_sb/v1.0/me/password
Content-Type: application/json

{ "CurrentPassword": "temporary-or-old-password", "NewPassword": "a-new-long-password" }
```

Session tokens only (the admin token and credentials get `403`). Returns `204`, clears `MustChangePassword`,
and ends the user's other sessions. Returns `400` when a field is missing, the current password is wrong, the
new password is outside 8 to 256 characters, or it equals the current one. Wrong current passwords count
toward the sign-in throttle (`429`).

---

### Origin Servers

Origin servers are backend services that Switchboard proxies requests to.

#### List Origin Servers

```
GET /_sb/v1.0/origins
```

```
POST /_sb/v1.0/origins/enumerate
```

**Query Parameters / Body:** the [enumeration parameters](#enumeration). `search` matches Identifier, Name,
and Hostname. `type` (body `Type`) returns only origins of that type, `Http` or `Tcp`, filtered and counted in
the database, so `TotalRecords` and paging cover only that type (for example `GET /origins?type=Tcp` for the
origins a TCP endpoint may reference). Omit it for every type.

**Response:** [EnumerationResult](#response) of [OriginServerConfig](#originserverconfig)

#### Create Origin Server

```
POST /_sb/v1.0/origins
```

**Request Body:** [OriginServerConfig](#originserverconfig) (`GUID` is derived from `Identifier`)

**Response:** `201 Created` with the created [OriginServerConfig](#originserverconfig); `400` when
`HealthCheckRules` is invalid (see [Policy Validation Errors](#policy-validation-errors)), or when `Labels` or
`HealthFrom` is invalid (see [Origin Type, HealthFrom, and Labels Errors](#origin-type-healthfrom-and-labels-errors))

#### Get / Update / Delete Origin Server

```
GET    /_sb/v1.0/origins/{guid}
PUT    /_sb/v1.0/origins/{guid}
DELETE /_sb/v1.0/origins/{guid}
```

`{guid}` is the origin's GUID or its identifier (URL-encoded), as on the [drain](#drain-an-origin-server) and
[health](#get-origin-server-health) routes; `404` when no origin matches. `GET`/`PUT` return the
[OriginServerConfig](#originserverconfig); `DELETE` returns `204 No Content`. `PUT`
returns `400` when the origin's policies, `Labels`, or `HealthFrom` are invalid, or when it changes `Type` to
`Tcp` while an HTTP endpoint maps the origin (`HttpEndpointRequiresHttpOrigin`). Deleting an origin also deletes
its endpoint mappings. `DELETE` returns `409 Conflict` (`OriginHasHealthFollowers`) while other origins name it
in `HealthFrom`; change or clear their `HealthFrom` first. It also returns `409 Conflict`
(`OriginInUseByTcpEndpoint`) while a TCP endpoint lists the origin. Each message names at most 10 followers or
TCP endpoints, in ordinal order, then `and N more`. Changing the `Type` of an origin a TCP
endpoint uses to `Http` is `400` (`TcpEndpointRequiresTcpOrigin`).

#### Drain an Origin Server

```
GET  /_sb/v1.0/origins/{guid}/drain
POST /_sb/v1.0/origins/{guid}/drain
POST /_sb/v1.0/origins/{guid}/undrain
```

A draining origin gets no new requests, while requests and WebSocket tunnels in flight finish. Its
`HealthFrom` followers and its DNS instances drain with it, and affinity never pins a request to it: affinity
cookies and sticky hashing pick another origin, and a pinning rule naming it falls back (`Reject` answers
`503`). See [Draining an origin](LOAD_BALANCING.md#draining-an-origin) for a rolling-restart script.

`{guid}` is the origin's GUID or its identifier (URL-encoded). An instance of an origin expanded from DNS can be
addressed by its name (`api%4010.0.0.7`) or its GUID.

- `POST .../drain` (admin only): starts the drain and stores it (`Draining`, `DrainStartedUtc`), so it survives
  a restart and other Switchboard instances sharing the database apply it on their next configuration reload.
  Draining a draining origin keeps the original start time (and its options). An instance's drain is held in
  memory by this Switchboard instance only. Optional JSON body (7.2.0), [OriginDrainOptions](#origindrainoptions):
  one deadline for pins, TCP sessions, and WebSockets, stored with the drain so every instance applies it. No body
  (or `{}`) is the 7.1.0 drain.
- `POST .../undrain` (admin only): ends the drain. An instance whose address left DNS keeps draining.
- `GET .../drain` (any credential): the current state and the work still in flight on this Switchboard
  instance.

**Request body (optional, `POST .../drain` only):**

<!-- body: POST /_sb/v1.0/origins/{guid}/drain -->
```json
{
  "DeadlineMs": 60000,
  "CloseWebSockets": true,
  "WebSocketCloseCode": 1001
}
```

**Response:** [OriginDrainStatus](#origindrainstatus); `400` for a body that is not `OriginDrainOptions` JSON or a
`WebSocketCloseCode` a close frame cannot carry, `401` without a credential, `403` for a read-only credential or a
user who is not an administrator (POST only), `404` when no origin matches.

**Example:**

<!-- schema: OriginDrainStatus -->
```json
{
  "Identifier": "backend-api-1",
  "GUID": "550e8400-e29b-41d4-a716-446655440000",
  "Parent": null,
  "Address": null,
  "Draining": true,
  "DrainedDirectly": true,
  "DrainSource": null,
  "DrainStartedUtc": "2026-12-07T10:15:00.0000000Z",
  "AddressRemoved": false,
  "InFlightRequests": 3,
  "TcpConnections": 0,
  "WebSocketConnections": 1,
  "DeadlineUtc": "2026-12-07T10:16:00.0000000Z",
  "AffinityPinsUntilUtc": "2026-12-07T10:16:00.0000000Z",
  "Idle": false,
  "Followers": [ "backend-api-1-grpc" ],
  "FollowerCount": 1,
  "Instances": null,
  "InstanceCount": 0
}
```

#### List Origin Server Health

```
GET  /_sb/v1.0/origins/health
POST /_sb/v1.0/origins/health/enumerate
```

Returns the live health status of every origin server, including uptime, a rolling window of individual
check results, and the most recent error. Health is tracked in memory by the background health checker
and is not persisted. Origins that resolve to the same target (method + scheme + host + port + URL) are
probed by a single shared check and report consistent health.

Accepts the [enumeration parameters](#enumeration). `search` matches Identifier and Name. Health has no
creation time, so the Created orderings sort by Identifier and the created-time filters do not apply.

**Response:** [EnumerationResult](#response) of [OriginServerHealthStatus](#originserverhealthstatus)

#### Get Origin Server Health

```
GET /_sb/v1.0/origins/{guid}/health
```

Returns the live health status of a single origin server, addressed by the same deterministic `GUID`
used for its configuration or by its identifier (URL-encoded), as on the [drain routes](#drain-an-origin-server).
An identifier that names no origin is `404`. For an origin with a `HealthFrom`, `HealthFrom` names the source and every health
field is the source's, read live. For an origin with `Connection.ExpandAddresses` or `Connection.Srv` (7.4.0),
`Instances` lists each instance (`origin@address`, or `origin@address:port` for SRV, with `SrvTarget`,
`SrvPriority`, and `SrvWeight`), at most 100 by identifier, and `InstanceCount` is the full count; the GUID of an
instance's name returns that instance. Such an origin runs no check of its own, so its health fields summarize
its instances: `IsHealthy` while any instance still in DNS is healthy, `HealthyInstanceCount` healthy instances
out of `InstanceCount`, the earliest `FirstCheckUtc`, the latest `LastCheckUtc` and transition times, uptime and
downtime summed over the instances, `History` merged from the instances' checks (the most recent 200), and no
`ConsecutiveSuccesses`, `ConsecutiveFailures`, or `LastError` (read them on each instance).

**Response:** [OriginServerHealthStatus](#originserverhealthstatus); `404` when no origin matches the GUID or
identifier.

**Example:**

<!-- schema: OriginServerHealthStatus -->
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
GET  /_sb/v1.0/endpoints              (enumeration parameters)
POST /_sb/v1.0/endpoints/enumerate    (enumeration query body)
POST /_sb/v1.0/endpoints
```

**Response:** [EnumerationResult](#response) of [ApiEndpointConfig](#apiendpointconfig) (`search` matches
Identifier and Name), or the created [ApiEndpointConfig](#apiendpointconfig). Create returns `400` when a
policy is invalid (see [Policy Validation Errors](#policy-validation-errors)).

#### Get / Update / Delete

```
GET    /_sb/v1.0/endpoints/{guid}
PUT    /_sb/v1.0/endpoints/{guid}
DELETE /_sb/v1.0/endpoints/{guid}
```

`{guid}` is the endpoint's GUID or its identifier (URL-encoded), as on the origin and TCP endpoint routes; `404`
when no endpoint matches. Deleting an endpoint also deletes its routes, origin mappings, and URL rewrites. `PUT` returns `400` when a
policy is invalid. On update, pinning rules are also checked against the origins
mapped to the endpoint: a rule whose `Origin` is not mapped is rejected. Policy changes take effect on the
next request.

#### Settings-file endpoints

Endpoints defined in the settings file are copied to the database at every start (a stored copy that differs from
the file is updated, keeping its GUID), so every instance sharing the database lists them, but the instance that
defines them keeps using its file definition. When instances sharing the database define an endpoint differently,
the stored copy is the last starter's. An endpoint removed from the settings file stays in the database and is then
managed through the API. Every endpoint the API
returns has `Source`: `SettingsFile` for an endpoint in this instance's settings file, `Database` otherwise.
`PUT` and `DELETE` on a `SettingsFile` endpoint are refused, and nothing is stored:

<!-- schema: ApiErrorResponse -->
```json
{
  "Error": "SettingsFileEndpoint",
  "Message": "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API.",
  "StatusCode": 409
}
```

To change or remove such an endpoint, edit the settings file and restart. `Source` describes the instance that
answered: another instance sharing the database whose settings file does not define the endpoint reports
`Database` and accepts changes, which take effect there only.

The other resources the settings file defines are treated the same way. Each one the API returns has `Source`,
and a change that would be stored and ignored is refused with `409`, a code of its own, and the same message
naming the resource ("The specified origin is hard-coded in the system's configuration file and cannot be edited
via the API."):

| Resource | Refused | Error | Name in the message |
|----------|---------|-------|---------------------|
| Origin from the settings file | `PUT`, `DELETE` (drain and undrain still work) | `SettingsFileOrigin` | origin |
| TCP endpoint from the settings file | `PUT`, `DELETE` | `SettingsFileTcpEndpoint` | TCP endpoint |
| Route of a settings-file endpoint | `POST`, `PUT` (also a `PUT` that moves a route onto such an endpoint), `DELETE` | `SettingsFileRoute` | route |
| Origin mapping of a settings-file endpoint | `POST`, `DELETE` | `SettingsFileMapping` | origin mapping |
| URL rewrite of a settings-file endpoint | `POST`, `PUT` (also a move onto such an endpoint), `DELETE` | `SettingsFileRewrite` | URL rewrite |
| Blocked header from the settings file (any case) | `DELETE` | `SettingsFileBlockedHeader` | blocked header |

Routes, mappings, and rewrites follow their endpoint's `Source`. A request that is invalid anyway (for example a
mapping to an origin that does not exist) still gets its `400` first.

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

#### Hash a Password for HTTP Basic Authentication

```
POST /_sb/v1.0/auth/basic/hash
```

Hashes a password for an endpoint's [HTTP Basic users](POLICIES.md#authenticationbasic)
(`Authentication.Basic.Users[].PasswordHash`; v7.4.0). Nothing is stored: put the returned hash on the endpoint
with `PUT /endpoints/{guid}` or in `sb.json`, so a plaintext password never enters the configuration. Requires
write access (any user or credential that may change endpoints). Body ([BasicPasswordHashRequest](#schema-index)):

<!-- body: POST /_sb/v1.0/auth/basic/hash -->
```json
{ "Password": "correct horse battery staple" }
```

Response `200` ([BasicPasswordHashResponse](#schema-index)), sent with `Cache-Control: no-store`. A new random
salt is used each time, so the same password gives a different hash:

<!-- schema: BasicPasswordHashResponse -->
```json
{
  "PasswordHash": "pbkdf2-sha256$210000$Zm9vYmFyYmF6cXV4MTIzNA==$k1Zb0x3Yd2t8n4oQyK8Jt5zU0e8hV3qXq2c9yW1fP6E=",
  "Algorithm": "pbkdf2-sha256",
  "Iterations": 210000
}
```

| Status | When |
|--------|------|
| `400` | No body, or the password is not 8 to 256 characters |
| `401` | Unauthenticated |
| `403` | A read-only credential, or a session that must change its password first |

The password is never logged, and management history masks it (and any `PasswordHash` in endpoint bodies).
When embedding, `BasicAuthenticator.HashPassword(password)` (namespace `Switchboard.Core.Policies`) does the same
without the API.

### Endpoint Routes

Routes define URL patterns that map to API endpoints.

```
GET    /_sb/v1.0/routes            (enumeration parameters; filters: endpoint, method)
POST   /_sb/v1.0/routes/enumerate  (RouteEnumerationQuery body)
POST   /_sb/v1.0/routes
GET    /_sb/v1.0/routes/{id}
PUT    /_sb/v1.0/routes/{id}
DELETE /_sb/v1.0/routes/{id}
```

**Body / Response:** [EndpointRoute](#endpointroute); the list routes return an [EnumerationResult](#response)
(`search` matches the URL pattern). The `{id}` is the integer primary key. Set
`EndpointIdentifier` on create; `EndpointGUID` is filled in from it.

`UrlPattern` uses `{name}` for a single segment and `{*name}` as the entire last segment for a
catch-all that matches zero or more remaining segments (for example `/api/{*rest}` matches `/api`,
`/api/users`, and `/api/users/42/orders`). Routes without a catch-all always take precedence over
catch-all routes; among catch-alls the longest literal prefix wins. See
[Route Patterns and Catch-All Routes](../README.md#route-patterns-and-catch-all-routes) for the full rules.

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
GET    /_sb/v1.0/mappings            (enumeration parameters; filters: endpoint, origin)
POST   /_sb/v1.0/mappings/enumerate  (MappingEnumerationQuery body)
POST   /_sb/v1.0/mappings
GET    /_sb/v1.0/mappings/{id}
DELETE /_sb/v1.0/mappings/{id}
```

**Body / Response:** [EndpointOriginMapping](#endpointoriginmapping); the list routes return an
[EnumerationResult](#response) (`search` matches both identifiers). There is no `PUT` for mappings.
Set `EndpointIdentifier` and `OriginIdentifier` on create; the GUIDs are filled in from them. An endpoint whose `Action` is `Respond` or `Redirect` (v7.4.0)
takes no origins: creating a mapping to it is `400` with a description starting `InvalidEndpointAction:`, and so is
changing an endpoint that has mappings to one of those actions (delete its mappings first).

---

### URL Rewrites

URL rewrites transform request URLs before forwarding to origin servers.

```
GET    /_sb/v1.0/rewrites            (enumeration parameters; filters: endpoint, method)
POST   /_sb/v1.0/rewrites/enumerate  (RewriteEnumerationQuery body)
POST   /_sb/v1.0/rewrites
GET    /_sb/v1.0/rewrites/{id}
PUT    /_sb/v1.0/rewrites/{id}
DELETE /_sb/v1.0/rewrites/{id}
```

**Body / Response:** [UrlRewrite](#urlrewrite); the list routes return an [EnumerationResult](#response)
(`search` matches the source and target patterns).

`SourcePattern` accepts the same syntax as a route `UrlPattern`, including a final `{*name}` catch-all.
Values it captures replace `{name}` (or `{*name}`) placeholders in `TargetPattern`, so
`/legacy/{*rest}` with target `/v2/{rest}` forwards `/legacy/users/5` as `/v2/users/5`. A catch-all
carries the raw remainder, including a trailing slash. `POST` and `PUT` return `400 Bad Request` for an
invalid `SourcePattern` (message prefix `Invalid source pattern`).

---

### Blocked Headers

Globally blocked headers are not forwarded from client requests to origin servers.

```
GET    /_sb/v1.0/headers             (enumeration parameters)
POST   /_sb/v1.0/headers/enumerate   (enumeration query body)
POST   /_sb/v1.0/headers
GET    /_sb/v1.0/headers/{id}
DELETE /_sb/v1.0/headers/{id}
```

**Body / Response:** [BlockedHeader](#blockedheader); the list routes return an [EnumerationResult](#response)
(`search` matches the header name). There is no `PUT` for blocked headers.

---

### Users

User accounts for Management API access.

```
GET    /_sb/v1.0/users             (enumeration parameters; filter: active)
POST   /_sb/v1.0/users/enumerate   (UserEnumerationQuery body)
POST   /_sb/v1.0/users
GET    /_sb/v1.0/users/{guid}
PUT    /_sb/v1.0/users/{guid}
DELETE /_sb/v1.0/users/{guid}
```

**Body / Response:** [UserMaster](#usermaster) (`GUID` is auto-generated); the list routes return an
[EnumerationResult](#response) (`search` matches Username, Email, FirstName, and LastName). Deleting a user also deletes
their credentials and ends their sign-in sessions. Deactivating a user (`Active: false`) ends their sessions.

Create and update never change a password: a `PasswordHash` field in the body is ignored, and
`MustChangePassword` and `PasswordChangedUtc` keep their stored values on update (they are false and null on
create). Use the password routes below. The password hash is never returned.

#### User Passwords

Administrators only (see [Authentication](#authentication)).

```
PUT  /_sb/v1.0/users/{guid}/password
POST /_sb/v1.0/users/{guid}/password/reset
```

**Set a password.**

```http
PUT /_sb/v1.0/users/{guid}/password
Content-Type: application/json

{ "Password": "choose-a-long-password", "MustChangePassword": false }
```

Returns `204` and ends the user's sessions. `MustChangePassword` (default false) makes the user change the
password at their next sign-in. `400` when the password is outside 8 to 256 characters (the description names
the problem), `403` for a non-administrator or a read-only credential, `404` for an unknown user.

**Reset a password.** No body. Generates a random 16-character temporary password (upper- and lower-case
letters, digits, and symbols, without look-alike characters), sets `MustChangePassword`, and ends the user's
sessions. Response `200`; the temporary password is shown only here:

<!-- schema: PasswordResetResponse -->
```json
{
  "UserGUID": "770e8400-e29b-41d4-a716-446655440002",
  "TemporaryPassword": "q7R#mK2v!xP9tZ4w",
  "MustChangePassword": true
}
```

Passwords are stored as salted PBKDF2-HMAC-SHA256 hashes (210,000 iterations, 16-byte random salt) and are
never logged or returned.

---

### Credentials

Bearer token credentials for API authentication.

```
GET    /_sb/v1.0/credentials                 (enumeration parameters; filters: user, active)
POST   /_sb/v1.0/credentials/enumerate       (CredentialEnumerationQuery body)
POST   /_sb/v1.0/credentials
GET    /_sb/v1.0/credentials/{guid}
PUT    /_sb/v1.0/credentials/{guid}
DELETE /_sb/v1.0/credentials/{guid}
POST   /_sb/v1.0/credentials/{guid}/regenerate
```

**Body / Response:** [Credential](#credential); the list routes return an [EnumerationResult](#response)
(`search` matches Name and Description). `ApiKeyEndpoints` holds at most 256 entries.

> **Important:** `BearerToken` is only returned on creation and on `regenerate`. Store it securely, or
> have an administrator [reveal](#reveal-a-credential-token) it later.
> A read-only credential can call only read routes. Its record can still be updated, regenerated, or deleted by a caller
> with write access.

An update without `BearerToken`, or with an empty one as `GET` returns it, keeps the stored token. An update with a
`BearerToken` sets that token. Keep `UserGUID` in the body.

#### Reveal a Credential Token

```
POST /_sb/v1.0/credentials/{guid}/reveal
```

Administrators only. Tokens are stored encrypted (AES-256-GCM, a random nonce per token, under
`Management.SecretEncryptionKey`) when a credential is created or regenerated, so an administrator can read
one again. No body. Response `200`, sent with `Cache-Control: no-store`:

<!-- schema: CredentialRevealResponse -->
```json
{
  "CredentialGUID": "880e8400-e29b-41d4-a716-446655440003",
  "BearerToken": "abc123xyz...",
  "RevealedUtc": "2026-07-29T10:30:00.0000000Z"
}
```

| Status | When |
|--------|------|
| `401` | Unauthenticated |
| `403` | Not an administrator, or a read-only credential |
| `404` | Unknown credential |
| `409` | `Conflict`: the token cannot be recovered. The credential was created before tokens were stored encrypted, or `Management.SecretEncryptionKey` changed since it was stored. The description says which, and to regenerate the credential |

Every reveal is logged at Info level with who revealed which credential. The token itself is never written to a log, and neither are passwords, temporary passwords, session tokens, or the encryption key.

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
GET  /_sb/v1.0/history
POST /_sb/v1.0/history/enumerate
```

**Query Parameters / Body:** the [enumeration parameters](#enumeration) plus the history filters `endpoint`,
`origin`, `endpointGuid`, `originGuid`, `listener`, `method`, `status`, `success`, and `tags` (in a JSON body,
`ListenerId` for `listener` and `Tags` for `tags`). `listener` is the exact ID of the HTTP listener that received the request;
records written before v7 have none and never match it. `createdAfterUtc` and
`createdBeforeUtc` bound `TimestampUtc`; `search` matches the request path.

`tags` (v7.1.0) matches the tags an embedding application's decision hook attached to a request
([POLICIES.md, Hooks](POLICIES.md#hooks)). In the query string it is a comma-separated list of `key:value`
terms, all of which must match; a term without a colon matches any record that has the key. In a JSON body,
`Tags` is an object of keys to values, where a `null` value means any value. Use the body when a value contains
a comma. At most 8 terms; keys are 1 to 32 letters, digits, `_`, `.`, or `-`, and values at most 128
characters. An invalid filter returns `400`.

```
GET /_sb/v1.0/history?maxResults=50                                most recent 50
GET /_sb/v1.0/history?success=false                                failed requests
GET /_sb/v1.0/history?endpoint=orders-api&status=4xx,!404          one endpoint's 4xx responses except 404
GET /_sb/v1.0/history?listener=s3                                  requests received on listener s3
GET /_sb/v1.0/history?tags=tenant:acme,plan                        tenant acme, with any plan tag
```

```json
POST /_sb/v1.0/history/enumerate
{ "MaxResults": 50, "Tags": { "tenant": "acme", "plan": null } }
```

**Response:** [EnumerationResult](#response) of [RequestHistory](#requesthistory)

`GET /history/recent` and `GET /history/failed` were removed in v6.0.0; use `ordering` and `success=false`.

#### Get / Delete by ID

```
GET    /_sb/v1.0/history/{id}
DELETE /_sb/v1.0/history/{id}
```

`{id}` is the request's `RequestId` (a GUID), as returned by the list endpoints. Because each row's
`GUID` mirrors its `RequestId`, either value resolves. `GET` returns the [RequestHistory](#requesthistory);
`DELETE` returns `204 No Content` and removes the record's tags with it.

#### Cleanup

```
POST /_sb/v1.0/history/cleanup     (query: days)
```

Deletes records older than `days`, and their tags. Response is **camelCase**:

```json
{ "deletedRecords": 150 }
```

#### Statistics

```
GET /_sb/v1.0/history/stats
```

Response fields are **camelCase**:

<!-- schema: HistoryStats -->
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
`intervalMinutes` to 60 (minimum 1). A window and interval that would produce more than 1000 buckets returns
`400`; use a shorter window or a larger interval. Rows are aggregated as they are read, a page at a time. The
response wrapper and buckets are **camelCase**:

<!-- schema: HistoryTimeSeries -->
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

### TCP Endpoints

A TCP endpoint relays raw TCP connections arriving on one `Listeners.Tcp` listener to origins of `Type` `Tcp` (see
the README's [TCP Proxy](../README.md#tcp-proxy) section). Every route requires an admin credential. Changes reach
the proxy within a few seconds (configuration reload), and connections already open on a changed or deleted
endpoint get its `DrainTimeoutMs` before they are closed.

#### List / Create

```
GET  /_sb/v1.0/tcp-endpoints              (enumeration parameters)
POST /_sb/v1.0/tcp-endpoints/enumerate    (enumeration query body)
POST /_sb/v1.0/tcp-endpoints
```

Accepts the [enumeration parameters](#enumeration). `search` matches Identifier, Name, and Listener. Page by
`skip` or by `continuationToken`, like every other collection:

```
GET /_sb/v1.0/tcp-endpoints?maxResults=50&ordering=NameAscending
GET /_sb/v1.0/tcp-endpoints?maxResults=50&skip=50
GET /_sb/v1.0/tcp-endpoints?maxResults=50&continuationToken=<ContinuationToken of the previous page>
```

**Response:** [EnumerationResult](#response) of [TcpEndpointConfig](#tcpendpointconfig), or `201` with the created
[TcpEndpointConfig](#tcpendpointconfig). Create returns `400` or `409` with a code from
[TCP Endpoint Errors](#tcp-endpoint-errors).

```http
POST /_sb/v1.0/tcp-endpoints
Content-Type: application/json

{
  "Identifier": "resp",
  "Name": "Redis",
  "Listener": "resp",
  "OriginServers": [ "redis-1", "redis-2" ],
  "LoadBalancing": "LeastConnections",
  "ConnectTimeoutMs": 2000,
  "IdleTimeoutMs": 0,
  "DrainTimeoutMs": 30000,
  "IpFilter": { "Enabled": true, "Mode": "Allow", "Cidrs": [ "10.0.0.0/8" ] },
  "ProxyProtocol": "V2"
}
```

#### Get / Update / Delete

```
GET    /_sb/v1.0/tcp-endpoints/{id}
PUT    /_sb/v1.0/tcp-endpoints/{id}
DELETE /_sb/v1.0/tcp-endpoints/{id}
```

`{id}` is the endpoint's `GUID` or its `Identifier` (URL-encoded). `GET` and `PUT` return the
[TcpEndpointConfig](#tcpendpointconfig) (`PUT` validates like create and keeps the stored identifier);
`DELETE` returns `204 No Content`. `404` when no endpoint matches. An endpoint defined in the settings file
cannot be updated or deleted here (`409 SettingsFileTcpEndpoint`).

#### Live State

```
GET  /_sb/v1.0/tcp-endpoints/status
POST /_sb/v1.0/tcp-endpoints/status/enumerate
```

The connections each TCP endpoint has open on this instance. Accepts the [enumeration parameters](#enumeration);
`search` matches Identifier, Name, and Listener, and the orderings are those of `GET /tcp-endpoints`. Paging,
search, and ordering run in the database, as for `GET /tcp-endpoints`; only the page is joined with this
instance's connection counts.

**Response:** [EnumerationResult](#response) of [TcpEndpointStatus](#tcpendpointstatus)

<!-- schema: TcpEndpointStatus -->
```json
{
  "Identifier": "resp",
  "GUID": "5c1f3c53-3f4e-5a4e-9d36-0b3f6f1f2e11",
  "Name": "Redis",
  "Listener": "resp",
  "ListenerActive": true,
  "ActiveConnections": 412,
  "DrainingConnections": 0
}
```

Per-origin counts are `TcpConnections` in [OriginServerHealthStatus](#originserverhealthstatus) and
[OriginDrainStatus](#origindrainstatus).

---

### TCP Sessions

One row per closed TCP connection kept by the TCP history policy (`TcpEndpoints[].History`, then
`Listeners.Tcp[].History`), plus a live table of the connections open on this instance. The full contract (every
parameter, field, and error) is in [ANALYTICS.md](ANALYTICS.md#tcp-sessions).

```
GET  /_sb/v1.0/tcp-sessions                      (enumeration parameters; listener, tcpEndpoint, origin, clientIp,
POST /_sb/v1.0/tcp-sessions/enumerate             closeReason, outcome, minDurationMs, minBytes)
GET  /_sb/v1.0/tcp-sessions/{id}                 (ConnectionGUID or numeric Id)
GET  /_sb/v1.0/tcp-sessions/stats                (camelCase)
GET  /_sb/v1.0/tcp-sessions/timeseries           (start, end, intervalMinutes; camelCase, at most 1000 buckets)
POST /_sb/v1.0/tcp-sessions/cleanup              (days; write access; camelCase)
GET  /_sb/v1.0/tcp-sessions/active               (this instance's open connections)
POST /_sb/v1.0/tcp-sessions/active/enumerate
```

**Response:** [EnumerationResult](#response) of `TcpSessionRecord` or `TcpActiveSession`; `{ "deletedRecords": n }`
for cleanup. Close reasons and outcome groups are listed in
[ANALYTICS.md](ANALYTICS.md#tcp-close-reasons-and-outcomes). Besides the fields listed there, a `TcpSessionRecord`
carries the dial phases: `DnsMs` (null when the origin is an address), `TcpConnectMs` (the successful connect),
`ProxyHeaderMs` (null without a PROXY v2 header), and `ConnectAttempts` (origins dialed, failover included; 0 when
none was). On a listener with `AcceptProxyProtocol`, `ClientAddress` and `ClientPort` are the client the load
balancer's PROXY header named, `PeerAddress` is the balancer's address, and `ProxyProtocolReceived` is true; a
connection the listener refused for its header closes with `ProxyProtocolRejected`. On a TCP endpoint with a
`Handler`, the byte counts are what the handler read from and wrote to the client, `OriginIdentifier` is the last
origin it dialed, and a session the handler ended closes with `HandlerClosed` (or `HandlerError` when it failed).

---

### Analytics

Built-in per-minute rollups of every gateway request and TCP connection, kept in four tiers (1, 15, 60, and 360
minutes). Responses are **PascalCase**. Any credential may read; reset needs write access. The full contract
(parameters, enum values, every response field, bounds, and errors) is in [ANALYTICS.md](ANALYTICS.md#rest-api).

| Route | Returns |
|---|---|
| `GET /_sb/v1.0/analytics/series` | A time series (`metric`: `requests`, `errors`, `bytesIn`, `bytesOut`, `latency`, `concurrency`, `counter`), optionally grouped |
| `GET /_sb/v1.0/analytics/breakdown` | Totals and latency percentiles per group |
| `GET /_sb/v1.0/analytics/histogram` | A latency or size distribution |
| `GET /_sb/v1.0/analytics/gauges` | Sampled gauges over time |
| `GET /_sb/v1.0/analytics/catalog` | Values seen, tiers, storage, gauge and counter definitions, settings, and `GrafanaUrl` |
| `GET /_sb/v1.0/analytics/live` | This instance now, and the other instances' latest samples |
| `GET /_sb/v1.0/analytics/storage` | Database size per table group, growth per day, steady-state projection at the configured retention, free disk (SQLite), warnings (`ProjectedExceedsFreeDisk`, `ProjectedNearFreeDisk`, `UnboundedGrowth`, and the measured `LowFreeDisk`), and tips with estimated savings. The growth and projection are forecasts the dashboard no longer shows ([ANALYTICS.md](ANALYTICS.md#get-analyticsstorage)) |
| `GET /_sb/v1.0/analytics/slow-requests`, `POST /_sb/v1.0/analytics/slow-requests/enumerate` | [EnumerationResult](#response) of slow requests and connections |
| `DELETE /_sb/v1.0/analytics?confirm=true` | Clears analytics; `400` without `confirm=true` |

Common parameters: `range` (`hour`, `day`, `week`, `month`) or `fromUtc` and `toUtc`, `bucketMinutes` (1, 15, 60,
360; at most 1000 points), filters `instance`, `listener`, `protocol`, `clientHttpVersion`, `endpoint`,
`tcpEndpoint`, `origin`, `originProtocol`, `statusClass`, `source`, `closeReason`, `outcome`, `excludeStatus`,
and `groupBy` with `top` (1 to 50, the rest as `(other)`). Latency percentiles are reported as `P50`, `P95`, `P99`,
`P999`, `Avg`, and `Max`, in milliseconds.

Parameter values may be percent-encoded (a browser's `URLSearchParams` sends `protocol=Http11%2CHttp2`). An invalid
parameter is `400` naming it (`Invalid 'range': 'year' is not one of hour, day, week, month.`). Reads accept
read-only credentials; `DELETE /analytics` with a read-only credential is `403`. A management service hosted
without the daemon (no analytics) answers `404` on these routes. Until the gauge sampler runs, `/analytics/gauges`
answers every requested gauge as gaps (`SampleCount: 0`) with `Partial: true`.

```bash
curl -H "Authorization: Bearer sbadmin" \
  'http://localhost:9000/_sb/v1.0/analytics/series?metric=latency&latency=ttfb&range=day&groupBy=listener'
```

---

### Prometheus Metrics

`GET /metrics` (v7.4.0) serves every metric Switchboard records, its own instruments and the Watson web server's, in
the Prometheus text exposition format 0.0.4 (`Content-Type: text/plain; version=0.0.4; charset=utf-8`). It is on the
management listener at the root, not under the base path, and only when `Telemetry.Metrics.Prometheus.Enable` was
true at start (otherwise `404`). The path is `Telemetry.Metrics.Prometheus.Path` (default `/metrics`). OTLP export
does not need to be on: with `Telemetry.Enable` false the metrics are still collected for this endpoint.

| Status | When |
|---|---|
| `200` | The metrics, collected at the moment of the scrape |
| `401` | `Telemetry.Metrics.Prometheus.RequireAuthentication` (default true) and no valid management bearer token. Any token that can read the management API works, read-only credentials included; gateway-only API keys do not. While `Management.RequireAuthentication` is false the endpoint is open like the rest of the API |
| `404` | Disabled, or served at another path |
| `503` | Metrics are not being collected |

Metric names are the ones the Docker stack's OpenTelemetry Collector exports (`add_metric_suffixes: false`): the
instrument name with every character outside `[a-zA-Z0-9_:]` turned into `_` and no suffix added, so
`switchboard_requests_total` and `http.server.request.duration` (as `http_server_request_duration_bucket`, `_sum`,
`_count`) are queried the same way from either source and the provisioned Grafana dashboards work unchanged.
Counters are `counter`, up-down counters and gauges are `gauge`, histograms are `histogram` with cumulative `le`
buckets. Every sample carries `service_name`, `service_version`, and `service_instance_id`, as the Collector's
`resource_to_telemetry_conversion` adds them. Scrapes are not recorded in management history.

```bash
curl -H "Authorization: Bearer sbadmin" http://localhost:9000/metrics
```

A Prometheus scrape job (see `Docker/telemetry/prometheus.yaml`):

```yaml
- job_name: switchboard
  metrics_path: /metrics
  authorization:
    credentials: sbadmin   # any management bearer token; omit with RequireAuthentication false
  static_configs:
    - targets: ['switchboard:9000']
```

---

### Management History

Calls to the management API, one row each (excluding `ManagementHistory.ExcludePaths`, by default the analytics and
management history routes and the liveness and readiness paths). Administrators only. Never stores
`Authorization`, cookies, passwords, or tokens; request bodies only with `ManagementHistory.CaptureWriteRequestBodies`.
The full contract is in [ANALYTICS.md](ANALYTICS.md#management-history).

```
GET  /_sb/v1.0/management-history                (enumeration parameters; user, route, method, status, success)
POST /_sb/v1.0/management-history/enumerate
GET  /_sb/v1.0/management-history/{id}           (GUID or numeric Id)
GET  /_sb/v1.0/management-history/stats          (camelCase)
GET  /_sb/v1.0/management-history/timeseries     (start, end, intervalMinutes; camelCase, at most 1000 buckets)
GET  /_sb/v1.0/management-history/breakdown      (groupBy=routeGroup|route|principal, top 1-50, start, end; camelCase)
POST /_sb/v1.0/management-history/cleanup?days=N (camelCase { deletedRecords }; 0 when days is missing)
```

**Response:** [EnumerationResult](#response) of `ManagementHistoryRecord`.

`stats` returns `{ totalRequests, failedRequests, successRate }` over every retained record. `timeseries` returns
the `/history/timeseries` object plus `distinctPrincipals`, the number of distinct callers in the window.
`breakdown` returns `{ startUtc, endUtc, groupBy, totalRequests, failedRequests, distinctPrincipals, rows }`, each row
`{ key, total, success, failure, avgDurationMs, lastUtc }`, most calls first, the rest past `top` in an `(other)` row
(see [ANALYTICS.md](ANALYTICS.md#usage-breakdown)).
`cleanup` deletes records older than `days` days; the hourly prune applies `ManagementHistory.RetentionDays` on
its own.

---

### Listeners

The HTTP and TCP listeners this instance runs, read only. Listeners come from the `Listeners` section of the
settings file and bind at startup; change them in the file (or with `PUT /settings`) and restart. Any
credential may read them.

#### List Listeners

```
GET  /_sb/v1.0/listeners
POST /_sb/v1.0/listeners/enumerate
```

Accepts the [enumeration parameters](#enumeration). `search` matches `Id`, `Address`, and `Type` (case
insensitive). Listeners have no creation time and no name apart from their ID, so every ordering sorts by `Id`
(ordinal): `CreatedAscending` and `NameAscending` ascending, `CreatedDescending` and `NameDescending`
descending. The created-time filters do not apply. The continuation token is the last listener ID of the page;
a token naming a listener that no longer exists is `400`.

```
GET /_sb/v1.0/listeners?maxResults=2
GET /_sb/v1.0/listeners?maxResults=2&skip=2
GET /_sb/v1.0/listeners?maxResults=2&continuationToken=<ContinuationToken of the previous page>
```

**Response:** [EnumerationResult](#response) of [ListenerInfo](#listenerinfo)

#### Get Listener

```
GET /_sb/v1.0/listeners/{id}
```

Returns one listener by ID (case insensitive). `404` when no listener has that ID. A listener
[renamed](#renaming-a-listener) since the server started is also found by its old ID until the restart, and is
described under its new ID as the running listener it is: `Bound` true, with `RenamedFrom` naming the old ID (restart
to apply the new name everywhere).

**Response:** [ListenerInfo](#listenerinfo)

<!-- schema: ListenerInfo -->
```json
{
  "Id": "s3",
  "Type": "Http",
  "Address": "*",
  "Port": 8001,
  "Tls": true,
  "Bound": true,
  "RenamedFrom": null,
  "KeepAlive": true,
  "EndpointCount": 2,
  "Endpoints": [ "s3-api", "shared" ],
  "InFlight": 3,
  "History": { "Enabled": true, "SampleRate": 0.1, "AlwaysRecordErrors": true },
  "Source": "SettingsFile"
}
```

#### Get Listener References

```
GET /_sb/v1.0/listeners/{id}/references
GET /_sb/v1.0/listeners/{id}/references?to={newId}
```

The configuration that names one listener (ID case insensitive): what [renaming it](#renaming-a-listener) changes
(database and settings-file endpoints alike), and in `RenameConflicts` why a rename would be refused. With `to`, the
new ID of a planned rename, the conflicts that depend on it (`ListenerRenameTcpEndpointConflict`) are checked too.
Endpoints with an empty `Listeners` list serve every HTTP listener without naming one, so they are not listed. `404`
when no listener has that ID.

**Response:** [ListenerReferences](#listenerreferences)

<!-- schema: ListenerReferences -->
```json
{
  "ListenerId": "public",
  "Endpoints": [ "orders", "shop" ],
  "TcpEndpoints": [],
  "SettingsFileEndpoints": [ "legacy" ],
  "SettingsFileTcpEndpoints": [],
  "RenameConflicts": []
}
```

---

### Instance

Readiness of this instance (the one whose management API you call). The state is in memory and per instance:
it is not shared through the database, and a restart starts ready again.

```
GET  /_sb/v1.0/instance
POST /_sb/v1.0/instance/drain
POST /_sb/v1.0/instance/undrain
```

`GET` reports the state. `drain` makes [`/_sb/ready`](#readiness-every-listener) answer `503` on every
listener while the instance still serves every request it receives, so load balancers take it out of rotation;
`undrain` makes it ready again. Both need a credential with write access (`403` for a read-only credential),
send no body, and are idempotent. Both answer `409` once the instance is shutting down. Shutdown itself is
governed by the [`Shutdown` settings](#get-settings).

**Response:** [InstanceStatus](#instancestatus)

<!-- schema: InstanceStatus -->
```json
{
  "State": "Drained",
  "Ready": false,
  "Drained": true,
  "ChangedUtc": "2026-12-07T10:30:00.0000000Z"
}
```

---

### Settings

#### Get Settings

```
GET /_sb/v1.0/settings
```

Returns the full server configuration with secrets (`Database.Password`, `Management.AdminToken`,
`Management.SecretEncryptionKey`, `Telemetry.Otlp.Headers`, `AffinityCookieSecret`, `RequestHistory.Redaction.HashKey` (v7.4.0), and the certificate password
`Ssl.PfxCertificatePassword` of `Management`, `Webserver`, and every `Listeners.Http` entry, `Acme.ExternalAccountHmacKey`, and
the DNS-01 provider secrets (v7.4.0) `Acme.Dns.Cloudflare.ApiToken`, `Acme.Dns.Route53.SecretAccessKey`, `Acme.Dns.Route53.SessionToken`,
`Acme.Dns.Rfc2136.TsigSecret`, and `Acme.Dns.Webhook.BearerToken`, `ResponseCache.Redis.Password`,
`SharedState.Redis.Password`, `SharedState.PepperX.Password`, and the values in `Scripting.Python.EnvironmentVariables`,
`Scripting.JavaScript.EnvironmentVariables` (v7.5.0), and `Scripting.CSharp.EnvironmentVariables` (v7.6.0)) masked as `"********"`. The top-level configuration objects
are **PascalCase** (`Logging`, `Listeners`, `Shutdown`, `OpenApi`, `Database`, `Management`, `RequestHistory`,
`TcpSessionHistory`, `ManagementHistory`, `Analytics`, `Certificates`, `Telemetry`, `Forwarding`, `Cors`, `ErrorResponses`, `AffinityCookieSecret`, `ResponseCache`, `Acme`,
`SharedState`, `HookBuffers`, `Scripting` (v7.5.0), and the deprecated `Webserver`, absent unless the settings file has one), plus two **camelCase**
metadata arrays.

The unbounded configuration lists `Endpoints`, `Origins`, and `BlockedHeaders` are not included (since
v6.0.0); read them page by page from `GET /endpoints`, `GET /origins`, and `GET /headers` (see
[Enumeration](#enumeration)). `TcpEndpoints` (v7) is not included either; read it from `GET /tcp-endpoints`.
Each of those routes reports `TotalRecords`, and endpoints report `Source` (`SettingsFile` or `Database`). The
lists that stay are bounded: `ErrorResponses` holds at most 200 templates (one per status code), and the CORS and
forwarding lists have the maximums in [Embedded list limits](#embedded-list-limits).
The metadata arrays are:

- `restartRequiredSettings`: dotted paths that only take effect after a restart
- `runtimeEditableSettings`: dotted paths that apply immediately

On an instance embedded with a shared state store supplied by the host application (v7.2.0, see
[EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host)), the response also carries read-only fields, absent
otherwise and ignored when sent back in `PUT /settings`:

| Field | Type | Description |
|-------|------|-------------|
| `sharedStateStoreInUse` | string | `host:<Name>` of the store used for shared rate limits and learned affinity; `SharedState.Store` and its settings are ignored |
| `learnedAffinityStoreInUse` | string | `host:<Name>` of the store used for learned affinity (the same as above, or the host's separate learned affinity store) |
| `restartRequiredNote` | string | Says that a change to `SharedState` is saved and takes effect after a restart only on an instance without a host store |

The `OpenApi` block configures the gateway's own OpenAPI document (see the
[README](../README.md#openapi-documentation)). `OpenApi.Schemas` (v7.4.1) maps schema names to JSON Schema objects, written to
the document's `components.schemas` as given. `OpenApi.Enable`, `OpenApi.DocumentPath`,
`OpenApi.EnableSwaggerUi`, and `OpenApi.SwaggerUiPath` need a restart; the other `OpenApi` settings show in the document at once.

The `Telemetry` block configures OpenTelemetry export (see the [Observability](../README.md#observability)
section of the README). All of its
fields require a restart except `Telemetry.Traces.PropagateToOrigin`, `Telemetry.GrafanaUrl`, and
`Telemetry.Metrics.Prometheus.RequireAuthentication`, which apply immediately:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Telemetry.Enable` | boolean | false | Master switch for all telemetry export |
| `Telemetry.ServiceName` | string | `"switchboard"` | `service.name` resource attribute |
| `Telemetry.GrafanaUrl` | string | null | Base URL of the Grafana showing these metrics; the dashboard links the Observability page and each Analytics chart there (null hides the chart links) |
| `Telemetry.Metrics.Enable` | boolean | true | Export metrics over OTLP |
| `Telemetry.Metrics.ExportIntervalMs` | integer | 60000 | Metric export interval, ms (1000–300000) |
| `Telemetry.Metrics.Prometheus.Enable` | boolean | false | Serve the [Prometheus scrape endpoint](#prometheus-metrics) on the management listener (v7.4.0; independent of `Telemetry.Enable`) |
| `Telemetry.Metrics.Prometheus.Path` | string | `"/metrics"` | Its path at the root of the management listener; must start with `/` and not collide with `/_sb/`, `Management.BasePath`, `/openapi.json`, `/swagger`, or the gateway OpenAPI paths |
| `Telemetry.Metrics.Prometheus.RequireAuthentication` | boolean | true | Require a management bearer token on scrapes (applies immediately) |
| `Telemetry.Traces.Enable` | boolean | true | Export one span per proxied request over OTLP |
| `Telemetry.Traces.SamplingRatio` | number | 1.0 | Fraction of traces to record (0.0–1.0) |
| `Telemetry.Traces.PropagateToOrigin` | boolean | true | Inject W3C `traceparent`/`tracestate` onto forwarded requests |
| `Telemetry.Logs.Enable` | boolean | true | Include logs in the pipeline (collected by the OTel Collector) |
| `Telemetry.Logs.MinimumSeverity` | integer | 1 | Minimum log severity to export (0–7) |
| `Telemetry.Otlp.Endpoint` | string | `"http://localhost:4317"` | Collector OTLP endpoint |
| `Telemetry.Otlp.Protocol` | string | `"grpc"` | `"grpc"` or `"httpprotobuf"` |
| `Telemetry.Otlp.TimeoutMs` | integer | 10000 | OTLP export timeout, ms (1000–120000) |
| `Telemetry.Otlp.Headers` | string | null | Comma-separated `key=value` export headers (secret; masked) |

Metrics reach Prometheus through the OpenTelemetry Collector's scrape surface, or (v7.4.0) directly from the
management listener's [Prometheus endpoint](#prometheus-metrics) when `Telemetry.Metrics.Prometheus.Enable` is on.
`PUT /settings` refuses an invalid or colliding `Telemetry.Metrics.Prometheus.Path` with `400`
(`PrometheusPathInvalid`, `PrometheusPathConflict`, each in the error context with `field`).

The `Management` block:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Management.Enable` | boolean | true | Serve the management API; false starts no management listener (restart required) |
| `Management.Hostname` | string | `"*"` | Address the management listener binds (restart required) |
| `Management.Port` | integer | 9000 | Port of the management listener, 1-65535; must differ from every listener port (restart required) |
| `Management.Ssl` | object | TLS off | Watson `SslSettings` for the management listener (restart required) |
| `Management.BasePath` | string | `"/_sb/v1.0/"` | Base path (restart required) |
| `Management.AdminToken` | string | `"sbadmin"` | Static admin bearer token (secret; masked; applies immediately) |
| `Management.RequireAuthentication` | boolean | true | Require a token on management routes (applies immediately) |
| `Management.SessionLifetimeMinutes` | integer | 480 | Lifetime of a sign-in session, minutes (5–10080, clamped). Applies to sessions created after a change |
| `Management.SecretEncryptionKey` | string | generated | Base64 of at least 32 random bytes; encrypts credential tokens at rest for [reveal](#reveal-a-credential-token) (secret; masked; restart required). When absent, Switchboard generates one at startup and writes it into the settings file. The Docker demo settings use the all-zero placeholder `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=`, which must be changed outside a local demo; the server logs a warning while it is in use. A `PUT` that sends it masked, empty, or not at all keeps the stored key |

Changing `Management.SecretEncryptionKey` (or losing it) does not affect authentication, but tokens stored
under the old key can no longer be revealed (`409`) until their credentials are regenerated.

The `Listeners` block (restart required; see the README, [Listeners](../README.md#listeners)):

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Listeners.Http` | array | `[]` | HTTP listeners: Watson `WebserverSettings` (`Hostname`, `Port`, `Ssl`, `Protocols`, `IO`, ...) plus `Id` (letters, digits, `-`, `_`, up to 64; unique across HTTP and TCP) |
| `Listeners.Tcp` | array | `[]` | TCP listeners: `Id`, `IpAddress` (`"0.0.0.0"`), `Port`, `Backlog` (512, 1-65535), `MaxConnections` (0 for no limit), `KeepAlive` (true), `KeepAliveTimeSeconds` (60), `KeepAliveIntervalSeconds` (10), `KeepAliveRetryCount` (5), `NoDelay` (true), `CaptureSni` (true: record the TLS server name of each connection in its [TCP session](#tcp-sessions); see [ANALYTICS.md](ANALYTICS.md#privacy)), `AcceptProxyProtocol` (`None`; `V2` requires a PROXY protocol v2 header from a trusted load balancer on every connection, `V2Optional` accepts one), `TrustedProxies` (addresses or CIDR ranges allowed to send the header; required when `AcceptProxyProtocol` is not `None`, at most 256), `ProxyHeaderTimeoutMs` (3000, 100-30000). Each is served by at most one [TCP endpoint](#tcp-endpoints) |
| `Listeners.Http[].History` | object | null | Request history default (`Enabled`, `SampleRate`, `AlwaysRecordErrors`, and since v7.4.0 `Redaction`; see [POLICIES.md](POLICIES.md#history)) for endpoints served on this listener that set no `History`. Endpoint, then listener, then the built-in default |
| `Listeners.Tcp[].History` | object | null | Connection log and [TCP session](#tcp-sessions) default (same fields) for the TCP endpoint on this listener when it sets no `History`. Endpoint, then listener, then record every connection |
| `Listeners.ShutdownTimeoutMs` | integer | absent | Deprecated: read as `Shutdown.DrainTimeoutMs` when that is not set, with a warning. Not written when absent |

`RequestHistory.Redaction` (`RequestHistoryRedactionSettings`, v7.4.0; applies immediately; replaced by
`PUT /settings` only when the body's `RequestHistory` object includes `Redaction`) holds the global [request history redaction](POLICIES.md#redaction)
rules. An endpoint's or listener's `History.Redaction` adds to them or, with `ReplaceGlobalRules`, replaces them:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `RequestHistory.Redaction.Rules` | array | `[]` | `RedactionRule` list (`Target`, `Name`, `NamePattern`, `Action`, `Pattern`, `Replacement`, `IPv4PrefixLength`, `IPv6PrefixLength`), at most 32; see [POLICIES.md](POLICIES.md#redaction) |
| `RequestHistory.Redaction.HashKey` | string | null | Key of `Hash` rules, at least 16 characters (secret; masked). A `PUT` that sends it masked keeps the stored key. When null, the key is derived from `Management.SecretEncryptionKey` |

`PUT /settings` refuses invalid rules or a short `HashKey` with `400` (`RequestHistoryRedactionInvalid`, or
`ListenerHistoryRedactionInvalid` for the rules of a `Listeners.Http[].History`, with `field` in the error context).
Invalid rules in the settings file do not stop startup: they are logged, and `/config/validate` reports them.

The `TcpSessionHistory` block (v7; applies immediately; replaced by `PUT /settings` only when the body includes it).
Rows are written in batches with the `RequestHistory` `BatchSize`, `BatchMaxWaitMs`, and `QueueCapacity`, and old
rows are removed about a minute after startup, then on the `RequestHistory.CleanupIntervalSeconds` schedule:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `TcpSessionHistory.Enable` | boolean | true | Store a [TCP session](#tcp-sessions) for each closed connection the TCP history policy keeps. False stores none; the live table (`/tcp-sessions/active`) still works |
| `TcpSessionHistory.RetentionDays` | integer | 7 | Days to keep TCP sessions (0-3650, clamped); 0 keeps them until `POST /tcp-sessions/cleanup` |

The `Analytics` block (v7; replaced by `PUT /settings` only when the body includes it, and copied onto the live
settings, so the recorder applies `Enable`, `ExcludePaths`, `MaxSeries`, and `CaptureClients` at once).
`Analytics.InstanceId` and `Analytics.RecorderStripes` are listed in `restartRequiredSettings`, every other field
in `runtimeEditableSettings`. Fields, defaults, and ranges: [ANALYTICS.md](ANALYTICS.md#settings).

The `Shutdown` block (applies immediately; replaced by `PUT /settings` only when the body includes it):

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Shutdown.ReadinessGraceMs` | integer | 0 | After SIGTERM, how long every listener keeps serving while `/_sb/ready` answers `503`, ms (0-300000) |
| `Shutdown.DrainTimeoutMs` | integer | 10000 | After the listeners stop accepting, how long requests in flight and TCP connections get to finish, ms (0-3600000) |
| `Shutdown.CloseWebSocketsAtDrainTimeout` | boolean | false | Close the WebSockets still open when `Shutdown.DrainTimeoutMs` ends (intercepted connections with `1001`, tunnels on both sides), then wait up to 2 seconds for them to end, instead of leaving them to the end of the process (7.2.0) |

The `HookBuffers` block (7.2.0; restart required, listed in `restartRequiredSettings`; replaced by `PUT /settings`
only when the body includes it):

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `HookBuffers.MaxTotalBytes` | integer | 0 | Most bytes all hook buffers of the instance may hold together: request bodies read for the decision hook, responses buffered for a transform, single events or lines, and intercepted WebSocket messages. A reservation that does not fit is refused (`OverBudget`, `OnUnbufferableResponse`, item too large, close `1013`). `0` is no limit; at most 68719476736 (64 GiB). See [POLICIES.md](POLICIES.md#hooks) |

A deprecated v6 `Webserver` object, when present, sets the management listener's `Hostname`, `Port`, and `Ssl`
for any of them `Management` does not set.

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

<!-- body: PUT /_sb/v1.0/settings -->
This shows only the members to change. Send them inside the full object from `GET /settings`: most other sections reset
to their defaults when the body leaves them out.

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
`AffinityCookieSecret`, `Shutdown`) apply immediately; restart-required fields (including `Listeners`, the management
listener's `Management.Hostname`, `Management.Port`, and `Management.Ssl`, the `ResponseCache` store, the `SharedState` store, and `HookBuffers`) are
persisted but take effect only after a restart. `Listeners`, `Webserver`, `Shutdown`, `HookBuffers`,
`ManagementHistory`, `Analytics`, `Certificates`, and `RequestHistory.Redaction` are replaced only when the body includes them. A masked secret value (`"********"`) is
treated as "unchanged", and since 7.4.1 so is an omitted `Management.AdminToken`, `Database`, or `TcpSessionHistory`.
Only an administrator can send this request (`403` otherwise, 7.4.1). The running `BlockedHeaders` list is replaced only when the body includes a `BlockedHeaders`
member, so sending back a `GET /settings` response (which omits it) leaves it unchanged. `Endpoints`, `Origins`, and
`TcpEndpoints` in the body are ignored; they change only through their own routes.

`Scripting` (v7.5.0) decides which programs the server runs, so it can be changed only in the settings file. Leave it out
of the body or send it back as `GET /settings` returned it; a different one answers `400` and nothing is saved.

The settings file is written with the settings this request owns. Its `Origins`, `Endpoints`, `TcpEndpoints`, and
`BlockedHeaders` sections are written back exactly as the file has them (a section the file does not have stays
absent), never from the running lists, which also hold the resources created through the API; those stay in the
database and remain editable. A `BlockedHeaders` change in the body therefore applies until the next restart; store
blocked headers through [`/headers`](#blocked-headers), or edit the file. `Logging.LogFilename` is written as
configured (the log path joins `Logging.LogDirectory` and `LogFilename` only when the logger starts).

An application that embeds Switchboard with no settings file (`SwitchboardHostOptions.SettingsFilePath` null, see
[EMBEDDING.md](EMBEDDING.md#host-options)) owns its settings in code. On such an instance this route changes
nothing and answers `409 Conflict` with `SettingsFileDisabled`, after authentication and the read-only check and
before the body is read; `GET /settings` still works. A standalone server never returns it.

<!-- schema: ApiErrorResponse -->
```json
{
  "Error": "SettingsFileDisabled",
  "Message": "This instance has no settings file, so settings cannot be saved through the API.",
  "StatusCode": 409,
  "Description": "This instance runs embedded with no settings file (SwitchboardHostOptions.SettingsFilePath is null), so settings cannot be saved through the API: a restart would discard them. The embedding application sets them in code."
}
```

A masked `Listeners.Http[].Ssl.PfxCertificatePassword` keeps the password stored for the listener with the same `Id`
(compared without regard to case), or for a renamed listener the password stored under its previous `Id` (see
below); when there is none (a listener added with the mask, or renamed without `ListenerRenames`), the update is
rejected with `ListenerPasswordUnknown` at that field.

##### Renaming a listener

Endpoints name listeners by `Id` (HTTP endpoints in `Listeners`, TCP endpoints in `Listener`). To rename a listener
and keep what names it, send the new `Listeners` with a `ListenerRenames` list (not part of the settings tree, and
only with `Listeners`):

<!-- body: PUT /_sb/v1.0/settings -->
```json
{
  "Listeners": { "Http": [ { "Id": "edge", "Hostname": "*", "Port": 8000 } ], "Tcp": [] },
  "ListenerRenames": [ { "From": "public", "To": "edge" } ]
}
```

Every stored HTTP endpoint whose `Listeners` names `From` (compared without regard to case) gets `To` in its place,
and every stored TCP endpoint whose `Listener` is `From` gets `To`, in one database transaction (SQLite or
PostgreSQL) that commits only after the settings file with the renamed listener is written. Endpoints and TCP
endpoints defined in the settings file are renamed in the file in that same write (their stored copies are in the
transaction), so they keep naming the listener after the restart. If either step fails, nothing changes (the
listeners and the file's endpoints are restored) and the request fails. The response is the settings view plus
`listenerRenames`, one entry per rename:

```json
"listenerRenames": [
  { "From": "public", "To": "edge", "EndpointsUpdated": 2, "TcpEndpointsUpdated": 0, "Endpoints": [ "orders", "shop" ], "TcpEndpoints": [] }
]
```

[`GET /listeners/{id}/references`](#get-listener-references) lists the same endpoints beforehand. The references
change at once and there is no gap in service on this instance: the running listener stays bound under its old `Id`
until the next restart, and answers to the new one as well from the moment the rename commits, so the renamed
endpoints and TCP endpoints keep being served. Request history, TCP sessions, telemetry, and analytics keep reporting
the old `Id` until that restart, and [`GET /listeners`](#listeners) describes the listener under the new `Id` as bound,
with `RenamedFrom` naming the old one. Other instances sharing the database see the new references too, so rename the
listener in their settings files as well (until then their listener with the old `Id` no longer serves those
endpoints). Without `ListenerRenames`, a changed `Id` is a removed listener
plus a new one, and endpoints keep naming the old `Id`.

Rename rules (`400`, each in `Context` at the new listener's `Id` field, or at `ListenerRenames[i]`):

| Code | Meaning |
|------|---------|
| `ListenerRenameWithoutListeners` | `ListenerRenames` without a `Listeners` section |
| `ListenerRenameInvalid` | `From` or `To` is not a valid listener ID |
| `ListenerRenameUnknown` | `From` is not a configured listener |
| `ListenerRenameTargetMissing` | The body's `Listeners` has no listener `To` |
| `ListenerRenameSourceKept` | The body's `Listeners` still has a listener `From` |
| `ListenerRenameTargetExists` | `To` is already a configured listener (no swaps or merges) |
| `ListenerRenameTypeChanged` | An HTTP listener renamed to a TCP one, or the other way round |
| `ListenerRenameDuplicate` | A listener is named by two renames |

A rename is refused with `409 Conflict` before anything changes when the listener and `To` both have a TCP endpoint
(`ListenerRenameTcpEndpointConflict`; a TCP listener has at most one), or, on an instance with no settings file on
disk (settings given in code), when configuration endpoints or TCP endpoints name the listener
(`ListenerRenameSettingsFileReference`; there is no file to rename them in). `Description` and `Context` name them,
and [`GET /listeners/{id}/references?to=`](#get-listener-references) lists the same reasons in `RenameConflicts`
beforehand:

<!-- schema: ApiErrorResponse -->
```json
{
  "Error": "Conflict",
  "StatusCode": 409,
  "Description": "ListenerRenameTcpEndpointConflict: Listener 'resp' cannot be renamed to 'redis': TCP endpoint(s) cache name 'resp' and TCP endpoint(s) stale already name 'redis'; ...",
  "Context": [ { "code": "ListenerRenameTcpEndpointConflict", "message": "...", "listener": "resp", "field": null } ]
}
```

Returns `400` with `Invalid settings: ...` when the listeners or the management listener are invalid (the
listener codes under [Configuration Validation](#configuration-validation); a body that includes `Listeners` with
an empty `Listeners.Http` while endpoints exist is `HttpListenersRequired`, since the next startup would refuse
to run), when `Forwarding.TrustedProxies`
contains an invalid address or has more than 256 entries, a `Cors` list has more than 128 entries,
the global `Cors` policy is invalid (for example `*` with `AllowCredentials`), or `ErrorResponses` repeats a
status code, has more than 200 entries, or uses an unknown template variable, or `Acme.HostNames` has more than
100 entries (the most names one certificate order takes), or the DNS-01 settings are invalid (7.4.0: with
`Acme.Enable` and `Acme.ChallengeType` `Dns01`, `Acme.Dns.Provider` and the settings that provider needs are
required unless the host application supplies a provider; resolvers, the webhook URL, the RFC 2136 server, and
the TSIG key and algorithm must be well formed whatever the challenge type). Nothing is applied in that case. Listener problems are
also listed in the error's `Context`, one object per problem with the field it concerns, so a client can show each
at its field:

<!-- schema: ApiErrorResponse -->
```json
{
  "Error": "BadRequest",
  "StatusCode": 400,
  "Description": "Invalid settings: ListenerIdDuplicate: Listeners.Http[1].Id 'DEFAULT' is already used by Listeners.Http[0]; ...",
  "Context": [
    { "code": "ListenerIdDuplicate", "message": "Listeners.Http[1].Id 'DEFAULT' is already used by ...", "listener": "DEFAULT", "field": "Listeners.Http[1].Id" }
  ]
}
```

`field` is a settings path (`Listeners.Http[1].Port`, `Listeners.Tcp[0].Id`, `Management.Port` for a management port
conflict, `Listeners.Http` for `HttpListenersRequired`); `listener` is the listener's `Id`, or null.

---

### Response Cache

Statistics for, and purging of, the gateway's response cache (see [Cache](POLICIES.md#cache) in
POLICIES.md). Responses are **camelCase**.

#### Get Cache Statistics

```
GET /_sb/v1.0/cache
```

<!-- schema: CacheStats -->
```json
{
  "store": "memory",
  "entries": 42,
  "bytes": 183204,
  "hits": 1200,
  "misses": 87,
  "revalidations": 12,
  "stale": 4,
  "bypasses": 30,
  "stores": 90,
  "endpointCount": 1,
  "endpoints": [ "catalog" ]
}
```

`stale` counts requests answered from an expired entry (stale-while-revalidate or stale-if-error).

`store` is `memory`, `pepperx`, or `redis`. `entries` counts keys (each URL has one small vary record besides
its entries) and `bytes` their size; both are omitted for the PepperX store, whose counts would include
expired objects, and for the Redis store, whose database can hold other keys. The request counts are since
startup, for this instance. `endpoints` lists the endpoints with caching enabled, in configuration order, at
most 100; `endpointCount` is the full count.

#### Purge Cached Responses

```
POST /_sb/v1.0/cache/purge
```

Requires a non-read-only credential (`403` otherwise). The body chooses what to delete; every field is
optional:

| Field | Description |
|---|---|
| `EndpointIdentifier` | Only this endpoint's entries (`404` when no such endpoint). Omitted: every endpoint |
| `Path` | Only this path and query, exactly as clients request it (`/api/items?page=2`). Every host and vary variant is deleted |
| `Prefix` | Every path that starts with this string (`/api/items` also matches `/api/items-archive`; end it with `/` to stop at a segment) |

`Path` and `Prefix` together return `400`. An empty body (or `{}`) deletes everything.

<!-- body: POST /_sb/v1.0/cache/purge -->
```json
{ "EndpointIdentifier": "catalog", "Prefix": "/api/items/" }
```

```json
{ "deletedKeys": 6 }
```

`deletedKeys` counts entries and vary records. Every purge is logged with its scope and count.

With the `Memory` store the purge clears only the instance that receives it; with `PepperX` or `Redis` it
clears the shared cache (with `Redis`, only keys under `KeyPrefix`). When the store cannot be reached the
purge returns `503` with the reason and
the number of keys deleted before the failure, so a purge never reports success without having happened.

---

### Automatic TLS (ACME)

Status of, and renewing, the listener certificate obtained through ACME (see
[Automatic TLS](../README.md#automatic-tls-acme--lets-encrypt) in the README).

#### Get Certificate Status

```
GET /_sb/v1.0/acme
```

<!-- schema: AcmeStatus -->
```json
{
  "Enabled": true,
  "DirectoryUrl": "https://acme-v02.api.letsencrypt.org/directory",
  "HostNames": [ "api.example.com", "www.example.com" ],
  "HostNameCount": 2,
  "SkippedHostNames": [ "*.example.com" ],
  "SkippedHostNameCount": 1,
  "ExcludedHostNames": [],
  "ExcludedHostNameCount": 0,
  "RenewBeforeDays": 30,
  "Certificate": {
    "Subject": "CN=api.example.com",
    "Issuer": "CN=E6, O=Let's Encrypt, C=US",
    "DnsNames": [ "api.example.com", "www.example.com" ],
    "DnsNameCount": 2,
    "NotBeforeUtc": "2026-12-01T08:12:40Z",
    "NotAfterUtc": "2027-03-01T08:12:39Z",
    "Thumbprint": "4F1C...",
    "SerialNumber": "05A3...",
    "Placeholder": false
  },
  "RenewalDueUtc": "2027-01-30T08:12:39Z",
  "LastAttemptUtc": "2026-12-01T09:12:38Z",
  "LastSuccessUtc": "2026-12-01T09:12:41Z",
  "LastCheckUtc": "2026-12-05T09:12:41Z",
  "NextCheckUtc": "2026-12-05T21:12:41Z",
  "Renewing": false,
  "Renewals": 1,
  "Failures": 0,
  "ChallengeType": "Http01",
  "UseRenewalInfo": true,
  "RenewalInfo": {
    "Supported": true,
    "WindowStartUtc": "2027-01-29T08:12:39Z",
    "WindowEndUtc": "2027-01-31T08:12:39Z",
    "SelectedUtc": "2027-01-30T08:12:39Z",
    "LastCheckUtc": "2026-12-05T09:12:41Z",
    "NextCheckUtc": "2026-12-05T15:12:41Z"
  },
  "NextRenewalReason": "RenewalInfo"
}
```

`HostNames` are the names being certified (the configured `HostNames` plus endpoint host names when
`IncludeEndpointHosts` is on); `SkippedHostNames` are configured names that cannot be certified (IP
addresses, single-label names such as `localhost`, malformed names, and wildcards unless `ChallengeType` is
`Dns01`). One certificate order takes at most 100
names (Let's Encrypt's limit): the configured `HostNames` go first, then endpoint host names, each in name
order, and `ExcludedHostNames` are the certifiable names past the 100th, left off the certificate (a warning
with their count is logged once each time the set changes). Each list is sorted and holds at most 100
names; `HostNameCount`, `SkippedHostNameCount`, `ExcludedHostNameCount`, and `Certificate.DnsNameCount` are the
full counts. `Placeholder` is `true` for the temporary self-signed certificate served before
the first issuance. `LastError` is present when the last attempt failed; the previous certificate keeps
being served. `Renewals` and `Failures` count this instance's attempts since startup.

7.4.0 adds: `ChallengeType` (`Http01` or `Dns01`); `DnsProvider` with DNS-01 (`Cloudflare`, `Route53`,
`Rfc2136`, `Webhook`, or `host:{Name}` for a provider supplied in code; absent when none is configured);
`UseRenewalInfo`; `RenewalInfo` (an `AcmeRenewalInfoStatus`, present when `UseRenewalInfo` is on and a real
certificate is served) with the ACME service's suggested window, the time chosen in it, the explanation URL,
when it was last and will next be fetched, and `LastError` when the last fetch failed (renewal then falls back
to `RenewBeforeDays`; the served certificate is never affected); and `NextRenewalReason`, why the certificate
will next be obtained: `NoCertificate`, `RenewBeforeDays`, `RenewalInfo`, `RenewalInfoImmediate` (the window is
in the past, as for a revoked certificate: renewal is immediate), or `HostNamesChanged`. `RenewalDueUtc` is the
time chosen in the window when renewal information is in use. With automatic TLS off the response has `Enabled: false`,
the settings (`DirectoryUrl`, `RenewBeforeDays`, `ChallengeType`, `UseRenewalInfo`), and empty host name lists and zero counters.

#### Renew Now

```
POST /_sb/v1.0/acme/renew
```

Requires a non-read-only credential (`403` otherwise). Orders a new certificate now, whether or not renewal
is due, waits for it, and returns the new status (`200`); new connections get the certificate at once. Returns
`409` when automatic TLS is not enabled and `502` with the ACME service's reason when the order fails.
ACME services rate-limit issuance, so do not call this in a loop.

---

### Per-Name Certificates (TLS)

7.4.0. Certificates chosen per server name (SNI) on every TLS listener: the names in `Certificates.HostNames`,
names issued during the handshake (on-demand TLS), and the internal CA (see [CERTIFICATES.md](CERTIFICATES.md)).
Certificates are stored in the database (keys encrypted with `Management.SecretEncryptionKey`), so every instance
sharing it serves them. Reads need any credential; renewing and deleting need an administrator (`403`
otherwise). Key material is never returned.

#### Get TLS Status

```
GET /_sb/v1.0/tls
```

<!-- schema: TlsStatus -->
```json
{
  "Active": true,
  "Listeners": 1,
  "Certificates": 3,
  "ConfiguredHostNames": 2,
  "PendingHostNames": [],
  "ExactSelections": 1520,
  "WildcardSelections": 88,
  "OnDemandSelections": 4,
  "DefaultSelections": 12,
  "OnDemand": {
    "Enabled": true,
    "HasGate": true,
    "Issued": 3,
    "Refused": 9,
    "NegativeCacheHits": 40,
    "RateLimited": 0,
    "Failed": 0,
    "TimedOut": 0,
    "LimitReached": 0,
    "NegativeCacheEntries": 7,
    "InFlight": 0
  },
  "InternalCa": {
    "Enabled": true,
    "RootSubject": "CN=Switchboard Internal CA",
    "RootSha256": "9F2C...",
    "RootNotAfterUtc": "2036-12-11T10:00:00Z",
    "IntermediateSubject": "CN=Switchboard Internal CA Intermediate 2026-12-14",
    "IntermediateNotBeforeUtc": "2026-12-14T09:55:00Z",
    "IntermediateNotAfterUtc": "2027-12-14T10:00:00Z",
    "PermittedNames": [ "localtest.me", "localhost", "127.0.0.0/8" ]
  },
  "LastCheckUtc": "2026-12-14T10:05:00Z"
}
```

`Active` is false (and the counters zero) when the `Certificates` section uses nothing. The selection counters
count handshakes since startup on this instance: `Exact` (a certificate stored for the name), `Wildcard` (one
for `*.` plus the parent name), `OnDemand` (the handshake waited for an issuance), and `Default` (the
listener's own certificate: no match, a refused name, or an issuance that did not finish within
`OnDemand.HandshakeTimeoutMs`). `PendingHostNames` are configured names without a usable certificate yet.

#### Download the Internal Root CA

```
GET /_sb/v1.0/tls/root-ca
```

The internal CA's root certificate as PEM (`application/x-pem-file`, attachment `switchboard-root-ca.pem`), to add
to clients' trust stores. No key is included. `409` when `Certificates.InternalCa.Enable` is off. Compare
`InternalCa.RootSha256` with the fingerprint of what clients trust.

#### List Stored Certificates

```
GET /_sb/v1.0/tls/certificates?search=localtest.me&source=OnDemand&ordering=NameAscending
POST /_sb/v1.0/tls/certificates/enumerate
```

Paged in the database ([Query parameters](#query-parameters)); `search` matches the name and the names on the
certificate, `issuer` is `Acme` or `Internal`, and `source` is `Configured` or `OnDemand` (any other value is
`400` naming the parameter).

<!-- body: POST /_sb/v1.0/tls/certificates/enumerate -->
```json
{ "MaxResults": 100, "Ordering": "NameAscending", "Search": "localtest.me", "Issuer": "Internal", "Source": "OnDemand" }
```

Each object is a `TlsCertificateRecord`:

<!-- schema: TlsCertificateRecord -->
```json
{
  "Name": "shop.localtest.me",
  "HostNames": [ "shop.localtest.me" ],
  "Issuer": "Internal",
  "Source": "OnDemand",
  "Thumbprint": "6B0E...",
  "SerialNumber": "4A1F...",
  "NotBeforeUtc": "2026-12-14T09:55:00Z",
  "NotAfterUtc": "2027-01-13T10:00:00Z",
  "CreatedUtc": "2026-12-14T10:00:00Z",
  "UpdatedUtc": "2026-12-14T10:00:00Z",
  "LastUsedUtc": "2026-12-14T10:00:00Z",
  "RenewAtUtc": null,
  "RenewalDueUtc": "2027-01-03T10:00:00Z"
}
```

`Name` is the name the certificate is selected under (normalized: lowercase, no trailing dot); a wildcard is
stored as `*.example.com`. `RenewalDueUtc` is when this instance will renew it (a third of its lifetime before
expiry for the internal CA, `Acme.RenewBeforeDays` before expiry for ACME, or `RenewAtUtc`, the time chosen in the ACME
renewal information window when `Acme.UseRenewalInfo` is on); it is computed, not stored. `LastAttemptUtc` and `LastError` are present after a failed renewal; the
stored certificate keeps being served until it expires. `LastUsedUtc` is kept to the hour and decides which
on-demand certificate is evicted when `Certificates.MaxCertificates` is reached.

#### Get, Renew, or Delete One Certificate

```
GET    /_sb/v1.0/tls/certificates/{name}
POST   /_sb/v1.0/tls/certificates/{name}/renew
DELETE /_sb/v1.0/tls/certificates/{name}
```

`{name}` is matched case-insensitively; URL-encode a wildcard (`%2A.example.com`). `GET` returns the record or `404`.
`renew` issues a new certificate from the name's issuer now, stores it, serves it to new connections, and returns
the new record (`200`); `404` for an unknown name, `409` when per-name certificates are not active, `502` with the
issuer's reason when issuance fails (the previous certificate keeps being served). `DELETE` removes the
certificate and stops serving it (`204`, `404` when absent): a configured name is issued again at the next check,
an on-demand name at its next handshake if the gate allows it.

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

### Scripts

7.5.0. The [Python, JavaScript, and C# scripts](SCRIPTING.md) (C# since 7.6.0) in the settings file, and how they are doing on this instance.
Scripts cannot be added or changed through the API. An endpoint runs one when its `Hooks.DecisionHandler` is the script's
name.

```
GET /_sb/v1.0/scripts
```

Any credential can read it.

<!-- schema: ScriptingStatus -->
```json
{
  "Available": true,
  "Languages": [
    { "Language": "Python", "Version": "3.12.3", "WorkerCount": 4 }
  ],
  "Scripts": [
    {
      "Name": "tenant",
      "Language": "Python",
      "File": "tenant.py",
      "OnRequest": true,
      "OnResponse": "None",
      "OnFailure": "Reject",
      "State": "Ready",
      "Invocations": 1520,
      "Failures": 0
    }
  ]
}
```

| Field | Description |
|---|---|
| `Available` | True when this instance runs scripts. False when no script is configured, and in an application that embeds Switchboard without the `SwitchboardApplicationProxy.Scripting` package |
| `Languages[].Version` | Version of the interpreter, or of .NET for C#. Absent until it has started |
| `Languages[].WorkerCount` | Interpreter processes, which is how many scripts of the language run at the same time |
| `Languages[].Error` | Why the interpreter could not be started. Absent when it was |
| `Scripts[].State` | `Ready`, `Failed` (it did not load, or its last call failed), or `NotLoaded` (this instance does not run it) |
| `Scripts[].Invocations`, `Scripts[].Failures` | Calls, and calls that failed, since the server started |
| `Scripts[].LastError`, `Scripts[].LastErrorUtc` | The last failure, in short, and when it was. Absent when there was none |

The other fields repeat the [settings](SCRIPTING.md#settings).

---

### Configuration Validation

```
POST /_sb/v1.0/config/validate
```

Validates the current configuration, or a proposed one supplied in the request body
(`{ "Endpoints": [...], "Origins": [...], "Routes": [...], "Mappings": [...], "TcpEndpoints": [...] }`,
[ConfigValidationRequest](#schema-index); PascalCase like every request body: with any other spelling the lists are
ignored and the stored configuration is validated). A list the body leaves out is validated as empty. Response fields
are **camelCase**:

<!-- schema: ConfigValidationResult -->
```json
{
  "valid": false,
  "errorCount": 3,
  "warningCount": 1,
  "truncated": false,
  "errors": [
    { "code": "OriginNotFound", "message": "...", "endpoint": "e1", "origin": "missing" },
    { "code": "InvalidEndpointPolicy", "message": "Endpoint 'e1': IP filter entry '10.0.0.0/33' is not a valid address or CIDR range.", "endpoint": "e1" },
    { "code": "InvalidOriginPolicy", "message": "Origin 'o1': Health check ExpectedStatusCodes is not valid: ...", "origin": "o1" }
  ],
  "warnings": [ { "code": "DuplicateOriginAddress", "message": "...", "address": "localhost:8001", "originCount": 2, "origins": ["a", "b"] } ]
}
```

`errors` and `warnings` each hold at most 1000 entries (the largest page size). `errorCount` and `warningCount`
are the full counts, and `truncated` is true when either list holds fewer entries than were found; `valid`
depends on `errorCount`. A `DuplicateOriginAddress` warning lists at most 100 `origins` (its message names the
rest by count); `originCount` is the full count.

| Code | Kind | Meaning |
|------|------|---------|
| `OriginNotFound` | error | A mapping references an origin that does not exist |
| `NoRoutes` | error | An endpoint has no routes |
| `InvalidRoutePattern` | error | A route's `UrlPattern` is invalid (for example a catch-all that is not the last segment); the entry also carries `endpoint` and `pattern` |
| `InvalidEndpointPolicy` | error | An endpoint policy is invalid (CIDR, regex, template variable, CORS, API key, JWT, pinning to an unmapped origin, ...); one entry per problem, with `endpoint` |
| `InvalidResponseModeRule` | error | An endpoint's `Hooks.ResponseModeRules` is invalid: more than 32 rules, a null rule, a `ContentType` that is not `type/subtype`, `type/*`, or `*/*` without parameters, or a `Mode` other than `HeadersOnly`, `Buffered`, `EventStream`, or `Stream`; one entry per problem, with `endpoint` (v7.2.0) |
| `InvalidMatchExpression` | error | An endpoint's `Match` expression is invalid: a node that sets none or more than one of `All`, `Any`, `Not`, `Condition`, an empty group, more than 8 levels or 128 nodes, or a condition problem (missing value, invalid header name, `Cidr` entry, or a regex the non-backtracking engine does not support). The message names the node's path, for example `Match.Any[1].Not.Condition (Header 'x-beta'): ...`; one entry per problem, with `endpoint` (v7.4.0) |
| `InvalidEndpointAction` | error | An endpoint's `Action`, `Respond`, or `Redirect` is invalid (missing `Redirect`, a redirect status other than 301, 302, 303, 307, 308, an unsafe or unparseable `Location`, an invalid header or template), or a `Respond` or `Redirect` endpoint has origin mappings; one entry per problem, with `endpoint` (v7.4.0) |
| `InvalidResponseRule` | error | An endpoint's `ResponseRules` are invalid (status list, header condition, regex, name, missing settings for the action); one entry per problem, with `endpoint` (v7.4.0) |
| `ResponseRuleOriginNotFound` | error | A `Forward` response rule names an origin that does not exist or is not an HTTP origin; with `endpoint` and `origin` (v7.4.0) |
| `StaticEndpointIgnoredPolicy` | warning | A `Respond` or `Redirect` endpoint sets policies that only apply to origins (retries, timeouts, affinity, cache, pinning, response rules, response mode rules); they are kept and ignored; with `endpoint` and `fields` (v7.4.0) |
| `TemplateRouteParameterUnknown` | warning | A `Respond`, `Redirect`, or response rule template uses a bare `{name}` that none of the endpoint's routes captures, so it is sent as written; with `endpoint` (v7.4.0) |
| `OpenApiRouteNotFound` | warning | An endpoint's `OpenApiDocumentation` documents a method and pattern that is not one of its routes, so the entry is left out of the gateway OpenAPI document; with `endpoint`, `method`, and `pattern`. Not reported while the endpoint has no routes at all (v7.4.1) |
| `OpenApiSchemaNotFound` | warning | A `$ref` to `#/components/schemas/Name` in an endpoint's documentation or in `OpenApi.Schemas` names a schema that is not in `OpenApi.Schemas`; with `field`, `reference`, and `endpoint` when it is in an endpoint (v7.4.1) |
| `InvalidOriginPolicy` | error | An origin's `HealthCheckRules` are invalid (status list, header name, `HostHeader`); one entry per problem, with `origin` |
| `HttpEndpointRequiresHttpOrigin` | error | A mapping sends an HTTP endpoint to a `Tcp` origin; with `endpoint` and `origin` |
| `InvalidHealthFrom` | error | An origin's `HealthFrom` is invalid (see [above](#origin-type-healthfrom-and-labels-errors)); with `origin` |
| `InvalidOriginLabels` | error | An origin's `Labels` are invalid; one entry per problem, with `origin` |
| `DuplicateOriginAddress` | warning | Two origin identifiers share the same hostname and port |
| `PreservePathDotSegmentsWithPrefixPolicy` | warning | An endpoint with `PreservePathDotSegments` has a prefix (catch-all) route and routes in both the unauthenticated and the authenticated group, so a path such as `/public/../admin` matches the unauthenticated route and an origin that resolves dot segments serves the other; with `endpoint` (v7.2.0) |
| `HealthCheckTimeoutExceedsInterval` | warning | An origin's `HealthCheckRules.TimeoutMs` is greater than its `HealthCheckIntervalMs`. Checks never overlap, so a check that runs to the timeout delays the next one; with `origin`, `timeoutMs`, and `intervalMs` (v7.2.0) |
| `SharedStateNotShared` | warning | An endpoint uses a `Shared` rate limit or learned affinity while the store it uses is not shared (`SharedState.Store` `Memory`, or a host store whose `IsShared` is false), so each instance keeps its own state; with `endpoint` |
| `InvalidLearnedRefreshInterval` | error | An endpoint's `Affinity.LearnedRefreshIntervalSeconds` is positive and not less than half of `LearnedTtlSeconds` (v7.2.0); with `endpoint`. The endpoint routes answer `400` for it |
| `HookHandlerNotRegistered` | warning | An endpoint's `Hooks.DecisionHandler` names a key this process cannot resolve (no delegate under the key in `Callbacks.DecisionHandlers` and no `Callbacks.DecideRequest` assigned), so its requests are answered with `503`, or its `Hooks.WebSocketInterceptor` names a key with no factory in `Callbacks.WebSocketInterceptors`, so its WebSocket upgrades are answered with `503`, or (v7.3.0) it sets `Hooks.RequestBodyFilter` while the key has no entry in `Callbacks.RequestBodyFilters` and no `Callbacks.FilterRequestBody` is assigned, so decisions that ask for a filter are answered with `500`; with `endpoint`, `handler`, and `hook` (`Decision`, `WebSocket`, or `RequestBodyFilter`). One warning per unresolved key. Expected on a standalone server reading a configuration written for an embedded one (v7.1.0) |
| `InvalidScript` | error | The `Scripting` section or one of its `Scripts` is invalid: a missing, invalid, or duplicate name, a missing file name, or a file outside the script directory; the message names the script (v7.5.0) |
| `ScriptFileNotFound` | error | The file of a script, or a file named in the settings of its interpreter, does not exist; the message has its path (v7.5.0) |
| `ScriptSettingIgnored` | warning | A setting of an interpreter has no effect without another one, such as `RequirementsFile` without `VirtualEnvironmentPath`, a script runs for neither requests nor responses, or an endpoint's `Hooks.DecisionTimeoutMs` is not longer than its script's `TimeoutMs` (v7.5.0) |
| `LargeHookBuffer` | warning | An endpoint's `Hooks.DecisionBodyLimitBytes` (with a `DecisionHandler`) or `Hooks.WebSocketMaxMessageBytes` (with a `WebSocketInterceptor`) is above 64 MiB while `HookBuffers.MaxTotalBytes` is `0`, so concurrent requests can hold that much memory each with no total limit; with `endpoint`. A decision's own `ResponseBufferLimitBytes` is set per request in code and is not checked (v7.2.0) |
| `InvalidCertificateSettings` | error | The `Certificates` section is invalid (a host name, rule, gate, or lifetime); one entry per problem, with `field` (v7.4.0) |
| `CertificateInternalCaDisabled` | error | A host name or rule uses the internal CA while `Certificates.InternalCa.Enable` is false; a warning for on-demand rules (v7.4.0) |
| `CertificateAcmeDisabled` | warning | A host name or rule uses ACME while `Acme.Enable` is false (v7.4.0) |
| `CertificateNameNotCertifiable` | warning | A public ACME service cannot issue a certificate for the name (v7.4.0) |
| `OnDemandTlsWithoutGate` | warning | On-demand TLS is on with no `AllowedNames`, `AskUrl`, or host callback, so only names an issuer rule sends to the internal CA are issued (v7.4.0) |
| `InvalidEndpointListeners` | error | An endpoint's `Listeners` is invalid (an ID that is not letters, digits, `-`, `_`; a duplicate; more than 64) |
| `ListenerIdRequired` | error | A listener has no `Id`; with `listener` and `field` |
| `ListenerIdInvalid` | error | A listener `Id` is not letters, digits, `-`, `_` (up to 64) |
| `ListenerIdDuplicate` | error | Two listeners (HTTP or TCP) share an `Id`, ignoring case |
| `ListenerPortInvalid` | error | A listener port is outside 1-65535 |
| `ListenerAddressConflict` | error | Two listeners use the same port on overlapping addresses (`*`, `0.0.0.0`, and `::` overlap every address) |
| `ManagementPortInvalid` | error | `Management.Port` is outside 1-65535 |
| `ManagementPortConflict` | error | `Management.Port` equals a listener port |
| `HttpListenersRequired` | error | Endpoints exist but `Listeners.Http` is empty |
| `ProxyProtocolTrustedProxiesRequired` | error | A TCP listener's `AcceptProxyProtocol` is not `None` but `TrustedProxies` is empty; `field` is `Listeners.Tcp[i].TrustedProxies` |
| `PrometheusPathInvalid` | error | `Telemetry.Metrics.Prometheus.Enable` is on and its `Path` does not start with `/`, is over 256 characters, or contains whitespace, a control character, `?`, `#`, `{`, `}`, or `*`; `listener` `management`, `field` `Telemetry.Metrics.Prometheus.Path` (v7.4.0). At startup the endpoint is then not served (logged; startup continues) |
| `PrometheusPathConflict` | error | The Prometheus `Path` is a path the management listener already serves: under `/_sb/` or `Management.BasePath`, `/openapi.json`, `/swagger`, or the gateway OpenAPI document or Swagger UI path (v7.4.0) |
| `PrometheusManagementDisabled` | warning | The Prometheus endpoint is enabled but `Management.Enable` is false, so no listener serves it; `field` `Telemetry.Metrics.Prometheus.Enable` (v7.4.0) |
| `RequestHistoryRedactionInvalid` | error | A rule in `RequestHistory.Redaction.Rules` is invalid (target without a name, a name on a target that takes none, `Delete` on `Path`, `Mask` on a path or body, `Pattern` or `Replacement` on a rule that is not `Replace`, an invalid header name or regular expression, a value over 1024 characters, more than 32 rules), or `HashKey` is shorter than 16 characters; with `field` (v7.4.0) |
| `ListenerHistoryRedactionInvalid` | error | The same problems in a `Listeners.Http[].History.Redaction.Rules`; with `listener` and `field` (v7.4.0) |
| `ProxyProtocolTrustedProxyInvalid` | error | A `TrustedProxies` entry is not an IPv4 or IPv6 address or CIDR range (`field` `Listeners.Tcp[i].TrustedProxies[j]`), or the list has more than 256 entries (`field` `Listeners.Tcp[i].TrustedProxies`) |
| `EndpointListenersNotFound` | warning | None of an endpoint's `Listeners` runs on this instance, so it is inactive here; with `endpoint` |
| `EndpointListenerNotFound` | warning | One of an endpoint's `Listeners` does not run on this instance; with `endpoint` and `listener` |
| `ListenerWithoutEndpoints` | warning | An HTTP listener serves no endpoint; with `listener` |
| `TcpEndpoint*` | error | A TCP endpoint is invalid (codes in [TCP Endpoint Errors](#tcp-endpoint-errors)); with `endpoint`, and `field` and `listener` where they apply |
| `TcpEndpointListenerNotFound` | warning | A TCP endpoint's `Listener` does not run on this instance, so it is inactive here; with `endpoint` and `listener` |
| `HookHandlerNotRegistered` | warning | A TCP endpoint's `Handler` names a key the embedding application has not registered in `Callbacks.TcpSessionHandlers`, so each of its connections is closed at accept; with `endpoint`, `field` `Handler`, `handler`, and `hook` (`TcpSession`) (see [EMBEDDING.md](EMBEDDING.md#tcp-session-handlers)) |

The listener errors also stop startup, with a message naming the setting and
[docs/V6_TO_V7_MIGRATION.md](V6_TO_V7_MIGRATION.md).

---

## Data Models

> Field names below are the exact PascalCase keys returned and accepted by the API.

### Schema Index

Every schema in the management OpenAPI document (`components.schemas`), and where its fields are described.
Collection routes return `EnumerationResult<T>`, registered as `TEnumerationResult` (for example
`OriginServerConfigEnumerationResult`) and described once in [Response](#response).
`scripts/check-api-docs.py` checks that every route the management API registers is in this document, in the
Postman collection, and in the OpenAPI document, and that every schema is named here or in a topic document.

| Schema | Described in |
|---|---|
| `OriginServerConfig`, `OriginServerHealthStatus`, `OriginDrainStatus`, `HealthCheckRecord`, `ApiEndpointConfig`, `EndpointRoute`, `EndpointOriginMapping`, `UrlRewrite`, `BlockedHeader`, `UserMaster`, `Credential`, `RequestHistory`, `TcpEndpointConfig`, `TcpEndpointStatus`, `ListenerInfo`, `ListenerReferences`, `InstanceStatus` | The sections below |
| `EnumerationQuery`, `OriginEnumerationQuery`, `RouteEnumerationQuery`, `MappingEnumerationQuery`, `RewriteEnumerationQuery`, `UserEnumerationQuery`, `CredentialEnumerationQuery`, `RequestHistoryEnumerationQuery`, `ManagementHistoryEnumerationQuery`, `TcpSessionEnumerationQuery`, `TcpActiveSessionEnumerationQuery`, `SlowRequestEnumerationQuery`, `TlsCertificateEnumerationQuery` | [Query parameters](#query-parameters) and [Typed filters](#typed-filters) |
| `ApiErrorResponse` | [Error Response Structure](#error-response-structure) |
| `HealthResponse` | [Get System Health](#get-system-health) |
| `LoginRequest`, `LoginResponse` | [Sign In](#sign-in) |
| `ChangePasswordRequest` | [Change Your Password](#change-your-password) |
| `SetPasswordRequest`, `PasswordResetResponse` | [User Passwords](#user-passwords) |
| `CredentialRevealResponse` | [Reveal a Credential Token](#reveal-a-credential-token) |
| `BasicPasswordHashRequest`, `BasicPasswordHashResponse` | [Hash a Password for HTTP Basic Authentication](#hash-a-password-for-http-basic-authentication) |
| `HistoryStats` | [Statistics](#statistics) |
| `HistoryTimeSeries` | [Activity Time Series](#activity-time-series) |
| `SettingsResponse` | [Get Settings](#get-settings) and [Update Settings](#update-settings) |
| `CacheStats` | [Get Cache Statistics](#get-cache-statistics) |
| `CachePurgeRequest` | [Purge Cached Responses](#purge-cached-responses) |
| `AcmeStatus`, `AcmeCertificateInfo`, `AcmeRenewalInfoStatus` | [Get Certificate Status](#get-certificate-status) |
| `ScriptingStatus`, `ScriptLanguageStatus`, `ScriptStatus` | [Scripts](#scripts) (7.5.0) |
| `TlsStatus`, `TlsOnDemandStatus`, `TlsInternalCaStatus`, `TlsCertificateRecord` | [Per-Name Certificates (TLS)](#per-name-certificates-tls) |
| `ConfigValidationRequest`, `ConfigValidationResult`, `ConfigValidationIssue` | [Configuration Validation](#configuration-validation) |
| `RestartResponse` | [Restart Server](#restart-server) |
| `TcpSessionRecord`, `TcpActiveSession`, `TcpSessionStats`, `TcpSessionTimeSeries` | [ANALYTICS.md, TCP sessions](ANALYTICS.md#tcp-sessions) |
| `ManagementHistoryRecord`, `ManagementHistoryStats`, `ManagementHistoryTimeSeries`, `ManagementHistoryBreakdown` | [ANALYTICS.md, Management history](ANALYTICS.md#management-history) |
| `SlowRequest` | [ANALYTICS.md, Slow requests](ANALYTICS.md#slow-requests) |
| `AnalyticsSeriesResponse`, `AnalyticsSeries`, `AnalyticsSeriesPoint`, `AnalyticsSeriesTotals`, `AnalyticsInstanceStatus`, `LatencySummary` | [ANALYTICS.md, `GET /analytics/series`](ANALYTICS.md#get-analyticsseries) |
| `AnalyticsBreakdownResponse`, `AnalyticsBreakdownRow` | [ANALYTICS.md, `GET /analytics/breakdown`](ANALYTICS.md#get-analyticsbreakdown) |
| `AnalyticsHistogramResponse`, `AnalyticsHistogramBin` | [ANALYTICS.md, `GET /analytics/histogram`](ANALYTICS.md#get-analyticshistogram) |
| `AnalyticsGaugesResponse`, `AnalyticsGaugeSeries`, `AnalyticsGaugePoint` | [ANALYTICS.md, `GET /analytics/gauges`](ANALYTICS.md#get-analyticsgauges) |
| `AnalyticsCatalogResponse`, `AnalyticsCatalogValue`, `AnalyticsCatalogListener`, `AnalyticsTierInfo`, `AnalyticsGaugeDefinition`, `AnalyticsCounterDefinition`, `AnalyticsSettings` | [ANALYTICS.md, `GET /analytics/catalog`](ANALYTICS.md#get-analyticscatalog) |
| `AnalyticsStorageResponse`, `AnalyticsStorageGroup`, `AnalyticsStorageTier`, `AnalyticsStorageTip` | [ANALYTICS.md, `GET /analytics/storage`](ANALYTICS.md#get-analyticsstorage) |
| `AnalyticsLiveResponse`, `AnalyticsLiveInstance`, `AnalyticsLiveListener`, `AnalyticsLiveConnection`, `AnalyticsLiveDrainingOrigin`, `AnalyticsLiveInstanceDrain` | [ANALYTICS.md, `GET /analytics/live`](ANALYTICS.md#get-analyticslive) |
| `AnalyticsResetResponse` | [ANALYTICS.md, `DELETE /analytics?confirm=true`](ANALYTICS.md#delete-analyticsconfirmtrue) |
| `MatchCondition` | [POLICIES.md, MatchConditions](POLICIES.md#matchconditions) |
| `MatchExpression` | [POLICIES.md, Match](POLICIES.md#match) |
| `HeaderRule` | [POLICIES.md, HeaderRules](POLICIES.md#headerrules) |
| `RateLimitPolicy` | [POLICIES.md, RateLimit](POLICIES.md#ratelimit) |
| `CorsPolicy` | [POLICIES.md, Cors](POLICIES.md#cors) |
| `AffinityPolicy`, `AffinityCookieSettings` | [POLICIES.md, Affinity](POLICIES.md#affinity) |
| `EndpointAuthenticationPolicy`, `ApiKeyAuthSettings`, `StaticApiKey`, `JwtAuthSettings`, `BasicAuthSettings`, `BasicAuthUser`, `ForwardAuthSettings` | [POLICIES.md, Authentication](POLICIES.md#authentication) |
| `IpFilterPolicy` | [POLICIES.md, IpFilter](POLICIES.md#ipfilter) |
| `MaintenancePolicy` | [POLICIES.md, Maintenance](POLICIES.md#maintenance) |
| `RetryPolicy` | [POLICIES.md, RetryPolicy](POLICIES.md#retrypolicy) |
| `TimeoutPolicy` | [POLICIES.md, Timeouts](POLICIES.md#timeouts) |
| `CompressionPolicy` | [POLICIES.md, Compression](POLICIES.md#compression) |
| `CachePolicy` | [POLICIES.md, Cache](POLICIES.md#cache) and [CACHING.md](CACHING.md) |
| `PinningRule` | [POLICIES.md, PinningRules](POLICIES.md#pinningrules) |
| `LoadBalancingKeyPolicy` | [POLICIES.md, LoadBalancingKey](POLICIES.md#loadbalancingkey) (7.4.0) |
| `OriginSrvSettings` | [POLICIES.md, Connection.Srv](POLICIES.md#connectionsrv) (7.4.0) |
| `HistoryPolicy` | [POLICIES.md, History](POLICIES.md#history) |
| `EndpointHooksPolicy`, `GatewayResponseModeRule` | [POLICIES.md, Hooks](POLICIES.md#hooks) |
| `StaticResponse`, `RedirectResponse` | [POLICIES.md, Action, Respond, and Redirect](POLICIES.md#action-respond-and-redirect) (7.4.0) |
| `ResponseRule`, `ResponseRuleMatch`, `ResponseRuleTemplate`, `ResponseRuleForward` | [POLICIES.md, ResponseRules](POLICIES.md#responserules) (7.4.0) |
| `OpenApiEndpointMetadata`, `OpenApiRouteDocumentation`, `OpenApiParameterDocumentation`, `OpenApiRequestBodyDocumentation`, `OpenApiResponseDocumentation`, `OpenApiMediaTypeDocumentation` | [OpenApiEndpointMetadata](#openapiendpointmetadata) (7.4.1) |
| `HealthCheckRules` | [POLICIES.md, HealthCheckRules](POLICIES.md#healthcheckrules) |
| `OriginConnectionSettings`, `OriginTlsSettings` | [POLICIES.md, Connection](POLICIES.md#connection) |
| `ForwardingSettings` | [POLICIES.md, Forwarding](POLICIES.md#forwarding-trusted-proxies) |
| `ErrorResponseTemplate` | [POLICIES.md, ErrorResponses](POLICIES.md#errorresponses) |

### OriginServerConfig

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `GUID` | string (GUID) | No | Derived from `Identifier` | Unique identifier (deterministic; read-only) |
| `Identifier` | string | Yes | - | Unique identifier for referencing |
| `Name` | string | No | null | Display name |
| `Hostname` | string | Yes | `"localhost"` | Server hostname |
| `Port` | integer | Yes | 8000 | TCP port (0-65535) |
| `Ssl` | boolean | No | false | Enable HTTPS. Ignored for a `Tcp` origin (bytes are relayed as they are), and its `Connection.Tls` is then not validated |
| `Type` | string | No | `"Http"` | `Http` or `Tcp`. HTTP endpoints select only `Http` origins. The default health check is an HTTP request for `Http` and a TCP connect (bounded by `HealthCheckRules.TimeoutMs`) for `Tcp`; the other `HealthCheckRules` apply to HTTP checks only |
| `HealthFrom` | string | No | null | Identifier of another origin whose health, passive ejection, and drain state this origin uses; this origin then runs no health check. The source must exist, must not be this origin, and must not have a `HealthFrom` of its own |
| `Labels` | object | No | `{}` | Telemetry labels (string to string), added as attributes to this origin's metrics and spans. At most 4; keys match `^[a-z][a-z0-9_]{0,31}$` and may not be a built-in metric attribute name; values up to 64 characters. Stored in the `origin_labels` table |
| `HealthCheckIntervalMs` | integer | No | 10000 | Health check interval in ms (min: 250 since v7.2.0, 1000 before; a smaller value is refused with `400`). A check never starts while the previous one is still running |
| `HealthCheckMethod` | string | No | `"GET"` | HTTP method for health checks (the default was `"HEAD"` before 7.4.0, unlike the settings file) |
| `HealthCheckUrl` | string | No | `"/"` | URL path for health checks |
| `UnhealthyThreshold` | integer | No | 2 | Failed checks before marking unhealthy |
| `HealthyThreshold` | integer | No | 2 | Successful checks before marking healthy (the default was 1 before 7.4.0, unlike the settings file) |
| `MaxParallelRequests` | integer | No | 10 | Maximum concurrent requests |
| `RateLimitRequestsThreshold` | integer | No | 30 | Total requests before rate limiting |
| `SlowStartMs` | integer | No | 0 | Slow-start ramp window in ms after becoming healthy (0 disables; max 600000) |
| `MaxFailures` | integer | No | 5 | Consecutive proxied failures before passive ejection (0 disables; max 1000) |
| `EjectionDurationMs` | integer | No | 30000 | How long an ejected origin stays out of rotation, in ms (min 1000; max 3600000). The ejection ends early once the active health check passes `HealthyThreshold` checks in a row |
| `MaxEjectionDurationMs` | integer | No | 300000 | Longest ejection that backoff can reach, in ms (min 1000; max 3600000) |
| `EjectionBackoffWindowMs` | integer | No | 60000 | An origin ejected again within this many ms of returning is ejected for twice its previous ejection time, up to `MaxEjectionDurationMs` (0 disables; max 3600000) |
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
| `Draining` | boolean | No | false | True while the origin is draining. Read-only: changed only with [`POST .../drain` and `.../undrain`](#drain-an-origin-server); create stores false and update keeps the stored value |
| `DrainStartedUtc` | datetime | No | null | When the current drain started (UTC). Read-only |
| `DrainOptions` | object | No | null | The [OriginDrainOptions](#origindrainoptions) the current drain was started with; null when not draining or drained without options. Read-only: ignored on create and update (7.2.0) |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the origin is defined in the answering instance's settings file, else `Database`. `PUT` and `DELETE` return `409 SettingsFileOrigin`; drain and undrain still work. Not stored; ignored on create and update (v7.0.0) |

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
| `Protocol` | string | `Http11` | `Http11`, `Http2`, `Http3`, or `MatchClient` |
| `ProtocolFallback` | boolean | true | Use a lower HTTP version when the origin does not negotiate the chosen one |
| `ExpandAddresses` | boolean | false | Resolve the host name every `DnsRefreshSeconds` and keep one instance per A/AAAA address (`origin@address`), each with its own health, ejection, drain, and connection pool; `Host` and TLS keep the host name. Not with `Protocol` `Http3`. See [Origins expanded from DNS](LOAD_BALANCING.md#origins-expanded-from-dns) |
| `MaxAddresses` | integer | 64 | Most instances kept when `ExpandAddresses` or `Srv` is on; the lowest addresses win (1-1024) |
| `Srv` | object | null | 7.4.0. Discover instances from DNS SRV records: `Name` (required), `Resolvers` (at most 8), `MinRefreshSeconds` (5, 1-3600), `MaxRefreshSeconds` (300, 1-86400), `TimeoutMs` (2000, 100-30000). One instance per target address and port (`origin@address:port`). Not with `ExpandAddresses` or `Protocol` `Http3`. See [Connection.Srv](POLICIES.md#connectionsrv) |
| `Tls` | object | defaults | TLS to an https origin, below |

`Connection.Tls` (see [Connection.Tls](POLICIES.md#connectiontls) in POLICIES.md):

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `ValidateCertificate` | boolean | true | Require a trusted certificate that names the server; false accepts any (development only) |
| `TrustedCaCertificateFile` | string | null | PEM file of extra CA certificates trusted for this origin |
| `ServerName` | string | null | Name sent in SNI, checked in the certificate, and sent as the `Host` header |
| `ClientCertificateFile` | string | null | Client certificate for mutual TLS: PEM (with `ClientKeyFile`) or PKCS#12 |
| `ClientKeyFile` | string | null | PEM private key of a PEM client certificate |

Saving an https origin whose certificate files cannot be read is rejected with `400`.

**Example:**

<!-- schema: OriginServerConfig -->
```json
{
  "GUID": "550e8400-e29b-41d4-a716-446655440000",
  "Identifier": "backend-api-1",
  "Name": "Backend API Server 1",
  "Hostname": "api.example.com",
  "Port": 443,
  "Ssl": true,
  "Type": "Http",
  "HealthFrom": null,
  "Labels": { "node_id": "node-a", "zone": "east" },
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
  "Connection": { "DnsRefreshSeconds": 60, "IdleConnectionSeconds": 90, "MaxConnections": 0, "Protocol": "Http11", "ProtocolFallback": true }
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
| `Type` | string | `Http` or `Tcp` |
| `HealthFrom` | string | Identifier of the origin this origin takes its health from (null when it has its own, or when its `HealthFrom` cannot be followed). When set, every health field below is the source's |
| `Draining` | boolean | True when a drain applies to the origin (its own, its `HealthFrom` source's, or its expanded parent's) |
| `DrainStartedUtc` | datetime | When that drain started (null when not draining) |
| `Parent` | string | For an instance expanded from DNS, the origin it belongs to (null otherwise) |
| `Address` | string | For an instance expanded from DNS, the address it connects to (null otherwise) |
| `SrvTarget` | string | 7.4.0. For an instance discovered from DNS SRV, the SRV target host it came from; absent otherwise |
| `SrvPriority` | integer | 7.4.0. For an SRV instance, the record's priority (lower is preferred); absent otherwise |
| `SrvWeight` | integer | 7.4.0. For an SRV instance, the record's weight; absent otherwise |
| `Instances` | array | For an origin with `Connection.ExpandAddresses`, an `OriginServerHealthStatus` per instance, ordered by identifier, at most 100 (empty until the host name resolves); null for any other origin |
| `InstanceCount` | integer | For an origin with `Connection.ExpandAddresses`, the number of instances, including any left out of `Instances`; 0 for any other origin |
| `HealthyInstanceCount` | integer | For an origin with `Connection.ExpandAddresses`, the number of instances that are healthy and still in DNS (an instance whose address left DNS counts in `InstanceCount` while it drains, never here); 0 for any other origin |
| `LatencyEwmaMs` | number (double) | Exponentially weighted moving average of proxied response latency in milliseconds, the value `LatencyBased` load balancing compares; per origin (not shared with a `HealthFrom` source), this instance only. Null until a successful proxied response. For an expanded origin, the average over its instances that have one |
| `EjectedUntilUtc` | datetime | When passive ejection of the origin (its state owner) ends; null when not ejected |
| `IsHealthy` | boolean | Whether the origin is currently considered healthy. For an expanded origin: whether any instance still in DNS is |
| `FirstCheckUtc` | datetime | First health check since startup (null if none yet). For an expanded origin, the earliest over its instances |
| `LastCheckUtc` | datetime | Most recent health check (null if none yet). For an expanded origin, the latest over its instances, as are the three transition times below |
| `LastHealthyUtc` | datetime | Most recent transition to healthy (null if never healthy) |
| `LastUnhealthyUtc` | datetime | Most recent transition to unhealthy (null if never unhealthy) |
| `LastStateChangeUtc` | datetime | Most recent transition in either direction (null if none) |
| `TotalUptimeMs` | integer (int64) | Cumulative healthy time in milliseconds (for an expanded origin, the sum over its instances) |
| `TotalDowntimeMs` | integer (int64) | Cumulative unhealthy time in milliseconds (for an expanded origin, the sum over its instances) |
| `UptimePercentage` | number (double) | Uptime percentage (0–100) |
| `ConsecutiveSuccesses` | integer | Consecutive successful checks. Omitted for an expanded origin, which runs no check of its own |
| `ConsecutiveFailures` | integer | Consecutive failed checks. Omitted for an expanded origin |
| `LastError` | string | Error from the most recent failed check (null when the last check succeeded, and for an expanded origin) |
| `History` | array | Rolling 24-hour window of [HealthCheckRecord](#healthcheckrecord) entries, at most 200 (oldest dropped first). For an expanded origin, its instances' checks merged in time order, the most recent 200 |
| `TcpConnections` | integer (int64) | Open TCP connections relayed to the origin on this instance (for an expanded origin, the sum over its instances) |

---

### OriginDrainStatus

Read-only drain state of an origin, returned by the [drain routes](#drain-an-origin-server). Counts are this
Switchboard instance's own.

| Field | Type | Description |
|-------|------|-------------|
| `Identifier` | string | Origin identifier, or `origin@address` for an instance expanded from DNS |
| `GUID` | string (GUID) | Deterministic GUID of the identifier |
| `Parent` | string | For an instance, the origin it belongs to (null otherwise) |
| `Address` | string | For an instance, its address (null otherwise) |
| `Draining` | boolean | True when the origin takes no new requests because a drain applies to it |
| `DrainedDirectly` | boolean | True when this origin itself was drained (through the API, or for an instance because its address left DNS) |
| `DrainSource` | string | The origin whose drain applies when it is not this one (`HealthFrom` source or expanded parent); null otherwise |
| `DrainStartedUtc` | datetime | When the drain that applies started (null when not draining) |
| `AddressRemoved` | boolean | For an instance, true once its address left DNS; it is removed when idle |
| `InFlightRequests` | integer (int64) | HTTP requests and WebSocket tunnels in flight to this origin, its instances, and the origins that drain with it |
| `TcpConnections` | integer (int64) | Open TCP connections relayed by the TCP proxy over the same origins |
| `WebSocketConnections` | integer (int64) | Open WebSockets (tunnels and intercepted connections) over the same origins; `InFlightRequests` counts them too (7.2.0) |
| `DeadlineUtc` | datetime | `DrainStartedUtc` plus the drain's `DeadlineMs` ([OriginDrainOptions](#origindrainoptions)): when pins move, TCP sessions close, and (with `CloseWebSockets`) WebSockets close. Null when not draining or when the drain gave no deadline (7.2.0) |
| `AffinityPinsUntilUtc` | datetime | Until when requests already pinned by a learned entry or the affinity cookie may still reach the draining origin: `DrainStartedUtc` plus the largest `Affinity.DrainTimeoutMs` of the endpoints using it (or an origin that drains with it) with learned or cookie affinity, or `DeadlineUtc` when the drain gave a deadline. Null when not draining or no such endpoint |
| `Idle` | boolean | True when `InFlightRequests` and `TcpConnections` are both 0 and `AffinityPinsUntilUtc` is null or has passed |
| `Followers` | array of string | Origins that drain with this one (`HealthFrom` followers), in ordinal order, at most 100. For an instance expanded from DNS, the follower instances paired with it by address |
| `FollowerCount` | integer | Number of origins that drain with this one, including any left out of `Followers` |
| `Instances` | array | For an origin expanded from DNS, an `OriginDrainStatus` per instance, ordered by identifier, at most 100; null otherwise |
| `InstanceCount` | integer | For an origin expanded from DNS, the number of instances, including any left out of `Instances` (`InFlightRequests` and `TcpConnections` cover them all); 0 otherwise |

### OriginDrainOptions

The optional body of `POST /origins/{guid}/drain` (7.2.0), and `SwitchboardOrigins.DrainAsync(id, options)` in
process. Stored with the drain (`DrainOptions` on the [origin](#originserverconfig)) and cleared by the undrain. The
options apply when the drain starts; draining a draining origin does not change them. An undrain before the deadline
cancels the closes still pending.

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `DeadlineMs` | integer | No | null | Milliseconds from the drain start after which requests pinned by learned or cookie affinity move, TCP sessions close, and (with `CloseWebSockets`) WebSockets close, overriding each endpoint's `Affinity.DrainTimeoutMs` and each TCP endpoint's `DrainTimeoutMs`. Null keeps those (7.1.0 behavior). 0 to 3600000, clamped |
| `CloseWebSockets` | boolean | No | false | Close the WebSockets on the origin, its DNS instances, and its `HealthFrom` followers at the deadline: intercepted connections (`Hooks.WebSocketInterceptor`) with a close frame carrying `WebSocketCloseCode`, tunnels by closing both sockets. Without `DeadlineMs`, each WebSocket closes at its endpoint's `Affinity.DrainTimeoutMs` after the drain start |
| `WebSocketCloseCode` | integer | No | 1001 | Close code for intercepted connections. Clamped to 1000 to 4999; a code a close frame cannot carry (1004 to 1006, 1012 to 2999) is a `400` |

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
| `LoadBalancingMode` | string | No | `"RoundRobin"` | One of `"RoundRobin"`, `"Random"`, `"LeastConnections"`, `"PowerOfTwoChoices"`, `"Weighted"`, `"LatencyBased"`, `"Hash"` (7.4.0), `"FirstAvailable"` (7.4.0). See [LOAD_BALANCING.md](LOAD_BALANCING.md) |
| `LoadBalancingKey` | object | No | `ClientIp`, `RoundRobin` fallback | 7.4.0. The key for `Hash`: `KeySource` (any key source but `Global`, including `Path`), `KeyName`, and `Fallback` (the mode for requests without the key; not `Hash`). See [POLICIES.md, LoadBalancingKey](POLICIES.md#loadbalancingkey) |
| `StickySessionEnabled` | boolean | No | false | Pin clients to an origin via consistent hashing |
| `StickySessionHeader` | string | No | null | Header whose value is the affinity key; null uses client IP. Ignored when `Affinity.KeySource` is set |
| `MaxRetries` | integer | No | 0 | Additional origins to try on failure, idempotent methods only (0 disables; max 10) |
| `RetryOn5xx` | boolean | No | true | Treat an upstream 5xx as a retryable failure |
| `Listeners` | string[] | No | `[]` | IDs of the HTTP listeners (`Listeners.Http`) this endpoint serves; empty serves every HTTP listener. At most 64; letters, digits, `-`, `_`. An ID this instance does not run is accepted (another instance sharing the database may run it); an endpoint with none of its listeners here is inactive here |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the endpoint is defined in the answering instance's settings file (`PUT` and `DELETE` return `409 SettingsFileEndpoint`), else `Database`. Not stored; ignored on create and update (v7.0.0) |
| `BlockHttp10` | boolean | No | false | Block HTTP/1.0 requests |
| `PreserveHost` | boolean | No | false | Send the client's `Host` (or `:authority`) to the origin instead of the origin's host and port. A request header rule that sets `Host` wins; TLS origins keep their own name for SNI and certificate checks. See [POLICIES.md](POLICIES.md#origin-host-header-and-preservehost) (v7.0.0) |
| `PreservePathDotSegments` | boolean | No | false | Send the path to the origin as received or rewritten, with `.` and `..` segments and percent-encoding kept, and allow them in a decision's `RewritePath`. Only for origins that treat the path as an opaque key; routes and policies still see the path as received. See [POLICIES.md](POLICIES.md#dot-segments-in-paths-preservepathdotsegments) (v7.2.0) |
| `MaxRequestBodySize` | integer (int64) | No | 536870912 | Maximum request body size in bytes (512 MiB); `0` for no limit. Values past 2 GiB are accepted |
| `LogRequestFull` | boolean | No | false | Log full request details at Debug level (credential headers and the API-key query parameter are redacted) |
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
| `Hosts` | string[] | No | `[]` | Host names served (exact or `*.example.com`); empty means any host. At most 64 |
| `MatchConditions` | array | No | `[]` | Conditions every route requires (header, query, cookie; since v7.4.0 also method, path, host, client address). At most 64 |
| `Match` | object | No | null | Composable match expression (v7.4.0): `All`, `Any`, and `Not` groups over conditions, combined with `MatchConditions` by AND. At most 8 levels and 128 nodes; problems are rejected with `400` naming the node's path. See [POLICIES.md, Match](POLICIES.md#match) |
| `HeaderRules` | array | No | `[]` | Request and response header add/set/remove rules. At most 128 |
| `RateLimit` | object | No | disabled | Per-client rate limit: a token bucket per instance, or a sliding window shared across instances (`Scope`) |
| `Cors` | object | No | null | CORS policy; null inherits the global `Cors` setting |
| `Affinity` | object | No | legacy key, cookie disabled | Sticky key source, signed affinity cookie, and affinity learned from a response header |
| `Authentication` | object | No | disabled | Built-in API key, JWT, HTTP Basic, and forward authentication. At most 256 `ApiKey.Keys` and 256 `Basic.Users`; at most 64 entries in each JWT list and each `ForwardAuth` header list |
| `IpFilter` | object | No | disabled | IP allow or deny list. At most 256 `Cidrs` |
| `Maintenance` | object | No | disabled | Maintenance mode |
| `RetryPolicy` | object | No | v5 behavior | Retry status list (at most 64 `RetryOnStatusCodes`), backoff, budget, `Retry-After`, and (7.4.0) `WaitForOriginMs`/`WaitForOriginPollMs` to hold a request until an origin is available |
| `Timeouts` | object | No | all 0 | Connect, response-headers, and idle timeouts |
| `Compression` | object | No | disabled | Response compression (Brotli, gzip, deflate). At most 64 `ContentTypes` |
| `Cache` | object | No | disabled | Response caching: `Enabled` false, `MaxEntryBytes` 1048576, `DefaultTtlSeconds` 0, `VaryHeaders` `[]`, `CacheAuthenticated` false, `StaleRetentionSeconds` 3600, `CoalesceMisses` true, `StaleWhileRevalidateSeconds` 0, `StaleIfErrorSeconds` 0. See [CACHING.md](CACHING.md) |
| `PinningRules` | array | No | `[]` | Key-to-origin pinning rules. At most 64, each with at most 256 values |
| `History` | object | No | null | Request history controls (`Enabled`, `SampleRate` 0.0 to 1.0, `AlwaysRecordErrors`); null inherits the default, which records every request (v7.0.0) |
| `Hooks` | object | No | no hooks | Keys of the decision handler and WebSocket interceptor registered in code by an application that embeds Switchboard (each 1 to 64 letters, digits, `_`, `-`, `.`, or `:`), and their limits. A key with no registered handler answers `503`. `ResponseModeRules` (v7.2.0, at most 32 `{ "ContentType", "Mode" }` rules) choose the response transform mode for decisions that ask for `ByContentType`; an invalid rule is rejected with `400`. See [POLICIES.md, Hooks](POLICIES.md#hooks) (v7.1.0) |
| `Action` | string | No | `"Proxy"` | 7.4.0. `Proxy` sends requests to the endpoint's origins; `Respond` and `Redirect` answer them from the endpoint itself, after its policies and before the cache and origin selection. A `Respond` or `Redirect` endpoint must have no origin mappings (`400 InvalidEndpointAction` when it has, and when an origin is mapped to it). See [POLICIES.md, Action](POLICIES.md#action-respond-and-redirect) |
| `Respond` | object | No | null | 7.4.0. The answer for `Action` `Respond`: `StatusCode` (200-599, default 200), `ContentType` (default `text/plain; charset=utf-8`), `Body` (template, at most 256 KiB), `Headers` (name to value template, at most 32) |
| `Redirect` | object | No | null | 7.4.0. Required for `Action` `Redirect`: `StatusCode` (301, 302 default, 303, 307, 308), `Location` (template: absolute http(s) URL or a path starting with one `/`), `PreserveQuery` (default false) |
| `ResponseRules` | array | No | `[]` | 7.4.0. Ordered rules over the final origin response; the first match replaces it (`Respond`, `Redirect`, `Template`) or forwards the request once to another origin (`Forward`). At most 32. `Forward.Origin` must name an HTTP origin (`400 ResponseRuleOriginNotFound`). See [POLICIES.md, ResponseRules](POLICIES.md#responserules) |
| `OpenApiDocumentation` | object | No | `{ "Routes": {} }` | 7.4.1. Documentation of the endpoint's routes in the gateway OpenAPI document; see [OpenApiEndpointMetadata](#openapiendpointmetadata) |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |

The policy objects are summarized below with their defaults. Every field, range, and behavior is in
[POLICIES.md](POLICIES.md#endpoint-policies). Enum values are strings.

<!-- schema: ApiEndpointConfig -->
```json
{
  "Hosts": [],
  "MatchConditions": [
    { "Source": "Header", "Name": "x-api-version", "Operator": "Equals", "Value": "2", "IgnoreCase": false }
  ],
  "Match": {
    "Any": [
      { "Condition": { "Source": "Cookie", "Name": "beta", "Operator": "Present" } },
      { "Not": { "Condition": { "Source": "ClientIp", "Operator": "Cidr", "Value": "203.0.113.0/24" } } }
    ]
  },
  "HeaderRules": [
    { "Phase": "Request", "Action": "Set", "Name": "x-client-ip", "Value": "{client_ip}" }
  ],
  "RateLimit": { "Enabled": false, "PermitLimit": 100, "WindowSeconds": 60, "Burst": 0, "KeySource": "ClientIp", "KeyName": null, "IncludeHeaders": true,
                 "Scope": "Instance", "OnStoreFailure": "LocalFallback" },
  "Cors": null,
  "LoadBalancingKey": { "KeySource": "ClientIp", "KeyName": null, "Fallback": "RoundRobin" },
  "Affinity": {
    "KeySource": null,
    "KeyName": null,
    "Cookie": { "Enabled": false, "Name": "sb-affinity", "TtlSeconds": 0, "Path": "/", "Secure": false, "HttpOnly": true, "SameSite": "Lax" },
    "LearnFromResponseHeader": null,
    "LearnedTtlSeconds": 300,
    "DrainTimeoutMs": 30000,
    "LearnedOnStoreFailure": "Balance",
    "LearnedOnOriginUnavailable": "Forget",
    "LearnedRefreshIntervalSeconds": 0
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
                   "BudgetMinRetries": 3, "BudgetWindowSeconds": 10, "RespectRetryAfter": true, "MaxRetryAfterMs": 2000,
                   "WaitForOriginMs": 0, "WaitForOriginPollMs": 250 },
  "Timeouts": { "ConnectTimeoutMs": 0, "ResponseHeadersTimeoutMs": 0, "IdleTimeoutMs": 0 },
  "Compression": { "Enabled": false, "Encodings": [ "Brotli", "Gzip" ], "Level": "Fastest", "MinSizeBytes": 1024,
                   "ContentTypes": [ "text/*", "application/json", "application/*+json", "..." ], "CompressStreaming": true,
                   "DecompressRequests": false, "MaxDecompressedRequestBytes": 104857600 },
  "PinningRules": [
    { "Enabled": true, "Name": "acme", "KeySource": "Header", "KeyName": "x-tenant", "Values": [ "acme" ], "Origin": "eu-1", "Fallback": "Pool" }
  ],
  "History": null,
  "Hooks": { "DecisionHandler": null, "DecisionTimeoutMs": null, "DecisionBodyLimitBytes": 0, "DecisionBodyRoutes": {},
             "DecisionBodyBufferUnknownLength": false, "RequestBodyFilter": false, "RequestBodyFilterRoutes": {}, "WebSocketInterceptor": null, "WebSocketMaxMessageBytes": 1048576, "ResponseModeRules": [] },
  "Action": "Proxy",
  "Respond": null,
  "Redirect": null,
  "ResponseRules": [
    { "Name": "friendly-404", "Match": { "StatusCodes": "404", "Header": null, "Operator": "Present", "Value": null, "IgnoreCase": true },
      "Action": "Respond", "Respond": { "StatusCode": 404, "ContentType": "text/html; charset=utf-8", "Body": "<h1>Not found</h1>", "Headers": {} },
      "Redirect": null, "Template": null, "Forward": null }
  ]
}
```

| Object | Values |
|--------|--------|
| `MatchConditions[].Source` (and `Match` conditions) | `Header`, `Query`, `Cookie`, `Method`, `Path`, `Host`, `ClientIp` (the last four v7.4.0) |
| `MatchConditions[].Operator` (and `Match` conditions) | `Equals`, `NotEquals`, `Present`, `Absent`, `Prefix`, `Suffix`, `Contains`, `Regex`, `In`, `Cidr` (v7.4.0) |
| `Match` node | exactly one of `All` (array), `Any` (array), `Not` (object), `Condition` (a `MatchCondition`) |
| `HeaderRules[].Phase` / `.Action` | `Request`, `Response` / `Add`, `Set`, `Remove` |
| `KeySource` (rate limit, affinity, pinning) | `ClientIp`, `Header`, `Cookie`, `Query`, `RouteParameter`, `AuthIdentity`, `Global` (rate limit only) |
| `IpFilter.Mode` | `Allow`, `Deny` |
| `PinningRules[].Fallback` | `Pool`, `Reject` |
| `Affinity.LearnedOnStoreFailure` / `.LearnedOnOriginUnavailable` | `Balance`, `LocalFallback`, `Reject503` / `Forget`, `Keep` (v7.2.0; see [POLICIES.md](POLICIES.md#learned-affinity)) |
| `Cors` fields | `Enabled`, `AllowedOrigins`, `AllowedMethods`, `AllowedHeaders`, `ExposedHeaders`, `AllowCredentials`, `MaxAgeSeconds` |
| `Action` | `Proxy`, `Respond`, `Redirect` (v7.4.0) |
| `ResponseRules[].Action` | `Respond`, `Redirect`, `Template`, `Forward` (v7.4.0) |

**Example:**

<!-- schema: ApiEndpointConfig -->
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

### OpenApiEndpointMetadata

The `OpenApiDocumentation` of an endpoint (v7.4.1): what the gateway OpenAPI document (`OpenApi.Enable`) says about its
routes. It never changes how a request is handled. A change shows in the document within about
3 seconds, without a restart. Like every endpoint field, it is replaced by a `PUT`: send back what you read, or it is cleared.

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Routes` | object | `{}` | HTTP method (any case) to URL pattern to `OpenApiRouteDocumentation`. The pattern must equal the route's pattern exactly; an entry without a route is left out of the document (warning `OpenApiRouteNotFound`) |

**`OpenApiRouteDocumentation`**

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `OperationId` | string | null | Operation identifier; must be unique in the document |
| `Summary` | string | method and path | Short summary |
| `Description` | string | null | Longer description; CommonMark |
| `Tags` | array of string | the endpoint's name | Groups in Swagger UI |
| `Deprecated` | boolean | `false` | Marks the operation deprecated |
| `Parameters` | array | `[]` | `OpenApiParameterDocumentation` entries. Path parameters of the pattern are added when not listed |
| `RequestBody` | object | null | `OpenApiRequestBodyDocumentation` |
| `Responses` | object | generated | Status code (`200`, `4XX`, or `default`) to `OpenApiResponseDocumentation` |
| `Security` | array of string | `[]` | Names from `OpenApi.SecuritySchemes` |

**`OpenApiParameterDocumentation`**

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `Name` | string | null | Parameter name |
| `In` | string | `"query"` | `path`, `query`, `header`, or `cookie` |
| `Description` | string | null | Description |
| `Required` | boolean | `false` | Whether it is required |
| `Deprecated` | boolean | `false` | Whether it is deprecated |
| `SchemaType` | string | `"string"` | Type when `Schema` is null |
| `SchemaFormat` | string | null | Format when `Schema` is null, for example `int64` |
| `Schema` | object | null | Full JSON schema, written to the document as given |
| `Example` | any | null | Example value |

**`OpenApiRequestBodyDocumentation`** has `Description` (string), `Required` (boolean, default `false`), and `Content`.
**`OpenApiResponseDocumentation`** has `Description` (string) and `Content`. `Content` maps a media type such as
`application/json` to an **`OpenApiMediaTypeDocumentation`**:

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `SchemaType` | string | `"object"` | Type when `Schema` is null |
| `SchemaFormat` | string | null | Format when `Schema` is null |
| `Schema` | object | null | Full JSON schema, written to the document as given. Its keywords are not checked. `{ "$ref": "#/components/schemas/Name" }` refers to a schema in the `OpenApi.Schemas` setting (warning `OpenApiSchemaNotFound` when it is missing) |
| `Example` | any | null | Example value |

An object with the same property twice in a `Schema` is refused with `400`.

**Example:**

<!-- schema: OpenApiEndpointMetadata -->
```json
{
  "Routes": {
    "GET": {
      "/api/users/{id}": {
        "OperationId": "getUserById",
        "Summary": "Get a user by ID",
        "Tags": [ "Users" ],
        "Parameters": [
          { "Name": "id", "In": "path", "Required": true, "Schema": { "type": "integer", "format": "int64" } }
        ],
        "Responses": {
          "200": {
            "Description": "The user",
            "Content": { "application/json": { "Schema": { "$ref": "#/components/schemas/User" } } }
          },
          "404": { "Description": "No such user" }
        }
      }
    }
  }
}
```

---

### EndpointRoute

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Id` | integer | No | Auto-generated | Primary key |
| `EndpointIdentifier` | string | Yes | - | Parent endpoint identifier |
| `EndpointGUID` | string (GUID) | No | - | Parent endpoint GUID, filled in from the identifier |
| `HttpMethod` | string | Yes | `"GET"` | HTTP method |
| `UrlPattern` | string | Yes | `"/"` | URL pattern. `{name}` matches one segment; `{*name}` as the last segment is a catch-all matching zero or more remaining segments |
| `RequiresAuthentication` | boolean | No | false | Require authentication |
| `SortOrder` | integer | No | 0 | Matching priority (lower = first). Catch-all routes are always tried after routes without a catch-all |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the route belongs to an endpoint from the answering instance's settings file, else `Database`. `POST`, `PUT`, and `DELETE` return `409 SettingsFileRoute`. Not stored; ignored on create and update (v7.0.0) |

**HTTP Methods:** `GET`, `POST`, `PUT`, `DELETE`, `PATCH`, `HEAD`, `OPTIONS`

**Example:**

<!-- schema: EndpointRoute -->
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
| `EndpointGUID` | string (GUID) | No | - | Endpoint GUID, filled in from the identifier |
| `OriginIdentifier` | string | Yes | - | Origin server identifier |
| `OriginGUID` | string (GUID) | No | - | Origin server GUID, filled in from the identifier |
| `SortOrder` | integer | No | 0 | Ordering within the endpoint (lower = first) |
| `Weight` | integer | No | 100 | Relative routing weight for this origin within the endpoint; 0 drains it (min 0; max 10000) |
| `Priority` | integer | No | 0 | Priority tier; lower is preferred, higher tiers are backups (min 0; max 1000) |
| `CanaryHeader` | string | No | null | Request header that pins matching requests to this origin |
| `CanaryValue` | string | No | null | Required value of `CanaryHeader` for the match |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the mapping belongs to an endpoint from the answering instance's settings file, else `Database`. `POST` and `DELETE` return `409 SettingsFileMapping`. Not stored; ignored on create and update (v7.0.0) |

Weight, priority, and canary are per endpoint-origin mapping, so the same origin can play different
roles across endpoints (for example, a canary target for one endpoint and a full-weight backend for
another). See [LOAD_BALANCING.md](LOAD_BALANCING.md).

**Example:**

<!-- schema: EndpointOriginMapping -->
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
| `HttpMethod` | string | No | `"GET"` | HTTP method this rewrite applies to; send `""` to apply it to any method |
| `SourcePattern` | string | Yes | - | URL pattern to match; supports `{name}` and a final `{*name}` catch-all |
| `TargetPattern` | string | Yes | - | URL pattern to rewrite to; `{name}` or `{*name}` placeholders take values captured by the source |
| `SortOrder` | integer | No | 0 | Evaluation order within the endpoint (lower first; equal values keep creation order). Method-specific rules are checked before any-method rules, and rules without a catch-all before catch-all rules; among matching catch-alls the most specific wins regardless of `SortOrder` |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the rewrite belongs to an endpoint from the answering instance's settings file, else `Database`. `POST`, `PUT`, and `DELETE` return `409 SettingsFileRewrite`. Not stored; ignored on create and update (v7.0.0) |

**Example:**

<!-- schema: UrlRewrite -->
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
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the header is blocked by the answering instance's settings file, else `Database`. `DELETE` returns `409 SettingsFileBlockedHeader`. Not stored; ignored on create and update (v7.0.0) |

**Example:**

<!-- schema: BlockedHeader -->
```json
{
  "Id": 1,
  "HeaderName": "x-internal-token"
}
```

**Default Blocked Headers:** `alt-svc`, `connection`, `date`, `host`, `keep-alive`,
`proxy-authorization`, `proxy-connection`, `set-cookie`, `transfer-encoding`, `upgrade`, `via`,
`x-forwarded-for`, `x-request-id`

The built-in defaults count as settings-file headers. To unblock one, put a `BlockedHeaders` list without it in the file
and restart.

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
| `LastLoginUtc` | datetime | No | null | Last password sign-in (`POST /login`) |
| `HasPassword` | boolean | Read-only | false | The user has a password and can sign in with it |
| `MustChangePassword` | boolean | Read-only here | false | The user must change their password before a session can call other routes. Set through the [password routes](#user-passwords) |
| `PasswordChangedUtc` | datetime | Read-only | null | When the password was last set, reset, or changed |

The password hash is never returned and is ignored in request bodies.

**Example:**

<!-- schema: UserMaster -->
```json
{
  "GUID": "770e8400-e29b-41d4-a716-446655440002",
  "Username": "jsmith",
  "Email": "jsmith@example.com",
  "FirstName": "John",
  "LastName": "Smith",
  "Active": true,
  "IsAdmin": false,
  "CreatedUtc": "2026-07-15T10:00:00.0000000Z",
  "HasPassword": true,
  "MustChangePassword": false,
  "PasswordChangedUtc": "2026-07-15T10:05:00.0000000Z"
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
| `IsReadOnly` | boolean | No | false | The credential may only read: its writes are refused with `403` |
| `ExpiresUtc` | datetime | No | null | Expiration timestamp (null = never) |
| `ApiKeyEndpoints` | string[] | No | `[]` | Gateway endpoint identifiers (or `*`) this credential may call as an API key. Non-empty makes the credential gateway-only (rejected by the management API with `401`); empty means management API only. At most 256 entries |
| `CreatedUtc` | datetime | No | Current time | Creation timestamp |
| `ModifiedUtc` | datetime | No | null | Last modification timestamp |
| `LastUsedUtc` | datetime | No | null | Last usage timestamp |

> *`BearerToken` is auto-generated if not provided on creation.

**Example:**

<!-- schema: Credential -->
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
| `ListenerId` | string | ID of the HTTP listener that received the request; null for records written before v7 |
| `ClientIp` | string | Client IP address |
| `RequestBodySize` | long | Request body size in bytes |
| `RequestBody` | string | Request body (if captured) |
| `RequestHeaders` | string | Request headers as JSON. Credential headers (`Authorization`, `Proxy-Authorization`, `Cookie`, `X-Api-Key`, and the endpoint's API-key header) are stored as `[redacted]` |
| `StatusCode` | integer | Response status code |
| `ResponseBodySize` | long | Response body size in bytes |
| `ResponseBody` | string | Response body (if captured) |
| `ResponseHeaders` | string | Response headers as JSON. `Set-Cookie` and the other credential headers are stored as `[redacted]` |
| `DurationMs` | long | Total duration in milliseconds |
| `WasAuthenticated` | boolean | Request was authenticated |
| `ErrorMessage` | string | Error message if failed |
| `Success` | boolean | Request was successful (2xx/3xx) |
| `Tags` | object | Key/value pairs the embedding application's decision hook attached (at most 8), stored in the `request_history_tags` table and deleted with the record; `{}` when there are none (v7.1.0) |
| `Redactions` | array | The values [redaction rules](POLICIES.md#redaction) changed before the record was stored, as `HistoryRedactionMark` objects: `Target`, `Name` (the header or query parameter, else null), `Action`. Left out when no rule changed anything, and for records stored before v7.4.0; the built-in `[redacted]` credential headers are not listed (v7.4.0) |

**Example:**

<!-- schema: RequestHistory -->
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
  "ListenerId": "default",
  "ClientIp": "192.0.2.100",
  "RequestBodySize": 0,
  "StatusCode": 200,
  "ResponseBodySize": 1024,
  "DurationMs": 45,
  "WasAuthenticated": true,
  "Success": true,
  "Tags": { "tenant": "acme", "plan": "pro" }
}
```

### TcpEndpointConfig

| Field | Type | Required | Default | Description |
|-------|------|----------|---------|-------------|
| `Identifier` | string | Yes | | Unique identifier, 1 to 255 characters |
| `GUID` | string (GUID) | No | derived | Deterministic GUID of the identifier; read only |
| `Name` | string | No | null | Display name |
| `Listener` | string | Yes | | `Id` of a `Listeners.Tcp` entry; at most one TCP endpoint per listener |
| `OriginServers` | string[] | Yes | | 1 to 64 identifiers of origins with `Type` `Tcp`, in order; an origin expanded from DNS stands for its instances |
| `LoadBalancing` | string | No | `"RoundRobin"` | `RoundRobin`, `Random`, `LeastConnections` (fewest open TCP connections), `FirstAvailable` (list order; 7.4.0), or `Hash` (rendezvous hash of the client address; 7.4.0) |
| `ConnectTimeoutMs` | integer | No | 5000 | Time to connect to one origin before failing over to the next (100 to 300000) |
| `IdleTimeoutMs` | integer | No | 0 | Close a connection after this long with no bytes either way; 0 disables (up to 86400000) |
| `MaxConnectionLifetimeMs` | integer (int64) | No | 0 | Close a connection this long after it opened; 0 disables (up to 604800000) |
| `DrainTimeoutMs` | integer | No | 30000 | How long open connections continue after the endpoint is changed or deleted, an origin drains, or the listener stops (0 to 3600000; at shutdown at most `Shutdown.DrainTimeoutMs`) |
| `IpFilter` | object | No | disabled | `Enabled`, `Mode` (`Allow` or `Deny`), `Cidrs`; checked before an origin is chosen, and a denied client is closed |
| `ProxyProtocol` | string | No | `"None"` | `V2` sends the PROXY protocol v2 binary header, with TLV `0xE0` carrying the listener `Id` in UTF-8, before the first byte; `None` sends nothing |
| `Handler` | string | No | null | Key of a TCP session handler the embedding application registers in `Callbacks.TcpSessionHandlers` (1 to 64 letters, digits, `_`, `-`, `.`, or `:`, case-sensitive; the same rule as the HTTP hook keys in `Hooks`). When set, the handler runs each connection instead of the plain relay and dials origins itself; an unregistered key closes each connection at accept (`HandlerError`) and `/config/validate` warns `HookHandlerNotRegistered`. Null relays bytes as before. See [EMBEDDING.md](EMBEDDING.md#tcp-session-handlers) (v7.1.0) |
| `History` | object | No | null | Connection volume (`Enabled`, `SampleRate`, `AlwaysRecordErrors`; see [POLICIES.md](POLICIES.md#history)) for the open and close log lines and the [TCP session](#tcp-sessions) row, decided once per connection; `AlwaysRecordErrors` keeps every connection whose outcome is not `Clean` (resets, timeouts, dial failures, rejections, drains). Null inherits `Listeners.Tcp[].History`, else every connection is recorded. Rows are stored only while `TcpSessionHistory.Enable` is true |
| `CreatedUtc` | datetime | No | now | Creation time; read only |
| `ModifiedUtc` | datetime | No | null | Last update; read only |
| `Source` | string | No | `"Database"` | Read-only. `SettingsFile` when the TCP endpoint is defined in the answering instance's settings file, else `Database`. `PUT` and `DELETE` return `409 SettingsFileTcpEndpoint`. Not stored; ignored on create and update (v7.0.0) |

### TcpEndpointStatus

| Field | Type | Description |
|-------|------|-------------|
| `Identifier` | string | Endpoint identifier |
| `GUID` | string (GUID) | Deterministic GUID |
| `Name` | string | Display name (may be null) |
| `Listener` | string | Listener the endpoint serves |
| `ListenerActive` | boolean | True when this instance runs that TCP listener |
| `ActiveConnections` | integer | Open connections on this instance |
| `DrainingConnections` | integer | Open connections that are draining |

### ListenerInfo

| Field | Type | Description |
|-------|------|-------------|
| `Id` | string | Listener ID from the settings file |
| `Type` | string | `Http` or `Tcp` |
| `Address` | string | `Hostname` of an HTTP listener (`*` for every address), `IpAddress` of a TCP listener |
| `Port` | integer | Port |
| `Tls` | boolean | HTTP listener with `Ssl.Enable`; always false for TCP |
| `Bound` | boolean | Accepting connections now. False when the listener failed to bind, is shutting down, or (TCP) has no running host. A listener renamed since startup reports the running listener it was renamed from |
| `RenamedFrom` | string | The ID the running listener is bound under when the listener was renamed since startup, or null. Restart to apply the new name everywhere; `GET /listeners/{id}` also finds the listener by this ID until then |
| `KeepAlive` | boolean | HTTP: `IO.EnableKeepAlive` (client connections stay open between requests). TCP: `KeepAlive` (TCP keepalive probes on client connections) |
| `EndpointCount` | integer | Endpoints served: HTTP endpoints whose `Listeners` names it (or its `RenamedFrom`) or is empty; for TCP, as reported by its host |
| `Endpoints` | string[] | Identifiers of the HTTP endpoints served, in configuration order, at most 100; never null |
| `InFlight` | integer | HTTP requests being handled, or open TCP connections |
| `History` | object | The listener's request history default, or null (HTTP only) |
| `AcceptProxyProtocol` | string | TCP only: `None`, `V2`, or `V2Optional`, as configured (a saved change applies at the next restart); null for HTTP |
| `Source` | string | Always `SettingsFile` |

### ListenerReferences

| Field | Type | Description |
|-------|------|-------------|
| `ListenerId` | string | The listener's configured ID |
| `Endpoints` | string[] | Database HTTP endpoints whose `Listeners` names it, in identifier order; a rename updates them |
| `TcpEndpoints` | string[] | Database TCP endpoints whose `Listener` is it; a rename updates them |
| `SettingsFileEndpoints` | string[] | Settings-file HTTP endpoints that name it; a rename updates them in the settings file in the same save |
| `SettingsFileTcpEndpoints` | string[] | Settings-file TCP endpoints that name it; a rename updates them in the settings file in the same save |
| `RenameConflicts` | string[] | Why a rename would be `409`, each `Code: message` (`ListenerRenameTcpEndpointConflict` when `?to=` is given; `ListenerRenameSettingsFileReference` without a settings file on disk); empty when the rename can be saved |

### InstanceStatus

| Field | Type | Description |
|-------|------|-------------|
| `State` | string | `Starting`, `Ready`, `Drained`, or `ShuttingDown` |
| `Ready` | boolean | `/_sb/ready` answers `200` |
| `Drained` | boolean | Drained through `POST /instance/drain` (and not since undrained) |
| `ChangedUtc` | datetime | When the state last changed |

---

## Examples

### Complete Workflow: Set Up a New API

Request bodies use PascalCase.

#### 1. Create an Origin Server

```bash
curl -X POST http://localhost:9000/_sb/v1.0/origins \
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
curl -X POST http://localhost:9000/_sb/v1.0/endpoints \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "Identifier": "my-api",
    "Name": "My API",
    "LoadBalancingMode": "RoundRobin"
  }'
```

The endpoint's `GUID` is derived from its `Identifier`. Routes, mappings, and rewrites name the endpoint (and origin) by identifier; the server fills in `EndpointGUID` and `OriginGUID`.

#### 3. Create Routes

```bash
curl -X POST http://localhost:9000/_sb/v1.0/routes \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "HttpMethod": "GET",
    "UrlPattern": "/api/users/{id}",
    "RequiresAuthentication": false
  }'

# A catch-all route: everything under /api/files is sent to this endpoint
curl -X POST http://localhost:9000/_sb/v1.0/routes \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "HttpMethod": "GET",
    "UrlPattern": "/api/files/{*path}",
    "RequiresAuthentication": false
  }'
```

#### 4. Map Endpoint to Origin

```bash
curl -X POST http://localhost:9000/_sb/v1.0/mappings \
  -H "Authorization: Bearer sbadmin" \
  -H "Content-Type: application/json" \
  -d '{
    "EndpointIdentifier": "my-api",
    "OriginIdentifier": "my-backend"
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

// Prometheus text, the same as GET /metrics (v7.4.0; null unless Telemetry.Metrics.Prometheus.Enable)
string metrics = daemon.GetPrometheusMetrics();
```
