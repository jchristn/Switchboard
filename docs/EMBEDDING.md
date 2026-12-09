# Embedding Switchboard

Switchboard ships as a NuGet package (`SwitchboardApplicationProxy`) as well as a server, and an application can
run the whole gateway in its own process: listeners, routing, health checks, the TCP proxy, history, and
analytics. This guide is for that application. It starts with the parts every embedder meets on the first day
(how the daemon starts and stops, what it writes, and what it creates in the database) and grows as the hooks in
the 7.1.0 plan land.

`src/SampleApplication` is a complete, runnable host that follows every recommendation below.

## Lifecycle

A standalone server can afford to start everything in its constructor. An embedding application usually cannot,
because it has work to do between building the gateway and opening it to traffic: assigning callbacks, seeding
its own records through `SwitchboardDaemon.Client`, or replacing the DNS resolver in tests. Since 7.1.0 the
constructor and the start are separate steps when the host asks for it.

```csharp
SwitchboardHostOptions options = new SwitchboardHostOptions
{
    AutoStart = false,
    SeedDefaultAdmin = false,
    SettingsFilePath = null
};

using (SwitchboardDaemon daemon = new SwitchboardDaemon(settings, options))
{
    daemon.Callbacks = myCallbacks;          // in place before the first byte arrives
    await daemon.StartAsync(token);          // binds listeners, starts background services, readiness 200

    // ... run until the host decides to stop ...

    await daemon.StopAsync(token);           // graceful: readiness 503, grace period, drain
}                                            // Dispose releases the database and the logger
```

With `AutoStart = false` the constructor validates the settings (listeners, the management port, the admin
token rule below), opens the database and creates its schema, resolves the secret encryption key, seeds the
default administrator if asked to, and copies the settings' origins, endpoints, TCP endpoints, and blocked headers
into the database. Then it stops. No socket is bound, so a client trying the gateway port gets a refused
connection, and no background loop runs: no health checks, no configuration reload polling, no DNS expansion, no
analytics flush or sampling, no history writers or cleanup, no ACME renewal, no shared state store, no telemetry
export. `daemon.Client` works, and so does `daemon.OriginExpansion` (assign its `Resolver` here if you need to).
`daemon.TcpProxy`, `daemon.ManagementService`, `daemon.AnalyticsQuery`, `daemon.AnalyticsSampler`, and
`daemon.AnalyticsStorage` stay null until the start.

`StartAsync` first probes the configured ports again, since another process may have taken one after
construction. Then it does the rest in the order a standalone server does it, and marks readiness ready once every
listener is up, so `/_sb/ready` answers 200 from then on (before that, nothing is listening to answer). Calls made
at the wrong time throw:

| Call | Result |
|---|---|
| `StartAsync` a second time | `InvalidOperationException`; the running daemon is not affected |
| `StartAsync` on a daemon the constructor started (`AutoStart = true`) | `InvalidOperationException` |
| `StartAsync` after `StopAsync` | `InvalidOperationException`; build a new daemon |
| `StartAsync` after `Dispose` | `ObjectDisposedException` |
| `StartAsync` fails (a port cannot bind, the token is cancelled) | the exception is thrown, and whatever it started is stopped and the daemon disposed |
| `StopAsync` or `Dispose` on a daemon never started | works; nothing to drain |

`IsStarted` tells the host which state it is in. `StartAsync` must not run at the same time as `StopAsync` or
`Dispose`.

The old constructor, `new SwitchboardDaemon(settings)`, is unchanged. It is the options constructor with every
option at its default, so it still starts everything before it returns, seeds the default administrator, and
reads and writes `./sb.json` (`Constants.SettingsFile`). `Switchboard.Server` uses it.

### Assigning callbacks

`SwitchboardDaemon.Callbacks` can be assigned at any time, and the rule is the same everywhere: the HTTP gateway
(which also handles WebSocket upgrades) and the TCP proxy all read the one current instance, once per request or
connection, into a local. An assignment therefore applies to requests and connections that start after it. A
request already past the point where it read the callbacks finishes with the instance it read, so it never sees
half of one set and half of another. Assigning `null` installs an empty `SwitchboardCallbacks`; the property is
never null.

Assigning before `StartAsync` is the only way to be sure the very first request goes through your code. With
`AutoStart = true` the listeners are already accepting when the constructor returns, so a request can arrive
before your assignment does.

In 7.1.0 the only callback is `AuthenticateAndAuthorize`, which the HTTP gateway calls. The TCP proxy holds the
current instance (`daemon.TcpProxy.Callbacks`) but reads nothing from it yet; the TCP and WebSocket hooks planned
for later releases read it there, under the same rule.

## Host options

`SwitchboardHostOptions` holds four settings. The defaults reproduce a standalone server exactly, so a host
changes only what it needs. The daemon copies the options when it is constructed; changing the instance afterwards
has no effect.

