# Upgrading from v6 to v7

v7 splits Switchboard's one web server in two. Proxied traffic now arrives on listeners you declare in a
`Listeners` section, and the management API, the dashboard's backend, OpenAPI, and Swagger UI answer on a port
of their own (9000 by default). Almost every v6 installation needs a settings file change before v7 will start,
and every script or dashboard that talks to the management API needs a new port.

v7.0.0 was released on 2026-12-08, and v7.5.0 is the current version; upgrade straight to v7.5.0, and read
the sections for v7.0.1 to v7.5.0 in [MIGRATION.md](MIGRATION.md) for what changed since.
This guide includes the TCP proxy (its settings are under [TCP proxy](#tcp-proxy)). The upgrade steps were checked against real v6.0.1 Docker
installations, on SQLite and on PostgreSQL, upgraded to a v7 image.

If you only read one section, read [Breaking changes](#breaking-changes) and then follow
[Upgrade steps](#upgrade-steps). The database needs nothing from you but a backup: v7 adds columns, indexes, and
tables at startup, and v6.0.1 can still open the database afterwards (see
[Rolling back to v6.0.1](#rolling-back-to-v601)).

## Contents

- [What changed at a glance](#what-changed-at-a-glance)
- [Breaking changes](#breaking-changes)
- [Startup errors and warnings](#startup-errors-and-warnings)
- [Before and after: single port](#before-and-after-single-port)
- [Before and after: TLS with ACME](#before-and-after-tls-with-acme)
- [Upgrade steps](#upgrade-steps)
- [Rolling back to v6.0.1](#rolling-back-to-v601)
- [Binding endpoints to listeners](#binding-endpoints-to-listeners)
- [New settings reference](#new-settings-reference)
- [Management API clients](#management-api-clients)

## What changed at a glance

| v6 | v7 |
|---|---|
| One web server (`Webserver`) carries gateway traffic and the management API | Gateway traffic is served on `Listeners.Http`, one web server per entry. The management API has its own listener (`Management.Hostname`, `Management.Port`, `Management.Ssl`) |
| Management API, `/openapi.json`, and `/swagger` on the gateway port | Served on the management listener only. On a gateway port those paths are routed like any other path |
| Dashboard connects to port 8000 | Dashboard connects to the management port (default 9000) |
| `Acme` switches TLS on for `Webserver` | The ACME certificate is served on each listener with `Ssl.Enable` true and no `PfxCertificateFile` |
| A request header rule that sets `Host` is ignored | It applies, and wins over `PreserveHost` |
| Every endpoint answers on the one port | An endpoint serves the listeners in its `Listeners` list; an empty list (the default) serves every HTTP listener |
| Database changes made elsewhere are picked up only with `Management.Enable` true | The 3-second database poll always runs |
| `PUT`/`DELETE` on a settings-file endpoint is stored and has no effect | Refused with `409 SettingsFileEndpoint`; endpoints report `Source` |
| Changes to settings-file origins, TCP endpoints, and blocked headers, and to the routes, mappings, and rewrites of settings-file endpoints, are stored and have no effect | Refused with `409` and a code per resource (`SettingsFileOrigin`, ...); each reports `Source` |
| `/_sb/health` is the only health path | `/_sb/health` is liveness; `/_sb/ready` is readiness (`503` while starting, drained, or shutting down) |
| Every response carries `Connection: close` | Listeners keep client connections alive (`IO.EnableKeepAlive` defaults to true on every HTTP listener and on the management listener); `false` restores v6 |
| SIGTERM stops the listeners at once | SIGTERM drains: readiness turns `503`, listeners keep serving for `Shutdown.ReadinessGraceMs`, stop accepting, then requests in flight get up to `Shutdown.DrainTimeoutMs` |
| Docker image exposes 8000 and checks health every 10 s | The image exposes 8000 and 9000 and checks the management listener's liveness every 5 s |
| No Layer 4 proxying | `Listeners.Tcp` listeners relay raw TCP to origins of `Type` `Tcp` through TCP endpoints (`TcpEndpoints`, `/tcp-endpoints`) |
| Nine Grafana dashboards in one `Switchboard` folder | Fifteen dashboards in four folders by protocol (`Switchboard`, `Switchboard / HTTP`, `Switchboard / TCP`, `Switchboard / Shared`); the v6 UIDs still open their dashboards |
| Request history is the only built-in traffic record | Traffic analytics ([ANALYTICS.md](ANALYTICS.md)) is on by default: per-minute rollups of every request and TCP connection in four tiers, slow requests, TCP session history, and management API history, in new tables of the same database. `Analytics.Enable` false turns recording off |

## Breaking changes

Each change below says what breaks, how you will notice, and what to do about it. The first two are the ones
nearly everyone hits. Log lines are wrapped here; Switchboard writes each on one line.

### Gateway traffic moved from `Webserver` to `Listeners`

**What breaks.** In v6 the `Webserver` section was the port your clients called. v7 never proxies on it. Proxied
traffic is served only by entries in `Listeners.Http`, and a v6 settings file has none.

**How you notice.** If any endpoint exists, in `sb.json` or in the database, Switchboard refuses to start. The
log shows the `Webserver` deprecation warning (see
[`Webserver` is deprecated](#webserver-is-deprecated-and-now-configures-the-management-listener)), then an alert,
and the process prints the same text after `Switchboard could not start:` and exits with code 1:

```
[SwitchboardDaemon] Invalid listener configuration: HttpListenersRequired: 3 endpoint(s) are configured but
Listeners.Http is empty, so no port would serve them. In v7 the Webserver section no longer carries gateway
traffic: add an entry to Listeners.Http (for example { "Id": "default", "Hostname": "*", "Port": 8000 }).
See docs/V6_TO_V7_MIGRATION.md.
```

Under Docker with `restart: unless-stopped`, the container restarts in a loop with this message in its logs
(`docker ps` shows `Restarting (1)`). The database schema has already been upgraded by then; see
[Upgrade steps](#upgrade-steps), step 1.

There is a quieter version of the same problem. A v6 Docker installation whose endpoints were all created in the
dashboard, and which has none at the moment, starts normally: the `Webserver` section becomes the management
listener on port 8000 and no gateway port is open. The first endpoint you add works nowhere, and the next
restart fails with the error above.

**Fix.** Move the `Webserver` object into `Listeners.Http` as one entry with an `Id`. Every Watson setting it had
(`Ssl`, `Protocols`, `IO`, `AccessControl`, `AltSvc`, and the rest) stays on that entry. See
[Before and after: single port](#before-and-after-single-port).

### The management API has its own port

**What breaks.** The management API (`/_sb/v1.0/...`), the management OpenAPI document and Swagger UI, and the
gateway's own OpenAPI document and Swagger UI (`/openapi.json`, `/swagger`) are served only on the management
listener: `Management.Hostname` (default `*`), `Management.Port` (default 9000), and `Management.Ssl` (default
off). Anything that called them on the gateway port stops working: the dashboard, scripts, Postman
environments, monitoring, and CI jobs.

**How you notice.** A call to `http://host:8000/_sb/v1.0/...` no longer reaches the management API. With no
endpoint that matches the path, the gateway answers `404 NotFound` with the description `The management API is
served on port 9000, not on this gateway port.` (naming your `Management.Port`); `/openapi.json` and `/swagger`
get the same answer. If you have a catch-all endpoint, the request goes to your origin instead, and the origin's
answer comes back.

**Fix.** Point those clients at the management port, for example `http://host:9000/_sb/v1.0/`. Open the port in
firewalls and security groups for administrators only; the gateway port no longer needs to be reachable by
anyone who manages Switchboard. If you want the management API reachable only from the host, set
`Management.Hostname` to `127.0.0.1`.

The port must differ from every listener port. If it does not, startup fails with `ManagementPortConflict`
(see [Startup errors and warnings](#startup-errors-and-warnings)).

`Management.Enable` false now means no management listener at all, and with it no gateway OpenAPI document
either. Switchboard logs `OpenApi.Enable is set, but the gateway OpenAPI document is served on the management
listener only, and Management.Enable is false` when `OpenApi.Enable` is on.

### Management paths are free on gateway ports

**What breaks.** Nothing you configured, unless you relied on the gateway port answering `/_sb/v1.0/`,
`/openapi.json`, or `/swagger`. In v6 those paths were reserved and never reached an origin. In v7 a gateway
listener routes them like any other path, so a catch-all endpoint now proxies them to your origin.

**How you notice.** Requests to those paths on port 8000 return your origin's response, or, when no endpoint
matches, `404` with a description naming the management port (when `Management.Enable` is false, the usual `400`
for an unmatched path).

**Fix.** Usually none. If an origin should not see those paths, give them an endpoint of their own: an exact
route such as `GET /swagger` takes precedence over a catch-all, and with `Maintenance` enabled it answers without
reaching any origin. Two paths are still answered by Switchboard itself on every listener and never proxied: `/_sb/health` (liveness) and `/_sb/ready` (readiness).

### `Webserver` is deprecated and now configures the management listener

**What breaks.** A `Webserver` section that stays in the file is read as the management listener's bind settings.
Its `Hostname`, `Port`, and `Ssl` fill whichever of `Management.Hostname`, `Management.Port`, and
`Management.Ssl` the file does not set, and its other Watson settings (protocols, IO, headers) apply to the
management listener too. So leaving `Webserver` at port 8000 and adding a listener on 8000 fails with
`ManagementPortConflict`, and leaving it alone without a listener moves the management API to 8000 and leaves
no gateway port.

**How you notice.** One warning at startup:

```
[SwitchboardDaemon] the Webserver section is deprecated: in v7 it only sets the management listener's address,
port, and TLS (use Management.Hostname, Management.Port, and Management.Ssl instead), and gateway traffic is
served by Listeners.Http; see docs/V6_TO_V7_MIGRATION.md
```

When both sections set different ports, the warning ends with
`. Both Management.Port (9000) and Webserver.Port (8000) are set; Management.Port is used`.

`GET /settings` returns `Webserver` as `null` unless the file has one, so tools that read
`Webserver.Port` from the settings document get nothing.

**Fix.** Remove `Webserver` once its contents are in `Listeners.Http` and `Management`.

### ACME no longer turns TLS on by itself

**What breaks.** In v6, `Acme.Enable` switched `Webserver.Ssl.Enable` on and ignored any `PfxCertificateFile`.
In v7 the certificate goes only to HTTP listeners that have `Ssl.Enable` true and no `PfxCertificateFile`, and to
the management listener on the same terms. A listener with its own `PfxCertificateFile` keeps it. The demo file
`Docker/sb.acme.json` had `"Ssl": { "Enable": false }` under `Webserver` and still served HTTPS in v6; copied
into a listener unchanged, it serves plain HTTP in v7.

**How you notice.** The port that used to serve HTTPS answers plain HTTP, clients fail the TLS handshake, and
the log says:

```
[AcmeCertificateService] no listener serves the certificate: set Ssl.Enable on a Listeners.Http entry
(without a PfxCertificateFile) to serve it
```

The certificate is still ordered and renewed; it is just not served anywhere.

**Fix.** Set `"Ssl": { "Enable": true }` on every listener that should serve the certificate. HTTP-01
challenges are answered on every plain-HTTP listener before routing, and the separate challenge listener on
`Acme.HttpChallengePort` starts only when no plain-HTTP listener already uses that port. With
`HttpsRedirectPort` at 0, redirects from the challenge listener go to the first TLS gateway listener's port. See
[Before and after: TLS with ACME](#before-and-after-tls-with-acme).

### A request header rule that sets `Host` now applies

v6 ignored a request `HeaderRules` rule that set or added `Host`, because `host` is in the default
`BlockedHeaders`. v7 applies it, so an endpoint that carried such a rule (perhaps copied from another proxy's
configuration) now sends that `Host` to its origin. You notice it when origins that route on `Host`, such as
virtual hosts, S3-style buckets, or a Kubernetes ingress, start answering `404` or serving the wrong site.

Delete the rule if it was never meant to work, or leave it if you wanted it all along. The `Host` sent to an
origin is now the first of: the last request rule that sets `Host`, the client's `Host` when the endpoint's new
`PreserveHost` is on, the origin's `Connection.Tls.ServerName`, then the origin's `Hostname:Port`. TLS origins
keep their own name for SNI and certificate checks. Details and limits are in
[POLICIES.md](POLICIES.md#origin-host-header-and-preservehost).

### Settings-file endpoints cannot be changed through the API

An endpoint defined in the settings file keeps its file definition while the instance runs. In v6 the management
API and the dashboard still accepted changes to it: they were stored in the database and silently had no effect
(and a deleted endpoint came back at the next start). v7 refuses them. `PUT` and `DELETE` on such an endpoint
return `409`:

```json
{
  "Error": "SettingsFileEndpoint",
  "Message": "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API.",
  "StatusCode": 409
}
```

A script that edits or deletes these endpoints through the API now fails where it used to appear to succeed.
Change the endpoint in the settings file and restart. At every start, the stored copy of each resource the
settings file defines is refreshed from the file: changed fields are updated and the routes, origin mappings, and
rewrites replaced, while the GUID, the created time, and an origin's drain state are kept. The API and the
dashboard therefore show what the instance runs (in v6 the stored copy kept the values of the first import, and
only wiping the database corrected it). To manage an endpoint through the API instead, remove it from the file
and restart: it stays in the database as an ordinary endpoint that the API can change or delete, and a warning
names it. Instances that share a database with different settings files each run their own file; the stored copy
is the last starter's, and that instance logs a warning naming the fields that differed. `ApiEndpointConfig.Source` (`SettingsFile` or `Database`) tells the two apart, and the
dashboard marks such endpoints with a **Config** pill and opens them read-only.

The other resources from the settings file follow the same rule, each with its own code and the same message
naming the resource ("The specified origin is hard-coded in the system's configuration file and cannot be edited
via the API."):

- origins: `PUT` and `DELETE` return `409 SettingsFileOrigin` (drain and undrain still work);
- TCP endpoints: `PUT` and `DELETE` return `409 SettingsFileTcpEndpoint`;
- blocked headers: `DELETE` returns `409 SettingsFileBlockedHeader`;
- routes, origin mappings, and URL rewrites of a settings-file endpoint: creating, updating, deleting, or moving
  one onto such an endpoint returns `409 SettingsFileRoute`, `SettingsFileMapping`, or `SettingsFileRewrite`.

Each of these models has the read-only `Source`, and the dashboard shows them read-only with the same pill.

### Dashboard: server URL and the Settings page

The dashboard talks only to the management API, so it needs the management port. Its default server URL is now
port 9000 on the host you opened the dashboard from (`http://localhost:9000` for a dashboard on localhost,
`http://myhost:9000` for one at `http://myhost:3000`).

Upgrade the dashboard image (`switchboard-ui`) together with the server. After the upgrade, reload the dashboard
page once in each browser that used the v6 dashboard (F5, or Cmd+R on macOS). The v6 image served its page with
no caching headers, so a browser may keep running the cached v6 dashboard for hours or days when you open it from
a bookmark or a new tab: it shows the old sign-in form with `http://localhost:8000`, no notice, and fails with
**Can't reach the server**. A reload fetches the v7 page. The v7 image tells browsers to check for a new page on
every load, so later upgrades need no reload.

A browser that used a v6 dashboard remembers the old server URL. The first time the v7 dashboard loads, it
changes a remembered URL on port 8000 to the same host on port 9000 (`http://localhost:8000` becomes
`http://localhost:9000`) and shows a notice on the sign-in form saying the management API moved to port 9000;
click **Dismiss** to hide it. This happens once per browser: if you set the URL back to port 8000 afterwards, it
is left alone. A remembered URL on any other port is not changed. If your management listener does not use port
9000, change the server URL on the sign-in screen.

If sign-in still fails with **Can't reach the server**, the URL most likely points at a gateway listener, which
does not serve the management API and sends no CORS headers for it, so the browser reports a network or CORS
error. The message says so: the dashboard connects to the management listener (port 9000 by default), not a
gateway listener.

On the Settings page, the v6
Webserver section (with the HTTP/2, HTTP/3, and h2c switches) is gone. A Management listener section replaces it,
and the Gateway listeners section is a form: add, change, and remove HTTP and TCP listeners. Changing a listener's
ID renames it in the endpoints and TCP endpoints that name it. `PUT /settings` makes the same changes (`Listeners`,
and `ListenerRenames` for a rename; see [REST_API.md](REST_API.md#renaming-a-listener)). Listener changes are
saved to the settings file and take effect after a restart; a renamed listener also answers to its new ID as soon
as you save. Listener options the form does not show, such as protocols, keep their values; change them in
`sb.json` or through `PUT /settings`.

### Docker: ports and health checks

The image exposes 8000 and 9000. A `docker run` command or compose file that publishes only 8000 leaves the
management API unreachable from outside the container: the dashboard cannot connect, and
`curl http://localhost:9000/_sb/health` from the host is refused. Publish the management port as well
(`-p 9000:9000`, or `- "9000:9000"` under `ports`).

The image's
health check reads the liveness URL that Switchboard writes at startup (the management listener, or the first
gateway listener when management is off), probes it on `127.0.0.1`, and now runs every 5 seconds with 2 retries.
A compose file that copies the v6 health check still works, because `/_sb/health` answers on every listener, but
the repository's compose files now fall back to `http://127.0.0.1:9000/_sb/health`.

SIGTERM now drains (see the next section). Docker's default stop timeout is 10 seconds, the same as the default
`Shutdown.DrainTimeoutMs`, so set `stop_grace_period` above `ReadinessGraceMs` plus `DrainTimeoutMs` if you raise
either.

### Grafana dashboards moved into folders

The provisioned dashboards in `Docker/telemetry/grafana/dashboards/switchboard/` are now in four subdirectories,
one per Grafana folder: `overview/` (`Switchboard`), `http/` (`Switchboard / HTTP`), `tcp/`
(`Switchboard / TCP`), and `shared/` (`Switchboard / Shared`), with one provider per folder in
`Docker/telemetry/grafana/provisioning/dashboards/dashboards.yaml`. The compose files mount the whole
`dashboards` directory, so they need no change; a setup that mounts single dashboard files or copies the old
`dashboards.yaml` needs the new paths and providers.

Links and bookmarks keep working: every dashboard that moved whole kept its UID (`sb-traffic`, `sb-gateway`,
`sb-origins`, `sb-origin`, `sb-resilience`, `sb-policies`, `sb-cache`, `sb-troubleshooting`), and the overview
kept `sb-overview`. Titles changed (for example `Switchboard / Traffic & Endpoints` is now
`10 HTTP traffic and endpoints`), the WebSockets row moved from the traffic dashboard to
`13 WebSockets, SSE, and gRPC` (`sb-http-streams`), and the TCP proxy row moved to the new TCP dashboards
(`sb-tcp-overview`, `sb-tcp-connections`, `sb-tcp-origins`). The README's [Grafana dashboards](../README.md#grafana-dashboards) section lists them all.

### Graceful shutdown and `Listeners.ShutdownTimeoutMs`

On SIGTERM, Ctrl+C, or `SwitchboardDaemon.StopAsync`, readiness answers `503`, listeners keep
serving for `Shutdown.ReadinessGraceMs` (default 0), stop accepting, and requests in flight get up to
`Shutdown.DrainTimeoutMs` (default 10000) to finish. With the defaults, shutdown can take up to 10 seconds
longer than in v6.

`Listeners.ShutdownTimeoutMs` existed only in early v7 builds and is deprecated. When it is set and
`Shutdown.DrainTimeoutMs` is not, it becomes the drain timeout, with the warning
`[SwitchboardDaemon] Listeners.ShutdownTimeoutMs is deprecated; use Shutdown.DrainTimeoutMs`. When both are set,
the warning adds `. Both are set; Shutdown.DrainTimeoutMs (N) is used`. Move the value to
`Shutdown.DrainTimeoutMs` and delete the old setting.

### Keep-alive is on by default

In v6 every response carried `Connection: close`, because Watson's `IO.EnableKeepAlive` defaults to false and
Switchboard never set it. In v7 it defaults to true on every `Listeners.Http` entry and on the management
listener, so a client that pools connections sends request after request on one connection. On the benchmark
machine that gave about 2.7 times the throughput through the proxy, and it ends the ephemeral port exhaustion
(`Can't assign requested address`) that clients hit under sustained load.

What you may notice: responses say `Connection: keep-alive`, the number of new connections per second drops,
and clients, load balancers, and monitoring that counted on the server closing each connection see connections
stay open between requests (Watson closes an idle one after `Protocols.IdleTimeoutMs`, 120000 by default).

To go back to v6 behavior on a listener, set it explicitly:

```json
"Listeners": {
  "Http": [
    { "Id": "default", "Hostname": "*", "Port": 8000, "IO": { "EnableKeepAlive": false } }
  ]
}
```

A value you set is kept, and an `IO` section that leaves `EnableKeepAlive` out still gets `true`. The setting is
per listener, so one listener can keep v6 behavior while another keeps connections alive. The management
listener has no `IO` setting of its own; a deprecated `Webserver` section that is still present supplies it as
written (Watson's `false` when absent).

Draining and shutdown close keep-alive connections, so an open connection does not keep a drained instance in
use or hold up a stop:

- While the instance is drained (`POST /instance/drain`) or shutting down, gateway responses, `/_sb/ready`
  included, carry `Connection: close`, and the connection is closed after the response. A client that holds a
  connection opened before the drain moves to another instance at its next request. A connection that sends
  nothing stays open until its idle timeout, or until shutdown.
- On shutdown (SIGTERM, `StopAsync`, or `Dispose`), requests in flight finish with `Connection: close`, and once
  a listener has no request in flight its idle connections are closed. Idle connections never count toward
  `Shutdown.DrainTimeoutMs`. The management listener closes its idle connections after the drain wait.

### Library API changes for embedders

Code that embeds `Switchboard.Core` needs recompiling, and some of it needs editing:

- `SwitchboardSettings.Webserver` is null by default (it was a `WebserverSettings` instance). Code such as
  `settings.Webserver.Port = 8000` throws `NullReferenceException`. Add a gateway listener instead:
  `settings.Listeners.Http.Add(new HttpListenerSettings("default", "*", 8000));` (namespace
  `Switchboard.Core.Settings`), and set `settings.Management.Port` if you use the management API.
- `new SwitchboardDaemon(settings)` throws `ListenerConfigurationException` (namespace
  `Switchboard.Core.Settings`) when the listener configuration is invalid or a listener cannot bind, including
  the `HttpListenersRequired` case above. Nothing is left running when it throws. Its `ListenerId` names the
  listener when one is at fault.
- `SwitchboardDaemon.Webserver` was renamed `ManagementWebserver` and is null when `Management.Enable` is
  false. The gateway's web servers are in the new `SwitchboardDaemon.Listeners` (`GatewayListener`, one per
  `Listeners.Http` entry).
- `SwitchboardDaemon.IsInfrastructurePath` and `GatewayService.IsInfrastructurePath` are gone, since gateway
  listeners no longer have infrastructure paths.
- `SwitchboardDaemon.Dispose` now drains: it stops accepting and waits up to `Shutdown.DrainTimeoutMs`
  for requests in flight (without the readiness grace period). Set `Shutdown.DrainTimeoutMs` to 0 to keep the
  v6 behavior. The new `StopAsync` runs the full shutdown sequence.
- `GatewayService.DefaultRoute(ctx)`, `OptionsRoute(ctx)`, and `InitializeRoutes(server)` still exist, and have
  overloads that take the `HttpListenerSettings` the request arrived on. Without one, every endpoint is
  considered, whatever its `Listeners`.
- Interfaces gained members: `IDatabaseDriver` has `ReadOriginLabelsAsync`, `ReplaceOriginLabelsAsync`, and
  `DeleteRequestHistoryBeyondAsync` (implemented in `DatabaseDriverBase`), `IRequestHistoryMethods` has
  `DeleteOldestBeyondAsync`, and `IEndpointPolicies` has `History`. Your own implementations need them.
- `IDatabaseDriver.DeleteRequestHistoryOlderThanAsync`, `DeleteTcpSessionsOlderThanAsync`, and
  `DeleteManagementHistoryOlderThanAsync` take a `HistoryCleanupPacer` (namespace `Switchboard.Core.Database`)
  before the cancellation token (null for the default pacing); callers that pass a token by position pass `null`
  first. The client's `DeleteOlderThanAsync(cutoff, token)` on request, TCP session, and management history is
  unchanged and has an overload that takes a pacer.
- `SelectionReasonEnum` has a new value, `Learned`, and `ApiErrorEnum` has `SettingsFileEndpoint`,
  `SettingsFileOrigin`, `SettingsFileTcpEndpoint`, `SettingsFileRoute`, `SettingsFileMapping`, `SettingsFileRewrite`,
  and `SettingsFileBlockedHeader`. Exhaustive
  `switch` statements over them need a case.
- `new HttpListenerSettings(...)` starts with `IO.EnableKeepAlive` true. Assigning a new Watson `IOSettings`
  to `IO` replaces that default with Watson's `false`; set `IO.EnableKeepAlive` on the existing object instead.
  `HttpListenerSettings.IO` is declared again on the class (same object as the base `WebserverSettings.IO`) so
  that JSON fills the existing `IO` object instead of replacing it.

New types include `ListenersSettings`, `HttpListenerSettings`, `TcpListenerSettings`, `ShutdownSettings`,
`SharedStateSettings`, `ListenerValidator`, `InstanceReadiness`, `DrainableRegistry`, `IDrainable`,
`IListenerHost`, `OriginTypeEnum`, `OriginDrainStatus`, `ListenerInfo`, and `HistoryPolicy`. The
[change log](../CHANGELOG.md) lists them by feature.

## Startup errors and warnings

Startup errors stop the process. Each is logged as an alert with the `[SwitchboardDaemon]` prefix and then
thrown as `ListenerConfigurationException`. For a configuration problem the message reads
`Invalid listener configuration:` followed by `Code: message` for each problem; a listener that cannot bind gets
the last message in the table.

| Code or message | Cause | Fix |
|---|---|---|
| `HttpListenersRequired` | Endpoints exist (file or database) and `Listeners.Http` is empty | Add a listener |
| `ManagementPortConflict`: `Management.Port 8000 is also used by listener 'default' (Listeners.Http[0]). The management API needs a port of its own; see docs/V6_TO_V7_MIGRATION.md.` | The management port equals a listener port, often because `Webserver.Port` became the management port | Set `Management.Port` to another port, or remove `Webserver` |
| `ManagementPortInvalid` | `Management.Port` outside 1 to 65535 | Fix the port |
| `ListenerIdRequired`, `ListenerIdInvalid`, `ListenerIdDuplicate` | A listener has no `Id`, an `Id` with characters other than letters, digits, `-`, and `_` (or longer than 64), or one already used by another HTTP or TCP listener (case is ignored) | Fix the `Id` |
| `ListenerPortInvalid` | A listener port outside 1 to 65535 | Fix the port |
| `ListenerAddressConflict` | Two listeners on the same port and overlapping addresses (`*`, `0.0.0.0`, and `::` overlap everything) | Change one port or address |
| `listener 'default' could not start on http://localhost:8000: ListenerPortInUse: port 8000 is already in use by another process, which accepts connections on 127.0.0.1:8000. Stop that process or change Listeners.Http[0].Port.` | Another program (for example Docker Desktop publishing port 8000) already serves the port. Before binding, Switchboard connects to each listener's address on its port (127.0.0.1 and ::1 for `*`, `0.0.0.0`, `::`, or `localhost`; the address itself otherwise) and stops on an answer. On macOS and Windows the bind alone would succeed beside a program on another address of the same port and take its local traffic; Linux usually refuses that bind itself. Listeners of the same instance that share a port on different addresses are not affected | Stop the other program or change the port (`Management.Port` for the `management` listener) |
| `listener 'default' could not start on http://...: ...` | The socket could not be bound (port in use, permissions, bad certificate) | Free the port or fix the TLS settings |

Warnings do not stop startup:

| Warning | Meaning |
|---|---|
| `the Webserver section is deprecated: ...` | A `Webserver` section is present |
| `Listeners.ShutdownTimeoutMs is deprecated; use Shutdown.DrainTimeoutMs` | The early v7 setting is present |
| `no listener serves the certificate: ...` (from `[AcmeCertificateService]`) | ACME is on and no listener has `Ssl.Enable` true without a `PfxCertificateFile` |
| `Endpoint 'x' names listener(s) ... and none of them is an HTTP listener on this instance, so the endpoint is inactive here.` | `EndpointListenersNotFound`; normal when instances with different listeners share a database |
| `Endpoint 'x' names listener 'y', which is not an HTTP listener on this instance.` | `EndpointListenerNotFound` |

`POST /_sb/v1.0/config/validate` reports the same codes, plus `ListenerWithoutEndpoints` for a listener that
serves nothing.

## Before and after: single port

The usual v6 setup has the gateway and the management API together on port 8000.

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

**v7 `sb.json`.** The gateway stays on port 8000, so clients change nothing. The management API moves to 9000.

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

You can do it the other way round: keep the management API on 8000 (`"Management": { "Port": 8000 }`) and move
the gateway. That suits a site where only administrators ever used 8000 and clients reach Switchboard through a
load balancer you can repoint. For most installations, keeping client traffic where it is causes less work.

## Before and after: TLS with ACME

A v6 server on port 443 with a Let's Encrypt certificate and the HTTP-01 challenge on port 80. In v6 the `Acme`
block turned TLS on for `Webserver` even though the file says `false`.

**v6 `sb.json`**

```json
{
  "Webserver": {
    "Hostname": "*",
    "Port": 443,
    "Ssl": { "Enable": false }
  },
  "Management": {
    "Enable": true,
    "AdminToken": "change-me"
  },
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "HostNames": [ "api.example.com" ],
    "HttpChallengePort": 80
  }
}
```

**v7 `sb.json`.** The listener turns TLS on itself. The management listener stays plain HTTP and binds to the
loopback address, so it is reached over SSH or from the host only. To expose it, give it its own TLS settings:
with `"Ssl": { "Enable": true }` and no `PfxCertificateFile`, it serves the ACME certificate too.

```json
{
  "Listeners": {
    "Http": [
      { "Id": "https", "Hostname": "*", "Port": 443, "Ssl": { "Enable": true } }
    ]
  },
  "Management": {
    "Enable": true,
    "Hostname": "127.0.0.1",
    "Port": 9000,
    "Ssl": { "Enable": false },
    "AdminToken": "change-me"
  },
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "HostNames": [ "api.example.com" ],
    "HttpChallengePort": 80
  }
}
```

The certificate is already in the database from v6, so v7 serves it at once and renews it as before. Port 80 is
still answered by the separate challenge listener, which redirects everything else to port 443. If you add a
plain-HTTP gateway listener on port 80, it answers the challenges itself and the challenge listener does not
start; in that case requests on port 80 are routed to your endpoints, not redirected.

## Upgrade steps

Do these in order. Steps 1 and 2 are what make a rollback quick.

1. **Back up the database.** v7 changes the schema the first time it starts, even when it then refuses to start
   because of the settings file.
   - SQLite: stop Switchboard and copy the database file together with its `-wal` and `-shm` files when they
     exist (`sb.db*` for a source build, `data/switchboard.db*` in the Docker demo; copying the whole `./data/`
     directory there is simplest). v6.0.1 leaves recent writes in the `-wal` file (`sb.db-wal`, or
     `data/switchboard.db-wal`) when it stops, so a copy of the database file alone can be missing the latest
     request history and settings changes. In the Docker demo:

     ```bash
     docker compose -f compose.sqlite.yaml stop switchboard
     cp -a data data-v6-backup
     ```

   - PostgreSQL: `pg_dump`, which can run while Switchboard is up. In the Docker demo:

     ```bash
     docker exec switchboard-postgres pg_dump -U switchboard -Fc switchboard > switchboard-v6.dump
     ```

   That first start also builds the history query indexes, which takes time in proportion to the history tables:
   on a 1.1 GB SQLite database with 1.0 million request history rows and 381,000 TCP sessions it took about 5 s,
   and on the same rows in PostgreSQL about 4 s. Docker Desktop on macOS and Windows is slower when the SQLite
   file is on a bind mount, as `./data/` is in the Docker demo: 200,000 rows took about 5 s there and 0.6 s in a
   Docker volume. Switchboard answers health checks only after it finishes; later starts skip it.
2. **Keep a copy of your v6 `sb.json`** and of your compose file or `docker run` command. v6.0.1 cannot use the
   v7 file (see [Rolling back](#rolling-back-to-v601)).
3. **Edit `sb.json`.** In the Docker demo, edit the file your compose file mounts at `/app/sb.json`:
   `sb.sqlite.json` for `compose.sqlite.yaml`, `sb.postgres.json` for `compose.postgres.yaml`, and `sb.json` for
   `compose.yaml`.
   - Move the `Webserver` object into `Listeners.Http` as one entry and give it an `Id`.
   - Add `Management.Hostname`, `Management.Port`, and, for HTTPS, `Management.Ssl`. The port must differ from
     every listener port.
   - Remove `Webserver`.
   - With `Acme` on, set `"Ssl": { "Enable": true }` on each listener that should serve the certificate.
   - Search request `HeaderRules` for rules on `Host`; they now apply. Endpoints created in the dashboard or
     through the API are in the database, not in `sb.json`: check their header rules on the endpoint pages, or
     with `GET /_sb/v1.0/endpoints` after the upgrade.
   - If you ran an early v7 build, move `Listeners.ShutdownTimeoutMs` to `Shutdown.DrainTimeoutMs`.
   - Keep-alive is now on. If a client or load balancer needs v6's `Connection: close`, set
     `"IO": { "EnableKeepAlive": false }` on that listener (see
     [Keep-alive is on by default](#keep-alive-is-on-by-default)).
4. **Docker.** Change both `image:` tags in your compose file (or the image in your `docker run` commands) to
   `v7.5.0`: `jchristn77/switchboard:v7.5.0` for the server and `jchristn77/switchboard-ui:v7.5.0` for the
   dashboard. The v6 compose files pin `v6.0.1`, so without this change `docker compose up -d` starts v6 again.
   Add `- "9000:9000"` under the server's `ports` (or `-p 9000:9000`), then run `docker compose pull`. An
   untagged pull (`docker pull jchristn77/switchboard`) gets `latest`, which is the newest v7 release. A v6 health check in your compose file keeps working. If you raised `Shutdown.DrainTimeoutMs` or set
   `ReadinessGraceMs`, raise `stop_grace_period` to match.
5. **Firewall.** Open the management port to administrators only. The gateway port no longer carries the
   management API, so rules that let administrators reach it for management can go.
6. **Start v7 and read the log.** Look for the `listener 'default' started on ...` and
   `management listener started on ...` lines, and for any deprecation warning; each one names what is left.
   The schema changes are not logged; the log shows `initializing database` and, once they are done,
   `database initialized successfully`.
7. **Dashboard.** Open the dashboard and reload the page once (see
   [Dashboard: server URL and the Settings page](#dashboard-server-url-and-the-settings-page)). A server URL
   remembered on port 8000 is changed to 9000 with a notice; otherwise enter the management URL, for example
   `http://localhost:9000`. Sign in as before: users, passwords, and access tokens are unchanged.
8. **Scripts and tools.** Change the base URL of everything that calls `/_sb/v1.0/...`, `/openapi.json`, or
   `/swagger`: Postman (`baseUrl`), CI jobs, monitoring, and backup scripts. A call still made to a gateway port
   gets `404` with `The management API is served on port 9000, not on this gateway port.` (your
   `Management.Port`) when no endpoint matches its path: point it at that port.
9. **Verify.**

   ```bash
   # The gateway answers on its listener, and liveness answers on every listener
   curl -fsS http://localhost:8000/_sb/health
   curl -fsS http://localhost:9000/_sb/health

   # The management API answers on its own port
   curl -fsS -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/listeners

   # No errors in the configuration ("valid": true)
   curl -fsS -X POST -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/config/validate

   # The instance is ready for traffic
   curl -fsS http://localhost:8000/_sb/ready
   ```

   `config/validate` checks more than v6 did, so a configuration that ran cleanly on v6 can have warnings, for
   example `DuplicateOriginAddress` for two origins with the same host and port. Warnings do not stop anything;
   each one says what it found.

   Request history recorded by v6 stays readable. Its records have no `ListenerId`, so a history search filtered
   by listener leaves them out.

## Rolling back to v6.0.1

Stop v7, put the v6 `sb.json` and the v6 compose file or `docker run` command back (the v6.0.1 images of the
server and the dashboard), and start v6.0.1 against the same database. Restoring the database backup is not
required.

The dashboard's server URL needs changing back by hand: on the sign-in screen, set it to port 8000 again (for
example `http://localhost:8000`). The move to port 9000 happens once per browser, so when you upgrade to v7 again,
set it to the management port yourself.

v6.0.1 can open a database that v7 has migrated. v7's changes are all additions:

- new columns, each nullable or with a default: `api_endpoints.listeners`, `api_endpoints.preserve_host`,
  `origin_servers.type` (default `Http`), `origin_servers.health_from`, `origin_servers.draining`,
  `origin_servers.drain_started_utc`, `origin_servers.max_ejection_duration_ms` (default 300000),
  `origin_servers.ejection_backoff_window_ms` (default 60000), and `request_history.listener_id` (with an index);
- new tables: `origin_labels`; the TCP proxy's `tcp_endpoints`, `tcp_endpoint_origins`, `tcp_endpoint_cidrs`,
  and `tcp_session_history`; `management_history`; and the analytics tables `analytics_rollups`,
  `analytics_setup_rollups`, `analytics_counters`, `analytics_dimension_counts`, `analytics_samples`,
  `analytics_slow_requests`, and `analytics_instances`. v6.0.1 never reads them; after a rollback, drop them if
  you do not plan to return to v7.
- releases after v7.0 added more, also nullable or with defaults: `settings_file` on four tables,
  `api_endpoints.preserve_path_dot_segments`, `origin_servers.drain_deadline_ms`, `drain_close_websockets`, and
  `drain_websocket_close_code`, `request_history.redactions`, and the tables `request_history_tags` and
  `tls_certificates`. v6.0.1 treats the modes `Hash` and `FirstAvailable` as `RoundRobin`, and a `Respond` or `Redirect`
  endpoint, which has no origins, answers `502`.
- replaced indexes: v7 replaces the single-column `request_history` indexes on time, endpoint, origin, and path
  with composite ones. v6.0.1 creates its own again when it starts, and v7 drops them again on its next start.

No existing column is renamed, retyped, or dropped, and `schema_version` is unchanged. The v6.0.1 drivers read
every row by column name (`GetOrdinal`), so the extra columns returned by their `SELECT *` queries are ignored,
and their inserts and updates name their columns, so the new columns take their defaults. Unknown fields in the
stored endpoint policies (`policies_json`), such as `History` or `RateLimit.Scope`, are skipped when v6 reads them.

What v6.0.1 does not understand, it ignores, and you should know what that means before you roll back:

- Endpoint `Listeners` is ignored. Every endpoint serves the one v6 port. Two endpoints that used the same
  path on different listeners now compete for it.
- Draining is ignored, so an origin you drained in v7 receives traffic again.
- `Tcp` origins and `HealthFrom` are ignored. v6 health-checks every origin over HTTP, so `Tcp` origins are
  marked down, and followers run their own checks.
- v7 endpoint policies are ignored: `PreserveHost`, `History`, shared rate limits (they become per-instance
  token buckets), and learned affinity. A `Host` header rule is ignored again.
- Editing an endpoint in v6 drops its v7 policy fields. v6 rewrites `policies_json` from its own model, so saving
  an endpoint in the v6 dashboard or API loses its `History`, `RateLimit.Scope`, `RateLimit.OnStoreFailure`,
  `Affinity.LearnFromResponseHeader`, and `Affinity.LearnedTtlSeconds`. Typed columns (`listeners`,
  `preserve_host`, origin `type`, `health_from`, drain state) are kept.
- Deleting an origin in v6 leaves its labels in `origin_labels`. v7 removes these orphan rows the next time it
  starts.

The v7 `sb.json` does not work with v6.0.1: v6 ignores `Listeners` and the management bind settings, finds no
`Webserver`, and binds Watson's default web server settings instead of your address, port, and TLS. That is why
step 2 keeps a copy.

## Binding endpoints to listeners

Nothing here is required for an upgrade. With one listener, endpoints need no change, because an empty
`Listeners` list serves every HTTP listener. With several, `Listeners` on an endpoint limits it to the named
ones:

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

Route matching only considers endpoints bound to the listener the request arrived on, so the same path can go
to different origins on different ports. An endpoint that names only listeners this instance does not run is
inactive on it (another instance sharing the database may run them), and `POST /config/validate` warns with
`EndpointListenersNotFound`.

## New settings reference

The main settings added in v7.0. Later releases added more (hooks, match expressions, redaction, Prometheus,
certificates, scripting, and others): see [MIGRATION.md](MIGRATION.md), [POLICIES.md](POLICIES.md), and the
[README](../README.md). Settings marked "restart" are read at startup only.

### Global settings

| Setting | Type | Default | Meaning |
|---|---|---|---|
| `Listeners.Http[]` | array | `[]` | HTTP listeners for gateway traffic. Each entry is Watson's `WebserverSettings` (`Hostname`, `Port`, `Ssl`, `Protocols`, `IO`, `Timeout`, `Headers`, `AccessControl`, `AltSvc`, ...) plus `Id`. Restart |
| `Listeners.Http[].Id` | string | required | Letters, digits, `-`, `_`, up to 64; unique across HTTP and TCP listeners, ignoring case |
| `Listeners.Http[].IO.EnableKeepAlive` | bool | `true` | Keep client connections open between requests (Watson's default, and v6's behavior, is `false`: `Connection: close` on every response). Also `true` on the management listener. Restart |
| `Listeners.Http[].History` | object or null | `null` | Request history default (`Enabled`, `SampleRate`, `AlwaysRecordErrors`) for endpoints on this listener that set none. Order: endpoint, then listener, then record everything. Restart |
| `Listeners.ShutdownTimeoutMs` | integer | absent | Deprecated (early v7 builds). Read as `Shutdown.DrainTimeoutMs` when that is not set, with a warning |
| `Management.Hostname` | string | `*` | Address of the management listener. Restart |
| `Management.Port` | integer | `9000` | Port of the management listener, 1 to 65535, different from every listener port. Restart |
| `Management.Ssl` | object | TLS off | Watson TLS settings for the management listener (`Enable`, `PfxCertificateFile`, `PfxCertificatePassword`, `MutuallyAuthenticate`). Restart |
| `Shutdown.ReadinessGraceMs` | integer | `0` | After SIGTERM, how long listeners keep serving while `/_sb/ready` answers `503`, ms (0 to 300000) |
| `Shutdown.DrainTimeoutMs` | integer | `10000` | After listeners stop accepting, how long requests in flight and TCP connections get to finish, ms (0 to 3600000) |
| `RequestHistory.QueueCapacity` | integer | `10000` | History records waiting for the background writer; more are dropped (1 to 1000000). Restart |
| `SharedState.Store` | `Memory`, `Redis`, `PepperX` | `Memory` | Where shared rate limit counters and learned affinity live. `Memory` is per instance. Restart |
| `SharedState.MemoryMaxEntries` | integer | `1000000` | Keys held by the memory store (1000 to 100000000). Restart |
| `ManagementHistory.Enable` | bool | `true` | Record every management API call (caller, route, status, duration) in `management_history` |
| `ManagementHistory.RetentionDays` | integer | `30` | Rows older than this are deleted 60 to 90 seconds after startup, then hourly (0 to 3650; 0 keeps rows) |
| `ManagementHistory.ExcludePaths` | string[] | analytics, management history, `/_sb/health`, `/_sb/ready` | Paths not recorded; `*` globs, case-insensitive, at most 64. The defaults follow `Management.BasePath` |
| `ManagementHistory.CaptureWriteRequestBodies` | bool | `false` | Store `POST`, `PUT`, and `DELETE` JSON bodies with secrets masked; never for sign-in, password, or credential routes |
| `ManagementHistory.MaxRequestBodySize` | integer | `65536` | Largest stored body in bytes (0 to 1048576) |
| `Analytics.Enable` | bool | `true` | Record traffic analytics. Off, recording is one volatile read; stored data stays readable |
| `Analytics.InstanceId` | string or null | `null` | This instance's name in the analytics tables and management history; null is the machine name and management port (`host-a:9000`). 1 to 64 letters, digits, `.`, `-`, `_`, `:`. Restart |
| `Analytics.FlushIntervalSeconds` | integer | `15` | Seconds between writes of the open buckets (5 to 60) |
| `Analytics.MaxSeries` | integer | `2000` | Series kept before new ones fold into `(other)` (100 to 100000) |
| `Analytics.RecorderStripes` | integer | `0` | Recorder stripes per series; 0 is one per core, at most 8 (1 to 64, rounded up to a power of two). Restart |
| `Analytics.ExcludePaths` | string[] | `[]` | Gateway paths not recorded; `*` globs, case-insensitive, at most 64 |
| `Analytics.MinuteRetentionHours`, `QuarterHourRetentionDays`, `HourRetentionDays`, `SixHourRetentionDays` | integer | `26`, `8`, `35`, `90` | Retention of each tier (1 to 168 hours; 1 to 90, 1 to 400, and 1 to 3650 days) |
| `Analytics.SampleIntervalSeconds` | integer | `60` | Seconds between gauge samples (10 to 3600) |
| `Analytics.SlowRequestThresholdMs` | integer | `1000` | Requests at or over this total time are kept as slow requests (1 to 600000; TCP: time to origin connected) |
| `Analytics.SlowRequestMaxPerMinute` | integer | `60` | Slow requests stored per instance per minute (0 to 10000; 0 turns them off) |
| `Analytics.SlowRequestRetentionDays` | integer | `7` | Retention of slow requests (1 to 90) |
| `Analytics.CaptureClients` | bool | `true` | Keep client addresses, user agents, and credentials for the client breakdowns and slow requests |
| `Analytics.LargeBodyThresholdBytes` | integer | `104857600` | Bodies of at least this size count as large (1048576 to 1099511627776) |
| `SharedState.Redis`, `SharedState.PepperX` | object | | `Endpoint` (`localhost:6379`), `Password` (masked by the API), `Database` (0, up to 255), `KeyPrefix` (`switchboard-state:`), `TimeoutMs` (500, 50 to 60000). PepperX is reached over RESP. Restart |

`Shutdown`, `ManagementHistory`, `TcpSessionHistory`, and `Analytics` changes through `PUT /settings` apply
without a restart, except `Analytics.InstanceId` and `Analytics.RecorderStripes`. Every `Analytics` setting is in
[ANALYTICS.md](ANALYTICS.md#analytics), and the Settings page of the dashboard edits them.

Analytics needs database space: at the default retention, about 0.45 GB for 50 active series and 1.6 GB for 200
on one instance, and more with many clients; the sizing table is in
[ANALYTICS.md](ANALYTICS.md#storage-sizing). Lower the tier retentions, turn `Analytics.CaptureClients` off, or
set `Analytics.Enable` to false before upgrading a deployment with little disk.

### Endpoint settings

| Setting | Type | Default | Meaning |
|---|---|---|---|
| `Listeners` | string[] | `[]` | HTTP listener IDs this endpoint serves; empty serves every HTTP listener. At most 64 |
| `PreserveHost` | bool | `false` | Send the client's `Host` (or `:authority`) to the origin. A `Host` header rule still wins |
| `History.Enabled` | bool | `true` | Record this endpoint's requests |
| `History.SampleRate` | number | `1.0` | Fraction recorded, 0.0 to 1.0 |
| `History.AlwaysRecordErrors` | bool | `true` | Keep every 4xx and 5xx regardless of sampling |
| `RateLimit.Scope` | `Instance`, `Shared` | `Instance` | `Shared` counts in the shared state store with a sliding window, one limit across instances; `Burst` does not apply |
| `RateLimit.OnStoreFailure` | `LocalFallback`, `FailOpen` | `LocalFallback` | What `Shared` scope does while the store is unreachable |
| `Affinity.LearnFromResponseHeader` | string or null | `null` | Origin response header whose value pins later requests carrying it to that origin (for example `MCP-Session-Id`) |
| `Affinity.LearnedTtlSeconds` | integer | `300` | Lifetime of a learned entry, restarted on each use (1 to 604800) |
| `Affinity.DrainTimeoutMs` | integer | `30000` | How long requests pinned by a learned entry or the affinity cookie still reach a draining origin, from the drain's start (0 to 3600000) |

`History: null` inherits the listener default. See [POLICIES.md](POLICIES.md) for the full policy reference.

### Origin settings

| Setting | Type | Default | Meaning |
|---|---|---|---|
| `Type` | `Http`, `Tcp` | `Http` | Traffic the origin receives. HTTP endpoints use only `Http` origins. A `Tcp` origin's health check is a TCP connect |
| `HealthFrom` | string or null | `null` | Another origin whose health, ejection, and drain state this origin follows. One level only |
| `Labels` | object | `{}` | Up to 4 telemetry labels. Keys match `^[a-z][a-z0-9_]{0,31}$`; values up to 64 characters |
| `Connection.ExpandAddresses` | bool | `false` | Resolve the host name every `DnsRefreshSeconds` into one instance per A/AAAA address (`origin@address`). Not with `Http3` |
| `Connection.MaxAddresses` | integer | `64` | Most addresses expanded (1 to 1024) |
| `Draining`, `DrainStartedUtc` | bool, date | `false`, `null` | Read-only. Set by `POST /origins/{id}/drain` and `/undrain` |
| `MaxEjectionDurationMs` | integer | `300000` | Longest passive ejection that backoff can reach (1000 to 3600000) |
| `EjectionBackoffWindowMs` | integer | `60000` | An origin ejected again within this time of returning is ejected for twice as long as before, up to `MaxEjectionDurationMs`. 0 turns backoff off |

Passive ejection also behaves differently from v6. An ejected origin returns as soon as its active health check
passes `HealthyThreshold` checks in a row, instead of always waiting out `EjectionDurationMs`, and an origin
ejected again soon after returning is ejected for longer each time. To keep the v6 ejection length for repeat
ejections, set `EjectionBackoffWindowMs` to 0. There is no setting to turn off the early return.

See [LOAD_BALANCING.md](LOAD_BALANCING.md) for draining, `HealthFrom`, DNS expansion, and passive ejection.

### TCP proxy

TCP listeners accept connections; each one is served by one TCP endpoint, which relays every connection
to an origin of `Type` `Tcp`. See [LOAD_BALANCING.md](LOAD_BALANCING.md) and [REST_API.md](REST_API.md).

| Setting | Type | Default | Meaning |
|---|---|---|---|
| `Listeners.Tcp[].Id` | string | required | Same rules as HTTP listener IDs |
| `Listeners.Tcp[].IpAddress` | string | `0.0.0.0` | Address to bind; `*` or `0.0.0.0` for every IPv4 address, `::` for every IPv6 address |
| `Listeners.Tcp[].Port` | integer | required | 1 to 65535 |
| `Listeners.Tcp[].Backlog` | integer | `512` | Accept queue length (1 to 65535) |
| `Listeners.Tcp[].MaxConnections` | integer | `0` | Open connections allowed; 0 is no limit (up to 1000000) |
| `Listeners.Tcp[].KeepAlive` | bool | `true` | TCP keepalive on accepted connections |
| `Listeners.Tcp[].KeepAliveTimeSeconds` | integer | `60` | Idle time before the first probe (1 to 7200) |
| `Listeners.Tcp[].KeepAliveIntervalSeconds` | integer | `10` | Time between probes (1 to 600) |
| `Listeners.Tcp[].KeepAliveRetryCount` | integer | `5` | Unanswered probes before the connection is dead (1 to 100) |
| `Listeners.Tcp[].NoDelay` | bool | `true` | Disable Nagle's algorithm |
| `Listeners.Tcp[].History` | object or null | `null` | Connection log and TCP session default (`Enabled`, `SampleRate`, `AlwaysRecordErrors`) for a TCP endpoint on this listener that sets none. Order: endpoint, then listener, then record every connection. Restart |
| `Listeners.Tcp[].CaptureSni` | bool | `true` | Record the TLS server name of each connection in its TCP session, read from a copy of the client's first bytes (at most 16389 bytes, within 250 ms of accept; the relayed bytes are never changed or delayed). Restart |
| `TcpSessionHistory.Enable` | bool | `true` | Store one row per closed TCP connection in `tcp_session_history` (`/tcp-sessions`). Applies immediately |
| `TcpSessionHistory.RetentionDays` | integer | `7` | Days to keep TCP sessions (0 to 3650; 0 keeps them). Applies immediately |

| Setting | Type | Default | Meaning |
|---|---|---|---|
| `TcpEndpoints[]` | array | `[]` | TCP endpoints, also stored in the `tcp_endpoints` table and managed through `/tcp-endpoints` (reloaded without a restart). Fields below |
| `TcpEndpoints[].Listener` | string | required | `Id` of a `Listeners.Tcp` entry |
| `TcpEndpoints[].OriginServers` | string array | required | 1 to 64 identifiers of origins with `Type` `Tcp` |
| `TcpEndpoints[].LoadBalancing` | string | `RoundRobin` | `RoundRobin`, `Random`, `LeastConnections`, and since v7.4.0 `FirstAvailable` and `Hash` (on the client address) |
| `TcpEndpoints[].ConnectTimeoutMs` | integer | 5000 | Connect timeout per origin before failing over, ms (100 to 300000) |
| `TcpEndpoints[].IdleTimeoutMs` | integer | 0 | Close a connection idle in both directions this long, ms; 0 disables (up to 86400000) |
| `TcpEndpoints[].MaxConnectionLifetimeMs` | integer | 0 | Close a connection this long after it opened, ms; 0 disables (up to 604800000) |
| `TcpEndpoints[].DrainTimeoutMs` | integer | 30000 | Time open connections get after the endpoint changes or is deleted, an origin drains, or the listener stops, ms (0 to 3600000; at shutdown at most `Shutdown.DrainTimeoutMs`) |
| `TcpEndpoints[].IpFilter` | object | disabled | `Enabled`, `Mode` (`Allow`/`Deny`), `Cidrs`; checked before an origin is chosen |
| `TcpEndpoints[].ProxyProtocol` | string | `None` | `V2` sends the PROXY protocol v2 binary header with TLV `0xE0` (listener `Id`) before the first byte |
| `TcpEndpoints[].History` | object or null | `null` | Connection log volume (`Enabled`, `SampleRate`, `AlwaysRecordErrors`, as for HTTP request history): governs the open and close log lines and the TCP session row (one decision per connection); a connection whose outcome is not `Clean` is kept when `AlwaysRecordErrors` is true. `null` inherits `Listeners.Tcp[].History`, else every connection is recorded |

#### TCP telemetry label changes

Early v7 builds labelled `switchboard_tcp_connection_duration_seconds` with `reason` `completed` or `reset`.
The `reason` values are now the close reasons of the TCP session history:

| Old `reason` | New `reason` |
|---|---|
| `completed` | `client_fin` (the client ended first) or `origin_fin` (the origin ended first) |
| `reset` | `client_rst` or `origin_rst` (the side that reset) |
| `idle_timeout` | `idle_timeout` (unchanged) |
| `lifetime` | `lifetime` (unchanged) |
| `drained` | `drained` (an endpoint, origin, or listener drain) or `shut_down` (the listener stopped) |

Queries such as `rate(switchboard_tcp_connection_duration_seconds_count{reason="reset"}[5m])` become
`{reason=~"client_rst|origin_rst"}`, and `reason="completed"` becomes `reason=~"client_fin|origin_fin"`.
`switchboard_tcp_connections_total` counts each accepted connection once, when its fate is decided at accept
(`relayed`, `rejected_limit`, `rejected_filter`, `no_origin`, `no_endpoint`, and since v7.1.0
`rejected_proxy_protocol`, `handled`, and `handler_not_registered`), so a `sum` over every `outcome` is
the number of connections accepted. Its `drained` outcome is gone: a relayed connection is no longer counted again
when it closes. Count closes with `switchboard_tcp_connection_duration_seconds_count` by `reason` (a query on
`outcome="drained"` becomes `reason=~"drained|shut_down"` on that count). New instruments:
`switchboard_tcp_connect_duration_seconds`, `switchboard_tcp_connection_bytes`, and
`switchboard_tcp_failovers_total`. v7.1.0 added the reasons `handler_closed` and `handler_error`. `switchboard_origin_up` has a new `origin_type` label (`http` or `tcp`).

## Management API clients

Beyond the port change, the API itself grew:

- The settings document (`GET /settings`) has `Listeners`, `Shutdown`, `SharedState`, and the management bind
  settings; `Webserver` is null unless the settings file has one. `PUT /settings` replaces `Listeners` and
  `Webserver` only when the body includes them, and validates them (`400`). Both need a restart.
- `ApiEndpointConfig` has `Listeners`, `PreserveHost`, `History`, and the read-only `Source`.
  `OriginServerConfig` has `Type`, `HealthFrom`, `Labels`, `Draining`, and `DrainStartedUtc`.
- `PUT` and `DELETE /endpoints/{guid}` on an endpoint from the settings file return `409`
  (`SettingsFileEndpoint`), and so do changes to the other settings-file resources (`SettingsFileOrigin`,
  `SettingsFileTcpEndpoint`, `SettingsFileRoute`, `SettingsFileMapping`, `SettingsFileRewrite`,
  `SettingsFileBlockedHeader`); see [Settings-file endpoints cannot be changed through the API](#settings-file-endpoints-cannot-be-changed-through-the-api).
- New read-only listener routes: `GET /listeners`, `POST /listeners/enumerate`, `GET /listeners/{id}`. They
  describe what is bound now. Listeners are changed with `PUT /settings` (`Listeners`, and `ListenerRenames` to
  rename one and keep the endpoints that name it) or on the dashboard's Settings page; changes take effect after
  a restart.
- New instance routes: `GET /instance`, `POST /instance/drain`, `POST /instance/undrain`.
- New TCP endpoint routes (admin only): `GET`/`POST /tcp-endpoints`, `POST /tcp-endpoints/enumerate`,
  `GET`/`PUT`/`DELETE /tcp-endpoints/{id}`, `GET /tcp-endpoints/status`, `POST /tcp-endpoints/status/enumerate`.
  `OriginServerHealthStatus` has `TcpConnections`. Deleting an origin a TCP endpoint lists is `409`
  (`OriginInUseByTcpEndpoint`). `POST /config/validate` accepts `tcpEndpoints`.
- New TCP session routes: `GET /tcp-sessions`, `POST /tcp-sessions/enumerate`, `GET /tcp-sessions/{id}`,
  `GET /tcp-sessions/stats`, `GET /tcp-sessions/timeseries`, `POST /tcp-sessions/cleanup` (write access),
  `GET /tcp-sessions/active`, and `POST /tcp-sessions/active/enumerate`. The settings document has
  `TcpSessionHistory`.
- New origin drain routes: `GET /origins/{id}/drain`, `POST /origins/{id}/drain`, `POST /origins/{id}/undrain`.
- New management API history routes (administrators only): `GET /management-history`,
  `POST /management-history/enumerate`, `GET /management-history/{id}`, `GET /management-history/stats`,
  `GET /management-history/timeseries`, `POST /management-history/cleanup`. Every management call is recorded
  (excluding `ManagementHistory.ExcludePaths`); the settings document has a `ManagementHistory` block.
- `RequestHistory` records have `ListenerId`, and history enumeration filters by `listener` (query string) or
  `ListenerId` (body). Records written before v7 have none.
- Metrics `switchboard_requests_total`, `switchboard_request_duration_seconds`, `switchboard_request_body_bytes`,
  and `switchboard_response_body_bytes` have a `listener` label (`none` when there is no listener), and server
  spans have `switchboard.listener.id`. Dashboards and alerts that aggregate these series without `sum by`
  may need adjusting.
- Timestamps in responses (`CreatedUtc`, `ModifiedUtc`, `TimestampUtc`, and the others) are always UTC with a
  `Z` suffix. v6 on SQLite returned most of them in the server's local time with an offset, and v6 on PostgreSQL
  returned them with no zone. The instant is the same; clients that compare the text, not the parsed time, may
  need adjusting.
- An unknown path on the management listener answers `404` with
  `No management route for GET /path; proxied traffic is served on the Listeners.Http ports`.
- Lists inside single-object responses are capped, each with a full count next to it: `POST /config/validate`
  returns at most 1000 `errors` and 1000 `warnings` (`errorCount`, `warningCount`, `truncated`); `GET /acme`
  lists at most 100 `HostNames`, `SkippedHostNames`, and `Certificate.DnsNames` (`HostNameCount`,
  `SkippedHostNameCount`, `DnsNameCount`); the origin drain routes list at most 100 `Followers`
  (`FollowerCount`); `GET /cache` lists at most 100 `endpoints` (`endpointCount`). Below the caps the lists are
  as in v6. A script that counts list entries should read the count field instead.
- `Instances` on the origin health routes (`OriginServerHealthStatus`) and the drain routes (`OriginDrainStatus`)
  lists at most 100 DNS instances, by identifier, with a new `InstanceCount` (0 for an origin that is not
  expanded). An origin with more addresses than that (`Connection.MaxAddresses` allows up to 1024) no longer
  lists every instance; the GUID of an unlisted instance's name still returns it from `GET /origins/{id}/health`.
- ACME: a certificate order takes at most 100 names, `Acme.HostNames` first, then endpoint host names, each in
  name order. In v6 an order with more names failed at Let's Encrypt and was retried forever; now the names past
  the 100th are left off, logged, and listed in `GET /acme` as `ExcludedHostNames` (with
  `ExcludedHostNameCount`). `PUT /settings` rejects more than 100 `Acme.HostNames`; a settings file with more
  starts with a warning and uses the first 100 in name order.
- `GET /tcp-endpoints/status` orders by creation time for the Created orderings, as `GET /tcp-endpoints` does.
- `PUT /settings` rejects an `ErrorResponses` list longer than 200 (one template per status code 400-599).
- The `409` messages of `DELETE /origins/{id}` (`OriginHasHealthFollowers`, `OriginInUseByTcpEndpoint`) name at
  most 10 origins or TCP endpoints, then `and N more`; v6 had no such conflicts, and the codes are unchanged.

[REST_API.md](REST_API.md) documents every route and model.
