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