| Option | Default | What it does |
|---|---|---|
| `AutoStart` | `true` | `false` stops the constructor before anything binds or runs in the background; call `StartAsync` |
| `SeedDefaultAdmin` | `true` | `false` creates no user, no credential, and no bearer token, even in an empty database |
| `PersistGeneratedSecrets` | `true` | `false` keeps a generated `Management.SecretEncryptionKey` in memory instead of writing it into the settings file |
| `SettingsFilePath` | `Constants.SettingsFile` (`./sb.json`) | the one settings file the daemon may read or write; `null` turns every settings-file read and write off |

`SettingsFilePath = null` is the right choice for any host that builds `SwitchboardSettings` in code. Nothing is
read from or written to a settings file, including a `sb.json` that happens to sit in the working directory. The
management API refuses `PUT /settings` with `409 SettingsFileDisabled` before it changes anything: the changes
could not survive a restart, and the host would reapply its own settings at the next start anyway. `GET /settings`
still answers. The origins, endpoints, TCP endpoints, and blocked headers in the settings object are still copied
into the database at construction (that copy reads no file), so drain, the management API, and the dashboard see
them as configuration-file resources: listed, drainable, and not editable through the API.

A host that keeps a settings file but does not want the daemon writing to it can leave `SettingsFilePath` set and
turn `PersistGeneratedSecrets` off. The only write the daemon then makes to that file is a `PUT /settings` through
the management API.

## Default administrator and secrets

On a first start against an empty database, a standalone server creates user `admin` with password `password` and
a credential with bearer token `sbadmin`, and logs one warning naming them (never the password or the token). Someone
is about to log in to that server, so the account is useful there. Inside another application's process it is an
account nobody asked for with a password everybody knows, so a host can set `SeedDefaultAdmin = false` and no user,
credential, or token is created.

With seeding off, the management API needs a token of its own. `Management.AdminToken` defaults to `sbadmin`, and
the daemon cannot tell a token the host chose from the default it never changed. So when `SeedDefaultAdmin` is
false and `Management.Enable` is true, the constructor refuses to build the daemon unless `AdminToken` is set to
something other than `sbadmin`. It throws `ManagementConfigurationException` with `Code` `AdminTokenRequired`
before it opens the database or binds anything. Set a token of your own, or turn the management API off if your
application exposes its own administration.

The secret encryption key (`Management.SecretEncryptionKey`) protects credential tokens and ACME keys stored in the
database. When none is configured and the management API or ACME is on, the daemon generates one. With the
defaults it then writes the key into the settings file, if one exists at `SettingsFilePath`, so stored tokens can
still be revealed after a restart. With `PersistGeneratedSecrets = false` or `SettingsFilePath = null` the key lives
only in memory and a warning says so; tokens stored under it cannot be revealed after the process exits. A host
that needs them to survive should generate a key once, keep it in its own secret store, and set
`Management.SecretEncryptionKey` before constructing the daemon.

### Security checklist

Before an embedding application ships, go through this list. Later releases add items for the request hooks.

- Turn the management API off (`Management.Enable = false`), or set `Management.AdminToken` to a secret of your
  own. With `SeedDefaultAdmin = false` the daemon enforces this.
- Construct with `SeedDefaultAdmin = false` unless you want the `admin`/`password` user and the `sbadmin` token in
  your database.
- Construct with `SettingsFilePath = null` when your configuration lives in code, so nothing reads a stray
  `sb.json` from the working directory or writes one.
- Provide `Management.SecretEncryptionKey` from your own secret store if credential tokens must stay revealable
  across restarts; never use the all-zero demo key from the sample settings files.
- Assign every callback before `StartAsync`.
- Turn `Logging.ConsoleLogging` off if your process owns standard output. Library code writes nothing to standard
  output itself; with console logging off, nothing at all reaches it.
- Decide what request history may keep. `RequestHistory` captures headers and, when enabled, bodies; header values
  pass through the secret redactor, bodies do not.

## Configuration in code

A host that owns its configuration usually has no use for a database server, or even a database file. Set the
SQLite filename to `:memory:` and the daemon keeps everything in memory:

```csharp
settings.Database.Type = DatabaseTypeEnum.Sqlite;
settings.Database.Filename = DatabaseSettings.InMemoryFilename;   // ":memory:"
```

A connection string with `Data Source=:memory:` works the same way. Each daemon gets a private database of its own
(named `sb-` and a GUID), opened at construction and held open until `Dispose`, so two daemons in one process
never see each other's rows, and nothing survives the daemon. That covers more than origins and endpoints: users,
credentials, request and TCP session history, and analytics all live there too. The daemon logs the choice when it
starts. With the management API on it logs a warning instead, because changes made through the API look saved and
are gone at the next start.

All of it takes memory. Request history with bodies grows with traffic until retention trims it, so a host that
does not read history should turn it off. PostgreSQL has no in-memory mode; the setting applies to
SQLite only.

### Applying a configuration

`ApplyConfigurationAsync` replaces the running configuration with one built in code:

