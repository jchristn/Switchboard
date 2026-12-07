# Upgrading from v6 to v7

v7 separates the management API from gateway traffic and lets one Switchboard serve several listeners. This
guide covers the settings file changes for a single-port v6 setup. The database schema is upgraded at startup
(a `listeners` column is added to `api_endpoints`); nothing else needs to be done to the database.

## What changed

| v6 | v7 |
|---|---|
| One web server (`Webserver`) carries gateway traffic and the management API | Gateway traffic is served on `Listeners.Http` (one web server per entry); the management API has its own listener (`Management.Hostname`, `Management.Port`, `Management.Ssl`) |
| Management API, `/openapi.json`, and `/swagger` on the gateway port | Served on the management listener only. On a gateway port those paths are routed like any other path |
| Dashboard connects to port 8000 | Dashboard connects to the management port (default 9000) |
| `Acme` switches TLS on for `Webserver` | The ACME certificate is served on each listener with `Ssl.Enable` true and no `PfxCertificateFile` |
| Every endpoint answers on the one port | An endpoint serves the listeners in its `Listeners` list; an empty list (the default) serves every HTTP listener |
| Database changes made elsewhere are picked up only with `Management.Enable` true | The 3-second database poll always runs |

## Startup errors

v7 refuses to start, with a message naming the setting and this guide, when:

- **`HttpListenersRequired`**: endpoints exist but `Listeners.Http` is empty. A v6 settings file has no
  `Listeners`, so it hits this until you add one (see below).
- **`ManagementPortConflict`**: `Management.Port` equals a listener port. A v6 `Webserver.Port` becomes the
  management port, so moving the gateway to a listener on the same port needs the management port changed too.
- **`ListenerIdRequired`, `ListenerIdInvalid`, `ListenerIdDuplicate`, `ListenerPortInvalid`,
  `ListenerAddressConflict`, `ManagementPortInvalid`**: a listener or the management listener is not valid.

## Before and after

A typical v6 single-port setup: the gateway and the management API both on port 8000.

**v6 `sb.json`**

```json
{
  "Webserver": {
    "Hostname": "*",
    "Port": 8000,
    "Ssl": { "Enable": false }
  },
  "Management": {
    "Enable": true,
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "sbadmin"
  },
  "Endpoints": [ { "Identifier": "api", "...": "..." } ],
  "Origins": [ { "Identifier": "backend", "...": "..." } ]
}
```

**v7 `sb.json`**: the gateway stays on port 8000; the management API moves to port 9000.

```json
{
  "Listeners": {
    "Http": [
      { "Id": "default", "Hostname": "*", "Port": 8000, "Ssl": { "Enable": false } }
    ]
  },
  "Management": {
    "Enable": true,
    "Hostname": "*",
    "Port": 9000,
    "Ssl": { "Enable": false },
    "BasePath": "/_sb/v1.0/",
    "AdminToken": "sbadmin"
  },
  "Endpoints": [ { "Identifier": "api", "...": "..." } ],
  "Origins": [ { "Identifier": "backend", "...": "..." } ]
}
```

Steps:

1. Move the `Webserver` object into `Listeners.Http` as one entry and give it an `Id` (letters, digits, `-`,
   `_`, up to 64 characters). Every Watson setting it had (`Ssl`, `Protocols`, `IO`, `AccessControl`, ...)
   stays on that entry.
2. Add `Management.Hostname`, `Management.Port`, and, for HTTPS, `Management.Ssl`. The port must differ from
   every listener port.
3. Remove `Webserver`. If you keep it, it sets the management listener's `Hostname`, `Port`, and `Ssl` (for each
   of them `Management` does not set) and Switchboard logs a deprecation warning. Keeping only `Webserver`
   therefore moves the management API to the old port, and the gateway needs a listener on another port.
4. Point the dashboard, scripts, and monitoring that call the management API (`/_sb/v1.0/...`), `/openapi.json`,
   or `/swagger` at the management port.
5. With `Acme` on, set `"Ssl": { "Enable": true }` on each listener that should serve the certificate.
6. Docker: publish the management port too (`-p 9000:9000`). The image's health check probes the management
   listener's `/_sb/health` on 127.0.0.1; `/_sb/health` answers on every listener.

## Binding endpoints to listeners (optional)

With several listeners, `Listeners` on an endpoint limits it to the named listeners:

```json
"Listeners": {
  "Http": [
    { "Id": "rest", "Hostname": "*", "Port": 8000 },
    { "Id": "s3", "Hostname": "*", "Port": 8001 }
  ]
},
"Endpoints": [
  { "Identifier": "rest-api", "Listeners": [ "rest" ], "...": "..." },
  { "Identifier": "s3-api", "Listeners": [ "s3" ], "...": "..." },
  { "Identifier": "shared", "Listeners": [], "...": "..." }
]
```

Route matching only considers the endpoints bound to the listener the request arrived on, so the same path can
go to different origins on different ports. An endpoint that names only listeners this instance does not run
is inactive on it (another instance sharing the database may run them); `POST /config/validate` warns with
`EndpointListenersNotFound`.

## Management API clients

- The settings document (`GET /settings`) has `Listeners` and the management bind settings; `Webserver` is
  null unless the settings file has one. `PUT /settings` replaces `Listeners` and `Webserver` only when the body
  includes them, and validates them (`400`). All of them need a restart.
- `ApiEndpointConfig` has `Listeners` (string array).
- Gateway responses on the old management paths now come from your origins (or `400` when no endpoint matches).