```csharp
SwitchboardConfiguration config = new SwitchboardConfiguration
{
    Origins = new List<OriginServer> { nodeA, nodeB },
    Endpoints = new List<ApiEndpoint> { api },
    TcpEndpoints = new List<TcpEndpoint>(),
    BlockedHeaders = new List<string> { "x-internal-token" }
};

List<ConfigurationIssue> warnings = await daemon.ApplyConfigurationAsync(config, token);
```

The types are the ones `SwitchboardSettings` uses, so code that builds settings today builds a configuration the
same way (`SwitchboardConfiguration.FromSettings` copies the four lists from a settings object). The configuration
is always the whole set. An apply does not merge: every origin, endpoint, TCP endpoint, and blocked header that is
not in it is removed, including ones created earlier through the management API.

Validation comes first, with the checks behind `POST /config/validate` (`OriginNotFound`, `NoRoutes`,
`InvalidRoutePattern`, `InvalidEndpointPolicy`, `InvalidOriginPolicy`, the TCP endpoint and listener codes, and the
rest) plus three that the API reports one resource at a time: `IdentifierRequired`, `DuplicateIdentifier`, and
`InvalidRewritePattern`. Any error throws `SwitchboardConfigurationException` before a single row is written; its
`Issues` list every problem with its code, message, and the endpoint, origin, or listener involved. Warnings (such
as `DuplicateOriginAddress`) do not stop the apply. They are logged and returned.

When the configuration is valid, the database rows are replaced in one transaction and the running configuration
follows in the same step, under the lock the background reload also takes, so a reload a moment later never
brings back something the apply removed. Applied resources count as the host's own,
exactly like resources from a settings file: the management API and the dashboard list them with `Source`
`SettingsFile` and refuse to change or delete them (`409`), and drain and undrain still work on them.

An origin whose identifier was already running keeps its runtime object. Its health, ejection state, drain, DNS
instances, and the requests in flight on it carry over, and its new settings (a different `MaxParallelRequests`,
say) apply to that same object. A drain survives the apply as well. A new origin starts unhealthy and takes traffic
after its first passing health check, as it would at startup. To move traffic onto a
new origin with no gap, apply it first, wait until `daemon.Origins.List()` shows it healthy, then apply again with
the endpoints pointing at it.

`ApplyConfigurationAsync` works before `StartAsync`, which is the natural place for a host to load its
configuration; health checks begin once the daemon starts. `ReloadConfigurationAsync` reads the stored
configuration at once instead of at the next poll, for a host that changed rows some other way. Both are thread
safe and run one at a time.

### History and analytics switched off

With `RequestHistory`, `TcpSessionHistory`, `ManagementHistory`, and `Analytics` all disabled, the daemon writes no
history or analytics rows and runs none of their background loops: no history writers or retention cleanup, no
analytics flush, janitor, or gauge sampling, and no storage measurement. A host that turns one of them on later
through `PUT /settings` gets its loops started then. A kind that was off at startup also gets no retention
cleanup until it is switched on, so rows an earlier run left behind stay until then.

An in-memory daemon with `SettingsFilePath = null`, no log file (`Logging.LogFilename` empty), and these four off
writes nothing to disk at all.

## Origins and drain

A host that turns the management API off still needs what it offered for origins, usually to restart a backend
without failing requests. `daemon.Origins` provides it in process:

| Member | What it does |
|---|---|
| `List()` | Every running origin with its health snapshot and its drain snapshot (in-flight requests, open TCP connections, idle), DNS instances included |
| `GetDrainStatusAsync(id)` | The body of `GET /origins/{id}/drain`; null when there is no such origin |
| `DrainAsync(id)` / `UndrainAsync(id)` | The same as `POST /origins/{id}/drain` and `/undrain`; `KeyNotFoundException` when there is no such origin |
| `WaitForIdleAsync(id, token)` | Returns once nothing is in flight on the origin; polls every `IdlePollIntervalMs` (default 100, 10 to 10000) |

An `id` is whatever the API accepts: the origin's GUID, its identifier, or the identifier of an instance expanded
from DNS (`origin@address`). The management API's drain routes call these same methods, so the two never disagree.
A drain made in process is stored in the database exactly like one made through the API, so every Switchboard
instance on that database applies it on its next reload. An instance expanded from DNS is never stored, and its
drain holds only on the daemon that made it.

A rolling restart of one node looks like this:

```csharp
await daemon.Origins.DrainAsync("node-a", token);

using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    limit.CancelAfter(TimeSpan.FromMinutes(2));
    await daemon.Origins.WaitForIdleAsync("node-a", limit.Token);   // OperationCanceledException on timeout
}

await RestartNodeAsync("node-a");
await daemon.Origins.UndrainAsync("node-a", token);
```

`WaitForIdleAsync` does not drain anything by itself. Call `DrainAsync` first, or new requests keep the origin
busy for as long as traffic lasts. It counts what this daemon has in flight, so with several Switchboard
instances in front of the node, wait on each. Undraining a node that has not passed a health check since its
restart is safe: an unhealthy origin gets no traffic, drained or not, and it rejoins once its checks pass.
